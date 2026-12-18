#pragma warning disable CA1068, CS1591

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.MediaInfo
{
    public partial class FFProbeVideoInfo
    {
        private readonly ILogger<FFProbeVideoInfo> _logger;
        private readonly IMediaSourceManager _mediaSourceManager;
        private readonly IMediaEncoder _mediaEncoder;
        private readonly IBlurayExaminer _blurayExaminer;
        private readonly ILocalizationManager _localization;
        private readonly IChapterManager _chapterManager;
        private readonly IServerConfigurationManager _config;
        private readonly ISubtitleManager _subtitleManager;
        private readonly ILibraryManager _libraryManager;
        private readonly AudioResolver _audioResolver;
        private readonly SubtitleResolver _subtitleResolver;
        private readonly IMediaAttachmentRepository _mediaAttachmentRepository;
        private readonly IMediaStreamRepository _mediaStreamRepository;

        public FFProbeVideoInfo(
            ILogger<FFProbeVideoInfo> logger,
            IMediaSourceManager mediaSourceManager,
            IMediaEncoder mediaEncoder,
            IBlurayExaminer blurayExaminer,
            ILocalizationManager localization,
            IChapterManager chapterManager,
            IServerConfigurationManager config,
            ISubtitleManager subtitleManager,
            ILibraryManager libraryManager,
            AudioResolver audioResolver,
            SubtitleResolver subtitleResolver,
            IMediaAttachmentRepository mediaAttachmentRepository,
            IMediaStreamRepository mediaStreamRepository)
        {
            _logger = logger;
            _mediaSourceManager = mediaSourceManager;
            _mediaEncoder = mediaEncoder;
            _blurayExaminer = blurayExaminer;
            _localization = localization;
            _chapterManager = chapterManager;
            _config = config;
            _subtitleManager = subtitleManager;
            _libraryManager = libraryManager;
            _audioResolver = audioResolver;
            _subtitleResolver = subtitleResolver;
            _mediaAttachmentRepository = mediaAttachmentRepository;
            _mediaStreamRepository = mediaStreamRepository;
        }

        public async Task<ItemUpdateType> ProbeVideo<T>(
            T item,
            MetadataRefreshOptions options,
            CancellationToken cancellationToken)
            where T : Video
        {
            var probed = new ProbedSource(null, null, false);

            if (!item.IsShortcut || options.EnableRemoteContentProbe)
            {
                probed = await ProbeSourceAsync(item, cancellationToken).ConfigureAwait(false);

                if (probed.Skipped)
                {
                    return ItemUpdateType.MetadataImport;
                }

                cancellationToken.ThrowIfCancellationRequested();
            }

            await Fetch(item, cancellationToken, probed.MediaInfo, probed.BlurayDiscInfo, options).ConfigureAwait(false);

            return ItemUpdateType.MetadataImport;
        }

        private async Task<ProbedSource> ProbeSourceAsync(Video item, CancellationToken cancellationToken)
        {
            if (item.VideoType == VideoType.Dvd)
            {
                return await ProbeDvdAsync(item, cancellationToken).ConfigureAwait(false);
            }

            if (item.VideoType == VideoType.BluRay)
            {
                return await ProbeBluRayAsync(item, cancellationToken).ConfigureAwait(false);
            }

            return new ProbedSource(await GetMediaInfo(item, cancellationToken).ConfigureAwait(false), null, false);
        }

        private async Task<ProbedSource> ProbeDvdAsync(Video item, CancellationToken cancellationToken)
        {
            // Get list of playable .vob files
            var vobs = _mediaEncoder.GetPrimaryPlaylistVobFiles(item.Path, null);

            // Return if no playable .vob files are found
            if (vobs.Count == 0)
            {
                _logger.LogError("No playable .vob files found in DVD structure, skipping FFprobe.");
                return new ProbedSource(null, null, true);
            }

            // Fetch metadata of first .vob file
            var mediaInfoResult = await GetMediaInfo(
                new Video
                {
                    Path = vobs[0]
                },
                cancellationToken).ConfigureAwait(false);

            await AddRemainingVobRuntimesAsync(vobs, mediaInfoResult, cancellationToken).ConfigureAwait(false);

            return new ProbedSource(mediaInfoResult, null, false);
        }

        private async Task<ProbedSource> ProbeBluRayAsync(Video item, CancellationToken cancellationToken)
        {
            // Get BD disc information
            var blurayDiscInfo = GetBDInfo(item.Path);

            // Return if no playable .m2ts files are found
            if (blurayDiscInfo is null || blurayDiscInfo.Files.Length == 0)
            {
                _logger.LogError("No playable .m2ts files found in Blu-ray structure, skipping FFprobe.");
                return new ProbedSource(null, blurayDiscInfo, true);
            }

            // Fetch metadata of first .m2ts file
            var mediaInfoResult = await GetMediaInfo(
                new Video
                {
                    Path = blurayDiscInfo.Files[0]
                },
                cancellationToken).ConfigureAwait(false);

            return new ProbedSource(mediaInfoResult, blurayDiscInfo, false);
        }

        private async Task AddRemainingVobRuntimesAsync(IReadOnlyList<string> vobs, Model.MediaInfo.MediaInfo mediaInfoResult, CancellationToken cancellationToken)
        {
            // Sum up the runtime of all .vob files skipping the first .vob
            for (var i = 1; i < vobs.Count; i++)
            {
                var tmpMediaInfo = await GetMediaInfo(
                    new Video
                    {
                        Path = vobs[i]
                    },
                    cancellationToken).ConfigureAwait(false);

                mediaInfoResult.RunTimeTicks += tmpMediaInfo.RunTimeTicks;
            }
        }

        private Task<Model.MediaInfo.MediaInfo> GetMediaInfo(
            Video item,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var path = item.Path;
            var protocol = item.PathProtocol ?? MediaProtocol.File;

            if (item.IsShortcut)
            {
                path = item.ShortcutPath;
                protocol = _mediaSourceManager.GetPathProtocol(path);
            }

            return _mediaEncoder.GetMediaInfo(
                new MediaInfoRequest
                {
                    ExtractChapters = true,
                    MediaType = DlnaProfileType.Video,
                    MediaSource = new MediaSourceInfo
                    {
                        Path = path,
                        Protocol = protocol,
                        VideoType = item.VideoType,
                        IsoType = item.IsoType
                    }
                },
                cancellationToken);
        }

        protected async Task Fetch(
            Video video,
            CancellationToken cancellationToken,
            Model.MediaInfo.MediaInfo? mediaInfo,
            BlurayDiscInfo? blurayInfo,
            MetadataRefreshOptions options)
        {
            List<MediaStream> mediaStreams = new List<MediaStream>();
            IReadOnlyList<MediaAttachment> mediaAttachments;
            ChapterInfo[] chapters;

            await AddExternalAudioAsync(video, mediaStreams, options, cancellationToken).ConfigureAwait(false);

            if (mediaInfo is not null)
            {
                mediaStreams.AddRange(mediaInfo.MediaStreams);

                mediaAttachments = mediaInfo.MediaAttachments;
                video.TotalBitrate = mediaInfo.Bitrate;
                video.RunTimeTicks = mediaInfo.RunTimeTicks;
                video.Container = mediaInfo.Container;
                ApplyDiscSize(video, mediaInfo);

                chapters = mediaInfo.Chapters ?? [];
                if (blurayInfo is not null)
                {
                    FetchBdInfo(video, ref chapters, mediaStreams, blurayInfo);
                }
            }
            else
            {
                AddNonExternalStreams(video, mediaStreams);

                mediaAttachments = [];
                chapters = [];
            }

            // Download and insert external streams before the streams from the file to preserve stream IDs on remote videos
            await AddExternalSubtitlesAsync(video, mediaStreams, options, cancellationToken).ConfigureAwait(false);

            NumberMediaStreams(mediaStreams);

            var libraryOptions = _libraryManager.GetLibraryOptions(video);

            FetchMediaInfoMetadata(video, mediaInfo, options, libraryOptions);

            RemoveDisabledEmbeddedSubtitles(video, mediaStreams, libraryOptions);

            ApplyVideoStreamProperties(video, mediaStreams);

            _mediaStreamRepository.SaveMediaStreams(video.Id, mediaStreams, cancellationToken);

            _mediaAttachmentRepository.SaveMediaAttachments(video.Id, mediaAttachments, cancellationToken);

            var chapterContext = new ChapterRefreshContext(video, options, libraryOptions, mediaStreams);
            await RefreshChaptersAsync(chapterContext, chapters, cancellationToken).ConfigureAwait(false);
        }

        private async Task RefreshChaptersAsync(ChapterRefreshContext context, ChapterInfo[] chapters, CancellationToken cancellationToken)
        {
            if (IsFullOrDefaultRefresh(context.Options))
            {
                if (NeedsDummyChapters(chapters, context.MediaStreams))
                {
                    chapters = CreateDummyChapters(context.Video);
                }

                NormalizeChapterNames(chapters);

                var extractDuringScan = false;
                if (context.LibraryOptions is not null)
                {
                    extractDuringScan = context.LibraryOptions.ExtractChapterImagesDuringLibraryScan;
                }

                await _chapterManager.RefreshChapterImages(context.Video, context.Options.DirectoryService, chapters, extractDuringScan, false, cancellationToken).ConfigureAwait(false);

                _chapterManager.SaveChapters(context.Video, chapters);
            }
        }

        private static void ApplyDiscSize(Video video, Model.MediaInfo.MediaInfo mediaInfo)
        {
            var videoType = video.VideoType;
            if (videoType == VideoType.BluRay || videoType == VideoType.Dvd)
            {
                video.Size = mediaInfo.Size;
            }
        }

        private static void AddNonExternalStreams(Video video, List<MediaStream> mediaStreams)
        {
            foreach (var mediaStream in video.GetMediaStreams())
            {
                if (!mediaStream.IsExternal)
                {
                    mediaStreams.Add(mediaStream);
                }
            }
        }

        private static bool IsEmbeddedImageSubtitleRemovalEnabled(LibraryOptions libraryOptions)
        {
            return libraryOptions.AllowEmbeddedSubtitles == EmbeddedSubtitleOptions.AllowText || libraryOptions.AllowEmbeddedSubtitles == EmbeddedSubtitleOptions.AllowNone;
        }

        private static bool IsEmbeddedTextSubtitleRemovalEnabled(LibraryOptions libraryOptions)
        {
            return libraryOptions.AllowEmbeddedSubtitles == EmbeddedSubtitleOptions.AllowImage || libraryOptions.AllowEmbeddedSubtitles == EmbeddedSubtitleOptions.AllowNone;
        }

        private static bool IsFullOrDefaultRefresh(MetadataRefreshOptions options)
        {
            return options.MetadataRefreshMode == MetadataRefreshMode.FullRefresh
                || options.MetadataRefreshMode == MetadataRefreshMode.Default;
        }

        private bool NeedsDummyChapters(ChapterInfo[] chapters, List<MediaStream> mediaStreams)
        {
            return _config.Configuration.DummyChapterDuration > 0 && chapters.Length <= 1 && mediaStreams.Any(i => i.Type == MediaStreamType.Video);
        }

        private static void NumberMediaStreams(List<MediaStream> mediaStreams)
        {
            for (var i = 0; i < mediaStreams.Count; i++)
            {
                mediaStreams[i].Index = i;
            }
        }

        private void FetchMediaInfoMetadata(Video video, Model.MediaInfo.MediaInfo? mediaInfo, MetadataRefreshOptions options, LibraryOptions libraryOptions)
        {
            if (mediaInfo is not null)
            {
                FetchEmbeddedInfo(video, mediaInfo, options, libraryOptions);
                FetchPeople(video, mediaInfo, options);
                video.Timestamp = mediaInfo.Timestamp;
                video.Video3DFormat ??= mediaInfo.Video3DFormat;
            }
        }

        private void RemoveDisabledEmbeddedSubtitles(Video video, List<MediaStream> mediaStreams, LibraryOptions libraryOptions)
        {
            if (IsEmbeddedImageSubtitleRemovalEnabled(libraryOptions))
            {
                _logger.LogDebug("Disabling embedded image subtitles for {Path} due to DisableEmbeddedImageSubtitles setting", video.Path);
                mediaStreams.RemoveAll(i => i.Type == MediaStreamType.Subtitle && !i.IsExternal && !i.IsTextSubtitleStream);
            }

            if (IsEmbeddedTextSubtitleRemovalEnabled(libraryOptions))
            {
                _logger.LogDebug("Disabling embedded text subtitles for {Path} due to DisableEmbeddedTextSubtitles setting", video.Path);
                mediaStreams.RemoveAll(i => i.Type == MediaStreamType.Subtitle && !i.IsExternal && i.IsTextSubtitleStream);
            }
        }

        private static void ApplyVideoStreamProperties(Video video, List<MediaStream> mediaStreams)
        {
            var videoStream = mediaStreams.FirstOrDefault(i => i.Type == MediaStreamType.Video);

            video.Height = videoStream?.Height ?? 0;
            video.Width = videoStream?.Width ?? 0;

            video.DefaultVideoStreamIndex = videoStream?.Index;

            video.HasSubtitles = mediaStreams.Any(i => i.Type == MediaStreamType.Subtitle);
        }

        private void NormalizeChapterNames(ChapterInfo[] chapters)
        {
            for (int i = 0; i < chapters.Length; i++)
            {
                string? name = chapters[i].Name;
                // Check if the name is empty and/or if the name is a time
                // Some ripping programs do that.
                if (string.IsNullOrWhiteSpace(name)
                    || TimeSpan.TryParse(name, out _))
                {
                    chapters[i].Name = string.Format(
                        CultureInfo.InvariantCulture,
                        _localization.GetLocalizedString("ChapterNameValue"),
                        (i + 1).ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        private void FetchBdInfo(Video video, ref ChapterInfo[] chapters, List<MediaStream> mediaStreams, BlurayDiscInfo blurayInfo)
        {
            var ffmpegVideoStream = mediaStreams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
            var externalStreams = mediaStreams.Where(s => s.IsExternal).ToList();

            // Fill video properties from the BDInfo result
            mediaStreams.Clear();

            // Rebuild the list with external streams first
            int index = 0;
            foreach (var stream in externalStreams.Concat(blurayInfo.MediaStreams))
            {
                stream.Index = index++;
                mediaStreams.Add(stream);
            }

            if (blurayInfo.RunTimeTicks.HasValue && blurayInfo.RunTimeTicks.Value > 0)
            {
                video.RunTimeTicks = blurayInfo.RunTimeTicks;
            }

            chapters = ReadBlurayChapters(blurayInfo, chapters);

            var blurayVideoStream = mediaStreams.FirstOrDefault(s => s.Type == MediaStreamType.Video);

            ApplyFfmpegVideoStreamValues(blurayVideoStream, ffmpegVideoStream);
        }

        private static ChapterInfo[] ReadBlurayChapters(BlurayDiscInfo blurayInfo, ChapterInfo[] chapters)
        {
            if (blurayInfo.Chapters is not null)
            {
                double[] brChapter = blurayInfo.Chapters;
                chapters = new ChapterInfo[brChapter.Length];
                for (int i = 0; i < brChapter.Length; i++)
                {
                    chapters[i] = new ChapterInfo
                    {
                        StartPositionTicks = TimeSpan.FromSeconds(brChapter[i]).Ticks
                    };
                }
            }

            return chapters;
        }

        private static void ApplyFfmpegVideoStreamValues(MediaStream? blurayVideoStream, MediaStream? ffmpegVideoStream)
        {
            // Use the ffprobe values if these are empty
            if (blurayVideoStream is not null && ffmpegVideoStream is not null)
            {
                // Always use ffmpeg's detected codec since that is what the rest of the codebase expects.
                blurayVideoStream.Codec = ffmpegVideoStream.Codec;
                blurayVideoStream.BitRate = blurayVideoStream.BitRate.GetValueOrDefault() == 0 ? ffmpegVideoStream.BitRate : blurayVideoStream.BitRate;
                blurayVideoStream.Width = blurayVideoStream.Width.GetValueOrDefault() == 0 ? ffmpegVideoStream.Width : blurayVideoStream.Width;
                blurayVideoStream.Height = blurayVideoStream.Height.GetValueOrDefault() == 0 ? ffmpegVideoStream.Height : blurayVideoStream.Height;
                blurayVideoStream.ColorRange = ffmpegVideoStream.ColorRange;
                blurayVideoStream.ColorSpace = ffmpegVideoStream.ColorSpace;
                blurayVideoStream.ColorTransfer = ffmpegVideoStream.ColorTransfer;
                blurayVideoStream.ColorPrimaries = ffmpegVideoStream.ColorPrimaries;
                blurayVideoStream.BitDepth = ffmpegVideoStream.BitDepth;
                blurayVideoStream.PixelFormat = ffmpegVideoStream.PixelFormat;
            }
        }

        /// <summary>
        /// Gets information about the longest playlist on a bdrom.
        /// </summary>
        /// <param name="path">The path.</param>
        /// <returns>VideoStream.</returns>
        private BlurayDiscInfo? GetBDInfo(string path)
        {
            ArgumentException.ThrowIfNullOrEmpty(path);

            try
            {
                return _blurayExaminer.GetDiscInfo(path);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting BDInfo");
                return null;
            }
        }

        /// <summary>
        /// Adds the external subtitles.
        /// </summary>
        /// <param name="video">The video.</param>
        /// <param name="currentStreams">The current streams.</param>
        /// <param name="options">The refreshOptions.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        private async Task AddExternalSubtitlesAsync(
            Video video,
            List<MediaStream> currentStreams,
            MetadataRefreshOptions options,
            CancellationToken cancellationToken)
        {
            var externalSubtitleStreams = await _subtitleResolver.GetExternalStreamsAsync(video, 0, options.DirectoryService, false, cancellationToken).ConfigureAwait(false);

            var enableSubtitleDownloading = options.MetadataRefreshMode == MetadataRefreshMode.Default ||
                                            options.MetadataRefreshMode == MetadataRefreshMode.FullRefresh;

            var libraryOptions = _libraryManager.GetLibraryOptions(video);

            if (enableSubtitleDownloading && libraryOptions.SubtitleDownloadLanguages is not null)
            {
                var downloadedLanguages = await new SubtitleDownloader(
                    _logger,
                    _subtitleManager).DownloadSubtitles(
                        video,
                        currentStreams.Concat(externalSubtitleStreams).ToList(),
                        libraryOptions.SkipSubtitlesIfEmbeddedSubtitlesPresent,
                        libraryOptions.SkipSubtitlesIfAudioTrackMatches,
                        libraryOptions.RequirePerfectSubtitleMatch,
                        libraryOptions.SubtitleDownloadLanguages,
                        libraryOptions.DisabledSubtitleFetchers,
                        libraryOptions.SubtitleFetcherOrder,
                        true,
                        cancellationToken).ConfigureAwait(false);

                // Rescan
                if (downloadedLanguages.Count > 0)
                {
                    externalSubtitleStreams = await _subtitleResolver.GetExternalStreamsAsync(video, 0, options.DirectoryService, true, cancellationToken).ConfigureAwait(false);
                }
            }

            video.SubtitleFiles = externalSubtitleStreams.Select(i => i.Path).Distinct().ToArray();

            currentStreams.InsertRange(0, externalSubtitleStreams);
        }

        /// <summary>
        /// Adds the external audio.
        /// </summary>
        /// <param name="video">The video.</param>
        /// <param name="currentStreams">The current streams.</param>
        /// <param name="options">The refreshOptions.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        private async Task AddExternalAudioAsync(
            Video video,
            List<MediaStream> currentStreams,
            MetadataRefreshOptions options,
            CancellationToken cancellationToken)
        {
            var externalAudioStreams = await _audioResolver.GetExternalStreamsAsync(video, 0, options.DirectoryService, false, cancellationToken).ConfigureAwait(false);

            video.AudioFiles = externalAudioStreams.Select(i => i.Path).Distinct().ToArray();

            currentStreams.AddRange(externalAudioStreams);
        }

        /// <summary>
        /// Creates dummy chapters.
        /// </summary>
        /// <param name="video">The video.</param>
        /// <returns>An array of dummy chapters.</returns>
        internal ChapterInfo[] CreateDummyChapters(Video video)
        {
            var runtime = video.RunTimeTicks.GetValueOrDefault();

            // Only process files with a runtime greater than 0 and less than 12h. The latter are likely corrupted.
            if (runtime < 0 || runtime > TimeSpan.FromHours(12).Ticks)
            {
                throw new ArgumentException(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} has an invalid runtime of {1} minutes",
                        video.Name,
                        TimeSpan.FromTicks(runtime).TotalMinutes));
            }

            long dummyChapterDuration = TimeSpan.FromSeconds(_config.Configuration.DummyChapterDuration).Ticks;

            if (runtime <= 0)
            {
                return [];
            }

            int chapterCount = Math.Max(1, (int)(runtime / dummyChapterDuration));
            var chapters = new ChapterInfo[chapterCount];

            long currentChapterTicks = 0;
            for (int i = 0; i < chapterCount; i++)
            {
                chapters[i] = new ChapterInfo
                {
                    StartPositionTicks = currentChapterTicks
                };

                currentChapterTicks += dummyChapterDuration;
            }

            return chapters;
        }

        private readonly record struct ProbedSource(Model.MediaInfo.MediaInfo? MediaInfo, BlurayDiscInfo? BlurayDiscInfo, bool Skipped);

        private readonly record struct ChapterRefreshContext(Video Video, MetadataRefreshOptions Options, LibraryOptions LibraryOptions, List<MediaStream> MediaStreams);
    }
}
