using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a folder takes from its children when it is refreshed: collections of movies with and
/// without premiere dates, genres, studios and ratings, and an empty one, after the scan and after a
/// full refresh; a child's change seen by a full refresh and not by a plain one; a collection whose
/// genres are locked and one that is locked as a whole; the run time of an album and of its artist,
/// added up from the songs; the date media was last added to a series, after the scan and after an
/// episode was added later; and a movie whose file changed: its modification date, its creation date
/// when the file's creation time is used for the date added, and its extracted data.
/// </summary>
/// <remarks>
/// Items are refreshed in process through the provider manager, so each refresh has ended when it is
/// recorded. The ffprobe is the stand-in of <see cref="StandInFfmpegAcceptanceTests"/>, which gives
/// the songs their length.
/// </remarks>
public sealed class FolderAggregatesAcceptanceTests : IClassFixture<FolderAggregatesAcceptanceTests.FolderAggregatesFactory>
{
    private const string Suite = "FolderAggregates";

    private readonly FolderAggregatesFactory _factory;

    public FolderAggregatesAcceptanceTests(FolderAggregatesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FolderAggregates_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "aggregates-" + Path.GetFileName(_factory.Root));
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var providerManager = _factory.Services.GetRequiredService<IProviderManager>();
        var fileSystem = _factory.Services.GetRequiredService<IFileSystem>();
        var pathManager = _factory.Services.GetRequiredService<IPathManager>();
        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>();

        var movies = Path.Combine(root, "movies");
        WriteMovie(movies, "Alpha", 2003, "<premiered>2003-05-01</premiered><genre>Drama</genre><genre>Comedy</genre><studio>Studio X</studio><mpaa>PG-13</mpaa>");
        WriteMovie(movies, "Beta", 1999, "<premiered>1999-02-02</premiered><genre>drama</genre><genre>Action</genre><studio>studio x</studio><studio>Studio Y</studio><mpaa>R</mpaa>");
        WriteMovie(movies, "Gamma", 1995, string.Empty);
        WriteMovie(movies, "Delta", 1997, string.Empty);
        var music = Path.Combine(root, "music");
        WriteSong(music, "Band/Record/01 - One.flac", "60.0", "Rock;Pop", "2001-03-04");
        WriteSong(music, "Band/Record/02 - Two.flac", "90.5", "rock;Jazz", "1999-01-01");
        var shows = Path.Combine(root, "shows");
        OfflineLibraries.Write(shows, "Show A/Season 1/Show A S01E01.mkv");
        OfflineLibraries.Write(shows, "Show A/Season 1/Show A S01E02.mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Aggregate Movies", "movies", movies);
        await OfflineLibraries.AddAsync(_factory, client, "Aggregate Music", "music", music);
        await OfflineLibraries.AddAsync(_factory, client, "Aggregate Shows", "tvshows", shows);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        BaseItem Find(string path, bool folder) => libraryManager.FindByPath(path, folder) ?? throw new InvalidOperationException("Not found: " + path);
        var alpha = Find(Path.Combine(movies, "Alpha (2003)", "Alpha (2003).mkv"), false);
        var beta = Find(Path.Combine(movies, "Beta (1999)", "Beta (1999).mkv"), false);
        var gamma = Find(Path.Combine(movies, "Gamma (1995)", "Gamma (1995).mkv"), false);
        var delta = Find(Path.Combine(movies, "Delta (1997)", "Delta (1997).mkv"), false);

        async Task<Guid> CollectionAsync(string name, params BaseItem[] items)
        {
            var ids = items.Length == 0 ? string.Empty : "&ids=" + string.Join(',', items.Select(i => i.Id.ToString("N")));
            using var response = await client.PostAsync(new Uri($"/Collections?name={name}{ids}", UriKind.Relative), null, token);
            var id = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
            return Guid.Parse(id);
        }

        // The first collection would add the collections library, whose scan in the background can
        // remove a collection being refreshed: the library is added, and its scan waited for, first.
        await _factory.AddCollectionsLibraryAsync();
        var mixed = await CollectionAsync("Mixed", alpha, beta, gamma);
        var undated = await CollectionAsync("Undated", gamma, delta);
        var empty = await CollectionAsync("Empty");
        var album = Find(Path.Combine(music, "Band", "Record"), true);
        var artist = libraryManager.GetArtist("Band");
        var series = Find(Path.Combine(shows, "Show A"), true);

