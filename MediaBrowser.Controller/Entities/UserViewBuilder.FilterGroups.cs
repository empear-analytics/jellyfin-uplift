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
            if (!query.HasParentalRating.HasValue)
            {
                return false;
            }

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
            else if (IsRatingPresent(rating))
            {
                return true;
            }

            return false;
        }

        private static bool IsRatingPresent(string rating)
        {
            if (!string.IsNullOrEmpty(rating))
            {
                return true;
            }

            return false;
        }

        private static bool IsOutsideGenreStudioImageOrYear(BaseItem item, InternalItemsQuery query, ILibraryManager libraryManager)
        {
            // Apply genre filter
            if (IsOutsideGenres(item, query))
            {
                return true;
            }

            if (IsOutsideImageTypes(item, query))
            {
                return true;
            }

            // Apply studio filter
            if (IsOutsideStudioIds(item, query, libraryManager))
            {
                return true;
            }

            // Apply genre filter
            if (IsOutsideGenreIds(item, query, libraryManager))
            {
                return true;
            }

            // Apply year filter
            if (IsOutsideYears(item, query))
            {
                return true;
            }

            return false;
        }

        private static bool IsOutsideRatingIdOrTagFilters(BaseItem item, InternalItemsQuery query)
        {
            // Apply official rating filter
            if (IsOutsideOfficialRatings(item, query))
            {
                return true;
            }

            if (IsOutsideItemIds(item, query))
            {
                return true;
            }

            // Apply tag filter
            if (IsOutsideTags(item, query))
            {
                return true;
            }

            if (IsBelowMinCommunityRating(item, query))
            {
                return true;
            }

            return false;
        }
    }
}
