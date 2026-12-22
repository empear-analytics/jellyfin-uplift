using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Encoder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server makes of what ffprobe reports for a movie with chapters, tags, several audio
/// and subtitle streams and an attachment; an HDR movie; a FLAC track and an MP3 track with tags;
/// and a file ffprobe cannot read.
/// </summary>
/// <remarks>
/// This suite's server runs a stand-in for ffprobe: a small script that prints the JSON kept next
/// to each media file as "&lt;file&gt;.probe.json" (a shell script, or a batch file on Windows). The
/// path to it is set on the media encoder once the server has started, as the acceptance servers
/// skip finding ffmpeg.
/// </remarks>
public sealed class ProbedMediaAcceptanceTests : IClassFixture<ProbedMediaAcceptanceTests.ProbedMediaFactory>
{
    private const string Suite = "ProbedMedia";

    private const string MovieProbe = """
        {
          "streams": [
            { "index": 0, "codec_name": "h264", "codec_long_name": "H.264 / AVC", "profile": "High", "codec_type": "video", "codec_tag_string": "avc1", "width": 1920, "height": 1080, "coded_width": 1920, "coded_height": 1088, "has_b_frames": 2, "sample_aspect_ratio": "1:1", "display_aspect_ratio": "16:9", "pix_fmt": "yuv420p", "level": 41, "color_range": "tv", "color_space": "bt709", "color_transfer": "bt709", "color_primaries": "bt709", "field_order": "progressive", "refs": 4, "is_avc": "true", "nal_length_size": "4", "r_frame_rate": "24000/1001", "avg_frame_rate": "24000/1001", "time_base": "1/1000", "start_time": "0.000000", "bits_per_raw_sample": "8", "disposition": { "default": 1, "forced": 0 }, "tags": { "language": "eng", "title": "Main video", "BPS": "8000000" } },
            { "index": 1, "codec_name": "aac", "profile": "LC", "codec_type": "audio", "sample_fmt": "fltp", "sample_rate": "48000", "channels": 6, "channel_layout": "5.1", "bit_rate": "384000", "disposition": { "default": 1, "forced": 0, "comment": 0 }, "tags": { "language": "eng", "title": "Surround" } },
            { "index": 2, "codec_name": "ac3", "codec_type": "audio", "sample_rate": "48000", "channels": 2, "channel_layout": "stereo", "bit_rate": "192000", "disposition": { "default": 0, "visual_impaired": 1 }, "tags": { "language": "swe", "title": "Commentary" } },
            { "index": 3, "codec_name": "subrip", "codec_type": "subtitle", "disposition": { "default": 0, "forced": 1, "hearing_impaired": 0 }, "tags": { "language": "eng", "title": "Forced" } },
            { "index": 4, "codec_name": "hdmv_pgs_subtitle", "codec_type": "subtitle", "disposition": { "default": 0, "hearing_impaired": 1 }, "tags": { "language": "ger" } },
            { "index": 5, "codec_name": "ttf", "codec_type": "attachment", "tags": { "filename": "font.ttf", "mimetype": "application/x-truetype-font" } },
            { "index": 6, "codec_name": "mjpeg", "codec_type": "video", "width": 600, "height": 900, "disposition": { "attached_pic": 1 }, "tags": { "filename": "cover.jpg", "mimetype": "image/jpeg" } }
          ],
          "chapters": [
            { "id": 0, "time_base": "1/1000000000", "start": 0, "start_time": "0.000000", "end": 30000000000, "end_time": "30.000000", "tags": { "title": "Opening" } },
            { "id": 1, "time_base": "1/1000000000", "start": 30000000000, "start_time": "30.000000", "end": 60000000000, "end_time": "60.000000", "tags": { "title": "Chapter 2" } }
          ],
          "format": {
            "filename": "movie.mkv", "nb_streams": 7, "format_name": "matroska,webm", "format_long_name": "Matroska / WebM", "start_time": "0.000000", "duration": "5400.250000", "size": "123456789", "bit_rate": "8600000",
            "tags": { "title": "Probed Title From Tags", "DATE_RELEASED": "2011-05-06", "COMMENT": "A comment", "DESCRIPTION": "An overview from the container", "GENRE": "Drama;Thriller", "ARTIST": "Some Director", "encoder": "libebml" }
          }
        }
        """;

