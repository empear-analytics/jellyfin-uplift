#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MetadataProvider = MediaBrowser.Model.Entities.MetadataProvider;

namespace MediaBrowser.Controller.Entities
{
    public partial class UserViewBuilder
    {
        private static bool IsLeafPlayed(BaseItem item, User user, IUserDataManager userDataManager, IReadOnlyDictionary<Guid, VersionResumeData> resumeData)
        {
            var played = userDataManager.GetUserData(user, item)?.Played ?? false;
            if (IsPlayedByVersionResumeData(played, resumeData, item, out var versionData))
            {
                played = versionData.UserData.Played;
            }

            return played;
        }

        private static bool IsPlayedByVersionResumeData(bool played, IReadOnlyDictionary<Guid, VersionResumeData> resumeData, BaseItem item, out VersionResumeData versionData)
        {
            versionData = default;
            return !played && resumeData is not null && resumeData.TryGetValue(item.Id, out versionData);
        }

        private static bool Filter(
            BaseItem item,
            User user,
            InternalItemsQuery query,
            IUserDataManager userDataManager,
            ILibraryManager libraryManager)
        {
            if (DoesNotStartWithName(item, query))
            {
                return false;
            }

            if (IsBeforeNameStartsWithOrGreater(item, query))
            {
                return false;
            }

            if (IsNotAfterNameLessThan(item, query))
            {
                return false;
            }

            if (IsOutsideMediaTypes(item, query))
            {
                return false;
            }

            if (IsOutsideIncludeItemTypes(item, query))
            {
                return false;
            }

            if (IsInExcludeItemTypes(item, query))
            {
                return false;
            }

            if (query.IsVirtualItem.HasValue && item.IsVirtualItem != query.IsVirtualItem.Value)
            {
                return false;
            }

            if (query.IsFolder.HasValue && query.IsFolder.Value != item.IsFolder)
            {
                return false;
            }

            UserItemData userData = null;

            if (query.IsLiked.HasValue)
            {
                userData = userDataManager.GetUserData(user, item);
                if (!userData.Likes.HasValue || userData.Likes != query.IsLiked.Value)
                {
                    return false;
                }
            }

            if (query.IsFavoriteOrLiked.HasValue)
            {
                userData ??= userDataManager.GetUserData(user, item);
                var isFavoriteOrLiked = userData.IsFavorite || (userData.Likes ?? false);

                if (isFavoriteOrLiked != query.IsFavoriteOrLiked.Value)
                {
                    return false;
                }
            }

            if (query.IsFavorite.HasValue)
            {
                userData ??= userDataManager.GetUserData(user, item);
                if (userData.IsFavorite != query.IsFavorite.Value)
                {
                    return false;
                }
            }

            if (query.IsResumable.HasValue)
            {
                userData ??= userDataManager.GetUserData(user, item);
                var isResumable = userData.PlaybackPositionTicks > 0;

                if (isResumable != query.IsResumable.Value)
                {
                    return false;
                }
            }

            // IsPlayed is answered by the collection Filter() overload for folders and leaves alike.

            if (query.IsLocked.HasValue)
            {
                var val = query.IsLocked.Value;
                if (item.IsLocked != val)
                {
                    return false;
                }
            }

            if (query.HasOverview.HasValue)
            {
                var filterValue = query.HasOverview.Value;

                var hasValue = !string.IsNullOrEmpty(item.Overview);

                if (hasValue != filterValue)
                {
                    return false;
                }
            }

            if (IsProviderIdPresenceMismatch(item, query.HasImdbId, MetadataProvider.Imdb))
            {
                return false;
            }

            if (IsProviderIdPresenceMismatch(item, query.HasTmdbId, MetadataProvider.Tmdb))
            {
                return false;
            }

            if (IsProviderIdPresenceMismatch(item, query.HasTvdbId, MetadataProvider.Tvdb))
            {
                return false;
            }

            if (query.HasParentalRating.HasValue)
            {
                var val = query.HasParentalRating.Value;

                var rating = item.CustomRating;

                if (string.IsNullOrEmpty(rating))
                {
                    rating = item.OfficialRating;
                }

                if (val)
                {
                    if (string.IsNullOrEmpty(rating))
                    {
                        return false;
                    }
                }
                else
                {
                    if (!string.IsNullOrEmpty(rating))
                    {
                        return false;
                    }
                }
            }

            // Apply genre filter
            if (IsOutsideGenres(item, query))
            {
                return false;
            }

            if (IsOutsideImageTypes(item, query))
            {
                return false;
            }

            // Apply studio filter
            if (IsOutsideStudioIds(item, query, libraryManager))
            {
                return false;
            }

            // Apply genre filter
            if (IsOutsideGenreIds(item, query, libraryManager))
            {
                return false;
            }

            // Apply year filter
            if (IsOutsideYears(item, query))
            {
                return false;
            }

            // Apply official rating filter
            if (IsOutsideOfficialRatings(item, query))
            {
                return false;
            }

            if (query.ItemIds.Length > 0)
            {
                if (!query.ItemIds.Contains(item.Id))
                {
                    return false;
                }
            }

            // Apply tag filter
            var tags = query.Tags;
            if (tags.Length > 0)
            {
                if (!tags.Any(v => item.Tags.Contains(v, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }
            }

            if (query.MinCommunityRating.HasValue)
            {
                var val = query.MinCommunityRating.Value;

                if (!(item.CommunityRating.HasValue && item.CommunityRating >= val))
                {
                    return false;
                }
            }

            if (query.MinCriticRating.HasValue)
            {
                var val = query.MinCriticRating.Value;

                if (!(item.CriticRating.HasValue && item.CriticRating >= val))
                {
                    return false;
                }
            }

            if (query.MinIndexNumber.HasValue)
            {
                var val = query.MinIndexNumber.Value;

                if (!(item.IndexNumber.HasValue && item.IndexNumber.Value >= val))
                {
                    return false;
                }
            }

            if (query.MinPremiereDate.HasValue)
            {
                var val = query.MinPremiereDate.Value;

                if (!(item.PremiereDate.HasValue && item.PremiereDate.Value >= val))
                {
                    return false;
                }
            }

            if (query.MaxPremiereDate.HasValue)
            {
                var val = query.MaxPremiereDate.Value;

                if (!(item.PremiereDate.HasValue && item.PremiereDate.Value <= val))
                {
                    return false;
                }
            }

            if (IsParentIndexNumberMismatch(item, query))
            {
                return false;
            }

            if (query.ExcludeItemIds.Contains(item.Id))
            {
                return false;
            }

            return true;
        }

        private static bool DoesNotStartWithName(BaseItem item, InternalItemsQuery query)
        {
            return !string.IsNullOrEmpty(query.NameStartsWith) && !item.SortName.StartsWith(query.NameStartsWith, StringComparison.InvariantCultureIgnoreCase);
        }

#pragma warning disable CA1309 // Use ordinal string comparison
        private static bool IsBeforeNameStartsWithOrGreater(BaseItem item, InternalItemsQuery query)
        {
            return !string.IsNullOrEmpty(query.NameStartsWithOrGreater) && string.Compare(query.NameStartsWithOrGreater, item.SortName, StringComparison.InvariantCultureIgnoreCase) == 1;
        }

        private static bool IsNotAfterNameLessThan(BaseItem item, InternalItemsQuery query)
        {
            return !string.IsNullOrEmpty(query.NameLessThan) && string.Compare(query.NameLessThan, item.SortName, StringComparison.InvariantCultureIgnoreCase) != 1;
        }
#pragma warning restore CA1309 // Use ordinal string comparison

        private static bool IsOutsideMediaTypes(BaseItem item, InternalItemsQuery query)
        {
            return query.MediaTypes.Length > 0 && !query.MediaTypes.Contains(item.MediaType);
        }

        private static bool IsOutsideIncludeItemTypes(BaseItem item, InternalItemsQuery query)
        {
            return query.IncludeItemTypes.Length > 0 && !query.IncludeItemTypes.Contains(item.GetBaseItemKind());
        }

        private static bool IsInExcludeItemTypes(BaseItem item, InternalItemsQuery query)
        {
            return query.ExcludeItemTypes.Length > 0 && query.ExcludeItemTypes.Contains(item.GetBaseItemKind());
        }

        private static bool IsOutsideGenres(BaseItem item, InternalItemsQuery query)
        {
            return query.Genres.Count > 0 && !query.Genres.Any(v => item.Genres.Contains(v, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsOutsideImageTypes(BaseItem item, InternalItemsQuery query)
        {
            return query.ImageTypes.Length > 0 && !query.ImageTypes.Any(item.HasImage);
        }

        private static bool IsOutsideStudioIds(BaseItem item, InternalItemsQuery query, ILibraryManager libraryManager)
        {
            return query.StudioIds.Length > 0 && !query.StudioIds.Any(id =>
            {
                var studioItem = libraryManager.GetItemById(id);
                return studioItem is not null && item.Studios.Contains(studioItem.Name, StringComparison.OrdinalIgnoreCase);
            });
        }

        private static bool IsOutsideGenreIds(BaseItem item, InternalItemsQuery query, ILibraryManager libraryManager)
        {
            return query.GenreIds.Count > 0 && !query.GenreIds.Any(id =>
            {
                var genreItem = libraryManager.GetItemById(id);
                return genreItem is not null && item.Genres.Contains(genreItem.Name, StringComparison.OrdinalIgnoreCase);
            });
        }

        private static bool IsOutsideOfficialRatings(BaseItem item, InternalItemsQuery query)
        {
            return query.OfficialRatings.Length > 0 && !query.OfficialRatings.Contains(item.OfficialRating ?? string.Empty);
        }

        private static bool IsProviderIdPresenceMismatch(BaseItem item, bool? hasProviderId, MetadataProvider provider)
        {
            if (hasProviderId.HasValue)
            {
                var filterValue = hasProviderId.Value;

                var hasValue = !string.IsNullOrEmpty(item.GetProviderId(provider));

                if (hasValue != filterValue)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsOutsideYears(BaseItem item, InternalItemsQuery query)
        {
            if (query.Years.Length > 0)
            {
                if (item.ProductionYear is null || !query.Years.Contains(item.ProductionYear.Value))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsParentIndexNumberMismatch(BaseItem item, InternalItemsQuery query)
        {
            if (query.ParentIndexNumber.HasValue)
            {
                var filterValue = query.ParentIndexNumber.Value;

                if (item.ParentIndexNumber.HasValue && item.ParentIndexNumber.Value != filterValue)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
