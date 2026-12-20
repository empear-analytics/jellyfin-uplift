using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the NFO saver writes of details that cannot be edited over HTTP: the stream details with a
/// run time, each of the five 3D formats, remote trailers (one on YouTube, one elsewhere), the
/// original language, an aspect ratio; the MusicBrainz album artist and release group ids of an
/// album; and the TVRage id of a series. The details are set on the server and the items saved.
/// Recorded: the lines of each NFO file that carry them.
/// </summary>
public sealed class NfoMediaInfoAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NfoMediaInfo";

    private static readonly string[] _shown =
    [
        "<fileinfo", "<streamdetails", "<video", "<audio", "<codec", "<width", "<height", "<aspect", "<duration", "<format3d", "<trailer",
        "<originallanguage", "<musicbrainz", "<tvrageid", "<runtime"
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public NfoMediaInfoAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NfoMediaInfo_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfo-media-info-" + Path.GetFileName(_factory.Root));
        var formats = new (string Name, Video3DFormat? Format)[]
        {
            ("Flat (2001)", null),
            ("Full Side (2002)", Video3DFormat.FullSideBySide),
            ("Full Top (2003)", Video3DFormat.FullTopAndBottom),
            ("Half Side (2004)", Video3DFormat.HalfSideBySide),
            ("Half Top (2005)", Video3DFormat.HalfTopAndBottom),
            ("Mvc (2006)", Video3DFormat.MVC),
        };
        foreach (var (name, _) in formats)
        {
            OfflineLibraries.Write(root, $"movies/{name}/{name}.mkv");
        }

        OfflineLibraries.Write(root, "shows/Rage Show/Season 1/Rage Show S01E01.mkv");
        OfflineLibraries.Write(root, "music/Brainz Band/Brainz Album/01 - Brainz Song.mp3");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Media Movies", "movies", Path.Combine(root, "movies"), saveNfo: true);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Media Shows", "tvshows", Path.Combine(root, "shows"), saveNfo: true);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Media Music", "music", Path.Combine(root, "music"), saveNfo: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var streams = _factory.Services.GetRequiredService<IMediaStreamRepository>();
        T Find<T>(string folder)
            where T : BaseItem
            => libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKindOf<T>()], Recursive = true })
                .OfType<T>()
                .Single(i => i.Path is not null && i.Path.Replace('\\', '/').Contains(folder, StringComparison.Ordinal));

        foreach (var (name, format) in formats)
        {
            var movie = Find<MediaBrowser.Controller.Entities.Movies.Movie>($"movies/{name}/");
            streams.SaveMediaStreams(
                movie.Id,
                [
                    new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = 1920, Height = 1080, AspectRatio = "16:9", IsDefault = true },
                    new MediaStream { Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, IsDefault = true },
                ],
                CancellationToken.None);
            movie.RunTimeTicks = TimeSpan.FromSeconds(5432.9).Ticks;
            movie.Video3DFormat = format;
            if (format is null)
            {
                movie.OriginalLanguage = "sv";
                movie.RemoteTrailers = [new MediaUrl { Url = "https://www.youtube.com/watch?v=flat123" }, new MediaUrl { Url = "https://trailers.example.org/flat.mp4" }];
            }

            await movie.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
            Note(recorder, root, $"movies/{name}/movie.nfo");
        }

        var series = Find<MediaBrowser.Controller.Entities.TV.Series>("shows/Rage Show");
        series.SetProviderId(MetadataProvider.TvRage, "3000");
        await series.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
        Note(recorder, root, "shows/Rage Show/tvshow.nfo");

        var album = Find<MediaBrowser.Controller.Entities.Audio.MusicAlbum>("music/Brainz Band/Brainz Album");
        album.SetProviderId(MetadataProvider.MusicBrainzAlbumArtist, "4f9f3d6e-0000-4000-8000-00000000aaaa");
        album.SetProviderId(MetadataProvider.MusicBrainzReleaseGroup, "4f9f3d6e-0000-4000-8000-00000000bbbb");
        await album.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
        Note(recorder, root, "music/Brainz Band/Brainz Album/album.nfo");

        recorder.Verify(Suite, "flow-nfo-media-info");
    }

    private static Jellyfin.Data.Enums.BaseItemKind BaseItemKindOf<T>()
        => Enum.Parse<Jellyfin.Data.Enums.BaseItemKind>(typeof(T).Name);

    private static void Note(HttpRecorder recorder, string root, string relative)
    {
        var path = Path.Combine(root, relative);
        if (!File.Exists(path))
        {
            recorder.Note($"-- {relative}: (no file)");
            return;
        }

        var lines = File.ReadAllText(path).ReplaceLineEndings("\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => _shown.Any(s => l.StartsWith(s, StringComparison.Ordinal) || l.StartsWith("</" + s[1..], StringComparison.Ordinal)));
        recorder.Note($"-- {relative}:\n  " + string.Join("\n  ", lines));
    }
}
