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

            if (IsLockedMismatch(item, query))
            {
                return false;
            }

            if (IsOverviewPresenceMismatch(item, query))
            {
                return false;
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

            if (IsOutsideItemIds(item, query))
            {
                return false;
            }

            // Apply tag filter
            if (IsOutsideTags(item, query))
            {
                return false;
            }

            if (IsBelowMinCommunityRating(item, query))
            {
                return false;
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

        private static bool IsOverviewPresenceMismatch(BaseItem item, InternalItemsQuery query)
        {
            if (query.HasOverview.HasValue)
            {
                var filterValue = query.HasOverview.Value;

                var hasValue = !string.IsNullOrEmpty(item.Overview);

                if (hasValue != filterValue)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsLockedMismatch(BaseItem item, InternalItemsQuery query)
        {
            if (query.IsLocked.HasValue)
            {
                var val = query.IsLocked.Value;
                if (item.IsLocked != val)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsOutsideItemIds(BaseItem item, InternalItemsQuery query)
        {
            if (query.ItemIds.Length > 0)
            {
                if (!query.ItemIds.Contains(item.Id))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsOutsideTags(BaseItem item, InternalItemsQuery query)
        {
            var tags = query.Tags;
            if (tags.Length > 0)
            {
                if (!tags.Any(v => item.Tags.Contains(v, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsBelowMinCommunityRating(BaseItem item, InternalItemsQuery query)
        {
            if (query.MinCommunityRating.HasValue)
            {
                var val = query.MinCommunityRating.Value;

                if (!(item.CommunityRating.HasValue && item.CommunityRating >= val))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
