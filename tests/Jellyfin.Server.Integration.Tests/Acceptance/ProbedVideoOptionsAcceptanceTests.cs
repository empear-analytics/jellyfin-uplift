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
/// What the library's options let the server take from what ffprobe reports for videos: music
/// videos with an album, artists, a year, a season number and a sort name in their tags; movies
/// with trailers whose tags carry titles, where the embedded titles are taken for the movies alone
/// or for the trailers too; and movies with embedded text and picture subtitles, in libraries that
/// allow only text subtitles, only picture subtitles, or none. Recorded: each video's name, sort
/// name, album, artists, year and numbers, and its streams.
/// </summary>
/// <remarks>
/// The probe results come from the stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/>.
/// </remarks>
public sealed class ProbedVideoOptionsAcceptanceTests : IClassFixture<ProbedVideoOptionsAcceptanceTests.ProbedVideoOptionsFactory>
{
    private const string Suite = "ProbedVideoOptions";

    private const string H264 = """{ "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "pix_fmt": "yuv420p", "r_frame_rate": "25/1" }""";
    private const string Aac = """{ "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000" }""";
    private const string Subtitles = """{ "index": 2, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "eng" } }, { "index": 3, "codec_name": "hdmv_pgs_subtitle", "codec_type": "subtitle", "tags": { "language": "swe" } }""";

    private readonly ProbedVideoOptionsFactory _factory;

    public ProbedVideoOptionsAcceptanceTests(ProbedVideoOptionsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ProbedVideoOptions_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "probed-options-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        void Media(string relative, string streams, string tags)
        {
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""{ "streams": [ {{streams}} ], "format": { "format_name": "matroska,webm", "duration": "120", "tags": { {{tags}} } } }""");
        }

        Media("musicvideos/Some Artist - Some Song.mkv", H264 + ", " + Aac, "\"title\": \"Embedded Song\", \"album\": \"Embedded Album\", \"artist\": \"First Artist; Second Artist\", \"date\": \"2019\", \"season_number\": \"2\", \"sort_name\": \"Song, Embedded\"");
        Media("musicvideos/Untagged Artist - Untagged Song.mkv", H264 + ", " + Aac, "\"comment\": \"no names here\"");

        foreach (var library in new[] { "movies-only", "extras-too" })
        {
            Media($"{library}/Titled Movie (2018)/Titled Movie (2018).mkv", H264 + ", " + Aac, "\"title\": \"The Embedded Movie Title\"");
            Media($"{library}/Titled Movie (2018)/trailers/First Trailer.mkv", H264, "\"title\": \"The Embedded Trailer Title\", \"date\": \"2030\"");
        }

        foreach (var library in new[] { "text-only", "pictures-only", "no-subtitles" })
        {
            Media($"{library}/Subtitled Movie (2017)/Subtitled Movie (2017).mkv", H264 + ", " + Aac + ", " + Subtitles, "\"encoder\": \"stand-in\"");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Options Music Videos", "musicvideos", Path.Combine(root, "musicvideos"));
        await OfflineLibraries.AddAsync(_factory, client, "Options Movies Only", "movies", Path.Combine(root, "movies-only"));
        await OfflineLibraries.AddAsync(_factory, client, "Options Extras Too", "movies", Path.Combine(root, "extras-too"));
        await OfflineLibraries.AddAsync(_factory, client, "Options Text Only", "movies", Path.Combine(root, "text-only"));
        await OfflineLibraries.AddAsync(_factory, client, "Options Pictures Only", "movies", Path.Combine(root, "pictures-only"));
        await OfflineLibraries.AddAsync(_factory, client, "Options No Subtitles", "movies", Path.Combine(root, "no-subtitles"));

        async Task SetAsync(string name, Action<JsonObject> change)
        {
            var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == name)!;
            var options = folder["LibraryOptions"]!.AsObject();
            change(options);
            var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), content, token);
            recorder.Note($"{name}: options set: {(int)response.StatusCode}");
        }

        await SetAsync("Options Music Videos", o => o["EnableEmbeddedTitles"] = true);
        await SetAsync("Options Movies Only", o =>
        {
            o["EnableEmbeddedTitles"] = true;
            o["EnableEmbeddedExtrasTitles"] = false;
        });
        await SetAsync("Options Extras Too", o =>
        {
            o["EnableEmbeddedTitles"] = true;
            o["EnableEmbeddedExtrasTitles"] = true;
        });
        await SetAsync("Options Text Only", o => o["AllowEmbeddedSubtitles"] = "AllowText");
        await SetAsync("Options Pictures Only", o => o["AllowEmbeddedSubtitles"] = "AllowImage");
        await SetAsync("Options No Subtitles", o => o["AllowEmbeddedSubtitles"] = "AllowNone");

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,MusicVideo&fields=Path,MediaStreams,ProductionYear,SortName&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var item in items)
        {
            await NoteAsync(item, Path.GetRelativePath(root, item["Path"]!.GetValue<string>()).Replace('\\', '/'));
            foreach (var extra in JsonNode.Parse(await client.GetStringAsync($"/Items/{item["Id"]}/LocalTrailers?userId={user}", token))!.AsArray().OfType<JsonObject>())
            {
                var full = JsonNode.Parse(await client.GetStringAsync($"/Items/{extra["Id"]}?userId={user}", token))!.AsObject();
                await NoteAsync(full, "  trailer " + Path.GetFileName(full["Path"]!.GetValue<string>()));
            }
        }

        Task NoteAsync(JsonObject item, string title)
        {
            recorder.Note($"-- {title}");
            recorder.Note($"{item["Type"]} \"{item["Name"]}\", sort \"{item["SortName"]}\", album {item["Album"]?.ToString() ?? "-"}, artists [{string.Join(", ", (item["Artists"] as JsonArray ?? []).Select(a => a!.ToString()))}], year {item["ProductionYear"]?.ToString() ?? "-"}, numbers {item["ParentIndexNumber"]?.ToString() ?? "-"}/{item["IndexNumber"]?.ToString() ?? "-"}");
            var streams = (item["MediaStreams"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(s => $"{s["Index"]} {s["Type"]} {s["Codec"]}{(s["Language"] is null ? string.Empty : " " + s["Language"])}");
            recorder.Note($"streams: {string.Join("; ", streams)}");
            return Task.CompletedTask;
        }

        recorder.Verify(Suite, "flow-probed-video-options");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class ProbedVideoOptionsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
