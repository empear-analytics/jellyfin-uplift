#nullable disable
#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AsyncKeyedLock;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using Jellyfin.Extensions.Json;
using Jellyfin.Extensions.Json.Converters;
using MediaBrowser.Common;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Extensions;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Probing;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.MediaEncoding.Encoder
{
    public partial class MediaEncoder
    {
        /// <inheritdoc />
        public Task<string> ExtractAudioImage(string path, int? imageStreamIndex, CancellationToken cancellationToken)
        {
            var mediaSource = new MediaSourceInfo
            {
                Protocol = MediaProtocol.File
            };

            return ExtractImage(path, new ImageStreamSelection(null, null, imageStreamIndex), new ImageExtractionRequest(mediaSource, true, null, null, ImageFormat.Jpg), cancellationToken);
        }

        /// <inheritdoc />
        public Task<string> ExtractVideoImage(string inputFile, string container, MediaSourceInfo mediaSource, MediaStream videoStream, Video3DFormat? threedFormat, TimeSpan? offset, CancellationToken cancellationToken)
        {
            return ExtractImage(inputFile, new ImageStreamSelection(container, videoStream, null), new ImageExtractionRequest(mediaSource, false, threedFormat, offset, ImageFormat.Jpg), cancellationToken);
        }

        /// <inheritdoc />
        public Task<string> ExtractVideoImage(string inputFile, string container, MediaSourceInfo mediaSource, MediaStream imageStream, int? imageStreamIndex, ImageFormat? targetFormat, CancellationToken cancellationToken)
        {
            return ExtractImage(inputFile, new ImageStreamSelection(container, imageStream, imageStreamIndex), new ImageExtractionRequest(mediaSource, false, null, null, targetFormat), cancellationToken);
        }

        private async Task<string> ExtractImage(
            string inputFile,
            ImageStreamSelection selection,
            ImageExtractionRequest request,
            CancellationToken cancellationToken)
        {
            var inputArgument = GetInputPathArgument(inputFile, request.MediaSource);

            if (!request.IsAudio)
            {
                try
                {
                    return await ExtractImageInternal(inputArgument, selection, new ImageFrameOptions(request.ThreedFormat, request.Offset, true, request.TargetFormat, false), cancellationToken).ConfigureAwait(false);
                }
                catch (ArgumentException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "I-frame image extraction failed, will attempt standard way. Input: {Arguments}", inputArgument);
                }
            }

            return await ExtractImageInternal(inputArgument, selection, new ImageFrameOptions(request.ThreedFormat, request.Offset, false, request.TargetFormat, request.IsAudio), cancellationToken).ConfigureAwait(false);
        }

        private Process CreateFfmpegProcess(string args)
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    FileName = _ffmpegPath,
                    Arguments = args,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    ErrorDialog = false,
                },
                EnableRaisingEvents = true
            };

            return process;
        }

        private string GetImageResolutionParameter()
        {
            var imageResolutionParameter = _serverConfig.Configuration.ChapterImageResolution switch
            {
                ImageResolution.P144 => "256x144",
                ImageResolution.P240 => "426x240",
                ImageResolution.P360 => "640x360",
                ImageResolution.P480 => "854x480",
                _ => GetHighImageResolution(_serverConfig.Configuration.ChapterImageResolution)
            };

            if (!string.IsNullOrEmpty(imageResolutionParameter))
            {
                imageResolutionParameter = " -s " + imageResolutionParameter;
            }

            return imageResolutionParameter;
        }

        private static string GetHighImageResolution(ImageResolution resolution)
        {
            return resolution switch
            {
                ImageResolution.P720 => "1280x720",
                ImageResolution.P1080 => "1920x1080",
                ImageResolution.P1440 => "2560x1440",
                ImageResolution.P2160 => "3840x2160",
                _ => string.Empty
            };
        }

        private async Task<string> ExtractImageInternal(
            string inputPath,
            ImageStreamSelection selection,
            ImageFrameOptions frame,
            CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrEmpty(inputPath);

            var useTradeoff = _config.GetFFmpegImgExtractPerfTradeoff();

            var outputExtension = frame.TargetFormat?.GetExtension() ?? ".jpg";

            var tempExtractPath = Path.Combine(_configurationManager.ApplicationPaths.TempDirectory, Guid.NewGuid() + outputExtension);
            Directory.CreateDirectory(Path.GetDirectoryName(tempExtractPath));

            // deint -> scale -> thumbnail -> tonemap.
            // put the SW tonemap right after the thumbnail to do it only once to reduce cpu usage.
            var filters = new List<string>();

            var enableHdrExtraction = AddThumbnailFilters(filters, selection, frame, useTradeoff);

            var vf = string.Join(',', filters);
            var mapArg = selection.ImageStreamIndex.HasValue ? (" -map 0:" + selection.ImageStreamIndex.Value.ToString(CultureInfo.InvariantCulture)) : string.Empty;
            var args = string.Format(
                CultureInfo.InvariantCulture,
                "-i {0}{1} -threads {2} -v quiet -vframes 1 -vf {3}{4}{5} -f image2 \"{6}\"",
                inputPath,
                mapArg,
                _threads,
                vf,
                frame.IsAudio ? string.Empty : GetImageResolutionParameter(),
                EncodingHelper.GetVideoSyncOption("-1", EncoderVersion), // auto decide fps mode
                tempExtractPath);

            args = PrependSeekArguments(args, selection.Container, frame, useTradeoff);

            args = PrependInputFormat(args, selection.Container);

            var process = CreateFfmpegProcess(args);

            _logger.LogDebug("{ProcessFileName} {ProcessArguments}", process.StartInfo.FileName, process.StartInfo.Arguments);

            using (var processWrapper = new ProcessWrapper(process, this))
            {
                using (await _thumbnailResourcePool.LockAsync(cancellationToken).ConfigureAwait(false))
                {
                    StartProcess(processWrapper);

                    var timeoutMs = GetImageExtractionTimeoutMs(enableHdrExtraction);

                    await WaitForImageExtractionAsync(process, inputPath, timeoutMs).ConfigureAwait(false);
                }

                var file = _fileSystem.GetFileInfo(tempExtractPath);

                if (IsImageExtractionFailed(processWrapper.ExitCode, file))
                {
                    throw new FfmpegException(string.Format(CultureInfo.InvariantCulture, "ffmpeg image extraction failed for {0}", inputPath));
                }

                return tempExtractPath;
            }
        }

        private bool AddThumbnailFilters(List<string> filters, ImageStreamSelection selection, ImageFrameOptions frame, bool useTradeoff)
        {
            // deinterlace using bwdif algorithm for video stream.
            if (selection.VideoStream is not null && selection.VideoStream.IsInterlaced)
            {
                filters.Add("bwdif=0:-1:0");
            }

            // apply some filters to thumbnail extracted below (below) crop any black lines that we made and get the correct ar.
            // This filter chain may have adverse effects on recorded tv thumbnails if ar changes during presentation ex. commercials @ diff ar
            var scaler = GetThumbnailScaler(frame.ThreedFormat);

            filters.Add(scaler);

            // Use ffmpeg to sample N frames and pick the best thumbnail. Have a fall back just in case.
            var enableThumbnail = !useTradeoff && frame.UseIFrame && !string.Equals("wtv", selection.Container, StringComparison.OrdinalIgnoreCase);
            if (enableThumbnail)
            {
                filters.Add("thumbnail=n=24");
            }

            var enableHdrExtraction = AddHdrTonemapFilter(selection.VideoStream, filters);

            return enableHdrExtraction;
        }

        private string PrependSeekArguments(string args, string container, ImageFrameOptions frame, bool useTradeoff)
        {
            if (frame.Offset.HasValue)
            {
                args = string.Format(CultureInfo.InvariantCulture, "-ss {0} ", GetTimeParameter(frame.Offset.Value)) + args;
            }

            // The mpegts demuxer cannot seek to keyframes, so we have to let the
            // decoder discard non-keyframes, which may contain corrupted images.
            var seekMpegTs = frame.Offset.HasValue && string.Equals("mpegts", container, StringComparison.OrdinalIgnoreCase);
            if (IsNonKeyFrameSkipRequired(frame.UseIFrame, useTradeoff, seekMpegTs))
            {
                args = "-skip_frame nokey " + args;
            }

            return args;
        }

        private static bool IsNonKeyFrameSkipRequired(bool useIFrame, bool useTradeoff, bool seekMpegTs)
        {
            return useIFrame && (useTradeoff || seekMpegTs);
        }

        private int GetImageExtractionTimeoutMs(bool enableHdrExtraction)
        {
            var timeoutMs = _configurationManager.Configuration.ImageExtractionTimeoutMs;
            if (timeoutMs <= 0)
            {
                timeoutMs = enableHdrExtraction ? DefaultHdrImageExtractionTimeout : DefaultSdrImageExtractionTimeout;
            }

            return timeoutMs;
        }

        private static async Task WaitForImageExtractionAsync(Process process, string inputPath, int timeoutMs)
        {
            try
            {
                await process.WaitForExitAsync(TimeSpan.FromMilliseconds(timeoutMs)).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex)
            {
                process.Kill(true);
                throw new FfmpegException(string.Format(CultureInfo.InvariantCulture, "ffmpeg image extraction timed out for {0} after {1}ms", inputPath, timeoutMs), ex);
            }
        }

        private static bool IsImageExtractionFailed(int? exitCode, FileSystemMetadata file)
        {
            return exitCode > 0 || !file.Exists || file.Length == 0;
        }

        private static string GetThumbnailScaler(Video3DFormat? threedFormat)
        {
            return threedFormat switch
            {
                // hsbs crop width in half,scale to correct size, set the display aspect,crop out any black bars we may have made. Work out the correct height based on the display aspect it will maintain the aspect where -1 in this case (3d) may not.
                Video3DFormat.HalfSideBySide => @"crop=iw/2:ih:0:0,scale=(iw*2):ih,setdar=dar=a,crop=min(iw\,ih*dar):min(ih\,iw/dar):(iw-min(iw\,iw*sar))/2:(ih - min (ih\,ih/sar))/2,setsar=sar=1",
                // fsbs crop width in half,set the display aspect,crop out any black bars we may have made
                Video3DFormat.FullSideBySide => @"crop=iw/2:ih:0:0,setdar=dar=a,crop=min(iw\,ih*dar):min(ih\,iw/dar):(iw-min(iw\,iw*sar))/2:(ih - min (ih\,ih/sar))/2,setsar=sar=1",
                // htab crop height in half,scale to correct size, set the display aspect,crop out any black bars we may have made
                Video3DFormat.HalfTopAndBottom => @"crop=iw:ih/2:0:0,scale=(iw*2):ih),setdar=dar=a,crop=min(iw\,ih*dar):min(ih\,iw/dar):(iw-min(iw\,iw*sar))/2:(ih - min (ih\,ih/sar))/2,setsar=sar=1",
                // ftab crop height in half, set the display aspect,crop out any black bars we may have made
                Video3DFormat.FullTopAndBottom => @"crop=iw:ih/2:0:0,setdar=dar=a,crop=min(iw\,ih*dar):min(ih\,iw/dar):(iw-min(iw\,iw*sar))/2:(ih - min (ih\,ih/sar))/2,setsar=sar=1",
                _ => "scale=round(iw*sar/2)*2:round(ih/2)*2"
            };
        }

        private bool AddHdrTonemapFilter(MediaStream videoStream, List<string> filters)
        {
            // Use SW tonemap on HDR video stream only when the zscale or tonemapx filter is available.
            // Only enable Dolby Vision tonemap when tonemapx is available
            var enableHdrExtraction = false;

            if (videoStream?.VideoRange == VideoRange.HDR)
            {
                if (SupportsFilter("tonemapx"))
                {
                    var peak = videoStream.VideoRangeType == VideoRangeType.DOVI ? "400" : "100";
                    enableHdrExtraction = true;
                    filters.Add($"tonemapx=tonemap=bt2390:desat=0:peak={peak}:t=bt709:m=bt709:p=bt709:format=yuv420p:range=full");
                }
                else if (SupportsFilter("zscale") && videoStream.VideoRangeType != VideoRangeType.DOVI)
                {
                    enableHdrExtraction = true;
                    filters.Add("zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0:peak=100,zscale=t=bt709:m=bt709:out_range=full,format=yuv420p");
                }
            }

            return enableHdrExtraction;
        }

        private static string PrependInputFormat(string args, string container)
        {
            if (!string.IsNullOrWhiteSpace(container))
            {
                var inputFormat = EncodingHelper.GetInputFormat(container);
                if (!string.IsNullOrWhiteSpace(inputFormat))
                {
                    args = "-f " + inputFormat + " " + args;
                }
            }

            return args;
        }

        private readonly record struct ImageStreamSelection(string Container, MediaStream VideoStream, int? ImageStreamIndex);

        private readonly record struct ImageExtractionRequest(MediaSourceInfo MediaSource, bool IsAudio, Video3DFormat? ThreedFormat, TimeSpan? Offset, ImageFormat? TargetFormat);

        private readonly record struct ImageFrameOptions(Video3DFormat? ThreedFormat, TimeSpan? Offset, bool UseIFrame, ImageFormat? TargetFormat, bool IsAudio);
    }
}
