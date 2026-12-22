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
/// Which libraries the folder view lists under each filter it applies itself: a name from a
/// letter on, excluded types, folders or not, IMDb and TVDB ids, genre ids, item ids, excluded
/// ids, a lowest number and a season number.
/// </summary>
public sealed class FolderViewFiltersAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "FolderViewFilters";

    private readonly AcceptanceApplicationFactory _factory;

    public FolderViewFiltersAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FolderViewFilters_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "folderviewfilters-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "movies/Filtered Movie (2001)/Filtered Movie (2001).mkv", "not real media");
        OfflineLibraries.Write(root, "movies/Filtered Movie (2001)/movie.nfo", "<movie><title>Filtered Movie</title><year>2001</year><genre>Filter Genre</genre><uniqueid type=\"imdb\">tt0000901</uniqueid></movie>");
        OfflineLibraries.Write(root, "shows/Filtered Show/Season 01/Filtered Show - S01E01 - One.mkv", "not real media");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Alpha Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Beta Shows", "tvshows", Path.Combine(root, "shows"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        configuration["EnableFolderView"] = true;
        using (var saved = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"folder view on: {(int)saved.StatusCode}");
        }

        var views = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray().OfType<JsonObject>().ToList();
        var folderView = views.First(v => v["CollectionType"]?.ToString() == "folders")["Id"]!.GetValue<string>();
        var libraries = views.Where(v => v["Name"]?.ToString() is "Alpha Movies" or "Beta Shows").ToDictionary(v => v["Name"]!.GetValue<string>(), v => v["Id"]!.GetValue<string>());
        var genre = JsonNode.Parse(await client.GetStringAsync($"/Genres?userId={user}&searchTerm=Filter%20Genre", token))!["Items"]!.AsArray().FirstOrDefault()?["Id"]?.GetValue<string>() ?? Guid.Empty.ToString("N");

        async Task ListAsync(string title, string query)
        {
            using var response = await client.GetAsync(new Uri($"/Items?userId={user}&parentId={folderView}&sortBy=SortName&enableImages=false&{query}", UriKind.Relative), token);
            var names = response.IsSuccessStatusCode
                ? string.Join(", ", JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Items"]!.AsArray()
                    .Select(i => i!["Name"]!.GetValue<string>())
                    .Where(n => n is "Alpha Movies" or "Beta Shows"))
                : string.Empty;
            recorder.Note($"{title}: {(int)response.StatusCode} [{names}]");
        }

        await ListAsync("no filter", string.Empty);
        await ListAsync("names from B on", "nameStartsWithOrGreater=B");
        await ListAsync("names from Z on", "nameStartsWithOrGreater=Z");
        await ListAsync("collection folders excluded", "excludeItemTypes=CollectionFolder");
        await ListAsync("movies excluded", "excludeItemTypes=Movie");
        await ListAsync("folders only", "isFolder=true");
        await ListAsync("no folders", "isFolder=false");
        await ListAsync("with an IMDb id", "hasImdbId=true");
        await ListAsync("without an IMDb id", "hasImdbId=false");
        await ListAsync("with a TVDB id", "hasTvdbId=true");
        await ListAsync("of the movie's genre", $"genreIds={genre}");
        await ListAsync("the movie library by id", $"ids={libraries["Alpha Movies"]}");
        await ListAsync("the movie library excluded by id", $"excludeItemIds={libraries["Alpha Movies"]}");
        await ListAsync("numbers from 1", "minIndexNumber=1");
        await ListAsync("season 1", "parentIndexNumber=1");
        await ListAsync("locked", "isLocked=true");

        configuration["EnableFolderView"] = false;
        using (await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
        }

        recorder.Verify(Suite, "flow-folder-view-filters");
    }
}
