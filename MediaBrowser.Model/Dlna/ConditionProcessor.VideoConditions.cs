using System;
using Jellyfin.Data.Enums;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.Model.Dlna
{
    /// <summary>
    /// The condition processor.
    /// </summary>
    public static partial class ConditionProcessor
    {
        private static bool VideoConditionProfileRangeOrCodecTagSatisfied(VideoConditionSizeContext context, string? videoProfile, VideoRangeType? videoRangeType, string? videoCodecTag)
        {
            switch (context.Condition.Property)
            {
                case ProfileConditionValue.VideoProfile:
                    return IsConditionSatisfied(context.Condition, videoProfile);
                case ProfileConditionValue.VideoRangeType:
                    return IsConditionSatisfied(context.Condition, videoRangeType);
                case ProfileConditionValue.VideoCodecTag:
                    return IsConditionSatisfied(context.Condition, videoCodecTag);
                default:
                    return VideoConditionPacketBitrateOrSizeSatisfied(context);
            }
        }

        private static bool VideoConditionPacketBitrateOrSizeSatisfied(VideoConditionSizeContext context)
        {
            switch (context.Condition.Property)
            {
                case ProfileConditionValue.PacketLength:
                    return IsConditionSatisfied(context.Condition, context.PacketLength);
                case ProfileConditionValue.VideoBitDepth:
                    return IsConditionSatisfied(context.Condition, context.VideoBitDepth);
                case ProfileConditionValue.VideoBitrate:
                    return IsConditionSatisfied(context.Condition, context.VideoBitrate);
                case ProfileConditionValue.Height:
                    return IsConditionSatisfied(context.Condition, context.Height);
                case ProfileConditionValue.Width:
                    return IsConditionSatisfied(context.Condition, context.Width);
                default:
                    return VideoConditionRefFramesStreamsOrRotationSatisfied(new VideoConditionContext(context.Condition, context.RefFrames, context.NumStreams, context.NumAudioStreams, context.NumVideoStreams, context.Timestamp, context.VideoRotation));
            }
        }

        private static bool VideoConditionRefFramesStreamsOrRotationSatisfied(VideoConditionContext context)
        {
            switch (context.Condition.Property)
            {
                case ProfileConditionValue.RefFrames:
                    return IsConditionSatisfied(context.Condition, context.RefFrames);
                case ProfileConditionValue.NumStreams:
                    return IsConditionSatisfied(context.Condition, context.NumStreams);
                case ProfileConditionValue.NumAudioStreams:
                    return IsConditionSatisfied(context.Condition, context.NumAudioStreams);
                case ProfileConditionValue.NumVideoStreams:
                    return IsConditionSatisfied(context.Condition, context.NumVideoStreams);
                case ProfileConditionValue.VideoTimestamp:
                    return IsConditionSatisfied(context.Condition, context.Timestamp);
                case ProfileConditionValue.VideoRotation:
                    return IsConditionSatisfied(context.Condition, context.VideoRotation);
                default:
                    return true;
            }
        }

        private readonly record struct VideoConditionContext(
            ProfileCondition Condition,
            int? RefFrames,
            int NumStreams,
            int? NumAudioStreams,
            int? NumVideoStreams,
            TransportStreamTimestamp? Timestamp,
            int? VideoRotation);

        private readonly record struct VideoConditionSizeContext(
            ProfileCondition Condition,
            int? RefFrames,
            int NumStreams,
            int? NumAudioStreams,
            int? NumVideoStreams,
            TransportStreamTimestamp? Timestamp,
            int? VideoRotation,
            int? PacketLength,
            int? VideoBitDepth,
            int? VideoBitrate,
            int? Height,
            int? Width);
    }
}
