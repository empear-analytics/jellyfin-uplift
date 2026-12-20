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
/// Extras that belong to one version of a movie: a trailer and a sample named after the 2160p
/// version, a trailer named after the plain one and a featurette in the extras folder, listed for
/// each version; a movie marked played and unplayed, as each version then reads; and where playback
/// of a trailer, a sample and the movie stops, as each then resumes.
/// </summary>
public sealed class VersionExtrasAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "VersionExtras";

    private readonly AcceptanceApplicationFactory _factory;

    public VersionExtrasAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task VersionExtras_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "versionextras-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "Cut (2001)/Cut (2001).mkv");
        OfflineLibraries.Write(root, "Cut (2001)/Cut (2001).nfo", "<movie><title>Cut</title><year>2001</year><runtime>100</runtime></movie>");
        OfflineLibraries.Write(root, "Cut (2001)/Cut (2001) - [2160p].mkv");
        OfflineLibraries.Write(root, "Cut (2001)/Cut (2001) - [2160p]-trailer.mkv");
        OfflineLibraries.Write(root, "Cut (2001)/Cut (2001) - [2160p]-sample.mkv");
        OfflineLibraries.Write(root, "Cut (2001)/Cut (2001)-trailer.mkv");
        OfflineLibraries.Write(root, "Cut (2001)/extras/Behind The Cut.mkv");
        await OfflineLibraries.AddAsync(_factory, client, "Version Extras", "movies", root);
        await _factory.ScanLibraryAsync();

        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&searchTerm=Cut", token))!["Items"]![0]!;
        var primary = movie["Id"]!.GetValue<string>();
        var sources = JsonNode.Parse(await client.GetStringAsync($"/Items/{primary}?userId={user}", token))!["MediaSources"]!.AsArray();
        var versions = sources.Select(s => (Name: s!["Name"]!.GetValue<string>(), Id: s["Id"]!.GetValue<string>())).OrderBy(v => v.Name, StringComparer.Ordinal).ToList();
        recorder.Note("versions: " + string.Join(", ", versions.Select(v => v.Name)));

        static string Names(JsonArray items) => string.Join(", ", items.Select(i => $"{i!["Name"]} ({i["ExtraType"]?.ToString() ?? i["Type"]?.ToString()})").Order(StringComparer.Ordinal));
        foreach (var (name, id) in versions)
        {
            recorder.Note($"{name}: trailers {Names(JsonNode.Parse(await client.GetStringAsync($"/Items/{id}/LocalTrailers?userId={user}", token))!.AsArray())}; features {Names(JsonNode.Parse(await client.GetStringAsync($"/Items/{id}/SpecialFeatures?userId={user}", token))!.AsArray())}");
        }

        async Task NotePlayedAsync(string title)
        {
            var states = new System.Collections.Generic.List<string>();
            foreach (var (name, id) in versions)
            {
                var data = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!["UserData"]!;
                states.Add($"{name} played {data["Played"]}, count {data["PlayCount"]}, position {data["PlaybackPositionTicks"]}");
            }

            recorder.Note($"{title}: {string.Join("; ", states)}");
        }

        await NotePlayedAsync("at first");
        using (await client.PostAsync(new Uri($"/UserPlayedItems/{versions[0].Id}?userId={user}", UriKind.Relative), null, token))
        {
        }

        await NotePlayedAsync($"{versions[0].Name} marked played");
        using (await client.DeleteAsync(new Uri($"/UserPlayedItems/{versions[1].Id}?userId={user}", UriKind.Relative), token))
        {
        }

        await NotePlayedAsync($"{versions[1].Name} marked unplayed");

        recorder.Note("-- where playback stops");
        var trailers = JsonNode.Parse(await client.GetStringAsync($"/Items/{primary}/LocalTrailers?userId={user}", token))!.AsArray();
        var extras = JsonNode.Parse(await client.GetStringAsync($"/Items/{versions.First(v => v.Name.Contains("2160p", StringComparison.Ordinal)).Id}/SpecialFeatures?userId={user}", token))!.AsArray();
        var targets = trailers.Concat(extras).Select(i => (Name: $"{i!["Name"]} ({i["ExtraType"]})", Id: i["Id"]!.GetValue<string>())).Append((Name: "Cut (movie)", Id: primary)).DistinctBy(t => t.Id).ToList();
        foreach (var (name, id) in targets)
        {
            async Task ReportAsync(string path, string json)
            {
                using var response = await client.PostAsync(new Uri(path, UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            }

            await ReportAsync("/Sessions/Playing", $$"""{"ItemId":"{{id}}","PlaySessionId":"extras-{{id}}","PositionTicks":0}""");
            await ReportAsync("/Sessions/Playing/Stopped", $$"""{"ItemId":"{{id}}","PlaySessionId":"extras-{{id}}","PositionTicks":6000000000}""");
            var data = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!["UserData"]!;
            recorder.Note($"{name} stopped at 10 minutes: position {data["PlaybackPositionTicks"]}, played {data["Played"]}, count {data["PlayCount"]}");
        }

        recorder.Note("-- the 2160p version and its extras removed");
        foreach (var file in new[] { "Cut (2001) - [2160p].mkv", "Cut (2001) - [2160p]-trailer.mkv", "Cut (2001) - [2160p]-sample.mkv" })
        {
            File.Delete(Path.Combine(root, "Cut (2001)", file));
        }

        await _factory.ScanLibraryAsync();
        var left = JsonNode.Parse(await client.GetStringAsync($"/Items/{primary}?userId={user}", token))!["MediaSources"]!.AsArray();
        recorder.Note("versions: " + string.Join(", ", left.Select(s => s!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal)));
        recorder.Note($"trailers: {Names(JsonNode.Parse(await client.GetStringAsync($"/Items/{primary}/LocalTrailers?userId={user}", token))!.AsArray())}; features {Names(JsonNode.Parse(await client.GetStringAsync($"/Items/{primary}/SpecialFeatures?userId={user}", token))!.AsArray())}");

        recorder.Verify(Suite, "flow-version-extras");
    }
}
