using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.ModelBinders;
using Jellyfin.Api.Models.StreamingDtos;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Controllers;

public partial class UniversalAudioController
{
    private DeviceProfile GetDeviceProfile(string[] containers, TranscodingChoice transcodingChoice, AudioLimits audioLimits)
    {
        var deviceProfile = new DeviceProfile();

        var directPlayProfiles = GetDirectPlayProfiles(containers);

        deviceProfile.DirectPlayProfiles = directPlayProfiles;

        deviceProfile.TranscodingProfiles = new[]
        {
            new TranscodingProfile
            {
                Type = DlnaProfileType.Audio,
                Context = EncodingContext.Streaming,
                Container = transcodingChoice.TranscodingContainer ?? "mp3",
                AudioCodec = transcodingChoice.AudioCodec ?? "mp3",
                Protocol = transcodingChoice.TranscodingProtocol ?? MediaStreamProtocol.http,
                MaxAudioChannels = transcodingChoice.TranscodingAudioChannels?.ToString(CultureInfo.InvariantCulture)
            }
        };

        var codecProfiles = new List<CodecProfile>();
        var conditions = new List<ProfileCondition>();

        if (audioLimits.MaxAudioSampleRate.HasValue)
        {
            // codec profile
            AddLessThanEqualCondition(conditions, ProfileConditionValue.AudioSampleRate, audioLimits.MaxAudioSampleRate.Value);
        }

        if (audioLimits.MaxAudioBitDepth.HasValue)
        {
            // codec profile
            AddLessThanEqualCondition(conditions, ProfileConditionValue.AudioBitDepth, audioLimits.MaxAudioBitDepth.Value);
        }

        if (audioLimits.MaxAudioChannels.HasValue)
        {
            // codec profile
            AddLessThanEqualCondition(conditions, ProfileConditionValue.AudioChannels, audioLimits.MaxAudioChannels.Value);
        }

        if (conditions.Count > 0)
        {
            // codec profile
            codecProfiles.Add(
                new CodecProfile
                {
                    Type = CodecType.Audio,
                    Container = string.Join(',', containers),
                    Conditions = conditions.ToArray()
                });
        }

        deviceProfile.CodecProfiles = codecProfiles.ToArray();

        return deviceProfile;
    }

    private static void AddLessThanEqualCondition(List<ProfileCondition> conditions, ProfileConditionValue property, int value)
    {
        conditions.Add(
            new ProfileCondition
            {
                Condition = ProfileConditionType.LessThanEqual,
                IsRequired = false,
                Property = property,
                Value = value.ToString(CultureInfo.InvariantCulture)
            });
    }

    private static bool ShouldRedirectToRemoteMedia(MediaSourceInfo mediaSource, bool enableRedirection, bool? enableRemoteMedia)
    {
        return mediaSource.SupportsDirectPlay && mediaSource.Protocol == MediaProtocol.Http && enableRedirection && mediaSource.IsRemote && enableRemoteMedia.HasValue && enableRemoteMedia.Value;
    }

    private static DirectPlayProfile[] GetDirectPlayProfiles(string[] containers)
    {
        int len = containers.Length;
        var directPlayProfiles = new DirectPlayProfile[len];
        for (int i = 0; i < len; i++)
        {
            var parts = containers[i].Split('|', StringSplitOptions.RemoveEmptyEntries);

            var audioCodecs = parts.Length == 1 ? null : string.Join(',', parts.Skip(1));

            directPlayProfiles[i] = new DirectPlayProfile
            {
                Type = DlnaProfileType.Audio,
                Container = parts[0],
                AudioCodec = audioCodecs
            };
        }

        return directPlayProfiles;
    }

