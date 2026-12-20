#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.Manager
{
    public abstract partial class MetadataService<TItemType, TIdType>
    {
        /// <summary>
        /// Merges metadata from source into target.
        /// </summary>
        /// <param name="source">The source for new metadata.</param>
        /// <param name="target">The target to insert new metadata into.</param>
        /// <param name="lockedFields">The fields that are locked and should not be updated.</param>
        /// <param name="replaceData"><c>true</c> if existing data should be replaced.</param>
        /// <param name="mergeMetadataSettings"><c>true</c> if the metadata settings in target should be updated to match source.</param>
        /// <exception cref="ArgumentException">Thrown if source or target are null.</exception>
        protected virtual void MergeData(
            MetadataResult<TItemType> source,
            MetadataResult<TItemType> target,
            MetadataField[] lockedFields,
            bool replaceData,
            bool mergeMetadataSettings)
        {
            MergeBaseItemData(source, target, lockedFields, replaceData, mergeMetadataSettings);
        }

        internal static void MergeBaseItemData(
            MetadataResult<TItemType> sourceResult,
            MetadataResult<TItemType> targetResult,
            MetadataField[] lockedFields,
            bool replaceData,
            bool mergeMetadataSettings)
        {
            var source = sourceResult.Item;
            var target = targetResult.Item;

            ArgumentNullException.ThrowIfNull(sourceResult);
            ArgumentNullException.ThrowIfNull(targetResult);

            MergeNameAndOriginalTitle(source, target, lockedFields, replaceData);

            MergeHomePageLanguageAndCommunityRating(source, target, replaceData);

            MergeEndDateGenresAndIndexNumber(source, target, lockedFields, replaceData);

            MergeRatingsAndTagline(source, target, lockedFields, replaceData);

            MergeOverviewAndParentIndexNumber(source, target, lockedFields, replaceData);

            MergeCast(sourceResult, targetResult, lockedFields, replaceData);

            MergePremiereDateAndProductionYear(source, target, replaceData);

            MergeRunTime(source, target, lockedFields, replaceData);

            MergeStudiosTagsAndProductionLocations(source, target, lockedFields, replaceData);

            MergeProviderIds(source, target, replaceData);

            MergeCriticRatingTrailersAndSortName(source, target, replaceData);

            if (mergeMetadataSettings)
            {
                MergeLockSettings(source, target, replaceData);
                MergeDateAndPreferenceSettings(source, target, replaceData);
            }
        }

        private static void MergeNameAndOriginalTitle(TItemType source, TItemType target, MetadataField[] lockedFields, bool replaceData)
        {
            if (!lockedFields.Contains(MetadataField.Name))
            {
                if (replaceData || string.IsNullOrEmpty(target.Name))
                {
                    // Safeguard against incoming data having an empty name
                    if (!string.IsNullOrWhiteSpace(source.Name))
                    {
                        target.Name = source.Name;
                    }
                }
            }

            if (replaceData || string.IsNullOrEmpty(target.OriginalTitle))
            {
                target.OriginalTitle = source.OriginalTitle;
            }
        }

        private static void MergeHomePageLanguageAndCommunityRating(TItemType source, TItemType target, bool replaceData)
        {
            if (replaceData || string.IsNullOrEmpty(target.HomePageUrl))
            {
                target.HomePageUrl = source.HomePageUrl;
            }

            if (replaceData || string.IsNullOrEmpty(target.OriginalLanguage))
            {
                target.OriginalLanguage = source.OriginalLanguage;
            }

            if (replaceData || !target.CommunityRating.HasValue)
            {
                target.CommunityRating = source.CommunityRating;
            }
        }

        private static void MergeEndDateGenresAndIndexNumber(TItemType source, TItemType target, MetadataField[] lockedFields, bool replaceData)
        {
            if (replaceData || !target.EndDate.HasValue)
            {
                target.EndDate = source.EndDate;
            }

            if (!lockedFields.Contains(MetadataField.Genres))
            {
                if (replaceData || target.Genres.Length == 0)
                {
                    target.Genres = source.Genres;
                }
            }

            if (replaceData || !target.IndexNumber.HasValue)
            {
                target.IndexNumber = source.IndexNumber;
            }
        }

        private static void MergeRatingsAndTagline(TItemType source, TItemType target, MetadataField[] lockedFields, bool replaceData)
        {
            if (!lockedFields.Contains(MetadataField.OfficialRating))
            {
                if (replaceData || string.IsNullOrEmpty(target.OfficialRating))
                {
                    target.OfficialRating = source.OfficialRating;
                }
            }

            if (replaceData || string.IsNullOrEmpty(target.CustomRating))
            {
                target.CustomRating = source.CustomRating;
            }

            if (replaceData || string.IsNullOrEmpty(target.Tagline))
            {
                target.Tagline = source.Tagline;
            }
        }

        private static void MergeOverviewAndParentIndexNumber(TItemType source, TItemType target, MetadataField[] lockedFields, bool replaceData)
        {
            if (!lockedFields.Contains(MetadataField.Overview))
            {
                if (replaceData || string.IsNullOrEmpty(target.Overview))
                {
                    target.Overview = source.Overview;
                }
            }

            if (replaceData || !target.ParentIndexNumber.HasValue)
            {
                target.ParentIndexNumber = source.ParentIndexNumber;
            }
        }

        private static void MergeCast(MetadataResult<TItemType> sourceResult, MetadataResult<TItemType> targetResult, MetadataField[] lockedFields, bool replaceData)
        {
            if (!lockedFields.Contains(MetadataField.Cast))
            {
                RemoveInvalidProviderIds(sourceResult.People);
                RemoveInvalidProviderIds(targetResult.People);

                if (IsPeopleReplaced(replaceData, targetResult.People))
                {
                    targetResult.People = sourceResult.People;
                }
                else if (sourceResult.People is not null && sourceResult.People.Count > 0)
                {
                    MergePeople(sourceResult.People, targetResult.People);
                }
            }
        }

        private static bool IsPeopleReplaced(bool replaceData, IReadOnlyList<PersonInfo> targetPeople)
        {
            return replaceData || targetPeople is null || targetPeople.Count == 0;
        }

        private static void MergePremiereDateAndProductionYear(TItemType source, TItemType target, bool replaceData)
        {
            if (replaceData || !target.PremiereDate.HasValue)
            {
                target.PremiereDate = source.PremiereDate;
            }

            if (replaceData || target.ProductionYear is null)
            {
                target.ProductionYear = source.ProductionYear;
            }
        }

        private static void MergeRunTime(TItemType source, TItemType target, MetadataField[] lockedFields, bool replaceData)
        {
            if (!lockedFields.Contains(MetadataField.Runtime))
            {
                if (replaceData || !target.RunTimeTicks.HasValue)
                {
                    if (IsNotAudioVideoOrBook(target))
                    {
                        target.RunTimeTicks = source.RunTimeTicks;
                    }
                }
            }
        }

        private static bool IsNotAudioVideoOrBook(BaseItem target)
        {
            return target is not Audio && target is not Video && target is not Book;
        }

        private static void MergeStudiosTagsAndProductionLocations(TItemType source, TItemType target, MetadataField[] lockedFields, bool replaceData)
        {
            MergeStudios(source, target, lockedFields, replaceData);

            MergeTags(source, target, lockedFields, replaceData);

            if (!lockedFields.Contains(MetadataField.ProductionLocations))
            {
                if (replaceData || target.ProductionLocations.Length == 0)
                {
                    target.ProductionLocations = source.ProductionLocations;
                }
                else
                {
                    target.ProductionLocations = target.ProductionLocations.Concat(source.ProductionLocations).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                }
            }
        }

        private static void MergeStudios(TItemType source, TItemType target, MetadataField[] lockedFields, bool replaceData)
        {
            if (!lockedFields.Contains(MetadataField.Studios))
            {
                if (replaceData || target.Studios.Length == 0)
                {
                    target.Studios = source.Studios;
                }
                else
                {
                    target.Studios = target.Studios.Concat(source.Studios).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                }
            }
        }

        private static void MergeTags(TItemType source, TItemType target, MetadataField[] lockedFields, bool replaceData)
        {
            if (!lockedFields.Contains(MetadataField.Tags))
            {
                if (replaceData || target.Tags.Length == 0)
                {
                    target.Tags = source.Tags;
                }
                else
                {
                    target.Tags = target.Tags.Concat(source.Tags).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                }
            }
        }

        private static void MergeProviderIds(TItemType source, TItemType target, bool replaceData)
        {
            foreach (var id in source.ProviderIds)
            {
                var key = id.Key;

                // An id that cannot belong to the provider it is filed under only breaks that provider on
                // the next refresh, so never let one in - not even when replacing all metadata.
                if (!ProviderIdsExtensions.IsValidProviderId(key, id.Value))
                {
                    continue;
                }

                // Don't replace existing Id's, unless the stored one is unusable - that one is the bad
                // match the refresh is meant to repair.
                if (ShouldStoreProviderId(target, key, replaceData))
                {
                    target.ProviderIds[key] = id.Value;
                }
            }

            // A bad id no provider offered a replacement for still has to go, otherwise the item keeps
            // failing the same way on every refresh.
            foreach (var key in target.ProviderIds
                .Where(id => !ProviderIdsExtensions.IsValidProviderId(id.Key, id.Value))
                .Select(id => id.Key)
                .ToArray())
            {
                target.ProviderIds.Remove(key);
            }
        }

        private static bool ShouldStoreProviderId(TItemType target, string key, bool replaceData)
        {
            return replaceData
                || !target.ProviderIds.TryGetValue(key, out var existingId)
                || !ProviderIdsExtensions.IsValidProviderId(key, existingId);
        }

        private static void MergeCriticRatingTrailersAndSortName(TItemType source, TItemType target, bool replaceData)
        {
            if (replaceData || !target.CriticRating.HasValue)
            {
                target.CriticRating = source.CriticRating;
            }

            if (replaceData || target.RemoteTrailers.Count == 0)
            {
                target.RemoteTrailers = source.RemoteTrailers;
            }
            else
            {
                target.RemoteTrailers = target.RemoteTrailers.Concat(source.RemoteTrailers).DistinctBy(t => t.Url).ToArray();
            }

            MergeAlbumArtist(source, target, replaceData);
            MergeVideoInfo(source, target, replaceData);
            MergeDisplayOrder(source, target, replaceData);

            if (replaceData || string.IsNullOrEmpty(target.ForcedSortName))
            {
                var forcedSortName = source.ForcedSortName;
                if (!string.IsNullOrEmpty(forcedSortName))
                {
                    target.ForcedSortName = forcedSortName;
                }
            }
        }

        private static void MergeLockSettings(TItemType source, TItemType target, bool replaceData)
        {
            if (replaceData || !target.IsLocked)
            {
                target.IsLocked = target.IsLocked || source.IsLocked;
            }

            if (target.LockedFields.Length == 0)
            {
                target.LockedFields = source.LockedFields;
            }
            else
            {
                target.LockedFields = target.LockedFields.Concat(source.LockedFields).Distinct().ToArray();
            }

            if (source.DateCreated != DateTime.MinValue)
            {
                target.DateCreated = source.DateCreated;
            }
        }

        private static void MergeDateAndPreferenceSettings(TItemType source, TItemType target, bool replaceData)
        {
            if (replaceData || source.DateModified != DateTime.MinValue)
            {
                target.DateModified = source.DateModified;
            }

            if (replaceData || string.IsNullOrEmpty(target.PreferredMetadataCountryCode))
            {
                target.PreferredMetadataCountryCode = source.PreferredMetadataCountryCode;
            }

            if (replaceData || string.IsNullOrEmpty(target.PreferredMetadataLanguage))
            {
                target.PreferredMetadataLanguage = source.PreferredMetadataLanguage;
            }
        }

        private static void RemoveInvalidProviderIds(IReadOnlyList<PersonInfo> people)
        {
            if (people is null)
            {
                return;
            }

            foreach (var person in people)
            {
                if (person.ProviderIds is null || person.ProviderIds.Count == 0)
                {
                    continue;
                }

                var invalidKeys = person.ProviderIds
                    .Where(id => !ProviderIdsExtensions.IsValidProviderId(id.Key, id.Value))
                    .Select(id => id.Key)
                    .ToArray();

                foreach (var key in invalidKeys)
                {
                    person.ProviderIds.Remove(key);
                }
            }
        }

        private static void MergePeople(IReadOnlyList<PersonInfo> source, IReadOnlyList<PersonInfo> target)
        {
            var sourceByName = source.ToLookup(p => p.Name.RemoveDiacritics(), StringComparer.OrdinalIgnoreCase);
            var targetByName = target.ToLookup(p => p.Name.RemoveDiacritics(), StringComparer.OrdinalIgnoreCase);

            foreach (var name in targetByName.Select(g => g.Key))
            {
                var targetPeople = targetByName[name].ToArray();
                var sourcePeople = sourceByName[name].ToArray();

                if (sourcePeople.Length == 0)
                {
                    continue;
                }

                for (int i = 0; i < targetPeople.Length; i++)
                {
                    var person = targetPeople[i];
                    var personInSource = i < sourcePeople.Length ? sourcePeople[i] : sourcePeople[0];

                    MergePersonData(person, personInSource);
                }
            }
        }

        private static void MergePersonData(PersonInfo person, PersonInfo personInSource)
        {
            foreach (var providerId in personInSource.ProviderIds)
            {
                person.ProviderIds.TryAdd(providerId.Key, providerId.Value);
            }

            if (string.IsNullOrWhiteSpace(person.ImageUrl))
            {
                person.ImageUrl = personInSource.ImageUrl;
            }

            if (!string.IsNullOrWhiteSpace(personInSource.Role) && string.IsNullOrWhiteSpace(person.Role))
            {
                person.Role = personInSource.Role;
            }

            if (personInSource.SortOrder.HasValue && !person.SortOrder.HasValue)
            {
                person.SortOrder = personInSource.SortOrder;
            }
        }

        private static void MergeDisplayOrder(BaseItem source, BaseItem target, bool replaceData)
        {
            if (source is IHasDisplayOrder sourceHasDisplayOrder
                && target is IHasDisplayOrder targetHasDisplayOrder)
            {
                if (replaceData || string.IsNullOrEmpty(targetHasDisplayOrder.DisplayOrder))
                {
                    var displayOrder = sourceHasDisplayOrder.DisplayOrder;
                    if (!string.IsNullOrWhiteSpace(displayOrder))
                    {
                        targetHasDisplayOrder.DisplayOrder = displayOrder;
                    }
                }
            }
        }

        private static void MergeAlbumArtist(BaseItem source, BaseItem target, bool replaceData)
        {
            if (source is IHasAlbumArtist sourceHasAlbumArtist
                && target is IHasAlbumArtist targetHasAlbumArtist)
            {
                if (replaceData || targetHasAlbumArtist.AlbumArtists.Count == 0)
                {
                    targetHasAlbumArtist.AlbumArtists = sourceHasAlbumArtist.AlbumArtists;
                }
                else if (sourceHasAlbumArtist.AlbumArtists.Count > 0)
                {
                    targetHasAlbumArtist.AlbumArtists = targetHasAlbumArtist.AlbumArtists.Concat(sourceHasAlbumArtist.AlbumArtists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                }
            }
        }

        private static void MergeVideoInfo(BaseItem source, BaseItem target, bool replaceData)
        {
            if (source is Video sourceCast && target is Video targetCast)
            {
                if (IsVideo3DFormatMerged(sourceCast, targetCast, replaceData))
                {
                    targetCast.Video3DFormat = sourceCast.Video3DFormat;
                }
            }
        }

        private static bool IsVideo3DFormatMerged(Video sourceCast, Video targetCast, bool replaceData)
        {
            return sourceCast.Video3DFormat.HasValue && (replaceData || !targetCast.Video3DFormat.HasValue);
        }
    }
}
