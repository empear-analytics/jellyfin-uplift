using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for playlists kept in files of a music library: a scan reads M3U, M3U8,
/// WPL, ZPL and PLS files, a folder named as a playlist and a folder with a playlist.xml; edits
/// over HTTP write the playlist files back.
/// </summary>
/// <remarks>
/// A class of its own, with a library of its own, and no remote fetcher. The tracks are not real
/// audio, so probing them fails; the recording shows what the scan made of the names and the
/// playlist files. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class PlaylistFileAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PlaylistFiles";

    private const string First = "Artist A/Album One/01 - First.mp3";
    private const string Second = "Artist A/Album One/02 - Second.mp3";
    private const string Third = "Artist B/Album Two/01 - Third.flac";

    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly System.Collections.Generic.Dictionary<AcceptanceApplicationFactory, string> _roots = [];

    private static readonly (string Name, string Text)[] _files =
    [
        ("Extended.m3u", $"#EXTM3U\n#EXTINF:210,Artist A - First\n{First}\n#EXTINF:-1,Second\n{Second}\nmissing/Nothing.mp3\n"),
        ("Unicode.m3u8", $"#EXTM3U\n{Third}\n{First}\n"),
        ("Windows.wpl", $"<?wpl version=\"1.0\"?>\n<smil>\n  <head><title>Windows</title></head>\n  <body>\n    <seq>\n      <media src=\"{Second}\"/>\n      <media src=\"{Third}\"/>\n    </seq>\n  </body>\n</smil>\n"),
        ("Zune.zpl", $"<?zpl version=\"2.0\"?>\n<smil>\n  <head><title>Zune</title></head>\n  <body>\n    <seq>\n      <media src=\"{First}\"/>\n    </seq>\n  </body>\n</smil>\n"),
        ("Shout.pls", $"[playlist]\nFile1={Third}\nTitle1=Third\nLength1=180\nFile2={Second}\nTitle2=Second\nLength2=-1\nNumberOfEntries=2\nVersion=2\n")
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public PlaylistFileAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ScannedPlaylists_MatchRecording()
    {
        await EnsureLibraryAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = await UserIdAsync(client);

        var playlists = await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&recursive=true&includeItemTypes=Playlist&sortBy=SortName&fields=Path,ChildCount,MediaType&enableImages=false");
        foreach (var playlist in Items(playlists))
        {
            recorder.Note($"-- {playlist["Name"]}");
            await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist["Id"]}/Items?userId={user}&fields=Path&enableImages=false");
            await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist["Id"]}");
        }

        recorder.Verify(Suite, "flow-scanned-playlists");
    }

    [Fact]
    public async Task EditedPlaylistFiles_MatchRecording()
    {
        var root = await EnsureLibraryAsync();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = await UserIdAsync(client);
        var tracks = Items(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Audio&sortBy=SortName", TestContext.Current.CancellationToken))
            .ToDictionary(t => t["Name"]!.ToString(), t => t["Id"]!.ToString());
        var playlists = Items(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Playlist&fields=Path", TestContext.Current.CancellationToken));

        async Task<string[]> Entries(string playlist)
            => [.. Items(await client.GetStringAsync($"/Playlists/{playlist}/Items?userId={user}", TestContext.Current.CancellationToken)).Select(i => i["PlaylistItemId"]!.ToString())];

        recorder.Note("-- a playlist read from a file has no owner, so no one may edit it");
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlists[0]["Id"]}/Items?ids={tracks.Values.First()}&userId={user}");

        recorder.Note("-- the administrator is made the owner of each playlist");
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        foreach (var item in playlists.Select(p => (Playlist)libraryManager.GetItemById(Guid.Parse(p["Id"]!.ToString()))!))
        {
            item.OwnerUserId = Guid.Parse(user);
            await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, TestContext.Current.CancellationToken);
        }

        foreach (var (name, _) in _files)
        {
            var playlist = playlists.First(p => Path.GetFileName(p["Path"]!.ToString()) == name)["Id"]!.ToString();
            recorder.Note($"-- {name}: add at the end, add at the start, add in the middle, move, remove");
            await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}/Items?ids={tracks.Values.First()}&userId={user}");
            await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}/Items?ids={tracks.Values.Last()}&position=0&userId={user}");
            await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}/Items?ids={tracks.Values.Skip(1).First()}&position=1&userId={user}");
            await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}/Items?ids={tracks.Values.First()}&position=99&userId={user}");
            var entries = await Entries(playlist);
            if (entries.Length > 2)
            {
                await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}/Items/{entries[0]}/Move/2");
                await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{playlist}/Items/{entries[^1]}/Move/0");
                await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{playlist}/Items?entryIds={entries[1]}");
            }

            await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{playlist}/Items?userId={user}&fields=Path&enableImages=false");
            var text = (await File.ReadAllTextAsync(Path.Combine(root, name), TestContext.Current.CancellationToken)).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
            recorder.Note($"-- {name} as saved:\n{text}");
        }

        recorder.Note("-- unknown entries and a playlist that does not exist");
        var any = playlists[0]["Id"]!.ToString();
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{any}/Items/0badc0de000040008000000000000001/Move/0");
        await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{any}/Items?entryIds=0badc0de000040008000000000000001");
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/0badc0de000040008000000000000001/Items?ids={tracks.Values.First()}");

        recorder.Verify(Suite, "flow-edited-playlist-files");
    }

    private static JsonObject[] Items(string body)
        => [.. (JsonNode.Parse(body)?["Items"] as JsonArray ?? []).OfType<JsonObject>()];

    private static async Task<string> UserIdAsync(HttpClient client)
        => JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();

    private async Task<string> EnsureLibraryAsync()
    {
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_roots.TryGetValue(_factory, out var root))
            {
                root = await CreateLibraryAsync();
                _roots[_factory] = root;
            }

            return root;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<string> CreateLibraryAsync()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "playlists-" + Path.GetFileName(_factory.Root));
        foreach (var track in new[] { First, Second, Third })
        {
            OfflineLibraries.Write(root, track);
        }

        foreach (var (name, text) in _files)
        {
            OfflineLibraries.Write(root, name, text);
        }

        OfflineLibraries.Write(root, "Folder List [playlist]/" + Path.GetFileName(First));
        OfflineLibraries.Write(
            root,
            "Xml List/playlist.xml",
            $"""
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <Item>
              <LockData>false</LockData>
              <LocalTitle>Xml List</LocalTitle>
              <Overview>A playlist read from playlist.xml.</Overview>
              <PlaylistMediaType>Audio</PlaylistMediaType>
              <PlaylistItems>
                <PlaylistItem><Path>{Path.Combine(root, Third.Replace('/', Path.DirectorySeparatorChar))}</Path></PlaylistItem>
                <PlaylistItem><Path>{Path.Combine(root, First.Replace('/', Path.DirectorySeparatorChar))}</Path></PlaylistItem>
              </PlaylistItems>
            </Item>
            """);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Playlist Music", "music", root);

        // A playlist links only the tracks already in the library when it is refreshed, so the
        // first scan can leave some out. A second scan, once every refresh has settled, links all.
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        return root;
    }
}
