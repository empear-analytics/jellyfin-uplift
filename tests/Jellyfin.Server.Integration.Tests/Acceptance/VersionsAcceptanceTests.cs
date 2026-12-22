using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Movies with versions of their own, rescanned as their files come and go: a version with a
/// higher resolution added (it becomes the primary and the old primary one of its versions), that
/// version removed again (the next one takes over), a version removed, and versions without a
/// resolution, where a file that sorts first is added and the primary's file removed. The played
/// state and favourites of the primary are followed across the changes. After each change the
/// library is scanned until it settles.
/// </summary>
public sealed class VersionsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Versions";

    private readonly AcceptanceApplicationFactory _factory;

    public VersionsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Versions_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "versions-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "Versions (2021)/Versions (2021) - 720p.mkv");
        OfflineLibraries.Write(root, "Versions (2021)/Versions (2021) - 1080p.mkv");
        OfflineLibraries.Write(root, "Cuts (2019)/Cuts (2019) - Directors Cut.mkv");
        OfflineLibraries.Write(root, "Cuts (2019)/Cuts (2019) - Theatrical.mkv");
        OfflineLibraries.Write(root, "Single (2018)/Single (2018).mkv");
        await OfflineLibraries.AddAsync(_factory, client, "Version Movies", "movies", root);
        await _factory.ScanLibraryAsync();

        // Ids are shown as the letter of the first listing they appeared in, so a kept id shows.
        var labels = new Dictionary<string, string>();
        string Label(string id)
        {
            if (!labels.TryGetValue(id, out var label))
            {
                label = ((char)('A' + labels.Count)).ToString();
                labels[id] = label;
            }

            return label;
        }

        string Relative(JsonNode? path) => path is null ? "-" : Path.GetRelativePath(root, path.GetValue<string>()).Replace('\\', '/');

        async Task<JsonArray> MoviesAsync()
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&sortBy=SortName&fields=Path,MediaSources", token))!["Items"]!.AsArray();

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            foreach (var movie in await MoviesAsync())
            {
                var data = movie!["UserData"]!;
                recorder.Note($"{movie["Name"]} [{Label(movie["Id"]!.GetValue<string>())}] at {Relative(movie["Path"])}: played {data["Played"]}, favourite {data["IsFavorite"]}");
                foreach (var source in movie["MediaSources"]!.AsArray())
                {
                    recorder.Note($"  version {source!["Name"]} [{Label(source["Id"]!.GetValue<string>())}] at {Relative(source["Path"])}");
                }
            }

            var all = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&limit=0", token))!["TotalRecordCount"];
            recorder.Note($"movies listed: {all}");
        }

        // After files are removed, a replaced primary can stay listed with its removed file (a
        // finding), so the library is scanned until no listed version is missing and two listings
        // agree, six times at most.
        async Task SettleAsync()
        {
            var previous = string.Empty;
            for (var scan = 0; scan < 6; scan++)
            {
                await _factory.ScanLibraryAsync();
                var movies = await MoviesAsync();
                var listing = movies.ToJsonString();
                var missing = movies.SelectMany(m => m!["MediaSources"]!.AsArray()).Any(v => !File.Exists(v!["Path"]!.GetValue<string>()));
                if (!missing && listing == previous)
                {
                    return;
                }

                previous = listing;
            }
        }

        await NoteAsync("scanned");

        // The primaries are marked played and favourite.
        foreach (var movie in await MoviesAsync())
        {
            var id = movie!["Id"]!.GetValue<string>();
            using (await client.PostAsync(new Uri($"/UserPlayedItems/{id}?userId={user}", UriKind.Relative), null, token))
            {
            }

            using (await client.PostAsync(new Uri($"/UserFavoriteItems/{id}?userId={user}", UriKind.Relative), null, token))
            {
            }
        }

        await NoteAsync("primaries played and favourite");

        OfflineLibraries.Write(root, "Versions (2021)/Versions (2021) - 2160p.mkv");
        await SettleAsync();
        await NoteAsync("a 2160p version added");

        // Which of the versions are listed right after this scan varies from run to run; the
        // replaced primary, with its removed file, is listed every time.
        var removed = Path.Combine(root, "Versions (2021)", "Versions (2021) - 2160p.mkv");
        File.Delete(removed);
        await _factory.ScanLibraryAsync();
        var stale = (await MoviesAsync()).Any(m => m!["Path"]?.GetValue<string>() == removed);
        recorder.Note($"-- the 2160p version removed again: the replaced primary still listed with its removed file: {stale}");

        File.Delete(Path.Combine(root, "Versions (2021)", "Versions (2021) - 720p.mkv"));
        await SettleAsync();
        await NoteAsync("the 720p version removed");

        OfflineLibraries.Write(root, "Cuts (2019)/Cuts (2019) - Anniversary Cut.mkv");
        await SettleAsync();
        await NoteAsync("a cut that sorts first added");

        File.Delete(Path.Combine(root, "Cuts (2019)", "Cuts (2019) - Anniversary Cut.mkv"));
        File.Delete(Path.Combine(root, "Cuts (2019)", "Cuts (2019) - Directors Cut.mkv"));
        await SettleAsync();
        await NoteAsync("the first two cuts removed");

        OfflineLibraries.Write(root, "Single (2018)/Single (2018) - 480p.mkv");
        OfflineLibraries.Write(root, "Single (2018)/Single (2018) - 4K.mkv");
        await SettleAsync();
        await NoteAsync("versions added to a single movie");

        recorder.Verify(Suite, "flow-versions");
    }
}
