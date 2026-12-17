using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for similar items from remote providers: a provider enabled for movies that
/// answers with provider ids (with scores, without, twice, of the movie itself, of no movie, of a
/// movie in a library the user may not see, and many more than a batch), one that fails, one that
/// is not enabled; the order the library sets; the cache of the answers (read, broken, expired);
/// a smaller limit; and turning the remote providers off.
/// </summary>
/// <remarks>
/// The server finds similar items providers among the public types of its plugins, so the
/// providers here are internal and added to this suite's own server once it runs. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class RemoteSimilarAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "RemoteSimilar";

    private readonly AcceptanceApplicationFactory _factory;

    public RemoteSimilarAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RemoteSimilar_MatchRecording()
    {
        // A rerun in the same process counts its own calls only.
        RemoteSimilar.Calls.Clear();
        FailingSimilar.Calls = 0;
        UnusedSimilar.Calls = 0;

        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        var manager = _factory.Services.GetRequiredService<ISimilarItemsManager>();
        var host = _factory.Services.GetRequiredService<IApplicationHost>();
        manager.AddParts([.. host.GetExports<ISimilarItemsProvider>(false), new RemoteSimilar(), new FailingSimilar(), new UnusedSimilar()]);

        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "remotesimilar-" + Path.GetFileName(_factory.Root));
        var movies = new (string Library, string Name, int Year, string Ids, string Genre)[]
        {
            ("movies", "Similar Target", 2001, """<uniqueid type="tmdb">601</uniqueid>""", "Similar Drama"),
            ("movies", "Similar Two", 2002, """<uniqueid type="tmdb">602</uniqueid>""", "Similar Other"),
            ("movies", "Similar Three", 2003, """<uniqueid type="tmdb">603</uniqueid>""", "Similar Other"),
            ("movies", "Similar Four", 2004, """<uniqueid type="imdb">tt0000604</uniqueid>""", "Similar Other"),
            ("movies", "Similar Genre Mate", 2005, string.Empty, "Similar Drama"),
            ("movies", "Similar Lonely", 2006, """<uniqueid type="tmdb">606</uniqueid>""", "Similar Lonely"),
            ("hidden", "Similar Hidden", 2009, """<uniqueid type="tmdb">699</uniqueid>""", "Similar Other"),
        };
        foreach (var (library, name, year, ids, genre) in movies)
        {
            OfflineLibraries.Write(root, $"{library}/{name} ({year})/{name} ({year}).mkv", "not real media");
            OfflineLibraries.Write(root, $"{library}/{name} ({year})/movie.nfo", $"<movie><title>{name}</title><year>{year}</year><genre>{genre}</genre>{ids}</movie>");
        }

        for (var i = 0; i < 25; i++)
        {
            OfflineLibraries.Write(root, $"movies/Similar Batch {i:00} (1990)/Similar Batch {i:00} (1990).mkv", "not real media");
            OfflineLibraries.Write(root, $"movies/Similar Batch {i:00} (1990)/movie.nfo", $"<movie><title>Similar Batch {i:00}</title><year>1990</year><genre>Similar Batch</genre><uniqueid type=\"tmdb\">{700 + i}</uniqueid></movie>");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Similar Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Similar Hidden", "movies", Path.Combine(root, "hidden"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var all = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={admin}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal)).ToList();
        string Id(string name) => all.First(m => m!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        recorder.Note($"{all.Count} movies");

        var folders = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        var moviesFolder = folders.First(f => f!["Name"]!.GetValue<string>() == "Similar Movies")!;
        async Task SetProvidersAsync(string title, string[] enabled, string[] order)
        {
            var options = moviesFolder["LibraryOptions"]!.DeepClone().AsObject();
            foreach (var type in options["TypeOptions"]!.AsArray().Where(t => t!["Type"]!.GetValue<string>() == "Movie"))
            {
                type!["SimilarItemProviders"] = new JsonArray([.. enabled.Select(e => JsonValue.Create(e))]);
                type["SimilarItemProviderOrder"] = new JsonArray([.. order.Select(e => JsonValue.Create(e))]);
            }

            var body = new JsonObject { ["Id"] = moviesFolder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options };
            using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"{title}: {(int)response.StatusCode}");
        }

        async Task SimilarAsync(string title, string movie, string user, int limit = 12)
        {
            using var response = await client.GetAsync(new Uri($"/Items/{Id(movie)}/Similar?userId={user}&limit={limit}", UriKind.Relative), token);
            var text = await response.Content.ReadAsStringAsync(token);
            var names = response.IsSuccessStatusCode
                ? string.Join(", ", JsonNode.Parse(text)!["Items"]!.AsArray().Select(i => i!["Name"]!.GetValue<string>()))
                : text;
            recorder.Note($"{title}: {(int)response.StatusCode} [{names}]; asked {RemoteSimilar.Calls.Count(c => c == movie)} times, failing asked {FailingSimilar.Calls}, unused asked {UnusedSimilar.Calls}");
        }

        await SimilarAsync("local providers only", "Similar Target", admin);
        await SetProvidersAsync("remote providers on, the acceptance one first", ["Acceptance Similar", "Acceptance Failing"], ["Acceptance Similar", "Acceptance Failing", "Local Genre/Tag"]);
        moviesFolder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == "Similar Movies")!;
        await SimilarAsync("with the remote providers", "Similar Target", admin);
        await SimilarAsync("again (from the cache)", "Similar Target", admin);
        await SimilarAsync("a limit of two", "Similar Target", admin, 2);
        await SimilarAsync("a movie the provider knows nothing about", "Similar Lonely", admin);

        var cache = Path.Combine(_factory.Services.GetRequiredService<IServerApplicationPaths>().CachePath, "acceptance similar-similar-movie", Guid.Parse(Id("Similar Target")).ToString("N") + ".json");
        recorder.Note($"cache written: {File.Exists(cache)}");
        await File.WriteAllTextAsync(cache, "not json", token);
        await SimilarAsync("a broken cache", "Similar Target", admin);
        await File.WriteAllTextAsync(cache, """{"References":[{"ProviderName":"Tmdb","ProviderId":"603","Score":0.99}],"ExpiresAt":"2000-01-01T00:00:00Z"}""", token);
        await SimilarAsync("an expired cache", "Similar Target", admin);
        await File.WriteAllTextAsync(cache, """{"References":[{"ProviderName":"Tmdb","ProviderId":"603","Score":0.99}],"ExpiresAt":"2999-01-01T00:00:00Z"}""", token);
        await SimilarAsync("a cache that names one movie", "Similar Target", admin);
        File.Delete(cache);

        using (var response = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent("""{"Name":"Similar Limited","Password":"limited-secret"}""", Encoding.UTF8, "application/json"), token))
        {
            var limited = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            var policy = JsonNode.Parse(await client.GetStringAsync($"/Users/{limited}", token))!["Policy"]!.AsObject();
            policy["EnableAllFolders"] = false;
            policy["EnabledFolders"] = new JsonArray(moviesFolder["ItemId"]!.GetValue<string>());
            using (await client.PostAsync(new Uri($"/Users/{limited}/Policy", UriKind.Relative), new StringContent(policy.ToJsonString(), Encoding.UTF8, "application/json"), token))
            {
            }

            await SimilarAsync("a user who may not see the hidden library", "Similar Target", limited);
        }

        await SetProvidersAsync("the failing provider first", ["Acceptance Similar", "Acceptance Failing"], ["Acceptance Failing", "Local Genre/Tag", "Acceptance Similar"]);
        File.Delete(cache);
        await SimilarAsync("failing first, local before remote", "Similar Target", admin);
        await SetProvidersAsync("remote providers off", [], []);
        await SimilarAsync("remote providers off", "Similar Target", admin);

        recorder.Verify(Suite, "flow-remote-similar");
    }

    /// <summary>
    /// A remote provider that answers for the target movie with references by provider id.
    /// </summary>
    internal sealed class RemoteSimilar : IRemoteSimilarItemsProvider<Movie>
    {
        public static ConcurrentQueue<string> Calls { get; } = new();

        public string Name => "Acceptance Similar";

        public MetadataPluginType Type => MetadataPluginType.SimilarityProvider;

        public TimeSpan? CacheDuration => TimeSpan.FromHours(1);

        public async IAsyncEnumerable<SimilarItemReference> GetSimilarItemsAsync(Movie item, SimilarItemsQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Calls.Enqueue(item.Name);
            await Task.Yield();
            if (item.Name != "Similar Target")
            {
                yield break;
            }

            yield return new SimilarItemReference { ProviderName = "Tmdb", ProviderId = "602", Score = 0.5f };
            yield return new SimilarItemReference { ProviderName = "Tmdb", ProviderId = "603" };
            yield return new SimilarItemReference { ProviderName = "Tmdb", ProviderId = "602", Score = 0.8f };
            yield return new SimilarItemReference { ProviderName = "Imdb", ProviderId = "tt0000604", Score = 0.7f };
            yield return new SimilarItemReference { ProviderName = "Tmdb", ProviderId = "601", Score = 1f };
            yield return new SimilarItemReference { ProviderName = "Tmdb", ProviderId = "999", Score = 0.9f };
            yield return new SimilarItemReference { ProviderName = "Tmdb", ProviderId = "699", Score = 0.85f };
            for (var i = 0; i < 25; i++)
            {
                yield return new SimilarItemReference { ProviderName = "Tmdb", ProviderId = (700 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), Score = 0.3f - (i * 0.01f) };
            }
        }
    }

    /// <summary>
    /// A remote provider that fails.
    /// </summary>
    internal sealed class FailingSimilar : IRemoteSimilarItemsProvider<Movie>
    {
        public static int Calls { get; set; }

        public string Name => "Acceptance Failing";

        public MetadataPluginType Type => MetadataPluginType.SimilarityProvider;

        public async IAsyncEnumerable<SimilarItemReference> GetSimilarItemsAsync(Movie item, SimilarItemsQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Calls++;
            await Task.Yield();
            throw new InvalidOperationException("The acceptance provider fails.");
#pragma warning disable CS0162 // Unreachable code: an iterator needs a yield.
            yield break;
#pragma warning restore CS0162
        }
    }

    /// <summary>
    /// A remote provider that no library enables.
    /// </summary>
    internal sealed class UnusedSimilar : IRemoteSimilarItemsProvider<Movie>
    {
        public static int Calls { get; set; }

        public string Name => "Acceptance Unused";

        public MetadataPluginType Type => MetadataPluginType.SimilarityProvider;

        public async IAsyncEnumerable<SimilarItemReference> GetSimilarItemsAsync(Movie item, SimilarItemsQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Calls++;
            await Task.Yield();
            yield break;
        }
    }
}
