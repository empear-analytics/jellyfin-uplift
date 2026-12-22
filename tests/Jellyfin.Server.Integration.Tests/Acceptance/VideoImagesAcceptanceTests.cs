using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Images taken from the media by ffmpeg: a frame grabbed from a video without artwork, from an
/// HDR video, from an MPEG-TS recording (key frames first) and from one whose key-frame grab
/// fails; a cover stored as a picture stream in a video and in an audio file; a grab that fails
/// and one that writes an empty file. Then the faster key-frame grab is switched on and the
/// images of two videos are replaced. Recorded: the primary image each item ends up with.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// stand-in ffmpeg copies the JPEG next to each file as the grabbed frame.
/// </remarks>
public sealed class VideoImagesAcceptanceTests : IClassFixture<VideoImagesAcceptanceTests.VideoImagesFactory>
{
    private const string Suite = "VideoImages";

    private readonly VideoImagesFactory _factory;

    public VideoImagesAcceptanceTests(VideoImagesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task VideoImages_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "video-images-" + Path.GetFileName(_factory.Root));

        const string Hdr = "\"color_transfer\": \"smpte2084\", \"color_primaries\": \"bt2020\", \"color_space\": \"bt2020nc\", \"pix_fmt\": \"yuv420p10le\", ";
        const string Cover = """, { "index": 2, "codec_name": "mjpeg", "codec_type": "video", "width": 600, "height": 600, "disposition": { "attached_pic": 1 }, "tags": { "filename": "cover.jpg", "mimetype": "image/jpeg" } }""";

        void Movie(string relative, string mode, int width, string format = "matroska,webm", string extra = "", string streams = "")
        {
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".image", mode);
            OfflineLibraries.Write(root, relative + ".frame.jpg", Jpeg(width, width * 9 / 16));
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""
                { "streams": [
                  { "index": 0, "codec_name": "hevc", "codec_type": "video", "width": 1920, "height": 1080, {{extra}}"r_frame_rate": "24/1", "avg_frame_rate": "24/1" },
                  { "index": 1, "codec_name": "aac", "codec_type": "audio", "channels": 2 }{{streams}} ],
                  "format": { "format_name": "{{format}}", "duration": "600" } }
                """);
        }

        Movie("movies/Grabbed (2020)/Grabbed (2020).mkv", "ok", 320);
        Movie("movies/Bright (2021)/Bright (2021).mkv", "ok", 400, extra: Hdr);
        Movie("movies/Broadcast (2022)/Broadcast (2022).ts", "ok", 480, format: "mpegts");
        Movie("movies/Stubborn (2023)/Stubborn (2023).ts", "keyfail", 560, format: "mpegts");
        Movie("movies/Covered (2024)/Covered (2024).mkv", "ok", 600, streams: Cover);
        Movie("movies/Unreadable (2025)/Unreadable (2025).mkv", "fail", 320);
        Movie("movies/Blank (2026)/Blank (2026).mkv", "empty", 320);

        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", "Song"), ("ARTIST", "Artist"), ("ALBUM", "Album")]));
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac.frame.jpg", Jpeg(500, 500));
        OfflineLibraries.Write(root, "music/Artist/Album/01 - Song.flac.probe.json", """
            { "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "channels": 2, "sample_rate": "44100" },
              { "index": 1, "codec_name": "mjpeg", "codec_type": "video", "width": 500, "height": 500, "disposition": { "attached_pic": 1 }, "tags": { "comment": "Cover (front)" } } ],
              "format": { "format_name": "flac", "duration": "60", "tags": { "TITLE": "Song", "ARTIST": "Artist", "ALBUM": "Album" } } }
            """);

        string[] grabbers = ["Screen Grabber", "Embedded Image Extractor", "Image Extractor"];
        OfflineLibraries.DisableRemoteFetchers(_factory, grabbers);
        await OfflineLibraries.AddAsync(_factory, client, "Grabbed Movies", "movies", Path.Combine(root, "movies"), imageFetchers: grabbers);
        await OfflineLibraries.AddAsync(_factory, client, "Grabbed Music", "music", Path.Combine(root, "music"), imageFetchers: grabbers);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Audio,MusicAlbum&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(m => m["Type"]!.GetValue<string>(), StringComparer.Ordinal)
            .ThenBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .Select(m => (Id: m["Id"]!.GetValue<string>(), Name: $"{m["Type"]} {m["Name"]}"))
            .ToList();

        async Task NoteAsync(string step, params string[] only)
        {
            recorder.Note($"== {step}");
            foreach (var item in items.Where(i => only.Length == 0 || only.Any(o => i.Name.EndsWith(o, StringComparison.Ordinal))))
            {
                using var response = await client.GetAsync(new Uri($"/Items/{item.Id}/Images/Primary", UriKind.Relative), token);
                var bytes = await response.Content.ReadAsByteArrayAsync(token);
                var shown = response.IsSuccessStatusCode ? $"{SKBitmap.DecodeBounds(bytes).Width}x{SKBitmap.DecodeBounds(bytes).Height}" : "none";
                recorder.Note($"{item.Name}: primary image {(int)response.StatusCode}, {shown}");
            }
        }

        await NoteAsync("after the scan");

        _factory.Services.GetRequiredService<IConfiguration>()["FFmpeg:imgExtractPerfTradeoff"] = "true";
        foreach (var name in new[] { "Grabbed (2020)", "Stubborn (2023)" })
        {
            var id = items.First(i => i.Name.EndsWith(name, StringComparison.Ordinal)).Id;
            await _factory.WhileRefreshingAsync(async () =>
            {
                using var response = await client.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=FullRefresh&replaceAllImages=true", UriKind.Relative), null, token);
                recorder.Note($"replace the images of {name} with the key-frame grab on: {(int)response.StatusCode}");
            });
        }

        await NoteAsync("after replacing them", "Grabbed (2020)", "Stubborn (2023)");
        recorder.Verify(Suite, "flow-video-images");
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SeaGreen);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class VideoImagesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
