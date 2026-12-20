using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Subtitles served from the streams inside a movie (SubRip, ASS, mov_text and PGS), which the
/// server first extracts with ffmpeg, and from files next to it (UTF-8 and Latin-1 SubRip, and
/// ASS), each asked for as SubRip, WebVTT and ASS; and the same for a movie whose extraction
/// fails and one whose extraction writes empty files.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// stand-in ffmpeg writes a one-line subtitle naming the stream it extracted.
/// </remarks>
public sealed class SubtitleExtractionAcceptanceTests : IClassFixture<SubtitleExtractionAcceptanceTests.SubtitleExtractionFactory>
{
    private const string Suite = "SubtitleExtraction";

    private readonly SubtitleExtractionFactory _factory;

    public SubtitleExtractionAcceptanceTests(SubtitleExtractionFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SubtitleExtraction_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "subtitles-" + Path.GetFileName(_factory.Root));

        const string Streams = """
            { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720 },
            { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2 },
            { "index": 2, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "eng", "title": "Embedded SubRip" } },
            { "index": 3, "codec_name": "ass", "codec_type": "subtitle", "tags": { "language": "jpn", "title": "Embedded ASS" } },
            { "index": 4, "codec_name": "mov_text", "codec_type": "subtitle", "tags": { "language": "spa", "title": "Embedded mov_text" } },
            { "index": 5, "codec_name": "hdmv_pgs_subtitle", "codec_type": "subtitle", "tags": { "language": "ger", "title": "Embedded PGS" } }
            """;

        void Movie(string name, string mode)
        {
            var relative = $"{name}/{name}.mkv";
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".subs", mode);
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""{ "streams": [ {{Streams}} ], "format": { "format_name": "matroska,webm", "duration": "60" } }""");
        }

        void External(string name, string suffix, byte[] content, string codec, string language)
        {
            var relative = $"{name}/{name}.{suffix}";
            OfflineLibraries.Write(root, relative, content);
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""{ "streams": [ { "index": 0, "codec_name": "{{codec}}", "codec_type": "subtitle", "tags": { "language": "{{language}}" } } ], "format": { "format_name": "{{codec}}" } }""");
        }

        Movie("Extracted (2020)", "ok");
        External("Extracted (2020)", "en.srt", Encoding.UTF8.GetBytes("1\n00:00:03,000 --> 00:00:04,000\nAn external line, café\n"), "subrip", "eng");
        External("Extracted (2020)", "fr.srt", Encoding.Latin1.GetBytes("1\n00:00:05,000 --> 00:00:06,000\nUne ligne extérieure, très française, déjà là, à côté\n\n2\n00:00:07,000 --> 00:00:08,000\nÉcoutez, élève, où êtes-vous?\n"), "subrip", "fre");
        External("Extracted (2020)", "de.ass", Encoding.UTF8.GetBytes("[Script Info]\nScriptType: v4.00+\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: 0,0:00:09.00,0:00:10.00,Default,,0,0,0,,Eine externe Zeile\n"), "ass", "ger");
        Movie("Failing (2021)", "fail");
        Movie("Empty (2022)", "empty");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Subtitle Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaStreams", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var movie in movies)
        {
            var id = movie["Id"]!.GetValue<string>();
            recorder.Note($"-- {movie["Name"]}");
            foreach (var stream in (movie["MediaStreams"] as JsonArray ?? []).OfType<JsonObject>().Where(s => s["Type"]!.GetValue<string>() == "Subtitle"))
            {
                var index = stream["Index"]!.GetValue<int>();
                recorder.Note($"stream {index}: {stream["DisplayTitle"]}, codec {stream["Codec"]}, external {stream["IsExternal"]}, text {stream["IsTextSubtitleStream"]}, external stream {stream["SupportsExternalStream"]}");
                foreach (var format in new[] { "srt", "vtt", "ass" })
                {
                    using var response = await client.GetAsync(new Uri($"/Videos/{id}/{id}/Subtitles/{index}/0/Stream.{format}", UriKind.Relative), token);
                    var body = await response.Content.ReadAsStringAsync(token);
                    var shown = response.IsSuccessStatusCode
                        ? string.Join(" | ", body.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("Style:", StringComparison.Ordinal) && !l.StartsWith("Format:", StringComparison.Ordinal) && !l.StartsWith(';')))
                        : body.Length + " bytes";
                    recorder.Note($"  as {format}: {(int)response.StatusCode}, {shown}");
                }
            }
        }

        recorder.Verify(Suite, "flow-subtitle-extraction");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class SubtitleExtractionFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
