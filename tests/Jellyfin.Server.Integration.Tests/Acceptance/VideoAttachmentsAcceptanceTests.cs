using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The attachments of videos (fonts and images in a Matroska file), as playback info lists them
/// and as they are served one by one: extracted with ffmpeg on the first request and from the
/// cache after that; an image attachment, which is not served; an attachment with no file name
/// and one whose name is a path; an extraction that fails and one that writes nothing; and an
/// unknown index and an unknown media source.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>.
/// </remarks>
public sealed class VideoAttachmentsAcceptanceTests : IClassFixture<VideoAttachmentsAcceptanceTests.VideoAttachmentsFactory>
{
    private const string Suite = "VideoAttachments";

    private readonly VideoAttachmentsFactory _factory;

    public VideoAttachmentsAcceptanceTests(VideoAttachmentsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task VideoAttachments_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "attachments-" + Path.GetFileName(_factory.Root));

        void Movie(string name, string mode, params string[] attachments)
        {
            var relative = $"{name}/{name}.mkv";
            OfflineLibraries.Write(root, relative);
            OfflineLibraries.Write(root, relative + ".dump", mode);
            var streams = string.Join(", ", new[]
            {
                """{ "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1280, "height": 720 }""",
                """{ "index": 1, "codec_name": "ass", "codec_type": "subtitle", "tags": { "language": "eng" } }""",
            }.Concat(attachments));
            OfflineLibraries.Write(root, relative + ".probe.json", $$"""{ "streams": [ {{streams}} ], "format": { "format_name": "matroska,webm", "duration": "60" } }""");
        }

        string Attachment(int index, string codec, string? fileName, string mimeType)
            => $$"""{ "index": {{index}}, "codec_name": "{{codec}}", "codec_type": "attachment", "tags": { {{(fileName is null ? string.Empty : $"\"filename\": \"{fileName}\", ")}}"mimetype": "{{mimeType}}" } }""";

        Movie("Fonts (2020)", "ok", Attachment(2, "ttf", "font.ttf", "application/x-truetype-font"), Attachment(3, "otf", "fonts/nested.otf", "application/vnd.ms-opentype"), Attachment(4, "mjpeg", "cover.jpg", "image/jpeg"), Attachment(5, "ttf", null, "font/ttf"));
        Movie("Failing (2021)", "fail", Attachment(2, "ttf", "broken.ttf", "font/ttf"));
        Movie("Silent (2022)", "nothing", Attachment(2, "ttf", "silent.ttf", "font/ttf"));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Attachment Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .OrderBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var movie in movies)
        {
            var id = movie["Id"]!.GetValue<string>();
            recorder.Note($"-- {movie["Name"]}");
            using (var content = new StringContent("{}", Encoding.UTF8, "application/json"))
            {
                using var info = await client.PostAsync(new Uri($"/Items/{id}/PlaybackInfo?userId={user}", UriKind.Relative), content, token);
                var source = JsonNode.Parse(await info.Content.ReadAsStringAsync(token))?["MediaSources"]?[0];
                foreach (var attachment in (source?["MediaAttachments"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    recorder.Note($"listed: index {attachment["Index"]}, codec {attachment["Codec"]}, file {attachment["FileName"]?.ToString() ?? "-"}, mime {attachment["MimeType"]}, url {attachment["DeliveryUrl"]?.ToString().Replace(id, "{id}", StringComparison.Ordinal) ?? "-"}");
                }
            }

            foreach (var index in new[] { 2, 3, 4, 5, 2, 99 })
            {
                await GetAsync(client, recorder, $"attachment {index}", $"/Videos/{id}/{id}/Attachments/{index}");
            }
        }

        await GetAsync(client, recorder, "unknown media source", $"/Videos/{movies[0]["Id"]}/{Guid.Empty:N}/Attachments/2");
        recorder.Verify(Suite, "flow-video-attachments");
    }

    private static async Task GetAsync(HttpClient client, HttpRecorder recorder, string title, string url)
    {
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative), TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var shown = response.IsSuccessStatusCode ? $"\"{body.Trim()}\"" : body.Length + " bytes";
        recorder.Note($"{title}: {(int)response.StatusCode}, {response.Content.Headers.ContentType?.ToString() ?? "-"}, {shown}");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class VideoAttachmentsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
