using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ATL;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Extensions;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;
using static Jellyfin.Extensions.StringExtensions;

namespace MediaBrowser.Providers.MediaInfo
{
    /// <summary>
    /// Probes audio files for metadata.
    /// </summary>
    public class AudioFileProber
    {
        private const char InternalValueSeparator = '\u001F';

        private readonly IMediaEncoder _mediaEncoder;
        private readonly ILibraryManager _libraryManager;
        private readonly ILogger<AudioFileProber> _logger;
        private readonly IMediaSourceManager _mediaSourceManager;
        private readonly LyricResolver _lyricResolver;
        private readonly ILyricManager _lyricManager;
        private readonly IMediaStreamRepository _mediaStreamRepository;
        private readonly IChapterManager _chapterManager;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudioFileProber"/> class.
        /// </summary>
        /// <param name="logger">Instance of the <see cref="ILogger"/> interface.</param>
        /// <param name="mediaSourceManager">Instance of the <see cref="IMediaSourceManager"/> interface.</param>
        /// <param name="mediaEncoder">Instance of the <see cref="IMediaEncoder"/> interface.</param>
        /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
        /// <param name="lyricResolver">Instance of the <see cref="LyricResolver"/> interface.</param>
        /// <param name="lyricManager">Instance of the <see cref="ILyricManager"/> interface.</param>
        /// <param name="mediaStreamRepository">Instance of the <see cref="IMediaStreamRepository"/>.</param>
        /// <param name="chapterManager">Instance of the <see cref="IChapterManager"/> interface.</param>
        public AudioFileProber(
            ILogger<AudioFileProber> logger,
            IMediaSourceManager mediaSourceManager,
            IMediaEncoder mediaEncoder,
            ILibraryManager libraryManager,
            LyricResolver lyricResolver,
            ILyricManager lyricManager,
            IMediaStreamRepository mediaStreamRepository,
            IChapterManager chapterManager)
        {
            _mediaEncoder = mediaEncoder;
            _libraryManager = libraryManager;
            _logger = logger;
            _mediaSourceManager = mediaSourceManager;
            _lyricResolver = lyricResolver;
            _lyricManager = lyricManager;
            _mediaStreamRepository = mediaStreamRepository;
            _chapterManager = chapterManager;
            ATL.Settings.DisplayValueSeparator = InternalValueSeparator;
            ATL.Settings.UseFileNameWhenNoTitle = false;
            ATL.Settings.ID3v2_separatev2v3Values = false;
        }