        BaseItem Fresh(Guid id) => libraryManager.GetItemById(id) ?? throw new InvalidOperationException("Gone: " + id);

        // Genres and studios are recorded sorted: the order in which a folder joins its children's
        // lists follows the order the children come back in, which varies from run to run.
        void Show(string title, Guid id)
        {
            var item = Fresh(id);
            var date = item.PremiereDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";
            recorder.Note($"  {title}: premiere {date}, year {item.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "-"}, genres [{string.Join(", ", item.Genres.Order(StringComparer.Ordinal))}], studios [{string.Join(", ", item.Studios.Order(StringComparer.Ordinal))}], rating {item.OfficialRating ?? "-"}, run time {item.RunTimeTicks?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
        }

        async Task RefreshAsync(Guid id, MetadataRefreshMode mode)
        {
            var options = new MetadataRefreshOptions(new DirectoryService(fileSystem)) { MetadataRefreshMode = mode, ImageRefreshMode = MetadataRefreshMode.None };
            await providerManager.RefreshFullItem(Fresh(id), options, token);
        }

        async Task ChangeAsync(BaseItem item, Action<BaseItem> change)
        {
            var fresh = Fresh(item.Id);
            change(fresh);
            await fresh.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);
        }

        void ShowAll()
        {
            Show("Mixed", mixed);
            Show("Undated", undated);
            Show("Empty", empty);
        }

        recorder.Note("-- the movies");
        foreach (var (name, movie) in new[] { ("Alpha", alpha), ("Beta", beta), ("Gamma", gamma), ("Delta", delta) })
        {
            Show(name, movie.Id);
        }

        recorder.Note("-- the collections after they were made");
        ShowAll();

        recorder.Note("-- after a full refresh of each");
        foreach (var id in new[] { mixed, undated, empty })
        {
            await RefreshAsync(id, MetadataRefreshMode.FullRefresh);
        }

        ShowAll();

        recorder.Note("-- Beta gets Studio Z and rating NC-17; Mixed refreshed plainly, then fully");
        await ChangeAsync(beta, b =>
        {
            b.Studios = [.. b.Studios, "Studio Z"];
            b.OfficialRating = "NC-17";
        });
        await RefreshAsync(mixed, MetadataRefreshMode.Default);
        Show("Mixed, plain refresh", mixed);
        await RefreshAsync(mixed, MetadataRefreshMode.FullRefresh);
        Show("Mixed, full refresh", mixed);

        recorder.Note("-- Mixed has its genres locked; Alpha's genres become Horror and its studio Studio Q");
        await ChangeAsync(Fresh(mixed), m => m.LockedFields = [MetadataField.Genres]);
        await ChangeAsync(alpha, a =>
        {
            a.Genres = ["Horror"];
            a.Studios = ["Studio Q"];
        });
        await RefreshAsync(mixed, MetadataRefreshMode.FullRefresh);
        Show("Mixed, full refresh", mixed);

