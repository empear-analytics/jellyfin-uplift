using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the filters and sort orders of the item queries over HTTP, on a library
/// whose movies have sizes, audio and subtitle languages, external ids, people, a lock and user
/// data (a favourite, a played one, a liked and a disliked one).
/// </summary>
/// <remarks>
/// A class of its own, so the details it adds to the shared library do not show in other
/// recordings. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class ItemQueryAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ItemQueries";

    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly Dictionary<AcceptanceApplicationFactory, Details> _details = [];

    private static readonly Dictionary<string, Func<Details, string>> _cases = new(StringComparer.Ordinal)
    {
        ["hd"] = d => Movies(d, "isHd=true"),
        ["sd"] = d => Movies(d, "isHd=false"),
        ["4k"] = d => Movies(d, "is4K=true"),
        ["min-width"] = d => Movies(d, "minWidth=1900"),
        ["max-width"] = d => Movies(d, "maxWidth=1000"),
        ["min-height"] = d => Movies(d, "minHeight=1000"),
        ["max-height"] = d => Movies(d, "maxHeight=1100"),
        ["has-subtitles"] = d => Movies(d, "hasSubtitles=true"),
        ["has-no-subtitles"] = d => Movies(d, "hasSubtitles=false"),
        ["audio-language"] = d => Movies(d, "audioLanguages=fra"),
        ["subtitle-language-external"] = d => Movies(d, "subtitleLanguages=swe"),
        ["subtitle-languages"] = d => Movies(d, "subtitleLanguages=eng,fre"),
        ["has-imdb-id"] = d => Movies(d, "hasImdbId=true"),
        ["has-no-imdb-id"] = d => Movies(d, "hasImdbId=false"),
        ["has-tmdb-id"] = d => Movies(d, "hasTmdbId=true"),
        ["has-tvdb-id"] = d => Movies(d, "hasTvdbId=true"),
        ["is-locked"] = d => Movies(d, "isLocked=true"),
        ["is-not-locked"] = d => Movies(d, "isLocked=false"),
        ["is-favorite"] = d => Movies(d, "isFavorite=true"),
        ["is-not-favorite"] = d => Movies(d, "isFavorite=false"),
        ["is-played"] = d => Movies(d, "isPlayed=true"),
        ["filter-favorite"] = d => Movies(d, "filters=IsFavorite"),
        ["filter-played"] = d => Movies(d, "filters=IsPlayed"),
        ["filter-unplayed"] = d => Movies(d, "filters=IsUnplayed"),
        ["filter-likes"] = d => Movies(d, "filters=Likes"),
        ["filter-dislikes"] = d => Movies(d, "filters=Dislikes"),
        ["filter-resumable"] = d => Movies(d, "filters=IsResumable"),
        ["filter-favorite-or-likes"] = d => Movies(d, "filters=IsFavoriteOrLikes"),
        ["filter-folders"] = d => $"/Items?userId={d.UserId}&recursive=true&filters=IsFolder&sortBy=SortName",
        ["filter-not-folders"] = d => $"/Items?userId={d.UserId}&recursive=true&filters=IsNotFolder&sortBy=SortName&limit=4",
        ["person"] = d => Movies(d, "person=Ann Actor"),
        ["person-director"] = d => Movies(d, "person=Dee Rector&personTypes=Director"),
        ["person-wrong-type"] = d => Movies(d, "person=Ann Actor&personTypes=Director"),
        ["person-ids"] = d => Movies(d, $"personIds={d.PersonId}"),
        ["person-ids-types"] = d => Movies(d, $"personIds={d.PersonId}&personTypes=GuestStar"),
        ["genre-ids"] = d => Movies(d, $"genreIds={d.GenreId}"),
        ["studio-ids"] = d => Movies(d, $"studioIds={d.StudioId}"),
        ["min-critic-rating"] = d => Movies(d, "minCriticRating=50"),
        ["premiere-range"] = d => Movies(d, "minPremiereDate=2022-06-01T00:00:00Z&maxPremiereDate=2024-06-01T00:00:00Z"),
        ["has-parental-rating"] = d => Movies(d, "hasParentalRating=true"),
        ["has-no-official-rating"] = d => Movies(d, "hasOfficialRating=false"),
        ["has-official-rating"] = d => Movies(d, "hasOfficialRating=true"),
        ["min-official-rating"] = d => Movies(d, "minOfficialRating=R"),
        ["official-rating-range"] = d => Movies(d, "minOfficialRating=PG&maxOfficialRating=PG-13"),
        ["exclude-ids"] = d => Movies(d, $"excludeItemIds={d.Library.Movies[0].Id},{d.Library.Movies[1].Id}"),
        ["exclude-location-virtual"] = d => Movies(d, "excludeLocationTypes=Virtual"),
        ["is-missing-false"] = d => $"/Items?userId={d.UserId}&recursive=true&isMissing=false&includeItemTypes=Episode&sortBy=SortName",
        ["is-unaired"] = d => $"/Items?userId={d.UserId}&recursive=true&isUnaired=true&includeItemTypes=Episode",
        ["is-aired"] = d => $"/Items?userId={d.UserId}&recursive=true&isUnaired=false&includeItemTypes=Episode&sortBy=SortName",
        ["index-number"] = d => $"/Items?userId={d.UserId}&recursive=true&indexNumber=2&includeItemTypes=Episode,Audio&sortBy=SortName",
        ["series-status"] = d => $"/Items?userId={d.UserId}&recursive=true&seriesStatus=Continuing&includeItemTypes=Series",
        ["series-status-ended"] = d => $"/Items?userId={d.UserId}&recursive=true&seriesStatus=Ended&includeItemTypes=Series",
        ["album-ids"] = d => $"/Items?userId={d.UserId}&recursive=true&albumIds={d.Library.Album.Id}&sortBy=IndexNumber",
        ["albums-by-name"] = d => $"/Items?userId={d.UserId}&recursive=true&albums=Album X&includeItemTypes=Audio&sortBy=IndexNumber",
        ["artists-by-name"] = d => $"/Items?userId={d.UserId}&recursive=true&artists=Zzyzx Acceptance Quartet&includeItemTypes=MusicAlbum",
        ["contributing-artist-ids"] = d => $"/Items?userId={d.UserId}&recursive=true&contributingArtistIds={d.Library.Artist.Id}&includeItemTypes=MusicAlbum",
        ["exclude-artist-ids"] = d => $"/Items?userId={d.UserId}&recursive=true&excludeArtistIds={d.Library.Artist.Id}&includeItemTypes=Audio,MusicAlbum",
        ["theme-and-extras"] = d => Movies(d, "hasThemeSong=false&hasThemeVideo=false&hasSpecialFeature=false&hasTrailer=false"),
        ["has-theme-song"] = d => Movies(d, "hasThemeSong=true"),
        ["is-place-holder"] = d => Movies(d, "isPlaceHolder=false"),
        ["image-type-limit"] = d => Movies(d, "enableImageTypes=Primary,Backdrop&imageTypeLimit=1&fields=PrimaryImageAspectRatio"),
        ["all-fields"] = d => $"/Items?userId={d.UserId}&ids={d.Library.Movies[0].Id}&fields=AirTime,CanDelete,CanDownload,ChannelInfo,Chapters,Trickplay,ChildCount,CumulativeRunTimeTicks,CustomRating,DateCreated,DateLastMediaAdded,DisplayPreferencesId,Etag,ExternalUrls,Genres,ItemCounts,MediaSourceCount,MediaSources,OriginalTitle,Overview,ParentId,Path,People,PlayAccess,ProductionLocations,ProviderIds,PrimaryImageAspectRatio,RecursiveItemCount,Settings,SeriesStudio,SortName,SpecialEpisodeNumbers,Studios,Taglines,Tags,RemoteTrailers,MediaStreams,SeasonUserData,DateLastRefreshed,DateLastSaved,RefreshState,ChannelImage,EnableMediaSourceDisplay,Width,Height,ExtraIds,LocalTrailerCount,IsHD,SpecialFeatureCount",
        ["sort-critic-rating"] = d => Movies(d, "sortBy=CriticRating,SortName&sortOrder=Descending"),
        ["sort-runtime"] = d => Movies(d, "sortBy=Runtime,SortName"),
        ["sort-date-created"] = d => Movies(d, "sortBy=DateCreated&sortOrder=Descending"),
        ["sort-play-count"] = d => Movies(d, "sortBy=PlayCount,SortName&sortOrder=Descending"),
        ["sort-date-played"] = d => Movies(d, "sortBy=DatePlayed,SortName&sortOrder=Descending"),
        ["sort-favorite-or-liked"] = d => Movies(d, "sortBy=IsFavoriteOrLiked,SortName&sortOrder=Descending"),
        ["sort-is-played"] = d => Movies(d, "sortBy=IsPlayed,SortName"),
        ["sort-is-unplayed"] = d => Movies(d, "sortBy=IsUnplayed,SortName"),
        ["sort-official-rating"] = d => Movies(d, "sortBy=OfficialRating,SortName"),
        ["sort-community-rating"] = d => Movies(d, "sortBy=CommunityRating,SortName&sortOrder=Ascending"),
        ["sort-production-year"] = d => Movies(d, "sortBy=ProductionYear,SortName"),
        ["sort-name"] = d => Movies(d, "sortBy=Name&sortOrder=Descending"),
        ["sort-premiere-date"] = d => Movies(d, "sortBy=PremiereDate,SortName"),
        ["sort-date-last-content-added"] = d => $"/Items?userId={d.UserId}&recursive=true&includeItemTypes=Series,MusicAlbum&sortBy=DateLastContentAdded,SortName",
        ["sort-album"] = d => $"/Items?userId={d.UserId}&recursive=true&includeItemTypes=Audio&sortBy=Album,IndexNumber",
        ["sort-album-artist"] = d => $"/Items?userId={d.UserId}&recursive=true&includeItemTypes=Audio,MusicAlbum&sortBy=AlbumArtist,SortName",
        ["sort-artist"] = d => $"/Items?userId={d.UserId}&recursive=true&includeItemTypes=Audio&sortBy=Artist,SortName",
        ["sort-series-sort-name"] = d => $"/Items?userId={d.UserId}&recursive=true&includeItemTypes=Episode&sortBy=SeriesSortName,ParentIndexNumber,IndexNumber",
        ["sort-airtime"] = d => $"/Items?userId={d.UserId}&recursive=true&includeItemTypes=Episode&sortBy=AiredEpisodeOrder,SortName",
        ["sort-studio"] = d => Movies(d, "sortBy=Studio,SortName"),
        ["user-route"] = d => $"/Users/{d.UserId}/Items?recursive=true&includeItemTypes=Movie&isFavorite=true",
        ["user-route-resume"] = d => $"/UserItems/Resume?userId={d.UserId}&mediaTypes=Video",
        ["user-route-resume-legacy"] = d => $"/Users/{d.UserId}/Items/Resume?limit=1",
        ["no-user"] = d => "/Items?recursive=true&includeItemTypes=Movie&sortBy=SortName&limit=2",
        ["parent-and-types"] = d => $"/Items?userId={d.UserId}&parentId={d.Library.Folders["movies"].Id}&includeItemTypes=Movie&isHd=true",
        ["unknown-parent"] = d => $"/Items?userId={d.UserId}&parentId=0badc0de-0000-4000-8000-000000000001",
    };

    private readonly AcceptanceApplicationFactory _factory;

    public ItemQueryAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<string> CaseIds => new(_cases.Keys.Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task Get_MatchesRecording(string caseId)
    {
        var details = await GetDetailsAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);

        await recorder.SendAsync(HttpMethod.Get, _cases[caseId](details));

        recorder.Verify(Suite, caseId);
    }

    private static string Movies(Details d, string query)
        => $"/Items?userId={d.UserId}&recursive=true&includeItemTypes=Movie&sortBy=SortName&{query}";

    private async Task<Details> GetDetailsAsync()
    {
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_details.TryGetValue(_factory, out var details))
            {
                details = await AddDetailsAsync();
                _details[_factory] = details;
            }

            return details;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Gives the movies of the shared library sizes, streams, external ids, people, a lock and
    /// user data, and the third episode a premiere date far in the future.
    /// </summary>
    private async Task<Details> AddDetailsAsync()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var streams = _factory.Services.GetRequiredService<IMediaStreamRepository>();
        var movies = library.Movies;

        static MediaStream Video(int width, int height) => new() { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = width, Height = height, IsDefault = true };
        static MediaStream Audio(string language) => new() { Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = language, IsDefault = true };
        static MediaStream Subtitle(int index, string language, bool external) => new() { Index = index, Type = MediaStreamType.Subtitle, Codec = "srt", Language = language, IsExternal = external };

        async Task Update(BaseItem item, int width, int height, List<MediaStream> mediaStreams, Action<BaseItem> change)
        {
            item.Width = width;
            item.Height = height;
            change(item);
            await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
            streams.SaveMediaStreams(item.Id, mediaStreams, CancellationToken.None);
        }

        await Update(movies[0], 3840, 2160, [Video(3840, 2160), Audio("eng"), Subtitle(2, "eng", false), Subtitle(3, "swe", true)], m =>
        {
            m.ProviderIds = new Dictionary<string, string> { ["Imdb"] = "tt0000001", ["Tmdb"] = "1" };
            m.IsLocked = true;
            m.CriticRating = 90;
        });
        await Update(movies[1], 1920, 1080, [Video(1920, 1080), Audio("fra"), Subtitle(2, "fre", false)], m =>
        {
            m.ProviderIds = new Dictionary<string, string> { ["Tvdb"] = "2" };
            m.CriticRating = 40;
            m.OfficialRating = "PG-13";
        });
        await Update(movies[2], 640, 480, [Video(640, 480), Audio("eng")], m => m.CriticRating = 70);
        await Update(movies[3], 1280, 720, [Video(1280, 720)], m => m.OfficialRating = null);

        await libraryManager.UpdatePeopleAsync(movies[0], [new PersonInfo { Name = "Ann Actor", Role = "Hero", Type = PersonKind.Actor }, new PersonInfo { Name = "Dee Rector", Type = PersonKind.Director }], CancellationToken.None);
        await libraryManager.UpdatePeopleAsync(movies[1], [new PersonInfo { Name = "Ann Actor", Type = PersonKind.GuestStar }], CancellationToken.None);

        var series = library.Series;
        series.Status = SeriesStatus.Continuing;
        await series.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
        var unaired = library.Episodes[2];
        unaired.PremiereDate = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await unaired.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);

        using var client = await _factory.CreateAuthenticatedClientAsync();
        async Task Post(string url)
        {
            using var response = await client.PostAsync(url, null, TestContext.Current.CancellationToken);
            response.EnsureSuccessStatusCode();
        }

        await Post($"/UserFavoriteItems/{movies[0].Id}");
        await Post($"/UserPlayedItems/{movies[1].Id}?datePlayed=2026-02-01T00:00:00Z");
        await Post($"/UserItems/{movies[2].Id}/Rating?likes=true");
        await Post($"/UserItems/{movies[3].Id}/Rating?likes=false");
        await Post($"/PlayingItems/{movies[4].Id}");
        using (var stopped = await client.DeleteAsync($"/PlayingItems/{movies[4].Id}?positionTicks=6000000000", TestContext.Current.CancellationToken))
        {
            stopped.EnsureSuccessStatusCode();
        }

        var person = libraryManager.GetPerson("Ann Actor")!;
        var genre = libraryManager.GetGenre("Drama");
        var studio = libraryManager.GetStudio("Studio One");
        return new Details(library, person.Id, genre.Id, studio.Id);
    }

    private sealed record Details(AcceptanceLibrary Library, Guid PersonId, Guid GenreId, Guid StudioId)
    {
        public Guid UserId => Library.UserId;
    }
}