        /// <summary>
        /// Probes the specified item for metadata.
        /// </summary>
        /// <param name="item">The item to probe.</param>
        /// <param name="options">The <see cref="MetadataRefreshOptions"/>.</param>
        /// <param name="cancellationToken">The <see cref="CancellationToken"/>.</param>
        /// <typeparam name="T">The type of item to resolve.</typeparam>
        /// <returns>A <see cref="Task"/> probing the item for metadata.</returns>
        public async Task<ItemUpdateType> Probe<T>(
            T item,
            MetadataRefreshOptions options,
            CancellationToken cancellationToken)
            where T : Audio
        {
            var path = item.Path;
            var protocol = item.PathProtocol ?? MediaProtocol.File;

            if (!item.IsShortcut || options.EnableRemoteContentProbe)
            {
                if (item.IsShortcut)
                {
                    path = item.ShortcutPath;
                    protocol = _mediaSourceManager.GetPathProtocol(path);
                }

                var result = await _mediaEncoder.GetMediaInfo(
                    new MediaInfoRequest
                    {
                        MediaType = DlnaProfileType.Audio,
                        ExtractChapters = item is AudioBook,
                        MediaSource = new MediaSourceInfo
                        {
                            Path = path,
                            Protocol = protocol
                        }
                    },
                    cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();

                await FetchAsync(item, result, options, cancellationToken).ConfigureAwait(false);
            }

            return ItemUpdateType.MetadataImport;
        }

        /// <summary>
        /// Fetches the specified audio.
        /// </summary>
        /// <param name="audio">The <see cref="Audio"/>.</param>
        /// <param name="mediaInfo">The <see cref="Model.MediaInfo.MediaInfo"/>.</param>
        /// <param name="options">The <see cref="MetadataRefreshOptions"/>.</param>
        /// <param name="cancellationToken">The <see cref="CancellationToken"/>.</param>
        /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
        private async Task FetchAsync(
            Audio audio,
            Model.MediaInfo.MediaInfo mediaInfo,
            MetadataRefreshOptions options,
            CancellationToken cancellationToken)
        {
            audio.Container = mediaInfo.Container;
            audio.TotalBitrate = mediaInfo.Bitrate;

            audio.RunTimeTicks = mediaInfo.RunTimeTicks;

            // Add external lyrics first to prevent the lrc file get overwritten on first scan
            var mediaStreams = new List<MediaStream>(mediaInfo.MediaStreams);
            AddExternalLyrics(audio, mediaStreams, options);
            var tryExtractEmbeddedLyrics = mediaStreams.All(s => s.Type != MediaStreamType.Lyric);

            if (!audio.IsLocked)
            {
                await FetchDataFromTags(audio, mediaInfo, options, tryExtractEmbeddedLyrics).ConfigureAwait(false);
                if (tryExtractEmbeddedLyrics)
                {
                    AddExternalLyrics(audio, mediaStreams, options);
                }
            }

            audio.HasLyrics = mediaStreams.Any(s => s.Type == MediaStreamType.Lyric);

            _mediaStreamRepository.SaveMediaStreams(audio.Id, mediaStreams, cancellationToken);

            if (audio is AudioBook && mediaInfo.Chapters is { Length: > 0 })
            {
                _chapterManager.SaveChapters(audio, mediaInfo.Chapters);
            }
        }

        /// <summary>
        /// Fetches data from the tags.
        /// </summary>
        /// <param name="audio">The <see cref="Audio"/>.</param>
        /// <param name="mediaInfo">The <see cref="Model.MediaInfo.MediaInfo"/>.</param>
        /// <param name="options">The <see cref="MetadataRefreshOptions"/>.</param>
        /// <param name="tryExtractEmbeddedLyrics">Whether to extract embedded lyrics to lrc file. </param>
        private async Task FetchDataFromTags(Audio audio, Model.MediaInfo.MediaInfo mediaInfo, MetadataRefreshOptions options, bool tryExtractEmbeddedLyrics)
        {
            var libraryOptions = _libraryManager.GetLibraryOptions(audio);
            Track track = new Track(audio.Path);

            WarnIfOnlyId3v1Tags(audio, track);

            // We should never use the property setter of the ATL.Track class.
            // That setter is meant for its own tag parser and external editor usage and will have unwanted side effects
            // For example, setting the Year property will also set the Date property, which is not what we want here.
            // To properly handle fallback values, we make a clone of those fields when valid.
            var trackTitle = (string.IsNullOrEmpty(track.Title) ? mediaInfo.Name : track.Title)?.Trim();
            var trackAlbum = (string.IsNullOrEmpty(track.Album) ? mediaInfo.Album : track.Album)?.Trim();
            var trackYear = track.Year is null or 0 ? mediaInfo.ProductionYear : track.Year;
            var trackTrackNumber = track.TrackNumber is null or 0 ? mediaInfo.IndexNumber : track.TrackNumber;
            var trackDiscNumber = track.DiscNumber is null or 0 ? mediaInfo.ParentIndexNumber : track.DiscNumber;

            // Some users may use a misbehaved tag editor that writes a null character in the tag when not allowed by the standard.
            trackTitle = GetSanitizedStringTag(trackTitle, audio.Path);
            trackAlbum = GetSanitizedStringTag(trackAlbum, audio.Path);
            var trackAlbumArtist = GetSanitizedStringTag(track.AlbumArtist, audio.Path);
            var trackArist = GetSanitizedStringTag(track.Artist, audio.Path);
            var trackComposer = GetSanitizedStringTag(track.Composer, audio.Path);
            var trackGenre = GetSanitizedStringTag(track.Genre, audio.Path);

            var peopleContext = new PeopleTagContext(track, options, libraryOptions, trackAlbumArtist, trackArist, trackComposer);
            UpdatePeople(audio, peopleContext);

            UpdateName(audio, trackTitle);

            var albumContext = new AlbumFieldsContext(options, trackAlbum, trackTrackNumber, trackDiscNumber);
            UpdateAlbumFields(audio, albumContext);

            if (track.Date.HasValue)
            {
                audio.PremiereDate = track.Date;
            }

            UpdateProductionYear(audio, trackYear);

            UpdateGenres(audio, options, libraryOptions, trackGenre);

            UpdateAudioBookMetadata(audio, track, options);

            UpdateTrackNormalizationGain(audio, track);

            UpdateAlbumNormalizationGain(audio, track);

            var idContext = new MusicBrainzIdContext(audio, track, options, libraryOptions);
            SetMusicBrainzProviderId(idContext, MetadataProvider.MusicBrainzArtist, new MusicBrainzTagKeys("MUSICBRAINZ_ARTISTID", "MusicBrainz Artist Id"));

            SetMusicBrainzProviderId(idContext, MetadataProvider.MusicBrainzAlbumArtist, new MusicBrainzTagKeys("MUSICBRAINZ_ALBUMARTISTID", "MusicBrainz Album Artist Id"));

            SetMusicBrainzProviderId(idContext, MetadataProvider.MusicBrainzAlbum, new MusicBrainzTagKeys("MUSICBRAINZ_ALBUMID", "MusicBrainz Album Id"));

            SetMusicBrainzProviderId(idContext, MetadataProvider.MusicBrainzReleaseGroup, new MusicBrainzTagKeys("MUSICBRAINZ_RELEASEGROUPID", "MusicBrainz Release Group Id"));

            SetMusicBrainzProviderId(idContext, MetadataProvider.MusicBrainzTrack, new MusicBrainzTagKeys("MUSICBRAINZ_RELEASETRACKID", "MusicBrainz Release Track Id"));

            SetRecordingProviderId(audio, track, options);

            await SaveEmbeddedLyrics(audio, track, options, tryExtractEmbeddedLyrics).ConfigureAwait(false);
        }

        private void SetRecordingProviderId(Audio audio, Track track, MetadataRefreshOptions options)
        {
            if (!ShouldSetProviderId(audio, options, MetadataProvider.MusicBrainzRecording))
            {
                return;
            }

            if (TryGetMusicBrainzTag(track, new MusicBrainzTagKeys("MUSICBRAINZ_TRACKID", "MusicBrainz Track Id"), out var recordingMbId))
            {
                audio.TrySetProviderId(MetadataProvider.MusicBrainzRecording, recordingMbId);
                return;
            }

            if (!HasUfidOwnerAndIdentifier(track, out var owner, out var identifier))
            {
                return;
            }

            // If tagged with MB Picard, the format is 'http://musicbrainz.org\0<recording MBID>'
            if (owner.Contains("musicbrainz.org", StringComparison.OrdinalIgnoreCase))
            {
                audio.TrySetProviderId(MetadataProvider.MusicBrainzRecording, identifier);
            }
        }

        private bool HasUfidOwnerAndIdentifier(Track track, [NotNullWhen(true)] out string? owner, [NotNullWhen(true)] out string? identifier)
        {
            owner = default;
            identifier = default;
            return TryGetSanitizedUFIDFields(track, out owner, out identifier) && !string.IsNullOrEmpty(owner) && !string.IsNullOrEmpty(identifier);
        }

        private void SetMusicBrainzProviderId(MusicBrainzIdContext context, MetadataProvider provider, MusicBrainzTagKeys keys)
        {
            if (ShouldSetProviderId(context.Audio, context.Options, provider))
            {
                if (TryGetMusicBrainzTag(context.Track, keys, out var tag))
                {
                    var id = GetFirstMusicBrainzId(tag, context.LibraryOptions.UseCustomTagDelimiters, new CustomDelimiters(context.LibraryOptions.GetCustomTagDelimiters(), context.LibraryOptions.DelimiterWhitelist));
                    context.Audio.TrySetProviderId(provider, id);
                }
            }
        }

        private static void AddNamedPeople(List<PersonInfo> people, string[] names, PersonKind kind)
        {
            foreach (var name in names)
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    PeopleHelper.AddPerson(people, new PersonInfo
                    {
                        Name = name,
                        Type = kind
                    });
                }
            }
        }

