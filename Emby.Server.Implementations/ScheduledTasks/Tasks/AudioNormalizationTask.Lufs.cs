using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.ScheduledTasks.Tasks;

public partial class AudioNormalizationTask
{
    private async Task CalculateTrackLufsAsync(BaseItem t, List<BaseItem> toSaveDbItems, CancellationToken cancellationToken)
    {
        if (IsTrackWithoutLufs(t))
        {
            t.LUFS = await CalculateLUFSAsync(
                string.Format(CultureInfo.InvariantCulture, "-i \"{0}\"", t.Path.EscapeProcessArgument()),
                false,
                cancellationToken).ConfigureAwait(false);
            toSaveDbItems.Add(t);
        }
    }

    private async Task CalculateAlbumLufsAsync(BaseItem a, List<BaseItem> toSaveDbItems, CancellationToken cancellationToken)
    {
        if (!a.NormalizationGain.HasValue && !a.LUFS.HasValue)
        {
            // Album gain
            var albumTracks = ((MusicAlbum)a).Tracks.Where(x => x.IsFileProtocol).ToList();

            // Skip albums that don't have multiple tracks, album gain is useless here
            if (albumTracks.Count > 1)
            {
                _logger.LogInformation("Calculating LUFS for album: {Album} with id: {Id}", a.Name, a.Id);
                var tempDir = _applicationPaths.TempDirectory;
                Directory.CreateDirectory(tempDir);
                var tempFile = Path.Join(tempDir, a.Id + ".concat");
                var inputLines = albumTracks.Select(x => string.Format(CultureInfo.InvariantCulture, "file '{0}'", x.Path.Replace("'", @"'\''", StringComparison.Ordinal)));
                await File.WriteAllLinesAsync(tempFile, inputLines, cancellationToken).ConfigureAwait(false);
                try
                {
                    a.LUFS = await CalculateLUFSAsync(
                        string.Format(CultureInfo.InvariantCulture, "-f concat -safe 0 -i \"{0}\"", tempFile),
                        OperatingSystem.IsWindows(), // Wait for process to exit on Windows before we try deleting the concat file
                        cancellationToken).ConfigureAwait(false);
                    toSaveDbItems.Add(a);
                }
                finally
                {
                    try
                    {
                        File.Delete(tempFile);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to delete concat file: {FileName}.", tempFile);
                    }
                }
            }
        }
    }

    private long SaveItemsWhenIntervalElapsed(List<BaseItem> toSaveDbItems, long startDbSaveInterval, CancellationToken cancellationToken)
    {
        if (Stopwatch.GetElapsedTime(startDbSaveInterval) > _dbSaveInterval)
        {
            if (toSaveDbItems.Count > 1)
            {
                _persistenceService.SaveItems(toSaveDbItems, cancellationToken);
                toSaveDbItems.Clear();
            }

            startDbSaveInterval = Stopwatch.GetTimestamp();
        }

        return startDbSaveInterval;
    }

    private async Task<float?> CalculateLUFSAsync(string inputArgs, bool waitForExit, CancellationToken cancellationToken)
    {
        var args = $"-hide_banner {inputArgs} -af ebur128=framelog=verbose -f null -";

        using (var process = new Process()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _mediaEncoder.EncoderPath,
                Arguments = args,
                StandardErrorEncoding = Encoding.UTF8,
                RedirectStandardError = true
            },
        })
        {
            _logger.LogDebug("Starting ffmpeg with arguments: {Arguments}", args);
            try
            {
                process.Start();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error starting ffmpeg with arguments: {Arguments}", args);
                return null;
            }

            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error setting ffmpeg process priority");
            }

            using var reader = process.StandardError;
            var lufs = await ReadLufsAsync(reader, cancellationToken).ConfigureAwait(false);

            if (lufs is null)
            {
                _logger.LogError("Failed to find LUFS value in output");
            }

            if (waitForExit)
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }

            return lufs;
        }
    }

    private static async Task<float?> ReadLufsAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        float? lufs = null;
        var foundLufs = false;
        await foreach (var line in reader.ReadAllLinesAsync(cancellationToken).ConfigureAwait(false))
        {
            if (foundLufs)
            {
                continue;
            }

            Match match = LUFSRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            lufs = float.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture.NumberFormat);
            foundLufs = true;
        }

        return lufs;
    }

    private static bool IsTrackWithoutLufs(BaseItem t)
    {
        return !t.NormalizationGain.HasValue && !t.LUFS.HasValue && t.IsFileProtocol;
    }
}
