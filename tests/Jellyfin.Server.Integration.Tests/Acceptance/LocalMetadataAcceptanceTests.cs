using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the XML files the server keeps for collections and playlists
/// (collection.xml, playlist.xml): what it writes when one is made, and what it reads back from a
/// hand-written file with every element it knows, odd values included.
/// </summary>
/// <remarks>
/// A class of its own, on the shared library: the collection and the playlist hold its first
/// movies. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class LocalMetadataAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LocalMetadata";

    private const string Fields = "fields=Path,Overview,Genres,Tags,Studios,People,ProviderIds,SortName,OriginalTitle,Taglines,ProductionLocations,DateCreated,CustomRating,OfficialRating,LockedFields,RemoteTrailers,DisplayOrder&enableImages=false";

    private readonly AcceptanceApplicationFactory _factory;

    public LocalMetadataAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CollectionXml_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = library.UserId.ToString("N");
        var ids = string.Join(',', library.Movies.Take(2).Select(m => m.Id.ToString("N")));

        var created = await recorder.SendAsync(HttpMethod.Post, $"/Collections?name=Local%20Saga&ids={ids}");
        var id = JsonNode.Parse(created)!["Id"]!.GetValue<string>();
        var path = await PathOfAsync(client, user, id);
        var xml = Path.Combine(path, "collection.xml");

        // Making a collection queues a refresh that saves the file again, with what the movies
        // share; let the queued refreshes end, so none of them saves over the file below. Under
        // load the save can still come a little after, so wait for it too.
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        for (var i = 0; i < 600 && !(File.Exists(xml) && (await File.ReadAllTextAsync(xml, TestContext.Current.CancellationToken)).Contains("<Genres>", StringComparison.Ordinal)); i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        await NoteFileAsync(recorder, "written", xml);

        var movie = library.Movies[2];
        var content = $"""
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <Item>
              <Added>2/3/2004 05:06:07</Added>
              <LocalTitle>Local Saga, Read Back</LocalTitle>
              <OriginalTitle>Saga Originale</OriginalTitle>
              <SortTitle>Saga, Local</SortTitle>
              <Overview>An overview from collection.xml.</Overview>
              <CriticRating>87.5</CriticRating>
              <Rating>7,8</Rating>
              <ContentRating>PG-13</ContentRating>
              <CustomRating>Family</CustomRating>
              <Language>fr</Language>
              <CountryCode>FR</CountryCode>
              <ProductionYear>2004</ProductionYear>
              <PremiereDate>2004-02-03</PremiereDate>
              <EndDate>2008-09-10</EndDate>
              <RunningTime>95 minutes</RunningTime>
              <AspectRatio>2.35:1</AspectRatio>
              <DisplayOrder>PremiereDate</DisplayOrder>
              <LockData>false</LockData>
              <LockedFields>Genres|NoSuchField|Studios</LockedFields>
              <TagLines><Tagline>First tagline</Tagline><Tagline></Tagline><Tagline>Second tagline</Tagline></TagLines>
              <Countries><Country>France</Country><Country>Belgium</Country></Countries>
              <Genres><Genre>Drama</Genre><Genre>Drama</Genre><Genre>Mystery</Genre></Genres>
              <Tags><Tag>local</Tag><Tag>xml</Tag></Tags>
              <Studios><Studio>Local Studio</Studio></Studios>
              <Network>Local Network</Network>
              <Director>Dee Rector|Co Director</Director>
              <Writer>Rye Ter</Writer>
              <Actors>Ann Actor|Bob Actor</Actors>
              <GuestStars>Guest Star</GuestStars>
              <Persons>
                <Person><Name>Pat Person</Name><Type>Producer</Type><Role>Boss</Role><SortOrder>3</SortOrder></Person>
                <Person><Name></Name><Type>Actor</Type></Person>
              </Persons>
              <Trailer>https://trailers.example.org/one</Trailer>
              <Trailers><Trailer>https://trailers.example.org/two</Trailer></Trailers>
              <Format3D>HSBS</Format3D>
              <Tmdb>12345</Tmdb>
              <IMDB>tt0000001</IMDB>
              <Unknown><Nested>skipped</Nested></Unknown>
              <CollectionItems>
                <CollectionItem><Path>{SecurityElement.Escape(movie.Path)}</Path></CollectionItem>
                <CollectionItem><ItemId>{library.Movies[0].Id:N}</ItemId></CollectionItem>
                <CollectionItem><Path>/nowhere/missing.mkv</Path></CollectionItem>
                <CollectionItem></CollectionItem>
              </CollectionItems>
            </Item>
            """;
        await File.WriteAllTextAsync(xml, content, TestContext.Current.CancellationToken);

        // Newer than the item's last save for certain, so the refresh reads it.
        File.SetLastWriteTimeUtc(xml, DateTime.UtcNow.AddMinutes(1));
        await RefreshAsync(client, id);
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&ids={id}&{Fields}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&parentId={id}&sortBy=SortName&fields=Path&enableImages=false");
        await NoteFileAsync(recorder, "after the refresh", xml);

        // Saving the collection as it was read writes every field it now holds to the file.
        var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}&{Fields}", TestContext.Current.CancellationToken))!.AsObject();
        await _factory.WhileRefreshingAsync(async () =>
        {
            using var response = await client.PostAsync(new Uri($"/Items/{id}", UriKind.Relative), new StringContent(dto.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
            recorder.Note($"saved as read: {(int)response.StatusCode}");
        });
        for (var i = 0; i < 100 && !(await File.ReadAllTextAsync(xml, TestContext.Current.CancellationToken)).Contains("<OriginalTitle>", StringComparison.Ordinal); i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        await NoteFileAsync(recorder, "saved as read", xml);

        recorder.Verify(Suite, "flow-collection-xml");
    }

    [Fact]
    public async Task PlaylistXml_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = library.UserId.ToString("N");

        var created = await recorder.SendAsync(HttpMethod.Post, "/Playlists", JsonSerializer.Serialize(new
        {
            Name = "Local List",
            Ids = library.Movies.Take(2).Select(m => m.Id).ToArray(),
            UserId = library.UserId,
            MediaType = "Video"
        }));
        var id = JsonNode.Parse(created)!["Id"]!.GetValue<string>();
        var path = await PathOfAsync(client, user, id);
        var xml = Path.Combine(path, "playlist.xml");
        await NoteFileAsync(recorder, "written", xml);

        // Let the refreshes that making it queued end, so none of them saves over the file below.
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var content = $"""
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <Item>
              <LocalTitle>Local List, Read Back</LocalTitle>
              <Overview>An overview from playlist.xml.</Overview>
              <Genres><Genre>Comedy</Genre></Genres>
              <PlaylistMediaType>Video</PlaylistMediaType>
              <OwnerUserId>{library.UserId:N}</OwnerUserId>
              <Shares>
                <Share><UserId>{Guid.Parse("0f0f0f0f-0000-4000-8000-000000000001"):N}</UserId><CanEdit>true</CanEdit></Share>
                <Share><UserId>not-a-guid</UserId><CanEdit>true</CanEdit></Share>
                <Share><UserId>{Guid.Parse("0f0f0f0f-0000-4000-8000-000000000002"):N}</UserId><CanEdit>maybe</CanEdit></Share>
              </Shares>
              <PlaylistItems>
                <PlaylistItem><Path>{SecurityElement.Escape(library.Movies[2].Path)}</Path></PlaylistItem>
                <PlaylistItem><Path>{SecurityElement.Escape(library.Movies[0].Path)}</Path></PlaylistItem>
                <PlaylistItem><Path>/nowhere/missing.mkv</Path></PlaylistItem>
              </PlaylistItems>
            </Item>
            """;
        await File.WriteAllTextAsync(xml, content, TestContext.Current.CancellationToken);

        // Newer than the item's last save for certain, so the refresh reads it.
        File.SetLastWriteTimeUtc(xml, DateTime.UtcNow.AddMinutes(1));
        await RefreshAsync(client, id);
        await recorder.SendAsync(HttpMethod.Get, $"/Items?userId={user}&ids={id}&fields=Path,Overview,Genres&enableImages=false");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/Items?userId={user}&fields=Path&enableImages=false");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}/Users");
        await recorder.SendAsync(HttpMethod.Get, $"/Playlists/{id}");
        await NoteFileAsync(recorder, "after the refresh", xml);

        recorder.Verify(Suite, "flow-playlist-xml");
    }

    private static async Task<string> PathOfAsync(HttpClient client, string user, string id)
    {
        var body = await client.GetStringAsync($"/Items?userId={user}&ids={id}&fields=Path", TestContext.Current.CancellationToken);
        return JsonNode.Parse(body)!["Items"]![0]!["Path"]!.GetValue<string>();
    }

    private static async Task NoteFileAsync(HttpRecorder recorder, string when, string path)
    {
        for (var i = 0; i < 100 && !File.Exists(path); i++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        recorder.Note($"-- {Path.GetFileName(path)}, {when}:");
        if (!File.Exists(path))
        {
            recorder.Note("(none)");
            return;
        }

        var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        foreach (var line in text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => !l.TrimStart().StartsWith("<Added>", StringComparison.Ordinal) && !l.TrimStart().StartsWith("<DateCreated>", StringComparison.Ordinal)))
        {
            recorder.Note(line);
        }
    }

    private async Task RefreshAsync(HttpClient client, string id)
    {
        await _factory.WhileRefreshingAsync(async () =>
        {
            using var response = await client.PostAsync(
                new Uri($"/Items/{id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=None", UriKind.Relative),
                null,
                TestContext.Current.CancellationToken);
            response.EnsureSuccessStatusCode();
        });
    }
}
