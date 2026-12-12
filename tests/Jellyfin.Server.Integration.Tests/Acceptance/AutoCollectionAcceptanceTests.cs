using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for collections made automatically from the sets named in movies' NFO
/// files: a set of several movies, a set of one (no collection), a set whose collection already
/// exists, a movie in two versions, and a movie added to a set later.
/// </summary>
/// <remarks>
/// A class of its own, with a movie library of its own that adds movies to collections. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class AutoCollectionAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "AutoCollections";

    private readonly AcceptanceApplicationFactory _factory;

    public AutoCollectionAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AutoCollections_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "autocollections-" + Path.GetFileName(_factory.Root));

        void Movie(string folder, string? set, params string[] files)
        {
            foreach (var file in files.Length == 0 ? [folder + ".mkv"] : files)
            {
                OfflineLibraries.Write(root, $"{folder}/{file}", "not real media");
            }

            var setElement = set is null ? string.Empty : $"<set><name>{set}</name></set>";
            OfflineLibraries.Write(root, $"{folder}/movie.nfo", $"<movie><title>{folder[..folder.IndexOf(" (", StringComparison.Ordinal)]}</title><year>{folder[^5..^1]}</year>{setElement}</movie>");
        }

        Movie("Saga One (2001)", "Saga");
        Movie("Saga Two (2003)", "Saga");
        Movie("Saga Three (2005)", "Saga");
        Movie("Lonely (2002)", "Solo Set");
        Movie("Joiner (2004)", "Existing Set");
        Movie("Versions (2006)", "Versions Set", "Versions (2006) - 1080p.mkv", "Versions (2006) - 720p.mkv");
        Movie("Versions Partner (2007)", "Versions Set");
        Movie("No Set (2008)", null);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        using (await client.PostAsync(new Uri("/Collections?name=Existing%20Set", UriKind.Relative), null, token))
        {
        }

        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await OfflineLibraries.AddAsync(_factory, client, "Auto Collection Movies", "movies", root, automaticCollections: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var sets = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=BoxSet&collapseBoxSetItems=false", token))!["Items"]!.AsArray();
            foreach (var set in sets.OrderBy(s => s!["Name"]!.GetValue<string>(), StringComparer.Ordinal))
            {
                var children = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={set!["Id"]}", token))!["Items"]!.AsArray();
                recorder.Note($"{set["Name"]}: {string.Join(", ", children.Select(c => c!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal))}");
            }

            var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaSources&sortBy=SortName", token))!["Items"]!.AsArray();
            recorder.Note("movies: " + string.Join(", ", movies.Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal)).Select(m => $"{m!["Name"]} ({m["MediaSources"]?.AsArray().Count} sources)")));
        }

        await NoteAsync("after the first scan");

        // A movie added to the saga, one to the lonely set, and a rescan.
        Movie("Saga Four (2009)", "Saga");
        Movie("Lonely Too (2010)", "Solo Set");
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteAsync("after adding movies and scanning again");

        recorder.Verify(Suite, "flow-auto-collections");
    }
}
