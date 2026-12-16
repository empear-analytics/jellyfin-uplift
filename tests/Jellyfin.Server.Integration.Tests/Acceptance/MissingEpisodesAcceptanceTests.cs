using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which missing episodes and seasons a series refresh deletes: missing episodes that a file now
/// has (also inside a multi-episode file), missing episodes without a number, missing episodes
/// whose provider id a file elsewhere in the series already has (but not an id that two files
/// share), missing seasons that a season folder replaces or that hold nothing, and which
/// seasons are created, marked missing or marked present for the episodes that remain.
/// </summary>
/// <remarks>
/// The core server creates no missing episodes itself; a metadata plugin does, which this suite
/// does in process, the way such a plugin adds them under the series. The episode files are not
/// real media; their provider ids come from episode NFO files.
/// </remarks>
public sealed class MissingEpisodesAcceptanceTests : IClassFixture<MissingEpisodesAcceptanceTests.MissingEpisodesFactory>
{
    private const string Suite = "MissingEpisodes";

    private readonly MissingEpisodesFactory _factory;

    public MissingEpisodesAcceptanceTests(MissingEpisodesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MissingEpisodes_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "missing-" + Path.GetFileName(_factory.Root));

        void Episode(string relative, string? tvdb)
        {
            OfflineLibraries.Write(root, relative);
            if (tvdb is not null)
            {
                OfflineLibraries.Write(root, Path.ChangeExtension(relative, ".nfo"), $"<episodedetails><uniqueid type=\"tvdb\" default=\"true\">{tvdb}</uniqueid></episodedetails>");
            }
        }

        Episode("Gap Show/Season 01/Gap Show S01E01.mkv", "101");
        Episode("Gap Show/Season 01/Gap Show S01E02.mkv", "102");
        Episode("Gap Show/Season 01/Gap Show S01E03-E04.mkv", null);
        Episode("Gap Show/Season 01/Gap Show S01E06.mkv", "200");
        Episode("Gap Show/Season 01/Gap Show S01E07.mkv", "200");
        Episode("Gap Show/Gap Show S04E01.mkv", null);
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Gap Shows", "tvshows", Path.Combine(root));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var series = (Series)libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Series], Recursive = true })
            .Single(i => i.Path?.StartsWith(root, StringComparison.Ordinal) == true);
        var seriesKey = series.GetPresentationUniqueKey();
        static Guid IdOf(string name) => new(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance-missing-episodes/" + name)).AsSpan(0, 16));

        void Missing(string key, int? season, int? number, string? tvdb)
        {
            var episode = new Episode
            {
                Id = IdOf(key),
                Name = "Missing " + key,
                ParentIndexNumber = season,
                IndexNumber = number,
                IsVirtualItem = true,
                SeriesId = series.Id,
                SeriesName = series.Name,
                SeriesPresentationUniqueKey = seriesKey,
                ParentId = series.Id,
            };
            if (tvdb is not null)
            {
                episode.SetProviderId(MetadataProvider.Tvdb, tvdb);
            }

            libraryManager.CreateItem(episode, series);
        }

        void MissingSeason(string key, int number)
        {
            var season = new Season
            {
                Id = IdOf(key),
                Name = "Missing season " + key,
                IndexNumber = number,
                IsVirtualItem = true,
                SeriesId = series.Id,
                SeriesName = series.Name,
                SeriesPresentationUniqueKey = seriesKey,
                ParentId = series.Id,
            };
            libraryManager.CreateItem(season, series);
        }

        Missing("s01e02, a file has it", 1, 2, null);
        Missing("s01e04, inside a two-episode file", 1, 4, null);
        Missing("s02e04, a gap", 2, 4, null);
        Missing("s01, no number", 1, null, null);
        Missing("s02e01, tvdb 101 of s01e01", 2, 1, "101");
        Missing("s02e02, tvdb 200 that two files share", 2, 2, "200");
        Missing("s02e03, tvdb 999", 2, 3, "999");
        Missing("no season, tvdb 102 of s01e02", null, 8, "102");
        Missing("no season, no id", null, 9, null);
        MissingSeason("1, a season folder has it", 1);
        MissingSeason("3, empty", 3);

        // Season 4 holds the file in the series folder; it is marked missing as a plugin would.
        var season4 = libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Season], AncestorIds = [series.Id] })
            .OfType<Season>().Single(s => s.IndexNumber == 4 && !s.IsVirtualItem);
        season4.IsVirtualItem = true;
        await season4.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);

        Record("before the series refresh");
        await _factory.WhileRefreshingAsync(async () =>
        {
            using (await client.PostAsync(new Uri($"/Items/{series.Id:N}/Refresh?metadataRefreshMode=Default&imageRefreshMode=None", UriKind.Relative), null, token))
            {
            }
        });
        Record("after the series refresh");

        // The seasons that remain, as a client sees them with missing ones included.
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        await recorder.SendAsync(System.Net.Http.HttpMethod.Get, $"/Shows/{series.Id:N}/Seasons?userId={user}&isMissing=true");

        recorder.Verify(Suite, "missing-episodes");

        void Record(string stage)
        {
            recorder.Note($"== {stage}");
            var children = libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Season, BaseItemKind.Episode], AncestorIds = [series.Id] })
                .OrderBy(i => i is Episode ? 1 : 0)
                .ThenBy(i => i is Episode e ? e.ParentIndexNumber ?? -1 : i.IndexNumber ?? -1)
                .ThenBy(i => i.IndexNumber ?? -1)
                .ThenBy(i => i.Name, StringComparer.Ordinal)
                .ToList();
            foreach (var item in children)
            {
                if (item is Season season)
                {
                    recorder.Note($"season {season.IndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "-"} \"{season.Name}\", virtual {season.IsVirtualItem}, location {season.LocationType}");
                }
                else if (item is Episode episode)
                {
                    var seasonName = children.OfType<Season>().FirstOrDefault(s => s.Id.Equals(episode.SeasonId))?.Name ?? "-";
                    recorder.Note($"episode S{episode.ParentIndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "-"}E{episode.IndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "-"}{(episode.IndexNumberEnd.HasValue ? "-E" + episode.IndexNumberEnd.Value.ToString(CultureInfo.InvariantCulture) : string.Empty)} \"{episode.Name}\", missing {episode.IsMissingEpisode}, tvdb {episode.GetProviderId(MetadataProvider.Tvdb) ?? "-"}, in \"{seasonName}\"");
                }
            }
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it deletes items.
    /// </summary>
    public sealed class MissingEpisodesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
