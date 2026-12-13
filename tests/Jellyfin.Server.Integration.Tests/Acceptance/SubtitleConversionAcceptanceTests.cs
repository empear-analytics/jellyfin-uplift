using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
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
/// Text subtitles that only ffmpeg reads, converted to SubRip before they are served: a SAMI subtitle
/// in a .sami file, asked for once, again while ffmpeg would fail (the converted file is kept), again
/// after the subtitle file has changed (it is converted anew and that fails), and again once ffmpeg
/// works; a .sami file that ffmpeg turns into nothing; a .sami file in UTF-16; and a .sami file in
/// Latin-1. Recorded: what comes back each time.
/// </summary>
/// <remarks>
/// Uses the stand-in ffmpeg of <see cref="StandInFfmpegAcceptanceTests"/>, which writes a one-line
/// subtitle for a conversion unless "&lt;input&gt;.subs" next to the input says "fail" or "empty".
/// </remarks>
public sealed class SubtitleConversionAcceptanceTests : IClassFixture<SubtitleConversionAcceptanceTests.SubtitleConversionFactory>
{
    private const string Suite = "SubtitleConversion";

    private const string Sami = """
        <SAMI>
        <BODY>
        <SYNC Start=1000><P>Hello from a sami file
        <SYNC Start=2000><P>&nbsp;
        </BODY></SAMI>

        """;

    private readonly SubtitleConversionFactory _factory;

    public SubtitleConversionAcceptanceTests(SubtitleConversionFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SubtitleConversion_MatchRecording()
    {
        var token = TestContext.Current.CancellationToken;
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "subtitle-conversion-" + Path.GetFileName(_factory.Root));
        string File(string suffix) => Path.Combine(folder, "conversion" + suffix);
        Directory.CreateDirectory(folder);
        await System.IO.File.WriteAllTextAsync(File(".plain.sami"), Sami, token);
        await System.IO.File.WriteAllTextAsync(File(".empty.sami"), Sami, token);
        await System.IO.File.WriteAllTextAsync(File(".empty.sami.subs"), "empty", token);
        await System.IO.File.WriteAllTextAsync(File(".utf16.sami"), Sami, Encoding.Unicode, token);
        await System.IO.File.WriteAllBytesAsync(File(".latin1.sami"), Encoding.Latin1.GetBytes(Sami.Replace("Hello", "Hej då", StringComparison.Ordinal)), token);
        var video = await CreateVideoAsync(folder, [".plain.sami", ".empty.sami", ".utf16.sami", ".latin1.sami"]);

        async Task GetAsync(string label, int index)
        {
            var url = $"/Videos/{video:D}/{video:N}/Subtitles/{index}/Stream.vtt";
            using var response = await client.GetAsync(new Uri(url, UriKind.Relative), token);
            var text = (await response.Content.ReadAsStringAsync(token)).ReplaceLineEndings("\n").TrimEnd();
            recorder.Note($"-- {label}: GET {url} -> {(int)response.StatusCode} [{response.Content.Headers.ContentType?.MediaType ?? "-"}]\n{(text.Length == 0 ? "(empty)" : text)}");
        }

        await GetAsync("plain.sami, first time", 2);
        await System.IO.File.WriteAllTextAsync(File(".plain.sami.subs"), "fail", token);
        await GetAsync("plain.sami, again while ffmpeg would fail", 2);
        System.IO.File.SetLastWriteTimeUtc(File(".plain.sami"), System.IO.File.GetLastWriteTimeUtc(File(".plain.sami")).AddMinutes(5));
        await GetAsync("plain.sami, after it changed, while ffmpeg fails", 2);
        System.IO.File.Delete(File(".plain.sami.subs"));
        await GetAsync("plain.sami, once ffmpeg works again", 2);
        await GetAsync("empty.sami", 3);
        await GetAsync("utf16.sami", 4);
        await GetAsync("latin1.sami", 5);

        recorder.Verify(Suite, "flow-subtitle-conversion");
    }

    private async Task<Guid> CreateVideoAsync(string folder, string[] suffixes)
    {
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance-subtitle-conversion")).AsSpan(0, 16));
        var path = Path.Combine(folder, "conversion.mkv");
        await File.WriteAllTextAsync(path, "not really a video", TestContext.Current.CancellationToken);

        var root = libraryManager.RootFolder;
        libraryManager.CreateItem(
            new Video
            {
                Id = id,
                Name = "conversion",
                Path = path,
                Container = "mkv",
                RunTimeTicks = 100_000_000,
                ParentId = root.Id,
                DateCreated = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                DateModified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            },
            root);

        List<MediaStream> streams =
        [
            new() { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = 1280, Height = 720, IsDefault = true },
            new() { Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, IsDefault = true },
        ];
        for (var i = 0; i < suffixes.Length; i++)
        {
            streams.Add(new() { Index = i + 2, Type = MediaStreamType.Subtitle, Codec = "sami", Language = "eng", IsExternal = true, Path = Path.Combine(folder, "conversion" + suffixes[i]) });
        }

        _factory.Services.GetRequiredService<IMediaStreamRepository>().SaveMediaStreams(id, streams, CancellationToken.None);
        return id;
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as the stand-in ffmpeg is set before it starts.
    /// </summary>
    public sealed class SubtitleConversionFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
