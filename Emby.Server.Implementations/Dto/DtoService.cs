#pragma warning disable CS1591

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Common;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.Logging;
using Book = MediaBrowser.Controller.Entities.Book;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;
using Movie = MediaBrowser.Controller.Entities.Movies.Movie;
using MusicAlbum = MediaBrowser.Controller.Entities.Audio.MusicAlbum;
using Person = MediaBrowser.Controller.Entities.Person;
using Photo = MediaBrowser.Controller.Entities.Photo;
using Season = MediaBrowser.Controller.Entities.TV.Season;
using Series = MediaBrowser.Controller.Entities.TV.Series;

namespace Emby.Server.Implementations.Dto
{
    public partial class DtoService : IDtoService
    {
        private static readonly FrozenDictionary<BaseItemKind, BaseItemKind[]> _relatedItemKinds = new Dictionary<BaseItemKind, BaseItemKind[]>
        {
            {
                BaseItemKind.Genre, [
                    BaseItemKind.Audio,
                    BaseItemKind.Episode,
                    BaseItemKind.Movie,
                    BaseItemKind.LiveTvProgram,
                    BaseItemKind.MusicAlbum,
                    BaseItemKind.MusicArtist,
                    BaseItemKind.MusicVideo,
                    BaseItemKind.Series,
                    BaseItemKind.Trailer
                ]
            },
            {
                BaseItemKind.MusicArtist, [
                    BaseItemKind.Audio,
                    BaseItemKind.MusicAlbum,
                    BaseItemKind.MusicVideo
                ]
            },
            {
                BaseItemKind.MusicGenre, [
                    BaseItemKind.Audio,
                    BaseItemKind.MusicAlbum,
                    BaseItemKind.MusicArtist,
                    BaseItemKind.MusicVideo
                ]
            },
            {
                BaseItemKind.Person, [
                    BaseItemKind.Audio,
                    BaseItemKind.AudioBook,
                    BaseItemKind.Book,
                    BaseItemKind.Episode,
                    BaseItemKind.Movie,
                    BaseItemKind.LiveTvProgram,
                    BaseItemKind.MusicAlbum,
                    BaseItemKind.MusicArtist,
                    BaseItemKind.MusicVideo,
                    BaseItemKind.Series,
                    BaseItemKind.Trailer
                ]
            },
            {
                BaseItemKind.Studio, [
                    BaseItemKind.Audio,
                    BaseItemKind.Episode,
                    BaseItemKind.Movie,
                    BaseItemKind.LiveTvProgram,
                    BaseItemKind.MusicAlbum,
                    BaseItemKind.MusicArtist,
                    BaseItemKind.MusicVideo,
                    BaseItemKind.Series,
                    BaseItemKind.Trailer
                ]
            },
            {
                BaseItemKind.Year, [
                    BaseItemKind.Audio,
                    BaseItemKind.Episode,
                    BaseItemKind.Movie,
                    BaseItemKind.LiveTvProgram,
                    BaseItemKind.MusicAlbum,
                    BaseItemKind.MusicArtist,
                    BaseItemKind.MusicVideo,
                    BaseItemKind.Series,
                    BaseItemKind.Trailer
                ]
            }
        }.ToFrozenDictionary();

        private readonly ILogger<DtoService> _logger;
        private readonly ILibraryManager _libraryManager;
        private readonly IUserDataManager _userDataRepository;

        private readonly IImageProcessor _imageProcessor;
        private readonly IProviderManager _providerManager;
        private readonly IRecordingsManager _recordingsManager;

        private readonly IApplicationHost _appHost;
        private readonly IMediaSourceManager _mediaSourceManager;
        private readonly Lazy<ILiveTvManager> _livetvManagerFactory;

        private readonly ITrickplayManager _trickplayManager;
        private readonly IChapterManager _chapterManager;

        public DtoService(
            ILogger<DtoService> logger,
            ILibraryManager libraryManager,
            IUserDataManager userDataRepository,
            IImageProcessor imageProcessor,
            IProviderManager providerManager,
            IRecordingsManager recordingsManager,
            IApplicationHost appHost,
            IMediaSourceManager mediaSourceManager,
            Lazy<ILiveTvManager> livetvManagerFactory,
            ITrickplayManager trickplayManager,
            IChapterManager chapterManager)
        {
            _logger = logger;
            _libraryManager = libraryManager;
            _userDataRepository = userDataRepository;
            _imageProcessor = imageProcessor;
            _providerManager = providerManager;
            _recordingsManager = recordingsManager;
            _appHost = appHost;
            _mediaSourceManager = mediaSourceManager;
            _livetvManagerFactory = livetvManagerFactory;
            _trickplayManager = trickplayManager;
            _chapterManager = chapterManager;
        }

        private ILiveTvManager LivetvManager => _livetvManagerFactory.Value;

