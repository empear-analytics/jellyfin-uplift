using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AsyncKeyedLock;
using J2N.Collections.Generic.Extensions;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Implementations.Trickplay;

/// <summary>
/// ITrickplayManager implementation.
/// </summary>
public partial class TrickplayManager : ITrickplayManager
{
    private readonly ILogger<TrickplayManager> _logger;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IFileSystem _fileSystem;
    private readonly EncodingHelper _encodingHelper;
    private readonly IServerConfigurationManager _config;
    private readonly IImageEncoder _imageEncoder;
    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly IApplicationPaths _appPaths;
    private readonly IPathManager _pathManager;

    private static readonly AsyncNonKeyedLocker _resourcePool = new(1);
    private static readonly string[] _trickplayImgExtensions = [".jpg"];

    /// <summary>
    /// Initializes a new instance of the <see cref="TrickplayManager"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="mediaEncoder">The media encoder.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="encodingHelper">The encoding helper.</param>
    /// <param name="config">The server configuration manager.</param>
    /// <param name="imageEncoder">The image encoder.</param>
    /// <param name="dbProvider">The database provider.</param>
    /// <param name="appPaths">The application paths.</param>
    /// <param name="pathManager">The path manager.</param>
    public TrickplayManager(
        ILogger<TrickplayManager> logger,
        IMediaEncoder mediaEncoder,
        IFileSystem fileSystem,
        EncodingHelper encodingHelper,
        IServerConfigurationManager config,
        IImageEncoder imageEncoder,
        IDbContextFactory<JellyfinDbContext> dbProvider,
        IApplicationPaths appPaths,
        IPathManager pathManager)
    {
        _logger = logger;
        _mediaEncoder = mediaEncoder;
        _fileSystem = fileSystem;
        _encodingHelper = encodingHelper;
        _config = config;
        _imageEncoder = imageEncoder;
        _dbProvider = dbProvider;
        _appPaths = appPaths;
        _pathManager = pathManager;
    }

    /// <inheritdoc />
    public async Task MoveGeneratedTrickplayDataAsync(Video video, LibraryOptions libraryOptions, CancellationToken cancellationToken)
    {
        var options = _config.Configuration.TrickplayOptions;
        if (IsTrickplayExtractionUnavailable(libraryOptions, video, options))
        {
            return;
        }

        var existingTrickplayResolutions = await GetTrickplayResolutions(video.Id).ConfigureAwait(false);
        foreach (var resolution in existingTrickplayResolutions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existingResolution = resolution.Key;
            var tileWidth = resolution.Value.TileWidth;
            var tileHeight = resolution.Value.TileHeight;
            var shouldBeSavedWithMedia = libraryOptions is not null && libraryOptions.SaveTrickplayWithMedia;
            var localOutputDir = new DirectoryInfo(GetTrickplayDirectory(video, tileWidth, tileHeight, existingResolution, false));
            var mediaOutputDir = new DirectoryInfo(GetTrickplayDirectory(video, tileWidth, tileHeight, existingResolution, true));
            if (shouldBeSavedWithMedia && localOutputDir.Exists)
            {
                MoveTrickplayImages(video, localOutputDir, mediaOutputDir);
            }
            else if (!shouldBeSavedWithMedia && mediaOutputDir.Exists)
            {
                MoveTrickplayImages(video, mediaOutputDir, localOutputDir);
            }
        }
    }

    private bool IsTrickplayExtractionUnavailable(LibraryOptions libraryOptions, Video video, TrickplayOptions options)
    {
        return libraryOptions is null || !libraryOptions.EnableTrickplayImageExtraction || !CanGenerateTrickplay(video, options.Interval);
    }

    private void MoveTrickplayImages(Video video, DirectoryInfo sourceDir, DirectoryInfo destinationDir)
    {
        var sourceDirFiles = sourceDir.EnumerateFiles();
        var destinationDirExists = destinationDir.Exists;
        if (IsDestinationReadyForMove(sourceDirFiles, destinationDir, destinationDirExists))
        {
            MoveContent(sourceDir.FullName, destinationDir.FullName);
            _logger.LogInformation("Moved trickplay images for {ItemName} to {Location}", video.Name, destinationDir);
        }
    }

