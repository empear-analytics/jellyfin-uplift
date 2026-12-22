using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Subtitles;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// When the server leaves out a video while downloading missing subtitles: a movie library that
/// skips videos whose audio is in the language asked for (movies with English audio, Swedish
/// audio, and an embedded English text subtitle), a series library that skips videos with an
/// embedded subtitle in that language (an episode with an English picture subtitle and one with
/// none), and a library whose only subtitle fetcher is disabled. The subtitles are downloaded
/// during the scan and by the scheduled task. Recorded: the subtitle files beside each video and
/// the searches the provider was asked for.
/// </summary>
/// <remarks>
/// The provider is <see cref="RemoteSubtitleAcceptanceTests.AcceptanceSubtitleProvider"/>, and the
/// probe results come from the stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/>.
/// </remarks>
public sealed class SubtitleSkipsAcceptanceTests : IClassFixture<SubtitleSkipsAcceptanceTests.SubtitleSkipsFactory>
{
    private const string Suite = "SubtitleSkips";

    private const string H264 = """{ "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "pix_fmt": "yuv420p", "r_frame_rate": "25/1" }""";

    private static readonly string[] _ownNames = ["English Audio", "Swedish Audio", "Text Subtitle", "Skipping Show", "Disabled Fetcher"];

    private readonly SubtitleSkipsFactory _factory;

    public SubtitleSkipsAcceptanceTests(SubtitleSkipsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SubtitleSkips_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "subtitle-skips-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        static string Audio(int index, string language)
            => $$"""{ "index": {{index}}, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "disposition": { "default": 1 }, "tags": { "language": "{{language}}" } }""";

        static string Subtitle(int index, string codec, string language)
            => $$"""{ "index": {{index}}, "codec_name": "{{codec}}", "codec_type": "subtitle", "tags": { "language": "{{language}}" } }""";

        void Media(string relative, params string[] streams)
        {
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""{ "streams": [ {{H264}}, {{string.Join(", ", streams)}} ], "format": { "format_name": "matroska,webm", "duration": "60" } }""");
        }

        Media("audio/English Audio (2020)/English Audio (2020).mkv", Audio(1, "eng"));
        Media("audio/Swedish Audio (2020)/Swedish Audio (2020).mkv", Audio(1, "swe"));
        Media("audio/Text Subtitle (2020)/Text Subtitle (2020).mkv", Audio(1, "swe"), Subtitle(2, "subrip", "eng"));
        Media("shows/Skipping Show/Season 1/Skipping Show S01E01.mkv", Audio(1, "swe"), Subtitle(2, "hdmv_pgs_subtitle", "eng"));
        Media("shows/Skipping Show/Season 1/Skipping Show S01E02.mkv", Audio(1, "swe"));
        Media("disabled/Disabled Fetcher (2020)/Disabled Fetcher (2020).mkv", Audio(1, "swe"));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Skips Audio", "movies", Path.Combine(root, "audio"));
        await OfflineLibraries.AddAsync(_factory, client, "Skips Embedded", "tvshows", Path.Combine(root, "shows"));
        await OfflineLibraries.AddAsync(_factory, client, "Skips Disabled", "movies", Path.Combine(root, "disabled"));

        async Task SetAsync(string name, Action<JsonObject> change)
        {
            var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == name)!;
            var options = folder["LibraryOptions"]!.AsObject();
            options["SubtitleDownloadLanguages"] = new JsonArray("eng");
            options["RequirePerfectSubtitleMatch"] = false;
            options["SaveSubtitlesWithMedia"] = true;
            change(options);
            var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), content, token);
            recorder.Note($"{name}: options set: {(int)response.StatusCode}");
        }

        await SetAsync("Skips Audio", o =>
        {
            o["SkipSubtitlesIfAudioTrackMatches"] = true;
            o["SkipSubtitlesIfEmbeddedSubtitlesPresent"] = false;
        });
        await SetAsync("Skips Embedded", o =>
        {
            o["SkipSubtitlesIfAudioTrackMatches"] = false;
            o["SkipSubtitlesIfEmbeddedSubtitlesPresent"] = true;
        });
        await SetAsync("Skips Disabled", o =>
        {
            o["SkipSubtitlesIfAudioTrackMatches"] = false;
            o["SkipSubtitlesIfEmbeddedSubtitlesPresent"] = false;
            o["DisabledSubtitleFetchers"] = new JsonArray("Acceptance Subtitles");
        });

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        NoteFiles("after the scan");

        foreach (var file in Directory.GetFiles(root, "*.srt", SearchOption.AllDirectories))
        {
            File.Delete(file);
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await RunTaskAsync("DownloadSubtitles");
        NoteFiles("after the downloaded files are deleted, the library scanned and the task run");

        recorder.Note("searches: " + string.Join(", ", RemoteSubtitleAcceptanceTests.AcceptanceSubtitleProvider.Searches
            .Where(s => _ownNames.Any(n => s.StartsWith(n, StringComparison.Ordinal)))
            .GroupBy(s => s, StringComparer.Ordinal)
            .Select(g => $"{g.Key} x{g.Count()}")
            .Order(StringComparer.Ordinal)));

        recorder.Verify(Suite, "flow-subtitle-skips");

        void NoteFiles(string title)
        {
            recorder.Note("-- " + title);
            foreach (var video in Directory.GetFiles(root, "*.mkv", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var stem = Path.GetFileNameWithoutExtension(video);
                var subtitles = Directory.GetFiles(Path.GetDirectoryName(video)!, stem + ".*.srt").Select(Path.GetFileName).Order(StringComparer.Ordinal);
                recorder.Note($"{Path.GetRelativePath(root, video).Replace('\\', '/')}: {string.Join(", ", subtitles.DefaultIfEmpty("no subtitle files"))}");
            }
        }

        async Task RunTaskAsync(string key)
        {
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
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with the subtitle provider of the remote subtitle suite added; its
    /// media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class SubtitleSkipsFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ISubtitleProvider, RemoteSubtitleAcceptanceTests.AcceptanceSubtitleProvider>());
        }
    }
#pragma warning restore CA1034
}
