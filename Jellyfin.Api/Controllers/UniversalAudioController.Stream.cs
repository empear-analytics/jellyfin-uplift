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

        return await GetProgressiveAudioStreamAsync(context, mediaSource, info, isStatic).ConfigureAwait(false);
    }

    private async Task<ActionResult> GetProgressiveAudioStreamAsync(UniversalStreamContext context, MediaSourceInfo mediaSource, PlaybackInfoResponse info, bool isStatic)
    {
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

    private readonly record struct UniversalStreamContext(Guid ItemId, string? MediaSourceId, string? DeviceId, string? AudioCodec, int? MaxAudioSampleRate, int? MaxAudioChannels, int? MaxAudioBitDepth, int? AudioBitRate, int? MaxStreamingBitrate, long? StartTimeTicks, bool EnableAudioVbrEncoding, string? TranscodingContainer);
}
