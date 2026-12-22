using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The names and ranges clients are given for the streams of an item, as ffprobe would have
/// reported them: video at each resolution step, interlaced and progressive, and under each Dolby
/// Vision profile and compatibility id; audio with spatial profiles, channel layouts, titles,
/// special language codes and the external, original and default flags; and subtitles of text,
/// picture and DVD formats, with titles, flags and no language.
/// </summary>
public sealed class StreamTitleAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "StreamTitles";

    private readonly AcceptanceApplicationFactory _factory;

    public StreamTitleAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task StreamTitles_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        foreach (var item in new[] { VideoItem(), DolbyVisionItem(), AudioItem(), SubtitleItem() })
        {
            var id = await _factory.EnsureItemAsync(item);
            var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{id:N}?userId={user}", token))!;
            recorder.Note($"-- {item.Name}");
            foreach (var stream in dto["MediaStreams"]!.AsArray())
            {
                var extras = new List<string>();
                foreach (var field in new[] { "VideoRange", "VideoRangeType", "VideoDoViTitle", "AudioSpatialFormat" })
                {
                    if (stream![field] is { } value && value.ToString() is not ("Unknown" or "None"))
                    {
                        extras.Add($"{field} {value}");
                    }
                }

                foreach (var flag in new[] { "IsTextSubtitleStream", "SupportsExternalStream" })
                {
                    if (stream![flag]?.GetValue<bool>() == true)
                    {
                        extras.Add(flag);
                    }
                }

                recorder.Note($"{stream!["Index"]} {stream["Type"]}: \"{stream["DisplayTitle"]}\"{(extras.Count == 0 ? string.Empty : " - " + string.Join(", ", extras))}");
            }
        }

        recorder.Verify(Suite, "flow-stream-titles");
    }

    private static MediaStream Video(int index, int width, int height, bool interlaced = false, string codec = "h264", string transfer = "bt709", string? title = null)
        => new()
        {
            Index = index,
            Type = MediaStreamType.Video,
            Codec = codec,
            Width = width,
            Height = height,
            IsInterlaced = interlaced,
            BitDepth = transfer == "bt709" ? 8 : 10,
            ColorTransfer = transfer,
            ColorPrimaries = transfer == "bt709" ? "bt709" : "bt2020",
            ColorSpace = transfer == "bt709" ? "bt709" : "bt2020nc",
            Title = title,
        };

    private static TestItem VideoItem() => new("streamtitles-video", () =>
    [
        Video(0, 256, 144, interlaced: true),
        Video(1, 426, 240),
        Video(2, 640, 360, interlaced: true),
        Video(3, 682, 384),
        Video(4, 720, 404, interlaced: true),
        Video(5, 854, 480),
        Video(6, 960, 544),
        Video(7, 1024, 576, interlaced: true),
        Video(8, 1280, 720),
        Video(9, 1920, 1080, interlaced: true),
        Video(10, 3840, 2160, codec: "hevc", transfer: "smpte2084"),
        Video(11, 7680, 4320, codec: "hevc", transfer: "arib-std-b67"),
        Video(12, 10240, 7680, codec: "av1"),
        Video(13, 1920, 1080, title: "Main Feature 1080p H264"),
        new MediaStream { Index = 14, Type = MediaStreamType.Video, Codec = "mpeg2video" },
    ]);

    private static TestItem DolbyVisionItem() => new("streamtitles-dolbyvision", () =>
    {
        var streams = new List<MediaStream>();
        var index = 0;
        foreach (var (profile, compat, transfer) in new (int Profile, int Compat, string Transfer)[]
        {
            (5, 0, "smpte2084"),
            (7, 6, "smpte2084"),
            (8, 1, "smpte2084"),
            (8, 2, "bt709"),
            (8, 4, "arib-std-b67"),
            (8, 6, "smpte2084"),
            (10, 0, "smpte2084"),
            (10, 1, "smpte2084"),
            (10, 2, "bt709"),
            (10, 4, "arib-std-b67"),
            (4, 2, "bt709"),
        })
        {
            var stream = Video(index++, 3840, 2160, codec: "hevc", transfer: transfer);
            stream.DvProfile = profile;
            stream.DvBlSignalCompatibilityId = compat;
            stream.RpuPresentFlag = 1;
            stream.BlPresentFlag = 1;
            streams.Add(stream);
        }

        var tagged = Video(index++, 3840, 2160, codec: "hevc", transfer: "smpte2084");
        tagged.CodecTag = "dvh1";
        tagged.DvProfile = 8;
        tagged.DvBlSignalCompatibilityId = 9;
        streams.Add(tagged);
        var av1 = Video(index, 3840, 2160, codec: "av1", transfer: "bt709");
        av1.CodecTag = "dav1";
        av1.DvProfile = 10;
        av1.DvBlSignalCompatibilityId = 9;
        streams.Add(av1);
        return streams;
    });

    private static TestItem AudioItem() => new("streamtitles-audio", () =>
    [
        new MediaStream { Index = 0, Type = MediaStreamType.Audio, Codec = "truehd", Profile = "Dolby TrueHD + Dolby Atmos", Channels = 8, ChannelLayout = "7.1", Language = "eng", IsDefault = true },
        new MediaStream { Index = 1, Type = MediaStreamType.Audio, Codec = "dts", Profile = "DTS:X", Channels = 8, Language = "ger" },
        new MediaStream { Index = 2, Type = MediaStreamType.Audio, Codec = "aac", Profile = "LC", Channels = 2, ChannelLayout = "stereo", Language = "und" },
        new MediaStream { Index = 3, Type = MediaStreamType.Audio, Codec = "eac3", Channels = 6, ChannelLayout = "5.1(side)", Language = "zxx", IsOriginal = true },
        new MediaStream { Index = 4, Type = MediaStreamType.Audio, Codec = "ac3", Channels = 6, Language = "swe", Title = "Commentary - Swedish - Dolby Digital" },
        new MediaStream { Index = 5, Type = MediaStreamType.Audio, Codec = "mp3", Channels = 2, IsExternal = true, Path = "/acceptance/media/streamtitles-audio.mp3" },
        new MediaStream { Index = 6, Type = MediaStreamType.Audio, Codec = "flac", Language = "jpn", Title = "Director" },
        new MediaStream { Index = 7, Type = MediaStreamType.Audio },
    ]);

    private static TestItem SubtitleItem() => new("streamtitles-subtitles", () =>
    [
        new MediaStream { Index = 0, Type = MediaStreamType.Subtitle, Codec = "subrip", Language = "eng", IsDefault = true },
        new MediaStream { Index = 1, Type = MediaStreamType.Subtitle, Codec = "ass", Language = "fre", IsForced = true },
        new MediaStream { Index = 2, Type = MediaStreamType.Subtitle, Codec = "PGSSUB", Language = "ger", IsHearingImpaired = true },
        new MediaStream { Index = 3, Type = MediaStreamType.Subtitle, Codec = "dvd_subtitle", Language = "spa" },
        new MediaStream { Index = 4, Type = MediaStreamType.Subtitle, Codec = "dvdsub" },
        new MediaStream { Index = 5, Type = MediaStreamType.Subtitle, Codec = "sup", Language = "ita" },
        new MediaStream { Index = 6, Type = MediaStreamType.Subtitle, Codec = "microdvd", Language = "pol" },
        new MediaStream { Index = 7, Type = MediaStreamType.Subtitle, Codec = "srt", Language = "dut", IsExternal = true, Path = "/acceptance/media/streamtitles-subtitles.dut.srt" },
        new MediaStream { Index = 8, Type = MediaStreamType.Subtitle, Language = "nor", IsExternal = true, Path = "/acceptance/media/streamtitles-subtitles.nor.sub" },
        new MediaStream { Index = 9, Type = MediaStreamType.Subtitle },
        new MediaStream { Index = 10, Type = MediaStreamType.Subtitle, Codec = "webvtt", Language = "eng", Title = "English SDH", IsHearingImpaired = true, IsForced = true },
        new MediaStream { Index = 11, Type = MediaStreamType.Subtitle, Codec = "dvb_subtitle", Language = "fin" },
    ]);
}