        /// <inheritdoc />
        public IReadOnlyList<BaseItemDto> GetBaseItemDtos(
            IReadOnlyList<BaseItem> items,
            DtoOptions options,
            User? user = null,
            BaseItem? owner = null,
            bool skipVisibilityCheck = false)
        {
            var accessibleItems = skipVisibilityCheck || user is null ? items : items.Where(x => x.IsVisible(user)).ToList();
            var returnItems = new BaseItemDto[accessibleItems.Count];
            List<(BaseItem, BaseItemDto)>? programTuples = null;
            List<(BaseItemDto, LiveTvChannel)>? channelTuples = null;

            // Batch-fetch user data for all items
            Dictionary<Guid, UserItemData>? userDataBatch = null;
            IReadOnlyDictionary<Guid, VersionResumeData>? resumeDataBatch = null;
            if (user is not null && options.EnableUserData)
            {
                userDataBatch = _userDataRepository.GetUserDataBatch(accessibleItems, user);

                // For items with alternate versions, the most recently played version drives resume.
                resumeDataBatch = _userDataRepository.GetResumeUserDataBatch(accessibleItems, user);
            }

            // Pre-compute collection folders once to avoid N+1 queries in CanDelete
            List<Folder>? allCollectionFolders = GetCollectionFoldersForCanDelete(user, options);

            // Batch-fetch by-name item counts to avoid N+1 queries
            Dictionary<Guid, ItemCounts>? itemCountsBatch = GetRequestedItemCountsBatch(accessibleItems, user, options);

            // Batch-fetch child counts for all folders to avoid N+1 queries.
            Dictionary<Guid, int>? childCountBatch = GetRequestedChildCountBatch(accessibleItems, user, options);

            // Batch-fetch played/total counts for all folders to avoid N+1 queries
            Dictionary<Guid, (int Played, int Total)>? playedCountBatch = GetPlayedCountBatch(accessibleItems, user, options);

            // Batch-fetch MusicArtist lookups across all items to avoid N+1 queries.
            IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch = GetArtistsBatch(accessibleItems);

            // Batch-fetch people across all items to avoid one GetPeople query per item.
            IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>>? peopleBatch = GetPeopleBatch(accessibleItems, options);

            // Batch-detect which videos own alternate versions to avoid the per-item alternate-version
            // queries in MediaSourceCount. Videos absent from this set have a single media source.
            IReadOnlySet<Guid>? alternateVersionItemIds = GetAlternateVersionItemIds(accessibleItems, options);

            for (int index = 0; index < accessibleItems.Count; index++)
            {
                var item = accessibleItems[index];
                var dto = GetBaseItemDtoInternal(
                    item,
                    options,
                    user,
                    owner,
                    userDataBatch?.GetValueOrDefault(item.Id),
                    allCollectionFolders,
                    childCountBatch,
                    playedCountBatch,
                    artistsBatch,
                    resumeDataBatch?.GetValueOrDefault(item.Id),
                    peopleBatch,
                    alternateVersionItemIds);

                if (item is LiveTvChannel tvChannel)
                {
                    (channelTuples ??= []).Add((dto, tvChannel));
                }
                else if (item is LiveTvProgram)
                {
                    (programTuples ??= []).Add((item, dto));
                }

                if (options.ContainsField(ItemFields.ItemCounts))
                {
                    SetItemByNameInfo(dto, user, itemCountsBatch);
                }

                returnItems[index] = dto;
            }

            if (programTuples is not null)
            {
                LivetvManager.AddInfoToProgramDto(programTuples, options.Fields, user).GetAwaiter().GetResult();
            }

            if (channelTuples is not null)
            {
                LivetvManager.AddChannelInfo(channelTuples, options, user);
            }

            return returnItems;
        }

        public BaseItemDto GetBaseItemDto(BaseItem item, DtoOptions options, User? user = null, BaseItem? owner = null)
        {
            var dto = GetBaseItemDtoInternal(item, options, user, owner, null);
            if (item is LiveTvChannel tvChannel)
            {
                LivetvManager.AddChannelInfo(new[] { (dto, tvChannel) }, options, user);
            }
            else if (item is LiveTvProgram)
            {
                LivetvManager.AddInfoToProgramDto(new[] { (item, dto) }, options.Fields, user).GetAwaiter().GetResult();
            }

            if (options.ContainsField(ItemFields.ItemCounts))
            {
                SetItemByNameInfo(dto, user);
            }

            return dto;
        }

        private List<Folder>? GetCollectionFoldersForCanDelete(User? user, DtoOptions options)
        {
            List<Folder>? allCollectionFolders = null;
            if (user is not null && options.ContainsField(ItemFields.CanDelete))
            {
                allCollectionFolders = _libraryManager.GetUserRootFolder().Children.OfType<Folder>().ToList();
            }

            return allCollectionFolders;
        }

        private Dictionary<Guid, ItemCounts>? GetRequestedItemCountsBatch(IReadOnlyList<BaseItem> accessibleItems, User? user, DtoOptions options)
        {
            Dictionary<Guid, ItemCounts>? itemCountsBatch = null;
            if (options.ContainsField(ItemFields.ItemCounts))
            {
                itemCountsBatch = GetItemCountsBatch(accessibleItems, user);
            }

            return itemCountsBatch;
        }

        private Dictionary<Guid, int>? GetRequestedChildCountBatch(IReadOnlyList<BaseItem> accessibleItems, User? user, DtoOptions options)
        {
            Dictionary<Guid, int>? childCountBatch = null;
            if (user is not null && options.ContainsField(ItemFields.ChildCount))
            {
                childCountBatch = GetChildCountBatch(accessibleItems, user);
            }

            return childCountBatch;
        }

        private Dictionary<Guid, (int Played, int Total)>? GetPlayedCountBatch(IReadOnlyList<BaseItem> accessibleItems, User? user, DtoOptions options)
        {
            Dictionary<Guid, (int Played, int Total)>? playedCountBatch = null;
            if (user is not null && options.EnableUserData)
            {
                var folderIds = accessibleItems.OfType<Folder>()
                    .Where(f => f.SupportsUserDataFromChildren && (f.SupportsPlayedStatus || options.ContainsField(ItemFields.RecursiveItemCount)))
                    .Select(f => f.Id).ToList();
                if (folderIds.Count > 0)
                {
                    playedCountBatch = _libraryManager.GetPlayedAndTotalCountBatch(folderIds, user);
                }
            }

            return playedCountBatch;
        }