    private static bool IsDestinationReadyForMove(IEnumerable<FileInfo> sourceDirFiles, DirectoryInfo destinationDir, bool destinationDirExists)
    {
        return sourceDirFiles.Any() && ((destinationDirExists && destinationDir.EnumerateFiles().Any()) || !destinationDirExists);
    }

    private void MoveContent(string sourceFolder, string destinationFolder)
    {
        _fileSystem.MoveDirectory(sourceFolder, destinationFolder);
        var parent = Directory.GetParent(sourceFolder);
        if (parent is not null)
        {
            var parentContent = parent.EnumerateDirectories();
            if (!parentContent.Any())
            {
                parent.Delete();
            }
        }
    }

    private List<int> FindOrphanedTrickplayWidths(Video video, Dictionary<int, TrickplayInfo> existing, CancellationToken cancellationToken)
    {
        var orphanedWidths = new List<int>();
        foreach (var (width, info) in existing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var localDir = GetTrickplayDirectory(video, info.TileWidth, info.TileHeight, info.Width, false);
            var mediaDir = GetTrickplayDirectory(video, info.TileWidth, info.TileHeight, info.Width, true);
            if (!HasTrickplayTiles(localDir) && !HasTrickplayTiles(mediaDir))
            {
                orphanedWidths.Add(width);
            }
        }

        return orphanedWidths;
    }

    private async Task RemoveOrphanedTrickplayAsync(Video video, List<int> orphanedWidths, Dictionary<int, TrickplayInfo> existing, CancellationToken cancellationToken)
    {
        if (orphanedWidths.Count > 0)
        {
            var dbContext = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using (dbContext.ConfigureAwait(false))
            {
                await dbContext.TrickplayInfos
                    .Where(i => i.ItemId.Equals(video.Id) && orphanedWidths.Contains(i.Width))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            foreach (var width in orphanedWidths)
            {
                _logger.LogInformation("Removed orphaned trickplay DB entry width={Width} for {Path}", width, video.Path);
                existing.Remove(width);
            }
        }
    }

    private async Task DiscoverExistingTrickplayAsync(Video video, bool saveWithMedia, CancellationToken cancellationToken)
    {
        var options = _config.Configuration.TrickplayOptions;
        var existing = await GetTrickplayResolutions(video.Id).ConfigureAwait(false);

        // Remove DB rows whose on-disk folder no longer exists in either possible location.
        // Checking both locations avoids dropping rows mid-`SaveTrickplayWithMedia` migration.
        var orphanedWidths = FindOrphanedTrickplayWidths(video, existing, cancellationToken);

        await RemoveOrphanedTrickplayAsync(video, orphanedWidths, existing, cancellationToken).ConfigureAwait(false);

        var trickplayDirectory = _pathManager.GetTrickplayDirectory(video, saveWithMedia);
        if (!Directory.Exists(trickplayDirectory))
        {
            return;
        }

        foreach (var subdir in new DirectoryInfo(trickplayDirectory).EnumerateDirectories())
        {
            cancellationToken.ThrowIfCancellationRequested();

            await DiscoverTrickplaySubdirectoryAsync(subdir, video, options, existing).ConfigureAwait(false);
        }
    }

    private async Task DiscoverTrickplaySubdirectoryAsync(DirectoryInfo subdir, Video video, TrickplayOptions options, Dictionary<int, TrickplayInfo> existing)
    {
        var match = TrickplaySubdirRegex().Match(subdir.Name);
        if (!match.Success)
        {
            return;
        }

        var width = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var tileWidth = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var tileHeight = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);

        if (existing.ContainsKey(width))
        {
            return;
        }

        var tiles = subdir.GetFiles("*.jpg")
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();
        if (tiles.Length == 0)
        {
            return;
        }

        // The encoder pads the last tile to a full TileWidth*TileHeight grid, so the real
        // thumbnail count cannot be read from tile dimensions. Instead, bound the count from
        // the tile count and per-tile capacity, then pick an interval consistent with the
        // video runtime - snapping to the server's configured interval when it fits.
        var thumbsPerTile = tileWidth * tileHeight;
        var maxThumbs = tiles.Length * thumbsPerTile;
        var minThumbs = tiles.Length > 1 ? ((tiles.Length - 1) * thumbsPerTile) + 1 : 1;

        var discovered = ComputeDiscoveredThumbnails(video, options, maxThumbs, minThumbs);
        var interval = discovered.Interval;
        var thumbnailCount = discovered.ThumbnailCount;

        var firstSize = _imageEncoder.GetImageSize(tiles[0].FullName);
        var thumbPxH = Math.Max(1, (int)Math.Ceiling((double)firstSize.Height / tileHeight));

        var info = new TrickplayInfo
        {
            ItemId = video.Id,
            Width = width,
            Interval = interval,
            TileWidth = tileWidth,
            TileHeight = tileHeight,
            ThumbnailCount = thumbnailCount,
            Height = thumbPxH,
            Bandwidth = 0,
        };

        foreach (var tile in tiles)
        {
            var bitrate = (int)Math.Ceiling((decimal)tile.Length * 8 / tileWidth / tileHeight / (interval / 1000m));
            info.Bandwidth = Math.Max(info.Bandwidth, bitrate);
        }

        await SaveTrickplayInfo(info).ConfigureAwait(false);
        _logger.LogInformation(
            "Discovered existing trickplay {Width} - {TileWidth}x{TileHeight} ({ThumbnailCount} thumbnails, {Interval}ms interval) for {Path}",
            width,
            tileWidth,
            tileHeight,
            thumbnailCount,
            interval,
            video.Path);
    }

