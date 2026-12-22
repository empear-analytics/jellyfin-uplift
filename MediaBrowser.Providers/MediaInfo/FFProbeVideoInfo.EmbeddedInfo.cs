#pragma warning disable CA1068, CS1591

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.MediaInfo
{
    public partial class FFProbeVideoInfo
    {
        internal void FetchEmbeddedInfo(Video video, Model.MediaInfo.MediaInfo data, MetadataRefreshOptions refreshOptions, LibraryOptions libraryOptions)
        {
            var replaceData = refreshOptions.ReplaceAllMetadata;

            FillRatingGenresAndStudios(video, data, replaceData);

            FillMusicVideoInfo(video, data, replaceData);

            // Extras have no release date of their own, they inherit it from the item they belong to.
            var useContainerDates = video.ExtraType is null;

            FillContainerDates(video, data, useContainerDates, replaceData);

            FillIndexNumbers(video, data, replaceData);

            FillEmbeddedName(video, data, libraryOptions);

            // If we don't have a ProductionYear try and get it from PremiereDate
            if (useContainerDates && IsProductionYearMissingWithPremiereDate(video.PremiereDate, video.ProductionYear))
            {
                video.ProductionYear = video.PremiereDate.Value.ToLocalTime().Year;
            }

            FillOverview(video, data, replaceData);
        }

        private static void FillRatingGenresAndStudios(Video video, Model.MediaInfo.MediaInfo data, bool replaceData)
        {
            if (IsFieldUnlocked(video, MetadataField.OfficialRating))
            {
                if (string.IsNullOrWhiteSpace(video.OfficialRating) || replaceData)
                {
                    video.OfficialRating = data.OfficialRating;
                }
            }

            FillGenres(video, data, replaceData);

            FillStudios(video, data, replaceData);
        }

        private static void FillStudios(Video video, Model.MediaInfo.MediaInfo data, bool replaceData)
        {
            if (IsFieldUnlocked(video, MetadataField.Studios))
            {
                if (video.Studios.Length == 0 || replaceData)
                {
                    video.SetStudios(data.Studios);
                }
            }
        }

        private static void FillGenres(Video video, Model.MediaInfo.MediaInfo data, bool replaceData)
        {
            if (IsFieldUnlocked(video, MetadataField.Genres))
            {
                if (video.Genres.Length == 0 || replaceData)
                {
                    video.Genres = [];

                    foreach (var genre in data.Genres.Trimmed())
                    {
                        video.AddGenre(genre);
                    }
                }
            }
        }

        private static bool IsFieldUnlocked(Video video, MetadataField field)
        {
            return !video.IsLocked && !video.LockedFields.Contains(field);
        }
    }
}