        private IReadOnlyDictionary<string, MusicArtist[]>? GetArtistsBatch(IReadOnlyList<BaseItem> accessibleItems)
        {
            IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch = null;
            var artistNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in accessibleItems)
            {
                if (item is IHasArtist hasArtist)
                {
                    AddNonBlankArtistNames(hasArtist.Artists, artistNames);
                }

                if (item is IHasAlbumArtist hasAlbumArtist)
                {
                    AddNonBlankArtistNames(hasAlbumArtist.AlbumArtists, artistNames);
                }
            }

            if (artistNames.Count > 0)
            {
                artistsBatch = _libraryManager.GetArtists(artistNames.ToArray());
            }

            return artistsBatch;
        }

        private IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>>? GetPeopleBatch(IReadOnlyList<BaseItem> accessibleItems, DtoOptions options)
        {
            IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>>? peopleBatch = null;
            if (options.ContainsField(ItemFields.People))
            {
                var peopleItemIds = accessibleItems.Where(i => i.SupportsPeople).Select(i => i.Id).ToList();
                if (peopleItemIds.Count > 0)
                {
                    peopleBatch = _libraryManager.GetPeopleByItems(peopleItemIds);
                }
            }

            return peopleBatch;
        }

        private IReadOnlySet<Guid>? GetAlternateVersionItemIds(IReadOnlyList<BaseItem> accessibleItems, DtoOptions options)
        {
            IReadOnlySet<Guid>? alternateVersionItemIds = null;
            if (options.ContainsField(ItemFields.MediaSourceCount))
            {
                var versionItemIds = accessibleItems.OfType<Video>().Select(i => i.Id).ToList();
                if (versionItemIds.Count > 0)
                {
                    alternateVersionItemIds = _libraryManager.GetItemIdsWithAlternateVersions(versionItemIds);
                }
            }

            return alternateVersionItemIds;
        }