    private static DiscoveredThumbnails ComputeDiscoveredThumbnails(Video video, TrickplayOptions options, int maxThumbs, int minThumbs)
    {
        int interval;
        int thumbnailCount;
        if (video.RunTimeTicks is long ticks)
        {
            var runtimeMs = ticks / TimeSpan.TicksPerMillisecond;
            var minInterval = Math.Max(1000L, (long)Math.Ceiling(runtimeMs / (double)maxThumbs));
            var maxInterval = Math.Max(minInterval, (long)Math.Floor(runtimeMs / (double)minThumbs));

            if (options.Interval >= minInterval && options.Interval <= maxInterval)
            {
                interval = options.Interval;
            }
            else
            {
                var midpoint = (minInterval + maxInterval) / 2.0;
                var snapped = (long)Math.Round(midpoint / 1000d) * 1000L;
                interval = (int)Math.Clamp(snapped, minInterval, maxInterval);
            }

            thumbnailCount = Math.Clamp(
                (int)Math.Round(runtimeMs / (double)interval),
                minThumbs,
                maxThumbs);
        }
        else
        {
            interval = Math.Max(1000, options.Interval);
            thumbnailCount = maxThumbs;
        }

        return new DiscoveredThumbnails(interval, thumbnailCount);
    }

    /// <inheritdoc />
    public async Task RefreshTrickplayDataAsync(Video video, bool replace, LibraryOptions libraryOptions, CancellationToken cancellationToken)
    {
        var options = _config.Configuration.TrickplayOptions;
        if (!CanGenerateTrickplay(video, options.Interval) || libraryOptions is null)
        {
            return;
        }

        var saveWithMedia = libraryOptions.SaveTrickplayWithMedia;

        // Catalog any existing trickplay folders on disk before any prune/generate. This picks up
        // user-placed files even when their (width, tile dims) don't match the server's configured values.
        if (!replace)
        {
            await DiscoverExistingTrickplayAsync(video, saveWithMedia, cancellationToken).ConfigureAwait(false);
        }

        var dbContext = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            var trickplayDirectory = _pathManager.GetTrickplayDirectory(video, saveWithMedia);

            // When extraction is disabled and files live next to media, treat them as user-managed:
            // discovery above already catalogued whatever is on disk, leave it alone.
            if (IsUserManagedTrickplay(libraryOptions, replace, saveWithMedia))
            {
                return;
            }

            var cleanup = new TrickplayCleanup(libraryOptions, video, trickplayDirectory, replace);
            if (await PruneExistingTrickplayAsync(dbContext, cleanup, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            _logger.LogDebug("Trickplay refresh for {ItemId} (replace existing: {Replace})", video.Id, replace);

            EnsureMinimumTrickplayInterval(options);

            foreach (var width in options.WidthResolutions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RefreshTrickplayDataInternal(
                    video,
                    new TrickplayRefreshSettings(replace, width, options, saveWithMedia),
                    cancellationToken).ConfigureAwait(false);
            }

            // Cleanup old trickplay files
            if (Directory.Exists(trickplayDirectory))
            {
                var existingFolders = Directory.GetDirectories(trickplayDirectory);
                var trickplayInfos = await dbContext.TrickplayInfos
                        .AsNoTracking()
                        .Where(i => i.ItemId.Equals(video.Id))
                        .ToListAsync(cancellationToken)
                        .ConfigureAwait(false);
                var expectedFolders = trickplayInfos.Select(i => GetTrickplayDirectory(video, i.TileWidth, i.TileHeight, i.Width, saveWithMedia));
                var foldersToRemove = existingFolders.Except(expectedFolders);
                RemoveTrickplayFolders(video, foldersToRemove);
            }
        }
    }

    private async Task<bool> PruneExistingTrickplayAsync(JellyfinDbContext dbContext, TrickplayCleanup cleanup, CancellationToken cancellationToken)
    {
        var video = cleanup.Video;
        if (!cleanup.LibraryOptions.EnableTrickplayImageExtraction || cleanup.Replace)
        {
            // Prune existing data
            ClearTrickplayDirectory(cleanup.TrickplayDirectory);

            await dbContext.TrickplayInfos
                    .Where(i => i.ItemId.Equals(video.Id))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);

            if (!cleanup.Replace)
            {
                return true;
            }
        }

        return false;
    }

