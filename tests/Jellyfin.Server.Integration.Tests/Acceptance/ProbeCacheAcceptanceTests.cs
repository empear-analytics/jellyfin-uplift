using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the media source manager fills in when a plugin asks it to probe a media source:
/// files and live streams, with and without a cache key, a cached answer that is reused
/// although the stream changed, a cache file that does not parse, audio and video probes,
/// the video bitrate guessed from the width, and which media source an item returns for an
/// id and for a live stream id.
/// </summary>
/// <remarks>
/// Nothing in the server itself calls <see cref="IMediaSourceManager.AddMediaInfoWithProbe"/>;
/// it is there for plugins, so this suite calls it in process. The stand-in for ffprobe of
/// <see cref="ProbedMediaAcceptanceTests"/> answers with the .probe.json beside each path.
/// </remarks>
public sealed class ProbeCacheAcceptanceTests : IClassFixture<ProbeCacheAcceptanceTests.ProbeCacheFactory>
{
    private const string Suite = "ProbeCache";

    private const string AudioProbe = """
        {
          "streams": [
            { "index": 0, "codec_name": "mp3", "codec_type": "audio", "channels": 2, "sample_rate": "44100", "bit_rate": "320000" },
            { "index": 1, "codec_name": "mjpeg", "codec_type": "video", "width": 500, "height": 500, "disposition": { "attached_pic": 1 } }
          ],
          "format": { "format_name": "mp3", "duration": "180.0" }
        }
        """;

    private readonly ProbeCacheFactory _factory;

    public ProbeCacheAcceptanceTests(ProbeCacheFactory factory)
    {
        _factory = factory;
    }

    private static string VideoProbe(int width, string container, string? language = "swe", bool bitrate = false)
        => $$"""
        {
          "streams": [
            { "index": 0, "codec_name": "h264", "codec_type": "video", "width": {{width}}, "height": {{width * 9 / 16}}, "is_avc": "true", "r_frame_rate": "25/1"{{(bitrate ? ", \"bit_rate\": \"5000000\"" : string.Empty)}} },
            { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2, "sample_rate": "48000", "bit_rate": "128000", "tags": { "language": "{{language}}" } },
            { "index": 2, "codec_name": "h264", "codec_type": "video", "width": 640, "height": 360 },
            { "index": 3, "codec_name": "ac3", "codec_type": "audio", "channels": 6, "sample_rate": "48000", "bit_rate": "384000", "tags": { "language": "eng" } },
            { "index": 4, "codec_name": "subrip", "codec_type": "subtitle", "tags": { "language": "swe" } }
          ],
          "format": { "format_name": "{{container}}", "duration": "60.0", "size": "1000000" }
        }
        """;

    [Fact]
    public async Task ProbeCache_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "probecache-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);
        var manager = _factory.Services.GetRequiredService<IMediaSourceManager>();
        var cache = Path.Combine(_factory.Services.GetRequiredService<IApplicationPaths>().CachePath, "mediainfo");

        string Media(string name, string probe)
        {
            OfflineLibraries.Write(root, name);
            OfflineLibraries.Write(root, name + ".probe.json", probe);
            return Path.Combine(root, name);
        }

        string CacheFiles()
            => Directory.Exists(cache) ? Directory.GetFiles(cache).Length.ToString(CultureInfo.InvariantCulture) : "none";

