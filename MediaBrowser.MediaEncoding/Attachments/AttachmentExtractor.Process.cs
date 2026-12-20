using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AsyncKeyedLock;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.MediaEncoding.Attachments
{
    /// <content>
    /// Part of the class: the moved members.
    /// </content>
    public sealed partial class AttachmentExtractor
    {
        private async Task<int> RunFfmpegAsync(string processArgs, CancellationToken cancellationToken)
        {
            int exitCode;

            using (var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    Arguments = processArgs,
                    FileName = _mediaEncoder.EncoderPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    ErrorDialog = false
                },
                EnableRaisingEvents = true
            })
            {
                _logger.LogInformation("{File} {Arguments}", process.StartInfo.FileName, process.StartInfo.Arguments);

                process.Start();

                try
                {
                    await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                    exitCode = process.ExitCode;
                }
                catch (OperationCanceledException)
                {
                    process.Kill(true);
                    exitCode = -1;
                }
            }

            return exitCode;
        }

        private bool DeleteOutputOnFailure(string outputPath, int exitCode, bool hasVideoOrAudioStream)
        {
            var failed = false;

            if (exitCode != 0)
            {
                if (hasVideoOrAudioStream || exitCode != 1)
                {
                    failed = true;

                    _logger.LogWarning("Deleting extracted attachment {Path} due to failure: {ExitCode}", outputPath, exitCode);
                    try
                    {
                        if (File.Exists(outputPath))
                        {
                            _fileSystem.DeleteFile(outputPath);
                        }
                    }
                    catch (IOException ex)
                    {
                        _logger.LogError(ex, "Error deleting extracted attachment {Path}", outputPath);
                    }
                }
            }

            return failed;
        }

        private bool DeleteOutputFolderOnFailure(string outputFolder, int exitCode, bool hasVideoOrAudioStream)
        {
            var failed = false;

            if (exitCode != 0)
            {
                if (hasVideoOrAudioStream || exitCode != 1)
                {
                    failed = true;

                    _logger.LogWarning("Deleting extracted attachments {Path} due to failure: {ExitCode}", outputFolder, exitCode);
                    try
                    {
                        Directory.Delete(outputFolder);
                    }
                    catch (IOException ex)
                    {
                        _logger.LogError(ex, "Error deleting extracted attachments {Path}", outputFolder);
                    }
                }
            }

            return failed;
        }

        private static bool IsExtractionFailure(int exitCode, bool hasVideoOrAudioStream)
        {
            return exitCode != 0 && (hasVideoOrAudioStream || exitCode != 1);
        }

        private void ThrowIfExtractionFailed(bool failed, string inputPath, string outputPath)
        {
            if (failed)
            {
                _logger.LogError("ffmpeg attachment extraction failed for {InputPath} to {OutputPath}", inputPath, outputPath);

                throw new InvalidOperationException(
                    string.Format(CultureInfo.InvariantCulture, "ffmpeg attachment extraction failed for {0} to {1}", inputPath, outputPath));
            }

            _logger.LogInformation("ffmpeg attachment extraction completed for {InputPath} to {OutputPath}", inputPath, outputPath);
        }

        private async Task<int> RunFfmpegInFolderAsync(string processArgs, string outputFolder, CancellationToken cancellationToken)
        {
            int exitCode;

            using (var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    Arguments = processArgs,
                    FileName = _mediaEncoder.EncoderPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = outputFolder,
                    ErrorDialog = false
                },
                EnableRaisingEvents = true
            })
            {
                _logger.LogInformation("{File} {Arguments}", process.StartInfo.FileName, process.StartInfo.Arguments);

                process.Start();

                try
                {
                    await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                    exitCode = process.ExitCode;
                }
                catch (OperationCanceledException)
                {
                    process.Kill(true);
                    exitCode = -1;
                }
            }

            return exitCode;
        }
    }
}
