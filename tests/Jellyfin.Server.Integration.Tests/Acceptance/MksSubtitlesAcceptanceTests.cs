using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Subtitles from Matroska subtitle files (.mks) beside a movie: the scan takes each stream of
/// the file (as ffprobe reports it) as an external subtitle; the server extracts them all with
/// one ffmpeg call when one is asked for, as text or converted; it extracts the one to burn in,
/// and the file's fonts, before a transcode; and an .mks file whose extraction fails. Recorded:
/// the movies' subtitle streams, what each request answers, and the start of each subtitle.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// transcodes run in the server's own transcode manager, as in
/// <see cref="TranscodeJobsAcceptanceTests"/>.
/// </remarks>
public sealed class MksSubtitlesAcceptanceTests : IClassFixture<TranscodeJobsAcceptanceTests.TranscodeJobsFactory>
{
    private const string Suite = "MksSubtitles";

    private const string MovieProbe = """
        { "streams": [
          { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1", "pix_fmt": "yuv420p", "profile": "High", "level": 41 },
          { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" } ],
          "format": { "format_name": "matroska,webm", "duration": "60", "bit_rate": "4000000" } }
        """;

    private const string MksProbe = """
        { "streams": [
          { "index": 0, "codec_name": "ass", "codec_type": "subtitle", "tags": { "language": "eng", "title": "Styled" } },
          { "index": 1, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "fre" } },
          { "index": 2, "codec_name": "ttf", "codec_type": "attachment", "tags": { "filename": "styled.ttf", "mimetype": "font/ttf" } } ],
          "format": { "format_name": "matroska,webm", "duration": "60" } }
        """;

    private readonly TranscodeJobsAcceptanceTests.TranscodeJobsFactory _factory;

    public MksSubtitlesAcceptanceTests(TranscodeJobsAcceptanceTests.TranscodeJobsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MksSubtitles_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "mks-" + Path.GetFileName(_factory.Root));

        void Movie(string name, string? subs)
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
            OfflineLibraries.Write(root, $"{name}/{name}.mkv.probe.json", MovieProbe);
            OfflineLibraries.Write(root, $"{name}/{name}.mks");
            OfflineLibraries.Write(root, $"{name}/{name}.mks.probe.json", MksProbe);
            OfflineLibraries.Write(root, $"{name}/{name}.mks.dump", "ok");
            OfflineLibraries.Write(root, $"{name}/{name}.mks.attachments", "styled.ttf\n");
            if (subs is not null)
            {
                OfflineLibraries.Write(root, $"{name}/{name}.mks.subs", subs);
            }
        }

        Movie("Matroska Subs (2020)", null);
        Movie("Broken Matroska Subs (2020)", "fail");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Matroska Subtitles", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaStreams", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var item in items)
        {
            var subtitles = (item["MediaStreams"] as JsonArray ?? []).Where(s => s!["Type"]!.GetValue<string>() == "Subtitle");
            recorder.Note($"{item["Name"]}: subtitles {string.Join(", ", subtitles.Select(s => $"{s!["Index"]} {s["Codec"]} {s["Language"]?.ToString() ?? "-"} external {s["IsExternal"]} {Path.GetFileName(s["Path"]?.GetValue<string>() ?? "-")}"))}");
        }

        async Task GetAsync(string title, string url)
        {
            using var response = await client.GetAsync(new Uri(url, UriKind.Relative), token);
            var body = await response.Content.ReadAsStringAsync(token);
            var shown = response.IsSuccessStatusCode
                ? "\"" + string.Join(" | ", body.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.Contains("Line from", StringComparison.Ordinal) || l.StartsWith("transcoded", StringComparison.Ordinal))) + "\""
                : body.Length + " bytes";
            recorder.Note($"{title}: {(int)response.StatusCode}, {response.Content.Headers.ContentType?.ToString() ?? "-"}, {shown}");
        }

        foreach (var item in items)
        {
            var name = item["Name"]!.GetValue<string>();
            var id = item["Id"]!.GetValue<string>();
            var subtitles = (item["MediaStreams"] as JsonArray ?? []).Where(s => s!["Type"]!.GetValue<string>() == "Subtitle").Select(s => s!["Index"]!.GetValue<int>()).ToList();
            foreach (var index in subtitles)
            {
                await GetAsync($"{name}, subtitle {index} as srt", $"/Videos/{id}/{id}/Subtitles/{index}/Stream.srt");
                await GetAsync($"{name}, subtitle {index} as ass", $"/Videos/{id}/{id}/Subtitles/{index}/Stream.ass");
            }

            if (subtitles.Count > 0)
            {
                await GetAsync($"{name}, burnt in", $"/Videos/{id}/stream.mkv?mediaSourceId={id}&videoCodec=hevc&audioCodec=aac&subtitleStreamIndex={subtitles[0]}&subtitleMethod=Encode&playSessionId=mks-{subtitles[0]}&deviceId=69420");
            }
        }

        recorder.Verify(Suite, "flow-mks-subtitles");
    }
}
