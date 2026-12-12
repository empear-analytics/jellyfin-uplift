using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server reads from a hand-written collection.xml whose lists are empty elements or
/// hold elements it does not know beside the ones it does (taglines, countries, genres, tags,
/// people, trailers, studios, collection items), with a TMDb collection number.
/// </summary>
public sealed class CollectionXmlEdgesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "CollectionXmlEdges";

    private const string Fields = "fields=Path,Genres,Tags,Studios,People,ProviderIds,Taglines,ProductionLocations,RemoteTrailers&enableImages=false";

    private const string Xml = """
        <?xml version="1.0" encoding="utf-8" standalone="yes"?>
        <Item>
          <LocalTitle>Edge Collection</LocalTitle>
          <TagLines/>
          <Countries/>
          <Genres/>
          <Tags/>
          <Persons/>
          <Trailers/>
          <Studios/>
          <CollectionItems/>
          <TagLines><Mystery>skipped</Mystery><Tagline>The one tagline</Tagline></TagLines>
          <Countries><Mystery>skipped</Mystery><Country>Sweden</Country></Countries>
          <Genres><Mystery>skipped</Mystery><Genre>Edge Genre</Genre></Genres>
          <Tags><Mystery>skipped</Mystery><Tag>edge-tag</Tag></Tags>
          <Persons><Mystery>skipped</Mystery><Person><Name>Edge Person</Name><Type>Actor</Type><Role>Lead</Role></Person></Persons>
          <Trailers><Mystery>skipped</Mystery><Trailer>https://www.youtube.com/watch?v=edge0000001</Trailer></Trailers>
          <Studios><Mystery>skipped</Mystery><Studio>Edge Studio</Studio></Studios>
          <CollectionNumber>4242</CollectionNumber>
          <CollectionItems>
            <Mystery>skipped</Mystery>
            <CollectionItem><Mystery>skipped</Mystery><Path>/nowhere/edge.mkv</Path></CollectionItem>
          </CollectionItems>
        </Item>
        """;

    private readonly AcceptanceApplicationFactory _factory;

    public CollectionXmlEdgesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CollectionXmlEdges_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();

        OfflineLibraries.DisableRemoteFetchers(_factory);
        using var created = await client.PostAsync(new Uri("/Collections?name=Edge%20Collection", UriKind.Relative), null, token);
        recorder.Note($"collection made: {(int)created.StatusCode}");
        var id = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        var path = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&ids={id}&fields=Path", token))!["Items"]![0]!["Path"]!.GetValue<string>();
        var xml = Path.Combine(path, "collection.xml");
        for (var i = 0; i < 100 && !File.Exists(xml); i++)
        {
            await Task.Delay(100, token);
        }

        await File.WriteAllTextAsync(xml, Xml, token);
        File.SetLastWriteTimeUtc(xml, DateTime.UtcNow.AddMinutes(1));
        await _factory.WhileRefreshingAsync(async () =>
        {
            using var response = await client.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=None", UriKind.Relative), null, token);
            recorder.Note($"refreshed: {(int)response.StatusCode}");
        });

        var item = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&ids={id}&{Fields}", token))!["Items"]![0]!;
        string List(string field) => string.Join(", ", (item[field] as JsonArray ?? []).Select(v => v is JsonObject o ? o.ToJsonString() : v!.ToString()));
        recorder.Note($"name: {item["Name"]}");
        recorder.Note($"taglines: [{List("Taglines")}]");
        recorder.Note($"countries: [{List("ProductionLocations")}]");
        recorder.Note($"genres: [{List("Genres")}]");
        recorder.Note($"tags: [{List("Tags")}]");
        recorder.Note($"studios: [{string.Join(", ", (item["Studios"] as JsonArray ?? []).Select(s => s!["Name"]))}]");
        recorder.Note($"people: [{string.Join(", ", (item["People"] as JsonArray ?? []).Select(p => $"{p!["Name"]} ({p["Type"]}, {p["Role"]})"))}]");
        recorder.Note($"trailers: [{string.Join(", ", (item["RemoteTrailers"] as JsonArray ?? []).Select(t => t!["Url"]))}]");
        recorder.Note($"provider ids: {(item["ProviderIds"] as JsonObject)?.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}").Aggregate(string.Empty, (a, b) => a.Length == 0 ? b : a + ", " + b)}");
        var children = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&parentId={id}&enableImages=false", token))!["TotalRecordCount"];
        recorder.Note($"items in the collection: {children}");

        recorder.Verify(Suite, "flow-collection-xml-edges");
    }
}
