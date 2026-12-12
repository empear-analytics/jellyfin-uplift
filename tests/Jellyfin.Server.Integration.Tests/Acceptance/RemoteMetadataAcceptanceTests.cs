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
using Jellyfin.Data.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Metadata from remote providers: two movie providers of the suite's own, one answering in
/// German and one in English, are merged into each movie on the scan (overview and tagline in the
/// library's language win over a fallback in another, people are merged by name and invalid ids
/// dropped, a failing or empty provider is passed over); then a remote search, and a search result
/// applied to a movie, an episode and a season.
/// </summary>
public sealed class RemoteMetadataAcceptanceTests : IClassFixture<RemoteMetadataAcceptanceTests.RemoteMetadataFactory>
{
    private const string Suite = "RemoteMetadata";

    private static readonly string[] _movies = ["Spoken", "Quiet", "Failing", "Silent", "Crowd"];

    private readonly RemoteMetadataFactory _factory;

    public RemoteMetadataAcceptanceTests(RemoteMetadataFactory factory)
    {
        _factory = factory;
    }

    private static ConcurrentDictionary<string, ConcurrentQueue<string>> Calls { get; } = new(StringComparer.Ordinal);

    [Fact]
    public async Task RemoteMetadata_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "remotemetadata-" + Path.GetFileName(_factory.Root));
        foreach (var name in _movies)
        {
            OfflineLibraries.Write(root, $"movies/{name} (2020)/{name} (2020).mkv", "not real media");
        }

        OfflineLibraries.Write(root, "shows/Show S/Season 01/Show S - S01E01 - Pilot.mkv", "not real media");

        // The providers are internal, so the server does not find them on its own: they are added
        // to this server's providers only, and enabled.
        var host = _factory.Services.GetRequiredService<IServerApplicationHost>();
        _factory.Services.GetRequiredService<IProviderManager>().AddParts(
            host.GetExports<IImageProvider>(),
            host.GetExports<IMetadataService>(),
            [.. host.GetExports<IMetadataProvider>(), new MovieProvider(MovieProvider.German, "de"), new MovieProvider(MovieProvider.English, "en"), new EpisodeProvider(), new SeasonProvider()],
            host.GetExports<IMetadataSaver>(),
            host.GetExports<IExternalId>(),
            host.GetExports<IExternalUrlProvider>());
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        foreach (var options in configuration.Configuration.MetadataOptions)
        {
            options.DisabledMetadataFetchers = [.. options.DisabledMetadataFetchers.Where(n => !n.StartsWith("Acceptance ", StringComparison.Ordinal))];
        }

        configuration.SaveConfiguration();

        await AddLibraryAsync(client, "Remote Movies", "movies", Path.Combine(root, "movies"), ("Movie", [MovieProvider.German, MovieProvider.English]), token);
        await AddLibraryAsync(client, "Remote Shows", "tvshows", Path.Combine(root, "shows"), ("Episode", [EpisodeProvider.ProviderName]), token, ("Season", [SeasonProvider.ProviderName]));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Episode,Season&fields=Path", token))!["Items"]!.AsArray();
        string IdOf(string type, string path)
            => items.First(i => i!["Type"]!.GetValue<string>() == type && i["Path"]!.GetValue<string>().StartsWith(Path.Combine(root, path), StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var ids = _movies.ToDictionary(n => n, n => IdOf("Movie", Path.Combine("movies", n + " (2020)")), StringComparer.Ordinal);
        var episode = IdOf("Episode", Path.Combine("shows", "Show S", "Season 01", "Show S - S01E01"));
        var season = IdOf("Season", Path.Combine("shows", "Show S", "Season 01"));

        async Task NoteAsync(string title, string name, string id)
        {
            var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}&fields=Overview,Taglines,Genres,ProviderIds,People", token))!;
            var ids = item["ProviderIds"]!.AsObject().OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}");
            var people = item["People"]!.AsArray().Select(p => $"{p!["Name"]} ({p["Type"]}{(p["Role"] is null ? string.Empty : ", " + p["Role"])})");
            recorder.Note($"{title} {name}: name {item["Name"]}; year {item["ProductionYear"]}; overview {item["Overview"]}; taglines {string.Join("/", item["Taglines"]!.AsArray())}; genres {string.Join("/", item["Genres"]!.AsArray())}; ids {string.Join(", ", ids)}; people {string.Join(", ", people)}");
            var calls = Calls.TryRemove(name, out var queue) ? string.Join(" | ", queue) : "none";
            recorder.Note($"  asked: {calls}");
        }

        recorder.Note("-- after the scan");
        foreach (var name in _movies)
        {
            await NoteAsync("movie", name, ids[name]);
        }

        await NoteAsync("episode", "Pilot", episode);
        await NoteAsync("season", "Season 1", season);

        recorder.Note("-- a remote search, through the English provider first");
        await recorder.SendAsync(
            HttpMethod.Post,
            "/Items/RemoteSearch/Movie",
            Json(new { ItemId = ids["Spoken"], SearchProviderName = MovieProvider.English, SearchInfo = new { Name = "Spoken", Year = 2020 } }));
        recorder.Note("  asked: " + (Calls.TryRemove("Spoken", out var searches) ? string.Join(" | ", searches) : "none"));

        recorder.Note("-- search results applied");
        await recorder.SendAsync(
            HttpMethod.Post,
            $"/Items/RemoteSearch/Apply/{ids["Spoken"]}?replaceAllImages=false",
            Json(new { Name = "Spoken Again", ProductionYear = 1999, SearchProviderName = MovieProvider.English, ProviderIds = new Dictionary<string, string> { ["Tmdb"] = "777", ["Imdb"] = "tt0000777" } }));
        await recorder.SendAsync(
            HttpMethod.Post,
            $"/Items/RemoteSearch/Apply/{episode}",
            Json(new { Name = "Show S", ProviderIds = new Dictionary<string, string> { ["Tvdb"] = "4242", ["Tmdb"] = "55", ["Imdb"] = "not-an-id" } }));
        await recorder.SendAsync(
            HttpMethod.Post,
            $"/Items/RemoteSearch/Apply/{season}",
            Json(new { Name = "Show S", ProviderIds = new Dictionary<string, string> { ["Tmdb"] = "-3", ["Tvdb"] = "4243" } }));
        await recorder.SendAsync(HttpMethod.Post, $"/Items/RemoteSearch/Apply/{Guid.Empty:N}", Json(new { Name = "Nothing" }));
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteAsync("movie", "Spoken", ids["Spoken"]);
        await NoteAsync("episode", "Pilot", episode);
        await NoteAsync("season", "Season 1", season);

        recorder.Verify(Suite, "flow-remote-metadata");
    }

    private static void Log(string key, string call) => Calls.GetOrAdd(key, _ => new ConcurrentQueue<string>()).Enqueue(call);

    private static string Ids(Dictionary<string, string>? ids)
        => ids is null || ids.Count == 0 ? "-" : string.Join(",", ids.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static async Task AddLibraryAsync(HttpClient client, string name, string collectionType, string folder, (string Type, string[] Fetchers) first, CancellationToken token, params (string Type, string[] Fetchers)[] more)
    {
        var options = JsonSerializer.Serialize(new
        {
            LibraryOptions = new
            {
                EnableRealtimeMonitor = false,
                EnableChapterImageExtraction = false,
                ExtractChapterImagesDuringLibraryScan = false,
                EnableTrickplayImageExtraction = false,
                ExtractTrickplayImagesDuringLibraryScan = false,
                EnableEmbeddedTitles = false,
                PreferredMetadataLanguage = "en",
                MetadataCountryCode = "US",
                MetadataSavers = Array.Empty<string>(),
                TypeOptions = new[] { first }.Concat(more).Select(t => new { t.Type, MetadataFetchers = t.Fetchers, MetadataFetcherOrder = t.Fetchers, ImageFetchers = Array.Empty<string>(), ImageFetcherOrder = Array.Empty<string>() }).ToArray(),
            }
        });
        Directory.CreateDirectory(folder);
        using var response = await client.PostAsync(
            $"/Library/VirtualFolders?name={Uri.EscapeDataString(name)}&collectionType={collectionType}&paths={Uri.EscapeDataString(folder)}",
            new StringContent(options, Encoding.UTF8, "application/json"),
            token);
        response.EnsureSuccessStatusCode();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server of this suite alone, as its metadata providers are changed.
    /// </summary>
    public sealed class RemoteMetadataFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034

    /// <summary>
    /// A movie provider answering in one language. By movie: Quiet has no English overview or
    /// tagline, Failing fails in English, Silent has nothing, Crowd has people to merge, and a
    /// movie with the Tmdb id 777 is the one a search result chose.
    /// </summary>
    internal sealed class MovieProvider : IRemoteMetadataProvider<Movie, MovieInfo>
    {
        public const string German = "Acceptance German";
        public const string English = "Acceptance English";

        private readonly string _language;

        public MovieProvider(string name, string language)
        {
            Name = name;
            _language = language;
        }

        public string Name { get; }

        public Task<MetadataResult<Movie>> GetMetadata(MovieInfo info, CancellationToken cancellationToken)
        {
            var name = info.Name.Split(" (")[0];
            var key = info.GetProviderId("Tmdb") == "777" ? "Spoken" : name;
            Log(key, $"{_language} metadata for {info.Name} ({info.Year}) in {info.MetadataLanguage}, ids {Ids(info.ProviderIds)}");
            var german = _language == "de";
            if (name == "Failing" && !german)
            {
                throw new InvalidOperationException("The English provider failed.");
            }

            var result = new MetadataResult<Movie> { ResultLanguage = _language };
            if (name == "Silent")
            {
                return Task.FromResult(result);
            }

            result.HasMetadata = true;
            var quiet = name == "Quiet" && !german;
            result.Item = new Movie
            {
                Name = key == "Spoken" && info.GetProviderId("Tmdb") == "777" ? "Spoken Again (chosen)" : name + (german ? " (de)" : " (en)"),
                Overview = quiet ? null : (german ? "Ein Film." : "A film."),
                Tagline = quiet ? null : (german ? "Auf Deutsch." : "In English."),
                ProductionYear = german ? 2019 : 2020,
                Genres = [german ? "Drama (de)" : "Drama"],
            };
            result.Item.SetProviderId("Tmdb", german ? "101" : "102");
            if (!german)
            {
                result.Item.SetProviderId("Imdb", "not-an-imdb-id");
            }

            if (name == "Crowd")
            {
                PersonInfo Person(string person, string? role, int? order, params (string Key, string Value)[] providerIds)
                    => new() { Name = person, Role = role, Type = PersonKind.Actor, SortOrder = order, ProviderIds = providerIds.ToDictionary(p => p.Key, p => p.Value) };
                if (german)
                {
                    result.AddPerson(Person("Ann Actor", "Heldin", 0, ("Tmdb", "201")));
                    result.AddPerson(Person("Bob Bit", null, null, ("Imdb", "bad")));
                    result.AddPerson(Person("Dee Double", null, null));
                    result.AddPerson(Person("Dee Double", null, null));
                }
                else
                {
                    result.AddPerson(Person("Ann Actor", "Heroine", 3, ("Imdb", "nm0000201")));
                    result.AddPerson(Person("Dee Double", "Twin", 5, ("Tmdb", "205")));
                    result.AddPerson(Person("Eve Extra", "Passer-by", 9));
                }
            }

            return Task.FromResult(result);
        }

        public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken)
        {
            Log(searchInfo.Name, $"{_language} search for {searchInfo.Name} ({searchInfo.Year})");
            IEnumerable<RemoteSearchResult> results =
            [
                new() { Name = searchInfo.Name + " " + _language, ProductionYear = searchInfo.Year, SearchProviderName = Name, ProviderIds = new() { ["Tmdb"] = _language == "de" ? "101" : "102" } },
            ];
            return Task.FromResult(results);
        }

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// An episode provider noting which ids it was asked with.
    /// </summary>
    internal sealed class EpisodeProvider : IRemoteMetadataProvider<Episode, EpisodeInfo>
    {
        public const string ProviderName = "Acceptance Episodes";

        public string Name => ProviderName;

        public Task<MetadataResult<Episode>> GetMetadata(EpisodeInfo info, CancellationToken cancellationToken)
        {
            Log("Pilot", $"episode metadata for {info.Name} S{info.ParentIndexNumber}E{info.IndexNumber}, ids {Ids(info.ProviderIds)}, series ids {Ids(info.SeriesProviderIds)}");
            return Task.FromResult(new MetadataResult<Episode>
            {
                HasMetadata = true,
                ResultLanguage = "en",
                Item = new Episode { Name = "Pilot (remote)", Overview = "The first one." },
            });
        }

        public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(EpisodeInfo searchInfo, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<RemoteSearchResult>>([]);

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// A season provider noting which ids it was asked with.
    /// </summary>
    internal sealed class SeasonProvider : IRemoteMetadataProvider<Season, SeasonInfo>
    {
        public const string ProviderName = "Acceptance Seasons";

        public string Name => ProviderName;

        public Task<MetadataResult<Season>> GetMetadata(SeasonInfo info, CancellationToken cancellationToken)
        {
            Log("Season 1", $"season metadata for {info.Name} {info.IndexNumber}, ids {Ids(info.ProviderIds)}, series ids {Ids(info.SeriesProviderIds)}");
            return Task.FromResult(new MetadataResult<Season>
            {
                HasMetadata = true,
                ResultLanguage = "en",
                Item = new Season { Name = "Season One (remote)", Overview = "Where it starts." },
            });
        }

        public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SeasonInfo searchInfo, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<RemoteSearchResult>>([]);

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
