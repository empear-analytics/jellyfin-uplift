using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server makes of the audio files at the edges of its rules: a cue sheet next to its
/// album file, a song that is a link to a stream, in a music library, a library of books and a
/// library of mixed content; a book alone at the top of a library of books, one in a folder of
/// its own, two in one folder with a folder of a third beside them, and a book in two parts.
/// Recorded per item: its type, name, whether the server counts it as sharing its folder, whether
/// it is a link, and the protocol of its source.
/// </summary>
/// <remarks>
/// The files are not real media; the links point at a port nothing listens on. Whether an item
/// shares its folder is read in process, as no response carries it.
/// </remarks>
public sealed class AudioResolverEdgesAcceptanceTests : IClassFixture<AudioResolverEdgesAcceptanceTests.AudioResolverEdgesFactory>
{
    private const string Suite = "AudioResolverEdges";

    private const string Stream = "http://127.0.0.1:9/streamed.mp3";

    private readonly AudioResolverEdgesFactory _factory;

    public AudioResolverEdgesAcceptanceTests(AudioResolverEdgesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AudioResolverEdges_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "audioedges-" + Path.GetFileName(_factory.Root));

        OfflineLibraries.Write(root, "music/Cue Artist/Cue Album/Cue Album.flac");
        OfflineLibraries.Write(root, "music/Cue Artist/Cue Album/Cue Album.cue", "FILE \"Cue Album.flac\" WAVE\n  TRACK 01 AUDIO\n    TITLE \"One\"\n    INDEX 01 00:00:00\n");
        OfflineLibraries.Write(root, "music/Stream Artist/Stream Album/01 - Streamed.strm", Stream);
        OfflineLibraries.Write(root, "music/Plain Artist/Plain Album/01 - Plain.mp3");
        OfflineLibraries.Write(root, "books/Loose Book.mp3");
        OfflineLibraries.Write(root, "books/Streamed Book.strm", Stream);
        OfflineLibraries.Write(root, "books/Folder Book/Folder Book.mp3");
        OfflineLibraries.Write(root, "books/Shelf/Book A.mp3");
        OfflineLibraries.Write(root, "books/Shelf/Book B.mp3");
        OfflineLibraries.Write(root, "books/Shelf/Bonus/Bonus Book.mp3");
        OfflineLibraries.Write(root, "books/Saga/Saga part1.mp3");
        OfflineLibraries.Write(root, "books/Saga/Saga part2.mp3");
        OfflineLibraries.Write(root, "mixed/Mixed Song.mp3");
        OfflineLibraries.Write(root, "mixed/Mixed Link.strm", Stream);
        OfflineLibraries.Write(root, "mixed/Mixed Sheet.cue", "FILE \"Mixed Song.mp3\" MP3\n");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Edge Music", "music", Path.Combine(root, "music"));
        await OfflineLibraries.AddAsync(_factory, client, "Edge Books", "books", Path.Combine(root, "books"));
        await OfflineLibraries.AddAsync(_factory, client, "Edge Mixed", null, Path.Combine(root, "mixed"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&isFolder=false&fields=Path,MediaSources&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note($"items: {items.Count}");
        foreach (var item in items)
        {
            var relative = Path.GetRelativePath(root, item["Path"]!.GetValue<string>()).Replace('\\', '/');
            var inProcess = libraryManager.GetItemById(Guid.Parse(item["Id"]!.GetValue<string>()));
            var source = item["MediaSources"]?.AsArray().FirstOrDefault();
            recorder.Note($"{relative}: {item["Type"]} \"{item["Name"]}\", shares its folder {inProcess?.IsInMixedFolder.ToString() ?? "-"}, link {inProcess?.IsShortcut.ToString() ?? "-"}, source {source?["Protocol"]?.ToString() ?? "-"}");
        }

        recorder.Verify(Suite, "audio-resolver-edges");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, with libraries of its own.
    /// </summary>
    public sealed class AudioResolverEdgesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