    private const string HdrProbe = """
        {
          "streams": [
            { "index": 0, "codec_name": "hevc", "profile": "Main 10", "codec_type": "video", "codec_tag_string": "hev1", "width": 3840, "height": 2160, "pix_fmt": "yuv420p10le", "level": 153, "color_range": "tv", "color_space": "bt2020nc", "color_transfer": "smpte2084", "color_primaries": "bt2020", "field_order": "tt", "r_frame_rate": "25/1", "avg_frame_rate": "25/1", "bits_per_raw_sample": "10",
              "side_data_list": [ { "side_data_type": "DOVI configuration record", "dv_version_major": 1, "dv_version_minor": 0, "dv_profile": 8, "dv_level": 6, "rpu_present_flag": 1, "el_present_flag": 0, "bl_present_flag": 1, "dv_bl_signal_compatibility_id": 1 }, { "side_data_type": "Display Matrix", "rotation": -90 } ],
              "disposition": { "default": 1 } },
            { "index": 1, "codec_name": "truehd", "codec_type": "audio", "sample_rate": "48000", "channels": 8, "channel_layout": "7.1", "bits_per_raw_sample": "24", "disposition": { "default": 1 }, "tags": { "language": "und" } }
          ],
          "format": { "filename": "hdr.mp4", "nb_streams": 2, "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "120.0", "size": "999999", "bit_rate": "40000000", "tags": { "major_brand": "isom" } }
        }
        """;

    private const string FlacProbe = """
        {
          "streams": [
            { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_fmt": "s32", "sample_rate": "96000", "channels": 2, "channel_layout": "stereo", "bits_per_raw_sample": "24", "disposition": { "default": 0 } },
            { "index": 1, "codec_name": "png", "codec_type": "video", "width": 500, "height": 500, "disposition": { "attached_pic": 1 }, "tags": { "comment": "Cover (front)" } }
          ],
          "format": {
            "filename": "song.flac", "nb_streams": 2, "format_name": "flac", "duration": "245.5", "size": "40000000", "bit_rate": "1300000",
            "tags": { "TITLE": "Probed Song", "ARTIST": "Probe Artist; Guest Artist", "ALBUM": "Probe Album", "album_artist": "Probe Artist", "track": "3/12", "disc": "1/2", "DATE": "2019-03-04", "GENRE": "Rock / Indie", "COMPOSER": "A Composer", "LYRICIST": "A Lyricist", "MUSICBRAINZ_ARTISTID": "11111111-1111-1111-1111-111111111111", "MUSICBRAINZ_ALBUMID": "22222222-2222-2222-2222-222222222222", "MUSICBRAINZ_TRACKID": "33333333-3333-3333-3333-333333333333", "MUSICBRAINZ_RELEASEGROUPID": "44444444-4444-4444-4444-444444444444", "REPLAYGAIN_TRACK_GAIN": "-7.5 dB", "LUFS": "-14" }
          }
        }
        """;

    private const string Mp3Probe = """
        {
          "streams": [
            { "index": 0, "codec_name": "mp3", "codec_type": "audio", "sample_rate": "44100", "channels": 1, "channel_layout": "mono", "bit_rate": "128000", "tags": { "encoder": "LAME3.100" } }
          ],
          "format": {
            "filename": "talk.mp3", "nb_streams": 1, "format_name": "mp3", "duration": "61.0", "size": "980000", "bit_rate": "128000",
            "tags": { "title": "Probed Talk", "artist": "Speaker", "album": "Talks", "track": "7", "date": "2001", "genre": "Speech", "TPE2": "Talk Series" }
          }
        }
        """;

    private readonly ProbedMediaFactory _factory;

    public ProbedMediaAcceptanceTests(ProbedMediaFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ProbedMedia_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "probed-" + Path.GetFileName(_factory.Root));
        UseStandInProbe(_factory, root);

        void Media(string relative, string? probe)
        {
            OfflineLibraries.Write(root, relative, "not real media");
            if (probe is not null)
            {
                OfflineLibraries.Write(root, relative + ".probe.json", probe);
            }
        }

