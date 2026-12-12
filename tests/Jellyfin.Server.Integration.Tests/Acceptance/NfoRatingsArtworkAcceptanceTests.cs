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
/// Which ratings and which artwork a scan takes from movie NFO files, one case per movie:
/// ratings named for critics, for their average, for the audience, in other letter case, or
/// unnamed; empty ratings; values with a comma or a sign; several ratings, of which the last
/// wins; and artwork of every aspect, without an aspect inside and outside fanart, several of
/// one type given by URL or by file, and files that do not exist.
/// </summary>
public sealed class NfoRatingsArtworkAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NfoRatingsArtwork";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly AcceptanceApplicationFactory _factory;

    public NfoRatingsArtworkAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NfoRatingsArtwork_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfo-ratings-art-" + Path.GetFileName(_factory.Root));
        var png = Convert.FromBase64String(Png);
        var art = UpstreamStub.FilesUrl + "nfo-ratings-art/";
        foreach (var name in new[] { "banner", "logo", "disc", "landscape", "clearart", "poster", "other", "fanart1", "fanart2", "plain", "blank", "fanart-plain" })
        {
            UpstreamStub.Files[$"nfo-ratings-art/{name}.png"] = (png, "image/png");
        }

        using (var options = new StringContent($$"""{"UserId":"{{user}}","ReleaseDateFormat":"yyyy-MM-dd","SaveImagePathsInNfo":false,"EnablePathSubstitution":false,"EnableExtraThumbsDuplication":false}""", Encoding.UTF8, "application/json"))
        {
            using var response = await client.PostAsync(new Uri("/System/Configuration/xbmcmetadata", UriKind.Relative), options, token);
            response.EnsureSuccessStatusCode();
        }

        void Movie(string name, string body)
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
            OfflineLibraries.Write(root, $"{name}/movie.nfo", $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<movie>\n<title>{name}</title>\n{body}\n</movie>");
        }

        string Rating(string? name, string value) => $"<rating{(name is null ? string.Empty : $" name=\"{name}\"")} max=\"10\"><value>{value}</value><votes>12</votes></rating>";

        Movie("Ratings Imdb", $"<ratings>{Rating("imdb", "6.6")}</ratings>");
        Movie("Ratings Critics", $"<ratings>{Rating("tomatometerallcritics", "88")}</ratings>");
        Movie("Ratings Critics Upper", $"<ratings>{Rating("TomatoMeterAllCritics", "77")}</ratings>");
        Movie("Ratings Critics Average", $"<ratings>{Rating("tomatometeravgcritics", "7.2")}</ratings>");
        Movie("Ratings Audience", $"<ratings>{Rating("tomatometerallaudience", "75")}</ratings>");
        Movie("Ratings Audience Average", $"<ratings>{Rating("tomatometeravgaudience", "3.9")}</ratings>");
        Movie("Ratings Unnamed", $"<ratings>{Rating(null, "5.5")}</ratings>");
        Movie("Ratings Empty", "<ratings><rating name=\"imdb\"/><other>1</other></ratings><ratings/>");
        Movie("Ratings Comma", $"<ratings>{Rating("imdb", "7,3")}</ratings>");
        Movie("Ratings Signed", $"<ratings>{Rating("imdb", "-3")}</ratings>");
        Movie("Ratings Last Wins", $"<ratings>{Rating("imdb", "6")}{Rating("themoviedb", "7")}{Rating("tomatometerallcritics", "64")}{Rating("tomato", "51")}</ratings>");
        Movie("Ratings With Rating", $"<rating>4.4</rating>\n<criticrating>40</criticrating>\n<ratings>{Rating("tomatometerallcritics", "92")}</ratings>");
        Movie("Ratings Before Rating", $"<ratings>{Rating("imdb", "8.8")}</ratings>\n<rating>2.2</rating>");

        Movie("Artwork Aspects", string.Join('\n', new[]
        {
            $"<thumb aspect=\"banner\">{art}banner.png</thumb>",
            $"<thumb aspect=\"clearlogo\">{art}logo.png</thumb>",
            $"<thumb aspect=\"discart\">{art}disc.png</thumb>",
            $"<thumb aspect=\"landscape\">{art}landscape.png</thumb>",
            $"<thumb aspect=\"clearart\">{art}clearart.png</thumb>",
            $"<thumb aspect=\"poster\">{art}poster.png</thumb>",
            $"<thumb aspect=\"other\">{art}other.png</thumb>",
            $"<fanart><thumb>{art}fanart1.png</thumb><thumb>{art}fanart2.png</thumb></fanart>",
        }));
        Movie("Artwork Sonarr", $"<thumb>{art}plain.png</thumb>\n<thumb aspect=\"  \">{art}blank.png</thumb>");
        Movie("Artwork Fanart Aspect", $"<fanart><thumb aspect=\"banner\">{art}fanart-plain.png</thumb></fanart>");

        var local = Path.Combine(root, "Artwork Local");
        OfflineLibraries.Write(root, "Artwork Local/first.png", png);
        OfflineLibraries.Write(root, "Artwork Local/second.png", png);
        OfflineLibraries.Write(root, "Artwork Local/wide.png", png);
        Movie("Artwork Local", string.Join('\n', new[]
        {
            $"<thumb aspect=\"poster\">file://{Path.Combine(local, "missing.png")}</thumb>",
            $"<thumb aspect=\"poster\">file://{Path.Combine(local, "first.png")}</thumb>",
            $"<thumb aspect=\"poster\">file://{Path.Combine(local, "second.png")}</thumb>",
            $"<fanart><thumb>file://{Path.Combine(local, "wide.png")}</thumb></fanart>",
            $"<thumb aspect=\"poster\">{art}poster.png</thumb>",
        }));

        var paths = Path.Combine(root, "Artwork Paths");
        OfflineLibraries.Write(root, "Artwork Paths/first.png", png);
        OfflineLibraries.Write(root, "Artwork Paths/second.png", png);
        OfflineLibraries.Write(root, "Artwork Paths/wide.png", png);
        Movie("Artwork Paths", string.Join('\n', new[]
        {
            $"<thumb aspect=\"poster\">{Path.Combine(paths, "missing.png")}</thumb>",
            $"<thumb aspect=\"poster\">{Path.Combine(paths, "first.png")}</thumb>",
            $"<thumb aspect=\"poster\">{Path.Combine(paths, "second.png")}</thumb>",
            $"<fanart><thumb>{Path.Combine(paths, "wide.png")}</thumb></fanart>",
            $"<thumb aspect=\"poster\">{art}poster.png</thumb>",
        }));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Ratings Artwork", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var movie in movies)
        {
            var name = movie["Name"]!.GetValue<string>();
            if (name.StartsWith("Ratings", StringComparison.Ordinal))
            {
                recorder.Note($"{name}: community {movie["CommunityRating"]?.ToString() ?? "-"}, critic {movie["CriticRating"]?.ToString() ?? "-"}");
                continue;
            }

            var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie["Id"]}/Images", token))!.AsArray()
                .OfType<JsonObject>()
                .Select(i => $"{i["ImageType"]}{(i["ImageIndex"] is null ? string.Empty : "#" + i["ImageIndex"])} {Path.GetFileName(i["Path"]?.GetValue<string>() ?? "-")}")
                .Order(StringComparer.Ordinal);
            recorder.Note($"{name}: {string.Join(", ", images)}");
        }

        recorder.Verify(Suite, "flow-nfo-ratings-artwork");
    }
}
