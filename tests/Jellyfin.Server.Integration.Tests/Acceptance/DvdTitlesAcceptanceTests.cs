using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// DVD folders whose title is split over several VOB files: the probe of a disc (the first VOB,
/// and the others' run times added), a disc with only menus, and a transcode of a disc, for which
/// the server writes a list of the VOB files for ffmpeg to join. Recorded: the movies' video types
/// and run times, what the stream request answers, and the list it wrote.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// transcodes run in the server's own transcode manager, as in
/// <see cref="TranscodeJobsAcceptanceTests"/>.
/// </remarks>
public sealed class DvdTitlesAcceptanceTests : IClassFixture<TranscodeJobsAcceptanceTests.TranscodeJobsFactory>
{
    private const string Suite = "DvdTitles";

    private readonly TranscodeJobsAcceptanceTests.TranscodeJobsFactory _factory;

    public DvdTitlesAcceptanceTests(TranscodeJobsAcceptanceTests.TranscodeJobsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DvdTitles_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "dvd-titles-" + Path.GetFileName(_factory.Root));

        static string Probe(int seconds) => $$"""
            { "streams": [
              { "index": 0, "codec_name": "mpeg2video", "codec_type": "video", "width": 720, "height": 576, "r_frame_rate": "25/1", "avg_frame_rate": "25/1", "pix_fmt": "yuv420p", "field_order": "tt" },
              { "index": 1, "codec_name": "ac3", "codec_type": "audio", "channels": 6, "sample_rate": "48000", "tags": { "language": "eng" } } ],
              "format": { "format_name": "mpeg", "duration": "{{seconds}}", "bit_rate": "6000000" } }
            """;

        void Vob(string disc, string name, int? seconds)
        {
            OfflineLibraries.Write(root, $"{disc}/VIDEO_TS/{name}", "an mpeg program stream");
            if (seconds is { } s)
            {
                OfflineLibraries.Write(root, $"{disc}/VIDEO_TS/{name}.probe.json", Probe(s));
            }
        }

        foreach (var name in new[] { "VIDEO_TS.VOB", "VTS_01_0.VOB" })
        {
            Vob("Long Disc (2001)", name, 30);
            Vob("Menu Only (2002)", name, 30);
        }

        OfflineLibraries.Write(root, "Long Disc (2001)/VIDEO_TS/VIDEO_TS.IFO", "an index");
        OfflineLibraries.Write(root, "Menu Only (2002)/VIDEO_TS/VIDEO_TS.IFO", "an index");
        Vob("Long Disc (2001)", "VTS_01_1.VOB", 600);
        Vob("Long Disc (2001)", "VTS_01_2.VOB", 600);
        Vob("Long Disc (2001)", "VTS_01_3.VOB", 300);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "DVD Titles", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaStreams,MediaSources", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var item in items)
        {
            var ticks = item["RunTimeTicks"]?.GetValue<long>();
            var streams = string.Join(", ", (item["MediaStreams"] as JsonArray ?? []).Select(s => $"{s!["Type"]} {s["Codec"]}"));
            recorder.Note($"{item["Name"]}: video type {item["VideoType"]?.ToString() ?? "-"}, run time {(ticks is null ? "-" : TimeSpan.FromTicks(ticks.Value).ToString())}, streams [{streams}]");
        }

        var concats = Path.Combine(_factory.Services.GetRequiredService<IApplicationPaths>().CachePath, "concat");
        foreach (var item in items)
        {
            var id = item["Id"]!.GetValue<string>();
            using var response = await client.GetAsync(new Uri($"/Videos/{id}/stream.mkv?mediaSourceId={id}&videoCodec=hevc&audioCodec=aac&playSessionId=dvd-{id}&deviceId=69420", UriKind.Relative), token);
            var body = await response.Content.ReadAsStringAsync(token);
            recorder.Note($"{item["Name"]}, transcoded: {(int)response.StatusCode}, {(response.IsSuccessStatusCode ? $"\"{body.Trim()}\"" : body.Length + " bytes")}");

            var concat = Directory.Exists(concats) ? Directory.GetFiles(concats, "*.concat").FirstOrDefault(f => Guid.Parse(Path.GetFileNameWithoutExtension(f)).Equals(Guid.Parse(id))) : null;
            if (concat is null)
            {
                recorder.Note($"{item["Name"]}, list of VOB files: none");
                continue;
            }

            var lines = (await File.ReadAllLinesAsync(concat, token))
                .Where(l => l.Length > 0)
                .Select(l => l.StartsWith("file '", StringComparison.Ordinal) ? "file '" + Path.GetFileName(l[6..^1]) + "'" : l);
            recorder.Note($"{item["Name"]}, list of VOB files: {string.Join(" | ", lines)}");

            // Asked for again, the list made before is used.
            using var again = await client.GetAsync(new Uri($"/Videos/{id}/stream.mkv?mediaSourceId={id}&videoCodec=hevc&audioCodec=aac&playSessionId=dvd-again-{id}&deviceId=69420", UriKind.Relative), token);
            recorder.Note($"{item["Name"]}, transcoded again: {(int)again.StatusCode}, \"{(await again.Content.ReadAsStringAsync(token)).Trim()}\"");
        }

        recorder.Verify(Suite, "flow-dvd-titles");
    }
}
