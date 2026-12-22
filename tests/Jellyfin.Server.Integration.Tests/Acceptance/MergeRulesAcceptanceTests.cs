using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.Manager;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How the metadata service merges what a provider found into an item: an empty movie given
/// everything; a full movie given other values, keeping its own and joining the lists; the same
/// with all data replaced, by a source with a blank name and no sort name or 3D format; every
/// lockable field locked; the metadata settings (lock, locked fields, dates, country and language)
/// merged and not merged, kept and replaced; the run time, display order and album artists of a
/// series, a box set and an album; people merged by name without regard to accents, with their
/// ids, image, role and sort order; provider ids that cannot be valid, on both sides; and a source
/// that is not there. Recorded: per case, every field of the target after the merge.
/// </summary>
/// <remarks>
/// The merge is the metadata service's own static merge, called in process.
/// </remarks>
public sealed class MergeRulesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "MergeRules";

    private static readonly DateTime _sourceDate = new(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
    private static readonly DateTime _targetDate = new(2010, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly AcceptanceApplicationFactory _factory;

    public MergeRulesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MergeRules_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);

        void Case<T>(string title, T source, T target, List<PersonInfo>? sourcePeople, List<PersonInfo>? targetPeople, MetadataField[] locked, bool replace, bool settings)
            where T : BaseItem
        {
            recorder.Note($"-- {title} (replace {replace}, merge settings {settings}{(locked.Length > 0 ? ", locked " + string.Join('/', locked) : string.Empty)})");
            var sourceResult = MakeResult(source, sourcePeople);
            var targetResult = MakeResult(target, targetPeople);
            try
            {
                Merge(sourceResult, targetResult, locked, replace, settings);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                recorder.Note($"  threw {ex.InnerException.GetType().Name}");
                return;
            }

            foreach (var line in Describe(target, (IReadOnlyList<PersonInfo>?)targetResult.GetType().GetProperty("People")!.GetValue(targetResult)))
            {
                recorder.Note("  " + line);
            }
        }

        Case("an empty movie given everything", FullMovie("Source"), new Movie(), SourcePeople(), null, [], false, false);
        Case("a full movie given other values", FullMovie("Source"), FullMovie("Target"), SourcePeople(), TargetPeople(), [], false, false);
        Case("a full movie replaced by a source with a blank name and no sort name or 3D format", Blanked(FullMovie("Source")), FullMovie("Target"), SourcePeople(), TargetPeople(), [], true, false);
        Case("a full movie replaced by a full source", FullMovie("Source"), FullMovie("Target"), SourcePeople(), TargetPeople(), [], true, false);
        Case("a full movie with no people given none", FullMovie("Source"), FullMovie("Target"), null, null, [], false, false);
        Case("a full movie with people given none", FullMovie("Source"), FullMovie("Target"), [], TargetPeople(), [], false, false);
        Case("an empty movie with every lockable field locked", FullMovie("Source"), new Movie(), SourcePeople(), null, Lockable(), true, false);
        Case("a full movie with every lockable field locked", FullMovie("Source"), FullMovie("Target"), SourcePeople(), TargetPeople(), Lockable(), true, false);

        Case("settings: an unlocked movie given a lock", Settings(new Movie(), true, [MetadataField.Genres], _sourceDate, _sourceDate, "SE", "sv"), Settings(new Movie(), false, [], _targetDate, _targetDate, null, null), null, null, [], false, true);
        Case("settings: a locked movie given more locked fields and no dates", Settings(new Movie(), false, [MetadataField.Overview, MetadataField.Tags], DateTime.MinValue, DateTime.MinValue, "SE", "sv"), Settings(new Movie(), true, [MetadataField.Overview], _targetDate, _targetDate, "DE", "de"), null, null, [], false, true);
        Case("settings: a locked movie replaced, given no dates", Settings(new Movie(), false, [], DateTime.MinValue, DateTime.MinValue, "SE", "sv"), Settings(new Movie(), true, [MetadataField.Overview], _targetDate, _targetDate, "DE", "de"), null, null, [], true, true);
        Case("settings: not merged", Settings(new Movie(), true, [MetadataField.Genres], _sourceDate, _sourceDate, "SE", "sv"), Settings(new Movie(), false, [], _targetDate, _targetDate, null, null), null, null, [], true, false);

        Case("an empty series given a run time and display order", new Series { RunTimeTicks = 600, DisplayOrder = "absolute" }, new Series(), null, null, [], false, false);
        Case("a series with a run time and display order kept", new Series { RunTimeTicks = 600, DisplayOrder = "absolute" }, new Series { RunTimeTicks = 300, DisplayOrder = "aired" }, null, null, [], false, false);
        Case("a series replaced by a run time and a blank display order", new Series { RunTimeTicks = 600, DisplayOrder = " " }, new Series { RunTimeTicks = 300, DisplayOrder = "aired" }, null, null, [], true, false);
        Case("a series replaced, with its run time locked", new Series { RunTimeTicks = 600, DisplayOrder = "absolute" }, new Series { RunTimeTicks = 300, DisplayOrder = "aired" }, null, null, [MetadataField.Runtime], true, false);
        Case("an empty box set given a display order", new BoxSet { DisplayOrder = "PremiereDate" }, new BoxSet(), null, null, [], false, false);

        Case("an album with no artists given two", new MusicAlbum { AlbumArtists = ["Artist A", "Artist B"] }, new MusicAlbum(), null, null, [], false, false);
        Case("an album with an artist given the same in other case and another", new MusicAlbum { AlbumArtists = ["artist a", "Artist C"] }, new MusicAlbum { AlbumArtists = ["Artist A"] }, null, null, [], false, false);
        Case("an album with an artist given none", new MusicAlbum { AlbumArtists = [] }, new MusicAlbum { AlbumArtists = ["Artist A"] }, null, null, [], false, false);
        Case("an album with an artist replaced", new MusicAlbum { AlbumArtists = ["Artist C"] }, new MusicAlbum { AlbumArtists = ["Artist A"] }, null, null, [], true, false);

        Case("a movie given a source that is not there", (Movie)null!, new Movie(), null, null, [], false, false);

        recorder.Verify(Suite, "flow-merge-rules");
    }

    private static object MakeResult<T>(T item, List<PersonInfo>? people)
        where T : BaseItem
    {
        if (item is null)
        {
            return null!;
        }

        var type = typeof(MetadataResult<>).MakeGenericType(item.GetType());
        var result = Activator.CreateInstance(type)!;
        type.GetProperty("Item")!.SetValue(result, item);
        if (people is not null)
        {
            type.GetProperty("People")!.SetValue(result, people);
        }

        return result;
    }

    private static void Merge(object source, object target, MetadataField[] locked, bool replace, bool settings)
    {
        var item = target.GetType().GetGenericArguments()[0];
        var lookup = item.GetInterfaces().First(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IHasLookupInfo<>)).GetGenericArguments()[0];
        var method = typeof(MetadataService<,>).MakeGenericType(item, lookup).GetMethod("MergeBaseItemData", BindingFlags.NonPublic | BindingFlags.Static)!;
        method.Invoke(null, [source, target, locked, replace, settings]);
    }

    private static MetadataField[] Lockable()
        => [MetadataField.Name, MetadataField.Genres, MetadataField.OfficialRating, MetadataField.Overview, MetadataField.Cast, MetadataField.Runtime, MetadataField.Studios, MetadataField.Tags, MetadataField.ProductionLocations];

    private static Movie FullMovie(string who)
    {
        var source = who == "Source";
        var movie = new Movie
        {
            Name = who + " Name",
            OriginalTitle = who + " Original",
            HomePageUrl = $"https://{who.ToLowerInvariant()}.example/",
            OriginalLanguage = source ? "ja" : "fr",
            CommunityRating = source ? 7.5f : 6f,
            CriticRating = source ? 81 : 55,
            EndDate = source ? _sourceDate : _targetDate,
            Genres = source ? ["Drama", "Comedy"] : ["Action"],
            IndexNumber = source ? 2 : 1,
            ParentIndexNumber = source ? 4 : 3,
            OfficialRating = source ? "PG" : "R",
            CustomRating = who + " Custom",
            Tagline = who + " Tagline",
            Overview = who + " Overview",
            PremiereDate = source ? _sourceDate : _targetDate,
            ProductionYear = source ? 2021 : 2010,
            RunTimeTicks = source ? 900 : 100,
            Studios = source ? ["studio one", "Studio Two"] : ["Studio One"],
            Tags = source ? ["tag-b", "Tag-A"] : ["tag-a"],
            ProductionLocations = source ? ["Japan", "sweden"] : ["Sweden"],
            RemoteTrailers = source
                ? [new MediaUrl { Url = "https://trailers.example/1", Name = "Source first" }, new MediaUrl { Url = "https://trailers.example/2", Name = "Source second" }]
                : [new MediaUrl { Url = "https://trailers.example/1", Name = "Target first" }],
            ForcedSortName = who + " Sort",
            Video3DFormat = source ? Video3DFormat.FullSideBySide : Video3DFormat.HalfTopAndBottom,
        };
        if (source)
        {
            movie.ProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Tmdb"] = "34",
                ["Imdb"] = "tt0000001",
                ["Tvdb"] = "5",
                ["AudioDbAlbum"] = "not a number",
            };
        }
        else
        {
            movie.ProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Tmdb"] = "12",
                ["Imdb"] = "not an imdb id",
                ["TmdbCollection"] = "-1",
                ["Custom"] = "kept",
            };
        }

        return movie;
    }

    private static Movie Blanked(Movie movie)
    {
        movie.Name = " ";
        movie.ForcedSortName = null;
        movie.Video3DFormat = null;
        return movie;
    }

    private static Movie Settings(Movie movie, bool locked, MetadataField[] fields, DateTime created, DateTime modified, string? country, string? language)
    {
        movie.IsLocked = locked;
        movie.LockedFields = fields;
        movie.DateCreated = created;
        movie.DateModified = modified;
        movie.PreferredMetadataCountryCode = country;
        movie.PreferredMetadataLanguage = language;
        return movie;
    }

    private static List<PersonInfo> SourcePeople() =>
    [
        new PersonInfo { Name = "Álice Actor", Type = PersonKind.Actor, Role = "Hero", ImageUrl = "https://people.example/alice.jpg", SortOrder = 1, ProviderIds = new(StringComparer.OrdinalIgnoreCase) { ["Tmdb"] = "100", ["Imdb"] = "nm0000001" } },
        new PersonInfo { Name = "Bob Director", Type = PersonKind.Director, Role = "Ignored", ImageUrl = "https://people.example/bob.jpg", SortOrder = 7, ProviderIds = new(StringComparer.OrdinalIgnoreCase) { ["Tmdb"] = "x" } },
        new PersonInfo { Name = "Carol New", Type = PersonKind.Writer },
    ];

    private static List<PersonInfo> TargetPeople() =>
    [
        new PersonInfo { Name = "alice actor", Type = PersonKind.Actor, ProviderIds = new(StringComparer.OrdinalIgnoreCase) { ["Tmdb"] = "200" } },
        new PersonInfo { Name = "Alice Actor", Type = PersonKind.Actor, Role = "Double", ImageUrl = "https://people.example/double.jpg", SortOrder = 2, ProviderIds = new(StringComparer.OrdinalIgnoreCase) { ["Imdb"] = "bad" } },
        new PersonInfo { Name = "Bob Director", Type = PersonKind.Director, Role = " " },
        new PersonInfo { Name = "Dave Alone", Type = PersonKind.Producer },
    ];

    private static IEnumerable<string> Describe(BaseItem item, IReadOnlyList<PersonInfo>? people)
    {
        static string D(DateTime? d) => d?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "-";
        static string L(IEnumerable<string>? l) => l is null ? "-" : "[" + string.Join(", ", l) + "]";

        yield return $"name {item.Name ?? "-"}; original {item.OriginalTitle ?? "-"}; home {item.HomePageUrl ?? "-"}; language {item.OriginalLanguage ?? "-"}; sort {item.ForcedSortName ?? "-"}";
        yield return $"ratings: community {item.CommunityRating?.ToString(CultureInfo.InvariantCulture) ?? "-"}, critic {item.CriticRating?.ToString(CultureInfo.InvariantCulture) ?? "-"}, official {item.OfficialRating ?? "-"}, custom {item.CustomRating ?? "-"}";
        yield return $"numbers: index {item.IndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "-"}, parent index {item.ParentIndexNumber?.ToString(CultureInfo.InvariantCulture) ?? "-"}, year {item.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "-"}, run time {item.RunTimeTicks?.ToString(CultureInfo.InvariantCulture) ?? "-"}";
        yield return $"dates: premiere {D(item.PremiereDate)}, end {D(item.EndDate)}, created {D(item.DateCreated)}, modified {D(item.DateModified)}";
        yield return $"text: tagline {item.Tagline ?? "-"}; overview {item.Overview ?? "-"}";
        yield return $"lists: genres {L(item.Genres)}, studios {L(item.Studios)}, tags {L(item.Tags)}, locations {L(item.ProductionLocations)}";
        yield return $"trailers {L(item.RemoteTrailers?.Select(t => $"{t.Url} ({t.Name})"))}";
        yield return $"ids {L(item.ProviderIds?.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"))}";
        yield return $"settings: locked {item.IsLocked}, locked fields {L(item.LockedFields?.Select(f => f.ToString()))}, country {item.PreferredMetadataCountryCode ?? "-"}, language {item.PreferredMetadataLanguage ?? "-"}";
        if (item is Video video)
        {
            yield return $"3D {video.Video3DFormat?.ToString() ?? "-"}";
        }

        if (item is IHasDisplayOrder ordered)
        {
            yield return $"display order {ordered.DisplayOrder ?? "-"}";
        }

        if (item is MusicAlbum album)
        {
            yield return $"album artists {L(album.AlbumArtists)}";
        }

        if (people is null)
        {
            yield return "people: none";
            yield break;
        }

        yield return $"people: {people.Count}";
        foreach (var person in people)
        {
            yield return $"  {person.Name} ({person.Type}): role {person.Role ?? "-"}, image {person.ImageUrl ?? "-"}, sort {person.SortOrder?.ToString(CultureInfo.InvariantCulture) ?? "-"}, ids {L(person.ProviderIds?.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"))}";
        }
    }
}
