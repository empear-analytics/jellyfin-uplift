#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.MediaInfo
{
    public partial class SubtitleDownloader
    {
        private async Task<bool> DownloadSubtitles(
            Video video,
            IReadOnlyList<MediaStream> mediaStreams,
            SubtitleFetchParts parts,
            CancellationToken cancellationToken)
        {
            // There's already subtitles for this language
            if (HasTextSubtitleStreamForLanguage(mediaStreams, parts.Options.Language))
            {
                return false;
            }

            var audioStreams = mediaStreams.Where(i => i.Type == MediaStreamType.Audio).ToList();
            var defaultAudioStreams = audioStreams.Where(i => i.IsDefault).ToList();

            // If none are marked as default, just take a guess
            if (defaultAudioStreams.Count == 0)
            {
                defaultAudioStreams = audioStreams.Take(1).ToList();
            }

            // There's already a default audio stream for this language
            if (parts.Options.SkipIfAudioTrackMatches &&
                defaultAudioStreams.Any(i => string.Equals(i.Language, parts.Options.Language, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            // There's an internal subtitle stream for this language
            if (parts.Options.SkipIfEmbeddedSubtitlesPresent && HasEmbeddedSubtitleStreamForLanguage(mediaStreams, parts.Options.Language))
            {
                return false;
            }

            var request = new SubtitleSearchRequest
            {
                ContentType = parts.MediaType,
                IndexNumber = video.IndexNumber,
                Language = parts.Options.Language,
                MediaPath = video.Path,
                Name = video.Name,
                ParentIndexNumber = video.ParentIndexNumber,
                ProductionYear = video.ProductionYear,
                ProviderIds = video.ProviderIds,

                // Stop as soon as we find something
                SearchAllProviders = false,

                IsPerfectMatch = parts.Options.RequirePerfectMatch,
                DisabledSubtitleFetchers = parts.DisabledSubtitleFetchers,
                SubtitleFetcherOrder = parts.SubtitleFetcherOrder,
                IsAutomated = parts.IsAutomated
            };

            if (video is Episode episode)
            {
                request.IndexNumberEnd = episode.IndexNumberEnd;
                request.SeriesName = episode.SeriesName;
            }

            return await SearchAndDownloadFirstAsync(video, request, cancellationToken).ConfigureAwait(false);
        }

        private async Task<bool> SearchAndDownloadFirstAsync(Video video, SubtitleSearchRequest request, CancellationToken cancellationToken)
        {
            try
            {
                var searchResults = await _subtitleManager.SearchSubtitles(request, cancellationToken).ConfigureAwait(false);

                var result = searchResults.FirstOrDefault();

                if (result is not null)
                {
                    await _subtitleManager.DownloadSubtitles(video, result.Id, cancellationToken).ConfigureAwait(false);

                    return true;
                }
            }
            catch (RateLimitExceededException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error downloading subtitles");
            }

            return false;
        }

        private static bool HasTextSubtitleStreamForLanguage(IReadOnlyList<MediaStream> mediaStreams, string language)
        {
            return mediaStreams.Any(i => i.Type == MediaStreamType.Subtitle && i.IsTextSubtitleStream && string.Equals(i.Language, language, StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasEmbeddedSubtitleStreamForLanguage(IReadOnlyList<MediaStream> mediaStreams, string language)
        {
            return mediaStreams.Any(i => i.Type == MediaStreamType.Subtitle && !i.IsExternal && string.Equals(i.Language, language, StringComparison.OrdinalIgnoreCase));
        }

        private readonly record struct SubtitleFetchParts(SubtitleSearchOptions Options, string[] DisabledSubtitleFetchers, string[] SubtitleFetcherOrder, VideoContentType MediaType, bool IsAutomated);
    }
}
