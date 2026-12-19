using System;
using System.Buffers;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net.Mime;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Helpers;
using Jellyfin.Api.Models.MediaInfoDtos;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Controllers;

public partial class MediaInfoController
{
    private DeviceProfile? GetProfileOrCapabilities(DeviceProfile? profile)
    {
        if (profile is null)
        {
            var caps = _deviceManager.GetCapabilities(User.GetDeviceId());
            if (caps is not null)
            {
                profile = caps.DeviceProfile;
            }
        }

        return profile;
    }

    private void SetDeviceSpecificData(PlaybackInfoResponse info, PlaybackRequestContext context, PlaybackOptions options)
    {
        if (context.Profile is not null)
        {
            // set device specific data
            foreach (var mediaSource in info.MediaSources)
            {
                _mediaInfoHelper.SetDeviceSpecificData(
                    context.Item,
                    mediaSource,
                    context.Profile,
                    User,
                    context.MaxStreamingBitrate ?? context.Profile.MaxStreamingBitrate,
                    context.StartTimeTicks ?? 0,
                    context.MediaSourceId ?? string.Empty,
                    context.AudioStreamIndex,
                    context.SubtitleStreamIndex,
                    context.MaxAudioChannels,
                    info.PlaySessionId!,
                    context.UserId ?? Guid.Empty,
                    options.EnableDirectPlay,
                    options.EnableDirectStream,
                    options.EnableTranscoding,
                    options.AllowVideoStreamCopy,
                    options.AllowAudioStreamCopy,
                    options.PlaybackInfoDto?.AlwaysBurnInSubtitleWhenTranscoding ?? false,
                    Request.HttpContext.GetNormalizedRemoteIP());
            }

            _mediaInfoHelper.SortMediaSources(info, context.MaxStreamingBitrate, context.Item.Id);
        }
    }

    private async Task OpenLiveStreamIfNeeded(PlaybackInfoResponse info, PlaybackRequestContext context, PlaybackOptions options)
    {
        if (options.AutoOpenLiveStream)
        {
            var mediaSource = string.IsNullOrWhiteSpace(context.MediaSourceId) ? info.MediaSources[0] : info.MediaSources.FirstOrDefault(i => string.Equals(i.Id, context.MediaSourceId, StringComparison.Ordinal));

            if (RequiresOpening(mediaSource))
            {
                var openStreamResult = await _mediaInfoHelper.OpenMediaSource(
                    HttpContext,
                    new LiveStreamRequest
                    {
                        AudioStreamIndex = context.AudioStreamIndex,
                        DeviceProfile = options.PlaybackInfoDto?.DeviceProfile,
                        EnableDirectPlay = options.EnableDirectPlay,
                        EnableDirectStream = options.EnableDirectStream,
                        ItemId = context.ItemId,
                        MaxAudioChannels = context.MaxAudioChannels,
                        MaxStreamingBitrate = context.MaxStreamingBitrate,
                        PlaySessionId = info.PlaySessionId,
                        StartTimeTicks = context.StartTimeTicks,
                        SubtitleStreamIndex = context.SubtitleStreamIndex,
                        UserId = context.UserId ?? Guid.Empty,
                        OpenToken = mediaSource.OpenToken,
                        AlwaysBurnInSubtitleWhenTranscoding = options.PlaybackInfoDto?.AlwaysBurnInSubtitleWhenTranscoding ?? false
                    }).ConfigureAwait(false);

                info.MediaSources = new[] { openStreamResult.MediaSource };
            }
        }
    }

    private static bool RequiresOpening([NotNullWhen(true)] MediaSourceInfo? mediaSource)
    {
        return mediaSource is not null && mediaSource.RequiresOpening && string.IsNullOrWhiteSpace(mediaSource.LiveStreamId);
    }

    private readonly record struct PlaybackRequestContext(BaseItem Item, Guid ItemId, DeviceProfile? Profile, string? MediaSourceId, Guid? UserId, int? MaxStreamingBitrate, long? StartTimeTicks, int? AudioStreamIndex, int? SubtitleStreamIndex, int? MaxAudioChannels);

    private readonly record struct PlaybackOptions(bool AutoOpenLiveStream, bool EnableDirectPlay, bool EnableDirectStream, bool EnableTranscoding, bool AllowVideoStreamCopy, bool AllowAudioStreamCopy, PlaybackInfoDto? PlaybackInfoDto);
}
