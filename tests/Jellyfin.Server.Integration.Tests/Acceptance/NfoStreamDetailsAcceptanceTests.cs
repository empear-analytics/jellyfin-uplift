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
/// What a scan takes from the file information of movie NFO files, one case per movie: stream
/// details of a video (3D format, aspect, size, duration) and its subtitles, each 3D format and
/// an unknown one; empty file information, stream details, video and subtitle elements, and
/// comments and unknown elements at each level, each followed by fields that must still be read;
/// and artwork given by plain file paths: without an aspect, with an aspect naming a season,
/// empty, not a path, a file after a URL of the same type, and a missing file.
/// </summary>
public sealed class NfoStreamDetailsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NfoStreamDetails";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly AcceptanceApplicationFactory _factory;

    public NfoStreamDetailsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NfoStreamDetails_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfo-stream-details-" + Path.GetFileName(_factory.Root));
        var png = Convert.FromBase64String(Png);
        var art = UpstreamStub.FilesUrl + "nfo-stream-details/";
        UpstreamStub.Files["nfo-stream-details/poster.png"] = (png, "image/png");

        using (var options = new StringContent($$"""{"UserId":"{{user}}","ReleaseDateFormat":"yyyy-MM-dd","SaveImagePathsInNfo":false,"EnablePathSubstitution":false,"EnableExtraThumbsDuplication":false}""", Encoding.UTF8, "application/json"))
        {
            using var response = await client.PostAsync(new Uri("/System/Configuration/xbmcmetadata", UriKind.Relative), options, token);
            response.EnsureSuccessStatusCode();
        }

        void Movie(string name, string body)
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
            OfflineLibraries.Write(root, $"{name}/movie.nfo", $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<movie>\n<title>{name}</title>\n{body}\n<tagline>read after the file information</tagline>\n</movie>");
        }

        string Video(string inner) => $"<fileinfo><streamdetails><video>{inner}</video></streamdetails></fileinfo>";

        Movie("Details Full", "<fileinfo><streamdetails><video><codec>h264</codec><format3d>HSBS</format3d><aspect> 2.35 </aspect><width>1920</width><height>800</height><durationinseconds>5400</durationinseconds></video><audio><codec>aac</codec><channels>6</channels></audio><subtitle><language>eng</language></subtitle></streamdetails></fileinfo>");
        foreach (var format in new[] { "HTAB", "FTAB", "FSBS", "MVC", "fsbs", "Anaglyph" })
        {
            Movie($"Details 3D {format}", Video($"<format3d>{format}</format3d>"));
        }

        Movie("Details Empty File Info", "<fileinfo/>\n<plot>read after an empty fileinfo</plot>");
        Movie("Details Empty Stream Details", "<fileinfo><streamdetails/><other>skipped</other></fileinfo>\n<plot>read after empty streamdetails</plot>");
        Movie("Details Empty Video", "<fileinfo><streamdetails><video/><subtitle/><video><width>640</width></video></streamdetails></fileinfo>\n<plot>read after empty video and subtitle</plot>");
        Movie("Details Comments", "<fileinfo>text<!-- a comment --><unknown><deep>1</deep></unknown><streamdetails>text<!-- a comment --><container>mkv</container><video>text<!-- a comment --><bitrate>1</bitrate><height>480</height></video><subtitle>text<!-- a comment --><forced>no</forced><language>fre</language></subtitle></streamdetails></fileinfo>\n<plot>read after comments and unknown elements</plot>");
        Movie("Details Subtitle Without Language", "<fileinfo><streamdetails><subtitle><forced>no</forced></subtitle></streamdetails></fileinfo>");

        void Files(string movie, params string[] names)
        {
            foreach (var name in names)
            {
                OfflineLibraries.Write(root, $"{movie}/art/{name}.png", png);
            }
        }

        string P(string movie, string name) => Path.Combine(root, movie, "art", name + ".png");

        Files("Thumbs No Aspect", "plain");
        Movie("Thumbs No Aspect", $"<thumb>{P("Thumbs No Aspect", "plain")}</thumb>");
        Files("Thumbs Skipped", "season", "wide");
        Movie("Thumbs Skipped", string.Join('\n', new[]
        {
            $"<thumb aspect=\"season.poster\">{P("Thumbs Skipped", "season")}</thumb>",
            "<thumb aspect=\"banner\"></thumb>",
            "<thumb aspect=\"landscape\">not a path at all</thumb>",
            $"<thumb aspect=\"landscape\">{P("Thumbs Skipped", "wide")}</thumb>",
        }));
        Files("Thumbs Url Then File", "first");
        Movie("Thumbs Url Then File", $"<thumb aspect=\"poster\">{art}poster.png</thumb>\n<thumb aspect=\"poster\">{P("Thumbs Url Then File", "first")}</thumb>");
        Files("Thumbs File Then File", "first", "second", "wide");
        Movie("Thumbs File Then File", string.Join('\n', new[]
        {
            $"<thumb aspect=\"landscape\">{P("Thumbs File Then File", "missing")}</thumb>",
            $"<thumb aspect=\"landscape\">{P("Thumbs File Then File", "first")}</thumb>",
            $"<thumb aspect=\"landscape\">{P("Thumbs File Then File", "second")}</thumb>",
            $"<fanart><thumb aspect=\"season.fanart\">{P("Thumbs File Then File", "wide")}</thumb></fanart>",
        }));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Stream Details", "movies", root);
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
            var id = movie["Id"]!.GetValue<string>();
            if (name.StartsWith("Details", StringComparison.Ordinal))
            {
                var item = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}/Items/{id}", token))!;
                recorder.Note($"{name}: 3D {item["Video3DFormat"]?.ToString() ?? "-"}, aspect {item["AspectRatio"]?.ToString() ?? "-"}, size {item["Width"]?.ToString() ?? "-"}x{item["Height"]?.ToString() ?? "-"}, run time {item["RunTimeTicks"]?.ToString() ?? "-"}, subtitles {item["HasSubtitles"]?.ToString() ?? "-"}, plot {item["Overview"]?.ToString() ?? "-"}, tagline {item["Taglines"]?[0]?.ToString() ?? "-"}");
                continue;
            }

            var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}/Images", token))!.AsArray()
                .OfType<JsonObject>()
                .Select(i => $"{i["ImageType"]}{(i["ImageIndex"] is null ? string.Empty : "#" + i["ImageIndex"])} {Path.GetFileName(i["Path"]?.GetValue<string>() ?? "-")}")
                .Order(StringComparer.Ordinal);
            recorder.Note($"{name}: {string.Join(", ", images)}");
        }

        recorder.Verify(Suite, "flow-nfo-stream-details");
    }
}
