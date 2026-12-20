#nullable disable
#pragma warning disable CS1591

using System;
using Jellyfin.Data.Enums;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.Model.Entities
{
    public partial class MediaStream
    {
        public (VideoRange VideoRange, VideoRangeType VideoRangeType) GetVideoColorRange()
        {
            if (Type != MediaStreamType.Video)
            {
                return (VideoRange.Unknown, VideoRangeType.Unknown);
            }

            var isPq = string.Equals(ColorTransfer, "smpte2084", StringComparison.OrdinalIgnoreCase);
            var isHlg = string.Equals(ColorTransfer, "arib-std-b67", StringComparison.OrdinalIgnoreCase);
            // Invalid DV only retains HDR when the base layer explicitly signals PQ or HLG.
            var baseVideoRange = isPq || isHlg ? VideoRange.HDR : VideoRange.SDR;

            var codecTag = CodecTag;
            var dvProfile = DvProfile;
            var rpuPresentFlag = RpuPresentFlag == 1;
            var blPresentFlag = BlPresentFlag == 1;
            var dvBlCompatId = DvBlSignalCompatibilityId;

            var isDoViProfile = dvProfile is 5 or 7 or 8 or 10;
            var isDoViFlag = rpuPresentFlag && blPresentFlag && dvBlCompatId is 0 or 1 or 4 or 2 or 6;

            if (IsDolbyVision(isDoViProfile, isDoViFlag, codecTag))
            {
                return GetDolbyVisionColorRange(baseVideoRange, dvProfile, dvBlCompatId);
            }

            if (isPq)
            {
                return Hdr10PlusPresentFlag == true ? (VideoRange.HDR, VideoRangeType.HDR10Plus) : (VideoRange.HDR, VideoRangeType.HDR10);
            }
            else if (isHlg)
            {
                return (VideoRange.HDR, VideoRangeType.HLG);
            }

            return (VideoRange.SDR, VideoRangeType.SDR);
        }

        private static bool IsDolbyVision(bool isDoViProfile, bool isDoViFlag, string codecTag)
        {
            return (isDoViProfile && isDoViFlag)
                || string.Equals(codecTag, "dovi", StringComparison.OrdinalIgnoreCase)
                || string.Equals(codecTag, "dvh1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(codecTag, "dvhe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(codecTag, "dav1", StringComparison.OrdinalIgnoreCase);
        }

        private (VideoRange VideoRange, VideoRangeType VideoRangeType) GetDolbyVisionColorRange(VideoRange baseVideoRange, int? dvProfile, int? dvBlCompatId)
        {
            (VideoRange, VideoRangeType) dvRangeSet = GetDolbyVisionRangeSet(baseVideoRange, dvProfile, dvBlCompatId);

            var expectedTransfer = dvRangeSet.Item2 switch
            {
                VideoRangeType.DOVIWithHDR10 or VideoRangeType.DOVIWithEL => "smpte2084",
                VideoRangeType.DOVIWithHLG => "arib-std-b67",
                _ => null
            };

            if (HasMismatchedTransfer(expectedTransfer))
            {
                return (baseVideoRange, VideoRangeType.DOVIInvalid);
            }

            if (Hdr10PlusPresentFlag == true)
            {
                return dvRangeSet.Item2 switch
                {
                    VideoRangeType.DOVIWithHDR10 => (VideoRange.HDR, VideoRangeType.DOVIWithHDR10Plus),
                    VideoRangeType.DOVIWithEL => (VideoRange.HDR, VideoRangeType.DOVIWithELHDR10Plus),
                    _ => dvRangeSet
                };
            }

            return dvRangeSet;
        }

        private static (VideoRange VideoRange, VideoRangeType VideoRangeType) GetDolbyVisionRangeSet(VideoRange baseVideoRange, int? dvProfile, int? dvBlCompatId)
        {
            return dvProfile switch
            {
                5 => (VideoRange.HDR, VideoRangeType.DOVI),
                8 => GetProfile8RangeSet(baseVideoRange, dvBlCompatId),
                7 => (VideoRange.HDR, VideoRangeType.DOVIWithEL),
                10 => dvBlCompatId switch
                {
                    0 => (VideoRange.HDR, VideoRangeType.DOVI),
                    1 => (VideoRange.HDR, VideoRangeType.DOVIWithHDR10),
                    2 => (VideoRange.SDR, VideoRangeType.DOVIWithSDR),
                    4 => (VideoRange.HDR, VideoRangeType.DOVIWithHLG),
                    // Out of Dolby Spec files should be marked as invalid
                    _ => (baseVideoRange, VideoRangeType.DOVIInvalid)
                },
                _ => (VideoRange.SDR, VideoRangeType.SDR)
            };
        }

        private static (VideoRange VideoRange, VideoRangeType VideoRangeType) GetProfile8RangeSet(VideoRange baseVideoRange, int? dvBlCompatId)
        {
            return dvBlCompatId switch
            {
                1 => (VideoRange.HDR, VideoRangeType.DOVIWithHDR10),
                4 => (VideoRange.HDR, VideoRangeType.DOVIWithHLG),
                2 => (VideoRange.SDR, VideoRangeType.DOVIWithSDR),
                // Out of Dolby Spec files should be marked as invalid
                _ => (baseVideoRange, VideoRangeType.DOVIInvalid)
            };
        }

        private bool HasMismatchedTransfer(string expectedTransfer)
        {
            return expectedTransfer is not null
                && (!string.Equals(ColorSpace, "bt2020nc", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(ColorTransfer, expectedTransfer, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(ColorPrimaries, "bt2020", StringComparison.OrdinalIgnoreCase));
        }
    }
}
