using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How a remote search for a movie combines the answers of several providers: results that
/// share a provider id (in any letter case) become one, which gains the other result's ids and,
/// when it has none, its image; results without ids stay apart; a failing provider is passed
/// over; a provider disabled for movies answers only when disabled providers are asked too; and
/// a search without a language or country takes the server's, with and without an item to
/// search for.
/// </summary>
/// <remarks>
/// The providers answer the same results for every search and note the language and country
/// they were asked in.
/// </remarks>
public sealed class RemoteSearchMergeAcceptanceTests : IClassFixture<RemoteSearchMergeAcceptanceTests.RemoteSearchMergeFactory>
{
    private const string Suite = "RemoteSearchMerge";

    private readonly RemoteSearchMergeFactory _factory;

    public RemoteSearchMergeAcceptanceTests(RemoteSearchMergeFactory factory)
    {
        _factory = factory;
    }

    private static ConcurrentQueue<string> Calls { get; } = new();

    [Fact]
    public async Task RemoteSearchMerge_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "remotesearch-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "movies/Merge (2020)/Merge (2020).mkv", "not real media");

        // The server's own remote providers are left out: a search that includes disabled
        // providers would otherwise reach them, and through them the internet.
        var host = _factory.Services.GetRequiredService<IServerApplicationHost>();
        _factory.Services.GetRequiredService<IProviderManager>().AddParts(
            host.GetExports<IImageProvider>(),
            host.GetExports<IMetadataService>(),
            [.. host.GetExports<IMetadataProvider>().Where(p => p is not IRemoteMetadataProvider), new SearchProvider(SearchProvider.First), new SearchProvider(SearchProvider.Second), new SearchProvider(SearchProvider.Disabled), new SearchProvider(SearchProvider.Failing)],
            host.GetExports<IMetadataSaver>(),
            host.GetExports<IExternalId>(),
            host.GetExports<IExternalUrlProvider>());
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        foreach (var options in configuration.Configuration.MetadataOptions)
        {
            options.DisabledMetadataFetchers = [.. options.DisabledMetadataFetchers.Where(n => !n.StartsWith("Acceptance ", StringComparison.Ordinal) || n == SearchProvider.Disabled)];
            if (!options.DisabledMetadataFetchers.Contains(SearchProvider.Disabled))
            {
                options.DisabledMetadataFetchers = [.. options.DisabledMetadataFetchers, SearchProvider.Disabled];
            }
        }

        configuration.Configuration.PreferredMetadataLanguage = "sv";
        configuration.Configuration.MetadataCountryCode = "SE";
        configuration.SaveConfiguration();

        string[] fetchers = [SearchProvider.First, SearchProvider.Second, SearchProvider.Failing];
        var library = JsonSerializer.Serialize(new
        {
            LibraryOptions = new
            {
                EnableRealtimeMonitor = false,
                PreferredMetadataLanguage = "en",
                MetadataCountryCode = "US",
                MetadataSavers = Array.Empty<string>(),
                TypeOptions = new[] { new { Type = "Movie", MetadataFetchers = fetchers, MetadataFetcherOrder = fetchers, ImageFetchers = Array.Empty<string>(), ImageFetcherOrder = Array.Empty<string>() } },
            }
        });
        Directory.CreateDirectory(Path.Combine(root, "movies"));
        using (var response = await client.PostAsync($"/Library/VirtualFolders?name=Search%20Movies&collectionType=movies&paths={Uri.EscapeDataString(Path.Combine(root, "movies"))}", new StringContent(library, Encoding.UTF8, "application/json"), token))
        {
            response.EnsureSuccessStatusCode();
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .First(i => i!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        Calls.Clear();

        async Task Search(string title, object body)
        {
            recorder.Note($"-- {title}");
            await recorder.SendAsync(HttpMethod.Post, "/Items/RemoteSearch/Movie", JsonSerializer.Serialize(body));
            recorder.Note("asked: " + (Calls.IsEmpty ? "nobody" : string.Join(" | ", Calls)));
            Calls.Clear();
        }

        await Search("no item, no language or country", new { SearchInfo = new { Name = "Merge" } });
        await Search("no item, blank language and country, disabled providers too", new { IncludeDisabledProviders = true, SearchInfo = new { Name = "Merge", MetadataLanguage = " ", MetadataCountryCode = " " } });
        await Search("no item, German for Austria", new { SearchInfo = new { Name = "Merge", MetadataLanguage = "de", MetadataCountryCode = "AT" } });
        await Search("the movie", new { ItemId = movie, SearchInfo = new { Name = "Merge" } });
        await Search("the movie, disabled providers too", new { ItemId = movie, IncludeDisabledProviders = true, SearchInfo = new { Name = "Merge", MetadataLanguage = "fr" } });
        await Search("the movie, second provider only", new { ItemId = movie, SearchProviderName = SearchProvider.Second, SearchInfo = new { Name = "Merge", MetadataCountryCode = "FR" } });

        recorder.Verify(Suite, "remote-search-merge");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its metadata providers and languages are changed.
    /// </summary>
    public sealed class RemoteSearchMergeFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034

    /// <summary>
    /// A movie search provider. The first answers two results with ids and one without; the
    /// second answers a result sharing the first one's Imdb id in capitals, one sharing its
    /// second Tmdb id, one of its own and one without ids; the disabled one answers a result
    /// sharing the first Tmdb id; the failing one throws.
    /// </summary>
    internal sealed class SearchProvider : IRemoteMetadataProvider<Movie, MovieInfo>
    {
        public const string First = "Acceptance Search First";
        public const string Second = "Acceptance Search Second";
        public const string Disabled = "Acceptance Search Disabled";
        public const string Failing = "Acceptance Search Failing";

        public SearchProvider(string name)
        {
            Name = name;
        }

        public string Name { get; }

        public Task<MetadataResult<Movie>> GetMetadata(MovieInfo info, CancellationToken cancellationToken)
            => Task.FromResult(new MetadataResult<Movie>());

        public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken)
        {
            Calls.Enqueue($"{Name["Acceptance Search ".Length..]} in {searchInfo.MetadataLanguage ?? "-"}/{searchInfo.MetadataCountryCode ?? "-"}");
            static RemoteSearchResult Result(string name, string? image, params (string Key, string Value)[] ids)
                => new() { Name = name, ImageUrl = image, ProductionYear = 2020, ProviderIds = ids.ToDictionary(i => i.Key, i => i.Value) };
            IEnumerable<RemoteSearchResult> results = Name switch
            {
                First => [Result("First one", null, ("Tmdb", "1"), ("Imdb", "tt0000001")), Result("First two", "http://first/two.jpg", ("Tmdb", "2")), Result("First bare", null)],
                Second => [Result("Second one", "http://second/one.jpg", ("Imdb", "TT0000001"), ("Tvdb", "31")), Result("Second two", "http://second/two.jpg", ("Tmdb", "2"), ("Imdb", "tt0000002")), Result("Second three", "http://second/three.jpg", ("Tmdb", "3")), Result("Second bare", "http://second/bare.jpg")],
                Disabled => [Result("Disabled one", "http://disabled/one.jpg", ("Tmdb", "1"), ("Tvdb", "99"), ("TvMaze", "7"))],
                _ => throw new InvalidOperationException("The failing provider failed."),
            };
            return Task.FromResult(results);
        }

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
