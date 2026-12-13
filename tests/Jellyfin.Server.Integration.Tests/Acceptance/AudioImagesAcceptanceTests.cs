using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which picture each track gets when it is taken out of its file: two tracks of one album by one
/// album artist (the second added after the first was scanned, when the picture of the album would
/// already be in the shared place), a track without an album, one whose album artist is blank, one
/// with no album artist, and two audiobooks of one album. Each file's stand-in picture has a size of
/// its own, so the size of the picture served for a track shows whose picture it is. Each track
/// gets its own: the picture is moved out of the shared place when it is stored with the track.
/// Recorded: the album, album artists and size of the primary image of each track.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; the
/// stand-in ffmpeg copies the JPEG next to each file as the picture it takes out.
/// </remarks>
public sealed class AudioImagesAcceptanceTests : IClassFixture<AudioImagesAcceptanceTests.AudioImagesFactory>
{
    private const string Suite = "AudioImages";

    private readonly AudioImagesFactory _factory;

    public AudioImagesAcceptanceTests(AudioImagesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AudioImages_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "audio-images-" + Path.GetFileName(_factory.Root));

        void Track(string relative, int size, string comment, params (string Key, string Value)[] tags)
        {
            OfflineLibraries.Write(root, relative, TaggedAudioAcceptanceTests.Flac(tags));
            OfflineLibraries.Write(root, relative + ".frame.jpg", Jpeg(size));
            var formatTags = string.Join(", ", tags.Select(t => $"\"{t.Key}\": \"{t.Value}\""));
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""
                { "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "channels": 2, "sample_rate": "44100" },
                  { "index": 1, "codec_name": "mjpeg", "codec_type": "video", "width": {{size}}, "height": {{size}}, "disposition": { "attached_pic": 1 }, "tags": { "comment": "{{comment}}" } } ],
                  "format": { "format_name": "flac", "duration": "60", "tags": { {{formatTags}} } } }
                """);
        }

        Track("music/Band/Shared/01 - One.flac", 300, "Cover (front)", ("TITLE", "One"), ("ARTIST", "Band"), ("ALBUMARTIST", "Band"), ("ALBUM", "Shared"));
        Track("music/Loose/Lone.flac", 100, "cover art", ("TITLE", "Lone"), ("ARTIST", "Solo"));
        Track("music/Loose/Blank Artist.flac", 150, "Other", ("TITLE", "Blank Artist"), ("ALBUMARTIST", " "), ("ALBUM", "Shared"));
        Track("music/Loose/No Album Artist.flac", 120, string.Empty, ("TITLE", "No Album Artist"), ("ALBUM", "Shared"));
        Track("books/Writer/Part One.flac", 260, "Cover (front)", ("TITLE", "Part One"), ("ALBUMARTIST", "Writer"), ("ALBUM", "Long Story"));
        Track("books/Writer/Part Two.flac", 240, "Cover (front)", ("TITLE", "Part Two"), ("ALBUMARTIST", "Writer"), ("ALBUM", "Long Story"));

        string[] grabbers = ["Image Extractor"];
        OfflineLibraries.DisableRemoteFetchers(_factory, grabbers);
        await OfflineLibraries.AddAsync(_factory, client, "Extracted Music", "music", Path.Combine(root, "music"), imageFetchers: grabbers);
        await OfflineLibraries.AddAsync(_factory, client, "Extracted Books", "books", Path.Combine(root, "books"), imageFetchers: grabbers);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        // The second track of the album comes after the first has its picture, as two tracks
        // scanned together would both take theirs out before either is stored.
        Track("music/Band/Shared/02 - Two.flac", 200, "Cover (back)", ("TITLE", "Two"), ("ARTIST", "Band"), ("ALBUMARTIST", "Band"), ("ALBUM", "Shared"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Audio,AudioBook&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(m => m["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note($"tracks: {items.Count}");
        foreach (var item in items)
        {
            var relative = item["Path"]!.GetValue<string>()[(root.Length + 1)..].Replace('\\', '/');
            using var response = await client.GetAsync(new Uri($"/Items/{item["Id"]}/Images/Primary", UriKind.Relative), token);
            var bytes = await response.Content.ReadAsByteArrayAsync(token);
            var shown = response.IsSuccessStatusCode ? $"{SKBitmap.DecodeBounds(bytes).Width}x{SKBitmap.DecodeBounds(bytes).Height}" : "none";
            var artists = item["AlbumArtists"]?.AsArray().Select(a => a!["Name"]!.GetValue<string>()) ?? [];
            recorder.Note($"{relative} ({item["Type"]}, album {item["Album"]?.ToString() ?? "-"}, album artists [{string.Join(", ", artists)}]): primary image {(int)response.StatusCode}, {shown}");
        }

        recorder.Verify(Suite, "flow-audio-images");
    }

    private static byte[] Jpeg(int size)
    {
        using var bitmap = new SKBitmap(size, size);
        bitmap.Erase(SKColors.SlateBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class AudioImagesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
