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

            if (IsFieldUnlocked(video, MetadataField.Studios))
            {
                if (video.Studios.Length == 0 || replaceData)
                {
                    video.SetStudios(data.Studios);
                }
            }
        }

        private static void FillMusicVideoInfo(Video video, Model.MediaInfo.MediaInfo data, bool replaceData)
        {
            if (!video.IsLocked && video is MusicVideo musicVideo)
            {
                if (string.IsNullOrEmpty(musicVideo.Album) || replaceData)
                {
                    musicVideo.Album = data.Album;
                }

                if (musicVideo.Artists.Count == 0 || replaceData)
                {
                    musicVideo.Artists = data.Artists;
                }
            }
        }

        private static void FillContainerDates(Video video, Model.MediaInfo.MediaInfo data, bool useContainerDates, bool replaceData)
        {
            if (useContainerDates && data.ProductionYear is not null)
            {
                if (video.ProductionYear is null || replaceData)
                {
                    video.ProductionYear = data.ProductionYear;
                }
            }

            if (useContainerDates && data.PremiereDate is not null)
            {
                if (video.PremiereDate is null || replaceData)
                {
                    video.PremiereDate = data.PremiereDate;
                }
            }
        }

        private static void FillIndexNumbers(Video video, Model.MediaInfo.MediaInfo data, bool replaceData)
        {
            if (data.IndexNumber.HasValue)
            {
                if (!video.IndexNumber.HasValue || replaceData)
                {
                    video.IndexNumber = data.IndexNumber;
                }
            }

            if (data.ParentIndexNumber.HasValue)
            {
                if (!video.ParentIndexNumber.HasValue || replaceData)
                {
                    video.ParentIndexNumber = data.ParentIndexNumber;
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

        private static bool IsFieldUnlocked(Video video, MetadataField field)
        {
            return !video.IsLocked && !video.LockedFields.Contains(field);
        }

        private static bool IsProductionYearMissingWithPremiereDate([NotNullWhen(true)] DateTime? premiereDate, int? productionYear)
        {
            return premiereDate is not null && productionYear is null;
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