    private void EnsureMinimumTrickplayInterval(TrickplayOptions options)
    {
        if (options.Interval < 1000)
        {
            _logger.LogWarning("Trickplay image interval {Interval} is too small, reset to the minimum valid value of 1000", options.Interval);
            options.Interval = 1000;
        }
    }

    private static bool IsUserManagedTrickplay(LibraryOptions libraryOptions, bool replace, bool saveWithMedia)
    {
        return !libraryOptions.EnableTrickplayImageExtraction && !replace && saveWithMedia;
    }

    private void ClearTrickplayDirectory(string trickplayDirectory)
    {
        if (Directory.Exists(trickplayDirectory))
        {
            try
            {
                Directory.Delete(trickplayDirectory, true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Unable to clear trickplay directory: {Directory}: {Exception}", trickplayDirectory, ex);
            }
        }
    }

    private int GetActualTrickplayWidth(MediaSourceInfo mediaSource, int width)
    {
        // The width has to be even, otherwise a lot of filters will not be able to sample it
        var actualWidth = 2 * (width / 2);

        // Force using the video width when the trickplay setting has a too large width
        if (mediaSource.VideoStream.Width is not null && mediaSource.VideoStream.Width < width)
        {
            _logger.LogWarning("Video width {VideoWidth} is smaller than trickplay setting {TrickPlayWidth}, using video width for thumbnails", mediaSource.VideoStream.Width, width);
            actualWidth = 2 * ((int)mediaSource.VideoStream.Width / 2);
        }

        return actualWidth;
    }

    private void VerifyTrickplayDirectoryWritable(bool saveWithMedia, DirectoryInfo outputDir)
    {
        // Checks for write permission before generating images
        if (saveWithMedia)
        {
            _logger.LogDebug("Verifying write permission in media directory {OutputDir}", outputDir);
            Directory.CreateDirectory(outputDir.FullName);
            FileHelper.CreateEmpty(Path.Combine(outputDir.FullName, ".jellyfin-trickplay"));
        }
    }

    private void RemoveTrickplayFolders(Video video, IEnumerable<string> foldersToRemove)
    {
        foreach (var folder in foldersToRemove)
        {
            try
            {
                _logger.LogWarning("Pruning trickplay files for {Item}", video.Path);
                Directory.Delete(folder, true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Unable to remove trickplay directory: {Directory}: {Exception}", folder, ex);
            }
        }
    }

    private async Task<bool> ImportExistingTrickplayAsync(Video video, TrickplayRefreshSettings refresh, int actualWidth, DirectoryInfo outputDir)
    {
        if (!refresh.Replace && outputDir.Exists)
        {
            var existingFiles = outputDir.GetFiles();
            if (existingFiles.Length > 0)
            {
                var hasTrickplayResolution = await HasTrickplayResolutionAsync(video.Id, actualWidth).ConfigureAwait(false);
                if (hasTrickplayResolution)
                {
                    _logger.LogDebug("Found existing trickplay files for {ItemId}.", video.Id);
                    return true;
                }

                // Import tiles
                await ImportExistingTrickplayTilesAsync(video, refresh.Width, refresh.Options, existingFiles).ConfigureAwait(false);

                _logger.LogDebug("Imported existing trickplay files for {ItemId}.", video.Id);
                return true;
            }
        }

        return false;
    }

    private async Task RefreshTrickplayDataInternal(
        Video video,
        TrickplayRefreshSettings refresh,
        CancellationToken cancellationToken)
    {
        var imgTempDir = string.Empty;

        using (await _resourcePool.LockAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                // Extract images
                // Note: Media sources under parent items exist as their own video/item as well. Only use this video stream for trickplay.
                var mediaSource = video.GetMediaSources(false).FirstOrDefault(source => Guid.Parse(source.Id).Equals(video.Id));

                if (mediaSource is null)
                {
                    _logger.LogDebug("Found no matching media source for item {ItemId}", video.Id);
                    return;
                }

                var mediaPath = mediaSource.Path;
                if (IsUnusableTrickplayMedia(video, mediaPath))
                {
                    return;
                }

                var actualWidth = GetActualTrickplayWidth(mediaSource, refresh.Width);

                var tileWidth = refresh.Options.TileWidth;
                var tileHeight = refresh.Options.TileHeight;
                var outputDir = new DirectoryInfo(GetTrickplayDirectory(video, tileWidth, tileHeight, actualWidth, refresh.SaveWithMedia));

                // Import existing trickplay tiles
                if (await ImportExistingTrickplayAsync(video, refresh, actualWidth, outputDir).ConfigureAwait(false))
                {
                    return;
                }

                // Generate trickplay tiles
                var mediaStream = mediaSource.VideoStream;
                var container = mediaSource.Container;

                VerifyTrickplayDirectoryWritable(refresh.SaveWithMedia, outputDir);

                _logger.LogInformation("Creating trickplay files at {Width} width, for {Path} [ID: {ItemId}]", actualWidth, mediaPath, video.Id);
                imgTempDir = await _mediaEncoder.ExtractVideoImagesOnIntervalAccelerated(
                    mediaPath,
                    container,
                    mediaSource,
                    mediaStream,
                    actualWidth,
                    TimeSpan.FromMilliseconds(refresh.Options.Interval),
                    refresh.Options.EnableHwAcceleration,
                    refresh.Options.EnableHwEncoding,
                    refresh.Options.ProcessThreads,
                    refresh.Options.Qscale,
                    refresh.Options.ProcessPriority,
                    refresh.Options.EnableKeyFrameOnlyExtraction,
                    _encodingHelper,
                    cancellationToken).ConfigureAwait(false);

                if (string.IsNullOrEmpty(imgTempDir) || !Directory.Exists(imgTempDir))
                {
                    throw new InvalidOperationException("Null or invalid directory from media encoder.");
                }

                var images = GetTrickplayImagePaths(imgTempDir);

                // Create tiles
                var trickplayInfo = CreateTiles(images, actualWidth, refresh.Options, outputDir.FullName);

                // Save tiles info
                await SaveGeneratedTrickplayInfoAsync(video, trickplayInfo, mediaPath, outputDir).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating trickplay images.");
            }
            finally
            {
                if (!string.IsNullOrEmpty(imgTempDir))
                {
                    Directory.Delete(imgTempDir, true);
                }
            }
        }
    }

    private List<string> GetTrickplayImagePaths(string imgTempDir)
    {
        return _fileSystem.GetFiles(imgTempDir, _trickplayImgExtensions, false, false)
            .Select(i => i.FullName)
            .OrderBy(i => i)
            .ToList();
    }

    private bool IsUnusableTrickplayMedia(Video video, string mediaPath)
    {
        if (!File.Exists(mediaPath))
        {
            _logger.LogWarning("Media not found at {Path} for item {ItemID}", mediaPath, video.Id);
            return true;
        }

        // We support video backdrops, but we should not generate trickplay images for them
        var parentDirectory = Directory.GetParent(video.Path);
        if (parentDirectory is not null && string.Equals(parentDirectory.Name, "backdrops", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogDebug("Ignoring backdrop media found at {Path} for item {ItemID}", video.Path, video.Id);
            return true;
        }

        return false;
    }

    private async Task ImportExistingTrickplayTilesAsync(Video video, int width, TrickplayOptions options, FileInfo[] existingFiles)
    {
        var localTrickplayInfo = new TrickplayInfo
        {
            ItemId = video.Id,
            Width = width,
            Interval = options.Interval,
            TileWidth = options.TileWidth,
            TileHeight = options.TileHeight,
            ThumbnailCount = existingFiles.Length,
            Height = 0,
            Bandwidth = 0
        };

        foreach (var tile in existingFiles)
        {
            var image = _imageEncoder.GetImageSize(tile.FullName);
            localTrickplayInfo.Height = Math.Max(localTrickplayInfo.Height, (int)Math.Ceiling((double)image.Height / localTrickplayInfo.TileHeight));
            var bitrate = (int)Math.Ceiling((decimal)tile.Length * 8 / localTrickplayInfo.TileWidth / localTrickplayInfo.TileHeight / (localTrickplayInfo.Interval / 1000));
            localTrickplayInfo.Bandwidth = Math.Max(localTrickplayInfo.Bandwidth, bitrate);
        }

        await SaveTrickplayInfo(localTrickplayInfo).ConfigureAwait(false);
    }

    private async Task SaveGeneratedTrickplayInfoAsync(Video video, TrickplayInfo trickplayInfo, string mediaPath, DirectoryInfo outputDir)
    {
        try
        {
            if (trickplayInfo is not null)
            {
                trickplayInfo.ItemId = video.Id;
                await SaveTrickplayInfo(trickplayInfo).ConfigureAwait(false);

                _logger.LogInformation("Finished creation of trickplay files for {0}", mediaPath);
            }
            else
            {
                throw new InvalidOperationException("Null trickplay tiles info from CreateTiles.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while saving trickplay tiles info.");

            // Make sure no files stay in metadata folders on failure
            // if tiles info wasn't saved.
            outputDir.Delete(true);
        }
    }

    /// <inheritdoc />
    public TrickplayInfo CreateTiles(IReadOnlyList<string> images, int width, TrickplayOptions options, string outputDir)
    {
        if (images.Count == 0)
        {
            throw new ArgumentException("Can't create trickplay from 0 images.");
        }

        var workDir = Path.Combine(_appPaths.TempDirectory, "trickplay_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            var trickplayInfo = new TrickplayInfo
            {
                Width = width,
                Interval = options.Interval,
                TileWidth = options.TileWidth,
                TileHeight = options.TileHeight,
                ThumbnailCount = images.Count,
                // Set during image generation
                Height = 0,
                Bandwidth = 0
            };

            /*
             * Generate trickplay tiles from sets of thumbnails
             */
            var imageOptions = new ImageCollageOptions
            {
                Width = trickplayInfo.TileWidth,
                Height = trickplayInfo.TileHeight
            };

            var thumbnailsPerTile = trickplayInfo.TileWidth * trickplayInfo.TileHeight;
            var requiredTiles = (int)Math.Ceiling((double)images.Count / thumbnailsPerTile);

            for (int i = 0; i < requiredTiles; i++)
            {
                // Set output/input paths
                var tilePath = Path.Combine(workDir, $"{i}.jpg");

                imageOptions.OutputPath = tilePath;
                imageOptions.InputPaths = images.Skip(i * thumbnailsPerTile).Take(Math.Min(thumbnailsPerTile, images.Count - (i * thumbnailsPerTile))).ToList();

                // Generate image and use returned height for tiles info
                var height = _imageEncoder.CreateTrickplayTile(imageOptions, options.JpegQuality, trickplayInfo.Width, trickplayInfo.Height != 0 ? trickplayInfo.Height : null);
                if (trickplayInfo.Height == 0)
                {
                    trickplayInfo.Height = height;
                }

                // Update bitrate
                var bitrate = (int)Math.Ceiling(new FileInfo(tilePath).Length * 8m / trickplayInfo.TileWidth / trickplayInfo.TileHeight / (trickplayInfo.Interval / 1000m));
                trickplayInfo.Bandwidth = Math.Max(trickplayInfo.Bandwidth, bitrate);
            }

            /*
             * Move trickplay tiles to output directory
             */
            Directory.CreateDirectory(Directory.GetParent(outputDir)!.FullName);

            // Replace existing tiles if they already exist
            if (Directory.Exists(outputDir))
            {
                Directory.Delete(outputDir, true);
            }

            _fileSystem.MoveDirectory(workDir, outputDir);

            return trickplayInfo;
        }
        catch
        {
            Directory.Delete(workDir, true);
            throw;
        }
    }

    private bool CanGenerateTrickplay(Video video, int interval)
    {
        var videoType = video.VideoType;
        if (IsDiscVideoType(videoType))
        {
            return false;
        }

        if (video.IsPlaceHolder)
        {
            return false;
        }

        if (video.IsShortcut)
        {
            return false;
        }

        if (!video.IsCompleteMedia)
        {
            return false;
        }

        if (IsRuntimeBelowInterval(video, interval))
        {
            return false;
        }

        // Can't extract images if there are no video streams
        return video.GetMediaStreams().Count > 0;
    }

    private static bool IsDiscVideoType(VideoType videoType)
    {
        return videoType == VideoType.Iso || videoType == VideoType.Dvd || videoType == VideoType.BluRay;
    }

    private static bool IsRuntimeBelowInterval(Video video, int interval)
    {
        return !video.RunTimeTicks.HasValue || video.RunTimeTicks.Value < TimeSpan.FromMilliseconds(interval).Ticks;
    }

    /// <inheritdoc />
    public async Task<Dictionary<int, TrickplayInfo>> GetTrickplayResolutions(Guid itemId)
    {
        var trickplayResolutions = new Dictionary<int, TrickplayInfo>();

        var dbContext = await _dbProvider.CreateDbContextAsync().ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            var trickplayInfos = await dbContext.TrickplayInfos
                .AsNoTracking()
                .Where(i => i.ItemId.Equals(itemId))
                .ToListAsync()
                .ConfigureAwait(false);

            foreach (var info in trickplayInfos)
            {
                trickplayResolutions[info.Width] = info;
            }
        }

        return trickplayResolutions;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TrickplayInfo>> GetTrickplayItemsAsync(int limit, int offset)
    {
        IReadOnlyList<TrickplayInfo> trickplayItems;

        var dbContext = await _dbProvider.CreateDbContextAsync().ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            trickplayItems = await dbContext.TrickplayInfos
                .AsNoTracking()
                .OrderBy(i => i.ItemId)
                .Skip(offset)
                .Take(limit)
                .ToListAsync()
                .ConfigureAwait(false);
        }

        return trickplayItems;
    }

    /// <inheritdoc />
    public async Task SaveTrickplayInfo(TrickplayInfo info)
    {
        var dbContext = await _dbProvider.CreateDbContextAsync().ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            var oldInfo = await dbContext.TrickplayInfos.FindAsync(info.ItemId, info.Width).ConfigureAwait(false);
            if (oldInfo is not null)
            {
                dbContext.TrickplayInfos.Remove(oldInfo);
            }

            dbContext.Add(info);

            await dbContext.SaveChangesAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task DeleteTrickplayDataAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var dbContext = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            await dbContext.TrickplayInfos.Where(i => i.ItemId.Equals(itemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<Dictionary<string, Dictionary<int, TrickplayInfo>>> GetTrickplayManifest(BaseItem item)
    {
        var trickplayManifest = new Dictionary<string, Dictionary<int, TrickplayInfo>>();
        foreach (var mediaSource in item.GetMediaSources(false))
        {
            if (mediaSource.IsRemote || !Guid.TryParse(mediaSource.Id, out var mediaSourceId))
            {
                continue;
            }

            var trickplayResolutions = await GetTrickplayResolutions(mediaSourceId).ConfigureAwait(false);

            if (trickplayResolutions.Count > 0)
            {
                trickplayManifest[mediaSource.Id] = trickplayResolutions;
            }
        }

        return trickplayManifest;
    }

    /// <inheritdoc />
    public async Task<string> GetTrickplayTilePathAsync(BaseItem item, int width, int index, bool saveWithMedia)
    {
        var trickplayResolutions = await GetTrickplayResolutions(item.Id).ConfigureAwait(false);
        if (trickplayResolutions is not null && trickplayResolutions.TryGetValue(width, out var trickplayInfo))
        {
            return Path.Combine(GetTrickplayDirectory(item, trickplayInfo.TileWidth, trickplayInfo.TileHeight, width, saveWithMedia), index + ".jpg");
        }

        return string.Empty;
    }

    /// <inheritdoc />
    public async Task<string?> GetHlsPlaylist(Guid itemId, int width, string? apiKey)
    {
        var trickplayResolutions = await GetTrickplayResolutions(itemId).ConfigureAwait(false);
        if (trickplayResolutions is null || !trickplayResolutions.TryGetValue(width, out var trickplayInfo))
        {
            return null;
        }

        var builder = new StringBuilder(128);

        if (trickplayInfo.ThumbnailCount <= 0)
        {
            return null;
        }

        const string urlFormat = "{0}.jpg?MediaSourceId={1}&ApiKey={2}";
        const string decimalFormat = "{0:0.###}";

        var resolution = $"{trickplayInfo.Width}x{trickplayInfo.Height}";
        var layout = $"{trickplayInfo.TileWidth}x{trickplayInfo.TileHeight}";
        var thumbnailsPerTile = trickplayInfo.TileWidth * trickplayInfo.TileHeight;
        var thumbnailDuration = trickplayInfo.Interval / 1000d;
        var infDuration = thumbnailDuration * thumbnailsPerTile;
        var tileCount = (int)Math.Ceiling((decimal)trickplayInfo.ThumbnailCount / thumbnailsPerTile);

        builder
            .AppendLine("#EXTM3U")
            .Append("#EXT-X-TARGETDURATION:")
            .AppendLine(tileCount.ToString(CultureInfo.InvariantCulture))
            .AppendLine("#EXT-X-VERSION:7")
            .AppendLine("#EXT-X-MEDIA-SEQUENCE:1")
            .AppendLine("#EXT-X-PLAYLIST-TYPE:VOD")
            .AppendLine("#EXT-X-IMAGES-ONLY");

        for (int i = 0; i < tileCount; i++)
        {
            // All tiles prior to the last must contain full amount of thumbnails (no black).
            if (i == tileCount - 1)
            {
                thumbnailsPerTile = trickplayInfo.ThumbnailCount - (i * thumbnailsPerTile);
                infDuration = thumbnailDuration * thumbnailsPerTile;
            }

            // EXTINF
            builder
                .Append("#EXTINF:")
                .AppendFormat(CultureInfo.InvariantCulture, decimalFormat, infDuration)
                .AppendLine(",");

            // EXT-X-TILES
            builder
                .Append("#EXT-X-TILES:RESOLUTION=")
                .Append(resolution)
                .Append(",LAYOUT=")
                .Append(layout)
                .Append(",DURATION=")
                .AppendFormat(CultureInfo.InvariantCulture, decimalFormat, thumbnailDuration)
                .AppendLine();

            // URL
            builder
                .AppendFormat(
                    CultureInfo.InvariantCulture,
                    urlFormat,
                    i.ToString(CultureInfo.InvariantCulture),
                    itemId.ToString("N"),
                    apiKey)
                .AppendLine();
        }

        builder.AppendLine("#EXT-X-ENDLIST");
        return builder.ToString();
    }

    /// <inheritdoc />
    public string GetTrickplayDirectory(BaseItem item, int tileWidth, int tileHeight, int width, bool saveWithMedia = false)
    {
        var path = _pathManager.GetTrickplayDirectory(item, saveWithMedia);
        var subdirectory = string.Format(
            CultureInfo.InvariantCulture,
            "{0} - {1}x{2}",
            width.ToString(CultureInfo.InvariantCulture),
            tileWidth.ToString(CultureInfo.InvariantCulture),
            tileHeight.ToString(CultureInfo.InvariantCulture));

        return Path.Combine(path, subdirectory);
    }

    [GeneratedRegex(@"^(\d+) - (\d+)x(\d+)$")]
    private static partial Regex TrickplaySubdirRegex();

    private static bool HasTrickplayTiles(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        return new DirectoryInfo(directory).EnumerateFiles("*.jpg").Any();
    }

    private async Task<bool> HasTrickplayResolutionAsync(Guid itemId, int width)
    {
        var dbContext = await _dbProvider.CreateDbContextAsync().ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            return await dbContext.TrickplayInfos
                .AsNoTracking()
                .Where(i => i.ItemId.Equals(itemId))
                .AnyAsync(i => i.Width == width)
                .ConfigureAwait(false);
        }
    }

    private readonly record struct DiscoveredThumbnails(int Interval, int ThumbnailCount);

    private readonly record struct TrickplayCleanup(LibraryOptions LibraryOptions, Video Video, string TrickplayDirectory, bool Replace);

    private readonly record struct TrickplayRefreshSettings(bool Replace, int Width, TrickplayOptions Options, bool SaveWithMedia);
}
