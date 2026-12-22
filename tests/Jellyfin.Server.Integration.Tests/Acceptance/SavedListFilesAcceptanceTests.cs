using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server writes into collection.xml and playlist.xml beyond what reading one back
/// gives: countries set over HTTP, a playlist made with no items and no media type, and the
/// files next to a music library's M3U playlist after a scan and an edit, all with the
/// server set to save its metadata files hidden. Recorded: the files' text and names.
/// </summary>
/// <remarks>
/// A class of its own, with a library of its own, and no remote fetcher. Whether a file is
/// hidden depends on the system, so only names and text are recorded.
/// </remarks>
public sealed class SavedListFilesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SavedListFiles";

    private readonly AcceptanceApplicationFactory _factory;

    public SavedListFilesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SavedListFiles_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "saved-list-files-" + Path.GetFileName(_factory.Root));

        var configuration = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        configuration["SaveMetadataHidden"] = true;
        using (var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"))
        using (var response = await client.PostAsync(new Uri("/System/Configuration", UriKind.Relative), content, token))
        {
            recorder.Note($"metadata saved hidden: {(int)response.StatusCode}");
        }

        OfflineLibraries.Write(root, "Artist/Album/01 - Song.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", "Song"), ("ARTIST", "Artist"), ("ALBUM", "Album")]));
        OfflineLibraries.Write(root, "Mix.m3u", "#EXTM3U\nArtist/Album/01 - Song.flac\n");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Saved Lists", "music", root, saveLocalMetadata: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        NoteFiles(recorder, root, "after the scan");

        // Edit the M3U playlist's name; the edit saves its metadata.
        var mix = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Playlist&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .First(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)["Id"]!.GetValue<string>();
        await SaveAsync(client, recorder, user, mix, dto => dto["Name"] = "Mix, Renamed");
        NoteFiles(recorder, root, "after the edit");
        var mixXml = Path.Combine(root, "Mix.xml");
        if (File.Exists(mixXml))
        {
            await NoteFileAsync(recorder, mixXml, string.Empty);
        }

        // A collection given countries over HTTP.
        using (var created = await client.PostAsync(new Uri("/Collections?name=Saved%20Fields", UriKind.Relative), null, token))
        {
            recorder.Note($"collection made: {(int)created.StatusCode}");
            var id = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
            await SaveAsync(client, recorder, user, id, dto => dto["ProductionLocations"] = new JsonArray("Sweden", "Norway"));
            await NoteFileAsync(recorder, Path.Combine(await PathOfAsync(client, user, id), "collection.xml"), "<Countries>");
        }

        // A playlist made with no items and no media type.
        using (var created = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = "Empty List", UserId = user }), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"playlist made: {(int)created.StatusCode}");
            var id = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
            await NoteFileAsync(recorder, Path.Combine(await PathOfAsync(client, user, id), "playlist.xml"), "<LocalTitle>");
        }

        recorder.Verify(Suite, "flow-saved-list-files");
    }

    private static void NoteFiles(HttpRecorder recorder, string root, string when)
    {
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);
        recorder.Note($"-- files {when}: {string.Join(", ", files)}");
    }

    private static async Task<string> PathOfAsync(HttpClient client, string user, string id)
    {
        var body = await client.GetStringAsync($"/Items?userId={user}&ids={id}&fields=Path", TestContext.Current.CancellationToken);
        return JsonNode.Parse(body)!["Items"]![0]!["Path"]!.GetValue<string>();
    }

    private async Task SaveAsync(HttpClient client, HttpRecorder recorder, string user, string id, Action<JsonObject> change)
    {
        var token = TestContext.Current.CancellationToken;
        var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}&fields=ProductionLocations,Path", token))!.AsObject();
        change(dto);
        await _factory.WhileRefreshingAsync(async () =>
        {
            using var response = await client.PostAsync(new Uri($"/Items/{id}", UriKind.Relative), new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"{dto["Name"]} saved: {(int)response.StatusCode}");
        });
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
}
