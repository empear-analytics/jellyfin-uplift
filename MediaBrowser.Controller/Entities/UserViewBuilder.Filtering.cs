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
            if (IsOutsideNameOrTypeFilters(item, query))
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

            if (IsUserDataMismatch(item, user, query, userDataManager))
            {
                return false;
            }

            // IsPlayed is answered by the collection Filter() overload for folders and leaves alike.

            if (IsLockedOrProviderIdMismatch(item, query))
            {
                return false;
            }

            if (IsParentalRatingMismatch(item, query))
            {
                return false;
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

        private static bool IsOutsideNameOrTypeFilters(BaseItem item, InternalItemsQuery query)
        {
            if (DoesNotStartWithName(item, query))
            {
                return true;
            }

            if (IsBeforeNameStartsWithOrGreater(item, query))
            {
                return true;
            }

            if (IsNotAfterNameLessThan(item, query))
            {
                return true;
            }

            if (IsOutsideMediaTypes(item, query))
            {
                return true;
            }

            if (IsOutsideIncludeItemTypes(item, query))
            {
                return true;
            }

            if (IsInExcludeItemTypes(item, query))
            {
                return true;
            }

            return false;
        }

        private static bool IsLockedOrProviderIdMismatch(BaseItem item, InternalItemsQuery query)
        {
            if (IsLockedMismatch(item, query))
            {
                return true;
            }

            if (IsOverviewPresenceMismatch(item, query))
            {
                return true;
            }

            if (IsProviderIdPresenceMismatch(item, query.HasImdbId, MetadataProvider.Imdb))
            {
                return true;
            }

            if (IsProviderIdPresenceMismatch(item, query.HasTmdbId, MetadataProvider.Tmdb))
            {
                return true;
            }

            if (IsProviderIdPresenceMismatch(item, query.HasTvdbId, MetadataProvider.Tvdb))
            {
                return true;
            }

            return false;
        }

        private static bool IsParentalRatingMismatch(BaseItem item, InternalItemsQuery query)
        {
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
                        return true;
                    }
                }
                else
                {
                    if (!string.IsNullOrEmpty(rating))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsUserDataMismatch(BaseItem item, User user, InternalItemsQuery query, IUserDataManager userDataManager)
        {
            UserItemData userData = null;

            if (query.IsLiked.HasValue)
            {
                userData = userDataManager.GetUserData(user, item);
                if (!userData.Likes.HasValue || userData.Likes != query.IsLiked.Value)
                {
                    return true;
                }
            }

            if (query.IsFavoriteOrLiked.HasValue)
            {
                userData ??= userDataManager.GetUserData(user, item);
                var isFavoriteOrLiked = userData.IsFavorite || (userData.Likes ?? false);

                if (isFavoriteOrLiked != query.IsFavoriteOrLiked.Value)
                {
                    return true;
                }
            }

            if (query.IsFavorite.HasValue)
            {
                userData ??= userDataManager.GetUserData(user, item);
                if (userData.IsFavorite != query.IsFavorite.Value)
                {
                    return true;
                }
            }

            if (query.IsResumable.HasValue)
            {
                userData ??= userDataManager.GetUserData(user, item);
                var isResumable = userData.PlaybackPositionTicks > 0;

                if (isResumable != query.IsResumable.Value)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
