#nullable disable
#pragma warning disable CS1591

using System;
using Jellyfin.Data.Enums;

namespace MediaBrowser.Model.Entities
{
    public partial class MediaStream
    {
        private (VideoRange VideoRange, VideoRangeType VideoRangeType) GetDolbyVisionColorRange(VideoRange baseVideoRange, int? dvProfile, int? dvBlCompatId)
        {
            (VideoRange, VideoRangeType) dvRangeSet = GetDolbyVisionRangeSet(baseVideoRange, dvProfile, dvBlCompatId);

            var expectedTransfer = GetExpectedTransfer(dvRangeSet.Item2);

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

        private static string GetExpectedTransfer(VideoRangeType videoRangeType)
        {
            return videoRangeType switch
            {
                VideoRangeType.DOVIWithHDR10 or VideoRangeType.DOVIWithEL => "smpte2084",
                VideoRangeType.DOVIWithHLG => "arib-std-b67",
                _ => null
            };
        }

        private static (VideoRange VideoRange, VideoRangeType VideoRangeType) GetDolbyVisionRangeSet(VideoRange baseVideoRange, int? dvProfile, int? dvBlCompatId)
        {
            return dvProfile switch
            {
                5 => (VideoRange.HDR, VideoRangeType.DOVI),
                8 => GetProfile8RangeSet(baseVideoRange, dvBlCompatId),
                7 => (VideoRange.HDR, VideoRangeType.DOVIWithEL),
                10 => GetProfile10RangeSet(baseVideoRange, dvBlCompatId),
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

        private static (VideoRange VideoRange, VideoRangeType VideoRangeType) GetProfile10RangeSet(VideoRange baseVideoRange, int? dvBlCompatId)
        {
            return dvBlCompatId switch
            {
                0 => (VideoRange.HDR, VideoRangeType.DOVI),
                1 => (VideoRange.HDR, VideoRangeType.DOVIWithHDR10),
                2 => (VideoRange.SDR, VideoRangeType.DOVIWithSDR),
                4 => (VideoRange.HDR, VideoRangeType.DOVIWithHLG),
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
