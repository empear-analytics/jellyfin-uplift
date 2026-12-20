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
        private async Task ExtractAllAttachmentsIndividuallyInternal(
            string inputFile,
            MediaSourceInfo mediaSource,
            CancellationToken cancellationToken)
        {
            var inputPath = _mediaEncoder.GetInputArgument(inputFile, mediaSource);

            ArgumentException.ThrowIfNullOrEmpty(inputPath);

            var outputFolder = _pathManager.GetAttachmentFolderPath(mediaSource.Id);
            if (outputFolder is null)
            {
                _logger.LogDebug("Skipping attachment extraction for input {InputFile}: MediaSource Id is not a GUID.", inputFile);
                return;
            }

            using (await _semaphoreLocks.LockAsync(outputFolder, cancellationToken).ConfigureAwait(false))
            {
                Directory.CreateDirectory(outputFolder);

                var dumpArgs = new StringBuilder();
                var missingPaths = new List<string>();
                foreach (var attachment in mediaSource.MediaAttachments)
                {
                    AddMissingAttachmentDump(attachment, mediaSource, dumpArgs, missingPaths);
                }

                if (missingPaths.Count == 0)
                {
                    // Skip extraction if all files already exist
                    return;
                }

                var hasVideoOrAudioStream = mediaSource.MediaStreams
                    .Any(s => s.Type == MediaStreamType.Video || s.Type == MediaStreamType.Audio);
                var processArgs = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}{1} -i {2} {3}",
                    dumpArgs,
                    inputPath.EndsWith(".concat\"", StringComparison.OrdinalIgnoreCase) ? "-f concat -safe 0" : string.Empty,
                    inputPath,
                    hasVideoOrAudioStream ? "-t 0 -f null null" : string.Empty);

                var exitCode = await RunFfmpegAsync(processArgs, cancellationToken).ConfigureAwait(false);

                var failed = false;

                if (IsExtractionFailure(exitCode, hasVideoOrAudioStream))
                {
                    failed = true;

                    DeleteExtractedAttachments(missingPaths);
                }

                if (!failed && missingPaths.Exists(p => !File.Exists(p)))
                {
                    failed = true;
                }

                if (failed)
                {
                    _logger.LogError("ffmpeg attachment extraction failed for {InputPath} to {OutputPath}", inputPath, outputFolder);

                    throw new InvalidOperationException(
                        string.Format(CultureInfo.InvariantCulture, "ffmpeg attachment extraction failed for {0} to {1}", inputPath, outputFolder));
                }

                _logger.LogInformation("ffmpeg attachment extraction completed for {InputPath} to {OutputPath}", inputPath, outputFolder);
            }
        }

        private void AddMissingAttachmentDump(MediaAttachment attachment, MediaSourceInfo mediaSource, StringBuilder dumpArgs, List<string> missingPaths)
        {
            if (string.Equals(attachment.Codec, "mjpeg", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var indexName = attachment.Index.ToString(CultureInfo.InvariantCulture);
            var attachmentPath = _pathManager.GetAttachmentPath(mediaSource.Id, attachment.FileName ?? indexName)
                                 ?? _pathManager.GetAttachmentPath(mediaSource.Id, indexName)!;
            if (File.Exists(attachmentPath))
            {
                return;
            }

            dumpArgs.AppendFormat(
                CultureInfo.InvariantCulture,
                "-dump_attachment:{0} \"{1}\" ",
                attachment.Index,
                attachmentPath.EscapeProcessArgument());
            missingPaths.Add(attachmentPath);
        }

        private void DeleteExtractedAttachments(List<string> missingPaths)
        {
            foreach (var path in missingPaths)
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                try
                {
                    _fileSystem.DeleteFile(path);
                }
                catch (IOException ex)
                {
                    _logger.LogError(ex, "Error deleting extracted attachment {Path}", path);
                }
            }
        }

        private async Task ExtractAllAttachmentsInternal(
            string inputFile,
            MediaSourceInfo mediaSource,
            CancellationToken cancellationToken)
        {
            var inputPath = _mediaEncoder.GetInputArgument(inputFile, mediaSource);

            ArgumentException.ThrowIfNullOrEmpty(inputPath);

            var outputFolder = _pathManager.GetAttachmentFolderPath(mediaSource.Id);
            if (outputFolder is null)
            {
                _logger.LogDebug("Skipping attachment extraction for input {InputFile}: MediaSource Id is not a GUID.", inputFile);
                return;
            }

            using (await _semaphoreLocks.LockAsync(outputFolder, cancellationToken).ConfigureAwait(false))
            {
                var directory = Directory.CreateDirectory(outputFolder);
                var fileNames = directory.GetFiles("*", SearchOption.TopDirectoryOnly).Select(f => f.Name).ToHashSet();
                var missingFiles = mediaSource.MediaAttachments.Where(a => a.FileName is not null && !fileNames.Contains(a.FileName) && !string.Equals(a.Codec, "mjpeg", StringComparison.OrdinalIgnoreCase));
                if (!missingFiles.Any())
                {
                    // Skip extraction if all files already exist
                    return;
                }

                // Files without video/audio streams (e.g. MKS subtitle files) don't need a dummy
                // output since there are no streams to process. Omit "-t 0 -f null null" so ffmpeg
                // doesn't fail trying to open an output with no streams. It will exit with code 1
                // ("at least one output file must be specified") which is expected and harmless
                // since we only need the -dump_attachment side effect.
                var hasVideoOrAudioStream = mediaSource.MediaStreams
                    .Any(s => s.Type == MediaStreamType.Video || s.Type == MediaStreamType.Audio);
                var processArgs = string.Format(
                    CultureInfo.InvariantCulture,
                    "-dump_attachment:t \"\" -y {0} -i {1} {2}",
                    inputPath.EndsWith(".concat\"", StringComparison.OrdinalIgnoreCase) ? "-f concat -safe 0" : string.Empty,
                    inputPath,
                    hasVideoOrAudioStream ? "-t 0 -f null null" : string.Empty);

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

                var failed = DeleteOutputFolderOnFailure(outputFolder, exitCode, hasVideoOrAudioStream);

                if (!failed && !Directory.Exists(outputFolder))
                {
                    failed = true;
                }

                if (failed)
                {
                    _logger.LogError("ffmpeg attachment extraction failed for {InputPath} to {OutputPath}", inputPath, outputFolder);

                    throw new InvalidOperationException(
                        string.Format(CultureInfo.InvariantCulture, "ffmpeg attachment extraction failed for {0} to {1}", inputPath, outputFolder));
                }

                _logger.LogInformation("ffmpeg attachment extraction completed for {InputPath} to {OutputPath}", inputPath, outputFolder);
            }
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
    }
}
