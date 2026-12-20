using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Server.Integration.Tests;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The library endpoints around the edges: the options offered for a new and an existing library
/// of each kind, deleting several items at once (by an administrator, an API key and a user who
/// may not), downloads of what may and may not be downloaded, reports of updated movies, shows and
/// media from outside, theme media taken from the parent, ancestors, similar items of what has
/// none, a library refresh, and the answers for items that are not there.
/// </summary>
public sealed class LibraryEndpointsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LibraryEndpoints";
    private const string Unknown = "0badc0de000040008000000000000001";

    private readonly AcceptanceApplicationFactory _factory;

    public LibraryEndpointsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LibraryEndpoints_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);

        recorder.Note("-- options for a library");
        foreach (var type in new[] { string.Empty, "movies", "tvshows", "music", "musicvideos", "books", "homevideos", "photos", "boxsets", "playlists" })
        {
            foreach (var isNew in new[] { true, false })
            {
                var query = (type.Length == 0 ? string.Empty : $"libraryContentType={type}&") + $"isNewLibrary={isNew.ToString().ToLowerInvariant()}";
                var options = JsonNode.Parse(await admin.GetStringAsync($"/Libraries/AvailableOptions?{query}", token))!;
                static string List(JsonNode? list) => string.Join(", ", list?.AsArray().Select(o => $"{o!["Name"]}{(o["DefaultEnabled"]!.GetValue<bool>() ? "*" : string.Empty)}") ?? []);
                recorder.Note($"{(type.Length == 0 ? "no type" : type)}, {(isNew ? "new" : "existing")}: savers [{List(options["MetadataSavers"])}] readers [{List(options["MetadataReaders"])}] subtitles [{List(options["SubtitleFetchers"])}] lyrics [{List(options["LyricFetchers"])}] segments [{List(options["MediaSegmentProviders"])}]");
                foreach (var typeOptions in options["TypeOptions"]!.AsArray())
                {
                    recorder.Note($"  {typeOptions!["Type"]}: metadata [{List(typeOptions["MetadataFetchers"])}] images [{List(typeOptions["ImageFetchers"])}] image types {string.Join("+", typeOptions["SupportedImageTypes"]!.AsArray().Select(t => t!.GetValue<string>()))}");
                }
            }
        }

        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "libraryendpoints-" + Path.GetFileName(_factory.Root));
        var movies = Path.Combine(root, "movies");
        foreach (var (name, ids) in new[] { ("Edge One", "<tmdbid>101</tmdbid><imdbid>tt0000101</imdbid>"), ("Edge Two", "<tmdbid>102</tmdbid>"), ("Edge Three", string.Empty), ("Edge Four", string.Empty) })
        {
            OfflineLibraries.Write(movies, $"{name} (2001)/{name} (2001).mkv");
            OfflineLibraries.Write(movies, $"{name} (2001)/{name} (2001).nfo", $"<movie><title>{name}</title><year>2001</year>{ids}</movie>");
        }

        await OfflineLibraries.AddAsync(_factory, admin, "Edge Movies", "movies", movies);
        var shows = Path.Combine(root, "shows");
        OfflineLibraries.Write(shows, "Edge Show/tvshow.nfo", "<tvshow><title>Edge Show</title><tvdbid>201</tvdbid></tvshow>");
        OfflineLibraries.Write(shows, "Edge Show/backdrops/Edge Show theme.mkv");
        OfflineLibraries.Write(shows, "Edge Show/theme.mp3");
        OfflineLibraries.Write(shows, "Edge Show/Season 1/Edge Show S01E01.mkv");
        await OfflineLibraries.AddAsync(_factory, admin, "Edge Shows", "tvshows", shows);
        await _factory.ScanLibraryAsync();

        async Task<string> IdAsync(string type, string name)
            => JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&searchTerm={Uri.EscapeDataString(name)}", token))!["Items"]![0]!["Id"]!.GetValue<string>();
        var episode = await IdAsync("Episode", "Edge Show S01E01");
        var series = await IdAsync("Series", "Edge Show");

        async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url)
        {
            using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative));
            return await client.SendAsync(request, token);
        }

        async Task NoteAsync(string title, HttpClient client, HttpMethod method, string url)
        {
            using var response = await SendAsync(client, method, url);
            recorder.Note($"{title}: {(int)response.StatusCode}");
        }

        recorder.Note("-- items that are not there");
        foreach (var path in new[] { "File", "ThemeSongs", "ThemeVideos", "ThemeMedia", "Ancestors", "Download", "Similar" })
        {
            await NoteAsync($"{path} of an unknown item", admin, HttpMethod.Get, $"/Items/{Unknown}/{path}?userId={user}");
        }

        await NoteAsync("deleting an unknown item", admin, HttpMethod.Delete, $"/Items/{Unknown}");

        recorder.Note("-- theme media, ancestors and similar items");
        async Task NoteNamesAsync(string title, string url, string list = "Items")
        {
            var body = JsonNode.Parse(await admin.GetStringAsync(url, token))!;
            var items = list.Length == 0 ? body.AsArray() : body[list]!.AsArray();
            recorder.Note($"{title}: {string.Join(", ", items.Select(i => $"{i!["Name"]} ({i["Type"]})"))}");
        }

        await NoteNamesAsync("theme videos of the episode", $"/Items/{episode}/ThemeVideos?userId={user}");
        await NoteNamesAsync("theme videos of the episode, from its parents", $"/Items/{episode}/ThemeVideos?userId={user}&inheritFromParent=true");
        await NoteNamesAsync("theme songs of the episode, from its parents", $"/Items/{episode}/ThemeSongs?userId={user}&inheritFromParent=true");
        await NoteNamesAsync("theme videos of the library root", $"/Items/{Guid.Empty:N}/ThemeVideos?userId={user}");
        await NoteNamesAsync("theme videos of the server root", $"/Items/{Guid.Empty:N}/ThemeVideos");
        await NoteNamesAsync("ancestors of the episode", $"/Items/{episode}/Ancestors?userId={user}", string.Empty);
        await NoteNamesAsync("ancestors of the episode, for no user", $"/Items/{episode}/Ancestors", string.Empty);
        await NoteNamesAsync("similar to the episode", $"/Items/{episode}/Similar?userId={user}");
        var genre = JsonNode.Parse(await admin.GetStringAsync($"/Genres?userId={user}&limit=1", token))!["Items"]!.AsArray().FirstOrDefault()?["Id"]?.GetValue<string>();
        if (genre is not null)
        {
            await NoteNamesAsync("similar to a genre", $"/Items/{genre}/Similar?userId={user}");
        }

        recorder.Note("-- updates reported from outside");
        await NoteAsync("movies updated, by IMDb id", admin, HttpMethod.Post, "/Library/Movies/Updated?imdbId=tt0000101");
        await NoteAsync("movies updated, by TMDb id", admin, HttpMethod.Post, "/Library/Movies/Updated?tmdbId=102");
        await NoteAsync("movies updated, by no id", admin, HttpMethod.Post, "/Library/Movies/Updated");
        await NoteAsync("movies added, by TMDb id", admin, HttpMethod.Post, "/Library/Movies/Added?tmdbId=101");
        await NoteAsync("series updated, by TVDb id", admin, HttpMethod.Post, "/Library/Series/Updated?tvdbId=201");
        await NoteAsync("series added, by an unknown TVDb id", admin, HttpMethod.Post, "/Library/Series/Added?tvdbId=999");
        using (var response = await admin.PostAsync(new Uri("/Library/Media/Updated", UriKind.Relative), new StringContent($$"""{"Updates":[{"Path":"{{Path.Combine(movies, "Edge One (2001)").Replace("\\", "\\\\", StringComparison.Ordinal)}}","UpdateType":"Modified"}]}""", Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"media updated, by path: {(int)response.StatusCode}");
        }

        await NoteAsync("library refresh", admin, HttpMethod.Post, "/Library/Refresh");
        await _factory.ScanLibraryAsync();

        recorder.Note("-- downloads");
        await NoteAsync("the administrator downloads a movie", admin, HttpMethod.Get, $"/Items/{await IdAsync("Movie", "Edge One")}/Download");
        await NoteAsync("the administrator downloads the series", admin, HttpMethod.Get, $"/Items/{series}/Download");
        await NoteAsync("the administrator gets a movie's file", admin, HttpMethod.Get, $"/Items/{await IdAsync("Movie", "Edge One")}/File");

        string limited;
        using (var response = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent("""{"Name":"Edge Limited","Password":"edge-secret"}""", Encoding.UTF8, "application/json"), token))
        {
            limited = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        var policy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{limited}", token))!["Policy"]!.AsObject();
        policy["EnableContentDownloading"] = false;
        policy["EnableContentDeletion"] = false;
        using (await admin.PostAsync(new Uri($"/Users/{limited}/Policy", UriKind.Relative), new StringContent(policy.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
        }

        const string Header = "MediaBrowser Client=\"Jellyfin Acceptance\", DeviceId=\"edge-limited\", Device=\"Edge\", Version=\"10.8.0\"";
        using var limitedClient = _factory.CreateClient();
        using (var anonymous = _factory.CreateClient())
        {
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, Header);
            using var login = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), new StringContent("""{"Username":"Edge Limited","Pw":"edge-secret"}""", Encoding.UTF8, "application/json"), token);
            limitedClient.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, Header + $", Token={JsonNode.Parse(await login.Content.ReadAsStringAsync(token))!["AccessToken"]}");
        }

        using (await admin.PostAsync(new Uri("/Auth/Keys?app=Edge", UriKind.Relative), null, token))
        {
        }

        var key = JsonNode.Parse(await admin.GetStringAsync("/Auth/Keys", token))!["Items"]!.AsArray().First(k => k!["AppName"]!.GetValue<string>() == "Edge")!["AccessToken"]!.GetValue<string>();
        using var keyed = _factory.CreateClient();
        keyed.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, $"MediaBrowser Token=\"{key}\"");

        await NoteAsync("a user who may not download downloads a movie", limitedClient, HttpMethod.Get, $"/Items/{await IdAsync("Movie", "Edge One")}/Download");
        await NoteAsync("an API key downloads a movie", keyed, HttpMethod.Get, $"/Items/{await IdAsync("Movie", "Edge One")}/Download");
        await NoteAsync("an API key downloads the series", keyed, HttpMethod.Get, $"/Items/{series}/Download");

        recorder.Note("-- deleting several items");
        await NoteAsync("the user who may not delete deletes two movies", limitedClient, HttpMethod.Delete, $"/Items?ids={await IdAsync("Movie", "Edge One")},{await IdAsync("Movie", "Edge Two")}");
        await NoteAsync("the administrator deletes a movie and an unknown item", admin, HttpMethod.Delete, $"/Items?ids={await IdAsync("Movie", "Edge Three")},{Unknown}");
        await NoteAsync("the administrator deletes two movies", admin, HttpMethod.Delete, $"/Items?ids={await IdAsync("Movie", "Edge One")},{await IdAsync("Movie", "Edge Two")}");
        await NoteAsync("an API key deletes a movie", keyed, HttpMethod.Delete, $"/Items?ids={await IdAsync("Movie", "Edge Four")}");
        recorder.Note("movie folders left: " + string.Join(", ", Directory.EnumerateDirectories(movies).Select(Path.GetFileName).Order(StringComparer.Ordinal)));

        recorder.Verify(Suite, "flow-library-endpoints");
    }
}