        Media("movies/Probed Movie (2011)/Probed Movie (2011).mkv", MovieProbe);
        Media("movies/Hdr Movie (2020)/Hdr Movie (2020).mp4", HdrProbe);
        Media("movies/Unreadable (2001)/Unreadable (2001).mkv", "{ this is not json");
        Media("music/Probe Artist/Probe Album/03 - song.flac", FlacProbe);
        Media("music/Speaker/Talks/07 - talk.mp3", Mp3Probe);
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Probed Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Probed Music", "music", Path.Combine(root, "music"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Audio&fields=Path,MediaStreams,MediaSources,Chapters,Genres,Overview,ProviderIds,People,Studios,Tags,ProductionYear,PremiereDate,Width,Height&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var item in items)
        {
            recorder.Note($"-- {Path.GetRelativePath(root, item["Path"]!.GetValue<string>()).Replace('\\', '/')}");
            recorder.Note($"name \"{item["Name"]}\", type {item["Type"]}, run time {item["RunTimeTicks"]?.ToString() ?? "-"}, year {item["ProductionYear"]?.ToString() ?? "-"}, premiere {item["PremiereDate"]?.ToString() ?? "-"}, size {item["Width"]?.ToString() ?? "-"}x{item["Height"]?.ToString() ?? "-"}");
            recorder.Note($"overview \"{item["Overview"]?.ToString() ?? "-"}\", genres [{string.Join(", ", (item["Genres"] as JsonArray ?? []).Select(g => g!.ToString()))}], people [{string.Join(", ", (item["People"] as JsonArray ?? []).Select(p => $"{p!["Name"]} ({p["Type"]})"))}]");
            recorder.Note($"artists [{string.Join(", ", (item["Artists"] as JsonArray ?? []).Select(a => a!.ToString()))}], album artist {item["AlbumArtist"]?.ToString() ?? "-"}, album {item["Album"]?.ToString() ?? "-"}, track {item["IndexNumber"]?.ToString() ?? "-"}, disc {item["ParentIndexNumber"]?.ToString() ?? "-"}, normalization {item["NormalizationGain"]?.ToString() ?? "-"}");
            recorder.Note($"provider ids {string.Join(", ", (item["ProviderIds"] as JsonObject ?? []).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"))}");
            var source = (item["MediaSources"] as JsonArray)?.FirstOrDefault();
            recorder.Note($"source: container {source?["Container"]?.ToString() ?? "-"}, size {source?["Size"]?.ToString() ?? "-"}, bitrate {source?["Bitrate"]?.ToString() ?? "-"}, video type {source?["VideoType"]?.ToString() ?? "-"}");
            foreach (var stream in (item["MediaStreams"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var fields = new[] { "Type", "Codec", "Profile", "Language", "Title", "DisplayTitle", "Width", "Height", "BitDepth", "VideoRange", "VideoRangeType", "ColorSpace", "Channels", "ChannelLayout", "SampleRate", "BitRate", "IsDefault", "IsForced", "IsHearingImpaired", "IsInterlaced", "IsAVC", "RefFrames", "Level", "AspectRatio", "RealFrameRate", "DvProfile", "Rotation", "IsExternal" }
                    .Where(f => stream[f] is not null)
                    .Select(f => $"{f}={stream[f]}");
                recorder.Note($"  stream {stream["Index"]}: {string.Join(", ", fields)}");
            }

            foreach (var chapter in (item["Chapters"] as JsonArray ?? []).OfType<JsonObject>())
            {
                recorder.Note($"  chapter {chapter["Name"]} at {chapter["StartPositionTicks"]}");
            }
        }

        recorder.Verify(Suite, "flow-probed-media");
    }

    /// <summary>
    /// Writes the stand-in for ffprobe and sets the media encoder to run it. Asked about an input
    /// (-i), it prints "&lt;input&gt;.probe.json"; asked without one, as the keyframe extractor
    /// asks, it prints "&lt;last argument&gt;.keyframes" if there is one, and fails otherwise.
    /// </summary>
    internal static void UseStandInProbe(AcceptanceApplicationFactory factory, string root)
    {
        Directory.CreateDirectory(root);
        string script;
        if (OperatingSystem.IsWindows())
        {
            script = Path.Combine(root, "ffprobe.cmd");
            File.WriteAllText(script, "@echo off\r\nset \"last=\"\r\n:next\r\nif \"%~1\"==\"\" goto nomore\r\nif \"%~1\"==\"-i\" goto found\r\nset \"last=%~1\"\r\nshift\r\ngoto next\r\n:nomore\r\nif not defined last exit /b 1\r\nif not exist \"%last%.keyframes\" exit /b 1\r\ntype \"%last%.keyframes\"\r\nexit /b 0\r\n:found\r\nset input=%2\r\nset input=%input:file:=%\r\nset input=%input:\"=%\r\ntype \"%input%.probe.json\"\r\n");
        }
        else
        {
            script = Path.Combine(root, "ffprobe");
            File.WriteAllText(script, "#!/bin/sh\nlast=\nwhile [ $# -gt 0 ]; do\n  if [ \"$1\" = \"-i\" ]; then\n    input=\"${2#file:}\"\n    cat \"$input.probe.json\"\n    exit $?\n  fi\n  last=\"$1\"\n  shift\ndone\n[ -n \"$last\" ] && [ -f \"$last.keyframes\" ] && cat \"$last.keyframes\" && exit 0\nexit 1\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var encoder = (MediaEncoder)factory.Services.GetRequiredService<IMediaEncoder>();
        typeof(MediaEncoder).GetField("_ffprobePath", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(encoder, script);
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class ProbedMediaFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