        async Task Probe(string label, string path, bool isAudio, string? cacheKey, bool isLiveStream, long? runTime = null)
        {
            var source = new MediaSourceInfo { Path = path, Protocol = MediaProtocol.File, RunTimeTicks = runTime, DefaultSubtitleStreamIndex = 4 };
            recorder.Note($"-- {label}: audio {isAudio}, cache key {cacheKey ?? "-"}, live {isLiveStream}, run time before {runTime?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
            try
            {
                await manager.AddMediaInfoWithProbe(source, isAudio, cacheKey!, false, isLiveStream, token);
                Describe(source);
            }
            catch (IOException ex)
            {
                recorder.Note($"throws {ex.GetType().Name}");
            }

            recorder.Note($"cache files {CacheFiles()}");
        }

        void Describe(MediaSourceInfo? source)
        {
            if (source is null)
            {
                recorder.Note("no media source");
                return;
            }

            recorder.Note($"container {source.Container ?? "-"}, bitrate {source.Bitrate?.ToString(CultureInfo.InvariantCulture) ?? "-"}, run time {source.RunTimeTicks?.ToString(CultureInfo.InvariantCulture) ?? "-"}, size {source.Size?.ToString(CultureInfo.InvariantCulture) ?? "-"}, analyze {source.AnalyzeDurationMs?.ToString(CultureInfo.InvariantCulture) ?? "-"} ms, default audio {source.DefaultAudioStreamIndex?.ToString(CultureInfo.InvariantCulture) ?? "-"}, default subtitle {source.DefaultSubtitleStreamIndex?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
            foreach (var stream in source.MediaStreams ?? [])
            {
                recorder.Note($"  {stream.Type} {stream.Codec} index {stream.Index}, language {stream.Language ?? "-"}, bitrate {stream.BitRate?.ToString(CultureInfo.InvariantCulture) ?? "-"}, avc {stream.IsAVC?.ToString() ?? "-"}, {stream.Width?.ToString(CultureInfo.InvariantCulture) ?? "-"}x{stream.Height?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
            }
        }

        // Files without a cache key; the video bitrate is guessed from the width when the probe has none.
        await Probe("file, 1280 wide", Media("plain.mkv", VideoProbe(1280, "matroska")), false, null, false, 123);
        foreach (var width in new[] { 3840, 1920, 1899, 720, 640 })
        {
            await Probe($"file, {width} wide", Media($"w{width}.mkv", VideoProbe(width, "matroska")), false, null, false);
        }

        await Probe("file with a video bitrate", Media("rated.mkv", VideoProbe(1920, "matroska", bitrate: true)), false, null, false);
        await Probe("audio file with a cover", Media("song.mp3", AudioProbe), true, null, false);
        await Probe("the same file probed as video", Path.Combine(root, "song.mp3"), false, null, false);

        // A key with nothing cached yet: the cache file is opened before anything checks it exists.
        await Probe("live stream, key channel-a, nothing cached", Media("a.ts", VideoProbe(1920, "mpegts")), false, "channel-a", true);

        // A cache file that does not parse is probed again and replaced; a live stream with a
        // cache key keeps one video and one audio stream, and the next stream with the same key
        // gets the cached answer.
        Directory.CreateDirectory(cache);
        var broken = Path.Combine(cache, ProbeCacheName("channel-b"));
        await File.WriteAllTextAsync(broken, "{ not json", token);
        await Probe("live stream, key channel-b, cache file broken", Media("b.ts", VideoProbe(1920, "mpegts")), false, "channel-b", true);
        recorder.Note($"cache file of channel-b replaced: {!(await File.ReadAllTextAsync(broken, token)).Contains("not json", StringComparison.Ordinal)}");
        await Probe("other live stream, same key", Media("c.ts", VideoProbe(720, "mpegts", "fin")), false, "channel-b", true);
        await Probe("live stream without a key", Path.Combine(root, "c.ts"), false, null, true, 600000000);

        // A file with a cache key keeps all its streams, and its cached answer outlives a change.
        var keyed = Media("d.mkv", VideoProbe(1280, "matroska"));
        await File.WriteAllTextAsync(Path.Combine(cache, ProbeCacheName("file-d")), "null", token);
        await Probe("file, key file-d, cache file null", keyed, false, "file-d", false);
        Media("d.mkv", VideoProbe(3840, "matroska", "nor"));
        await Probe("file changed, key file-d", keyed, false, "file-d", false);
        await Probe("audio probe, key file-d", keyed, true, "file-d", false);

        // Which media source an item returns.
        var video = new Video { Id = Guid.NewGuid(), Name = "In memory", Path = Media("item.mkv", VideoProbe(1280, "matroska")) };
        var id = video.Id.ToString("N", CultureInfo.InvariantCulture);
        recorder.Note("-- item, its own id");
        Describe(await manager.GetMediaSource(video, id, null!, false, token));
        recorder.Note($"id matches: {(await manager.GetMediaSource(video, id, null!, false, token))?.Id == id}");
        recorder.Note("-- item, another id");
        Describe(await manager.GetMediaSource(video, Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture), null!, false, token));
        recorder.Note("-- item, an unknown live stream id");
        Describe(await manager.GetMediaSource(video, id, "no-such-stream", false, token));
        recorder.Note("-- item, an empty live stream id");
        Describe(await manager.GetMediaSource(video, id, string.Empty, false, token));

        recorder.Verify(Suite, "probe-cache");
    }

    private static string ProbeCacheName(string key)
        => key.GetMD5().ToString("N", CultureInfo.InvariantCulture) + ".json";

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class ProbeCacheFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
