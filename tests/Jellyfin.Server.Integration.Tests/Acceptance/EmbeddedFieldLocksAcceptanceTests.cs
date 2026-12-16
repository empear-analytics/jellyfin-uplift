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
/// Which of a movie's edited fields the metadata stored in its file overwrites on a full refresh:
/// the rating, genres, studios, overview, title and year are edited on three movies with the
/// same tags; one keeps its genres and studios locked, one has all its data locked; each is
/// refreshed in full, first keeping what it has and then replacing everything. Recorded after
/// each step: the title, rating, genres, studios, overview, year and date of each movie.
/// </summary>
/// <remarks>
/// The files are not real media; the stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/>
/// gives each the same container tags. Titles from the file are turned on for the library.
/// </remarks>
public sealed class EmbeddedFieldLocksAcceptanceTests : IClassFixture<EmbeddedFieldLocksAcceptanceTests.EmbeddedFieldLocksFactory>
{
    private const string Suite = "EmbeddedFieldLocks";

    private const string Probe = """
        { "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720 } ],
          "format": { "format_name": "matroska", "duration": "600.0", "bit_rate": "1000000",
            "tags": { "title": "Embedded Title", "genre": "Drama;Thriller", "copyright": "Tag Studio", "iTunEXTC": "mpaa|PG-13|300|", "description": "Embedded overview.", "date": "1995", "originaldate": "1995-06-15" } } }
        """;

    private static readonly string[] _movies = ["Open (2000)", "Fenced (2000)", "Sealed (2000)"];

    private readonly EmbeddedFieldLocksFactory _factory;

    public EmbeddedFieldLocksAcceptanceTests(EmbeddedFieldLocksFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EmbeddedFieldLocks_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "fieldlocks-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);
        foreach (var movie in _movies)
        {
            OfflineLibraries.Write(root, $"{movie}/{movie}.mkv", [0x1A, 0x45, 0xDF, 0xA3]);
            OfflineLibraries.Write(root, $"{movie}/{movie}.mkv.probe.json", Probe);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Locked Movies", "movies", root);
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == "Locked Movies")!;
        var options = folder["LibraryOptions"]!.AsObject().DeepClone().AsObject();
        options["EnableEmbeddedTitles"] = true;
        using (var set = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), Json(new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options }), token))
        {
            recorder.Note($"titles from the file turned on: {(int)set.StatusCode}");
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var ids = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => Path.GetFileName(Path.GetDirectoryName(m!["Path"]!.GetValue<string>()))!, m => m!["Id"]!.GetValue<string>());
        await ShowAsync("after the scan");

        foreach (var movie in _movies)
        {
            var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{ids[movie]}?userId={user}", token))!.AsObject();
            dto["Name"] = "Edited " + movie[..movie.IndexOf(' ', StringComparison.Ordinal)];
            dto["OfficialRating"] = "R";
            dto["Genres"] = new JsonArray("Edited Genre");
            dto["Studios"] = new JsonArray(new JsonObject { ["Name"] = "Edited Studio" });
            dto["Overview"] = "Edited overview.";
            dto["ProductionYear"] = 2010;
            dto["PremiereDate"] = "2010-03-03T00:00:00.0000000Z";
            dto["LockedFields"] = movie.StartsWith("Fenced", StringComparison.Ordinal) ? new JsonArray("Genres", "Studios", "OfficialRating", "Overview", "Name") : new JsonArray();
            dto["LockData"] = movie.StartsWith("Sealed", StringComparison.Ordinal);
            using var response = await client.PostAsync(new Uri($"/Items/{ids[movie]}", UriKind.Relative), Json(dto), token);
            recorder.Note($"{movie} edited: {(int)response.StatusCode}");
        }

        await ShowAsync("after the edits");
        await RefreshAllAsync(replace: false);
        await ShowAsync("after a full refresh keeping what they have");
        await RefreshAllAsync(replace: true);
        await ShowAsync("after a full refresh replacing everything");

        recorder.Verify(Suite, "embedded-field-locks");

        async Task RefreshAllAsync(bool replace)
            => await _factory.WhileRefreshingAsync(async () =>
            {
                foreach (var movie in _movies)
                {
                    using (await client.PostAsync(new Uri($"/Items/{ids[movie]}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=None&replaceAllMetadata={(replace ? "true" : "false")}", UriKind.Relative), null, token))
                    {
                    }
                }
            });

        async Task ShowAsync(string stage)
        {
            recorder.Note($"== {stage}");
            foreach (var movie in _movies)
            {
                var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{ids[movie]}?userId={user}", token))!;
                var genres = string.Join(", ", (item["Genres"]?.AsArray() ?? []).Select(g => g!.ToString()));
                var studios = string.Join(", ", (item["Studios"]?.AsArray() ?? []).Select(s => s!["Name"]!.ToString()));
                var date = item["PremiereDate"]?.GetValue<string>();
                recorder.Note($"{movie}: \"{item["Name"]}\", rating {item["OfficialRating"]?.ToString() ?? "-"}, genres [{genres}], studios [{studios}], overview {item["Overview"]?.ToString() ?? "-"}, year {item["ProductionYear"]?.ToString() ?? "-"}, date {(date is null ? "-" : date[..4])}");
            }
        }

        static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class EmbeddedFieldLocksFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
