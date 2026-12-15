using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The play state the NFO files keep for the user the NFO options name, written again when that
/// user's data changes: marking a movie played and unplayed, a rating, a favourite and a plain
/// user data update (which do not rewrite the file), a finished playback, the same for a movie in
/// a library that saves no NFO files, and a change made while no user is named.
/// </summary>
/// <remarks>
/// The files are rewritten in the background; a change is awaited for up to ten seconds, and a
/// file that should stay as it was is read after the next change that should be written (or,
/// while no user is named, after a second and a half). The last played date is recorded as
/// present or absent.
/// </remarks>
public sealed class NfoUserDataAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NfoUserData";

    private static readonly string[] _elements = ["isuserfavorite", "userrating", "playcount", "watched", "lastplayed", "position", "total"];

    private readonly AcceptanceApplicationFactory _factory;

    public NfoUserDataAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NfoUserData_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfouserdata-" + Path.GetFileName(_factory.Root));

        async Task OptionsAsync(string userId)
        {
            using var response = await client.PostAsync(
                new Uri("/System/Configuration/xbmcmetadata", UriKind.Relative),
                new StringContent($$"""{"UserId":{{(userId.Length == 0 ? "null" : $"\"{userId}\"")}},"ReleaseDateFormat":"yyyy-MM-dd","SaveImagePathsInNfo":false,"EnablePathSubstitution":false,"EnableExtraThumbsDuplication":false}""", Encoding.UTF8, "application/json"),
                token);
            response.EnsureSuccessStatusCode();
        }

        await OptionsAsync(user);
        OfflineLibraries.Write(root, "saved/Kept Movie (2001)/Kept Movie (2001).mkv", "not real media");
        OfflineLibraries.Write(root, "saved/Other Movie (2002)/Other Movie (2002).mkv", "not real media");
        OfflineLibraries.Write(root, "plain/Plain Movie (2003)/Plain Movie (2003).mkv", "not real media");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo User Data", "movies", Path.Combine(root, "saved"), saveNfo: true);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo User Data Plain", "movies", Path.Combine(root, "plain"), saveNfo: false);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => m!["Name"]!.GetValue<string>(), m => m!["Id"]!.GetValue<string>());
        recorder.Note("movies: " + string.Join(", ", movies.Keys.Order(StringComparer.Ordinal)));

        string Folder(string movie) => Path.Combine(root, movie.StartsWith("Plain", StringComparison.Ordinal) ? "plain" : "saved", movie);

        string State(string movie)
        {
            var nfo = Directory.Exists(Folder(movie)) ? Directory.EnumerateFiles(Folder(movie), "*.nfo").FirstOrDefault() : null;
            if (nfo is null)
            {
                return "no NFO file";
            }

            // The server may be writing the file at this moment, holding it open: read again shortly.
            string text;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    text = File.ReadAllText(nfo);
                    break;
                }
                catch (IOException) when (attempt < 50)
                {
                    Thread.Sleep(100);
                }
            }

            return string.Join(", ", _elements.Select(e =>
            {
                var match = Regex.Match(text, $"<{e}>([^<]*)</{e}>");
                return !match.Success ? $"{e} -" : e == "lastplayed" ? "lastplayed set" : $"{e} {match.Groups[1].Value}";
            }));
        }

        async Task<string> WaitForChangeAsync(string movie, string before)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            var now = State(movie);
            while (now == before && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, token);
                now = State(movie);
            }

            return now;
        }

        async Task SendAsync(HttpMethod method, string path)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (method == HttpMethod.Post)
            {
                request.Content = new StringContent(path.Contains("/UserData", StringComparison.Ordinal) ? """{"PlayCount":5}""" : "{}", Encoding.UTF8, "application/json");
            }

            using var response = await client.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
        }

        // A change that rewrites the file is awaited.
        async Task WrittenAsync(string title, string movie, HttpMethod method, string path)
        {
            var before = State(movie);
            await SendAsync(method, path);
            recorder.Note($"{title}: {await WaitForChangeAsync(movie, before)}");
        }

        // A change that does not rewrite the file is read after a change of the other movie that does.
        async Task NotWrittenAsync(string title, string movie, HttpMethod method, string path, string marker, HttpMethod markerMethod, string markerPath)
        {
            await SendAsync(method, path);
            var before = State(marker);
            await SendAsync(markerMethod, markerPath);
            await WaitForChangeAsync(marker, before);
            recorder.Note($"{title}: {State(movie)}");
        }

        var kept = movies["Kept Movie (2001)"];
        var other = movies["Other Movie (2002)"];
        var plain = movies.GetValueOrDefault("Plain Movie (2003)");
        recorder.Note($"after the scan: {State("Kept Movie (2001)")}");
        await WrittenAsync("marked played", "Kept Movie (2001)", HttpMethod.Post, $"/UserPlayedItems/{kept}?userId={user}");
        await WrittenAsync("marked unplayed", "Kept Movie (2001)", HttpMethod.Delete, $"/UserPlayedItems/{kept}?userId={user}");
        await WrittenAsync("liked", "Kept Movie (2001)", HttpMethod.Post, $"/UserItems/{kept}/Rating?userId={user}&likes=true");
        await NotWrittenAsync("made a favourite (then the other movie marked played)", "Kept Movie (2001)", HttpMethod.Post, $"/UserFavoriteItems/{kept}?userId={user}", "Other Movie (2002)", HttpMethod.Post, $"/UserPlayedItems/{other}?userId={user}");
        await NotWrittenAsync("user data updated with a play count of 5 (then the other movie marked unplayed)", "Kept Movie (2001)", HttpMethod.Post, $"/UserItems/{kept}/UserData?userId={user}", "Other Movie (2002)", HttpMethod.Delete, $"/UserPlayedItems/{other}?userId={user}");
        await WrittenAsync("rating removed", "Kept Movie (2001)", HttpMethod.Delete, $"/UserItems/{kept}/Rating?userId={user}");
        await SendAsync(HttpMethod.Post, $"/PlayingItems/{kept}?userId={user}");
        await WrittenAsync("played to the end", "Kept Movie (2001)", HttpMethod.Delete, $"/PlayingItems/{kept}?userId={user}&positionTicks=0");

        if (plain is not null)
        {
            await NotWrittenAsync("the movie of the library without NFO files marked played (then the other movie marked played)", "Plain Movie (2003)", HttpMethod.Post, $"/UserPlayedItems/{plain}?userId={user}", "Other Movie (2002)", HttpMethod.Post, $"/UserPlayedItems/{other}?userId={user}");
        }

        await OptionsAsync(string.Empty);
        await SendAsync(HttpMethod.Post, $"/UserPlayedItems/{kept}?userId={user}");
        await Task.Delay(1500, token);
        recorder.Note($"marked played while no user is named: {State("Kept Movie (2001)")}");
        await OptionsAsync(user);
        recorder.Note($"the other movie at the end: {State("Other Movie (2002)")}");

        recorder.Verify(Suite, "flow-nfo-user-data");
    }
}
