using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the API description the server publishes: its paths and their methods,
/// the security each operation asks for, the schemas (including the WebSocket messages and
/// other models the server adds), and the documentation pages.
/// </summary>
/// <remarks>
/// The document is large, so it is noted in a compact form: one line per path with its
/// methods and their security, then the schema names. Set JELLYFIN_ACCEPTANCE_RECORD=1 to
/// (re)record.
/// </remarks>
public sealed class OpenApiAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "OpenApi";

    private readonly AcceptanceApplicationFactory _factory;

    public OpenApiAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task OpenApi_MatchRecording()
    {
        using var client = _factory.CreateClient();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        using var response = await client.GetAsync(new Uri("/api-docs/openapi.json", UriKind.Relative), token);
        recorder.Note($"GET /api-docs/openapi.json -> {(int)response.StatusCode} [{response.Content.Headers.ContentType?.MediaType}]");
        var document = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!;

        recorder.Note($"openapi {document["openapi"]}, title {document["info"]?["title"]}");
        recorder.Note("security schemes: " + string.Join(", ", (document["components"]?["securitySchemes"] as JsonObject ?? []).Select(s => $"{s.Key} ({s.Value?["type"]}, {s.Value?["in"]}, {s.Value?["name"]})")));

        var paths = document["paths"]!.AsObject();
        recorder.Note($"paths: {paths.Count}");
        foreach (var (path, item) in paths.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var operations = item!.AsObject()
                .Where(o => o.Value?["responses"] is not null)
                .OrderBy(o => o.Key, StringComparer.Ordinal)
                .Select(o => $"{o.Key.ToUpperInvariant()}[{Security(o.Value!)}]{(o.Value!["deprecated"]?.GetValue<bool>() == true ? " deprecated" : string.Empty)}");
            recorder.Note($"  {path}: {string.Join(" ", operations)}");
        }

        var schemas = document["components"]!["schemas"]!.AsObject();
        recorder.Note($"schemas: {schemas.Count}");
        foreach (var (name, schema) in schemas.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            var kind = schema?["enum"] is JsonArray values ? $"enum {values.Count}"
                : schema?["properties"] is JsonObject properties ? $"object {properties.Count}"
                : schema?["oneOf"] is JsonArray oneOf ? $"oneOf {oneOf.Count}"
                : schema?["allOf"] is JsonArray allOf ? $"allOf {allOf.Count}"
                : schema?["type"]?.ToString() ?? "-";
            recorder.Note($"  {name}: {kind}");
        }

        // The documentation pages that read the document.
        foreach (var page in new[] { "/api-docs/swagger/index.html", "/api-docs/redoc/index.html", "/api-docs/swagger/custom.css", "/api-docs/redoc/custom.css" })
        {
            using var answer = await client.GetAsync(new Uri(page, UriKind.Relative), token);
            recorder.Note($"GET {page} -> {(int)answer.StatusCode} [{answer.Content.Headers.ContentType?.MediaType}]");
        }

        recorder.Verify(Suite, "openapi-document");
    }

    private static string Security(JsonNode operation)
    {
        if (operation["security"] is not JsonArray security)
        {
            return "-";
        }

        return string.Join("|", security.Select(s => string.Join("+", s!.AsObject().Select(r => r.Key + (r.Value is JsonArray scopes && scopes.Count > 0 ? ":" + string.Join(",", scopes.Select(x => x!.GetValue<string>())) : string.Empty)))));
    }
}
