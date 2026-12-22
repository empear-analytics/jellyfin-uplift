using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which items the server makes of audio files laid out in a books library: loose books in the
/// library folder (their names and years parsed), a book in its own folder (named after the
/// folder), a folder of chapters, a shelf of several books, a book in two formats, a book with an
/// extra file, a book in a nested folder and a book in two parts; and audio and video files in a
/// library without a content type.
/// </summary>
/// <remarks>
/// The files are not real media; only their names and places matter here.
/// </remarks>
public sealed class AudioBookLayoutsAcceptanceTests : IClassFixture<AudioBookLayoutsAcceptanceTests.AudioBookLayoutsFactory>
{
    private const string Suite = "AudioBookLayouts";

    private static readonly string[] _books =
    [
        "Loose Book (2001).mp3",
        "Loose Two.m4b",
        "Two Part Book part1.mp3",
        "Two Part Book part2.mp3",
        "Folder Book/Folder Book.mp3",
        "Dated Folder Book (1999)/Dated Folder Book (1999).mp3",
        "Chapters Book/Chapter 1.mp3",
        "Chapters Book/Chapter 2.mp3",
        "Shelf/Book A.mp3",
        "Shelf/Book B.mp3",
        "Versions Book/Versions Book.mp3",
        "Versions Book/Versions Book.m4b",
        "Extras Book/Extras Book.mp3",
        "Extras Book/interview.mp3",
        "Nested/Inner Book/Inner Book.mp3",
        "Nested/notes.txt",
    ];

    private static readonly string[] _mixed =
    [
        "song.mp3",
        "film.mkv",
        "Album Folder/track.flac",
    ];

    private readonly AudioBookLayoutsFactory _factory;

    public AudioBookLayoutsAcceptanceTests(AudioBookLayoutsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AudioBookLayouts_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "booklayouts-" + Path.GetFileName(_factory.Root));
        foreach (var file in _books)
        {
            OfflineLibraries.Write(root, "books/" + file, "not really audio");
        }

        foreach (var file in _mixed)
        {
            OfflineLibraries.Write(root, "mixed/" + file, "not really media");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Layout Books", "books", Path.Combine(root, "books"));
        await OfflineLibraries.AddAsync(_factory, client, "Layout Mixed", null, Path.Combine(root, "mixed"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&fields=Path,ParentId&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) == true)
            .ToList();
        var paths = items.ToDictionary(i => i["Id"]!.GetValue<string>(), i => Relative(i), StringComparer.Ordinal);
        foreach (var item in items.OrderBy(Relative, StringComparer.Ordinal))
        {
            var parent = item["ParentId"]?.GetValue<string>();
            recorder.Note($"{Relative(item)}: {item["Type"]} \"{item["Name"]}\", year {item["ProductionYear"]?.ToString() ?? "-"}, in {(parent is not null && paths.TryGetValue(parent, out var p) ? p : "the library")}");
        }

        recorder.Verify(Suite, "audiobook-layouts");

        string Relative(JsonObject item) => Path.GetRelativePath(root, item["Path"]!.GetValue<string>()).Replace('\\', '/');
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone.
    /// </summary>
    public sealed class AudioBookLayoutsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
