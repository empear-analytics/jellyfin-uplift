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

            return GetTransferColorRange(isPq, isHlg);
        }

        private (VideoRange VideoRange, VideoRangeType VideoRangeType) GetTransferColorRange(bool isPq, bool isHlg)
        {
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
    }
}
