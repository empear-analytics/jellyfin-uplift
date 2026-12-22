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

            var hwAccelChoice = ChooseKeyFrameHwAccel(new HwAccelChoice(allowHwAccel, options), enableKeyFrameOnlyExtraction);
            allowHwAccel = hwAccelChoice.AllowHwAccel;
            options = hwAccelChoice.Options;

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

            inputArg = PrependInputThreads(inputArg, allowHwAccel, threads);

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

        private static string PrependInputThreads(string inputArg, bool allowHwAccel, int? threads)
        {
            if (!allowHwAccel)
            {
                inputArg = "-threads " + threads + " " + inputArg; // HW accel args set a different input thread count, only set if disabled
            }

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

        private static HwAccelChoice ChooseKeyFrameHwAccel(HwAccelChoice current, bool enableKeyFrameOnlyExtraction)
        {
            var allowHwAccel = current.AllowHwAccel;
            var options = current.Options;

            if (allowHwAccel && enableKeyFrameOnlyExtraction)
            {
                var hardwareAccelerationType = options.HardwareAccelerationType;
                var supportsKeyFrameOnly = IsVendorKeyFrameOnlyDecoder(hardwareAccelerationType, options)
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

            return new HwAccelChoice(allowHwAccel, options);
        }

        private static bool IsVendorKeyFrameOnlyDecoder(HardwareAccelerationType hardwareAccelerationType, EncodingOptions options)
        {
            return (hardwareAccelerationType == HardwareAccelerationType.nvenc && options.EnableEnhancedNvdecDecoder)
                   || (hardwareAccelerationType == HardwareAccelerationType.amf && OperatingSystem.IsWindows())
                   || (hardwareAccelerationType == HardwareAccelerationType.qsv && options.PreferSystemNativeHwDecoder);
        }

        private static void ResetStretchedImageHeight(MediaStream imageStream)
        {
            if (HasDimensionsAndAspectRatio(imageStream))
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

        private static bool HasDimensionsAndAspectRatio(MediaStream imageStream)
        {
            return imageStream.Width is not null && imageStream.Height is not null && !string.IsNullOrEmpty(imageStream.AspectRatio);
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
                    var timeoutMs = GetTrickplayTimeoutMs();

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

        private int GetTrickplayTimeoutMs()
        {
            var timeoutMs = _configurationManager.Configuration.ImageExtractionTimeoutMs;
            timeoutMs = timeoutMs <= 0 ? DefaultHdrImageExtractionTimeout : timeoutMs;

            return timeoutMs;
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

        private readonly record struct HwAccelChoice(bool AllowHwAccel, EncodingOptions Options);
    }
}
