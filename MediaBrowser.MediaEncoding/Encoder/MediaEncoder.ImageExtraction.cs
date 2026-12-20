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

            if (frame.Offset.HasValue)
            {
                args = string.Format(CultureInfo.InvariantCulture, "-ss {0} ", GetTimeParameter(frame.Offset.Value)) + args;
            }

            // The mpegts demuxer cannot seek to keyframes, so we have to let the
            // decoder discard non-keyframes, which may contain corrupted images.
            var seekMpegTs = frame.Offset.HasValue && string.Equals("mpegts", selection.Container, StringComparison.OrdinalIgnoreCase);
            if (frame.UseIFrame && (useTradeoff || seekMpegTs))
            {
                args = "-skip_frame nokey " + args;
            }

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

        /// <inheritdoc />
        public async Task<string> ExtractVideoImagesOnIntervalAccelerated(
            string inputFile,
            string container,
            MediaSourceInfo mediaSource,
            MediaStream imageStream,
            int maxWidth,
            TimeSpan interval,
            bool allowHwAccel,
            bool enableHwEncoding,
            int? threads,
            int? qualityScale,
            ProcessPriorityClass? priority,
            bool enableKeyFrameOnlyExtraction,
            EncodingHelper encodingHelper,
            CancellationToken cancellationToken)
        {
            var options = allowHwAccel ? _configurationManager.GetEncodingOptions() : new EncodingOptions();
            threads ??= _threads;

            if (allowHwAccel && enableKeyFrameOnlyExtraction)
            {
                var hardwareAccelerationType = options.HardwareAccelerationType;
                var supportsKeyFrameOnly = (hardwareAccelerationType == HardwareAccelerationType.nvenc && options.EnableEnhancedNvdecDecoder)
                                           || (hardwareAccelerationType == HardwareAccelerationType.amf && OperatingSystem.IsWindows())
                                           || (hardwareAccelerationType == HardwareAccelerationType.qsv && options.PreferSystemNativeHwDecoder)
                                           || hardwareAccelerationType == HardwareAccelerationType.vaapi
                                           || hardwareAccelerationType == HardwareAccelerationType.videotoolbox
                                           || hardwareAccelerationType == HardwareAccelerationType.rkmpp;
                if (!supportsKeyFrameOnly)
                {
                    // Disable hardware acceleration when the hardware decoder does not support keyframe only mode.
                    allowHwAccel = false;
                    options = new EncodingOptions();
                }
            }

            ApplySoftwareOnlyOptions(allowHwAccel, options);

            ResetStretchedImageHeight(imageStream);

            var baseRequest = new BaseEncodingJobOptions { MaxWidth = maxWidth, MaxFramerate = (float)(1.0 / interval.TotalSeconds) };
            var jobState = new EncodingJobInfo(TranscodingJobType.Progressive)
            {
                IsVideoRequest = true,  // must be true for InputVideoHwaccelArgs to return non-empty value
                MediaSource = mediaSource,
                VideoStream = imageStream,
                BaseRequest = baseRequest,  // GetVideoProcessingFilterParam errors if null
                MediaPath = inputFile,
                OutputVideoCodec = "mjpeg"
            };
            var vidEncoder = enableHwEncoding ? encodingHelper.GetVideoEncoder(jobState, options) : jobState.OutputVideoCodec;

            // Get input and filter arguments
            var inputArg = encodingHelper.GetInputArgument(jobState, options, container).Trim();
            if (string.IsNullOrWhiteSpace(inputArg))
            {
                throw new InvalidOperationException("EncodingHelper returned empty input arguments.");
            }

            if (!allowHwAccel)
            {
                inputArg = "-threads " + threads + " " + inputArg; // HW accel args set a different input thread count, only set if disabled
            }

            inputArg = PrependLowPriorityDecodeFlag(inputArg, options);

            inputArg = AppendImageStreamMap(inputArg, mediaSource, imageStream);

            var filterParam = GetValidatedFilterParam(encodingHelper, jobState, options, vidEncoder);

            filterParam = NormalizeNonKeyFramePts(filterParam, imageStream, enableKeyFrameOnlyExtraction);

            try
            {
                return await ExtractVideoImagesOnIntervalInternal(
                    (enableKeyFrameOnlyExtraction ? "-skip_frame nokey " : string.Empty) + inputArg,
                    filterParam,
                    vidEncoder,
                    threads,
                    qualityScale,
                    priority,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (FfmpegException ex)
            {
                if (!enableKeyFrameOnlyExtraction)
                {
                    throw;
                }

                _logger.LogWarning(ex, "I-frame trickplay extraction failed, will attempt standard way. Input: {InputFile}", inputFile);
            }

            return await ExtractVideoImagesOnIntervalInternal(inputArg, filterParam, vidEncoder, threads, qualityScale, priority, cancellationToken).ConfigureAwait(false);
        }

        private static void ApplySoftwareOnlyOptions(bool allowHwAccel, EncodingOptions options)
        {
            // A new EncodingOptions instance must be used as to not disable HW acceleration for all of Jellyfin.
            // Additionally, we must set a few fields without defaults to prevent null pointer exceptions.
            if (!allowHwAccel)
            {
                options.EnableHardwareEncoding = false;
                options.HardwareAccelerationType = HardwareAccelerationType.none;
                options.EnableTonemapping = false;
            }
        }

        private static string GetValidatedFilterParam(EncodingHelper encodingHelper, EncodingJobInfo jobState, EncodingOptions options, string vidEncoder)
        {
            var filterParam = encodingHelper.GetVideoProcessingFilterParam(jobState, options, vidEncoder).Trim();
            if (string.IsNullOrWhiteSpace(filterParam))
            {
                throw new InvalidOperationException("EncodingHelper returned empty or invalid filter parameters.");
            }

            return filterParam;
        }

        private static string AppendImageStreamMap(string inputArg, MediaSourceInfo mediaSource, MediaStream imageStream)
        {
            // Force the video stream, otherwise ffmpeg may pick a cover image.
            var streamIndex = EncodingHelper.FindIndex(mediaSource.MediaStreams, imageStream);
            if (streamIndex < 0)
            {
                throw new InvalidOperationException($"Unable to locate requested stream {imageStream.Title}");
            }

            inputArg += " -map 0:" + streamIndex;

            return inputArg;
        }

        private string PrependLowPriorityDecodeFlag(string inputArg, EncodingOptions options)
        {
            if (options.HardwareAccelerationType == HardwareAccelerationType.videotoolbox && _isLowPriorityHwDecodeSupported)
            {
                // VideoToolbox supports low priority decoding, which is useful for trickplay
                inputArg = "-hwaccel_flags +low_priority " + inputArg;
            }

            return inputArg;
        }

        private static void ResetStretchedImageHeight(MediaStream imageStream)
        {
            if (imageStream.Width is not null && imageStream.Height is not null && !string.IsNullOrEmpty(imageStream.AspectRatio))
            {
                // For hardware trickplay encoders, we need to re-calculate the size because they used fixed scale dimensions
                var darParts = imageStream.AspectRatio.Split(':');
                var (wa, ha) = (double.Parse(darParts[0], CultureInfo.InvariantCulture), double.Parse(darParts[1], CultureInfo.InvariantCulture));
                // When dimension / DAR does not equal to 1:1, then the frames are most likely stored stretched.
                // Note: this might be incorrect for 3D videos as the SAR stored might be per eye instead of per video, but we really can do little about it.
                var shouldResetHeight = Math.Abs((imageStream.Width.Value * ha) - (imageStream.Height.Value * wa)) > .05;
                if (shouldResetHeight)
                {
                    // SAR = DAR * Height / Width
                    // RealHeight = Height / SAR = Height / (DAR * Height / Width) = Width / DAR
                    imageStream.Height = Convert.ToInt32(imageStream.Width.Value * ha / wa);
                }
            }
        }

        private static string NormalizeNonKeyFramePts(string filterParam, MediaStream imageStream, bool enableKeyFrameOnlyExtraction)
        {
            // Normalize invalid PTS from containers for non keyframe only mode
            if (!enableKeyFrameOnlyExtraction)
            {
                var fpsFilterIndex = filterParam.IndexOf("fps=", StringComparison.Ordinal);
                if (fpsFilterIndex >= 0)
                {
                    var inputFrameRate = (imageStream.ReferenceFrameRate.HasValue && imageStream.ReferenceFrameRate > 0)
                        ? imageStream.ReferenceFrameRate.Value : 30;

                    var setPtsFilter = string.Create(CultureInfo.InvariantCulture, $"setpts=N/{inputFrameRate:F3}/TB,");

                    filterParam = filterParam.Insert(fpsFilterIndex, setPtsFilter);
                }
                else
                {
                    throw new InvalidOperationException("EncodingHelper returned invalid filter parameters.");
                }
            }

            return filterParam;
        }

        private async Task<string> ExtractVideoImagesOnIntervalInternal(
            string inputArg,
            string filterParam,
            string vidEncoder,
            int? outputThreads,
            int? qualityScale,
            ProcessPriorityClass? priority,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(inputArg))
            {
                throw new InvalidOperationException("Empty or invalid input argument.");
            }

            var encoderQualityArgument = GetEncoderQualityArgument(vidEncoder, qualityScale);

            // Output arguments
            var targetDirectory = Path.Combine(_configurationManager.ApplicationPaths.TempDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(targetDirectory);
            var outputPath = Path.Combine(targetDirectory, "%08d.jpg");

            // Final command arguments
            var args = string.Format(
                CultureInfo.InvariantCulture,
                "-loglevel error {0} -an -sn {1} -threads {2} -c:v {3} {4}{5}{6}-f {7} \"{8}\"",
                inputArg,
                filterParam,
                outputThreads.GetValueOrDefault(_threads),
                vidEncoder,
                encoderQualityArgument,
                vidEncoder.Contains("videotoolbox", StringComparison.InvariantCultureIgnoreCase) ? "-allow_sw 1 " : string.Empty, // allow_sw fallback for some intel macs
                EncodingHelper.GetVideoSyncOption("0", EncoderVersion).Trim() + " ", // passthrough timestamp
                "image2",
                outputPath);

            // Start ffmpeg process
            var process = CreateFfmpegProcess(args);

            var processDescription = string.Format(CultureInfo.InvariantCulture, "{0} {1}", process.StartInfo.FileName, process.StartInfo.Arguments);
            _logger.LogInformation("Trickplay generation: {ProcessDescription}", processDescription);

            using (var processWrapper = new ProcessWrapper(process, this))
            {
                bool ranToCompletion = false;

                using (await _thumbnailResourcePool.LockAsync(cancellationToken).ConfigureAwait(false))
                {
                    StartProcess(processWrapper);

                    SetTrickplayProcessPriority(processWrapper, priority, processDescription);

                    // Need to give ffmpeg enough time to make all the thumbnails, which could be a while,
                    // but we still need to detect if the process hangs.
                    // Making the assumption that as long as new jpegs are showing up, everything is good.

                    bool isResponsive = true;
                    int lastCount = 0;
                    var timeoutMs = _configurationManager.Configuration.ImageExtractionTimeoutMs;
                    timeoutMs = timeoutMs <= 0 ? DefaultHdrImageExtractionTimeout : timeoutMs;

                    while (isResponsive && !cancellationToken.IsCancellationRequested)
                    {
                        try
                        {
                            await process.WaitForExitAsync(TimeSpan.FromMilliseconds(timeoutMs)).ConfigureAwait(false);

                            ranToCompletion = true;
                            break;
                        }
                        catch (OperationCanceledException)
                        {
                            // We don't actually expect the process to be finished in one timeout span, just that one image has been generated.
                        }

                        var jpegCount = _fileSystem.GetFilePaths(targetDirectory).Count();

                        isResponsive = jpegCount > lastCount;
                        lastCount = jpegCount;
                    }

                    StopTrickplayExtraction(processWrapper, ranToCompletion, isResponsive);
                }

                if (!ranToCompletion || processWrapper.ExitCode != 0)
                {
                    DeleteTrickplayTempDirectory(targetDirectory);

                    throw new FfmpegException(string.Format(CultureInfo.InvariantCulture, "ffmpeg image extraction failed for {0}", processDescription));
                }

                return targetDirectory;
            }
        }

        private static string GetEncoderQualityArgument(string vidEncoder, int? qualityScale)
        {
            // ffmpeg qscale is a value from 1-31, with 1 being best quality and 31 being worst
            // jpeg quality is a value from 0-100, with 0 being worst quality and 100 being best
            var encoderQuality = Math.Clamp(qualityScale ?? 4, 1, 31);
            var encoderQualityOption = "-qscale:v ";

            if (vidEncoder.Contains("vaapi", StringComparison.OrdinalIgnoreCase)
                || vidEncoder.Contains("qsv", StringComparison.OrdinalIgnoreCase))
            {
                // vaapi and qsv's mjpeg encoder use jpeg quality as input, instead of ffmpeg defined qscale
                encoderQuality = 100 - ((encoderQuality - 1) * (100 / 30));
                encoderQualityOption = "-global_quality:v ";
            }

            if (vidEncoder.Contains("videotoolbox", StringComparison.OrdinalIgnoreCase))
            {
                // videotoolbox's mjpeg encoder uses jpeg quality scaled to QP2LAMBDA (118) instead of ffmpeg defined qscale
                encoderQuality = 118 - ((encoderQuality - 1) * (118 / 30));
            }

            if (vidEncoder.Contains("rkmpp", StringComparison.OrdinalIgnoreCase))
            {
                // rkmpp's mjpeg encoder uses jpeg quality as input (max is 99, not 100), instead of ffmpeg defined qscale
                encoderQuality = 99 - ((encoderQuality - 1) * (99 / 30));
                encoderQualityOption = "-qp_init:v ";
            }

            return encoderQualityOption + encoderQuality + " ";
        }

        private void SetTrickplayProcessPriority(ProcessWrapper processWrapper, ProcessPriorityClass? priority, string processDescription)
        {
            // Set process priority
            if (priority.HasValue)
            {
                try
                {
                    processWrapper.Process.PriorityClass = priority.Value;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Unable to set process priority to {Priority} for {Description}", priority.Value, processDescription);
                }
            }
        }

        private void StopTrickplayExtraction(ProcessWrapper processWrapper, bool ranToCompletion, bool isResponsive)
        {
            if (!ranToCompletion)
            {
                if (!isResponsive)
                {
                    _logger.LogInformation("Trickplay process unresponsive.");
                }

                _logger.LogInformation("Stopping trickplay extraction.");
                StopProcess(processWrapper, 1000);
            }
        }

        private void DeleteTrickplayTempDirectory(string targetDirectory)
        {
            // Cleanup temp folder here, because the targetDirectory is not returned and the cleanup for failed ffmpeg process is not possible for caller.
            // Ideally the ffmpeg should not write any files if it fails, but it seems like it is not guaranteed.
            try
            {
                Directory.Delete(targetDirectory, true);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Failed to delete ffmpeg temp directory {TargetDirectory}", targetDirectory);
            }
        }

        private readonly record struct ImageStreamSelection(string Container, MediaStream VideoStream, int? ImageStreamIndex);

        private readonly record struct ImageExtractionRequest(MediaSourceInfo MediaSource, bool IsAudio, Video3DFormat? ThreedFormat, TimeSpan? Offset, ImageFormat? TargetFormat);

        private readonly record struct ImageFrameOptions(Video3DFormat? ThreedFormat, TimeSpan? Offset, bool UseIFrame, ImageFormat? TargetFormat, bool IsAudio);
    }
}
