using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Where a movie without a year takes one from when it is refreshed: from a year in its name, from
/// the name of its own folder, or not at all when it lies loose in a library folder whose name has
/// a year. Each movie's year is cleared in the editor (one is renamed to a title with a year, one to
/// a title without the year its folder has) and the movie is refreshed, first by default and then
/// fully without replacing its metadata. Recorded:
/// the year the item answers with, and whether a listing filtered by that year finds it.
/// </summary>
/// <remarks>
/// The files are not real media. The library folder's own name carries a year, so a loose movie
/// would get it if the folder rule ignored the mixed folder.
/// </remarks>
public sealed class MovieYearsAcceptanceTests : IClassFixture<MovieYearsAcceptanceTests.MovieYearsFactory>
{
    private const string Suite = "MovieYears";

    private readonly MovieYearsFactory _factory;

    public MovieYearsAcceptanceTests(MovieYearsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MovieYears_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "movieyears-" + Path.GetFileName(_factory.Root), "Shelf (1999)");
        OfflineLibraries.Write(root, "Kept (2001)/Kept (2001).mkv");
        OfflineLibraries.Write(root, "Plain/Plain.mkv");
        OfflineLibraries.Write(root, "Renamed (2003)/Renamed (2003).mkv");
        OfflineLibraries.Write(root, "Loose.mkv");
        OfflineLibraries.Write(root, "Loose Dated (2005).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Year Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var library = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray()
            .First(v => v!["Name"]!.ToString() == "Year Movies")!["Id"]!.GetValue<string>();

        await RecordAsync("after the scan");

        foreach (var mode in new[] { "Default", "FullRefresh" })
        {
            foreach (var movie in await MoviesAsync())
            {
                var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie["Id"]}?userId={user}", token))!.AsObject();
                var file = Path.GetFileName(dto["Path"]!.GetValue<string>());
                dto["ProductionYear"] = null;
                dto["PremiereDate"] = null;
                if (file.StartsWith("Renamed", StringComparison.Ordinal))
                {
                    dto["Name"] = "Other Title (1987)";
                }
                else if (file.StartsWith("Kept", StringComparison.Ordinal))
                {
                    dto["Name"] = "Kept";
                }

                using var response = await client.PostAsync(new Uri($"/Items/{movie["Id"]}", UriKind.Relative), new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json"), token);
                recorder.Note($"clear the year of {file}: {(int)response.StatusCode}");
            }

            await RecordAsync($"after clearing the years ({mode})");

            var targets = await MoviesAsync();
            await _factory.WhileRefreshingAsync(async () =>
            {
                foreach (var movie in targets)
                {
                    using (await client.PostAsync(new Uri($"/Items/{movie["Id"]}/Refresh?metadataRefreshMode={mode}&imageRefreshMode=None&replaceAllMetadata=false&replaceAllImages=false", UriKind.Relative), null, token))
                    {
                    }
                }
            });

            await RecordAsync($"after a {mode} refresh");
        }

        recorder.Verify(Suite, "movie-years");

        async Task<List<JsonObject>> MoviesAsync()
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={library}&recursive=true&includeItemTypes=Movie&fields=Path&enableImages=false", token))!["Items"]!.AsArray()
                .Select(i => i!.AsObject())
                .OrderBy(i => Path.GetFileName(i["Path"]!.GetValue<string>()), StringComparer.Ordinal)
                .ToList();

        async Task RecordAsync(string stage)
        {
            recorder.Note($"== {stage}");
            foreach (var movie in await MoviesAsync())
            {
                var file = Path.GetFileName(movie["Path"]!.GetValue<string>());
                var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie["Id"]}?userId={user}", token))!;
                var year = item["ProductionYear"]?.ToString();
                var listed = year is null
                    ? "-"
                    : JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={library}&recursive=true&includeItemTypes=Movie&years={year}&enableImages=false", token))!["Items"]!.AsArray()
                        .Any(i => i!["Id"]!.ToString() == movie["Id"]!.ToString()) ? "found" : "not found";
                recorder.Note($"{file}: name \"{item["Name"]}\", year {year ?? "-"}, listing by year: {listed}");
            }
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone.
    /// </summary>
    public sealed class MovieYearsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
