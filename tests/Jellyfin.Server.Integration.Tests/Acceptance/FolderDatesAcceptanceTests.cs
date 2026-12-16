using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a folder takes from the children it is given, asked of the server's own metadata services
/// with items made in memory: whether a series, collection, artist, plain folder or movie consults
/// its children at all, on a plain or a full refresh and with or without changes so far; which of
/// premiere date, genres, studios and rating a collection takes, unlocked, locked as a whole or
/// field by field; a series' date of last media added, with folders, virtual episodes, no children
/// and dates before, equal to or after its own; an artist's cumulative run time; a collection's
/// premiere date and production year from dated, undated and year-less children; and which
/// providers a movie refresh runs when the item is due for a refresh or not.
/// </summary>
/// <remarks>
/// Each step records what the call returned and the folder's dates, genres, studios, rating and
/// run time afterwards. Nothing is saved: the items never reach the library.
/// </remarks>
public sealed class FolderDatesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "FolderDates";

    private static readonly DateTime _jan2 = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    private static readonly DateTime _mar4 = new(2020, 3, 4, 5, 6, 7, DateTimeKind.Utc);
    private static readonly DateTime _later = new(2025, 6, 7, 0, 0, 0, DateTimeKind.Utc);

    private readonly AcceptanceApplicationFactory _factory;

    public FolderDatesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FolderDates_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var services = _factory.Services.GetRequiredService<IServerApplicationHost>().GetExports<IMetadataService>().ToList();
        object Service(string name) => services.First(s => s.GetType().Name == name);
        var series = Service("SeriesMetadataService");
        var boxSets = Service("BoxSetMetadataService");
        var artists = Service("ArtistMetadataService");
        var folders = Service("FolderMetadataService");
        var movies = Service("MovieMetadataService");

        recorder.Note("-- whether children are consulted (plain/full refresh, changes so far None/MetadataImport)");
        foreach (var (service, item) in new (object, BaseItem)[] { (series, new Series()), (boxSets, new BoxSet()), (artists, new MusicArtist()), (folders, new Folder()), (movies, new Movie()) })
        {
            var answers = new List<string>();
            foreach (var full in new[] { false, true })
            {
                foreach (var change in new[] { ItemUpdateType.None, ItemUpdateType.MetadataImport })
                {
                    answers.Add($"{(full ? "full" : "plain")}/{change}={Call(service, "EnableUpdateMetadataFromChildren", item, full, change)}");
                }
            }

            recorder.Note($"  {item.GetType().Name}: {string.Join(", ", answers)}");
        }

        recorder.Note("-- a collection given two dated movies (premiere, genres, studios, rating)");
        void Collection(string title, bool full, ItemUpdateType change, bool locked, params MetadataField[] lockedFields)
        {
            var boxSet = new BoxSet { Genres = ["Old"], Studios = ["Old Studio"], OfficialRating = "G", ProductionYear = 2010, IsLocked = locked, LockedFields = lockedFields };
            var result = Call(boxSets, "UpdateMetadataFromChildren", boxSet, DatedMovies(), full, change);
            recorder.Note($"  {title}: returned {result}; {Describe(boxSet)}");
        }

        Collection("plain refresh, no changes", false, ItemUpdateType.None, false);
        Collection("full refresh", true, ItemUpdateType.None, false);
        Collection("plain refresh after a change", false, ItemUpdateType.MetadataImport, false);
        Collection("full refresh, locked", true, ItemUpdateType.None, true);
        Collection("full refresh, genres, studios and rating locked", true, ItemUpdateType.None, false, MetadataField.Genres, MetadataField.Studios, MetadataField.OfficialRating);

        recorder.Note("-- a series' date of last media added (plain refresh, no changes)");
        void LastAdded(string title, DateTime? before, params BaseItem[] children)
        {
            var show = new Series { DateLastMediaAdded = before };
            var result = Call(series, "UpdateMetadataFromChildren", show, children, false, ItemUpdateType.None);
            recorder.Note($"  {title}: returned {result}; last media added {Date(before)} -> {Date(show.DateLastMediaAdded)}");
        }

        LastAdded("none yet, no children", null);
        LastAdded("none yet, two episodes", null, Episode(_jan2), Episode(_mar4));
        LastAdded("already the newest episode's", _mar4, Episode(_jan2), Episode(_mar4));
        LastAdded("older than the newest episode", _jan2, Episode(_jan2), Episode(_mar4));
        LastAdded("newer than every episode", _later, Episode(_jan2), Episode(_mar4));
        LastAdded("none yet, an episode, a newer virtual episode and a newer season", null, Episode(_jan2), Episode(_later, isVirtual: true), new Season { DateCreated = _later });
        LastAdded("none yet, only a virtual episode", null, Episode(_later, isVirtual: true));
        LastAdded("the earliest date, only a virtual episode", DateTime.MinValue, Episode(_later, isVirtual: true));
        LastAdded("none yet, an episode with the earliest date", null, Episode(DateTime.MinValue));
        LastAdded("the earliest date, an episode with the earliest date", DateTime.MinValue, Episode(DateTime.MinValue));

        recorder.Note("-- an artist's cumulative run time (songs of 100 and 200 ticks, one without, an album of 999)");
        void RunTime(string title, long? before, bool full, ItemUpdateType change)
        {
            var artist = new MusicArtist { RunTimeTicks = before };
            BaseItem[] children = [new Audio { RunTimeTicks = 100 }, new Audio { RunTimeTicks = 200 }, new Audio(), new MusicAlbum { RunTimeTicks = 999 }];
            var result = Call(artists, "UpdateMetadataFromChildren", artist, children, full, change);
            recorder.Note($"  {title}: returned {result}; run time {before?.ToString(CultureInfo.InvariantCulture) ?? "-"} -> {artist.RunTimeTicks?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
        }

        RunTime("none yet, plain refresh", null, false, ItemUpdateType.None);
        RunTime("none yet, full refresh", null, true, ItemUpdateType.None);
        RunTime("none yet, plain refresh after a change", null, false, ItemUpdateType.MetadataImport);
        RunTime("already 300, full refresh", 300, true, ItemUpdateType.None);
        RunTime("0, full refresh", 0, true, ItemUpdateType.None);

        recorder.Note("-- a collection's premiere date and production year (full refresh; the movies have no genres, studios or rating)");
        void Premiere(string title, DateTime? premiere, int? year, params BaseItem[] children)
        {
            var boxSet = new BoxSet { PremiereDate = premiere, ProductionYear = year };
            var result = Call(boxSets, "UpdateMetadataFromChildren", boxSet, children, true, ItemUpdateType.None);
            recorder.Note($"  {title}: returned {result}; premiere {Date(premiere)} -> {Date(boxSet.PremiereDate)}, year {year?.ToString(CultureInfo.InvariantCulture) ?? "-"} -> {boxSet.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
        }

        Premiere("none yet, no children", null, null);
        Premiere("2010, no children", _later, 2010);
        Premiere("none yet, two dated movies", null, null, Film(new DateTime(2001, 5, 1, 0, 0, 0, DateTimeKind.Utc), 2001), Film(new DateTime(1999, 3, 2, 0, 0, 0, DateTimeKind.Utc), 1999));
        Premiere("already the earliest movie's", new DateTime(1999, 3, 2, 0, 0, 0, DateTimeKind.Utc), 1999, Film(new DateTime(2001, 5, 1, 0, 0, 0, DateTimeKind.Utc), 2001), Film(new DateTime(1999, 3, 2, 0, 0, 0, DateTimeKind.Utc), 1999));
        Premiere("the earliest movie's date with another year", new DateTime(1999, 3, 2, 0, 0, 0, DateTimeKind.Utc), 2005, Film(new DateTime(2001, 5, 1, 0, 0, 0, DateTimeKind.Utc), 2001), Film(new DateTime(1999, 3, 2, 0, 0, 0, DateTimeKind.Utc), 1999));
        Premiere("another date in the same year as the earliest movie's", new DateTime(1999, 1, 1, 0, 0, 0, DateTimeKind.Utc), 1999, Film(new DateTime(2001, 5, 1, 0, 0, 0, DateTimeKind.Utc), 2001), Film(new DateTime(1999, 3, 2, 0, 0, 0, DateTimeKind.Utc), 1999));
        Premiere("none yet, a dated movie and an older undated one", null, null, Film(new DateTime(2001, 5, 1, 0, 0, 0, DateTimeKind.Utc), 2001), Film(null, 1990));
        Premiere("none yet, undated movies of 1995 and 1990", null, null, Film(null, 1995), Film(null, 1990));
        Premiere("a 2000 premiere, undated movies of 1995 and 1990", new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), 2000, Film(null, 1995), Film(null, 1990));
        Premiere("1990 only, undated movies of 1995 and 1990", null, 1990, Film(null, 1995), Film(null, 1990));
        Premiere("none yet, undated movies of 1995 and no year", null, null, Film(null, 1995), Film(null, null));
        Premiere("none yet, a movie dated the earliest date of 1980 and an undated one of 1995", null, null, Film(DateTime.MinValue, 1980), Film(null, 1995));

        recorder.Note("-- which providers a movie refresh runs (not the first refresh)");
        var fileSystem = _factory.Services.GetRequiredService<IFileSystem>();
        foreach (var mode in new[] { MetadataRefreshMode.ValidationOnly, MetadataRefreshMode.Default })
        {
            foreach (var due in new[] { false, true })
            {
                var movie = new Movie { Name = "Nowhere", Path = "/nowhere/Nowhere (2020).mkv" };
                var options = new MetadataRefreshOptions(new DirectoryService(fileSystem)) { MetadataRefreshMode = mode };
                string outcome;
                try
                {
                    var providers = ((IEnumerable<IMetadataProvider>)Call(movies, "GetProviders", movie, new LibraryOptions(), options, false, due)!).Select(p => p.Name);
                    outcome = string.Join(", ", providers.Order(StringComparer.Ordinal));
                }
                catch (TargetInvocationException ex) when (ex.InnerException is not null)
                {
                    outcome = "threw " + ex.InnerException.GetType().Name;
                }

                recorder.Note($"  {mode}, {(due ? "due" : "not due")} for a refresh: [{outcome}]");
            }
        }

        recorder.Verify(Suite, "flow-folder-dates");
    }

    private static object? Call(object service, string name, params object?[] args)
    {
        for (var type = service.GetType(); type is not null; type = type.BaseType)
        {
            var method = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (method is not null)
            {
                return method.Invoke(service, args);
            }
        }

        throw new MissingMethodException(service.GetType().Name, name);
    }

    private static Episode Episode(DateTime created, bool isVirtual = false)
        => new() { DateCreated = created, IsVirtualItem = isVirtual };

    private static Movie Film(DateTime? premiere, int? year)
        => new() { PremiereDate = premiere, ProductionYear = year };

    private static BaseItem[] DatedMovies()
    {
        var first = Film(new DateTime(2001, 5, 1, 0, 0, 0, DateTimeKind.Utc), 2001);
        first.Genres = ["Drama"];
        first.Studios = ["Studio One"];
        first.OfficialRating = "PG-13";
        var second = Film(new DateTime(1999, 3, 2, 0, 0, 0, DateTimeKind.Utc), 1999);
        second.Genres = ["drama", "Comedy"];
        second.Studios = ["Studio Two"];
        second.OfficialRating = "R";
        return [first, second];
    }

    private static string Date(DateTime? date)
        => date is null ? "-" : date.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Describe(BaseItem item)
        => $"premiere {Date(item.PremiereDate)}, year {item.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "-"}, genres {string.Join('/', item.Genres)}, studios {string.Join('/', item.Studios)}, rating {item.OfficialRating ?? "-"}";
}
