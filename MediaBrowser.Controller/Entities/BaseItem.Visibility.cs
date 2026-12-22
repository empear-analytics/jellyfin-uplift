#nullable disable

#pragma warning disable CS1591, SA1401

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Controller.Entities
{
    public abstract partial class BaseItem
    {
        /// <summary>
        /// Determines if a given user has access to this item.
        /// </summary>
        /// <param name="user">The user.</param>
        /// <param name="skipAllowedTagsCheck">Don't check for allowed tags.</param>
        /// <returns><c>true</c> if [is parental allowed] [the specified user]; otherwise, <c>false</c>.</returns>
        /// <exception cref="ArgumentNullException">If user is null.</exception>
        public bool IsParentalAllowed(User user, bool skipAllowedTagsCheck)
        {
            ArgumentNullException.ThrowIfNull(user);

            if (!IsVisibleViaTags(user, skipAllowedTagsCheck))
            {
                return false;
            }

            var maxAllowedRating = user.MaxParentalRatingScore;
            var maxAllowedSubRating = user.MaxParentalRatingSubScore;
            var rating = CustomRatingForComparison;

            if (string.IsNullOrEmpty(rating))
            {
                rating = OfficialRatingForComparison;
            }

            if (string.IsNullOrEmpty(rating))
            {
                return !GetBlockUnratedValue(user);
            }

            var ratingScore = LocalizationManager.GetRatingScore(rating, GetPreferredMetadataCountryCode());

            // Could not determine rating level
            if (ratingScore is null)
            {
                var isAllowed = !GetBlockUnratedValue(user);

                if (!isAllowed)
                {
                    Logger.LogDebug("{0} has an unrecognized parental rating of {1}.", Name, rating);
                }

                return isAllowed;
            }

            return IsRatingScoreWithinLimit(ratingScore, maxAllowedRating, maxAllowedSubRating);
        }

        private static bool IsRatingScoreWithinLimit(ParentalRatingScore ratingScore, int? maxAllowedRating, int? maxAllowedSubRating)
        {
            if (!maxAllowedRating.HasValue)
            {
                return true;
            }

            if (ratingScore.Score != maxAllowedRating.Value)
            {
                return ratingScore.Score < maxAllowedRating.Value;
            }

            return !maxAllowedSubRating.HasValue || (ratingScore.SubScore ?? 0) <= maxAllowedSubRating.Value;
        }

        public ParentalRatingScore GetParentalRatingScore()
        {
            var rating = CustomRatingForComparison;

            if (string.IsNullOrEmpty(rating))
            {
                rating = OfficialRatingForComparison;
            }

            if (string.IsNullOrEmpty(rating))
            {
                return null;
            }

            return LocalizationManager.GetRatingScore(rating, GetPreferredMetadataCountryCode());
        }

        public List<string> GetInheritedTags()
        {
            var list = new List<string>();
            list.AddRange(Tags);

            foreach (var parent in GetParents())
            {
                list.AddRange(parent.Tags);
            }

            foreach (var folder in LibraryManager.GetCollectionFolders(this))
            {
                list.AddRange(folder.Tags);
            }

            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        protected bool IsVisibleViaTags(User user, bool skipAllowedTagsCheck)
        {
            var blockedTags = user.GetPreference(PreferenceKind.BlockedTags);
            var allowedTags = user.GetPreference(PreferenceKind.AllowedTags);

            if (blockedTags.Length == 0 && allowedTags.Length == 0)
            {
                return true;
            }

            // Normalize tags using the same logic as database queries
            var normalizedBlockedTags = blockedTags
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.GetCleanValue())
                .ToHashSet(StringComparer.Ordinal);

            var normalizedItemTags = GetInheritedTags()
                .Select(t => t.GetCleanValue())
                .ToHashSet(StringComparer.Ordinal);

            // Check blocked tags - item is hidden if it has any blocked tag
            if (normalizedBlockedTags.Overlaps(normalizedItemTags))
            {
                return false;
            }

            var parent = GetParents().FirstOrDefault() ?? this;
            if (parent is UserRootFolder or AggregateFolder or UserView)
            {
                return true;
            }

            return IsVisibleViaAllowedTags(skipAllowedTagsCheck, allowedTags, normalizedItemTags);
        }

        private static bool IsVisibleViaAllowedTags(bool skipAllowedTagsCheck, string[] allowedTags, HashSet<string> normalizedItemTags)
        {
            // Check allowed tags - item must have at least one allowed tag
            if (!skipAllowedTagsCheck && allowedTags.Length > 0)
            {
                var normalizedAllowedTags = allowedTags
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Select(t => t.GetCleanValue())
                    .ToHashSet(StringComparer.Ordinal);

                if (!normalizedAllowedTags.Overlaps(normalizedItemTags))
                {
                    return false;
                }
            }

            return true;
        }

        public virtual UnratedItem GetBlockUnratedType()
        {
            if (SourceType == SourceType.Channel)
            {
                return UnratedItem.ChannelContent;
            }

            return UnratedItem.Other;
        }

        /// <summary>
        /// Gets a bool indicating if access to the unrated item is blocked or not.
        /// </summary>
        /// <param name="user">The configuration.</param>
        /// <returns><c>true</c> if blocked, <c>false</c> otherwise.</returns>
        protected virtual bool GetBlockUnratedValue(User user)
        {
            // Don't block plain folders that are unrated. Let the media underneath get blocked
            // Special folders like series and albums will override this method.
            if (IsFolder || this is IItemByName)
            {
                return false;
            }

            return user.GetPreferenceValues<UnratedItem>(PreferenceKind.BlockUnratedItems).Contains(GetBlockUnratedType());
        }

        /// <summary>
        /// Determines if this folder should be visible to a given user.
        /// Default is just parental allowed. Can be overridden for more functionality.
        /// </summary>
        /// <param name="user">The user.</param>
        /// <param name="skipAllowedTagsCheck">Don't check for allowed tags.</param>
        /// <returns><c>true</c> if the specified user is visible; otherwise, <c>false</c>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="user" /> is <c>null</c>.</exception>
        public virtual bool IsVisible(User user, bool skipAllowedTagsCheck = false)
        {
            ArgumentNullException.ThrowIfNull(user);

            return IsParentalAllowed(user, skipAllowedTagsCheck);
        }

        public virtual bool IsVisibleStandalone(User user)
        {
            if (SourceType == SourceType.Channel)
            {
                return IsVisibleStandaloneInternal(user, false) && Channel.IsChannelVisible(this, user);
            }

            return IsVisibleStandaloneInternal(user, true);
        }
    }
}
