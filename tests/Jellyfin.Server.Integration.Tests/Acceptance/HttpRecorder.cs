using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Sends requests to the in-memory server and writes down the status and the response body in a
/// form that is the same on every run: ids are numbered by first appearance, timestamps are
/// masked, JSON is indented, and the server's folders and access token are masked.
/// </summary>
internal sealed partial class HttpRecorder
{
    // Properties a background metadata refresh fills in while a test runs, so they differ between
    // runs: the first request for an artist, genre or studio creates the item and queues a refresh.
    private static readonly string[] _volatile = ["ExternalUrls"];

    private readonly AcceptanceApplicationFactory _factory;
    private readonly HttpClient _client;
    private readonly Dictionary<string, string> _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _text = new();

    public HttpRecorder(AcceptanceApplicationFactory factory, HttpClient client)
    {
        _factory = factory;
        _client = client;
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b|\b[0-9a-fA-F]{32}\b")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"acceptance-host-[A-Za-z0-9]+")]
    private static partial Regex HostFolderPattern();

    [GeneratedRegex(@"""traceId"":\s*""[^""]*""")]
    private static partial Regex TracePattern();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})?")]
    private static partial Regex TimePattern();

    /// <summary>
    /// Sends a request and appends the outcome to the recording.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="url">The URL; it appears in the recording with its ids numbered.</param>
    /// <param name="json">The JSON request body, if any.</param>
    /// <returns>The response body as sent.</returns>
    public async Task<string> SendAsync(HttpMethod method, string url, string? body = null, string contentType = "application/json", string? range = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            // Image uploads are sent as base64 text with an image content type.
            request.Content = contentType.StartsWith("image/", StringComparison.Ordinal)
                ? new StringContent(body, Encoding.ASCII, contentType)
                : new StringContent(body, Encoding.UTF8, contentType);
        }

        if (range is not null)
        {
            request.Headers.TryAddWithoutValidation("Range", range);
        }

        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var type = response.Content.Headers.ContentType?.MediaType ?? "-";
        var text = type.StartsWith("image/", StringComparison.Ordinal) || type == "application/octet-stream"
            ? "(binary)"
            : await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var headers = range is not null || method == HttpMethod.Head
            ? $"  accept-ranges: {string.Join(", ", response.Headers.AcceptRanges)}; content-range: {response.Content.Headers.ContentRange?.ToString() ?? "-"}; content-length: {response.Content.Headers.ContentLength?.ToString(CultureInfo.InvariantCulture) ?? "-"}\n"
            : string.Empty;
        Append($"{method} {url}{(range is null ? string.Empty : " (" + range + ")")} -> {(int)response.StatusCode} {response.StatusCode} [{type}]\n{headers}{Pretty(text)}\n");
        return text;
    }

    /// <summary>
    /// Adds a line of the test's own to the recording.
    /// </summary>
    /// <param name="line">The line.</param>
    public void Note(string line) => Append(line + "\n");

    /// <summary>
    /// Compares the recording with the stored one, or stores it.
    /// </summary>
    /// <param name="suite">The suite folder.</param>
    /// <param name="caseId">The case id.</param>
    public void Verify(string suite, string caseId)
        => RecordedOutput.Verify(suite, caseId, _text.ToString().TrimEnd());

    private void Append(string text)
    {
        text = _factory.Mask(text);
        if (_factory.AccessToken.Length > 0)
        {
            text = text.Replace(_factory.AccessToken, "<token>", StringComparison.Ordinal);
        }

        text = HostFolderPattern().Replace(text, "acceptance-host");
        text = TracePattern().Replace(text, "\"traceId\": \"<trace>\"");
        text = TimePattern().Replace(text, "<time>");
        text = IdPattern().Replace(text, m => _ids.TryGetValue(m.Value, out var n)
            ? n
            : _ids[m.Value] = "<id" + (_ids.Count + 1).ToString(CultureInfo.InvariantCulture) + ">");
        _text.Append(text);
    }

    private static void Mask(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var name in _volatile.Where(o.ContainsKey))
                {
                    o[name] = "<masked>";
                }

                foreach (var child in o.Select(p => p.Value).ToList())
                {
                    Mask(child);
                }

                break;
            case JsonArray a:
                foreach (var child in a)
                {
                    Mask(child);
                }

                break;
        }
    }

    private static string Pretty(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "(empty)";
        }

        try
        {
            var node = JsonNode.Parse(body);
            Mask(node);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                node?.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return body.Length > 4000 ? body[..4000] + "..." : body;
        }
    }
}
