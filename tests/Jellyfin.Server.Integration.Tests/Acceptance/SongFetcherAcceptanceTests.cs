using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a song keeps of its own tags when an online source for songs, as a plugin can add one,
/// answers for it: its artists, its album and its MusicBrainz album, album artist and release
/// group; when the library is scanned, when the song is refreshed in full, and when it is
/// refreshed in full replacing all its metadata. The songs are tagged fully, not at all, the
/// same as the source, or the source answers with nothing but a name.
/// </summary>
/// <remarks>
/// The source is a stand-in added to this server's providers alone, and only for this library;
/// it answers from a table by the song's file name. Tags come from the files and from the
/// stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/>.
/// </remarks>
public sealed class SongFetcherAcceptanceTests : IClassFixture<SongFetcherAcceptanceTests.SongFetcherFactory>
{
    private const string Suite = "SongFetcher";

    private static readonly (string File, (string Key, string Value)[] Tags)[] _songs =
    [
        ("Tagged", [("TITLE", "Tagged"), ("ARTIST", "Band"), ("ALBUM", "Tag Album"), ("MUSICBRAINZ_ALBUMID", "aaaaaaaa-0000-0000-0000-000000000001")]),
        ("Bare", [("TITLE", "Bare")]),
        ("Quiet", [("TITLE", "Quiet"), ("ARTIST", "Band"), ("ALBUM", "Tag Album"), ("MUSICBRAINZ_ALBUMID", "aaaaaaaa-0000-0000-0000-000000000001"), ("MUSICBRAINZ_ALBUMARTISTID", "aaaaaaaa-0000-0000-0000-000000000002")]),
        ("Same", [("TITLE", "Same"), ("ARTIST", "Band"), ("MUSICBRAINZ_ALBUMID", "cccccccc-0000-0000-0000-000000000001"), ("MUSICBRAINZ_RELEASEGROUPID", "cccccccc-0000-0000-0000-000000000003")]),
    ];

    private readonly SongFetcherFactory _factory;

