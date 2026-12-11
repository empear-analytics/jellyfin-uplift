using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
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
    public async Task<string> SendAsync(HttpMethod method, string url, string? json = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "-";
        Append($"{method} {url} -> {(int)response.StatusCode} {response.StatusCode} [{contentType}]\n{Pretty(body)}\n");
        return body;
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

        text = TracePattern().Replace(text, "\"traceId\": \"<trace>\"");
        text = TimePattern().Replace(text, "<time>");
        text = IdPattern().Replace(text, m => _ids.TryGetValue(m.Value, out var n)
            ? n
            : _ids[m.Value] = "<id" + (_ids.Count + 1).ToString(CultureInfo.InvariantCulture) + ">");
        _text.Append(text);
    }

    private static string Pretty(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "(empty)";
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                document.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return body.Length > 4000 ? body[..4000] + "..." : body;
        }
    }
}
