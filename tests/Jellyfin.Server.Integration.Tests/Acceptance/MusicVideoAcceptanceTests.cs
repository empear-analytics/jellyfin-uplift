using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for music videos: details from NFO files (artists, album, year, ids), the
/// year taken from the file or folder name when no NFO gives one, and queries by artist.
/// </summary>
/// <remarks>
/// A class of its own, with a music video library of its own. Set JELLYFIN_ACCEPTANCE_RECORD=1
/// to (re)record.
/// </remarks>
public sealed class MusicVideoAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "MusicVideos";

    private readonly AcceptanceApplicationFactory _factory;

    public MusicVideoAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MusicVideos_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "musicvideos-" + Path.GetFileName(_factory.Root));

        OfflineLibraries.Write(root, "Mixed/Duet Song.mkv", "not real media");
        OfflineLibraries.Write(root, "Mixed/Duet Song.nfo", "<musicvideo><title>Duet Song</title><artist>Singer One</artist><artist>Singer Two</artist><album>Duets</album><year>2011</year><genre>Pop</genre><studio>Label</studio><director>Video Maker</director><musicbrainzalbumid>11111111-2222-3333-4444-555555555555</musicbrainzalbumid><musicbrainzalbumartistid>66666666-7777-8888-9999-000000000000</musicbrainzalbumartistid></musicvideo>");
        OfflineLibraries.Write(root, "Mixed/Solo Song (2012).mkv", "not real media");
        OfflineLibraries.Write(root, "Mixed/Solo Song (2012).nfo", "<musicvideo><title>Solo Song</title><artist>Singer One</artist></musicvideo>");
        OfflineLibraries.Write(root, "Mixed/Bare Clip (2013).mkv", "not real media");
        OfflineLibraries.Write(root, "Clip Folder (2014)/clip.mkv", "not real media");
        OfflineLibraries.Write(root, "Live Folder/Live Song.mkv", "not real media");
        OfflineLibraries.Write(root, "Live Folder/Live Song.nfo", "<musicvideo><title>Live Song</title><artist>Band</artist><album>Live Album</album><albumartist>Band</albumartist></musicvideo>");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Music Videos", "musicvideos", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var videos = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=MusicVideo&fields=Path,Genres,Studios,People,ProviderIds,ParentId&sortBy=SortName", token))!["Items"]!.AsArray();
        foreach (var video in videos)
        {
            var people = video!["People"]?.AsArray().Select(p => $"{p!["Name"]}/{p["Type"]}") ?? [];
            var providers = (video["ProviderIds"] as JsonObject ?? []).Select(p => p.Key).Order(StringComparer.Ordinal);
            recorder.Note($"{video["Name"]} | year {video["ProductionYear"]?.ToString() ?? "-"} | artists {string.Join("+", video["Artists"]?.AsArray().Select(a => a!.GetValue<string>()) ?? [])} | album {video["Album"]?.ToString() ?? "-"} | genres {string.Join("+", video["Genres"]?.AsArray().Select(g => g!.GetValue<string>()) ?? [])} | studios {video["Studios"]?.AsArray().Count ?? 0} | people {string.Join("+", people)} | ids {string.Join("+", providers)}");
        }

        var duet = videos.First(v => v!["Name"]!.GetValue<string>() == "Duet Song")!["Id"]!.GetValue<string>();
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{duet}?userId={user}&fields=ArtistItems,AlbumArtists");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{duet}/Similar?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{duet}/ExternalIdInfos");

        async Task NoteQueryAsync(string query)
        {
            var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true{query}", token))!["Items"]!.AsArray();
            recorder.Note($"{query} -> {string.Join(", ", items.Select(i => $"{i!["Type"]}:{i["Name"]}").Order(StringComparer.Ordinal))}");
        }

        await NoteQueryAsync("&includeItemTypes=MusicVideo&artists=Singer%20One");
        await NoteQueryAsync("&includeItemTypes=MusicVideo&years=2012");
        await NoteQueryAsync("&includeItemTypes=MusicVideo&genres=Pop");
        await NoteQueryAsync("&includeItemTypes=MusicArtist,MusicAlbum,Person");
        var artists = JsonNode.Parse(await client.GetStringAsync($"/Artists?userId={user}", token))!["Items"]!.AsArray();
        recorder.Note("artists: " + string.Join(", ", artists.Select(a => a!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal)));

        recorder.Verify(Suite, "flow-music-videos");
    }
}