        recorder.Note("-- Mixed is locked as a whole; Delta joins with a premiere date of 1990-01-01 and rating G");
        await ChangeAsync(Fresh(mixed), m =>
        {
            m.LockedFields = [];
            m.IsLocked = true;
        });
        await ChangeAsync(delta, d =>
        {
            d.PremiereDate = new DateTime(1990, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            d.OfficialRating = "G";
        });
        using (await client.PostAsync(new Uri($"/Collections/{mixed:N}/Items?ids={delta.Id:N}", UriKind.Relative), null, token))
        {
        }

        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await RefreshAsync(mixed, MetadataRefreshMode.FullRefresh);
        Show("Mixed, full refresh", mixed);
        await RefreshAsync(undated, MetadataRefreshMode.FullRefresh);
        Show("Undated, full refresh", undated);

        recorder.Note("-- the album and its artist");
        var songs = ((Folder)Fresh(album.Id)).GetRecursiveChildren().OfType<Audio>().OrderBy(a => a.Path, StringComparer.Ordinal).ToArray();
        foreach (var song in songs)
        {
            Show(Path.GetFileName(song.Path), song.Id);
        }

        Show("Record", album.Id);
        Show("Band", artist.Id);
        await RefreshAsync(album.Id, MetadataRefreshMode.FullRefresh);
        await RefreshAsync(artist.Id, MetadataRefreshMode.FullRefresh);
        Show("Record, after a full refresh", album.Id);
        Show("Band, after a full refresh", artist.Id);

        recorder.Note("-- the songs get genres, studios and premiere dates; the album is refreshed fully");
        await ChangeAsync(songs[0], s =>
        {
            s.Genres = ["Rock", "Pop"];
            s.Studios = ["Label A"];
            s.PremiereDate = new DateTime(2001, 3, 4, 0, 0, 0, DateTimeKind.Utc);
        });
        await ChangeAsync(songs[1], s =>
        {
            s.Genres = ["rock", "Jazz"];
            s.Studios = ["label a", "Label B"];
            s.PremiereDate = null;
            s.ProductionYear = 1998;
        });
        await RefreshAsync(album.Id, MetadataRefreshMode.FullRefresh);
        Show("Record", album.Id);

        recorder.Note("-- the series");
        Episode[] Episodes() => [.. ((Series)Fresh(series.Id)).GetRecursiveChildren().OfType<Episode>().OrderBy(e => e.IndexNumber)];
        recorder.Note($"  last media added is the newest episode's date created: {((Folder)Fresh(series.Id)).DateLastMediaAdded == Episodes().Max(e => e.DateCreated)}");
        var later = new DateTime(2030, 6, 7, 8, 9, 10, DateTimeKind.Utc);
        await ChangeAsync(Episodes()[1], e => e.DateCreated = later);
        await RefreshAsync(series.Id, MetadataRefreshMode.Default);
        recorder.Note($"  after episode 2 was added on {later:yyyy-MM-dd HH:mm:ss} and a plain refresh: {((Folder)Fresh(series.Id)).DateLastMediaAdded?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "-"}");

        recorder.Note("-- Alpha's file changed");
        var file = Fresh(alpha.Id).Path;
        var extracted = pathManager.GetExtractedDataPaths(Fresh(alpha.Id));
        foreach (var folder in extracted)
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "extracted.txt"), "extracted", token);
        }

        await ChangeAsync(alpha, a => a.DateCreated = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var touched = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, touched);
        var metadata = configuration.GetMetadataConfiguration();
        var useCreation = metadata.UseFileCreationTimeForDateAdded;
        metadata.UseFileCreationTimeForDateAdded = true;
        try
        {
            var createdBefore = Fresh(alpha.Id).DateCreated;
            await RefreshAsync(alpha.Id, MetadataRefreshMode.Default);
            var after = Fresh(alpha.Id);
            recorder.Note($"  modified {after.DateModified:yyyy-MM-dd HH:mm:ss}; created is the file's creation time: {after.DateCreated == File.GetCreationTimeUtc(file)}, changed: {after.DateCreated != createdBefore}");
            recorder.Note($"  extracted data folders: {extracted.Count}, left: {extracted.Count(Directory.Exists)}");

            foreach (var folder in extracted)
            {
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, "extracted.txt"), "extracted", token);
            }

            await RefreshAsync(alpha.Id, MetadataRefreshMode.Default);
            recorder.Note($"  refreshed again with the file unchanged: extracted data folders left: {extracted.Count(Directory.Exists)}");
        }
        finally
        {
            metadata.UseFileCreationTimeForDateAdded = useCreation;
        }

        recorder.Verify(Suite, "flow-folder-aggregates");
    }

    private static void WriteMovie(string folder, string name, int year, string extra)
    {
        OfflineLibraries.Write(folder, $"{name} ({year})/{name} ({year}).mkv");
        OfflineLibraries.Write(folder, $"{name} ({year})/{name} ({year}).nfo", $"<movie><title>{name}</title><year>{year}</year>{extra}</movie>");
    }

    private static void WriteSong(string folder, string relative, string duration, string genres, string date)
    {
        OfflineLibraries.Write(folder, relative, "not real audio");
        OfflineLibraries.Write(folder, relative + ".probe.json", $$"""
            {
              "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_rate": "44100", "channels": 2 } ],
              "format": { "format_name": "flac", "duration": "{{duration}}", "tags": { "ARTIST": "Band", "ALBUM_ARTIST": "Band", "ALBUM": "Record", "GENRE": "{{genres}}", "DATE": "{{date}}", "LABEL": "Label {{date[..4]}}" } }
            }
            """);
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffprobe.
    /// </summary>
    public sealed class FolderAggregatesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