        private static void AddNonBlankArtistNames(IReadOnlyList<string> names, HashSet<string> artistNames)
        {
            foreach (var name in names)
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    artistNames.Add(name);
                }
            }
        }

        private BaseItemDto GetBaseItemDtoInternal(
            BaseItem item,
            DtoOptions options,
            User? user = null,
            BaseItem? owner = null,
            UserItemData? userData = null,
            List<Folder>? allCollectionFolders = null,
            Dictionary<Guid, int>? childCountBatch = null,
            Dictionary<Guid, (int Played, int Total)>? playedCountBatch = null,
            IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch = null,
            VersionResumeData? resumeData = null,
            IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>>? peopleBatch = null,
            IReadOnlySet<Guid>? alternateVersionItemIds = null)
        {
            var dto = new BaseItemDto
            {
                ServerId = _appHost.SystemId
            };

            if (item.SourceType == SourceType.Channel)
            {
                dto.SourceType = item.SourceType.ToString();
            }

            if (options.ContainsField(ItemFields.People))
            {
                IReadOnlyList<PersonInfo>? prefetchedPeople = null;
                if (peopleBatch is not null)
                {
                    // The batch omits items with no people, so a miss means "no people",
                    // not "not fetched". Use an empty list to skip the per-item query.
                    prefetchedPeople = peopleBatch.GetValueOrDefault(item.Id) ?? [];
                }

                AttachPeople(dto, item, user, prefetchedPeople);
            }

            if (options.ContainsField(ItemFields.PrimaryImageAspectRatio))
            {
                try
                {
                    AttachPrimaryImageAspectRatio(dto, item);
                }
                catch (Exception ex)
                {
                    // Have to use a catch-all unfortunately because some .net image methods throw plain Exceptions
                    _logger.LogError(ex, "Error generating PrimaryImageAspectRatio for {ItemName}", item.Name);
                }
            }

            if (options.ContainsField(ItemFields.DisplayPreferencesId))
            {
                dto.DisplayPreferencesId = item.DisplayPreferencesId.ToString("N", CultureInfo.InvariantCulture);
            }

            if (user is not null)
            {
                AttachUserSpecificInfo(
                    dto,
                    item,
                    user,
                    options,
                    userData,
                    childCountBatch,
                    playedCountBatch,
                    resumeData);
            }

            if (item is IHasMediaSources
                && options.ContainsField(ItemFields.MediaSources))
            {
                dto.MediaSources = _mediaSourceManager.GetStaticMediaSources(item, true, user).ToArray();

                NormalizeMediaSourceContainers(dto);
            }

            if (options.ContainsField(ItemFields.Studios))
            {
                AttachStudios(dto, item);
            }

            AttachBasicFields(dto, item, owner, options, artistsBatch, user, alternateVersionItemIds);

            if (options.ContainsField(ItemFields.CanDelete))
            {
                dto.CanDelete = user is null
                    ? item.CanDelete()
                    : allCollectionFolders is not null
                        ? item.CanDelete(user, allCollectionFolders)
                        : item.CanDelete(user);
            }

            if (options.ContainsField(ItemFields.CanDownload))
            {
                dto.CanDownload = user is null
                    ? item.CanDownload()
                    : item.CanDownload(user);
            }

            if (options.ContainsField(ItemFields.Etag))
            {
                dto.Etag = item.GetEtag(user);
            }

            var activeRecording = _recordingsManager.GetActiveRecordingInfo(item.Path);
            if (activeRecording is not null)
            {
                dto.Type = BaseItemKind.Recording;
                dto.CanDownload = false;
                dto.RunTimeTicks = null;

                if (!string.IsNullOrEmpty(dto.SeriesName))
                {
                    dto.EpisodeTitle = dto.Name;
                    dto.Name = dto.SeriesName;
                }

                LivetvManager.AddInfoToRecordingDto(item, dto, activeRecording, user);
            }

            if (item is Audio audio)
            {
                dto.HasLyrics = audio.GetMediaStreams().Any(s => s.Type == MediaStreamType.Lyric);
            }

            return dto;
        }

        private static void NormalizeMediaSourceContainers(BaseItemDto dto)
        {
            foreach (var mediaSource in dto.MediaSources)
            {
                var container = mediaSource.Container;
                if (string.IsNullOrEmpty(container))
                {
                    continue;
                }

                var containers = container.Split(',');
                if (containers.Length < 2)
                {
                    continue;
                }

                var path = mediaSource.Path;
                string? fileExtensionContainer = null;

                if (!string.IsNullOrEmpty(path))
                {
                    path = Path.GetExtension(path);
                    if (!string.IsNullOrEmpty(path))
                    {
                        path = Path.GetExtension(path);
                        if (!string.IsNullOrEmpty(path))
                        {
                            path = path.TrimStart('.');
                        }

                        if (!string.IsNullOrEmpty(path) && containers.Contains(path, StringComparison.OrdinalIgnoreCase))
                        {
                            fileExtensionContainer = path;
                        }
                    }
                }

                mediaSource.Container = fileExtensionContainer ?? containers[0];
            }
        }

        /// <inheritdoc />
        /// TODO refactor this to use the new SetItemByNameInfo.
        /// Some callers already have the counts extracted so no reason to retrieve them again.
        public BaseItemDto GetItemByNameDto(BaseItem item, DtoOptions options, List<BaseItem>? taggedItems, User? user = null)
        {
            var dto = GetBaseItemDtoInternal(item, options, user);

            if (options.ContainsField(ItemFields.ItemCounts)
                && taggedItems is not null
                && taggedItems.Count != 0)
            {
                SetItemByNameInfo(item, dto, taggedItems);
            }

            return dto;
        }

        private Dictionary<Guid, ItemCounts> GetItemCountsBatch(IReadOnlyList<BaseItem> items, User? user)
        {
            var result = new Dictionary<Guid, ItemCounts>();

            foreach (var group in items.GroupBy(item => item.GetBaseItemKind()))
            {
                if (!_relatedItemKinds.TryGetValue(group.Key, out var relatedItemKinds))
                {
                    continue;
                }

                var ids = group.Select(item => item.Id).ToArray();
                foreach (var (id, counts) in _libraryManager.GetItemCountsForNameItems(group.Key, ids, relatedItemKinds, user))
                {
                    result[id] = counts;
                }
            }

            return result;
        }

        private void SetItemByNameInfo(BaseItemDto dto, User? user, IReadOnlyDictionary<Guid, ItemCounts>? prefetchedCounts = null)
        {
            if (!_relatedItemKinds.TryGetValue(dto.Type, out var relatedItemKinds))
            {
                return;
            }

            var counts = prefetchedCounts?.GetValueOrDefault(dto.Id)
                ?? _libraryManager.GetItemCountsForNameItem(dto.Type, dto.Id, relatedItemKinds, user);

            dto.AlbumCount = counts.AlbumCount;
            dto.ArtistCount = counts.ArtistCount;
            dto.EpisodeCount = counts.EpisodeCount;
            dto.MovieCount = counts.MovieCount;
            dto.MusicVideoCount = counts.MusicVideoCount;
            dto.ProgramCount = counts.ProgramCount;
            dto.SeriesCount = counts.SeriesCount;
            dto.SongCount = counts.SongCount;
            dto.TrailerCount = counts.TrailerCount;
            dto.ChildCount = counts.TotalItemCount();
        }

        private static void SetItemByNameInfo(BaseItem item, BaseItemDto dto, IReadOnlyList<BaseItem> taggedItems)
        {
            if (item is MusicArtist)
            {
                dto.AlbumCount = taggedItems.Count(i => i is MusicAlbum);
                dto.MusicVideoCount = taggedItems.Count(i => i is MusicVideo);
                dto.SongCount = taggedItems.Count(i => i is Audio);
            }
            else if (item is MusicGenre)
            {
                dto.ArtistCount = taggedItems.Count(i => i is MusicArtist);
                dto.AlbumCount = taggedItems.Count(i => i is MusicAlbum);
                dto.MusicVideoCount = taggedItems.Count(i => i is MusicVideo);
                dto.SongCount = taggedItems.Count(i => i is Audio);
            }
            else
            {
                // This populates them all and covers Genre, Person, Studio, Year

                dto.ArtistCount = taggedItems.Count(i => i is MusicArtist);
                dto.AlbumCount = taggedItems.Count(i => i is MusicAlbum);
                dto.EpisodeCount = taggedItems.Count(i => i is Episode);
                dto.MovieCount = taggedItems.Count(i => i is Movie);
                dto.TrailerCount = taggedItems.Count(i => i is Trailer);
                dto.MusicVideoCount = taggedItems.Count(i => i is MusicVideo);
                dto.SeriesCount = taggedItems.Count(i => i is Series);
                dto.ProgramCount = taggedItems.Count(i => i is LiveTvProgram);
                dto.SongCount = taggedItems.Count(i => i is Audio);
            }

            dto.ChildCount = taggedItems.Count;
        }

        /// <summary>
        /// Attaches the user specific info.
        /// </summary>
        private void AttachUserSpecificInfo(
            BaseItemDto dto,
            BaseItem item,
            User user,
            DtoOptions options,
            UserItemData? userData = null,
            Dictionary<Guid, int>? childCountBatch = null,
            Dictionary<Guid, (int Played, int Total)>? playedCountBatch = null,
            VersionResumeData? resumeData = null)
        {
            var userDataContext = new UserDataContext(dto, item, user, options);
            if (item.IsFolder)
            {
                var folder = (Folder)item;

                AttachFolderUserData(userDataContext, userData, playedCountBatch);

                AttachFolderChildCount(userDataContext, folder, childCountBatch);

                if (options.ContainsField(ItemFields.CumulativeRunTimeTicks))
                {
                    dto.CumulativeRunTimeTicks = item.RunTimeTicks;
                }

                if (options.ContainsField(ItemFields.DateLastMediaAdded))
                {
                    dto.DateLastMediaAdded = folder.DateLastMediaAdded;
                }
            }
            else
            {
                AttachItemUserData(userDataContext, userData, resumeData);
            }

            if (options.ContainsField(ItemFields.PlayAccess))
            {
                dto.PlayAccess = item.GetPlayAccess(user);
            }
        }

        private void AttachFolderUserData(UserDataContext context, UserItemData? userData, Dictionary<Guid, (int Played, int Total)>? playedCountBatch)
        {
            if (context.Options.EnableUserData)
            {
                if (userData is not null)
                {
                    // Use pre-fetched user data
                    context.Dto.UserData = GetUserItemDataDto(userData, context.Item.Id);
                    (int Played, int Total)? precomputed = playedCountBatch is not null
                        && playedCountBatch.TryGetValue(context.Item.Id, out var counts) ? counts : null;
                    context.Item.FillUserDataDtoValues(context.Dto.UserData, userData, context.Dto, context.User, context.Options, precomputed);
                }
                else
                {
                    // Fall back to individual fetch
                    context.Dto.UserData = _userDataRepository.GetUserDataDto(context.Item, context.Dto, context.User, context.Options);
                }
            }
        }

        private void AttachFolderChildCount(UserDataContext context, Folder folder, Dictionary<Guid, int>? childCountBatch)
        {
            if (!context.Dto.ChildCount.HasValue && context.Item.SourceType == SourceType.Library)
            {
                AttachAssumedChildCount(context.Dto, context.Item, folder);

                if (context.Options.ContainsField(ItemFields.ChildCount))
                {
                    context.Dto.ChildCount ??= GetChildCount(folder, context.User, childCountBatch);
                }
            }
        }

        private static bool IsChildCountAssumedType(BaseItem item)
        {
            return item is MusicAlbum || item is Season || item is Playlist;
        }

        private void AttachItemUserData(UserDataContext context, UserItemData? userData, VersionResumeData? resumeData)
        {
            if (context.Options.EnableUserData)
            {
                if (userData is not null)
                {
                    // Use pre-fetched user data
                    context.Dto.UserData = GetUserItemDataDto(userData, context.Item.Id);
                    context.Item.FillUserDataDtoValues(context.Dto.UserData, userData, context.Dto, context.User, context.Options);

                    // For items with alternate versions, the most recently played version drives resume.
                    resumeData?.ApplyTo(context.Dto.UserData);
                }
                else
                {
                    // Fall back to individual fetch
                    context.Dto.UserData = _userDataRepository.GetUserDataDto(context.Item, context.User);
                }
            }
        }

        private static void AttachAssumedChildCount(BaseItemDto dto, BaseItem item, Folder folder)
        {
            // For these types we can try to optimize and assume these values will be equal
            if (IsChildCountAssumedType(item))
            {
                if (dto.RecursiveItemCount > 0)
                {
                    dto.ChildCount = dto.RecursiveItemCount;
                }

                var folderChildCount = folder.LinkedChildren.Length;
                // The default is an empty array, so we can't reliably use the count when it's empty
                if (folderChildCount > 0)
                {
                    dto.ChildCount ??= folderChildCount;
                }
            }
        }

        private static UserItemDataDto GetUserItemDataDto(UserItemData data, Guid itemId)
        {
            ArgumentNullException.ThrowIfNull(data);

            return new UserItemDataDto
            {
                IsFavorite = data.IsFavorite,
                Likes = data.Likes,
                PlaybackPositionTicks = data.PlaybackPositionTicks,
                PlayCount = data.PlayCount,
                Rating = data.Rating,
                Played = data.Played,
                LastPlayedDate = data.LastPlayedDate,
                ItemId = itemId,
                Key = data.Key
            };
        }

        private Dictionary<Guid, int>? GetChildCountBatch(IReadOnlyList<BaseItem> items, User user)
        {
            Dictionary<Guid, IReadOnlyList<Guid>>? sources = null;
            foreach (var folder in items.OfType<Folder>())
            {
                var sourceIds = GetChildCountSourceIds(folder, user);
                if (sourceIds.Count > 0)
                {
                    (sources ??= new Dictionary<Guid, IReadOnlyList<Guid>>())[folder.Id] = sourceIds;
                }
            }

            if (sources is null)
            {
                return null;
            }

            var counts = _libraryManager.GetChildCountBatch(
                sources.Values.SelectMany(ids => ids).Distinct().ToList(),
                user);

            var result = new Dictionary<Guid, int>(sources.Count);
            foreach (var (folderId, sourceIds) in sources)
            {
                var total = 0;
                foreach (var sourceId in sourceIds)
                {
                    total += counts.GetValueOrDefault(sourceId);
                }

                result[folderId] = total;
            }

            return result;
        }

        private IReadOnlyList<Guid> GetChildCountSourceIds(Folder folder, User user)
        {
            if (folder is CollectionFolder collectionFolder)
            {
                return collectionFolder.PhysicalFolderIds;
            }

            if (folder is not UserView view)
            {
                return [folder.Id];
            }

            // Only a view that stands for a library proxies it. The sub-views a movie or show view
            // is built from hang off the same library but hold a query, not the library's children.
            if (!UserView.EnableOriginalFolder(view.ViewType)
                && view.ViewType is not (CollectionType.movies or CollectionType.tvshows))
            {
                return [];
            }

            // A view over a single library proxies that library, whatever the view type.
            var parentId = view.DisplayParentId.IsEmpty() ? view.ParentId : view.DisplayParentId;
            if (!parentId.IsEmpty()
                && !parentId.Equals(view.Id)
                && _libraryManager.GetItemById(parentId) is Folder parent
                && parent is not UserView)
            {
                return GetChildCountSourceIds(parent, user);
            }

            // A grouped view has no single parent: it stands for every library the user grouped
            // into it, the same set UserViewManager builds the view from.
            if (view.ViewType is CollectionType.movies or CollectionType.tvshows)
            {
                return _libraryManager.GetUserRootFolder()
                    .GetChildren(user, true)
                    .OfType<CollectionFolder>()
                    .Where(f => user.IsFolderGrouped(f.Id)
                        && (f.CollectionType == view.ViewType || f.CollectionType is null))
                    .SelectMany(f => f.PhysicalFolderIds)
                    .Distinct()
                    .ToList();
            }

            return [];
        }

        private int GetChildCount(Folder folder, User user, Dictionary<Guid, int>? childCountBatch)
        {
            // Use pre-fetched batch data if available
            if (childCountBatch is not null && childCountBatch.TryGetValue(folder.Id, out var count))
            {
                return count;
            }

            // No batch covered this folder.
            var single = GetChildCountBatch([folder], user);
            return single is not null && single.TryGetValue(folder.Id, out var singleCount)
                ? singleCount
                : folder.GetChildCount(user);
        }

        private string[] GetImageTags(BaseItem item, List<ItemImageInfo> images)
        {
            return images
                .Select(p => GetImageCacheTag(item, p))
                .Where(i => i is not null)
                .ToArray()!; // null values got filtered out
        }

        private string? GetImageCacheTag(BaseItem item, ItemImageInfo image)
        {
            try
            {
                return _imageProcessor.GetImageCacheTag(item, image);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting {ImageType} image info for {Path}", image.Type, image.Path);
                return null;
            }
        }

        /// <summary>
        /// Attaches People DTO's to a DTOBaseItem.
        /// </summary>
        /// <param name="dto">The dto.</param>
        /// <param name="item">The item.</param>
        /// <param name="user">The requesting user.</param>
        /// <param name="prefetchedPeople">People fetched in batch by the caller; when null the people are queried per item.</param>
        private void AttachPeople(BaseItemDto dto, BaseItem item, User? user = null, IReadOnlyList<PersonInfo>? prefetchedPeople = null)
        {
            // When rendering a page of items the caller batch-fetches people for every item up
            // front and passes them in, avoiding one GetPeople query per item. Fall back to the
            // per-item query for the single item path where no batch is available.
            var source = prefetchedPeople ?? _libraryManager.GetPeople(item);

            // Ordering by person type to ensure actors and artists are at the front.
            // This is taking advantage of the fact that they both begin with A
            // This should be improved in the future
            var people = source.OrderBy(i => i.SortOrder ?? int.MaxValue)
                .ThenBy(i =>
                {
                    if (i.IsType(PersonKind.Actor))
                    {
                        return 0;
                    }

                    if (i.IsType(PersonKind.GuestStar))
                    {
                        return 1;
                    }

                    if (i.IsType(PersonKind.Director))
                    {
                        return 2;
                    }

                    if (i.IsType(PersonKind.Writer))
                    {
                        return 3;
                    }

                    if (i.IsType(PersonKind.Producer))
                    {
                        return 4;
                    }

                    if (i.IsType(PersonKind.Composer))
                    {
                        return 4;
                    }

                    return 10;
                })
                .ToList();

            var list = new List<BaseItemPerson>();

            Dictionary<string, Person> dictionary = people.Select(p => p.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(c =>
                {
                    try
                    {
                        return _libraryManager.GetPerson(c);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error getting person {Name}", c);
                        return null;
                    }
                }).Where(i => i is not null)
                .Where(i => user is null || i!.IsVisible(user))
                .DistinctBy(x => x!.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(i => i!.Name, StringComparer.OrdinalIgnoreCase)!; // null values got filtered out

            for (var i = 0; i < people.Count; i++)
            {
                var person = people[i];

                var baseItemPerson = new BaseItemPerson
                {
                    Name = person.Name,
                    Role = person.Role,
                    Type = person.Type
                };

                if (dictionary.TryGetValue(person.Name, out Person? entity))
                {
                    baseItemPerson.PrimaryImageTag = GetTagAndFillBlurhash(dto, entity, ImageType.Primary);
                    baseItemPerson.Id = entity.Id;
                    if (dto.ImageBlurHashes is not null)
                    {
                        // Only add BlurHash for the person's image.
                        baseItemPerson.ImageBlurHashes = [];
                        foreach (var (imageType, blurHash) in dto.ImageBlurHashes)
                        {
                            if (blurHash is not null)
                            {
                                baseItemPerson.ImageBlurHashes[imageType] = [];
                                foreach (var (imageId, blurHashValue) in blurHash)
                                {
                                    if (string.Equals(baseItemPerson.PrimaryImageTag, imageId, StringComparison.OrdinalIgnoreCase))
                                    {
                                        baseItemPerson.ImageBlurHashes[imageType][imageId] = blurHashValue;
                                    }
                                }
                            }
                        }
                    }

                    list.Add(baseItemPerson);
                }
            }

            dto.People = list.ToArray();
        }

        /// <summary>
        /// Attaches the studios.
        /// </summary>
        /// <param name="dto">The dto.</param>
        /// <param name="item">The item.</param>
        private void AttachStudios(BaseItemDto dto, BaseItem item)
        {
            dto.Studios = item.Studios
                .Where(i => !string.IsNullOrEmpty(i))
                .Select(i => new NameGuidPair
                {
                    Name = i,
                    Id = _libraryManager.GetStudioId(i)
                })
                .ToArray();
        }

        private void AttachGenreItems(BaseItemDto dto, BaseItem item)
        {
            dto.GenreItems = item.Genres
                .Where(i => !string.IsNullOrEmpty(i))
                .Select(i => new NameGuidPair
                {
                    Name = i,
                    Id = GetGenreId(i, item)
                })
                .ToArray();
        }

        private Guid GetGenreId(string name, BaseItem owner)
        {
            if (owner is IHasMusicGenres)
            {
                return _libraryManager.GetMusicGenreId(name);
            }

            return _libraryManager.GetGenreId(name);
        }

        private string? GetTagAndFillBlurhash(BaseItemDto dto, BaseItem item, ImageType imageType, int imageIndex = 0)
        {
            var image = item.GetImageInfo(imageType, imageIndex);
            if (image is not null)
            {
                return GetTagAndFillBlurhash(dto, item, image);
            }

            return null;
        }

        private string? GetTagAndFillBlurhash(BaseItemDto dto, BaseItem item, ItemImageInfo image)
        {
            var tag = GetImageCacheTag(item, image);
            if (tag is null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(image.BlurHash))
            {
                dto.ImageBlurHashes ??= [];

                if (!dto.ImageBlurHashes.TryGetValue(image.Type, out var value))
                {
                    value = [];
                    dto.ImageBlurHashes[image.Type] = value;
                }

                value[tag] = image.BlurHash;
            }

            return tag;
        }

        private string[] GetTagsAndFillBlurhashes(BaseItemDto dto, BaseItem item, ImageType imageType, int limit)
        {
            return GetTagsAndFillBlurhashes(dto, item, imageType, item.GetImages(imageType).Take(limit).ToList());
        }

        private string[] GetTagsAndFillBlurhashes(BaseItemDto dto, BaseItem item, ImageType imageType, List<ItemImageInfo> images)
        {
            var tags = GetImageTags(item, images);
            var hashes = new Dictionary<string, string>();
            for (int i = 0; i < images.Count; i++)
            {
                var img = images[i];
                if (!string.IsNullOrEmpty(img.BlurHash))
                {
                    var tag = tags[i];
                    hashes[tag] = img.BlurHash;
                }
            }

            if (hashes.Count > 0)
            {
                dto.ImageBlurHashes ??= [];

                dto.ImageBlurHashes[imageType] = hashes;
            }

            return tags;
        }

        private BaseItem? GetImageDisplayParent(BaseItem currentItem, BaseItem originalItem, IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch)
        {
            if (currentItem is MusicAlbum musicAlbum)
            {
                var artist = GetBatchedAlbumArtist(musicAlbum, artistsBatch) ?? musicAlbum.GetMusicArtist(new DtoOptions(false));
                if (artist is not null)
                {
                    return artist;
                }
            }

            var parent = currentItem.DisplayParent ?? currentItem.GetOwner() ?? currentItem.GetParent();

            if (parent is null && originalItem is not UserRootFolder && originalItem is not UserView && originalItem is not AggregateFolder && originalItem is not ICollectionFolder && originalItem is not Channel)
            {
                parent = _libraryManager.GetCollectionFolders(originalItem).FirstOrDefault();
            }

            return parent;
        }

        private static MusicArtist? GetBatchedAlbumArtist(MusicAlbum album, IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch)
        {
            if (artistsBatch is null)
            {
                return null;
            }

            var name = album.AlbumArtists.Count > 0 ? album.AlbumArtists[0] : null;
            return !string.IsNullOrEmpty(name) && artistsBatch.TryGetValue(name, out var artists) && artists.Length > 0
                ? artists[0]
                : null;
        }

        private void AddInheritedImages(BaseItemDto dto, BaseItem item, DtoOptions options, BaseItem? owner, IReadOnlyDictionary<string, MusicArtist[]>? artistsBatch)
        {
            AddPlaylistsViewParentPrimaryImage(dto, item, options);

            if (!item.SupportsInheritedParentImages)
            {
                return;
            }

            var logoLimit = options.GetImageLimit(ImageType.Logo);
            var artLimit = options.GetImageLimit(ImageType.Art);
            var thumbLimit = options.GetImageLimit(ImageType.Thumb);
            var backdropLimit = options.GetImageLimit(ImageType.Backdrop);

            // For now. Emby apps are not using this
            artLimit = 0;

            if (HasNoInheritedImageLimit(logoLimit, artLimit, thumbLimit, backdropLimit))
            {
                return;
            }

            BaseItem? parent = null;
            var isFirst = true;

            var imageTags = dto.ImageTags;

            while (NeedsParentLogoArtOrThumb(imageTags, logoLimit, artLimit, thumbLimit)
                || parent is Series)
            {
                parent ??= isFirst ? GetImageDisplayParent(item, item, artistsBatch) ?? owner : parent;
                if (parent is null)
                {
                    break;
                }

                var allImages = parent.ImageInfos;

                if (NeedsParentLogo(imageTags, logoLimit, dto))
                {
                    var image = allImages.FirstOrDefault(i => i.Type == ImageType.Logo);

                    if (image is not null)
                    {
                        dto.ParentLogoItemId = parent.Id;
                        dto.ParentLogoImageTag = GetTagAndFillBlurhash(dto, parent, image);
                    }
                }

                if (NeedsParentArt(imageTags, artLimit, dto))
                {
                    var image = allImages.FirstOrDefault(i => i.Type == ImageType.Art);

                    if (image is not null)
                    {
                        dto.ParentArtItemId = parent.Id;
                        dto.ParentArtImageTag = GetTagAndFillBlurhash(dto, parent, image);
                    }
                }

                if (NeedsParentThumb(imageTags, thumbLimit, dto, parent))
                {
                    var image = allImages.FirstOrDefault(i => i.Type == ImageType.Thumb);

                    if (image is not null)
                    {
                        dto.ParentThumbItemId = parent.Id;
                        dto.ParentThumbImageTag = GetTagAndFillBlurhash(dto, parent, image);
                    }
                }

                AddParentBackdropImages(dto, parent, allImages, backdropLimit);

                isFirst = false;

                if (!parent.SupportsInheritedParentImages)
                {
                    break;
                }

                parent = GetImageDisplayParent(parent, item, artistsBatch);
            }
        }

        private static bool HasNoInheritedImageLimit(int logoLimit, int artLimit, int thumbLimit, int backdropLimit)
        {
            return logoLimit == 0 && artLimit == 0 && thumbLimit == 0 && backdropLimit == 0;
        }

        private static bool NeedsParentLogoArtOrThumb(Dictionary<ImageType, string>? imageTags, int logoLimit, int artLimit, int thumbLimit)
        {
            return NeedsParentLogoOrArt(imageTags, logoLimit, artLimit)
                || (!(imageTags is not null && imageTags.ContainsKey(ImageType.Thumb)) && thumbLimit > 0);
        }

        private static bool NeedsParentLogoOrArt(Dictionary<ImageType, string>? imageTags, int logoLimit, int artLimit)
        {
            return (!(imageTags is not null && imageTags.ContainsKey(ImageType.Logo)) && logoLimit > 0)
                || (!(imageTags is not null && imageTags.ContainsKey(ImageType.Art)) && artLimit > 0);
        }

        private static bool NeedsParentLogo(Dictionary<ImageType, string>? imageTags, int logoLimit, BaseItemDto dto)
        {
            return logoLimit > 0 && !(imageTags is not null && imageTags.ContainsKey(ImageType.Logo)) && dto.ParentLogoItemId is null;
        }

        private static bool NeedsParentArt(Dictionary<ImageType, string>? imageTags, int artLimit, BaseItemDto dto)
        {
            return artLimit > 0 && !(imageTags is not null && imageTags.ContainsKey(ImageType.Art)) && dto.ParentArtItemId is null;
        }

        private static bool NeedsParentThumb(Dictionary<ImageType, string>? imageTags, int thumbLimit, BaseItemDto dto, BaseItem parent)
        {
            return thumbLimit > 0 && !(imageTags is not null && imageTags.ContainsKey(ImageType.Thumb)) && (dto.ParentThumbItemId is null || parent is Series) && parent is not ICollectionFolder && parent is not UserView;
        }

        private void AddParentBackdropImages(BaseItemDto dto, BaseItem parent, ItemImageInfo[] allImages, int backdropLimit)
        {
            if (backdropLimit > 0 && !((dto.BackdropImageTags is not null && dto.BackdropImageTags.Length > 0) || (dto.ParentBackdropImageTags is not null && dto.ParentBackdropImageTags.Length > 0)))
            {
                var images = allImages.Where(i => i.Type == ImageType.Backdrop).Take(backdropLimit).ToList();

                if (images.Count > 0)
                {
                    dto.ParentBackdropItemId = parent.Id;
                    dto.ParentBackdropImageTags = GetTagsAndFillBlurhashes(dto, parent, ImageType.Backdrop, images);
                }
            }
        }

        private void AddPlaylistsViewParentPrimaryImage(BaseItemDto dto, BaseItem item, DtoOptions options)
        {
            if (item is UserView { ViewType: CollectionType.playlists } playlistsView
                && options.GetImageLimit(ImageType.Primary) > 0
                && !playlistsView.DisplayParentId.IsEmpty())
            {
                var displayParent = _libraryManager.GetItemById(playlistsView.DisplayParentId);
                var displayParentPrimaryImage = displayParent?.GetImageInfo(ImageType.Primary, 0);

                if (displayParentPrimaryImage is not null)
                {
                    dto.ImageTags?.Remove(ImageType.Primary);
                    dto.ParentPrimaryImageItemId = displayParent!.Id;
                    dto.ParentPrimaryImageTag = GetTagAndFillBlurhash(dto, displayParent, displayParentPrimaryImage);
                }
            }
        }

        private string GetMappedPath(BaseItem item, BaseItem? ownerItem)
        {
            var path = item.Path;

            if (item.IsFileProtocol)
            {
                path = _libraryManager.GetPathAfterNetworkSubstitution(path, ownerItem ?? item);
            }

            return path;
        }

        /// <summary>
        /// Attaches the primary image aspect ratio.
        /// </summary>
        /// <param name="dto">The dto.</param>
        /// <param name="item">The item.</param>
        public void AttachPrimaryImageAspectRatio(IItemDto dto, BaseItem item)
        {
            dto.PrimaryImageAspectRatio = GetPrimaryImageAspectRatio(item);
        }

        public double? GetPrimaryImageAspectRatio(BaseItem item)
        {
            var imageInfo = item.GetImageInfo(ImageType.Primary, 0);

            if (imageInfo is null)
            {
                return null;
            }

            if (!imageInfo.IsLocalFile)
            {
                return item.GetDefaultPrimaryImageAspectRatio();
            }

            try
            {
                var size = _imageProcessor.GetImageDimensions(item, imageInfo);
                var width = size.Width;
                var height = size.Height;
                if (width > 0 && height > 0)
                {
                    return (double)width / height;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to determine primary image aspect ratio for {ImagePath}", imageInfo.Path);
            }

            return item.GetDefaultPrimaryImageAspectRatio();
        }

        private readonly record struct UserDataContext(BaseItemDto Dto, BaseItem Item, User User, DtoOptions Options);
    }
}
