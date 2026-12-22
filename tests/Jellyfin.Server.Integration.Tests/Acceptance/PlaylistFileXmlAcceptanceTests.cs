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
/// What the server writes next to an M3U playlist in a music library whose options turn the
/// server's own XML metadata saver on, with the server set to save metadata files hidden: the
/// playlist is scanned, renamed and given a genre over HTTP, so the second save writes over a
/// hidden file. Recorded: the files in the library after the scan and after the rename, the text
/// of the XML file written beside the M3U file after each edit, and on Windows whether that file
/// is hidden.
/// </summary>
/// <remarks>
/// Unlike <see cref="SavedListFilesAcceptanceTests"/>, where the library leaves the XML saver
/// off and no file is written beside the M3U file. A class of its own, with a library of its
/// own, and no remote fetcher.
/// </remarks>
public sealed class PlaylistFileXmlAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PlaylistFileXml";

    private readonly AcceptanceApplicationFactory _factory;

    public PlaylistFileXmlAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaylistFileXml_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "playlist-file-xml-" + Path.GetFileName(_factory.Root));

        // The server is set to save its metadata files hidden.
        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        configuration["SaveMetadataHidden"] = true;
        using (var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"))
        using (var response = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), content, token))
        {
            recorder.Note($"metadata saved hidden: {(int)response.StatusCode}");
        }

        OfflineLibraries.Write(root, "Artist/Album/01 - Song.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", "Song"), ("ARTIST", "Artist"), ("ALBUM", "Album")]));
        OfflineLibraries.Write(root, "Artist/Album/02 - Other.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", "Other"), ("ARTIST", "Artist"), ("ALBUM", "Album")]));
        OfflineLibraries.Write(root, "Road Trip.m3u", "#EXTM3U\nArtist/Album/02 - Other.flac\nArtist/Album/01 - Song.flac\n");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Playlist Files", "music", root, saveLocalMetadata: true);

        // Turn the server's own XML saver on for the library.
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray()
            .OfType<JsonObject>().First(f => f["Name"]!.GetValue<string>() == "Playlist Files");
        var options = folder["LibraryOptions"]!.AsObject();
        options["MetadataSavers"] = new JsonArray("Emby Xml");
        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using (var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"XML saver turned on: {(int)response.StatusCode}");
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        NoteFiles(recorder, root, "after the scan");

        var trip = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Playlist&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .First(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)["Id"]!.GetValue<string>();

        await SaveAsync(client, recorder, user, trip, dto => dto["Name"] = "Road Trip, Renamed");
        NoteFiles(recorder, root, "after the rename");
        await NoteFileAsync(recorder, Path.Combine(root, "Road Trip.xml"), "Road Trip, Renamed");
        NoteHidden(recorder, Path.Combine(root, "Road Trip.xml"));

        await SaveAsync(client, recorder, user, trip, dto => dto["Genres"] = new JsonArray("Driving"));
        await NoteFileAsync(recorder, Path.Combine(root, "Road Trip.xml"), "Driving");
        NoteHidden(recorder, Path.Combine(root, "Road Trip.xml"));

        recorder.Verify(Suite, "flow-playlist-file-xml");
    }

    // Only Windows keeps a hidden attribute; elsewhere the server leaves the file as it is.
    private static void NoteHidden(HttpRecorder recorder, string path)
    {
        recorder.Note(OperatingSystem.IsWindows()
            ? $"{Path.GetFileName(path)} hidden: {File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.Hidden)}"
            : $"{Path.GetFileName(path)} hidden: not checked on this system");
    }

    private static void NoteFiles(HttpRecorder recorder, string root, string when)
    {
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);
        recorder.Note($"-- files {when}: {string.Join(", ", files)}");
    }

    private static async Task NoteFileAsync(HttpRecorder recorder, string path, string waitFor)
    {
        var token = TestContext.Current.CancellationToken;
        for (var i = 0; i < 100 && !(File.Exists(path) && (await File.ReadAllTextAsync(path, token)).Contains(waitFor, StringComparison.Ordinal)); i++)
        {
            await Task.Delay(100, token);
        }

        recorder.Note($"-- {Path.GetFileName(path)}:");
        if (!File.Exists(path))
        {
            recorder.Note("(none)");
            return;
        }

        // The date an item was added changes from run to run: only that the element is there is kept.
        foreach (var line in (await File.ReadAllTextAsync(path, token)).Split('\n').Select(l => l.TrimEnd('\r'))
            .Where(l => !l.TrimStart().StartsWith("<OwnerUserId>", StringComparison.Ordinal) && !l.TrimStart().StartsWith("<UserId>", StringComparison.Ordinal)))
        {
            recorder.Note(line.TrimStart().StartsWith("<Added>", StringComparison.Ordinal) ? line[..line.IndexOf('<', StringComparison.Ordinal)] + "<Added>(date)</Added>" : line);
        }
    }

    private async Task SaveAsync(HttpClient client, HttpRecorder recorder, string user, string id, Action<JsonObject> change)
    {
        var token = TestContext.Current.CancellationToken;
        var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}&fields=Genres,Path", token))!.AsObject();
        change(dto);
        await _factory.WhileRefreshingAsync(async () =>
        {
            using var response = await client.PostAsync(new Uri($"/Items/{id}", UriKind.Relative), new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"{dto["Name"]} saved: {(int)response.StatusCode}");
        });
    }
}