    public SongFetcherAcceptanceTests(SongFetcherFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SongFetcher_MatchRecording()
    {
        // A rerun in the same process counts its own calls only.
        StandInSongSource.Calls.Clear();

        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "songfetcher-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);
        foreach (var (file, tags) in _songs)
        {
            var relative = $"Band/Album/{file}.flac";
            OfflineLibraries.Write(root, relative, TaggedAudioAcceptanceTests.Flac(tags));
            var probeTags = string.Join(", ", tags.Select(t => $"\"{t.Key}\": \"{t.Value}\""));
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""
                { "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "channels": 2, "sample_rate": "44100" } ],
                  "format": { "format_name": "flac", "duration": "60", "tags": { {{probeTags}} } } }
                """);
        }

        // The stand-in is internal, so the server does not find it on its own: it is added to this
        // server's providers only.
        var host = _factory.Services.GetRequiredService<IServerApplicationHost>();
        _factory.Services.GetRequiredService<IProviderManager>().AddParts(
            host.GetExports<IImageProvider>(),
            host.GetExports<IMetadataService>(),
            [.. host.GetExports<IMetadataProvider>(), new StandInSongSource()],
            host.GetExports<IMetadataSaver>(),
            host.GetExports<IExternalId>(),
            host.GetExports<IExternalUrlProvider>());
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Fetched Songs", "music", root);
        await UseSourceForSongsAsync(client, recorder);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var songs = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Audio&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(s => s["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .Select(s => (File: Path.GetFileNameWithoutExtension(s["Path"]!.GetValue<string>()), Id: s["Id"]!.GetValue<string>()))
            .OrderBy(s => s.File, StringComparer.Ordinal)
            .ToArray();
        await NoteAsync("after the scan");

        foreach (var replace in new[] { false, true })
        {
            foreach (var (_, id) in songs)
            {
                await _factory.WhileRefreshingAsync(async () =>
                {
                    using var response = await client.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=None&replaceAllMetadata={replace.ToString().ToLowerInvariant()}", UriKind.Relative), null, token);
                    response.EnsureSuccessStatusCode();
                });
            }

            await NoteAsync(replace ? "after a full refresh replacing all metadata" : "after a full refresh");
        }

        recorder.Verify(Suite, "song-fetcher");

        async Task NoteAsync(string step)
        {
            recorder.Note($"== {step}");
            foreach (var (file, id) in songs)
            {
                var song = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&ids={id}&fields=ProviderIds", token))!["Items"]![0]!;
                var artists = string.Join(", ", (song["Artists"] as JsonArray ?? []).Select(a => a!.ToString()));
                var ids = string.Join(", ", (song["ProviderIds"] as JsonObject ?? []).Where(p => p.Key.StartsWith("MusicBrainz", StringComparison.Ordinal)).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
                recorder.Note($"{file}: artists [{artists}], album {song["Album"]?.ToString() ?? "-"}, ids [{ids}], asked the source {StandInSongSource.Calls.GetValueOrDefault(file)} times");
            }
        }
    }

    private static async Task UseSourceForSongsAsync(HttpClient client, HttpRecorder recorder)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == "Fetched Songs")!;
        var options = folder["LibraryOptions"]!.AsObject();
        foreach (var type in (options["TypeOptions"] as JsonArray ?? []).OfType<JsonObject>().Where(t => t["Type"]?.ToString() == "Audio"))
        {
            type["MetadataFetchers"] = new JsonArray(StandInSongSource.SourceName);
            type["MetadataFetcherOrder"] = new JsonArray(StandInSongSource.SourceName);
        }

        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token);
        recorder.Note($"the source is used for songs: {(int)response.StatusCode}");
    }

    /// <summary>
    /// An online source for songs, answering from a table by the song's file name.
    /// </summary>
    internal sealed class StandInSongSource : IRemoteMetadataProvider<Audio, SongInfo>
    {
        public const string SourceName = "Stand-in Songs";

        public static ConcurrentDictionary<string, int> Calls { get; } = new(StringComparer.Ordinal);

        public string Name => SourceName;

        public Task<MetadataResult<Audio>> GetMetadata(SongInfo info, CancellationToken cancellationToken)
        {
            var file = Path.GetFileNameWithoutExtension(info.Path ?? string.Empty);
            Calls.AddOrUpdate(file, 1, (_, count) => count + 1);
            var song = new Audio { Name = file };
            switch (file)
            {
                case "Tagged":
                case "Bare":
                    song.Artists = file == "Tagged" ? ["band", "Guest"] : ["Remote Artist"];
                    song.Album = "Remote Album";
                    song.SetProviderId(MetadataProvider.MusicBrainzAlbum, "bbbbbbbb-0000-0000-0000-000000000001");
                    song.SetProviderId(MetadataProvider.MusicBrainzAlbumArtist, "bbbbbbbb-0000-0000-0000-000000000002");
                    song.SetProviderId(MetadataProvider.MusicBrainzReleaseGroup, "bbbbbbbb-0000-0000-0000-000000000003");
                    break;
                case "Same":
                    song.Artists = ["Band"];
                    song.SetProviderId(MetadataProvider.MusicBrainzAlbum, "cccccccc-0000-0000-0000-000000000001");
                    song.SetProviderId(MetadataProvider.MusicBrainzReleaseGroup, "cccccccc-0000-0000-0000-000000000003");
                    break;
                default:
                    break;
            }

            return Task.FromResult(new MetadataResult<Audio> { HasMetadata = true, Item = song });
        }

        public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SongInfo searchInfo, CancellationToken cancellationToken)
            => Task.FromResult(Enumerable.Empty<RemoteSearchResult>());

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its providers include the stand-in source.
    /// </summary>
    public sealed class SongFetcherFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