    private async Task<ActionResult> GetUniversalStreamResultAsync(UniversalStreamContext context, MediaSourceInfo mediaSource, PlaybackInfoResponse info)
    {
        // This one is currently very misleading as the SupportsDirectStream actually means "can direct play"
        // The definition of DirectStream also seems changed during development
        var isStatic = mediaSource.SupportsDirectStream;
        if (!isStatic && mediaSource.TranscodingSubProtocol == MediaStreamProtocol.hls)
        {
            // hls segment container can only be mpegts or fmp4 per ffmpeg documentation
            // ffmpeg option -> file extension
            //        mpegts -> ts
            //          fmp4 -> mp4
            var supportedHlsContainers = new[] { "ts", "mp4" };

            // fallback to mpegts if device reports some weird value unsupported by hls
            var requestedSegmentContainer = Array.Exists(
                supportedHlsContainers,
                element => string.Equals(element, context.TranscodingContainer, StringComparison.OrdinalIgnoreCase)) ? context.TranscodingContainer : "ts";
            var segmentContainer = Array.Exists(
                supportedHlsContainers,
                element => string.Equals(element, mediaSource.TranscodingContainer, StringComparison.OrdinalIgnoreCase)) ? mediaSource.TranscodingContainer : requestedSegmentContainer;
            var dynamicHlsRequestDto = new HlsAudioRequestDto
            {
                Id = context.ItemId,
                Container = ".m3u8",
                Static = isStatic,
                PlaySessionId = info.PlaySessionId,
                SegmentContainer = segmentContainer,
                MediaSourceId = context.MediaSourceId,
                DeviceId = context.DeviceId,
                AudioCodec = mediaSource.TranscodeReasons == TranscodeReason.ContainerNotSupported ? "copy" : context.AudioCodec,
                EnableAutoStreamCopy = true,
                AllowAudioStreamCopy = true,
                AllowVideoStreamCopy = true,
                AudioSampleRate = context.MaxAudioSampleRate,
                MaxAudioChannels = context.MaxAudioChannels,
                MaxAudioBitDepth = context.MaxAudioBitDepth,
                AudioBitRate = context.AudioBitRate ?? context.MaxStreamingBitrate,
                StartTimeTicks = context.StartTimeTicks,
                SubtitleMethod = SubtitleDeliveryMethod.Hls,
                RequireAvc = false,
                DeInterlace = false,
                RequireNonAnamorphic = false,
                EnableMpegtsM2TsMode = false,
                TranscodeReasons = mediaSource.TranscodeReasons == 0 ? null : mediaSource.TranscodeReasons.ToString(),
                Context = EncodingContext.Static,
                StreamOptions = new Dictionary<string, string>(),
                EnableAdaptiveBitrateStreaming = false,
                EnableAudioVbrEncoding = context.EnableAudioVbrEncoding
            };

            return await _dynamicHlsHelper.GetMasterHlsPlaylist(TranscodingJobType.Hls, dynamicHlsRequestDto, true)
                .ConfigureAwait(false);
        }

        var audioStreamingDto = new StreamingRequestDto
        {
            Id = context.ItemId,
            Container = isStatic ? null : ("." + mediaSource.TranscodingContainer),
            Static = isStatic,
            PlaySessionId = info.PlaySessionId,
            MediaSourceId = context.MediaSourceId,
            DeviceId = context.DeviceId,
            AudioCodec = context.AudioCodec,
            EnableAutoStreamCopy = true,
            AllowAudioStreamCopy = true,
            AllowVideoStreamCopy = true,
            AudioSampleRate = context.MaxAudioSampleRate,
            MaxAudioChannels = context.MaxAudioChannels,
            AudioBitRate = isStatic ? null : (context.AudioBitRate ?? context.MaxStreamingBitrate),
            MaxAudioBitDepth = context.MaxAudioBitDepth,
            AudioChannels = context.MaxAudioChannels,
            CopyTimestamps = true,
            StartTimeTicks = context.StartTimeTicks,
            SubtitleMethod = SubtitleDeliveryMethod.Embed,
            TranscodeReasons = mediaSource.TranscodeReasons == 0 ? null : mediaSource.TranscodeReasons.ToString(),
            Context = EncodingContext.Static
        };

        return await _audioHelper.GetAudioStream(TranscodingJobType.Progressive, audioStreamingDto).ConfigureAwait(false);
    }

    private void SetDeviceSpecificData(PlaybackInfoResponse info, DeviceDataContext context)
    {
        // set device specific data
        foreach (var sourceInfo in info.MediaSources)
        {
            sourceInfo.TranscodingContainer = context.TranscodingContainer;
            sourceInfo.TranscodingSubProtocol = context.TranscodingProtocol ?? sourceInfo.TranscodingSubProtocol;
            _mediaInfoHelper.SetDeviceSpecificData(
                context.Item,
                sourceInfo,
                context.DeviceProfile,
                User,
                context.MaxStreamingBitrate ?? context.DeviceProfile.MaxStreamingBitrate,
                context.StartTimeTicks ?? 0,
                context.MediaSourceId ?? string.Empty,
                null,
                null,
                context.MaxAudioChannels,
                info.PlaySessionId!,
                context.UserId ?? Guid.Empty,
                true,
                true,
                true,
                true,
                true,
                false,
                Request.HttpContext.GetNormalizedRemoteIP());
        }
    }

    private readonly record struct UniversalStreamContext(Guid ItemId, string? MediaSourceId, string? DeviceId, string? AudioCodec, int? MaxAudioSampleRate, int? MaxAudioChannels, int? MaxAudioBitDepth, int? AudioBitRate, int? MaxStreamingBitrate, long? StartTimeTicks, bool EnableAudioVbrEncoding, string? TranscodingContainer);

    private readonly record struct DeviceDataContext(BaseItem Item, DeviceProfile DeviceProfile, string? TranscodingContainer, MediaStreamProtocol? TranscodingProtocol, int? MaxStreamingBitrate, long? StartTimeTicks, string? MediaSourceId, int? MaxAudioChannels, Guid? UserId);

    private readonly record struct TranscodingChoice(string? TranscodingContainer, string? AudioCodec, MediaStreamProtocol? TranscodingProtocol, int? TranscodingAudioChannels);

    private readonly record struct AudioLimits(int? MaxAudioSampleRate, int? MaxAudioBitDepth, int? MaxAudioChannels);
}
