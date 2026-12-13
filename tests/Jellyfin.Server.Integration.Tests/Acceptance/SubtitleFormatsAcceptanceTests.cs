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
/// Text subtitles in the less common formats, each asked for as WebVTT: a .sub file in the MicroDVD
/// format, one in the SubViewer 2.0 format and one in the SubViewer 1.0 format; SAMI in a .smi and
/// in a .sami file; a .sub, a .smi and a .srt file holding text that is no subtitle at all; an empty
/// .srt file; and SubRip text in a .ssa file. Several formats share an extension, so the server tries
/// them in turn. Recorded: what comes back for each.
/// </summary>
public sealed class SubtitleFormatsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SubtitleFormats";

    private static readonly (string Suffix, string Text)[] _files =
    [
        (".microdvd.sub", "{25}{75}Hello from MicroDVD\n{100}{150}Second|line\n"),
        (".subviewer2.sub", """
            [INFORMATION]
            [TITLE]Test
            [AUTHOR]
            [SOURCE]
            [PRG]
            [FILEPATH]
            [DELAY]0
            [CD TRACK]0
            [COMMENT]
            [END INFORMATION]
            [SUBTITLE]
            [COLF]&HFFFFFF,[STYLE]bd,[SIZE]18,[FONT]Arial
            00:00:01.00,00:00:03.00
            Hello from SubViewer two[br]second line

            00:00:05.00,00:00:06.50
            Again

            """),
        (".subviewer1.sub", """
            [TITLE]
            Test
            [AUTHOR]
            [SOURCE]
            [PRG]
            [FILEPATH]
            [DELAY]
            0
            [CD TRACK]
            0
            [BEGIN]
            ******** START SCRIPT ********
            [00:00:01]
            Hello from SubViewer one
            [00:00:03]

            [end]
            ******** END SCRIPT ********

            """),
        (".sami.smi", """
            <SAMI>
            <HEAD><TITLE>T</TITLE>
            <STYLE TYPE="text/css"><!--
            P { margin-left:8pt; }
            .ENUSCC { Name: English; lang: en-US; }
            --></STYLE></HEAD>
            <BODY>
            <SYNC Start=1000><P Class=ENUSCC>Hello from SAMI
            <SYNC Start=3000><P Class=ENUSCC>&nbsp;
            <SYNC Start=4000><P Class=ENUSCC>Second <b>line</b>
            <SYNC Start=6000><P Class=ENUSCC>&nbsp;
            </BODY></SAMI>

            """),
        (".sami.sami", """
            <SAMI>
            <BODY>
            <SYNC Start=2000><P>Hello from a sami file
            <SYNC Start=2500><P>&nbsp;
            </BODY></SAMI>

            """),
        (".junk.sub", "this is no subtitle\nnor is this\n"),
        (".junk.smi", "this is no subtitle\nnor is this\n"),
        (".junk.srt", "this is no subtitle\nnor is this\n"),
        (".empty.srt", string.Empty),
        (".subrip.ssa", "1\n00:00:01,000 --> 00:00:02,000\nSubRip in a station alpha file\n\n"),
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public SubtitleFormatsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SubtitleFormats_MatchRecording()
    {
        var video = await CreateVideoAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        for (var i = 0; i < _files.Length; i++)
        {
            recorder.Note($"-- {_files[i].Suffix.TrimStart('.')}");
            await GetAsync(client, recorder, $"/Videos/{video:D}/{video:N}/Subtitles/{i + 2}/Stream.vtt");
        }

        recorder.Note("-- microdvd.sub as srt, cut to start at two seconds");
        await GetAsync(client, recorder, $"/Videos/{video:D}/{video:N}/Subtitles/2/Stream.srt?startPositionTicks=20000000");
        recorder.Verify(Suite, "flow-subtitle-formats");
    }

    // As the recorder writes a request, but with the subtitle's line endings made "\n": the
    // subtitle writers end lines as the operating system does, and git keeps recordings with "\n".
    private static async Task GetAsync(HttpClient client, HttpRecorder recorder, string url)
    {
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative), TestContext.Current.CancellationToken);
        var text = (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
        recorder.Note($"GET {url} -> {(int)response.StatusCode} {response.StatusCode} [{response.Content.Headers.ContentType?.MediaType ?? "-"}]\n{(string.IsNullOrWhiteSpace(text) ? "(empty)" : text)}");
    }

    private async Task<Guid> CreateVideoAsync()
    {
        var token = TestContext.Current.CancellationToken;
        await _factory.CreateAuthenticatedClientAsync();
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance-subtitle-formats")).AsSpan(0, 16));
        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "subtitle-formats-" + Path.GetFileName(_factory.Root));
        var path = Path.Combine(folder, "formats.mkv");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(path, "not really a video", token);

        var root = libraryManager.RootFolder;
        libraryManager.CreateItem(
            new Video
            {
                Id = id,
                Name = "formats",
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
        for (var i = 0; i < _files.Length; i++)
        {
            var file = Path.Combine(folder, "formats" + _files[i].Suffix);
            await File.WriteAllTextAsync(file, _files[i].Text, token);
            streams.Add(new() { Index = i + 2, Type = MediaStreamType.Subtitle, Codec = Path.GetExtension(file).TrimStart('.'), Language = "eng", IsExternal = true, Path = file });
        }

        _factory.Services.GetRequiredService<IMediaStreamRepository>().SaveMediaStreams(id, streams, CancellationToken.None);
        return id;
    }
}
