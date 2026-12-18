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

            if (IsFieldUnlocked(video, MetadataField.Studios))
            {
                if (video.Studios.Length == 0 || replaceData)
                {
                    video.SetStudios(data.Studios);
                }
            }
        }

        private static void FillEmbeddedName(Video video, Model.MediaInfo.MediaInfo data, LibraryOptions libraryOptions)
        {
            if (IsFieldUnlocked(video, MetadataField.Name))
            {
                if (!string.IsNullOrWhiteSpace(data.Name) && libraryOptions.EnableEmbeddedTitles)
                {
                    // Separate option to use the embedded name for extras because it will often be the same name as the movie
                    if (!video.ExtraType.HasValue || libraryOptions.EnableEmbeddedExtrasTitles)
                    {
                        video.Name = data.Name;
                    }
                }

                if (!string.IsNullOrWhiteSpace(data.ForcedSortName))
                {
                    video.ForcedSortName = data.ForcedSortName;
                }
            }
        }

        private static void FillOverview(Video video, Model.MediaInfo.MediaInfo data, bool replaceData)
        {
            if (IsFieldUnlocked(video, MetadataField.Overview))
            {
                if (string.IsNullOrWhiteSpace(video.Overview) || replaceData)
                {
                    video.Overview = data.Overview;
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

        private static bool IsPeopleFetchSkipped(Video video, Model.MediaInfo.MediaInfo data)
        {
            return video.IsLocked
                || video.LockedFields.Contains(MetadataField.Cast)
                || data.People.Length == 0;
        }

        private void FetchPeople(Video video, Model.MediaInfo.MediaInfo data, MetadataRefreshOptions options)
        {
            if (IsPeopleFetchSkipped(video, data))
            {
                return;
            }

            if (options.ReplaceAllMetadata || _libraryManager.GetPeople(video).Count == 0)
            {
                var people = new List<PersonInfo>();

                foreach (var person in data.People)
                {
                    if (!string.IsNullOrWhiteSpace(person.Name))
                    {
                        PeopleHelper.AddPerson(people, new PersonInfo
                        {
                            Name = person.Name,
                            Type = person.Type,
                            Role = person.Role?.Trim()
                        });
                    }
                }

                _libraryManager.UpdatePeople(video, people);
            }
        }
    }
}
