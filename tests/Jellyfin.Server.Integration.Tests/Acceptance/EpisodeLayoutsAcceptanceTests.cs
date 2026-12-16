using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server makes of episode files laid out in different ways: in a season folder, in a
/// folder nested inside a season folder, directly in the show's folder with a season number, with
/// only an episode number, with only a date, with neither, with provider ids in the file name;
/// and the same layouts in a library of mixed content. Recorded per file: its type, series,
/// season, season and episode numbers, date and provider ids.
/// </summary>
/// <remarks>
/// The files are not real media. Remote metadata is off, so every value comes from the layout.
/// The server stores a date from a file name as local midnight in UTC; it is recorded back in the
/// local time zone, so the recording is the same in every zone.
/// </remarks>
public sealed class EpisodeLayoutsAcceptanceTests : IClassFixture<EpisodeLayoutsAcceptanceTests.EpisodeLayoutsFactory>
{
    private const string Suite = "EpisodeLayouts";

    private static readonly string[] _files =
    [
        "Plain Show/Season 1/Plain Show S01E01.mkv",
        "Plain Show/Season 1/Plain Show S01E02 [tvdbid-4242] [imdbid-tt0004242].mkv",
        "Plain Show/Season 1/Bonus Part/Plain Show S01E03.mkv",
        "Flat Show/Flat Show S02E03.mkv",
        "Flat Show/Flat Show E05.mkv",
        "Flat Show/Flat Show 2020-05-01.mkv",
        "Flat Show/Flat Show Pilot [tmdbid-77] [tvmazeid-88].mkv",
    ];

    private readonly EpisodeLayoutsFactory _factory;

    public EpisodeLayoutsAcceptanceTests(EpisodeLayoutsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EpisodeLayouts_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "episodelayouts-" + Path.GetFileName(_factory.Root));
        foreach (var file in _files)
        {
            OfflineLibraries.Write(root, "shows/" + file);
            OfflineLibraries.Write(root, "mixed/" + file);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Layout Shows", "tvshows", Path.Combine(root, "shows"));
        await OfflineLibraries.AddAsync(_factory, client, "Layout Mixed", null, Path.Combine(root, "mixed"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&isFolder=false&fields=Path,ProviderIds,PremiereDate&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .ToDictionary(i => Path.GetRelativePath(root, i["Path"]!.GetValue<string>()).Replace('\\', '/'), i => i);
        foreach (var library in new[] { "shows", "mixed" })
        {
            recorder.Note($"-- {library}");
            foreach (var file in _files)
            {
                var relative = library + "/" + file;
                if (!items.TryGetValue(relative, out var item))
                {
                    recorder.Note($"{file}: not found");
                    continue;
                }

                var ids = (item["ProviderIds"] as JsonObject ?? []).Select(p => $"{p.Key}={p.Value}").Order(StringComparer.Ordinal);
                var date = item["PremiereDate"]?.GetValue<string>();
                recorder.Note($"{file}: {item["Type"]}, series {item["SeriesName"]?.ToString() ?? "-"}, season {item["SeasonName"]?.ToString() ?? "-"}, numbers {item["ParentIndexNumber"]?.ToString() ?? "-"}/{item["IndexNumber"]?.ToString() ?? "-"}, date {(date is null ? "-" : DateTimeOffset.Parse(date, CultureInfo.InvariantCulture).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))}, ids [{string.Join(", ", ids)}]");
            }
        }

        recorder.Verify(Suite, "episode-layouts");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, with libraries of its own.
    /// </summary>
    public sealed class EpisodeLayoutsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
