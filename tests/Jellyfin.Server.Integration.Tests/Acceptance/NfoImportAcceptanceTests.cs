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
/// What a scan reads from movie NFO files beyond the basics: the play state of the user the NFO
/// options name (played, play count, last played), locked fields with a name that is not a
/// field, a locked item, the aspect ratio, countries, both YouTube trailer forms, ratings in and
/// out of range, a release date without a year, a runtime with its unit; the same elements with
/// values that cannot be read; a library scanned while the NFO options name a user that does
/// not exist; and the play state again after the movies are refreshed.
/// </summary>
public sealed class NfoImportAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NfoImport";

    private readonly AcceptanceApplicationFactory _factory;

    public NfoImportAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NfoImport_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfoimport-" + Path.GetFileName(_factory.Root));

        async Task OptionsAsync(string userId)
        {
            using var response = await client.PostAsync(
                new Uri("/System/Configuration/xbmcmetadata", UriKind.Relative),
                new StringContent($$"""{"UserId":"{{userId}}","ReleaseDateFormat":"yyyy-MM-dd","SaveImagePathsInNfo":false,"EnablePathSubstitution":false,"EnableExtraThumbsDuplication":false}""", Encoding.UTF8, "application/json"),
                token);
            response.EnsureSuccessStatusCode();
        }

        void Movie(string library, string name, string body)
        {
            OfflineLibraries.Write(root, $"{library}/{name}/{name}.mkv", "not real media");
            OfflineLibraries.Write(root, $"{library}/{name}/movie.nfo", $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<movie>\n<title>{name}</title>\n{body}\n</movie>");
        }

        const string Full = """
            <watched>true</watched>
            <playcount>3</playcount>
            <lastplayed>2020-05-06 07:08:09</lastplayed>
            <aspectratio>2.35:1</aspectratio>
            <country>Sweden / Norway / </country>
            <trailer>plugin://plugin.video.youtube/?action=play_video&amp;videoid=oldform</trailer>
            <trailer>plugin://plugin.video.youtube/play/?video_id=newform</trailer>
            <trailer>https://trailers.invalid/other.mp4</trailer>
            <communityrating>11</communityrating>
            <rating>7,5</rating>
            <releasedate>1999-12-31</releasedate>
            <runtime>95 min</runtime>
            """;
        const string Unreadable = """
            <watched>false</watched>
            <playcount>many</playcount>
            <lastplayed>yesterday</lastplayed>
            <lockedfields> </lockedfields>
            <lockdata>yes</lockdata>
            <aspectratio></aspectratio>
            <country> / </country>
            <trailer></trailer>
            <communityrating>8.5</communityrating>
            <rating>-1</rating>
            <year>1700</year>
            <releasedate>31/12/1999</releasedate>
            <runtime>long</runtime>
            """;
        Movie("ghost", "Ghost User Movie", Full);
        Movie("main", "Full Movie", Full);
        Movie("main", "Unreadable Movie", Unreadable);
        Movie("main", "Locked Movie", "<watched>true</watched>\n<playcount>2</playcount>\n<lockedfields>Name|NotAField|Genres</lockedfields>\n<lockdata>true</lockdata>");
        Movie("main", "Year Movie", "<year>1988</year>\n<releasedate>1999-12-31</releasedate>\n<communityrating>-0.5</communityrating>");
        OfflineLibraries.DisableRemoteFetchers(_factory);

        // The first library is scanned while the options name a user that does not exist.
        await OptionsAsync("0badc0de-0000-4000-8000-000000000042");
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Import Ghost", "movies", Path.Combine(root, "ghost"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await OptionsAsync(user);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Import", "movies", Path.Combine(root, "main"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(m => m!["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var movie in movies)
        {
            var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie!["Id"]}?userId={user}", token))!;
            var data = item["UserData"]!;
            string Value(string name) => item[name] switch
            {
                null => "-",
                JsonArray array => array.Count == 0 ? "none" : string.Join(" | ", array.Select(a => a is JsonObject o ? o["Url"]?.ToString() ?? o.ToJsonString() : a!.ToString()).Order(StringComparer.Ordinal)),
                var v => v.ToString(),
            };

            recorder.Note($"-- {item["Name"]}");
            recorder.Note($"user data: played {data["Played"]}, play count {data["PlayCount"]}, last played {data["LastPlayedDate"]?.ToString() ?? "-"}");
            recorder.Note($"locked fields {Value("LockedFields")}, lock data {Value("LockData")}, aspect ratio {Value("AspectRatio")}, countries {Value("ProductionLocations")}");
            recorder.Note($"trailers {Value("RemoteTrailers")}");
            recorder.Note($"community rating {Value("CommunityRating")}, year {Value("ProductionYear")}, premiere {Value("PremiereDate")}, runtime ticks {Value("RunTimeTicks")}");
        }

        // The play state again, after the movies are refreshed from their NFO files.
        await _factory.WhileRefreshingAsync(async () =>
        {
            foreach (var movie in movies)
            {
                using (await client.PostAsync(new Uri($"/Items/{movie!["Id"]}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=None&replaceAllMetadata=false", UriKind.Relative), null, token))
                {
                }
            }
        });
        foreach (var movie in movies)
        {
            var data = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie!["Id"]}?userId={user}", token))!["UserData"]!;
            recorder.Note($"after a refresh, {movie["Name"]}: played {data["Played"]}, play count {data["PlayCount"]}, last played {data["LastPlayedDate"]?.ToString() ?? "-"}");
        }

        recorder.Verify(Suite, "flow-nfo-import");
    }
}
