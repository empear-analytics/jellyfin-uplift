using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Changes the library monitor does not act on. Libraries watched in real time: one inside
/// another's folder, and one whose folder is deleted before the folders are watched again.
/// Then changes reported by a client to a library that is not watched: the folder of a movie
/// whose poster the server has just saved next to it (with a new version of the movie in it),
/// that poster itself, a sample file, and a movie in a folder holding a .ignore file.
/// Recorded: the libraries, and the movies with their versions after the reports.
/// </summary>
public sealed class MonitorIgnoresAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "MonitorIgnores";

    private readonly AcceptanceApplicationFactory _factory;

    public MonitorIgnoresAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MonitorIgnores_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "monitorignores-" + Path.GetFileName(_factory.Root));
        var watched = Path.Combine(root, "watched");
        var nested = Path.Combine(watched, "zz-nested");
        var vanished = Path.Combine(root, "vanished");

        var system = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", token))!.AsObject();
        system["LibraryMonitorDelay"] = 1;
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration", system.ToJsonString());

        OfflineLibraries.Write(root, "watched/Kept (2020)/Kept (2020).mkv");
        OfflineLibraries.Write(root, "watched/Hidden (2021)/Hidden (2021).mkv");
        OfflineLibraries.Write(root, "watched/Hidden (2021)/.ignore", string.Empty);
        Directory.CreateDirectory(nested);
        OfflineLibraries.Write(root, "vanished/Gone (2022)/Gone (2022).mkv");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Ignores Watched", "movies", watched, saveLocalMetadata: true, realtimeMonitor: true);
        await OfflineLibraries.AddAsync(_factory, client, "Ignores Nested", "movies", nested, realtimeMonitor: true);
        await OfflineLibraries.AddAsync(_factory, client, "Ignores Vanished", "movies", vanished, realtimeMonitor: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        // Watching starts again whenever the libraries change: the vanished folder is passed over.
        Directory.Delete(vanished, true);
        recorder.Note("the folder of Ignores Vanished is deleted");
        await recorder.SendAsync(HttpMethod.Post, "/Library/VirtualFolders/LibraryOptions", JsonSerializer.Serialize(new
        {
            Id = await LibraryIdAsync(client, "Ignores Watched"),
            LibraryOptions = new { EnableRealtimeMonitor = false, SaveLocalMetadata = true, TypeOptions = Array.Empty<object>() }
        }));
        await NoteLibrariesAsync(recorder, client);
        await NoteMoviesAsync(recorder, client, user, watched, "after the scan");

        var kept = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&searchTerm=Kept", token))!["Items"]![0]!["Id"]!.GetValue<string>();
        await _factory.WhileRefreshingAsync(async () =>
        {
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{kept}/Images/Primary", Convert.ToBase64String(Png()), "image/png");
        });
        var keptFolder = Path.Combine(watched, "Kept (2020)");
        recorder.Note("files next to Kept: " + string.Join(", ", Directory.GetFiles(keptFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal)));

        OfflineLibraries.Write(watched, "Kept (2020)/Kept (2020) - Extended.mkv");
        OfflineLibraries.Write(watched, "Kept (2020)/sample.mkv");
        var poster = Path.Combine(keptFolder, "folder.png");
        await recorder.SendAsync(HttpMethod.Post, "/Library/Media/Updated", JsonSerializer.Serialize(new
        {
            Updates = new object[]
            {
                new { Path = keptFolder, UpdateType = "Modified" },
                new { Path = poster, UpdateType = "Modified" },
                new { Path = Path.Combine(keptFolder, "sample.mkv"), UpdateType = "Created" },
                new { Path = Path.Combine(watched, "Hidden (2021)", "Hidden (2021).mkv"), UpdateType = "Created" }
            }
        }));

        // The monitor waits a second for more changes before it refreshes; give it three.
        await Task.Delay(3000, token);
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteMoviesAsync(recorder, client, user, watched, "after the reports");

        recorder.Verify(Suite, "flow-monitor-ignores");
    }

    private static async Task NoteLibrariesAsync(HttpRecorder recorder, HttpClient client)
    {
        var token = TestContext.Current.CancellationToken;
        var libraries = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray()
            .Where(l => l!["Name"]!.GetValue<string>().StartsWith("Ignores", StringComparison.Ordinal))
            .Select(l => $"{l!["Name"]} (realtime {l["LibraryOptions"]!["EnableRealtimeMonitor"]}, {l["Locations"]!.AsArray().Count} location, exists {Directory.Exists(l["Locations"]![0]!.GetValue<string>())})")
            .Order(StringComparer.Ordinal);
        recorder.Note("libraries: " + string.Join("; ", libraries));
    }

    private static async Task NoteMoviesAsync(HttpRecorder recorder, HttpClient client, string user, string root, string title)
    {
        var token = TestContext.Current.CancellationToken;
        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaSources", token))!["Items"]!.AsArray()
            .Where(m => m!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .Select(m => $"{m!["Name"]} (versions {m["MediaSources"]?.AsArray().Count ?? 0})")
            .Order(StringComparer.Ordinal);
        recorder.Note($"movies {title}: {string.Join(", ", movies)}");
    }

    private static async Task<string> LibraryIdAsync(HttpClient client, string name)
        => JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", TestContext.Current.CancellationToken))!.AsArray()
            .First(l => l!["Name"]!.GetValue<string>() == name)!["ItemId"]!.GetValue<string>();

    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(60, 90);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
