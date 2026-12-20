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
/// Episode numbers read from the files' own tags: in a library that reads embedded episode
/// information, episodes whose file names carry no numbers are given them by ffprobe's tags
/// (season and episode number, and the show's name), only where the file is an MP4: an MP4 with
/// all three tags, one with only an episode number, one ffprobe cannot read, and a Matroska file
/// with the same tags. The same files in a library that does not read embedded information.
/// The series are refreshed once after the scan. Also the series' child counts. Recorded: each episode's numbers and series name, and the
/// series with its counts.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// probe of each file is a JSON file beside it.
/// </remarks>
public sealed class EmbeddedEpisodeInfoAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "EmbeddedEpisodeInfo";

    private readonly AcceptanceApplicationFactory _factory;

    public EmbeddedEpisodeInfoAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EmbeddedEpisodeInfo_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "embeddedepisodes-" + Path.GetFileName(_factory.Root));

        static string Probe(string format, string tags) => $$"""
            { "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720, "r_frame_rate": "24/1", "avg_frame_rate": "24/1" } ],
              "format": { "format_name": "{{format}}", "duration": "1200", "tags": { {{tags}} } } }
            """;

        foreach (var library in new[] { "reading", "plain" })
        {
            void Episode(string file, string? probe)
            {
                var relative = $"{library}/Tagged Show/Season 1/{file}";
                OfflineLibraries.Write(root, relative);
                if (probe is not null)
                {
                    OfflineLibraries.Write(root, relative + ".probe.json", probe);
                }
            }

            const string Mp4 = "mp4";
            Episode("Mystery.mp4", Probe(Mp4, "\"season_number\": \"3\", \"episode_sort\": \"7\", \"show\": \"Show From Tags\""));
            Episode("Puzzle.mp4", Probe(Mp4, "\"episode_sort\": \"8\""));
            Episode("Broken.mp4", null);
            Episode("Riddle.mkv", Probe("matroska,webm", "\"season_number\": \"3\", \"episode_sort\": \"9\", \"show\": \"Show From Tags\""));
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Embedded Reading", "tvshows", Path.Combine(root, "reading"));
        await OfflineLibraries.AddAsync(_factory, client, "Embedded Plain", "tvshows", Path.Combine(root, "plain"));
        foreach (var (name, read) in new[] { ("Embedded Reading", true), ("Embedded Plain", false) })
        {
            var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == name)!;
            var options = folder["LibraryOptions"]!.AsObject();
            options["EnableEmbeddedEpisodeInfos"] = read;
            var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
            using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"{name}: reads embedded episode information {read}: {(int)response.StatusCode}");
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        // Once probed, each episode's container is known; a refresh reads the tags again.
        foreach (var series in JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Series&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(s => s["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(s => s["Path"]!.GetValue<string>(), StringComparer.Ordinal))
        {
            await _factory.WhileRefreshingAsync(async () =>
            {
                using var response = await client.PostAsync(new Uri($"/Items/{series["Id"]}/Refresh?metadataRefreshMode=FullRefresh&recursive=true", UriKind.Relative), null, token);
                recorder.Note($"refresh of a series: {(int)response.StatusCode}");
            });
        }

        foreach (var library in new[] { "reading", "plain" })
        {
            var folder = Path.Combine(root, library);
            recorder.Note($"-- {library}");
            var series = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Series&fields=Path,ChildCount,RecursiveItemCount", token))!["Items"]!.AsArray()
                .OfType<JsonObject>()
                .Where(s => s["Path"]!.GetValue<string>().StartsWith(folder, StringComparison.Ordinal))
                .ToList();
            foreach (var show in series)
            {
                recorder.Note($"series {show["Name"]}: children {show["ChildCount"]?.ToString() ?? "-"}, recursive items {show["RecursiveItemCount"]?.ToString() ?? "-"}");
            }

            var episodes = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Episode&fields=Path", token))!["Items"]!.AsArray()
                .OfType<JsonObject>()
                .Where(e => e["Path"]!.GetValue<string>().StartsWith(folder, StringComparison.Ordinal))
                .Select(e => $"{Path.GetFileName(e["Path"]!.GetValue<string>())}: \"{e["Name"]}\", season {e["ParentIndexNumber"]?.ToString() ?? "-"}, episode {e["IndexNumber"]?.ToString() ?? "-"}, series {e["SeriesName"]?.ToString() ?? "-"}, container {e["Container"]?.ToString() ?? "-"}, season item {e["SeasonName"]?.ToString() ?? "-"}")
                .Order(StringComparer.Ordinal);
            foreach (var episode in episodes)
            {
                recorder.Note(episode);
            }
        }

        recorder.Verify(Suite, "flow-embedded-episode-info");
    }
}
