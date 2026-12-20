using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Whether a movie and a FLAC track may be played directly under a device profile that allows
/// both but adds one codec condition at a time, on each property a condition can test: of the
/// video, of the audio in the video, and of the audio file; with the reasons given for
/// transcoding.
/// </summary>
public sealed class ProfileConditionsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ProfileConditions";

    private readonly AcceptanceApplicationFactory _factory;

    public ProfileConditionsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ProfileConditions_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var movie = await _factory.EnsureItemAsync(TestItem.H264Sdr);
        var track = await _factory.EnsureItemAsync(TestItem.FlacTrack);

        async Task PlayAsync(string title, Guid item, string? codecType, string? codec, string? property, string condition, string? value)
        {
            var profile = JsonNode.Parse("""
                {
                  "Name": "Acceptance conditions",
                  "MaxStreamingBitrate": 120000000,
                  "DirectPlayProfiles": [
                    { "Type": "Video", "Container": "mkv,mp4,mov", "VideoCodec": "h264,hevc,av1,vp9", "AudioCodec": "aac,eac3,ac3,truehd,opus,flac" },
                    { "Type": "Audio", "Container": "flac", "AudioCodec": "flac" }
                  ],
                  "TranscodingProfiles": [
                    { "Type": "Video", "Container": "ts", "VideoCodec": "h264", "AudioCodec": "aac", "Protocol": "hls", "Context": "Streaming" },
                    { "Type": "Audio", "Container": "mp3", "AudioCodec": "mp3", "Context": "Streaming" }
                  ],
                  "CodecProfiles": []
                }
                """)!;
            if (property is not null)
            {
                profile["CodecProfiles"]!.AsArray().Add(new JsonObject
                {
                    ["Type"] = codecType,
                    ["Codec"] = codec,
                    ["Conditions"] = new JsonArray(new JsonObject { ["Condition"] = condition, ["Property"] = property, ["Value"] = value, ["IsRequired"] = true })
                });
            }

            var body = new JsonObject { ["DeviceProfile"] = profile };
            using var response = await client.PostAsync(new Uri($"/Items/{item:N}/PlaybackInfo", UriKind.Relative), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token);
            var source = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))?["MediaSources"]?[0];
            var url = source?["TranscodingUrl"]?.GetValue<string>();
            var reasons = url is null ? "-" : Uri.UnescapeDataString(url.Split('?').ElementAtOrDefault(1)?.Split('&').FirstOrDefault(p => p.StartsWith("TranscodeReasons=", StringComparison.Ordinal))?["TranscodeReasons=".Length..] ?? "-");
            recorder.Note($"{title}: {(int)response.StatusCode}, direct play {source?["SupportsDirectPlay"]}, direct stream {source?["SupportsDirectStream"]}, reasons {reasons}");
        }

        recorder.Note("-- the movie (h264 1920x1080 8-bit, aac stereo)");
        await PlayAsync("no condition", movie, null, null, null, string.Empty, null);
        foreach (var (property, condition, value) in new[]
        {
            ("PacketLength", "LessThanEqual", "1"),
            ("VideoBitDepth", "LessThanEqual", "6"),
            ("VideoBitrate", "LessThanEqual", "1000"),
            ("Height", "LessThanEqual", "100"),
            ("Width", "LessThanEqual", "100"),
            ("VideoFramerate", "LessThanEqual", "1"),
            ("VideoLevel", "LessThanEqual", "1"),
            ("VideoProfile", "EqualsAny", "baseline"),
            ("RefFrames", "LessThanEqual", "1"),
            ("NumAudioStreams", "LessThanEqual", "0"),
            ("NumVideoStreams", "LessThanEqual", "0"),
            ("VideoTimestamp", "Equals", "Valid"),
            ("VideoRotation", "Equals", "90"),
            ("IsAvc", "Equals", "true"),
            ("IsAnamorphic", "Equals", "true"),
            ("IsInterlaced", "Equals", "true"),
            ("VideoRangeType", "EqualsAny", "HDR10"),
            ("VideoCodecTag", "EqualsAny", "avc1"),
            ("Has64BitOffsets", "Equals", "true"),
        })
        {
            await PlayAsync($"video {property} {condition} {value}", movie, "Video", "h264", property, condition, value);
        }

        foreach (var (property, condition, value) in new[]
        {
            ("AudioChannels", "LessThanEqual", "1"),
            ("AudioBitrate", "LessThanEqual", "1000"),
            ("AudioSampleRate", "LessThanEqual", "8000"),
            ("AudioBitDepth", "LessThanEqual", "8"),
            ("AudioProfile", "EqualsAny", "HE-AAC"),
            ("IsSecondaryAudio", "Equals", "true"),
        })
        {
            await PlayAsync($"audio in the video {property} {condition} {value}", movie, "VideoAudio", "aac", property, condition, value);
        }

        recorder.Note("-- the FLAC track (2 channels, 96 kHz, 24-bit)");
        await PlayAsync("no condition", track, null, null, null, string.Empty, null);
        foreach (var (property, condition, value) in new[]
        {
            ("AudioChannels", "LessThanEqual", "1"),
            ("AudioBitrate", "LessThanEqual", "1000"),
            ("AudioSampleRate", "LessThanEqual", "8000"),
            ("AudioBitDepth", "LessThanEqual", "8"),
            ("AudioBitDepth", "GreaterThanEqual", "32"),
            ("AudioSampleRate", "NotEquals", "96000"),
        })
        {
            await PlayAsync($"audio {property} {condition} {value}", track, "Audio", "flac", property, condition, value);
        }

        recorder.Verify(Suite, "flow-profile-conditions");
    }
}
