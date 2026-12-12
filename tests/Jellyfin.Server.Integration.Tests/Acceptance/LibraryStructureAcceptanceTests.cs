using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the structure of the library over HTTP: adding, renaming and removing
/// libraries, their folders and their options, and what a rename does to a user's settings.
/// </summary>
/// <remarks>
/// A class of its own, as it changes the libraries of its server. The folders are real, empty
/// ones. A rename and a change of folders finish in the background, so after each the test scans
/// the library and waits for the scan, which makes the library items match the folders on disk
/// again. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class LibraryStructureAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LibraryStructure";

    private readonly AcceptanceApplicationFactory _factory;

    public LibraryStructureAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task VirtualFolders_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "structure-" + Path.GetFileName(_factory.Root));
        string Folder(string name)
        {
            var path = Path.Combine(root, name);
            Directory.CreateDirectory(path);
            return path;
        }

        var (a, b, c) = (Folder("a"), Folder("b"), Folder("c"));
        var missing = Path.Combine(root, "missing");
        const string Folders = "/Library/VirtualFolders";

        async Task Scan()
        {
            await _factory.ScanLibraryAsync();
            recorder.Note("-- library scanned");
        }

        await recorder.SendAsync(HttpMethod.Get, Folders);

        recorder.Note("-- add libraries");
        var options = JsonSerializer.Serialize(new { LibraryOptions = new { EnableRealtimeMonitor = false, EnablePhotos = false, SaveLocalMetadata = true, PreferredMetadataLanguage = "sv", MetadataCountryCode = "SE" } });
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}?name=Films&collectionType=movies&paths={Uri.EscapeDataString(a)}", options);
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}?name=Shows&collectionType=tvshows");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}?name=Mixed");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}?name=Films&collectionType=movies");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}?name=Nowhere&collectionType=music&paths={Uri.EscapeDataString(missing)}");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}?name=");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}?collectionType=books");
        await recorder.SendAsync(HttpMethod.Get, Folders);
        await recorder.SendAsync(HttpMethod.Get, "/Library/MediaFolders");
        await recorder.SendAsync(HttpMethod.Get, "/Library/PhysicalPaths");

        recorder.Note("-- folders of a library");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Paths", JsonSerializer.Serialize(new { Name = "Films", Path = b }));
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Paths?refreshLibrary=false", JsonSerializer.Serialize(new { Name = "Shows", PathInfo = new { Path = c } }));
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Paths", JsonSerializer.Serialize(new { Name = "Films" }));
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Paths", JsonSerializer.Serialize(new { Name = "Films", Path = missing }));
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Paths", JsonSerializer.Serialize(new { Name = "Nosuch", Path = c }));
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Paths/Update", JsonSerializer.Serialize(new { Name = "Films", PathInfo = new { Path = b, NetworkPath = "smb://nas/films-b" } }));
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Paths/Update", JsonSerializer.Serialize(new { Name = string.Empty, PathInfo = new { Path = b } }));
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Paths/Update", JsonSerializer.Serialize(new { Name = "Films", PathInfo = new { Path = missing } }));
        await Scan();
        await recorder.SendAsync(HttpMethod.Get, Folders);
        await recorder.SendAsync(HttpMethod.Delete, $"{Folders}/Paths?name=Shows&path={Uri.EscapeDataString(c)}");
        await recorder.SendAsync(HttpMethod.Delete, $"{Folders}/Paths?name=Shows&path={Uri.EscapeDataString(c)}");
        await recorder.SendAsync(HttpMethod.Delete, $"{Folders}/Paths?name=Shows&path=");
        await Scan();
        await recorder.SendAsync(HttpMethod.Get, Folders);

        recorder.Note("-- library options");
        var films = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, Folders))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == "Films")!;
        var filmsId = films["ItemId"]!.GetValue<string>();
        var libraryOptions = films["LibraryOptions"]!.AsObject();
        libraryOptions["EnableChapterImageExtraction"] = true;
        libraryOptions["AutomaticRefreshIntervalDays"] = 30;
        libraryOptions["SeasonZeroDisplayName"] = "Extras";
        libraryOptions["DisabledSubtitleFetchers"] = new JsonArray("Open Subtitles");
        libraryOptions["PathInfos"] = new JsonArray(new JsonObject { ["Path"] = a }, new JsonObject { ["Path"] = b }, new JsonObject { ["Path"] = c });
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/LibraryOptions", new JsonObject { ["Id"] = filmsId, ["LibraryOptions"] = libraryOptions.DeepClone() }.ToJsonString());
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/LibraryOptions", new JsonObject { ["Id"] = Guid.NewGuid().ToString(), ["LibraryOptions"] = libraryOptions.DeepClone() }.ToJsonString());
        await Scan();
        await recorder.SendAsync(HttpMethod.Get, Folders);

        recorder.Note("-- a user's settings name the library, and the library is renamed");
        var me = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, "/Users/Me"))!;
        var userId = me["Id"]!.GetValue<string>();
        var configuration = me["Configuration"]!.AsObject();
        configuration["OrderedViews"] = new JsonArray(filmsId);
        configuration["MyMediaExcludes"] = new JsonArray(filmsId);
        configuration["LatestItemsExcludes"] = new JsonArray(filmsId);
        configuration["GroupedFolders"] = new JsonArray(filmsId);
        await recorder.SendAsync(HttpMethod.Post, $"/Users/Configuration?userId={userId}", configuration.ToJsonString());
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Name?name=Films&newName=Movies");
        await Scan();
        await recorder.SendAsync(HttpMethod.Get, Folders);
        await recorder.SendAsync(HttpMethod.Get, "/Users/Me");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Name?name=Movies&newName=movies");
        await Scan();
        await recorder.SendAsync(HttpMethod.Get, Folders);
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Name?name=movies&newName=Shows");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Name?name=Nosuch&newName=Other");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Name?name=movies&newName=a%3Ab%2Fc");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Name?name=movies");
        await recorder.SendAsync(HttpMethod.Post, $"{Folders}/Name?newName=Other");

        recorder.Note("-- remove libraries");
        await recorder.SendAsync(HttpMethod.Delete, $"{Folders}?name=Shows");
        await recorder.SendAsync(HttpMethod.Delete, $"{Folders}?name=Shows");
        await recorder.SendAsync(HttpMethod.Delete, $"{Folders}?name=Mixed&refreshLibrary=false");
        await Scan();
        await recorder.SendAsync(HttpMethod.Get, Folders);
        await recorder.SendAsync(HttpMethod.Get, "/Library/MediaFolders");
        await recorder.SendAsync(HttpMethod.Get, "/Users/Me");

        recorder.Verify(Suite, "flow-virtual-folders");
    }
}
