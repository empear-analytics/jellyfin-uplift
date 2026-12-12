using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using MediaBrowser.Common.Extensions;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server makes of the scheduled task files it finds when it starts: a last result
/// that reads well, an empty one and a broken one; triggers with an empty entry and a time limit;
/// and then triggers that are each missing the value their type needs, set over the API.
/// </summary>
/// <remarks>
/// The files are written before this suite's own server starts; the ids of the tasks are those
/// the server derives from the names of their types.
/// </remarks>
public sealed class TaskFilesAcceptanceTests : IClassFixture<TaskFilesAcceptanceTests.TaskFilesFactory>
{
    private const string Suite = "TaskFiles";

    private readonly TaskFilesFactory _factory;

    public TaskFilesAcceptanceTests(TaskFilesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TaskFiles_MatchRecording()
    {
        static string IdOf(Type type) => type.FullName!.GetMD5().ToString("N", CultureInfo.InvariantCulture);
        var data = Path.Combine(_factory.Root, "data", "ScheduledTasks");
        var config = Path.Combine(_factory.Root, "config", "ScheduledTasks");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(config);
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(data, new Guid(IdOf(typeof(DeleteLogFileTask))) + ".js"), """{"StartTimeUtc":"2020-01-02T03:04:05Z","EndTimeUtc":"2020-01-02T03:05:05Z","Status":"Failed","Name":"From A File","Key":"FromFile","Id":"x","ErrorMessage":"An error from the file"}""", token);
        await File.WriteAllTextAsync(Path.Combine(data, new Guid(IdOf(typeof(DeleteCacheFileTask))) + ".js"), string.Empty, token);
        await File.WriteAllTextAsync(Path.Combine(data, new Guid(IdOf(typeof(CleanActivityLogTask))) + ".js"), "{ not json", token);
        await File.WriteAllTextAsync(Path.Combine(config, new Guid(IdOf(typeof(DeleteTranscodeFileTask))) + ".js"), """[null,{"Type":"IntervalTrigger","IntervalTicks":864000000000,"MaxRuntimeTicks":36000000000},{"Type":"DailyTrigger","TimeOfDayTicks":36000000000}]""", token);

        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var tasks = JsonNode.Parse(await client.GetStringAsync("/ScheduledTasks", token))!.AsArray().OfType<JsonObject>().ToList();
        JsonObject Task(Type type) => tasks.First(t => t["Id"]!.GetValue<string>() == IdOf(type));

        foreach (var (title, type) in new[] { ("log files", typeof(DeleteLogFileTask)), ("cache files", typeof(DeleteCacheFileTask)), ("activity log", typeof(CleanActivityLogTask)) })
        {
            var last = Task(type)["LastExecutionResult"];
            recorder.Note($"{title}: last result {(last is null ? "none" : $"{last["Status"]} from {last["StartTimeUtc"]} to {last["EndTimeUtc"]}, \"{last["ErrorMessage"]}\"")}");
        }

        recorder.Note($"transcode files: triggers {Task(typeof(DeleteTranscodeFileTask))["Triggers"]!.ToJsonString()}");

        var target = IdOf(typeof(DeleteTranscodeFileTask));
        foreach (var (title, trigger) in new[]
        {
            ("daily without a time", """{"Type":"DailyTrigger"}"""),
            ("weekly without a time", """{"Type":"WeeklyTrigger","DayOfWeek":"Monday"}"""),
            ("weekly without a day", """{"Type":"WeeklyTrigger","TimeOfDayTicks":0}"""),
            ("interval without an interval", """{"Type":"IntervalTrigger"}"""),
            ("startup", """{"Type":"StartupTrigger"}"""),
        })
        {
            using var response = await client.PostAsync(new Uri($"/ScheduledTasks/{target}/Triggers", UriKind.Relative), new StringContent($"[{trigger}]", Encoding.UTF8, "application/json"), token);
            var now = JsonNode.Parse(await client.GetStringAsync($"/ScheduledTasks/{target}", token))!["Triggers"]!.ToJsonString();
            recorder.Note($"{title}: {(int)response.StatusCode}, triggers now {now}");
        }

        recorder.Verify(Suite, "flow-task-files");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its files must be in place before it starts.
    /// </summary>
    public sealed class TaskFilesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
