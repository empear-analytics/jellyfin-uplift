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
/// Where a trailer without a year takes one from when it is refreshed: from a year in its own name,
/// or, when its name has none, not at all. Each trailer of a movie is listed through the movie's
/// local trailers, its year is cleared in the editor (one trailer is renamed to a title with a year)
/// and it is refreshed, first by default and then fully without replacing its metadata. Recorded:
/// the name and the year each trailer answers with.
/// </summary>
/// <remarks>
/// The files are not real media.
/// </remarks>
public sealed class TrailerYearsAcceptanceTests : IClassFixture<TrailerYearsAcceptanceTests.TrailerYearsFactory>
{
    private const string Suite = "TrailerYears";

    private readonly TrailerYearsFactory _factory;

    public TrailerYearsAcceptanceTests(TrailerYearsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TrailerYears_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "traileryears-" + Path.GetFileName(_factory.Root), "Shelf");
        OfflineLibraries.Write(root, "Feature (2001)/Feature (2001).mkv");
        OfflineLibraries.Write(root, "Feature (2001)/trailers/Teaser (2004).mkv");
        OfflineLibraries.Write(root, "Feature (2001)/trailers/Plain.mkv");
        OfflineLibraries.Write(root, "Feature (2001)/trailers/Renamed (2003).mkv");
        OfflineLibraries.Write(root, "Feature (2001)/Cut-trailer.mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Trailer Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var library = JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={user}", token))!["Items"]!.AsArray()
            .First(v => v!["Name"]!.ToString() == "Trailer Movies")!["Id"]!.GetValue<string>();
        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={library}&recursive=true&includeItemTypes=Movie&enableImages=false", token))!["Items"]!.AsArray()[0]!["Id"]!.GetValue<string>();

        await RecordAsync("after the scan");

        foreach (var mode in new[] { "Default", "FullRefresh" })
        {
            foreach (var trailer in await TrailersAsync())
            {
                var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{trailer["Id"]}?userId={user}", token))!.AsObject();
                var file = Path.GetFileName(dto["Path"]!.GetValue<string>());
                dto["ProductionYear"] = null;
                dto["PremiereDate"] = null;
                if (file.StartsWith("Renamed", StringComparison.Ordinal))
                {
                    dto["Name"] = "Other Title (1987)";
                }

                using var response = await client.PostAsync(new Uri($"/Items/{trailer["Id"]}", UriKind.Relative), new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json"), token);
                recorder.Note($"clear the year of {file}: {(int)response.StatusCode}");
            }

            await RecordAsync($"after clearing the years ({mode})");

            var targets = await TrailersAsync();
            await _factory.WhileRefreshingAsync(async () =>
            {
                foreach (var trailer in targets)
                {
                    using (await client.PostAsync(new Uri($"/Items/{trailer["Id"]}/Refresh?metadataRefreshMode={mode}&imageRefreshMode=None&replaceAllMetadata=false&replaceAllImages=false", UriKind.Relative), null, token))
                    {
                    }
                }
            });

            await RecordAsync($"after a {mode} refresh");
        }

        recorder.Verify(Suite, "trailer-years");

        async Task<List<JsonObject>> TrailersAsync()
            => JsonNode.Parse(await client.GetStringAsync($"/Items/{movie}/LocalTrailers?userId={user}", token))!.AsArray()
                .Select(i => i!.AsObject())
                .OrderBy(i => Path.GetFileName(i["Path"]?.GetValue<string>() ?? string.Empty), StringComparer.Ordinal)
                .ToList();

        async Task RecordAsync(string stage)
        {
            recorder.Note($"== {stage}");
            foreach (var trailer in await TrailersAsync())
            {
                var item = JsonNode.Parse(await client.GetStringAsync($"/Items/{trailer["Id"]}?userId={user}", token))!;
                var file = Path.GetFileName(item["Path"]!.GetValue<string>());
                recorder.Note($"{file}: type {item["Type"]}, name \"{item["Name"]}\", year {item["ProductionYear"]?.ToString() ?? "-"}");
            }
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone.
    /// </summary>
    public sealed class TrailerYearsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
