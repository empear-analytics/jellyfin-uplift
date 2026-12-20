using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a movie with two versions shows as watched and resumable: the movie stopped halfway; then
/// the other version started more recently; then the other version finished more recently; then the
/// movie itself played again, most recently of all. Recorded: the user data of the movie, read alone
/// and in a list, of each version, and the items to resume, after each step.
/// </summary>
public sealed class VersionResumeAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "VersionResume";
    private const long Halfway = 30_000_000_000L;

    private readonly AcceptanceApplicationFactory _factory;

    public VersionResumeAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task VersionResume_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "version-resume-" + Path.GetFileName(_factory.Root));

        OfflineLibraries.Write(root, "Twice (2020)/Twice (2020) - 720p.mkv");
        OfflineLibraries.Write(root, "Twice (2020)/Twice (2020) - 1080p.mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Version Resume", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var listedMovies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray();
        var primary = listedMovies.First(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items/{primary}?userId={user}", token))!;
        var versions = movie["MediaSources"]!.AsArray().Select(s => (Id: s!["Id"]!.GetValue<string>(), Name: s["Name"]!.GetValue<string>())).ToList();
        var other = versions.First(v => !v.Id.Equals(primary, StringComparison.OrdinalIgnoreCase));
        recorder.Note($"versions: {string.Join(", ", versions.Select(v => (v.Id.Equals(primary, StringComparison.OrdinalIgnoreCase) ? "the movie " : "other ") + v.Name))}");

        async Task SetAsync(string id, object data)
            => await recorder.SendAsync(HttpMethod.Post, $"/UserItems/{id}/UserData?userId={user}", JsonSerializer.Serialize(data));

        async Task ShowAsync(string step)
        {
            recorder.Note("== " + step);
            var alone = JsonNode.Parse(await client.GetStringAsync($"/Items/{primary}?userId={user}", token))!["UserData"]!;
            var listed = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&ids={primary}&enableImages=false", token))!["Items"]!.AsArray().Single()!["UserData"]!;
            var version = JsonNode.Parse(await client.GetStringAsync($"/UserItems/{other.Id}/UserData?userId={user}", token))!;
            recorder.Note($"the movie alone: {Describe(alone)}");
            recorder.Note($"the movie in a list: {Describe(listed)}");
            recorder.Note($"the other version: {Describe(version)}");
            var resume = JsonNode.Parse(await client.GetStringAsync($"/UserItems/Resume?userId={user}&enableImages=false&enableUserData=true", token))!["Items"]!.AsArray();
            recorder.Note($"to resume: [{string.Join(", ", resume.Select(r => $"{(r!["Id"]!.GetValue<string>().Equals(primary, StringComparison.OrdinalIgnoreCase) ? "the movie" : r["Id"]!.GetValue<string>().Equals(other.Id, StringComparison.OrdinalIgnoreCase) ? "the other version" : r["Name"]!.ToString())} at {r["UserData"]?["PlaybackPositionTicks"]}"))}]");
        }

        await SetAsync(primary, new { PlaybackPositionTicks = Halfway, LastPlayedDate = "2026-01-01T10:00:00Z" });
        await ShowAsync("the movie stopped halfway");

        await SetAsync(other.Id, new { PlaybackPositionTicks = Halfway / 3, LastPlayedDate = "2026-01-02T10:00:00Z" });
        await ShowAsync("the other version started more recently");

        await SetAsync(other.Id, new { Played = true, PlaybackPositionTicks = 0L, LastPlayedDate = "2026-01-03T10:00:00Z" });
        await ShowAsync("the other version finished more recently");

        await SetAsync(primary, new { PlaybackPositionTicks = Halfway / 2, LastPlayedDate = "2026-01-04T10:00:00Z" });
        await ShowAsync("the movie played again, most recently of all");

        recorder.Verify(Suite, "flow-version-resume");
    }

    private static string Describe(JsonNode data)
        => $"played {data["Played"]}, position {data["PlaybackPositionTicks"]}, percentage {data["PlayedPercentage"]?.ToString() ?? "-"}, last played {data["LastPlayedDate"]?.ToString() ?? "-"}";
}
