using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for "next up": the episode to watch next in each series a user has started,
/// after episodes are played on given dates, with an episode in progress, with rewatching, a date
/// cutoff, one series or one library, paging, specials shown within seasons, and an episode in two
/// versions where the version played decides the version offered next.
/// </summary>
/// <remarks>
/// Next up depends on everything the user has played, and other suites play items on the shared
/// server, so this class runs a server of its own. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class NextUpAcceptanceTests : IClassFixture<NextUpAcceptanceTests.NextUpFactory>
{
    private const string Suite = "NextUp";

    private static readonly string[] _media =
    [
        "Alpha/Season 01/Alpha S01E01.mkv",
        "Alpha/Season 01/Alpha S01E02.mkv",
        "Alpha/Season 01/Alpha S01E03.mkv",
        "Alpha/Season 02/Alpha S02E01.mkv",
        "Alpha/Season 02/Alpha S02E02.mkv",
        "Alpha/Specials/Alpha S00E01.mkv",
        "Bravo/Season 01/Bravo S01E01 - 1080p.mkv",
        "Bravo/Season 01/Bravo S01E01 - 720p.mkv",
        "Bravo/Season 01/Bravo S01E02 - 1080p.mkv",
        "Bravo/Season 01/Bravo S01E02 - 720p.mkv",
        "Charlie/Season 01/Charlie S01E01.mkv",
        "Charlie/Season 01/Charlie S01E02.mkv",
        "Charlie/Season 01/Charlie S01E03.mkv",
        "Delta/Season 01/Delta S01E01.mkv",
        "Delta/Season 01/Delta S01E02.mkv",
        "Delta/Season 01/Delta S01E03.mkv",
        "Echo/Season 01/Echo S01E01.mkv",
        "Echo/Season 01/Echo S01E02.mkv"
    ];

    private readonly NextUpFactory _factory;

    public NextUpAcceptanceTests(NextUpFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NextUp_MatchesRecording()
    {
        var token = TestContext.Current.CancellationToken;
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nextup-" + Path.GetFileName(_factory.Root));
        foreach (var file in _media)
        {
            OfflineLibraries.Write(root, file);
        }

        // The special airs between the two seasons of Alpha.
        OfflineLibraries.Write(
            root,
            "Alpha/Specials/Alpha S00E01.nfo",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<episodedetails>\n  <title>Alpha Special</title>\n  <season>0</season>\n  <episode>1</episode>\n  <airsbefore_season>2</airsbefore_season>\n  <airsbefore_episode>1</airsbefore_episode>\n</episodedetails>\n");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Next Up Shows", "tvshows", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var episodes = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Episode&fields=Path", token))!["Items"]!.AsArray()
            .ToDictionary(i => Path.GetFileNameWithoutExtension(i!["Path"]!.GetValue<string>()), i => i!["Id"]!.GetValue<string>(), StringComparer.Ordinal);
        recorder.Note("episodes: " + string.Join(", ", episodes.Keys.Order(StringComparer.Ordinal)));
        string Id(string name) => episodes.TryGetValue(name, out var id) ? id : episodes.First(e => e.Key.StartsWith(name, StringComparison.Ordinal)).Value;
        var alpha = SeriesOf(await client.GetStringAsync($"/Items/{Id("Alpha S01E01")}?userId={user}", token));
        var charlie = SeriesOf(await client.GetStringAsync($"/Items/{Id("Charlie S01E01")}?userId={user}", token));
        var library = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray()
            .First(f => f!["Name"]!.GetValue<string>() == "Next Up Shows")!["ItemId"]!.GetValue<string>();

        // The two versions of a Bravo episode are one item in lists; each version is a media source.
        async Task<string> VersionIdAsync(string name)
        {
            var episode = Id(name[..name.IndexOf(" - ", StringComparison.Ordinal)]);
            var sources = JsonNode.Parse(await client.GetStringAsync($"/Items/{episode}?userId={user}", token))!["MediaSources"]!.AsArray();
            return sources.First(m => Path.GetFileNameWithoutExtension(m!["Path"]!.GetValue<string>()) == name)!["Id"]!.GetValue<string>();
        }

        async Task PlayAsync(string name, string date)
        {
            var id = name.Contains(" - ", StringComparison.Ordinal) ? await VersionIdAsync(name) : Id(name);
            (await client.PostAsync($"/UserPlayedItems/{id}?userId={user}&datePlayed={date}", null, token)).EnsureSuccessStatusCode();
        }

        async Task NextUpAsync(string title, string query)
        {
            var body = JsonNode.Parse(await client.GetStringAsync($"/Shows/NextUp?userId={user}&fields=Path&enableImages=false{query}", token))!;
            var lines = body["Items"]!.AsArray().Select(i => $"{i!["SeriesName"]} S{i["ParentIndexNumber"]}E{i["IndexNumber"]} {i["Name"]} [{Path.GetFileName(i["Path"]?.GetValue<string>())}]");
            recorder.Note($"-- {title} (total {body["TotalRecordCount"]})\n" + string.Join("\n", lines));
        }

        await NextUpAsync("nothing played yet", string.Empty);

        await PlayAsync("Alpha S01E01", "2024-01-01T10:00:00Z");
        await PlayAsync("Alpha S01E02", "2024-01-02T10:00:00Z");
        await PlayAsync("Bravo S01E01 - 720p", "2024-01-05T10:00:00Z");
        await PlayAsync("Charlie S01E01", "2024-01-10T10:00:00Z");
        await PlayAsync("Charlie S01E02", "2024-01-03T10:00:00Z");
        await PlayAsync("Charlie S01E03", "2024-01-04T10:00:00Z");
        await PlayAsync("Delta S01E01", "2024-01-06T10:00:00Z");
        using (var progress = new StringContent("{\"PlaybackPositionTicks\":600000000}", Encoding.UTF8, "application/json"))
        {
            (await client.PostAsync($"/UserItems/{Id("Delta S01E02")}/UserData?userId={user}", progress, token)).EnsureSuccessStatusCode();
        }

        await NextUpAsync("after playing", string.Empty);
        await NextUpAsync("without episodes in progress", "&enableResumable=false");
        await NextUpAsync("with rewatching", "&enableRewatching=true");
        await NextUpAsync("watched since 2024-01-05", "&nextUpDateCutoff=2024-01-05T00:00:00Z");
        await NextUpAsync("first page of one", "&limit=1");
        await NextUpAsync("second page of one", "&limit=1&startIndex=1");
        await NextUpAsync("Alpha alone", $"&seriesId={alpha}");
        await NextUpAsync("Charlie alone, all played", $"&seriesId={charlie}");
        await NextUpAsync("Charlie alone, rewatching", $"&seriesId={charlie}&enableRewatching=true");
        await NextUpAsync("in the library", $"&parentId={library}");
        await NextUpAsync("in a folder that does not exist", "&parentId=0badc0de000040008000000000000001");
        await NextUpAsync("for a series that does not exist", "&seriesId=0badc0de000040008000000000000001");

        await PlayAsync("Alpha S01E03", "2024-01-07T10:00:00Z");
        await NextUpAsync("Alpha after its first season, specials apart", $"&seriesId={alpha}");
        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>().Configuration;
        configuration.DisplaySpecialsWithinSeasons = true;
        try
        {
            await NextUpAsync("Alpha after its first season, specials within seasons", $"&seriesId={alpha}");
            await PlayAsync("Alpha S00E01", "2024-01-08T10:00:00Z");
            await NextUpAsync("Alpha after the special, specials within seasons", $"&seriesId={alpha}");
            await NextUpAsync("everything, specials within seasons and rewatching", "&enableRewatching=true");
        }
        finally
        {
            configuration.DisplaySpecialsWithinSeasons = false;
        }

        (await client.DeleteAsync($"/UserPlayedItems/{Id("Alpha S01E02")}?userId={user}", token)).EnsureSuccessStatusCode();
        await NextUpAsync("Alpha with its second episode unplayed again", $"&seriesId={alpha}");

        recorder.Verify(Suite, "flow-next-up");
    }

    private static string SeriesOf(string episode)
        => JsonNode.Parse(episode)!["SeriesId"]!.GetValue<string>();

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// A server of its own, so that no other suite's plays change what is next up.
    /// </summary>
    public sealed class NextUpFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
