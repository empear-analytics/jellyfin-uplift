using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.IO;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The attachments (fonts) the server extracts before a transcode that burns in subtitles: all
/// at once when every attachment has a plain file name, one by one when one has not, none when
/// they were extracted before, and a failed extraction. Recorded: what each stream request
/// answers, and the files in the item's attachment folder afterwards.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// transcodes run in the server's own transcode manager, as in
/// <see cref="TranscodeJobsAcceptanceTests"/>.
/// </remarks>
public sealed class AttachmentFontsAcceptanceTests : IClassFixture<TranscodeJobsAcceptanceTests.TranscodeJobsFactory>
{
    private const string Suite = "AttachmentFonts";

    private readonly TranscodeJobsAcceptanceTests.TranscodeJobsFactory _factory;

    public AttachmentFontsAcceptanceTests(TranscodeJobsAcceptanceTests.TranscodeJobsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AttachmentFonts_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "attachment-fonts-" + Path.GetFileName(_factory.Root));

        void Movie(string name, string dump, string[] attachments, params string[] listed)
        {
            var relative = $"{name}/{name}.mkv";
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".dump", dump);
            OfflineLibraries.Write(root, relative + ".attachments", string.Concat(listed.Select(l => l + "\n")));
            var streams = string.Join(",\n", attachments.Select((a, i) =>
            {
                var parts = a.Split('|');
                return $$"""{ "index": {{3 + i}}, "codec_name": "{{parts[0]}}", "codec_type": "attachment", "tags": { "filename": "{{parts[1]}}", "mimetype": "{{parts[2]}}" } }""";
            }));
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""
                { "streams": [
                  { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1", "pix_fmt": "yuv420p", "profile": "High", "level": 41 },
                  { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" },
                  { "index": 2, "codec_name": "ass", "codec_type": "subtitle", "tags": { "language": "eng" } },
                  {{streams}} ],
                  "format": { "format_name": "matroska,webm", "duration": "60", "bit_rate": "4000000" } }
                """);
        }

        Movie("Fonts (2020)", "ok", ["ttf|font-a.ttf|font/ttf", "otf|font-b.otf|font/otf", "mjpeg|cover.jpg|image/jpeg"], "font-a.ttf", "font-b.otf");
        Movie("Odd Names (2020)", "ok", ["ttf|fonts/inner.ttf|font/ttf", "ttf|plain.ttf|font/ttf"]);
        Movie("Failing Fonts (2020)", "fail", ["ttf|font-c.ttf|font/ttf"], "font-c.ttf");
        Movie("Unlisted Fonts (2020)", "ok", ["ttf|font-d.ttf|font/ttf"]);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Attachment Fonts", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaSources", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => m["Name"]!.GetValue<string>(), m => m, StringComparer.Ordinal);
        foreach (var (name, item) in items.OrderBy(i => i.Key, StringComparer.Ordinal))
        {
            var attachments = item["MediaSources"]![0]!["MediaAttachments"] as JsonArray ?? [];
            recorder.Note($"{name}: attachments {string.Join(", ", attachments.Select(a => $"{a!["Index"]} {a["Codec"]} {a["FileName"]}"))}");
        }

        var paths = _factory.Services.GetRequiredService<IPathManager>();

        async Task StreamAsync(string title, string name, string session)
        {
            var id = items[name]["Id"]!.GetValue<string>();
            using var response = await client.GetAsync(new Uri($"/Videos/{id}/stream.mkv?mediaSourceId={id}&videoCodec=hevc&audioCodec=aac&subtitleStreamIndex=2&subtitleMethod=Encode&playSessionId={session}&deviceId=69420", UriKind.Relative), token);
            var body = await response.Content.ReadAsStringAsync(token);
            var folder = paths.GetAttachmentFolderPath(id);
            var files = folder is not null && Directory.Exists(folder)
                ? Directory.GetFiles(folder).Select(f => $"{Path.GetFileName(f)} \"{File.ReadAllText(f).Trim()}\"").Order(StringComparer.Ordinal).ToList()
                : [];
            recorder.Note($"{title}: {(int)response.StatusCode}, {(response.IsSuccessStatusCode ? $"\"{body.Trim()}\"" : body.Length + " bytes")}; attachment folder: {(folder is not null && Directory.Exists(folder) ? "[" + string.Join(", ", files) + "]" : "none")}");
        }

        await StreamAsync("Fonts, burnt-in subtitles", "Fonts (2020)", "fonts");
        await StreamAsync("Fonts, again", "Fonts (2020)", "fonts-again");
        await StreamAsync("Odd Names, burnt-in subtitles", "Odd Names (2020)", "odd");
        await StreamAsync("Failing Fonts, burnt-in subtitles", "Failing Fonts (2020)", "failing");
        await StreamAsync("Unlisted Fonts, burnt-in subtitles", "Unlisted Fonts (2020)", "unlisted");

        recorder.Verify(Suite, "flow-attachment-fonts");
    }
}
