using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Common;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the movie recommendations and the remote similar items once there are more
/// played and liked movies than categories, directors and actors with more films than a category
/// holds, films that share an imdb id, trailers, remote answers that repeat a movie with other
/// scores, an endless remote answer, a provider that is cancelled, and movies merged into one.
/// </summary>
/// <remarks>
/// The server picks the baselines of liked movies at random, so those, and the directors and actors that get a category when there are fewer categories than they, are noted without their items. A
/// category that holds as many items as asked for is noted by count, as the order of equal
/// matches is not set. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class SimilarItemsGapsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SimilarItemsGaps";

    private readonly AcceptanceApplicationFactory _factory;

    public SimilarItemsGapsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SimilarItemsGaps_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        var scores = new Scripted("Gaps Scores", item => ScoreScript(item.Name));
        var endless = new Scripted("Gaps Endless", item => item.Name == "Gap Endless Target" ? Endless() : []);
        var cancels = new Scripted("Gaps Cancels", item => item.Name == "Gap Cancel Target" ? Cancelled() : []);
        var after = new Scripted("Gaps After", item => item.Name == "Gap Cancel Target" ? [Ref("Tmdb", "8401", 0.5f)] : []);
        var versions = new Scripted("Gaps Versions", item => VersionScript(item.Name));
        var manager = _factory.Services.GetRequiredService<ISimilarItemsManager>();
        var host = _factory.Services.GetRequiredService<IApplicationHost>();
        manager.AddParts([.. host.GetExports<ISimilarItemsProvider>(false), scores, endless, cancels, after, versions]);

        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "similargaps-" + Path.GetFileName(_factory.Root));
        var specs = new List<Film>();
        void Add(string name, string genre, string? director = null, string[]? actors = null, string? tmdb = null, string? imdb = null, string shelf = "", int year = 2000, string[]? actingDirectors = null)
            => specs.Add(new Film(name, genre, director, actors ?? [], tmdb, imdb, shelf, year, actingDirectors ?? []));

        // The movies that get played, most recent first; the first has nothing that resembles it.
        Add("Gap Played 1", "Gap Solo", "Dir Alpha", ["Act One"], shelf: "Shelf");
        Add("Gap Played 2", "Gap G2", "Dir Beta", ["Act Two"], shelf: "Shelf");
        Add("Gap Played 3", "Gap G3", "Dir Gamma", shelf: "Shelf");
        Add("Gap Played 4", "Gap G4", "Dir Delta", shelf: "Shelf");
        Add("Gap Played 5", "Gap G5", "Dir Epsilon", shelf: "Shelf");
        Add("Gap Played 6", "Gap G6", "Dir Zeta", shelf: "Shelf");
        Add("Gap Played 7", "Gap G7", "Dir Omega", ["Act Last"], shelf: "Shelf");
        for (var i = 2; i <= 7; i++)
        {
            Add("Gap Match " + i, "Gap G" + i);
        }

        for (var i = 1; i <= 3; i++)
        {
            Add("Gap Beta Film " + i, "Gap Beta Genre", "Dir Beta");
        }

        // Beta acts here, does not direct.
        Add("Gap Beta Acting", "Gap Beta Acting Genre", "Dir Other", ["Dir Beta"]);
        for (var i = 1; i <= 7; i++)
        {
            Add("Gap Gamma Film " + i, "Gap Gamma Genre", "Dir Gamma");
        }

        Add("Gap Delta Twin A", "Gap Delta Genre A", "Dir Delta", imdb: "tt0009991");
        Add("Gap Delta Twin B", "Gap Delta Genre B", "Dir Delta", imdb: "tt0009991");
        Add("Gap Delta Other", "Gap Delta Genre C", "Dir Delta");
        Add("Gap Epsilon Film", "Gap Epsilon Genre", "Dir Epsilon");
        Add("Gap Zeta Film", "Gap Zeta Genre", "Dir Zeta");
        Add("Gap Omega Film", "Gap Omega Genre", "Dir Omega");
        Add("Gap Two Film 1", "Gap Two Genre 1", "Dir Two A", ["Act Two"]);
        Add("Gap Two Film 2", "Gap Two Genre 2", "Dir Two B", ["Act Two"]);
        Add("Gap Last Film", "Gap Last Genre", "Dir Last", ["Act Last"]);

        // Movies that get liked, all on a shelf, and two that do not.
        for (var i = 1; i <= 3; i++)
        {
            Add("Gap Like " + i, "Gap Likes", shelf: "Shelf");
        }

        Add("Gap Like Extra 1", "Gap Likes");
        Add("Gap Like Extra 2", "Gap Likes");

        // Movies for the trailers, and the remote answers.
        Add("Gap Trailer Mate", "Gap Trailer Genre");
        Add("Gap Remote Target", "Gap Remote Target Genre", tmdb: "8000");
        for (var i = 1; i <= 6; i++)
        {
            Add("Gap Ref " + i, "Gap Ref Genre " + i, tmdb: (8000 + i).ToString(CultureInfo.InvariantCulture));
        }

        Add("Gap Endless Target", "Gap Endless Genre", tmdb: "8050");
        Add("Gap Cancel Target", "Gap Cancel Genre", tmdb: "8051");
        Add("Gap After Ref", "Gap After Genre", tmdb: "8401");
        Add("Gap Merge A", "Gap Merge Genre A", tmdb: "8101");
        Add("Gap Merge B", "Gap Merge Genre B", tmdb: "8102");
        Add("Gap Merge Target", "Gap Merge Genre T", tmdb: "8100");
        Add("Gap Twin Low", "Gap Twin Genre Low", tmdb: "8201");
        Add("Gap Twin High", "Gap Twin Genre High", tmdb: "8202");
        Add("Gap Tie A", "Gap Tie Genre A", tmdb: "8301");
        Add("Gap Tie B", "Gap Tie Genre B", tmdb: "8302");

        foreach (var film in specs)
        {
            var folder = film.Shelf.Length > 0 ? film.Shelf + "/" : string.Empty;
            var path = $"gaps/{folder}{film.Name} ({film.Year})";
            OfflineLibraries.Write(root, $"{path}/{film.Name} ({film.Year}).mkv", "not real media");
            var people = new StringBuilder();
            if (film.Director is not null)
            {
                people.Append(CultureInfo.InvariantCulture, $"<director>{film.Director}</director>");
            }

            foreach (var actor in film.Actors.Concat(film.ActingDirectors))
            {
                people.Append(CultureInfo.InvariantCulture, $"<actor><name>{actor}</name><type>Actor</type></actor>");
            }

            var ids = (film.Tmdb is null ? string.Empty : $"""<uniqueid type="tmdb">{film.Tmdb}</uniqueid>""")
                + (film.Imdb is null ? string.Empty : $"""<uniqueid type="imdb">{film.Imdb}</uniqueid>""");
            OfflineLibraries.Write(root, $"{path}/movie.nfo", $"<movie><title>{film.Name}</title><year>{film.Year}</year><genre>{film.Genre}</genre>{people}{ids}</movie>");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Gap Movies", "movies", Path.Combine(root, "gaps"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var all = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={admin}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal)).ToList();
        string Id(string name) => all.First(m => m!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        recorder.Note($"{all.Count} movies");

        var folders = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        var moviesFolder = folders.First(f => f!["Name"]!.GetValue<string>() == "Gap Movies")!;
        var libraryId = moviesFolder["ItemId"]!.GetValue<string>();

        async Task PostAsync(string title, string url, HttpContent? content = null)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), content, token);
            recorder.Note($"{title}: {(int)response.StatusCode}");
        }

        async Task RecommendAsync(string title, string query)
        {
            var categories = JsonNode.Parse(await client.GetStringAsync($"/Movies/Recommendations?userId={admin}{query}", token))!.AsArray();
            recorder.Note($"{title}: /Movies/Recommendations{query.Replace(libraryId, "<library>", StringComparison.Ordinal)} -> {categories.Count} categories");
            string? previous = null;
            var run = new List<string>();
            void Flush()
            {
                foreach (var line in previous is "HasDirectorFromRecentlyPlayed" or "HasActorFromRecentlyPlayed" or "SimilarToLikedItem" ? run.Order(StringComparer.Ordinal).ToList() : run)
                {
                    recorder.Note(line);
                }

                run.Clear();
            }

            foreach (var category in categories)
            {
                var type = category!["RecommendationType"]!.GetValue<string>();
                if (type != previous)
                {
                    Flush();
                    previous = type;
                }

                var names = category["Items"]!.AsArray().Select(i => i!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
                var itemLimit = int.Parse(query.Split("itemLimit=")[1].Split('&')[0], CultureInfo.InvariantCulture);
                var capped = !query.Contains("categoryLimit=30", StringComparison.Ordinal) && !query.Contains("categoryLimit=20", StringComparison.Ordinal);
                var baseline = type == "SimilarToLikedItem" || (capped && type.StartsWith("Has", StringComparison.Ordinal)) ? "*" : category["BaselineItemName"]!.GetValue<string>();
                var chosenAtRandom = capped && type != "SimilarToRecentlyPlayed";
                var counted = names.Count >= itemLimit || chosenAtRandom;
                run.Add($"  {type} ({baseline}): " + (counted ? (chosenAtRandom ? "some items" : $"{names.Count} items") + (names.Count >= itemLimit ? " (as many as asked)" : string.Empty) : string.Join(", ", names)));
            }

            Flush();
        }

        async Task SimilarAsync(string title, string movie, int limit = 20)
        {
            using var response = await client.GetAsync(new Uri($"/Items/{Id(movie)}/Similar?userId={admin}&limit={limit}", UriKind.Relative), token);
            var text = await response.Content.ReadAsStringAsync(token);
            var names = response.IsSuccessStatusCode
                ? string.Join(", ", JsonNode.Parse(text)!["Items"]!.AsArray().Select(i => i!["Name"]!.GetValue<string>())
                    .Select(n => n.StartsWith("Gap Twin ", StringComparison.Ordinal) ? "Gap Twin (one of two versions)" : n.StartsWith("Gap Tie ", StringComparison.Ordinal) ? "Gap Tie (one of two versions)" : n)
                    .Order(movie.Contains("Merge", StringComparison.Ordinal) ? StringComparer.Ordinal : Comparer<string>.Create((_, _) => 0)))
                : text;
            recorder.Note($"{title}: {(int)response.StatusCode} [{names}]");
        }

        async Task SetProvidersAsync(string title, string[] enabled, string[] order)
        {
            var options = moviesFolder["LibraryOptions"]!.DeepClone().AsObject();
            foreach (var type in options["TypeOptions"]!.AsArray().Where(t => t!["Type"]!.GetValue<string>() == "Movie"))
            {
                type!["SimilarItemProviders"] = new JsonArray([.. enabled.Select(e => JsonValue.Create(e))]);
                type["SimilarItemProviderOrder"] = new JsonArray([.. order.Select(e => JsonValue.Create(e))]);
            }

            var body = new JsonObject { ["Id"] = libraryId, ["LibraryOptions"] = options };
            await PostAsync(title, "/Library/VirtualFolders/LibraryOptions", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
        }

        // Trailers that no scan makes: one liked, one not.
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        var shelfParent = (Folder)libraryManager.GetItemById(Guid.Parse(Id("Gap Trailer Mate")))!.GetParent()!;
        Guid AddTrailer(string name)
        {
            var trailer = new Trailer
            {
                Id = libraryManager.GetNewItemId(Path.Combine(root, "gaps", name), typeof(Trailer)),
                Name = name,
                SortName = name,
                Path = Path.Combine(root, "gaps", name + ".mkv"),
                ParentId = shelfParent.Id,
                Genres = ["Gap Trailer Genre"],
                DateCreated = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                DateModified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            };
            trailer.PresentationUniqueKey = trailer.CreatePresentationUniqueKey();
            libraryManager.CreateItem(trailer, shelfParent);
            return trailer.Id;
        }

        var likedTrailer = AddTrailer("Gap Trailer Liked").ToString("N");
        AddTrailer("Gap Trailer Other");

        recorder.Note("-- nothing played or liked");
        await RecommendAsync("nothing", "&categoryLimit=20&itemLimit=8");

        await PostAsync("favourite trailer", $"/UserFavoriteItems/{likedTrailer}?userId={admin}");
        configuration.Configuration.EnableExternalContentInSuggestions = true;
        await RecommendAsync("external content on", "&categoryLimit=20&itemLimit=8");
        configuration.Configuration.EnableExternalContentInSuggestions = false;
        await RecommendAsync("external content off", "&categoryLimit=20&itemLimit=8");
        configuration.Configuration.EnableExternalContentInSuggestions = true;
        using (var response = await client.DeleteAsync(new Uri($"/UserFavoriteItems/{likedTrailer}?userId={admin}", UriKind.Relative), token))
        {
            recorder.Note($"unfavourite trailer: {(int)response.StatusCode}");
        }

        recorder.Note("-- three movies favourite");
        foreach (var n in new[] { 1, 2, 3 })
        {
            await PostAsync("favourite " + n, $"/UserFavoriteItems/{Id("Gap Like " + n)}?userId={admin}");
        }

        await RecommendAsync("all three", "&categoryLimit=20&itemLimit=8");
        await RecommendAsync("two categories", "&categoryLimit=2&itemLimit=8");
        await RecommendAsync("one category", "&categoryLimit=1&itemLimit=8");
        await RecommendAsync("all three in the library", $"&categoryLimit=20&itemLimit=8&parentId={libraryId}");

        recorder.Note("-- seven movies played");
        for (var i = 7; i >= 1; i--)
        {
            await PostAsync("play " + i, $"/UserPlayedItems/{Id("Gap Played " + i)}?userId={admin}&datePlayed=2026-02-0{8 - i}T10:00:00Z");
        }

        await RecommendAsync("every category", "&categoryLimit=30&itemLimit=8");
        await RecommendAsync("every category, in the library", $"&categoryLimit=30&itemLimit=8&parentId={libraryId}");
        await RecommendAsync("every category, with provider ids", "&categoryLimit=30&itemLimit=8&fields=ProviderIds");
        await RecommendAsync("every category, five items", "&categoryLimit=30&itemLimit=5");
        await RecommendAsync("every category, three items", "&categoryLimit=30&itemLimit=3");
        await RecommendAsync("every category, short items", "&categoryLimit=30&itemLimit=2");
        foreach (var limit in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 })
        {
            await RecommendAsync("category limit " + limit, $"&categoryLimit={limit}&itemLimit=8");
        }

        // A favourite does not take the place of a liked movie.
        configuration.Configuration.EnableExternalContentInSuggestions = false;
        await RecommendAsync("every category, external content off", "&categoryLimit=30&itemLimit=8");
        configuration.Configuration.EnableExternalContentInSuggestions = true;

        // Remote providers.
        var remoteProviders = new[] { "Gaps Scores", "Gaps Endless", "Gaps Cancels", "Gaps After", "Gaps Versions" };
        await SetProvidersAsync("remote providers on", remoteProviders, ["Gaps Cancels", "Gaps After", "Gaps Scores", "Gaps Endless", "Gaps Versions", "Local Genre/Tag"]);
        moviesFolder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == "Gap Movies")!;

        recorder.Note("-- remote answers that repeat movies");
        await SimilarAsync("scores", "Gap Remote Target");
        await SimilarAsync("scores, from the cache", "Gap Remote Target");
        await SimilarAsync("scores, a limit of three", "Gap Remote Target", 3);

        recorder.Note("-- an endless remote answer");
        await SimilarAsync("endless", "Gap Endless Target", 50);
        recorder.Note($"references taken from the endless answer: {endless.Pulled}");

        recorder.Note("-- a provider that is cancelled");
        await SimilarAsync("cancelled", "Gap Cancel Target");
        recorder.Note($"asked about the target: cancelling {cancels.Calls.Count(c => c == "Gap Cancel Target")}, after {after.Calls.Count(c => c == "Gap Cancel Target")}");

        recorder.Note("-- movies merged into one");
        await PostAsync("merge", $"/Videos/MergeVersions?ids={Id("Gap Merge A")},{Id("Gap Merge B")}");
        await PostAsync("merge twins", $"/Videos/MergeVersions?ids={Id("Gap Twin Low")},{Id("Gap Twin High")}");
        await PostAsync("merge ties", $"/Videos/MergeVersions?ids={Id("Gap Tie A")},{Id("Gap Tie B")}");
        await SimilarAsync("a version of the movie itself", "Gap Merge A");
        await SimilarAsync("two versions of one movie", "Gap Merge Target");
        await SimilarAsync("the same, from the cache", "Gap Merge Target");

        recorder.Verify(Suite, "flow-similar-items-gaps");
    }

    private static SimilarItemReference Ref(string provider, string id, float? score = null)
        => new() { ProviderName = provider, ProviderId = id, Score = score };

    private static IEnumerable<SimilarItemReference> ScoreScript(string name)
    {
        if (name != "Gap Remote Target")
        {
            yield break;
        }

        // Movie 1 twice, the better score last; movie 3 twice, the better score first; movie 4 twice
        // without a score; movie 5 twice with the same; movie 2 once; and some nobody has.
        yield return Ref("Tmdb", "8001", 0.4f);
        yield return Ref("Tmdb", "8002", 0.55f);
        yield return Ref("Tmdb", "8001", 0.8f);
        yield return Ref("Tmdb", "8003", 0.6f);
        yield return Ref("Tmdb", "8003", 0.3f);
        yield return Ref("Tmdb", "8004");
        yield return Ref("Tmdb", "8990", 0.2f);
        yield return Ref("Tmdb", "8991", 0.2f);
        yield return Ref("Tmdb", "8992", 0.2f);
        yield return Ref("Tmdb", "8993", 0.2f);
        yield return Ref("Tmdb", "8994", 0.2f);
        yield return Ref("Tmdb", "8004");
        yield return Ref("Tmdb", "8005", 0.7f);
        yield return Ref("Tmdb", "8005", 0.7f);
        yield return Ref("Tmdb", "8006");
    }

    private static IEnumerable<SimilarItemReference> VersionScript(string name)
    {
        switch (name)
        {
            case "Gap Merge A":
                yield return Ref("Tmdb", "8102", 0.9f);
                yield return Ref("Tmdb", "8101", 0.8f);
                break;
            case "Gap Merge Target":
                yield return Ref("Tmdb", "8201", 0.4f);
                yield return Ref("Tmdb", "8202", 0.8f);
                yield return Ref("Tmdb", "8301", 0.5f);
                yield return Ref("Tmdb", "8302", 0.5f);
                break;
        }
    }

    private static IEnumerable<SimilarItemReference> Endless()
    {
        for (var i = 0; i < 700; i++)
        {
            yield return Ref("Tmdb", (50000 + i).ToString(CultureInfo.InvariantCulture), 0.5f);
        }
    }

    private static IEnumerable<SimilarItemReference> Cancelled()
    {
        throw new OperationCanceledException("The acceptance provider is cancelled.");
#pragma warning disable CS0162 // Unreachable code: an iterator needs a yield.
        yield break;
#pragma warning restore CS0162
    }

    private sealed record Film(string Name, string Genre, string? Director, string[] Actors, string? Tmdb, string? Imdb, string Shelf, int Year, string[] ActingDirectors);

    /// <summary>
    /// A remote provider that answers with what a script says, and counts what it is asked for and
    /// how many references are taken from its answers.
    /// </summary>
    internal sealed class Scripted : IRemoteSimilarItemsProvider<Movie>
    {
        private readonly Func<Movie, IEnumerable<SimilarItemReference>> _script;
        private int _pulled;

        public Scripted(string name, Func<Movie, IEnumerable<SimilarItemReference>> script)
        {
            Name = name;
            _script = script;
        }

        public ConcurrentQueue<string> Calls { get; } = new();

        public int Pulled => _pulled;

        public string Name { get; }

        public MetadataPluginType Type => MetadataPluginType.SimilarityProvider;

        public TimeSpan? CacheDuration => TimeSpan.FromHours(1);

        public async IAsyncEnumerable<SimilarItemReference> GetSimilarItemsAsync(Movie item, SimilarItemsQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Calls.Enqueue(item.Name);
            await Task.Yield();
            foreach (var reference in _script(item))
            {
                Interlocked.Increment(ref _pulled);
                yield return reference;
            }
        }
    }
}
