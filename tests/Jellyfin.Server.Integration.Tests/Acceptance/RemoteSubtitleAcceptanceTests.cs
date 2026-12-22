using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Lyrics;
using MediaBrowser.Model.Providers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for subtitles and lyrics from remote providers: searching, downloading,
/// reading a remote file, uploading a subtitle, the scheduled tasks that download missing ones,
/// and the activity log entries when a download fails.
/// </summary>
/// <remarks>
/// The server has no subtitle or lyric provider of its own, so this class runs a server with
/// one of each (<see cref="AcceptanceSubtitleProvider"/>, <see cref="AcceptanceLyricProvider"/>),
/// which answer by the language and the item's name. The providers are internal: the test
/// server loads this assembly's public types as plugins, and a public provider would be in
/// every suite's server. Their search logs are static, so only this suite's items are noted.
/// Set JELLYFIN_ACCEPTANCE_RECORD=1 to
/// (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class RemoteSubtitleAcceptanceTests : IClassFixture<RemoteSubtitleAcceptanceTests.ProviderFactory>
{
    private const string Suite = "RemoteSubtitles";

    private readonly ProviderFactory _factory;

    public RemoteSubtitleAcceptanceTests(ProviderFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task A_Subtitles_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var (root, ids) = await SetUpAsync(client);
        var film = ids["Film"];

        await recorder.SendAsync(HttpMethod.Get, $"/Items/{film}/RemoteSearch/Subtitles/eng");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{film}/RemoteSearch/Subtitles/eng?isPerfectMatch=true");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{film}/RemoteSearch/Subtitles/fre");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{film}/RemoteSearch/Subtitles/ger");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{film}/RemoteSearch/Subtitles/xx");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{Guid.NewGuid():N}/RemoteSearch/Subtitles/eng");

        var found = JsonNode.Parse(await client.GetStringAsync($"/Items/{film}/RemoteSearch/Subtitles/eng", token))!.AsArray();
        string Id(string name) => found.First(s => s!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();

        await recorder.SendAsync(HttpMethod.Get, $"/Providers/Subtitles/Subtitles/{Id("Good English")}");
        await recorder.SendAsync(HttpMethod.Get, $"/Providers/Subtitles/Subtitles/{Id("Broken English")}");
        await recorder.SendAsync(HttpMethod.Get, "/Providers/Subtitles/Subtitles/no-such-provider_x");

        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Items/{film}/RemoteSearch/Subtitles/{Id("Good English")}"));
        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Items/{film}/RemoteSearch/Subtitles/{Id("Forced English")}"));
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{film}/RemoteSearch/Subtitles/{Id("Broken English")}");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{Guid.NewGuid():N}/RemoteSearch/Subtitles/{Id("Good English")}");

        // An uploaded subtitle, and uploads that are refused.
        string Upload(string language, string format, string data, bool forced = false, bool hearingImpaired = false)
            => JsonSerializer.Serialize(new { Language = language, Format = format, IsForced = forced, IsHearingImpaired = hearingImpaired, Data = Convert.ToBase64String(Encoding.UTF8.GetBytes(data)) });
        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Videos/{film}/Subtitles", Upload("spa", "srt", "1\n00:00:01,000 --> 00:00:02,000\nHola\n", hearingImpaired: true)));
        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Videos/{film}/Subtitles", Upload("ita", "vtt", "WEBVTT\n\n00:01.000 --> 00:02.000\nCiao\n", forced: true)));
        await recorder.SendAsync(HttpMethod.Post, $"/Videos/{film}/Subtitles", Upload("eng", "exe", "nope"));
        await recorder.SendAsync(HttpMethod.Post, $"/Videos/{film}/Subtitles", Upload("eng", "../srt", "nope"));
        await recorder.SendAsync(HttpMethod.Post, $"/Videos/{Guid.NewGuid():N}/Subtitles", Upload("eng", "srt", "x"));
        recorder.Note("subtitle files beside the film: " + string.Join(", ", Directory.GetFiles(Path.Combine(root, "movies", "Film (2020)")).Select(Path.GetFileName).Where(f => !f!.EndsWith(".mkv", StringComparison.Ordinal)).Order(StringComparer.Ordinal)));

        // Deleting subtitles: the film's streams are not probed, so there is no external
        // subtitle stream to delete.
        await recorder.SendAsync(HttpMethod.Delete, $"/Videos/{film}/Subtitles/0");
        await recorder.SendAsync(HttpMethod.Delete, $"/Videos/{Guid.NewGuid():N}/Subtitles/0");

        // The task that downloads missing subtitles, for the languages the library asks for.
        await SetLibraryOptionsAsync(client, recorder, "Remote Movies", o =>
        {
            o["SubtitleDownloadLanguages"] = new JsonArray("eng", "fre", "ger");
            o["RequirePerfectSubtitleMatch"] = false;
            o["SkipSubtitlesIfAudioTrackMatches"] = false;
            o["SkipSubtitlesIfEmbeddedSubtitlesPresent"] = false;
            o["SaveSubtitlesWithMedia"] = true;
        });
        await RunTaskAsync(client, recorder, "DownloadSubtitles");
        await RunTaskAsync(client, recorder, "DownloadSubtitles");
        recorder.Note("subtitle files beside the films after the task: " + string.Join(", ", Directory.GetFiles(Path.Combine(root, "movies"), "*", SearchOption.AllDirectories).Select(Path.GetFileName).Where(f => !f!.EndsWith(".mkv", StringComparison.Ordinal)).Order(StringComparer.Ordinal)));
        recorder.Note("subtitle searches: " + string.Join(", ", AcceptanceSubtitleProvider.Searches.Where(s => s.Split('/')[0] is "Film (2020)" or "Other Film (2020)" or "Failing Film (2020)").Order(StringComparer.Ordinal)));

        await NoteFailuresAsync(client, recorder, "SubtitleDownloadFailure");
        recorder.Verify(Suite, "flow-subtitles");
    }

    [Fact]
    public async Task B_Lyrics_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var (root, ids) = await SetUpAsync(client);
        var song = ids["Found"];

        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{song}/RemoteSearch/Lyrics");
        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{ids["Missing"]}/RemoteSearch/Lyrics");
        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{ids["Failing"]}/RemoteSearch/Lyrics");
        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{Guid.NewGuid():N}/RemoteSearch/Lyrics");

        var found = JsonNode.Parse(await client.GetStringAsync($"/Audio/{song}/RemoteSearch/Lyrics", token))!.AsArray();
        var lyricId = found.First()!["Id"]!.GetValue<string>();
        var provider = lyricId.Split('_')[0];
        await recorder.SendAsync(HttpMethod.Get, $"/Providers/Lyrics/{lyricId}");
        await recorder.SendAsync(HttpMethod.Get, $"/Providers/Lyrics/{provider}_broken");
        await recorder.SendAsync(HttpMethod.Get, $"/Providers/Lyrics/{provider}_missing");
        await _factory.WhileRefreshingAsync(() => recorder.SendAsync(HttpMethod.Post, $"/Audio/{song}/RemoteSearch/Lyrics/{lyricId}"));
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{song}/RemoteSearch/Lyrics/{provider}_broken");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{song}/RemoteSearch/Lyrics/{provider}_missing");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{Guid.NewGuid():N}/RemoteSearch/Lyrics/{lyricId}");

        await SetLibraryOptionsAsync(client, recorder, "Remote Music", o => o["SaveLyricsWithMedia"] = true);
        await RunTaskAsync(client, recorder, "DownloadLyrics");
        recorder.Note("lyric files beside the songs after the task: " + string.Join(", ", Directory.GetFiles(Path.Combine(root, "music"), "*", SearchOption.AllDirectories).Select(Path.GetFileName).Where(f => !f!.EndsWith(".mp3", StringComparison.Ordinal)).Order(StringComparer.Ordinal)));
        recorder.Note("lyric searches: " + string.Join(", ", AcceptanceLyricProvider.Searches.Where(s => s.Split('/')[0] is "Found" or "Missing" or "Failing").Order(StringComparer.Ordinal)));

        await NoteFailuresAsync(client, recorder, "LyricDownloadFailure");
        recorder.Verify(Suite, "flow-lyrics");
    }

    private async Task<(string Root, Dictionary<string, string> Ids)> SetUpAsync(HttpClient client)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "remote-" + Path.GetFileName(_factory.Root));
        if (!Directory.Exists(root))
        {
            foreach (var name in new[] { "Film", "Other Film", "Failing Film" })
            {
                OfflineLibraries.Write(root, $"movies/{name} (2020)/{name} (2020).mkv", "not real media");
            }

            foreach (var name in new[] { "Found", "Missing", "Failing" })
            {
                OfflineLibraries.Write(root, $"music/Band/Record/{name}.mp3", "not real audio");
            }

            OfflineLibraries.DisableRemoteFetchers(_factory);
            await OfflineLibraries.AddAsync(_factory, client, "Remote Movies", "movies", Path.Combine(root, "movies"));
            await OfflineLibraries.AddAsync(_factory, client, "Remote Music", "music", Path.Combine(root, "music"));
            await _factory.ScanLibraryAsync();
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        }

        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Audio&fields=Path", token))!["Items"]!.AsArray();
        var ids = items
            .Where(i => i!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(i => Path.GetFileNameWithoutExtension(i!["Path"]!.GetValue<string>()).Replace(" (2020)", string.Empty, StringComparison.Ordinal), i => i!["Id"]!.GetValue<string>(), StringComparer.Ordinal);
        return (root, ids);
    }

    private static async Task SetLibraryOptionsAsync(HttpClient client, HttpRecorder recorder, string library, Action<JsonObject> change)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == library)!;
        var options = folder["LibraryOptions"]!.AsObject();
        change(options);
        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token);
        recorder.Note($"{library} options: {(int)response.StatusCode}");
    }

    private static async Task RunTaskAsync(HttpClient client, HttpRecorder recorder, string key)
    {
        var token = TestContext.Current.CancellationToken;
        var task = JsonNode.Parse(await client.GetStringAsync("/ScheduledTasks", token))!.AsArray().First(t => t!["Key"]!.GetValue<string>() == key)!;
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
                recorder.Note($"{key}: {state["LastExecutionResult"]!["Status"]}");
                return;
            }

            await Task.Delay(100, token);
        }

        recorder.Note($"{key}: did not finish");
    }

    private static async Task NoteFailuresAsync(HttpClient client, HttpRecorder recorder, string type)
    {
        await Task.Delay(300, TestContext.Current.CancellationToken);
        var entries = JsonNode.Parse(await client.GetStringAsync($"/System/ActivityLog/Entries?type={type}", TestContext.Current.CancellationToken))!["Items"]!.AsArray();
        recorder.Note($"activity log {type}: " + string.Join(" | ", entries.Select(e => $"{e!["Name"]} / {e["ShortOverview"]}").Order(StringComparer.Ordinal)));
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with a subtitle and a lyric provider added.
    /// </summary>
    public sealed class ProviderFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ISubtitleProvider, AcceptanceSubtitleProvider>();
                services.AddSingleton<ILyricProvider, AcceptanceLyricProvider>();
            });
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A subtitle provider: English finds three subtitles (one of them broken), French fails,
    /// German finds none; a film named Failing fails every download.
    /// </summary>
    internal sealed class AcceptanceSubtitleProvider : ISubtitleProvider
    {
        public static System.Collections.Concurrent.ConcurrentBag<string> Searches { get; } = [];

        public string Name => "Acceptance Subtitles";

        public IEnumerable<VideoContentType> SupportedMediaTypes => [VideoContentType.Movie, VideoContentType.Episode];

        public Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
        {
            Searches.Add($"{request.Name}/{request.Language}{(request.IsPerfectMatch ? "/perfect" : string.Empty)}");
            IEnumerable<RemoteSubtitleInfo> results = request.Language switch
            {
                "eng" =>
                [
                    Info(request.Name.StartsWith("Failing", StringComparison.Ordinal) ? "broken" : "good", "Good English", "eng", true),
                    Info("forced", "Forced English", "eng", false),
                    Info("broken", "Broken English", "eng", false),
                ],
                "fre" => throw new InvalidOperationException("The acceptance subtitle search fails in French."),
                _ => [],
            };
            return Task.FromResult(results);
        }

        public Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
        {
            if (id == "broken")
            {
                throw new HttpRequestException("The acceptance subtitle is gone.");
            }

            var text = "1\n00:00:01,000 --> 00:00:02,000\nHello\n";
            return Task.FromResult(new SubtitleResponse { Language = "eng", Format = "srt", IsForced = id == "forced", Stream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
        }

        private RemoteSubtitleInfo Info(string id, string name, string language, bool hashMatch)
            => new() { Id = id, Name = name, ProviderName = Name, ThreeLetterISOLanguageName = language, Format = "srt", Author = "Acceptance", Comment = "A test subtitle", CommunityRating = 4.5f, DownloadCount = 12, IsHashMatch = hashMatch, FrameRate = 23.976f };
    }

    /// <summary>
    /// A lyric provider: a song named Found has lyrics, Missing has none, Failing fails; the
    /// ids broken and missing fail and find nothing when fetched.
    /// </summary>
    internal sealed class AcceptanceLyricProvider : ILyricProvider
    {
        public static System.Collections.Concurrent.ConcurrentBag<string> Searches { get; } = [];

        public string Name => "Acceptance Lyrics";

        public Task<IEnumerable<RemoteLyricInfo>> SearchAsync(LyricSearchRequest request, CancellationToken cancellationToken)
        {
            Searches.Add($"{request.SongName}{(request.IsAutomated ? "/automated" : string.Empty)}");
            IEnumerable<RemoteLyricInfo> results = request.SongName switch
            {
                "Found" => [new RemoteLyricInfo { Id = "found", ProviderName = Name, Metadata = new LyricMetadata { Artist = "Band", Title = "Found", Album = "Record", Length = 1800000000 }, Lyrics = Lrc() }],
                "Failing" => throw new InvalidOperationException("The acceptance lyric search fails."),
                _ => [],
            };
            return Task.FromResult(results);
        }

        public Task<LyricResponse?> GetLyricsAsync(string id, CancellationToken cancellationToken)
            => id switch
            {
                "broken" => throw new HttpRequestException("The acceptance lyrics are gone."),
                "missing" => Task.FromResult<LyricResponse?>(null),
                _ => Task.FromResult<LyricResponse?>(Lrc()),
            };

        private static LyricResponse Lrc()
            => new() { Format = "lrc", Stream = new MemoryStream(Encoding.UTF8.GetBytes("[00:01.00]Found it\n[00:03.50]Found it again\n")) };
    }
}
