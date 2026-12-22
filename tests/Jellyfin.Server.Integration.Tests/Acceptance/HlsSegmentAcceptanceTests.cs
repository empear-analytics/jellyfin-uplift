using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the legacy HLS segment endpoints, which serve files of the transcode
/// folder: audio segments (.mp3, .aac), a playlist, video segments with and without their
/// playlist, files that are not there, attempts to leave the folder, callers without a token,
/// and stopping a device's encodings.
/// </summary>
/// <remarks>
/// A class of its own: it writes files into its server's transcode folder. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class HlsSegmentAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "HlsSegments";

    private readonly AcceptanceApplicationFactory _factory;

    public HlsSegmentAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HlsSegments_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        using var anonymous = _factory.CreateClient();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;

        // The transcode manager empties the transcode folder when it is made, which is on first
        // use: make it before writing the files.
        _ = _factory.Services.GetRequiredService<ITranscodeManager>();
        var transcode = _factory.Services.GetRequiredService<IServerConfigurationManager>().GetTranscodePath();
        Directory.CreateDirectory(transcode);
        async Task WriteAsync(string name, string text) => await File.WriteAllTextAsync(Path.Combine(transcode, name), text, token);
        await WriteAsync("legacyaudio1.mp3", "mp3 segment bytes");
        await WriteAsync("legacyaudio2.aac", "aac segment bytes");
        await WriteAsync("legacyplaylist.m3u8", "#EXTM3U\n#EXT-X-VERSION:3\n#EXTINF:3.0,\nlegacysegment0.ts\n#EXT-X-ENDLIST\n");
        await WriteAsync("legacysegment0.ts", "ts segment bytes");
        await WriteAsync("legacyplaylist-notes.txt", "not a playlist");
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(transcode)!, "outside.mp3"), "outside the transcode folder", token);

        var item = Guid.NewGuid().ToString("N");
        foreach (var url in new[]
        {
            $"/Audio/{item}/hls/legacyaudio1/stream.mp3",
            $"/Audio/{item}/hls/legacyaudio2/stream.aac",
            $"/Audio/{item}/hls/nosuch/stream.mp3",
            $"/Audio/{item}/hls/..%2Foutside/stream.mp3",
            $"/Audio/{item}/hls/%2E%2E/stream.mp3",
            $"/Videos/{item}/hls/legacyplaylist/stream.m3u8",
            $"/Videos/{item}/hls/nosuch/stream.m3u8",
            $"/Videos/{item}/hls/..%2Foutside/stream.m3u8",
            $"/Videos/{item}/hls/legacyplaylist/legacysegment0.ts",
            $"/Videos/{item}/hls/otherplaylist/legacysegment0.ts",
            $"/Videos/{item}/hls/legacyplaylist/nosuch.ts",
            $"/Videos/{item}/hls/legacyplaylist/..%2Foutside.mp3",
            $"/Videos/{item}/hls/legacyplaylist-notes/legacysegment0.txt",
        })
        {
            await recorder.SendAsync(HttpMethod.Get, url);
        }

        // Segments need no token; the playlist does.
        recorder.SwitchTo(anonymous, "anonymous");
        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{item}/hls/legacyaudio1/stream.mp3");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{item}/hls/legacyplaylist/legacysegment0.ts");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{item}/hls/legacyplaylist/stream.m3u8");
        await recorder.SendAsync(HttpMethod.Delete, "/Videos/ActiveEncodings?deviceId=device&playSessionId=session");
        recorder.SwitchTo(client, "administrator");

        await recorder.SendAsync(HttpMethod.Delete, "/Videos/ActiveEncodings?deviceId=device&playSessionId=session");
        await recorder.SendAsync(HttpMethod.Delete, "/Videos/ActiveEncodings?deviceId=device");
        await recorder.SendAsync(HttpMethod.Delete, "/Videos/ActiveEncodings");

        recorder.Verify(Suite, "flow-legacy-hls");
    }
}