        private static HashSet<string> AddAuthors(List<PersonInfo> people, string[] albumArtists, string[] performers)
        {
            var authorSource = albumArtists.Length > 0 ? albumArtists : performers;
            var authorNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var author in authorSource)
            {
                if (!string.IsNullOrWhiteSpace(author))
                {
                    authorNames.Add(author.Trim());
                    PeopleHelper.AddPerson(people, new PersonInfo
                    {
                        Name = author.Trim(),
                        Type = PersonKind.Author
                    });
                }
            }

            return authorNames;
        }

        private static void AddNarrators(List<PersonInfo> people, string? trackComposer)
        {
            // Composer tag = Narrator (Audiobookshelf and other tools use Composer for narrator)
            if (!string.IsNullOrWhiteSpace(trackComposer))
            {
                foreach (var composer in trackComposer.Split(InternalValueSeparator))
                {
                    if (!string.IsNullOrWhiteSpace(composer))
                    {
                        PeopleHelper.AddPerson(people, new PersonInfo
                        {
                            Name = composer.Trim(),
                            Type = PersonKind.Narrator
                        });
                    }
                }
            }
        }

        private static void AddCastPerformers(List<PersonInfo> people, string[] performers, HashSet<string> authorNames)
        {
            // Any performers not already listed as authors get added as cast
            foreach (var performer in performers)
            {
                if (!string.IsNullOrWhiteSpace(performer) && !authorNames.Contains(performer.Trim()))
                {
                    PeopleHelper.AddPerson(people, new PersonInfo
                    {
                        Name = performer.Trim(),
                        Type = PersonKind.Actor
                    });
                }
            }
        }

        private string[] GetArtistNames(Track track, LibraryOptions libraryOptions, string tagName, string? trackArtist)
        {
            string[]? names = null;
            if (libraryOptions.PreferNonstandardArtistsTag)
            {
                TryGetSanitizedAdditionalFields(track, tagName, out var tagString);
                if (tagString is not null)
                {
                    names = tagString.Split(InternalValueSeparator);
                }
            }

            if (names is null || names.Length == 0)
            {
                names = string.IsNullOrEmpty(trackArtist) ? [] : trackArtist.Split(InternalValueSeparator);
            }

            if (libraryOptions.UseCustomTagDelimiters)
            {
                names = names.SelectMany(a => SplitWithCustomDelimiter(a, new CustomDelimiters(libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist))).ToArray();
            }

            return names;
        }

        private static void UpdateArtistFields(Audio audio, MetadataRefreshOptions options, string[] performers, string[] albumArtists)
        {
            if (options.ReplaceAllMetadata && performers.Length != 0)
            {
                audio.Artists = performers;
            }
            else if (ShouldFillMissingArtists(audio, options))
            {
                audio.Artists = performers;
            }

            if (albumArtists.Length == 0)
            {
                // Album artists not provided, fall back to performers (artists).
                albumArtists = performers;
            }

            if (options.ReplaceAllMetadata && albumArtists.Length != 0)
            {
                audio.AlbumArtists = albumArtists;
            }
            else if (ShouldFillMissingAlbumArtists(audio, options))
            {
                audio.AlbumArtists = albumArtists;
            }
        }

        private void UpdateTrackNormalizationGain(Audio audio, Track track)
        {
            TryGetSanitizedAdditionalFields(track, "REPLAYGAIN_TRACK_GAIN", out var trackGainTag);

            if (trackGainTag is not null)
            {
                if (trackGainTag.EndsWith("db", StringComparison.OrdinalIgnoreCase))
                {
                    trackGainTag = trackGainTag[..^2].Trim();
                }

                if (float.TryParse(trackGainTag, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value))
                {
                    audio.NormalizationGain = value;
                }
            }
        }

        private void UpdateAlbumNormalizationGain(Audio audio, Track track)
        {
            if (audio.AlbumEntity is not null && !audio.AlbumEntity.NormalizationGain.HasValue)
            {
                TryGetSanitizedAdditionalFields(track, "REPLAYGAIN_ALBUM_GAIN", out var trackAlbumGainTag);

                if (trackAlbumGainTag is not null)
                {
                    if (trackAlbumGainTag.EndsWith("db", StringComparison.OrdinalIgnoreCase))
                    {
                        trackAlbumGainTag = trackAlbumGainTag[..^2].Trim();
                    }

                    if (float.TryParse(trackAlbumGainTag, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value))
                    {
                        audio.AlbumEntity.NormalizationGain = value;
                    }
                }
            }
        }

        private bool TryGetMusicBrainzTag(Track track, MusicBrainzTagKeys keys, [NotNullWhen(true)] out string? tag)
        {
            return (TryGetSanitizedAdditionalFields(track, keys.Key, out tag)
                    || TryGetSanitizedAdditionalFields(track, keys.FallbackKey, out tag))
                   && !string.IsNullOrEmpty(tag);
        }

        private async Task SaveEmbeddedLyrics(Audio audio, Track track, MetadataRefreshOptions options, bool tryExtractEmbeddedLyrics)
        {
            // Save extracted lyrics if they exist,
            // and if the audio doesn't yet have lyrics.
            // ATL supports both SRT and LRC formats as synchronized lyrics, but we only want to save LRC format.
            var supportedLyrics = track.Lyrics.Where(l => l.Format != LyricsInfo.LyricsFormat.SRT).ToList();
            var candidateSynchronizedLyric = supportedLyrics.FirstOrDefault(l => l.Format is not LyricsInfo.LyricsFormat.UNSYNCHRONIZED and not LyricsInfo.LyricsFormat.OTHER && l.SynchronizedLyrics is not null);
            var candidateUnsynchronizedLyric = supportedLyrics.FirstOrDefault(l => l.Format is LyricsInfo.LyricsFormat.UNSYNCHRONIZED or LyricsInfo.LyricsFormat.OTHER && l.UnsynchronizedLyrics is not null);
            var lyrics = candidateSynchronizedLyric is not null ? candidateSynchronizedLyric.FormatSynch() : candidateUnsynchronizedLyric?.UnsynchronizedLyrics;
            if (ShouldSaveLyrics(lyrics, options, tryExtractEmbeddedLyrics))
            {
                await _lyricManager.SaveLyricAsync(audio, "lrc", lyrics).ConfigureAwait(false);
            }
        }

        private static bool ShouldSaveLyrics([NotNullWhen(true)] string? lyrics, MetadataRefreshOptions options, bool tryExtractEmbeddedLyrics)
        {
            return !string.IsNullOrWhiteSpace(lyrics)
                && (tryExtractEmbeddedLyrics || options.ReplaceAllMetadata);
        }

        private void UpdateProductionYear(Audio audio, int? trackYear)
        {
            if (trackYear.HasValue)
            {
                var year = trackYear.Value;
                audio.ProductionYear = year;

                // ATL library handles such fallback this with its own internal logic, but we also need to handle it here for the ffprobe fallbacks.
                if (!audio.PremiereDate.HasValue)
                {
                    try
                    {
                        audio.PremiereDate = new DateTime(year, 01, 01);
                    }
                    catch (ArgumentOutOfRangeException ex)
                    {
                        _logger.LogError(ex, "Error parsing YEAR tag in {File}. '{TagValue}' is an invalid year", audio.Path, trackYear);
                    }
                }
            }
        }

        private void UpdateGenres(Audio audio, MetadataRefreshOptions options, LibraryOptions libraryOptions, string? trackGenre)
        {
            if (!audio.LockedFields.Contains(MetadataField.Genres))
            {
                var genres = string.IsNullOrEmpty(trackGenre) ? [] : trackGenre.Split(InternalValueSeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                if (libraryOptions.UseCustomTagDelimiters)
                {
                    genres = genres.SelectMany(g => SplitWithCustomDelimiter(g, new CustomDelimiters(libraryOptions.GetCustomTagDelimiters(), libraryOptions.DelimiterWhitelist))).ToArray();
                }

                genres = genres.Trimmed().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                if (ShouldReplaceGenres(audio, options))
                {
                    audio.Genres = genres;
                }
            }
        }

        private static bool ShouldReplaceGenres(Audio audio, MetadataRefreshOptions options)
        {
            return options.ReplaceAllMetadata || audio.Genres is null || audio.Genres.Length == 0 || audio.Genres.All(string.IsNullOrWhiteSpace);
        }

        private void UpdateStudios(Audio audio, Track track, MetadataRefreshOptions options)
        {
            // Publisher → Studio
            var trackPublisher = GetSanitizedStringTag(track.Publisher, audio.Path);
            if (ShouldReplaceStudios(audio, options, trackPublisher))
            {
                audio.SetStudios(new[] { trackPublisher! });
            }
        }

        private static bool ShouldReplaceStudios(Audio audio, MetadataRefreshOptions options, string? trackPublisher)
        {
            return !string.IsNullOrWhiteSpace(trackPublisher)
                && (options.ReplaceAllMetadata || audio.Studios is null || audio.Studios.Length == 0);
        }

        private void UpdateOverview(Audio audio, Track track, MetadataRefreshOptions options)
        {
            if (!audio.LockedFields.Contains(MetadataField.Overview))
            {
                var trackDescription = GetSanitizedStringTag(track.Description, audio.Path);
                var trackComment = GetSanitizedStringTag(track.Comment, audio.Path);
                var overview = !string.IsNullOrWhiteSpace(trackDescription) ? trackDescription : trackComment;

                if (!string.IsNullOrWhiteSpace(overview))
                {
                    if (options.ReplaceAllMetadata || string.IsNullOrEmpty(audio.Overview))
                    {
                        audio.Overview = overview;
                    }
                }
            }
        }

        private static void AddMusicTrackPeople(List<PersonInfo> people, string[] albumArtists, string[] performers, string? trackComposer)
        {
            // Standard music track handling
            AddNamedPeople(people, albumArtists, PersonKind.AlbumArtist);

            AddNamedPeople(people, performers, PersonKind.Artist);

            if (!string.IsNullOrWhiteSpace(trackComposer))
            {
                foreach (var composer in trackComposer.Split(InternalValueSeparator))
                {
                    if (!string.IsNullOrWhiteSpace(composer))
                    {
                        PeopleHelper.AddPerson(people, new PersonInfo
                        {
                            Name = composer,
                            Type = PersonKind.Composer
                        });
                    }
                }
            }
        }

        private void UpdatePeople(Audio audio, PeopleTagContext context)
        {
            if (audio.SupportsPeople && !audio.LockedFields.Contains(MetadataField.Cast))
            {
                var people = new List<PersonInfo>();
                string[]? albumArtists = GetArtistNames(context.Track, context.LibraryOptions, "ALBUMARTISTS", context.TrackAlbumArtist);

                string[]? performers = GetArtistNames(context.Track, context.LibraryOptions, "ARTISTS", context.TrackArist);

                var isAudioBook = audio is AudioBook;

                if (isAudioBook)
                {
                    // For audiobooks: AlbumArtists/Performers = Author, NARRATOR tag = Narrator,
                    // ILLUSTRATOR tag = Illustrator, Composer = fallback Narrator, other performers = Cast.
                    // If album_artist is missing, fall back to artist/performers for the author role.
                    var authorNames = AddAuthors(people, albumArtists, performers);

                    AddNarrators(people, context.TrackComposer);

                    AddCastPerformers(people, performers, authorNames);
                }
                else
                {
                    AddMusicTrackPeople(people, albumArtists, performers, context.TrackComposer);
                }

                _libraryManager.UpdatePeople(audio, people);

                UpdateArtistFields(audio, context.Options, performers, albumArtists);
            }
        }

        private static bool ShouldSetProviderId(Audio audio, MetadataRefreshOptions options, MetadataProvider provider)
        {
            return options.ReplaceAllMetadata || !audio.TryGetProviderId(provider, out _);
        }

        private static bool ShouldFillMissingArtists(Audio audio, MetadataRefreshOptions options)
        {
            return !options.ReplaceAllMetadata
                   && (audio.Artists is null || audio.Artists.Count == 0);
        }

        private static bool ShouldFillMissingAlbumArtists(Audio audio, MetadataRefreshOptions options)
        {
            return !options.ReplaceAllMetadata
                   && (audio.AlbumArtists is null || audio.AlbumArtists.Count == 0);
        }

        private void UpdateAudioBookMetadata(Audio audio, Track track, MetadataRefreshOptions options)
        {
            // Audiobook-specific metadata: Overview, Publisher, Series
            if (audio is AudioBook audioBook)
            {
                UpdateOverview(audio, track, options);

                UpdateStudios(audio, track, options);
            }
        }

        private void WarnIfOnlyId3v1Tags(Audio audio, Track track)
        {
            if (track.MetadataFormats
                .All(mf => string.Equals(mf.ShortName, "ID3v1", StringComparison.OrdinalIgnoreCase)))
            {
                _logger.LogWarning("File {File} only has ID3v1 tags, some fields may be truncated", audio.Path);
            }
        }

        private static void UpdateName(Audio audio, string? trackTitle)
        {
            if (!audio.LockedFields.Contains(MetadataField.Name) && !string.IsNullOrEmpty(trackTitle))
            {
                audio.Name = trackTitle;
            }
        }

        private static void UpdateAlbumFields(Audio audio, AlbumFieldsContext context)
        {
            if (context.Options.ReplaceAllMetadata)
            {
                audio.Album = context.TrackAlbum;
                audio.IndexNumber = context.TrackTrackNumber;
                audio.ParentIndexNumber = context.TrackDiscNumber;
            }
            else
            {
                audio.Album ??= context.TrackAlbum;
                audio.IndexNumber ??= context.TrackTrackNumber;
                audio.ParentIndexNumber ??= context.TrackDiscNumber;
            }
        }

        private void AddExternalLyrics(
            Audio audio,
            List<MediaStream> currentStreams,
            MetadataRefreshOptions options)
        {
            var startIndex = currentStreams.Count == 0 ? 0 : (currentStreams.Select(i => i.Index).Max() + 1);
            var externalLyricFiles = _lyricResolver.GetExternalStreams(audio, startIndex, options.DirectoryService, false);

            audio.LyricFiles = externalLyricFiles.Select(i => i.Path).Distinct().ToArray();
            if (externalLyricFiles.Count > 0)
            {
                currentStreams.Add(externalLyricFiles[0]);
            }
        }

        private List<string> SplitWithCustomDelimiter(string val, CustomDelimiters delimiters)
        {
            var items = new List<string>();
            var temp = val;
            foreach (var whitelistItem in delimiters.Whitelist)
            {
                if (string.IsNullOrWhiteSpace(whitelistItem))
                {
                    continue;
                }

                var originalTemp = temp;
                temp = temp.Replace(whitelistItem, string.Empty, StringComparison.OrdinalIgnoreCase);

                if (!string.Equals(temp, originalTemp, StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(whitelistItem);
                }
            }

            var items2 = temp.Split(delimiters.TagDelimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).DistinctNames();
            items.AddRange(items2);

            return items;
        }

        // MusicBrainz IDs are multi-value tags, so we need to split them
        // However, our current provider can only have one single ID, which means we need to pick the first one
        private string? GetFirstMusicBrainzId(string tag, bool useCustomTagDelimiters, CustomDelimiters delimiters)
        {
            var val = tag.Split(InternalValueSeparator).FirstOrDefault();
            if (val is not null && useCustomTagDelimiters)
            {
                val = SplitWithCustomDelimiter(val, delimiters).FirstOrDefault();
            }

            return val;
        }

        private string? GetSanitizedStringTag(string? tag, string filePath)
        {
            if (string.IsNullOrEmpty(tag))
            {
                return null;
            }

            var result = tag.TruncateAtNull();
            if (result.Length != tag.Length)
            {
                _logger.LogWarning("Audio file {File} contains a null character in its tag, but this is not allowed by its tagging standard. All characters after the null char will be discarded. Please fix your file", filePath);
            }

            return result;
        }

        private bool TryGetSanitizedAdditionalFields(Track track, string field, out string? value)
        {
            var hasField = TryGetAdditionalFieldWithFallback(track, field, out value);
            value = GetSanitizedStringTag(value, track.Path);
            return hasField;
        }

        private bool TryGetSanitizedUFIDFields(Track track, out string? owner, out string? identifier)
        {
            var hasField = TryGetAdditionalFieldWithFallback(track, "UFID", out string? value);
            if (hasField && !string.IsNullOrEmpty(value))
            {
                string[] parts = value.Split('\0');
                if (parts.Length == 2)
                {
                    owner = GetSanitizedStringTag(parts[0], track.Path);
                    identifier = GetSanitizedStringTag(parts[1], track.Path);
                    return true;
                }
            }

            owner = null;
            identifier = null;
            return false;
        }

        // Build the explicit mka-style fallback key (e.g., ARTISTS -> track.artists, "MusicBrainz Artist Id" -> track.musicbrainz_artist_id)
        private static string GetMkaFallbackKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return key;
            }

            var normalized = key.Trim().Replace(' ', '_').ToLowerInvariant();
            return "track." + normalized;
        }

        // First try the normal key exactly; if missing, try the mka-style fallback key.
        private bool TryGetAdditionalFieldWithFallback(Track track, string key, out string? value)
        {
            // Prefer the normal key (as-is, case-sensitive)
            if (track.AdditionalFields.TryGetValue(key, out value))
            {
                return true;
            }

            // Fallback to mka-style: "track." + lower-case(original key)
            var fallbackKey = GetMkaFallbackKey(key);
            if (track.AdditionalFields.TryGetValue(fallbackKey, out value))
            {
                return true;
            }

            value = null;
            return false;
        }

        private readonly record struct PeopleTagContext(Track Track, MetadataRefreshOptions Options, LibraryOptions LibraryOptions, string? TrackAlbumArtist, string? TrackArist, string? TrackComposer);

        private readonly record struct MusicBrainzIdContext(Audio Audio, Track Track, MetadataRefreshOptions Options, LibraryOptions LibraryOptions);

        private readonly record struct MusicBrainzTagKeys(string Key, string FallbackKey);

        private readonly record struct CustomDelimiters(char[] TagDelimiters, string[] Whitelist);

        private readonly record struct AlbumFieldsContext(MetadataRefreshOptions Options, string? TrackAlbum, int? TrackTrackNumber, int? TrackDiscNumber);
    }
}
