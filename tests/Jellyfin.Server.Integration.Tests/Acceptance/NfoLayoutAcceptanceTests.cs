using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Where the NFO savers put their files, and the elements of their own they write: a DVD folder
/// movie, a Blu-ray folder movie, two movies that share a folder, a movie with an IMDb id in a
/// collection, a music video with artists and an album, a double episode, a special that airs
/// within a season, and an album with artists, album artists and numbered tracks on two discs. Each item
/// is edited, which saves its NFO file; the files are then listed with those elements.
/// </summary>
public sealed class NfoLayoutAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NfoLayouts";

    private static readonly string[] _tags = ["title", "id", "set", "artist", "album", "albumartist", "track", "episode", "episodenumberend", "season", "aired", "airsafter_season", "airsbefore_episode", "airsbefore_season", "displayepisode", "displayseason"];

    private readonly AcceptanceApplicationFactory _factory;

    public NfoLayoutAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NfoLayouts_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfolayouts-" + Path.GetFileName(_factory.Root));

        using (var response = await client.PostAsync(
            new Uri("/System/Configuration/xbmcmetadata", UriKind.Relative),
            new StringContent("""{"UserId":null,"ReleaseDateFormat":"yyyy-MM-dd","SaveImagePathsInNfo":false,"EnablePathSubstitution":false,"EnableExtraThumbsDuplication":false}""", Encoding.UTF8, "application/json"),
            token))
        {
            response.EnsureSuccessStatusCode();
        }

        OfflineLibraries.Write(root, "movies/Dvd Movie (2001)/VIDEO_TS/VIDEO_TS.IFO", "not real media");
        OfflineLibraries.Write(root, "movies/Dvd Movie (2001)/VIDEO_TS/VTS_01_1.VOB", "not real media");
        OfflineLibraries.Write(root, "movies/Blu Movie (2002)/BDMV/index.bdmv", "not real media");
        OfflineLibraries.Write(root, "movies/Blu Movie (2002)/BDMV/STREAM/00001.m2ts", "not real media");
        OfflineLibraries.Write(root, "movies/Set Movie (2005)/Set Movie (2005).mkv", "not real media");
        OfflineLibraries.Write(root, "movies/Set Movie (2005)/movie.nfo", "<movie><title>Set Movie</title><set><name>Acceptance Set</name></set></movie>");
        OfflineLibraries.Write(root, "mixed/Mixed One (2003).mkv", "not real media");
        OfflineLibraries.Write(root, "mixed/Mixed Two (2004).mkv", "not real media");
        OfflineLibraries.Write(root, "clips/Layout Clip (2006)/Layout Clip (2006).mkv", "not real media");
        OfflineLibraries.Write(root, "shows/Layout Show/Season 1/Layout Show S01E01-E02.mkv", "not real media");
        OfflineLibraries.Write(root, "shows/Layout Show/Season 1/Layout Show S01E03.mkv", "not real media");
        OfflineLibraries.Write(root, "shows/Layout Show/Specials/Layout Show S00E01.mkv", "not real media");
        OfflineLibraries.Write(root, "music/Layout Band/Layout Album/Disc 1/01 - First Song.mp3", "not real media");
        OfflineLibraries.Write(root, "music/Layout Band/Layout Album/Disc 1/02 - Second Song.mp3", "not real media");
        OfflineLibraries.Write(root, "music/Layout Band/Layout Album/Disc 2/01 - Third Song.mp3", "not real media");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Layout Movies", "movies", Path.Combine(root, "movies"), saveNfo: true);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Layout Mixed", "movies", Path.Combine(root, "mixed"), saveNfo: true);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Layout Clips", "musicvideos", Path.Combine(root, "clips"), saveNfo: true);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Layout Shows", "tvshows", Path.Combine(root, "shows"), saveNfo: true);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Layout Music", "music", Path.Combine(root, "music"), saveNfo: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await SeriesNames.SettleAsync(_factory, client, user, root);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,MusicVideo,Episode,MusicAlbum,Audio&fields=Path", token))!["Items"]!.AsArray()
            .Where(i => i!["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i!["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note("items: " + string.Join(", ", items.Select(i => $"{i!["Type"]} {i["Name"]}")));

        async Task EditAsync(string type, string name, Action<JsonObject> change)
        {
            var found = items.FirstOrDefault(i => i!["Type"]!.GetValue<string>() == type && i["Name"]!.GetValue<string>().StartsWith(name, StringComparison.Ordinal));
            if (found is null)
            {
                recorder.Note($"edit {type} {name}: not found");
                return;
            }

            var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{found["Id"]}?userId={user}", token))!.AsObject();
            change(item);
            using var response = await client.PostAsync(new Uri($"/Items/{found["Id"]}", UriKind.Relative), new StringContent(item.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"edit {type} {item["Name"]}: {(int)response.StatusCode}");
        }

        await _factory.WhileRefreshingAsync(async () =>
        {
            await EditAsync("Movie", "Dvd Movie", m => m["Overview"] = "A DVD folder.");
            await EditAsync("Movie", "Blu Movie", m => m["Overview"] = "A Blu-ray folder.");
            await EditAsync("Movie", "Mixed One", m => m["Overview"] = "Shares its folder.");
            await EditAsync("Movie", "Set Movie", m =>
            {
                m["Overview"] = "In a collection.";
                m["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0000005" };
            });
            await EditAsync("MusicVideo", "Layout Clip", m =>
            {
                m["Artists"] = new JsonArray("B Artist", "A Artist", " ");
                m["Album"] = "Clip Album";
            });
            await EditAsync("Episode", "Layout Show S01E01", m => m["Overview"] = "A double episode.");
            await EditAsync("Episode", "Layout Show S00E01", m =>
            {
                m["AirsBeforeSeasonNumber"] = 1;
                m["AirsBeforeEpisodeNumber"] = 3;
                m["AirsAfterSeasonNumber"] = 1;
                m["PremiereDate"] = "2019-02-03T00:00:00.0000000Z";
            });
            await EditAsync("Audio", "01 - First Song", m =>
            {
                m["IndexNumber"] = 1;
                m["ParentIndexNumber"] = 1;
            });
            await EditAsync("Audio", "02 - Second Song", m =>
            {
                m["IndexNumber"] = 2;
                m["ParentIndexNumber"] = 1;
            });
            await EditAsync("Audio", "01 - Third Song", m =>
            {
                m["IndexNumber"] = 1;
                m["ParentIndexNumber"] = 2;
                m["Name"] = "Third Song";
            });
            await EditAsync("MusicAlbum", "Layout Album", m =>
            {
                m["ArtistItems"] = new JsonArray(new JsonObject { ["Name"] = "Layout Band" }, new JsonObject { ["Name"] = "Guest Player" });
                m["AlbumArtists"] = new JsonArray(new JsonObject { ["Name"] = "Layout Band" });
            });
        });

        foreach (var nfo in Directory.EnumerateFiles(root, "*.nfo", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var document = XDocument.Parse(await File.ReadAllTextAsync(nfo, token));
            var elements = document.Root!.Elements()
                .Where(e => _tags.Contains(e.Name.LocalName))
                .Select(e => e.HasElements
                    ? $"{e.Name.LocalName}({string.Join(", ", e.Elements().Select(c => $"{c.Name.LocalName} {c.Value}"))})"
                    : $"{e.Name.LocalName} {e.Value}");
            recorder.Note($"{Path.GetRelativePath(root, nfo).Replace('\\', '/')} <{document.Root.Name.LocalName}>: {string.Join("; ", elements)}");
        }

        recorder.Verify(Suite, "flow-nfo-layouts");
    }
}
