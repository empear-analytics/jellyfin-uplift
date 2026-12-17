using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model;
using MediaBrowser.Model.MediaSegments;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for media segments (intros, outros and the like): a segment provider run by
/// the extraction task, segments that stay the same, change, disappear or fail, reading them
/// with type filters, a library that disables the provider, and an item deleted with its
/// segments.
/// </summary>
/// <remarks>
/// The server has no segment provider of its own, so this class runs a server with one,
/// <see cref="AcceptanceSegmentProvider"/>, which answers by the item's name and by how often it
/// was asked. The provider is internal: the test server loads this assembly's public types as
/// plugins, and a public provider would be in every suite's server. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class MediaSegmentAcceptanceTests : IClassFixture<MediaSegmentAcceptanceTests.SegmentFactory>
{
    private const string Suite = "MediaSegments";

    private static readonly long _second = TimeSpan.FromSeconds(1).Ticks;

    private readonly SegmentFactory _factory;

    public MediaSegmentAcceptanceTests(SegmentFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Segments_MatchRecording()
    {
        // A rerun in the same process counts its own calls only.
        AcceptanceSegmentProvider.Calls.Clear();

        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "segments-" + Path.GetFileName(_factory.Root));
        var names = new[] { "Steady", "Changing", "Vanishing", "Empty", "Failing", "Unsupported" };
        foreach (var name in names)
        {
            OfflineLibraries.Write(root, $"{name} (2020)/{name} (2020).mkv", "not real media");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Segment Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray();
        var ids = names.ToDictionary(n => n, n => items.First(i => i!["Path"]!.GetValue<string>().StartsWith(Path.Combine(root, n + " (2020)"), StringComparison.Ordinal))!["Id"]!.GetValue<string>(), StringComparer.Ordinal);
        recorder.Note("names: " + string.Join(", ", items.Select(i => i!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal)));

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            foreach (var name in names)
            {
                var segments = JsonNode.Parse(await client.GetStringAsync($"/MediaSegments/{ids[name]}", token))!["Items"]!.AsArray();
                recorder.Note($"{name}: " + string.Join(", ", segments.Select(s => $"{s!["Type"]} {(long)s["StartTicks"]! / _second}-{(long)s["EndTicks"]! / _second}s")));
            }
        }

        await NoteAsync("before extraction");
        await RunTaskAsync(client, recorder);
        await NoteAsync("after the first extraction");
        await RunTaskAsync(client, recorder);
        await NoteAsync("after the second extraction");
        recorder.Note("provider calls: " + string.Join(", ", AcceptanceSegmentProvider.Calls.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key} {c.Value}")));

        await recorder.SendAsync(HttpMethod.Get, $"/MediaSegments/{ids["Steady"]}");
        await recorder.SendAsync(HttpMethod.Get, $"/MediaSegments/{ids["Steady"]}?includeSegmentTypes=Intro");
        await recorder.SendAsync(HttpMethod.Get, $"/MediaSegments/{ids["Steady"]}?includeSegmentTypes=Outro&includeSegmentTypes=Recap");
        await recorder.SendAsync(HttpMethod.Get, $"/MediaSegments/{ids["Steady"]}?includeSegmentTypes=NoSuchType");
        await recorder.SendAsync(HttpMethod.Get, $"/MediaSegments/{Guid.NewGuid():N}");

        // The library disables the provider: its segments are no longer served.
        await SetDisabledAsync(client, recorder, [AcceptanceSegmentProvider.ProviderName]);
        await recorder.SendAsync(HttpMethod.Get, $"/MediaSegments/{ids["Steady"]}");
        await RunTaskAsync(client, recorder);
        await SetDisabledAsync(client, recorder, []);
        await NoteAsync("provider enabled again");

        // Deleting an item deletes its segments.
        var steady = Guid.Parse(ids["Steady"]);
        var segmentManager = _factory.Services.GetRequiredService<IMediaSegmentManager>();
        recorder.Note($"Steady has segments before delete: {segmentManager.HasSegments(steady)}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Items/{ids["Steady"]}");
        recorder.Note($"Steady has segments after delete: {segmentManager.HasSegments(steady)}");
        await recorder.SendAsync(HttpMethod.Get, $"/MediaSegments/{ids["Steady"]}");

        recorder.Verify(Suite, "flow-segments");
    }

    private static async Task SetDisabledAsync(HttpClient client, HttpRecorder recorder, string[] disabled)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == "Segment Movies")!;
        var options = folder["LibraryOptions"]!.AsObject();
        options["DisabledMediaSegmentProviders"] = new JsonArray([.. disabled.Select(d => JsonValue.Create(d))]);
        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), token);
        recorder.Note($"disabled segment providers [{string.Join(", ", disabled)}]: {(int)response.StatusCode}");
    }

    private static async Task RunTaskAsync(HttpClient client, HttpRecorder recorder)
    {
        var token = TestContext.Current.CancellationToken;
        var task = JsonNode.Parse(await client.GetStringAsync("/ScheduledTasks", token))!.AsArray().First(t => t!["Key"]!.GetValue<string>() == "TaskExtractMediaSegments")!;
        var id = task["Id"]!.GetValue<string>();
        var before = task["LastExecutionResult"]?["EndTimeUtc"]?.GetValue<string>();
        using (await client.PostAsync(new Uri($"/ScheduledTasks/Running/{id}", UriKind.Relative), null, token))
        {
        }

        for (var attempt = 0; attempt < 600; attempt++)
        {
            var state = JsonNode.Parse(await client.GetStringAsync($"/ScheduledTasks/{id}", token))!;
            var end = state["LastExecutionResult"]?["EndTimeUtc"]?.GetValue<string>();
            if (state["State"]!.GetValue<string>() == "Idle" && end is not null && end != before)
            {
                recorder.Note($"segment extraction task: {state["LastExecutionResult"]!["Status"]}");
                return;
            }

            await Task.Delay(100, token);
        }

        recorder.Note("segment extraction task: did not finish");
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with <see cref="AcceptanceSegmentProvider"/> added.
    /// </summary>
    public sealed class SegmentFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<IMediaSegmentProvider, AcceptanceSegmentProvider>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A segment provider that answers by the movie's name: Steady always gives the same
    /// segments, Changing gives other ones each time, Vanishing gives none the second time,
    /// Empty never gives any, Failing throws, and Unsupported is not supported.
    /// </summary>
    internal sealed class AcceptanceSegmentProvider : IMediaSegmentProvider
    {
        public const string ProviderName = "Acceptance Segments";

        private readonly ILibraryManager _libraryManager;

        public AcceptanceSegmentProvider(ILibraryManager libraryManager)
        {
            _libraryManager = libraryManager;
        }

        public static ConcurrentDictionary<string, int> Calls { get; } = new(StringComparer.Ordinal);

        public string Name => ProviderName;

        public Task<IReadOnlyList<MediaSegmentDto>> GetMediaSegments(MediaSegmentGenerationRequest request, CancellationToken cancellationToken)
        {
            var name = (_libraryManager.GetItemById(request.ItemId)?.Name ?? "?").Split(' ')[0];
            var call = Calls.AddOrUpdate(name, 1, (_, n) => n + 1);
            IReadOnlyList<MediaSegmentDto> segments = name switch
            {
                "Steady" => [Segment(MediaSegmentType.Intro, 0, 30), Segment(MediaSegmentType.Outro, 3000, 3060), Segment(MediaSegmentType.Recap, 30, 45)],
                "Changing" => [Segment(MediaSegmentType.Intro, call * 10, (call * 10) + 20)],
                "Vanishing" => call == 1 ? [Segment(MediaSegmentType.Preview, 100, 110)] : [],
                "Failing" => throw new InvalidOperationException("The acceptance provider fails here."),
                _ => [],
            };
            return Task.FromResult(segments);
        }

        public ValueTask<bool> Supports(BaseItem item) => ValueTask.FromResult(!item.Name.StartsWith("Unsupported", StringComparison.Ordinal));

        public Task CleanupExtractedData(Guid itemId, CancellationToken cancellationToken) => Task.CompletedTask;

        private static MediaSegmentDto Segment(MediaSegmentType type, long start, long end)
            => new() { Type = type, StartTicks = start * _second, EndTicks = end * _second };
    }
}
