using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How the Schedules Direct guide answers the service's errors, which the upstream stub sends with
/// their statuses: an image limit reported inside a successful answer, an expired token, a
/// refusal without an error code, a server error, the service being offline, an account error,
/// and the daily schedule limit. For each guide refresh and each save of the provider, the
/// requests the server made to the service and the programmes in the guide are listed.
/// </summary>
/// <remarks>
/// Programmes start at midnight UTC tomorrow; dates are not recorded. The daily limits last until
/// midnight UTC, so a run that crosses it may differ. The answers are removed when the test ends,
/// whatever its outcome, so that the next class sees the plain stub.
/// </remarks>
public sealed class SchedulesDirectErrorAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SchedulesDirectErrors";

    private static readonly string[] _names = ["token", "lineups", "lineups/USA-ERR-X", "schedules", "programs", "metadata/programs/"];

    private readonly AcceptanceApplicationFactory _factory;

    public SchedulesDirectErrorAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SchedulesDirectErrors_MatchRecording()
    {
        try
        {
            await RunAsync();
        }
        finally
        {
            foreach (var name in _names)
            {
                UpstreamStub.Answers.TryRemove("sd/" + name, out _);
            }
        }
    }

    private async Task RunAsync()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var tomorrow = DateTime.UtcNow.Date.AddDays(1).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        var answers = new System.Collections.Generic.Dictionary<string, string>
        {
            ["token"] = """{"code":0,"message":"OK","serverID":"acceptance","datetime":"2020-01-01T00:00:00Z","token":"errors-token"}""",
            ["lineups"] = """{"code":0,"serverID":"acceptance","lineups":[{"lineup":"USA-ERR-X","name":"Error Cable","transport":"Cable","location":"Testville","uri":"/20141201/lineups/USA-ERR-X"}]}""",
            ["lineups/USA-ERR-X"] = """{"map":[{"stationID":"2001","channel":"21"}],"stations":[{"stationID":"2001","name":"SD Error","callsign":"SDERR"}],"metadata":{"lineup":"USA-ERR-X","modified":"2020-01-01T00:00:00Z","transport":"Cable"}}""",
            ["schedules"] = $$"""[{"stationID":"2001","programs":[{"programID":"EP0000500001","airDateTime":"{{tomorrow}}","duration":3600,"md5":"e1"}]}]""",
            ["programs"] = """[{"programID":"EP0000500001","titles":[{"title120":"Error Drama"}],"episodeTitle150":"The First One","metadata":[{"Gracenote":{"season":1,"episode":1}}],"entityType":"Episode","showType":"Series","hasImageArtwork":true}]""",
            ["metadata/programs/"] = """[{"programID":"EP00005000","data":[{"width":"240","height":"360","uri":"assets/error-poster.jpg","size":"Md","aspect":"2x3","category":"Banner-L1","text":"yes","primary":"true","tier":"Series"}]}]""",
        };
        var queued = new ConcurrentDictionary<string, ConcurrentQueue<(HttpStatusCode Status, string Body)>>();
        foreach (var name in _names)
        {
            UpstreamStub.Answers["sd/" + name] = _ => queued.TryGetValue(name, out var queue) && queue.TryDequeue(out var answer)
                ? (answer.Status, Encoding.UTF8.GetBytes(answer.Body), answer.Body.StartsWith('{') || answer.Body.StartsWith('[') ? "application/json" : "text/plain")
                : (HttpStatusCode.OK, Encoding.UTF8.GetBytes(answers[name]), "application/json");
        }

        void Queue(string name, HttpStatusCode status, string body) => queued.GetOrAdd(name, _ => new()).Enqueue((status, body));

        string Requests()
        {
            var requests = _factory.Upstream.Requests.Where(r => r.Contains(" sd/", StringComparison.Ordinal)).Select(r => r.Replace(" sd/", " ", StringComparison.Ordinal)).ToList();
            _factory.Upstream.Requests.Clear();
            return requests.Count == 0 ? "none" : string.Join(", ", requests);
        }

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "sderrors-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(folder);
        var m3u = Path.Combine(folder, "channels.m3u");
        await File.WriteAllTextAsync(m3u, "#EXTM3U\n#EXTINF:-1 tvg-chno=\"21\",Tuner Twenty-One\nhttp://upstream.acceptance.test/live/twentyone.ts\n", token);
        using (await client.PostAsync(new Uri("/LiveTv/TunerHosts", UriKind.Relative), new StringContent(LiveTvGuide.TunerHostJson(m3u, "SD error tuner"), Encoding.UTF8, "application/json"), token))
        {
        }

        string? providerId = null;
        async Task SaveAsync(string title)
        {
            var id = providerId is null ? string.Empty : $"\"Id\":\"{providerId}\",";
            var json = $$"""{{{id}}"Type":"SchedulesDirect","Username":"errors","Password":"secret","ListingsId":"USA-ERR-X","Country":"USA","ZipCode":"12345","EnableAllTuners":true}""";
            _factory.Upstream.Requests.Clear();
            using var response = await client.PostAsync(new Uri("/LiveTv/ListingProviders?validateLogin=true&validateListings=true", UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            if (response.IsSuccessStatusCode && providerId is null)
            {
                providerId = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            }

            recorder.Note($"{title}: {(int)response.StatusCode}; requests {Requests()}");
        }

        async Task RefreshAsync(string title)
        {
            _factory.Upstream.Requests.Clear();
            var taskManager = _factory.Services.GetRequiredService<ITaskManager>();
            var worker = taskManager.ScheduledTasks.First(t => t.ScheduledTask is RefreshGuideScheduledTask);
            var started = DateTime.UtcNow;
            taskManager.CancelIfRunningAndQueue<RefreshGuideScheduledTask>();
            var deadline = DateTime.UtcNow.AddMinutes(5);
            while (worker.State != TaskState.Idle || worker.LastExecutionResult is null || worker.LastExecutionResult.StartTimeUtc < started)
            {
                Assert.True(DateTime.UtcNow < deadline, "The guide refresh did not finish within five minutes.");
                await Task.Delay(50, token);
            }

            var programs = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&fields=Overview", token))!["Items"]!.AsArray();
            var listed = programs.Select(p => $"{p!["Name"]}{(p["ImageTags"] is JsonObject tags && tags.Count > 0 ? " [" + string.Join("+", tags.Select(t => t.Key)) + "]" : string.Empty)}");
            recorder.Note($"{title}: {worker.LastExecutionResult.Status}; requests {Requests()}; programmes {(programs.Count == 0 ? "none" : string.Join(", ", listed))}");
        }

        await SaveAsync("add the provider");
        Queue("metadata/programs/", HttpStatusCode.OK, """[{"programID":"EP00005000","code":5002,"message":"Maximum image downloads."}]""");
        await RefreshAsync("refresh, the image limit reported inside a successful answer");
        await RefreshAsync("refresh while the image limit holds");
        Queue("schedules", HttpStatusCode.Forbidden, """{"code":4006,"message":"Token expired."}""");
        await RefreshAsync("refresh, the schedules answering an expired token once");
        Queue("schedules", HttpStatusCode.Forbidden, "Forbidden");
        await RefreshAsync("refresh, the schedules refused once without an error code");
        Queue("lineups/USA-ERR-X", HttpStatusCode.InternalServerError, "Internal Server Error");
        await RefreshAsync("refresh, the lineup answering a server error");

        Queue("token", HttpStatusCode.ServiceUnavailable, """{"code":3000,"message":"Service offline."}""");
        await SaveAsync("save the provider, the service offline");
        await RefreshAsync("refresh after the service was offline");
        Queue("token", HttpStatusCode.Forbidden, """{"code":4001,"message":"Account expired."}""");
        await SaveAsync("save the provider, the account expired");
        await RefreshAsync("refresh after the account error");
        await SaveAsync("save the provider again");
        await RefreshAsync("refresh after saving it");

        Queue("schedules", HttpStatusCode.BadRequest, """{"code":4100,"message":"Maximum schedule requests."}""");
        await RefreshAsync("refresh, the schedules answering the daily schedule limit");
        await RefreshAsync("refresh while the schedule limit holds");

        var cache = Directory.EnumerateFiles(_factory.Root, "sd-*-limit.txt", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal);
        recorder.Note("limit files: " + string.Join(", ", cache));

        recorder.Verify(Suite, "flow-schedules-direct-errors");
    }
}
