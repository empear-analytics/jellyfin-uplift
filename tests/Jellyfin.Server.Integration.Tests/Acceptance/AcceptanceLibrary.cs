using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// A small library for the HTTP acceptance tests of the controllers: movies, one series, one music
/// album, with genres, studios and production years. Item ids are fixed by name; the ids of the
/// library folders depend on the temp folder and are masked in recordings.
/// </summary>
internal sealed record AcceptanceLibrary(
    IReadOnlyDictionary<string, CollectionFolder> Folders,
    IReadOnlyList<Movie> Movies,
    Series Series,
    IReadOnlyList<Episode> Episodes,
    MusicArtist Artist,
    MusicAlbum Album,
    IReadOnlyList<AudioItem> Tracks,
    Guid UserId)
{
    private static readonly DateTime _epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly Dictionary<AcceptanceApplicationFactory, AcceptanceLibrary> _libraries = [];

    /// <summary>
    /// Gets the library of a server, creating it on first use.
    /// </summary>
    /// <param name="factory">The server.</param>
    /// <returns>The library.</returns>
    public static async Task<AcceptanceLibrary> GetAsync(AcceptanceApplicationFactory factory)
    {
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_libraries.TryGetValue(factory, out var library))
            {
                library = await CreateAsync(factory);
                _libraries[factory] = library;
            }

            return library;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static async Task<AcceptanceLibrary> CreateAsync(AcceptanceApplicationFactory factory)
    {
        await factory.CreateAuthenticatedClientAsync();
        var manager = factory.Services.GetRequiredService<ILibraryManager>();
        var users = factory.Services.GetRequiredService<IUserManager>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "controllers-" + Path.GetFileName(factory.Root));
        var existing = manager.GetVirtualFolders().Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var type in Enum.GetValues<CollectionTypeOptions>().Where(t => !existing.Contains(t.ToString())))
        {
            var folder = Path.Combine(root, type.ToString());
            Directory.CreateDirectory(folder);
            await manager.AddVirtualFolder(type.ToString(), type, new LibraryOptions { PathInfos = [new MediaPathInfo(folder)] }, false);
        }

        await factory.ScanLibraryAsync();
        var folders = manager.GetUserRootFolder().Children.OfType<CollectionFolder>()
            .Where(f => f.CollectionType is not null)
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(f => f.CollectionType!.Value.ToString(), f => f, StringComparer.Ordinal);

        // A scan puts a library's items under the folder of its path, whose parent is the root
        // folder; that makes the folder the items' top parent, and a query for a user looks for
        // items whose top parent is in one of the user's libraries. Items put directly under the
        // library itself have no top parent, and no query for a user finds them. The scan does
        // not create these folders for the empty folders of this library, so they are made here,
        // and each library is told its folder, as a refresh of the library would. A folder is
        // named apart from its library, as a sort by name would not otherwise order the two.
        var physical = new[] { "movies", "tvshows", "music" }.ToDictionary(
            t => t,
            t =>
            {
                var path = Path.Combine(root, t);
                var folder = new Folder
                {
                    Id = manager.GetNewItemId(path, typeof(Folder)),
                    Name = t + " folder",
                    SortName = t + " folder",
                    Path = path,
                    ParentId = manager.RootFolder.Id,
                    DateCreated = _epoch,
                    DateModified = _epoch
                };
                folder.PresentationUniqueKey = folder.CreatePresentationUniqueKey();
                manager.CreateItem(folder, manager.RootFolder);
                folders[t].PhysicalFolderIds = [folder.Id];
                return folder;
            },
            StringComparer.Ordinal);
        foreach (var type in physical.Keys)
        {
            await folders[type].UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
        }

        T Add<T>(T item, Folder parent, string name, int order)
            where T : BaseItem
        {
            item.Id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance-controllers/" + name)).AsSpan(0, 16));
            item.Name = name;
            item.SortName = name;
            item.Path = Path.Combine(parent.Path ?? root, name);
            item.ParentId = parent.Id;
            item.DateCreated = _epoch.AddDays(order);
            item.DateModified = _epoch.AddDays(order);
            item.PremiereDate = _epoch.AddYears(-order);
            item.ProductionYear = 2026 - order;
            item.RunTimeTicks = TimeSpan.FromMinutes(90).Ticks;

            // A refresh sets the key; without it a query for a user groups all items as one.
            item.PresentationUniqueKey = item.CreatePresentationUniqueKey();
            manager.CreateItem(item, parent);
            return item;
        }

        var movies = Enumerable.Range(1, 5)
            .Select(i => Add(
                new Movie
                {
                    Genres = i % 2 == 0 ? ["Action", "Drama"] : ["Comedy"],
                    Studios = [i % 2 == 0 ? "Studio One" : "Studio Two"],
                    Tags = ["tag" + i],
                    OfficialRating = i < 3 ? "PG" : "R",
                    CommunityRating = i
                },
                physical["movies"],
                "Movie " + i,
                i))
            .ToArray();
        var series = Add(new Series { Genres = ["Drama"], Studios = ["Studio One"] }, physical["tvshows"], "Show S", 10);
        var season = Add(new Season { IndexNumber = 1, SeriesId = series.Id, SeriesName = series.Name }, series, "Season 1", 11);
        var episodes = Enumerable.Range(1, 3)
            .Select(i => Add(new Episode { IndexNumber = i, ParentIndexNumber = 1, SeriesId = series.Id, SeasonId = season.Id, SeriesName = series.Name }, season, "Episode " + i, 11 + i))
            .ToArray();
        var artist = Add(new MusicArtist(), physical["music"], "Zzyzx Acceptance Quartet", 20);

        // A background refresh sets an artist's run time to 0; start there so the timing of that
        // refresh does not show in the recordings.
        artist.RunTimeTicks = 0;
        await artist.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
        var album = Add(new MusicAlbum { AlbumArtists = ["Zzyzx Acceptance Quartet"], Artists = ["Zzyzx Acceptance Quartet"], Genres = ["Rock", "Pop"] }, physical["music"], "Album X", 21);
        var tracks = Enumerable.Range(1, 4)
            .Select(i => Add(
                new AudioItem { Album = "Album X", AlbumArtists = ["Zzyzx Acceptance Quartet"], Artists = ["Zzyzx Acceptance Quartet"], Genres = i % 2 == 0 ? ["Rock"] : ["Pop", "Jazz"], IndexNumber = i },
                album,
                "Track " + i,
                21 + i))
            .ToArray();

        var admin = users.GetUsers().First(u => u.HasPermission(PermissionKind.IsAdministrator));
        return new AcceptanceLibrary(folders, movies, series, episodes, artist, album, tracks, admin.Id);
    }
}
