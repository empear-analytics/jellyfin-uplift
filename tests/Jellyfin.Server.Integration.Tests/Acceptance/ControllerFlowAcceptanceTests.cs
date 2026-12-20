using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for sequences of related HTTP requests that change state: playlists, display
/// preferences, sessions and their remote commands, path validation, images and user data. Each
/// flow writes all of its requests and responses into one recording.
/// </summary>
/// <remarks>
/// These protect the refactoring campaign (docs/refactoring/). They use the HTTP API only. Flows
/// create their own items where they would otherwise disturb the shared library, and no flow
/// depends on another. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class ControllerFlowAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Controllers";

    // A 1x1 PNG.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly AcceptanceApplicationFactory _factory;

    public ControllerFlowAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaylistLifecycle_MatchesRecording()
    {
        var (library, recorder) = await StartAsync();
        var user = library.UserId;
        var tracks = library.Tracks;

        var created = await recorder.SendAsync(
            HttpMethod.Post,
            "/Playlists",
            $$"""{"Name":"Acceptance playlist","Ids":["{{tracks[0].Id}}","{{tracks[1].Id}}"],"UserId":"{{user}}","MediaType":"Audio","IsPublic":false}""");
        var id = Property(created, "Id");

        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/Items?userId={user}&fields=Genres");
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{id}/Items?ids={tracks[2].Id},{tracks[3].Id}&userId={user}");
        var items = await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/Items?userId={user}&startIndex=1&limit=3");
        var entries = Entries(items);
        recorder.Note($"entries: {entries.Count}");
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{id}/Items/{entries[0]}/Move/2");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/Items?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/InstantMix?userId={user}&limit=50", unordered: true);
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/Users");
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{id}/Users/{user}", """{"CanEdit":true}""");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/Users/{user}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{id}/Users/{user}");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/Users/{user}");
        await recorder.SendAsync(HttpMethod.Post, $"/Playlists/{id}", $$"""{"Name":"Renamed playlist","IsPublic":true,"Users":[{"UserId":"{{user}}","CanEdit":true}]}""");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}?userId={user}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Playlists/{id}/Items?entryIds={entries[1]},{entries[2]}");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/Items?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{Guid.Empty}/Items?userId={user}");
        await recorder.SendAsync(HttpMethod.Post, "/Playlists", """{"Name":"Empty playlist"}""");

        recorder.Verify(Suite, "flow-playlist-lifecycle");
    }

    [Fact]
    public async Task DisplayPreferences_MatchesRecording()
    {
        var (library, recorder) = await StartAsync();
        var query = $"userId={library.UserId}&client=acceptance";

        await recorder.SendAsync(HttpMethod.Get, $"/DisplayPreferences/home?{query}");
        await recorder.SendAsync(
            HttpMethod.Post,
            $"/DisplayPreferences/home?{query}",
            """
            {"Id":"home","ViewType":"Poster","SortBy":"DateCreated","IndexBy":"Genre","RememberIndexing":true,"PrimaryImageHeight":300,"PrimaryImageWidth":200,"CustomPrefs":{"theme":"dark","scroll":"horizontal"},"ScrollDirection":"Horizontal","ShowBackdrop":false,"RememberSorting":true,"SortOrder":"Descending","ShowSidebar":true,"Client":"acceptance"}
            """);
        await recorder.SendAsync(HttpMethod.Get, $"/DisplayPreferences/home?{query}");
        await recorder.SendAsync(HttpMethod.Get, $"/DisplayPreferences/other?{query}");
        await recorder.SendAsync(HttpMethod.Get, $"/DisplayPreferences/home?userId={library.UserId}&client=another-client");

        recorder.Verify(Suite, "flow-display-preferences");
    }

    [Fact]
    public async Task SessionsAndCommands_MatchRecording()
    {
        var (library, recorder) = await StartAsync();
        var user = library.UserId;

        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Capabilities?playableMediaTypes=Audio,Video&supportedCommands=MoveUp,MoveDown,Select,GoHome,DisplayMessage&supportsMediaControl=true");
        var sessions = await recorder.SendAsync(HttpMethod.Get, "/Sessions");
        var session = Property(sessions, "Id", array: true);

        await recorder.SendAsync(HttpMethod.Post, "/Sessions/Capabilities/Full", """{"PlayableMediaTypes":["Audio"],"SupportedCommands":["MoveUp","Select","DisplayMessage"],"SupportsMediaControl":true,"SupportsPersistentIdentifier":true}""");
        await recorder.SendAsync(HttpMethod.Get, "/Sessions");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Message", """{"Header":"Hello","Text":"A message from the acceptance test","TimeoutMs":1000}""");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Command/MoveUp");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Command", """{"Name":"Select","Arguments":{"a":"b"}}""");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/System/GoHome");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Playing?playCommand=PlayNow&itemIds={library.Tracks[0].Id}&startPositionTicks=1000");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Playing/Pause");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/Viewing?itemType=Audio&itemId={library.Tracks[0].Id}&itemName=Track%201");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/Viewing?itemType=Audio&itemId={library.Tracks[0].Id}&itemName=Track%201");
        await recorder.SendAsync(HttpMethod.Post, $"/Sessions/{session}/User/{user}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Sessions/{session}/User/{user}");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/no-such-session/Command/MoveUp");
        await recorder.SendAsync(HttpMethod.Post, "/Sessions/no-such-session/Playing?playCommand=PlayNow&itemIds=" + library.Tracks[0].Id);
        await recorder.SendAsync(HttpMethod.Get, "/Sessions?activeWithinSeconds=60&deviceId=69420");
        await recorder.SendAsync(HttpMethod.Get, "/Sessions?deviceId=nobody");

        recorder.Verify(Suite, "flow-sessions-and-commands");
    }

    [Fact]
    public async Task PathValidation_MatchesRecording()
    {
        var (_, recorder) = await StartAsync();

        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", $$"""{"Path":{{JsonSerializer.Serialize(AcceptanceApplicationFactory.MediaFolder)}},"IsFile":false,"ValidateWriteable":true}""");
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", $$"""{"Path":{{JsonSerializer.Serialize(AcceptanceApplicationFactory.MediaFolder)}},"IsFile":true}""");
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", $$"""{"Path":{{JsonSerializer.Serialize(System.IO.Path.Combine(AcceptanceApplicationFactory.MediaFolder, "no-such-folder"))}}}""");
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", """{"Path":""}""");
        await recorder.SendAsync(HttpMethod.Get, "/Environment/DefaultDirectoryBrowser");

        recorder.Verify(Suite, "flow-path-validation");
    }

    [Fact]
    public async Task Images_MatchRecording()
    {
        var (library, recorder) = await StartAsync();
        var movie = library.Movies[0].Id;
        var type = "image/png";

        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images/Primary");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/Images/Primary", Png, type);
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/Images/Backdrop", Png, type);
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/Images/Backdrop", Png, type);
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/Images/Logo", Png, type);
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images/Primary?maxWidth=1&maxHeight=1&format=Png&quality=80");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images/Backdrop/0");
        await recorder.SendAsync(HttpMethod.Head, $"/Items/{movie}/Images/Logo");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/Images/Backdrop/0/Index?newIndex=1");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/Images/Backdrop/1/Index?newIndex=1");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{Guid.Empty}/Images/Backdrop/0/Index?newIndex=1");
        await recorder.SendAsync(HttpMethod.Delete, $"/Items/{movie}/Images/Logo");
        await recorder.SendAsync(HttpMethod.Delete, $"/Items/{movie}/Images/Backdrop/0");
        await recorder.SendAsync(HttpMethod.Delete, $"/Items/{movie}/Images/Backdrop/0");
        await recorder.SendAsync(HttpMethod.Delete, $"/Items/{movie}/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images/Disc");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{Guid.Empty}/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, "/Artists/Zzyzx Acceptance Quartet/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, "/Genres/Drama/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, "/Studios/Studio One/Images/Primary");
        await recorder.SendAsync(HttpMethod.Get, $"/UserImage?userId={library.UserId}");

        recorder.Verify(Suite, "flow-images");
    }

    [Fact]
    public async Task UserData_MatchesRecording()
    {
        var (library, recorder) = await StartAsync();
        var user = library.UserId;
        var movie = library.Movies[2].Id;

        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/{movie}/UserData?userId={user}");
        await recorder.SendAsync(HttpMethod.Post, $"/UserFavoriteItems/{movie}?userId={user}");
        await recorder.SendAsync(HttpMethod.Post, $"/UserPlayedItems/{movie}?userId={user}&datePlayed=2026-02-03T04:05:06Z");
        await recorder.SendAsync(HttpMethod.Post, $"/UserItems/{movie}/Rating?userId={user}&likes=true");
        await recorder.SendAsync(HttpMethod.Post, $"/UserItems/{movie}/UserData?userId={user}", """{"PlaybackPositionTicks":3000000,"PlayCount":2,"IsFavorite":true,"Likes":false}""");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/{movie}/UserData?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&filters=IsFavorite&recursive=true&includeItemTypes=Movie");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&filters=IsPlayed&recursive=true&includeItemTypes=Movie");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/Resume?userId={user}&mediaTypes=Video");
        await recorder.SendAsync(HttpMethod.Delete, $"/UserItems/{movie}/Rating?userId={user}");
        await recorder.SendAsync(HttpMethod.Delete, $"/UserPlayedItems/{movie}?userId={user}");
        await recorder.SendAsync(HttpMethod.Delete, $"/UserFavoriteItems/{movie}?userId={user}");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/{movie}/UserData?userId={user}");
        await recorder.SendAsync(HttpMethod.Post, $"/PlayingItems/{movie}?playSessionId=acceptance&mediaSourceId={movie:N}");
        await recorder.SendAsync(HttpMethod.Post, $"/PlayingItems/{movie}/Progress?positionTicks=5000&playSessionId=acceptance&mediaSourceId={movie:N}&isPaused=true");
        await recorder.SendAsync(HttpMethod.Delete, $"/PlayingItems/{movie}?positionTicks=9000&playSessionId=acceptance&mediaSourceId={movie:N}");
        await recorder.SendAsync(HttpMethod.Get, $"/UserItems/{movie}/UserData?userId={user}");

        recorder.Verify(Suite, "flow-user-data");
    }

    [Fact]
    public async Task VideoStreams_MatchRecording()
    {
        var item = new TestItem("controller-video-file", TestItem.H264Sdr.Streams, RealFile: true);
        var id = await _factory.EnsureItemAsync(item);
        var (_, recorder) = await StartAsync();
        var common = $"static=true&mediaSourceId={id:N}&deviceId=acceptance";

        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{id:N}/stream?{common}");
        await recorder.SendAsync(HttpMethod.Head, $"/Videos/{id:N}/stream?{common}");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{id:N}/stream?{common}", range: "bytes=0-9");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{id:N}/stream?{common}", range: "bytes=5-");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{id:N}/stream?{common}", range: "bytes=900-");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{id:N}/stream.mkv?{common}");
        await recorder.SendAsync(HttpMethod.Head, $"/Videos/{id:N}/stream.mkv?{common}");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{id:N}/stream.mp4?{common}", range: "bytes=2-4");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{Guid.Empty:N}/stream?static=true");
        await recorder.SendAsync(HttpMethod.Get, $"/Videos/{id:N}/AdditionalParts");

        recorder.Verify(Suite, "flow-video-streams");
    }

    [Fact]
    public async Task MergeAndSplitVersions_MatchRecording()
    {
        // The library first: its first scan removes root items whose path does not exist, which
        // on macOS and Linux includes these two (/acceptance/media/... is rooted there).
        var (library, recorder) = await StartAsync();
        var first = await _factory.EnsureItemAsync(new TestItem("controller-merge-a", TestItem.H264Sdr.Streams));
        var second = await _factory.EnsureItemAsync(new TestItem("controller-merge-b", TestItem.Av1.Streams));
        var user = library.UserId;

        await recorder.SendAsync(HttpMethod.Post, $"/Videos/MergeVersions?ids={first}");
        await recorder.SendAsync(HttpMethod.Post, $"/Videos/MergeVersions?ids={first},{Guid.Empty}");
        await recorder.SendAsync(HttpMethod.Post, $"/Videos/MergeVersions?ids={first},{second}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{first}?userId={user}&fields=MediaSources");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&ids={first},{second}&sortBy=SortName");
        await recorder.SendAsync(HttpMethod.Delete, $"/Videos/{first}/AlternateSources");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{first}?userId={user}&fields=MediaSources");
        await recorder.SendAsync(HttpMethod.Delete, $"/Videos/{Guid.Empty}/AlternateSources");

        recorder.Verify(Suite, "flow-merge-and-split-versions");
    }

    private async Task<(AcceptanceLibrary Library, HttpRecorder Recorder)> StartAsync()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        var client = await _factory.CreateAuthenticatedClientAsync();
        return (library, new HttpRecorder(_factory, client));
    }

    private static string Property(string json, string name, bool array = false)
    {
        using var document = JsonDocument.Parse(json);
        var element = array ? document.RootElement[0] : document.RootElement;
        return element.GetProperty(name).GetString() ?? string.Empty;
    }

    private static List<string> Entries(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("Items").EnumerateArray()
            .Select(i => i.GetProperty("PlaylistItemId").GetString() ?? string.Empty)
            .ToList();
    }
}
