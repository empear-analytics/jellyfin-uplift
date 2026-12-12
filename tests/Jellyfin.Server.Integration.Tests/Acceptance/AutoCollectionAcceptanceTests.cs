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

        // Set and id forms of movie.nfo (a set needs two movies to become a collection): a set given as bare text, a blank set, a set whose name
        // follows another element, a set with its TMDB collection id, and ids given as attributes
        // of <id> or as its content.
        void RawMovie(string folder, string nfoBody)
        {
            OfflineLibraries.Write(root, $"{folder}/{folder}.mkv", "not real media");
            OfflineLibraries.Write(root, $"{folder}/movie.nfo", $"<movie><title>{folder[..folder.IndexOf(" (", StringComparison.Ordinal)]}</title>{nfoBody}</movie>");
        }

        RawMovie("Bare (2011)", "<set>Bare Text Set</set>");
        RawMovie("Blank (2012)", "<set>   </set>");
        RawMovie("Deep (2013)", "<set><extra>Deep Text</extra><name>Deep Set</name></set>");
        RawMovie("Bare Partner (2019)", "<set>Bare Text Set</set>");
        RawMovie("Blank Partner (2020)", "<set>   </set>");
        RawMovie("Deep Partner (2021)", "<set><name>Deep Set</name></set>");
        RawMovie("Collection Id (2014)", "<set tmdbcolid=\"9001\"><name>Saga</name></set>");
        RawMovie("Attribute Ids (2015)", "<id TMDB=\"1501\" TVDB=\"1502\" IMDB=\"tt1503\">ignored</id>");
        RawMovie("Content Imdb (2016)", "<id>tt1600016</id>");
        RawMovie("Content Other (2017)", "<id>1700017</id>");
        RawMovie("Both Imdb (2018)", "<id IMDB=\"tt1800018\">tt9999999</id>");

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

            var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaSources,ProviderIds&sortBy=SortName", token))!["Items"]!.AsArray();
            recorder.Note("movies: " + string.Join(", ", movies.Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal)).Select(m => $"{m!["Name"]} ({m["MediaSources"]?.AsArray().Count} sources)")));
            foreach (var movie in movies.Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal) && m["ProviderIds"]?.AsObject().Count > 0))
            {
                var ids = movie!["ProviderIds"]!.AsObject().OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}");
                recorder.Note($"ids of {movie["Name"]}: {string.Join(", ", ids)}");
            }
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
