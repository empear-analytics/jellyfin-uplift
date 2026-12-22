#pragma warning disable CA1068, CS1591

using System;
using System.Diagnostics.CodeAnalysis;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;

namespace MediaBrowser.Providers.MediaInfo
{
    public partial class FFProbeVideoInfo
    {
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

            FillPremiereDate(video, data, useContainerDates, replaceData);
        }

        private static void FillPremiereDate(Video video, Model.MediaInfo.MediaInfo data, bool useContainerDates, bool replaceData)
        {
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

            FillParentIndexNumber(video, data, replaceData);
        }

        private static void FillParentIndexNumber(Video video, Model.MediaInfo.MediaInfo data, bool replaceData)
        {
            if (data.ParentIndexNumber.HasValue)
            {
                if (!video.ParentIndexNumber.HasValue || replaceData)
                {
                    video.ParentIndexNumber = data.ParentIndexNumber;
                }
            }
        }

        private static bool IsProductionYearMissingWithPremiereDate([NotNullWhen(true)] DateTime? premiereDate, int? productionYear)
        {
            return premiereDate is not null && productionYear is null;
        }
    }
}
