using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Collections and playlists kept as folders of a movies library, not made over HTTP: a folder
/// named "[boxset]" with a collection.xml, one with a collection.xml whose item list is empty,
/// and a folder with a playlist.xml. Their files name movies of the library by the server's own
/// paths and ids, with empty, unknown and invalid entries among them. Recorded: the
/// collections and playlists the scan makes and the movies in each.
/// </summary>
/// <remarks>
/// A class of its own, with a library of its own, and no remote fetcher. The movies are scanned
/// first, so the files can name them by the paths the server stores; the folders are added
/// after, and a second scan reads them. Collections and playlists made over HTTP live in the
/// server's data folder, where the items in their files are not read; these are not.
/// </remarks>
public sealed class ExternalListsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ExternalLists";

    private readonly AcceptanceApplicationFactory _factory;

    public ExternalListsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ExternalLists_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "external-lists-" + Path.GetFileName(_factory.Root));

        foreach (var name in new[] { "Alpha (2001)", "Beta (2002)", "Gamma (2003)" })
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "External Lists", "movies", root);
        await _factory.ScanLibraryAsync();

        async Task<JsonObject[]> ItemsAsync(string types) => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={types}&fields=Path,ChildCount&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToArray();

        var movies = (await ItemsAsync("Movie")).ToDictionary(m => m["Name"]!.GetValue<string>().Split(' ')[0], m => (Id: m["Id"]!.GetValue<string>(), Path: SecurityElement.Escape(m["Path"]!.GetValue<string>())));
        recorder.Note("movies: " + string.Join(", ", movies.Keys));

        OfflineLibraries.Write(
            root,
            "Trilogy [boxset]/collection.xml",
            $"""
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <Item>
              <LocalTitle>Trilogy</LocalTitle>
              <CollectionItems/>
              <CollectionItems>
                <Junk>skipped</Junk>
                <CollectionItem><Path>{movies["Gamma"].Path}</Path></CollectionItem>
                <CollectionItem/>
                <CollectionItem><Mystery>no path, no id</Mystery></CollectionItem>
                <CollectionItem><ItemId>{movies["Alpha"].Id}</ItemId></CollectionItem>
                <CollectionItem><Path>/nowhere/missing.mkv</Path></CollectionItem>
              </CollectionItems>
            </Item>
            """);
        OfflineLibraries.Write(
            root,
            "Hollow Set/collection.xml",
            """
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <Item>
              <LocalTitle>Hollow Set</LocalTitle>
              <CollectionItems/>
            </Item>
            """);
        OfflineLibraries.Write(
            root,
            "Movie Night/playlist.xml",
            $"""
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <Item>
              <LocalTitle>Movie Night</LocalTitle>
              <PlaylistMediaType>NotAType</PlaylistMediaType>
              <PlaylistMediaType>Video</PlaylistMediaType>
              <PlaylistItems/>
              <PlaylistItems>
                <Junk>skipped</Junk>
                <PlaylistItem><Path>{movies["Beta"].Path}</Path></PlaylistItem>
                <PlaylistItem/>
                <PlaylistItem><Mystery>no path, no id</Mystery></PlaylistItem>
                <PlaylistItem><Path>{movies["Alpha"].Path}</Path></PlaylistItem>
              </PlaylistItems>
            </Item>
            """);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        foreach (var set in await ItemsAsync("BoxSet"))
        {
            var id = set["Id"]!.GetValue<string>();
            var children = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={id}&sortBy=SortName&enableImages=false", token))!["Items"]!.AsArray()
                .Select(c => c!["Name"]!.GetValue<string>());
            recorder.Note($"collection {set["Name"]}: child count {set["ChildCount"]}, movies [{string.Join(", ", children)}]");
        }

        foreach (var list in await ItemsAsync("Playlist"))
        {
            var id = list["Id"]!.GetValue<string>();
            var entries = JsonNode.Parse(await client.GetStringAsync($"/Playlists/{id}/Items?userId={user}&enableImages=false", token))!["Items"]!.AsArray()
                .Select(c => c!["Name"]!.GetValue<string>());
            var info = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!;
            recorder.Note($"playlist {list["Name"]}: media type {info["MediaType"]}, entries [{string.Join(", ", entries)}]");
        }

        recorder.Verify(Suite, "flow-external-lists");
    }
}
