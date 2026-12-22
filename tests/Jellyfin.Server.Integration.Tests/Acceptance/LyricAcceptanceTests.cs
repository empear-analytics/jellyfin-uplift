using System;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for lyrics: uploading them in the formats the server parses (LRC with line
/// and word times, enhanced LRC, plain text), reading them back and deleting them.
/// </summary>
/// <remarks>
/// A class of its own, so the lyrics it saves change no other suite's track. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class LyricAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Lyrics";

    private const string Lrc = """
        [ar:Acceptance Artist]
        [ti:Acceptance Song]
        [length:01:30]
        [offset:+100]
        [00:12.00]Second line, given first
        [00:01.50]First line
        [00:20.00][00:40.00]A repeated chorus
        [00:30.00]
        [00:45.123]Last line
        """;

    private const string WordTimed = """
        [00:01.00]<00:01.00>Word <00:01.50>by <00:02.00>word
        [00:03.00]<00:03.00>Two <00:03.40>words<00:04.00>
        [00:05.00]No word times here
        """;

    private const string Plain = """
        A song without times
        Second line

        After an empty line
        """;

    private readonly AcceptanceApplicationFactory _factory;

    public LyricAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Lyrics_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var track = library.Tracks[0].Id.ToString("N");
        var other = library.Tracks[1].Id.ToString("N");
        var movie = library.Movies[0].Id.ToString("N");

        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{track}/Lyrics");

        // Uploads in each format; each answer is the parsed lyrics.
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song.lrc", Lrc, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song.elrc", WordTimed, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song.LRC", WordTimed, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song.txt", Plain, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song.lrc", Plain, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song.lrc", "[00:01.00]", "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song.srt", "1\n00:00:01,000 --> 00:00:02,000\nA subtitle\n", "text/plain");

        // Uploads that are refused.
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song", Lrc, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song.", Lrc, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics?fileName=song.lrc", string.Empty, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/Lyrics", Lrc, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{movie}/Lyrics?fileName=song.lrc", Lrc, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{Guid.NewGuid():N}/Lyrics?fileName=song.lrc", Lrc, "text/plain");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{other}/Lyrics?fileName=../../escape.lrc", Lrc, "text/plain");

        // Reading back, after the refresh the upload queued, and deleting.
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{track}/Lyrics");
        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{other}/Lyrics");
        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{movie}/Lyrics");
        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{track}/RemoteSearch/Lyrics");
        await recorder.SendAsync(HttpMethod.Post, $"/Audio/{track}/RemoteSearch/Lyrics/no-such-lyric");
        await recorder.SendAsync(HttpMethod.Get, "/Providers/Lyrics/no-such-lyric");
        await recorder.SendAsync(HttpMethod.Delete, $"/Audio/{track}/Lyrics");
        await recorder.SendAsync(HttpMethod.Delete, $"/Audio/{movie}/Lyrics");
        await recorder.SendAsync(HttpMethod.Delete, $"/Audio/{Guid.NewGuid():N}/Lyrics");
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await recorder.SendAsync(HttpMethod.Get, $"/Audio/{track}/Lyrics");

        recorder.Verify(Suite, "flow-lyrics");
    }
}
