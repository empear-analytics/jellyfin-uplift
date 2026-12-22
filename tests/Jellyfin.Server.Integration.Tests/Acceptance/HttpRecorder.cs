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
    // Properties that differ between runs: ExternalUrls, which a background metadata refresh fills
    // in while a test runs (the first request for an artist, genre or studio creates the item and
    // queues a refresh), and the random secret and code of a Quick Connect request.
    // The addresses of this machine's own network interfaces, loopback aside, longest first: the
    // server may name one as its address, and they are private and differ between machines.
    private static readonly string[] _hostAddresses = [.. System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
        .SelectMany(i => i.GetIPProperties().UnicastAddresses)
        .Select(a => a.Address)
        .Where(a => !System.Net.IPAddress.IsLoopback(a))
        .SelectMany(a => new[] { a.ToString(), a.ToString().Split('%')[0] })
        .Distinct()
        .OrderByDescending(a => a.Length)];

    private static readonly string[] _volatile = ["ExternalUrls", "Secret", "Code", "ProgramEtag"];

    // Properties that are dictionaries, whose keys the server lists in no fixed order; the
    // recording sorts them.
    private static readonly string[] _dictionaries = ["ImageTags", "ImageBlurHashes"];

    private readonly AcceptanceApplicationFactory _factory;
    private readonly Dictionary<string, string> _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _text = new();
    private HttpClient _client;

    public HttpRecorder(AcceptanceApplicationFactory factory, HttpClient client)
    {
        _factory = factory;
        _client = client;
    }

    /// <summary>
    /// Gets or sets a value indicating whether item Etags are masked rather than numbered like ids.
    /// An Etag hashes the time an item was last saved, so two items saved in the same tick share
    /// one, and that shifts the numbering of every id after it. Media sources spell it ETag.
    /// An image's ImageTag hashes its path and time the same way, so it is masked too.
    /// </summary>
    public bool MaskEtags { get; set; }

    [GeneratedRegex(@"""(Etag|ETag|ImageTag)"":\s*""[0-9a-fA-F]{32}""")]
    private static partial Regex EtagPattern();

    // GUIDs in both forms, and the ids of M3U tuner channels, which hash the tuner's random id.
    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}(?=\d*\b)|\b[0-9a-fA-F]{32}\b|m3u_[0-9a-f]{16,}")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"acceptance-host-[A-Za-z0-9]+")]
    private static partial Regex HostFolderPattern();

    [GeneratedRegex(@"""traceId"":\s*""[^""]*""")]
    private static partial Regex TracePattern();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})?")]
    private static partial Regex TimePattern();

    // Backup archives are named after the time they were made.
    [GeneratedRegex(@"jellyfin-backup-\d{14}")]
    private static partial Regex BackupNamePattern();

    // An item's metadata folder sits in a folder named after the first two digits of its id,
    // which is masked; the id depends on the host folder, which is not the same between runs.
    [GeneratedRegex(@"(metadata[/\\]+library[/\\]+)[0-9a-fA-F]{2}([/\\]+<id\d+>)")]
    private static partial Regex MetadataFolderPattern();

    /// <summary>
    /// Sends a request and appends the outcome to the recording.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="url">The URL; it appears in the recording with its ids numbered.</param>
    /// <param name="body">The request body, if any.</param>
    /// <param name="contentType">The content type of the body.</param>
    /// <param name="range">The Range header, if any.</param>
    /// <param name="unordered">Whether the server returns the items in a random order, such as an
    /// instant mix or suggestions do; the recording then lists them by name, type, path and id.</param>
    /// <returns>The response body as sent.</returns>
    public async Task<string> SendAsync(HttpMethod method, string url, string? body = null, string contentType = "application/json", string? range = null, bool unordered = false)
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
        Append($"{method} {url}{(range is null ? string.Empty : " (" + range + ")")} -> {(int)response.StatusCode} {response.StatusCode} [{type}]\n{headers}{Pretty(text, unordered)}\n");
        return text;
    }

    /// <summary>
    /// Sends the following requests with another client, such as one without a token or with a
    /// user's, and notes the switch in the recording.
    /// </summary>
    /// <param name="client">The client.</param>
    /// <param name="who">Who the client is, for the recording.</param>
    public void SwitchTo(HttpClient client, string who)
    {
        _client = client;
        Note("-- as " + who);
    }

    /// <summary>
    /// Adds a line of the test's own to the recording.
    /// </summary>
    /// <param name="line">The line.</param>
    public void Note(string line) => Append(line + "\n");

    /// <summary>
    /// Adds the messages a session received to the recording, each as its type and its JSON.
    /// </summary>
    /// <param name="log">The session's messages.</param>
    public void NoteMessages(SessionMessageLog log)
    {
        foreach (var message in log.Drain())
        {
            var space = message.IndexOf(' ', StringComparison.Ordinal);
            Append($"  => {log.Name}: {message[..space]}\n{Pretty(message[(space + 1)..])}\n");
        }
    }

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

        foreach (var address in _hostAddresses)
        {
            text = text.Replace(address, "<host-address>", StringComparison.OrdinalIgnoreCase);
        }

        text = HostFolderPattern().Replace(text, "acceptance-host");
        text = TracePattern().Replace(text, "\"traceId\": \"<trace>\"");
        text = TimePattern().Replace(text, "<time>");
        text = BackupNamePattern().Replace(text, "jellyfin-backup-<time>");
        if (MaskEtags)
        {
            text = EtagPattern().Replace(text, "\"$1\": \"<etag>\"");
        }

        text = IdPattern().Replace(text, m => _ids.TryGetValue(m.Value, out var n)
            ? n
            : _ids[m.Value] = "<id" + (_ids.Count + 1).ToString(CultureInfo.InvariantCulture) + ">");
        text = MetadataFolderPattern().Replace(text, "$1<xx>$2");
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

                foreach (var name in _dictionaries.Where(n => o[n] is JsonObject))
                {
                    o[name] = Sorted(o[name]!.AsObject());
                }

                // The blur hashes of each image type are keyed by image tags, which hash the image's
                // path, and the path has the random name of the test's folder; the recording lists
                // the hashes alone, sorted.
                if (o["ImageBlurHashes"] is JsonObject hashes)
                {
                    foreach (var (type, tags) in hashes.ToList())
                    {
                        if (tags is JsonObject byTag)
                        {
                            hashes[type] = new JsonArray([.. byTag.Select(p => p.Value?.ToString() ?? string.Empty).Order(StringComparer.Ordinal).Select(h => JsonValue.Create(h))]);
                        }
                    }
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

    private static JsonObject Sorted(JsonObject dictionary)
    {
        var sorted = new JsonObject();
        foreach (var (key, value) in dictionary.OrderBy(p => p.Key, StringComparer.Ordinal).ToList())
        {
            sorted[key] = value is JsonObject inner ? Sorted(inner) : value?.DeepClone();
        }

        return sorted;
    }

    private static string Pretty(string body, bool unordered = false)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "(empty)";
        }

        try
        {
            var node = JsonNode.Parse(body);
            Mask(node);
            if (unordered && (node as JsonArray ?? node?["Items"] as JsonArray) is { } items)
            {
                var sorted = items.Select(i => i!.DeepClone())
                    .OrderBy(i => i["Name"]?.ToString(), StringComparer.Ordinal)
                    .ThenBy(i => i["Type"]?.ToString(), StringComparer.Ordinal)
                    .ThenBy(i => i["Path"]?.ToString(), StringComparer.Ordinal)
                    .ThenBy(i => i["SeriesName"]?.ToString(), StringComparer.Ordinal)
                    .ThenBy(i => i["Id"]?.ToString(), StringComparer.Ordinal)
                    .ToList();
                items.Clear();
                foreach (var item in sorted)
                {
                    items.Add(item);
                }
            }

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
