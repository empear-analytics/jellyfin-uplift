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
using Jellyfin.Data.Enums;
using MediaBrowser.Common;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Item searches answered by external search providers of the suite's own, beside the server's
/// own search: scores of two providers combined, a provider that fails, one that only searches
/// for series, the result limit, a user who may not see one library, an alternate version among
/// the results, and a term no external provider knows.
/// </summary>
public sealed class SearchProviderAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SearchProviders";

    private readonly AcceptanceApplicationFactory _factory;

    public SearchProviderAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    private static ConcurrentDictionary<string, ConcurrentQueue<string>> Calls { get; } = new(StringComparer.Ordinal);

    [Fact]
    public async Task SearchProviders_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var admin = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "searchproviders-" + Path.GetFileName(_factory.Root));
        foreach (var movie in new[] { "Alpha (2001)", "Alpine (2002)", "Beta (2003)" })
        {
            OfflineLibraries.Write(root, $"movies/{movie}/{movie}.mkv", "not real media");
        }

        OfflineLibraries.Write(root, "movies/Versions (2004)/Versions (2004) - 1080p.mkv", "not real media");
        OfflineLibraries.Write(root, "movies/Versions (2004)/Versions (2004) - 720p.mkv", "not real media");
        OfflineLibraries.Write(root, "shows/Alpha Show/Season 01/Alpha Show - S01E01.mkv", "not real media");

        var host = _factory.Services.GetRequiredService<IApplicationHost>();
        _factory.Services.GetRequiredService<ISearchManager>().AddParts(
            [.. host.GetExports<ISearchProvider>(false), new MapSearch("Acceptance Exact", 1), new MapSearch("Acceptance Echo", 2), new BrokenSearch(), new SeriesSearch()]);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Search Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Search Shows", "tvshows", Path.Combine(root, "shows"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await SeriesNames.SettleAsync(_factory, client, admin, root);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={admin}&recursive=true&includeItemTypes=Movie,Series&fields=Path,MediaSources", token))!["Items"]!.AsArray();
        Guid IdOf(string folder)
            => Guid.Parse(items.First(i => i!["Path"]!.GetValue<string>().StartsWith(Path.Combine(root, folder), StringComparison.Ordinal))!["Id"]!.GetValue<string>());
        var alpha = IdOf(Path.Combine("movies", "Alpha (2001)"));
        var alpine = IdOf(Path.Combine("movies", "Alpine (2002)"));
        var beta = IdOf(Path.Combine("movies", "Beta (2003)"));
        var versions = IdOf(Path.Combine("movies", "Versions (2004)"));
        var show = IdOf(Path.Combine("shows", "Alpha Show"));
        var versionsItem = items.First(i => Guid.Parse(i!["Id"]!.GetValue<string>()).Equals(versions))!;
        var alternate = Guid.Parse(versionsItem["MediaSources"]!.AsArray().Select(s => s!["Id"]!.GetValue<string>()).First(id => !Guid.Parse(id).Equals(versions)));

        // What each provider finds, by term: the exact provider is sure of Alpha, the echo
        // provider of Beta, and both name the hidden show and the alternate version.
        MapSearch.Map["Acceptance Exact"] = new Dictionary<string, (Guid, float)[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["alp"] = [(alpha, 0.9f), (alpine, 0.5f), (show, 0.95f), (alternate, 0.85f), (versions, 0.3f)],
        };
        MapSearch.Map["Acceptance Echo"] = new Dictionary<string, (Guid, float)[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["alp"] = [(alpha, 0.7f), (beta, 0.8f)],
        };
        SeriesSearch.Results = [(show, 0.99f)];

        var folders = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        var moviesFolder = folders.First(f => f!["Name"]!.GetValue<string>() == "Search Movies")!["ItemId"]!.GetValue<string>();
        string limited;
        using (var response = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent("""{"Name":"Search Limited","Password":"limited-secret"}""", Encoding.UTF8, "application/json"), token))
        {
            limited = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        var policy = JsonNode.Parse(await client.GetStringAsync($"/Users/{limited}", token))!["Policy"]!.AsObject();
        policy["EnableAllFolders"] = false;
        policy["EnabledFolders"] = new JsonArray(moviesFolder);
        using (await client.PostAsync(new Uri($"/Users/{limited}/Policy", UriKind.Relative), new StringContent(policy.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
        }

        async Task SearchAsync(string title, string query)
        {
            var result = JsonNode.Parse(await client.GetStringAsync($"/Items?recursive=true&{query}", token))!;
            var names = result["Items"]!.AsArray().Select(i => $"{i!["Name"]} ({i["Type"]})");
            recorder.Note($"{title}: {string.Join(", ", names)} (total {result["TotalRecordCount"]})");
            foreach (var call in Calls.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                recorder.Note($"  {call.Key}: {string.Join(" | ", call.Value)}");
            }

            Calls.Clear();
        }

        await SearchAsync("alp, for the administrator", $"searchTerm=alp&userId={admin}");
        await SearchAsync("alp, movies only", $"searchTerm=alp&userId={admin}&includeItemTypes=Movie");
        await SearchAsync("alp, series only", $"searchTerm=alp&userId={admin}&includeItemTypes=Series");
        await SearchAsync("alp, at most one", $"searchTerm=alp&userId={admin}&limit=1");
        await SearchAsync("alp, under the movies library", $"searchTerm=alp&userId={admin}&parentId={moviesFolder}");
        await SearchAsync("alp, for a user who may not see the shows", $"searchTerm=alp&userId={limited}");
        await SearchAsync("bet, which no external provider knows", $"searchTerm=bet&userId={admin}");
        await SearchAsync("zzz, which nothing finds", $"searchTerm=zzz&userId={admin}");

        recorder.Verify(Suite, "flow-search-providers");
    }

    private static void Log(string provider, SearchProviderQuery query)
        => Calls.GetOrAdd(provider, _ => new ConcurrentQueue<string>()).Enqueue(
            $"{query.SearchTerm} types [{string.Join(",", query.IncludeItemTypes)}] limit {query.Limit?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"} parent {(query.ParentId.HasValue ? "set" : "-")} user {(query.UserId.HasValue ? "set" : "-")}");

    /// <summary>
    /// An external provider answering from a map of terms to items and scores, one at a time.
    /// </summary>
    internal sealed class MapSearch : IExternalSearchProvider
    {
        public MapSearch(string name, int priority)
        {
            Name = name;
            Priority = priority;
        }

        public static ConcurrentDictionary<string, Dictionary<string, (Guid Id, float Score)[]>> Map { get; } = new(StringComparer.Ordinal);

        public string Name { get; }

        public MetadataPluginType Type => MetadataPluginType.SearchProvider;

        public int Priority { get; }

        public bool CanSearch(SearchProviderQuery query) => true;

        public async IAsyncEnumerable<SearchResult> SearchAsync(SearchProviderQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Log(Name, query);
            await Task.Yield();
            if (Map.TryGetValue(Name, out var terms) && terms.TryGetValue(query.SearchTerm, out var results))
            {
                foreach (var (id, score) in results)
                {
                    yield return new SearchResult(id, score);
                }
            }
        }

        async Task<IReadOnlyList<SearchResult>> ISearchProvider.SearchAsync(SearchProviderQuery query, CancellationToken cancellationToken)
        {
            var results = new List<SearchResult>();
            await foreach (var result in SearchAsync(query, cancellationToken))
            {
                results.Add(result);
            }

            return results;
        }
    }

    /// <summary>
    /// An external provider that fails every search.
    /// </summary>
    internal sealed class BrokenSearch : IExternalSearchProvider
    {
        public string Name => "Acceptance Broken";

        public MetadataPluginType Type => MetadataPluginType.SearchProvider;

        public int Priority => 0;

        public bool CanSearch(SearchProviderQuery query) => true;

        public async IAsyncEnumerable<SearchResult> SearchAsync(SearchProviderQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Log(Name, query);
            await Task.Yield();
            throw new InvalidOperationException("The search service is down.");
#pragma warning disable CS0162 // Unreachable: makes this an iterator
            yield break;
#pragma warning restore CS0162
        }

        Task<IReadOnlyList<SearchResult>> ISearchProvider.SearchAsync(SearchProviderQuery query, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The search service is down.");
    }

    /// <summary>
    /// An external provider that only searches when series are asked for.
    /// </summary>
    internal sealed class SeriesSearch : IExternalSearchProvider
    {
        public static (Guid Id, float Score)[] Results { get; set; } = [];

        public string Name => "Acceptance Series";

        public MetadataPluginType Type => MetadataPluginType.SearchProvider;

        public int Priority => 3;

        public bool CanSearch(SearchProviderQuery query) => query.IncludeItemTypes.Contains(BaseItemKind.Series);

        public async IAsyncEnumerable<SearchResult> SearchAsync(SearchProviderQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Log(Name, query);
            await Task.Yield();
            foreach (var (id, score) in Results)
            {
                yield return new SearchResult(id, score);
            }
        }

        Task<IReadOnlyList<SearchResult>> ISearchProvider.SearchAsync(SearchProviderQuery query, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<SearchResult>>([.. Results.Select(r => new SearchResult(r.Id, r.Score))]);
    }
}
