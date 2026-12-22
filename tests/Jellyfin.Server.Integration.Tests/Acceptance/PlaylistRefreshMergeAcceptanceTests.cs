using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a refresh makes of a playlist's entries and shares when its file on disk has changed:
/// a playlist file in a library, shared with another user, refreshed after the file lost two
/// entries and gained one, first keeping what the playlist has, then replacing everything; and
/// a playlist the server keeps itself, also shared with that user, refreshed replacing everything.
/// </summary>
/// <remarks>
/// The songs are FLAC files of only their metadata blocks, as in <see cref="TaggedAudioAcceptanceTests"/>.
/// A playlist read from a file has no owner, so the administrator is made its owner in process.
/// </remarks>
public sealed class PlaylistRefreshMergeAcceptanceTests : IClassFixture<PlaylistRefreshMergeAcceptanceTests.PlaylistRefreshMergeFactory>
{
    private const string Suite = "PlaylistRefreshMerge";

    private readonly PlaylistRefreshMergeFactory _factory;

    public PlaylistRefreshMergeAcceptanceTests(PlaylistRefreshMergeFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaylistRefreshMerge_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "playlistmerge-" + Path.GetFileName(_factory.Root));
        for (var i = 1; i <= 3; i++)
        {
            OfflineLibraries.Write(root, $"Merge Artist/Merge Album/0{i} - Track {i}.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", $"Track {i}"), ("ARTIST", "Merge Artist"), ("ALBUM", "Merge Album"), ("TRACKNUMBER", i.ToString(System.Globalization.CultureInfo.InvariantCulture))]));
        }

        OfflineLibraries.Write(root, "Mix.m3u", "#EXTM3U\nMerge Artist/Merge Album/01 - Track 1.flac\nMerge Artist/Merge Album/02 - Track 2.flac\n");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Merge Music", "music", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        using (var created = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent("{\"Name\":\"Sam\",\"Password\":\"sam-secret\"}", Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"Sam created: {(int)created.StatusCode}");
        }

        var sam = JsonNode.Parse(await client.GetStringAsync("/Users", token))!.AsArray().First(u => u!["Name"]!.GetValue<string>() == "Sam")!["Id"]!.GetValue<string>();
        var playlists = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Playlist&fields=Path", token))!["Items"]!.AsArray();
        var mix = playlists.First(p => p!["Path"]?.GetValue<string>() == Path.Combine(root, "Mix.m3u"))!["Id"]!.GetValue<string>();
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var owned = (Playlist)libraryManager.GetItemById(Guid.Parse(mix))!;
        owned.OwnerUserId = Guid.Parse(user);
        await owned.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{mix}/Users/{sam}", "{\"CanEdit\":false}");
        await ShowAsync("the playlist file, shared with Sam", mix);

        var tracks = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Audio&sortBy=SortName&fields=Path", token))!["Items"]!.AsArray()
            .Where(t => t!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .Select(t => t!["Id"]!.GetValue<string>())
            .ToArray();
        string kept;
        using (var created = await client.PostAsync(new Uri("/Playlists", UriKind.Relative), new StringContent($$"""{"Name":"Kept","Ids":["{{tracks[0]}}","{{tracks[1]}}"],"UserId":"{{user}}","MediaType":"Audio"}""", Encoding.UTF8, "application/json"), token))
        {
            kept = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        }

        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{kept}/Users/{sam}", "{\"CanEdit\":true}");
        await ShowAsync("the playlist the server keeps, shared with Sam", kept);

        recorder.Note("-- the file now lists track 3 and track 1");
        OfflineLibraries.Write(root, "Mix.m3u", "#EXTM3U\nMerge Artist/Merge Album/03 - Track 3.flac\nMerge Artist/Merge Album/01 - Track 1.flac\n");
        File.SetLastWriteTimeUtc(Path.Combine(root, "Mix.m3u"), DateTime.UtcNow.AddMinutes(1));
        await RefreshAsync(mix, replace: false);
        await ShowAsync("the playlist file, refreshed keeping what it has", mix);
        await RefreshAsync(mix, replace: true);
        await ShowAsync("the playlist file, refreshed replacing everything", mix);
        await RefreshAsync(kept, replace: true);
        await ShowAsync("the playlist the server keeps, refreshed replacing everything", kept);

        recorder.Verify(Suite, "playlist-refresh-merge");

        async Task RefreshAsync(string id, bool replace)
            => await _factory.WhileRefreshingAsync(async () =>
            {
                using (await client.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=None&replaceAllMetadata={(replace ? "true" : "false")}", UriKind.Relative), null, token))
                {
                }
            });

        async Task ShowAsync(string title, string id)
        {
            var entries = JsonNode.Parse(await client.GetStringAsync($"/Playlists/{id}/Items?userId={user}", token))!["Items"]!.AsArray().Select(e => e!["Name"]!.ToString());
            var shares = JsonNode.Parse(await client.GetStringAsync($"/Playlists/{id}/Users", token))!.AsArray().Select(s => s!["UserId"]!.GetValue<string>() == sam ? "Sam" : "someone else");
            var info = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!;
            recorder.Note($"{title}: entries [{string.Join(", ", entries)}], shares [{string.Join(", ", shares)}], name {info["Name"]}, media type {info["MediaType"] ?? "-"}");
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it changes a playlist file and adds a user.
    /// </summary>
    public sealed class PlaylistRefreshMergeFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
