using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// A stand-in for a remote media server, so remote streams can be tested without the network.
/// Each file name is a scenario that answers range requests differently; other hosts are passed on.
/// </summary>
public sealed class UpstreamStub : DelegatingHandler
{
    public const string BaseUrl = "http://upstream.acceptance.test/media/";

    /// <summary>
    /// The address of the files a test registers in <see cref="Files"/>, such as a plugin
    /// repository's manifest and its packages.
    /// </summary>
    public const string FilesUrl = "http://upstream.acceptance.test/files/";

    /// <summary>
    /// The address of the Schedules Direct API. Its requests are answered from <see cref="Files"/>,
    /// by "sd/" and the path without the query, whatever the method; they never reach the network.
    /// </summary>
    public const string SchedulesDirectUrl = "https://json.schedulesdirect.org/20141201/";

    private readonly UpstreamLog _log;

    public UpstreamStub(UpstreamLog log)
    {
        _log = log;
    }

    /// <summary>
    /// Gets the scenarios: "plain" ignores ranges, "ranges" honours them and says so, "partial-only"
    /// honours them without saying so, "no-ranges" says it does not, "untyped" sends no content type
    /// or length, and "missing" is not found.
    /// </summary>
    public static IReadOnlyList<string> Scenarios { get; } = ["plain", "ranges", "partial-only", "no-ranges", "untyped", "missing"];

    /// <summary>
    /// Gets the files served under <see cref="FilesUrl"/>, by their names; a name that is not here
    /// is not found.
    /// </summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, (byte[] Body, string ContentType)> Files { get; } = new();

    /// <summary>
    /// Gets the answers that depend on the request's body, by the same names as <see cref="Files"/>;
    /// they come before the files.
    /// </summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, Func<string, (byte[] Body, string ContentType)>> Responders { get; } = new();

    /// <summary>
    /// Gets the Schedules Direct answers that also choose their status, by the same names as
    /// <see cref="Files"/>; they come before <see cref="Responders"/>. A test that adds one removes
    /// it when it ends.
    /// </summary>
    public static System.Collections.Concurrent.ConcurrentDictionary<string, Func<string, (HttpStatusCode Status, byte[] Body, string ContentType)>> Answers { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        if (url.StartsWith(SchedulesDirectUrl, StringComparison.Ordinal))
        {
            return AnswerSchedulesDirectAsync(request, "sd/" + url[SchedulesDirectUrl.Length..].Split('?')[0], cancellationToken);
        }

        if (url.StartsWith(FilesUrl, StringComparison.Ordinal))
        {
            var name = url[FilesUrl.Length..];
            _log.Requests.Enqueue($"GET files/{name}");
            var found = Files.TryGetValue(name, out var file);
            var answer = new HttpResponseMessage(found ? HttpStatusCode.OK : HttpStatusCode.NotFound) { RequestMessage = request };
            answer.Content = new ByteArrayContent(found ? file.Body : Encoding.ASCII.GetBytes("not found"));
            answer.Content.Headers.ContentType = new MediaTypeHeaderValue(found ? file.ContentType : "text/plain");
            return Task.FromResult(answer);
        }

        if (!url.StartsWith(BaseUrl, StringComparison.Ordinal))
        {
            return base.SendAsync(request, cancellationToken);
        }

        var scenario = url[BaseUrl.Length..].Replace(".flac", string.Empty, StringComparison.Ordinal);
        var range = request.Headers.Range;
        _log.Requests.Enqueue($"GET {url[BaseUrl.Length..]} range={range?.ToString() ?? "-"}");

        var body = Encoding.ASCII.GetBytes("fLaC remote content of " + scenario);
        var honoursRange = scenario is "ranges" or "partial-only";
        var response = new HttpResponseMessage(scenario == "missing" ? HttpStatusCode.NotFound : HttpStatusCode.OK) { RequestMessage = request };
        if (honoursRange && range?.Ranges.FirstOrDefault() is { } wanted)
        {
            var from = (int)(wanted.From ?? 0);
            var to = (int)Math.Min(wanted.To ?? (body.Length - 1), body.Length - 1);
            response.StatusCode = HttpStatusCode.PartialContent;
            response.Content = new ByteArrayContent(body[from..(to + 1)]);
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, body.Length);
        }
        else
        {
            response.Content = new ByteArrayContent(scenario == "missing" ? Encoding.ASCII.GetBytes("not found") : body);
        }

        switch (scenario)
        {
            case "ranges":
                response.Headers.AcceptRanges.Add("bytes");
                break;
            case "no-ranges":
                response.Headers.AcceptRanges.Add("none");
                break;
            case "untyped":
                response.Content.Headers.ContentLength = null;
                break;
        }

        if (scenario != "untyped")
        {
            response.Content.Headers.ContentType = new MediaTypeHeaderValue(scenario == "missing" ? "text/plain" : "audio/flac");
        }

        return Task.FromResult(response);
    }

    private async Task<HttpResponseMessage> AnswerSchedulesDirectAsync(HttpRequestMessage request, string name, CancellationToken cancellationToken)
    {
        _log.Requests.Enqueue($"{request.Method} {name}");
        (byte[] Body, string ContentType) file = default;
        var known = false;
        if (Answers.TryGetValue(name, out var answer))
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var (status, answerBody, contentType) = answer(body);
            var answered = new HttpResponseMessage(status) { RequestMessage = request };
            answered.Content = new ByteArrayContent(answerBody);
            answered.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            return answered;
        }

        if (Responders.TryGetValue(name, out var responder))
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            file = responder(body);
            known = true;
        }
        else
        {
            known = Files.TryGetValue(name, out file);
        }

        var reply = new HttpResponseMessage(known ? HttpStatusCode.OK : HttpStatusCode.NotFound) { RequestMessage = request };
        reply.Content = new ByteArrayContent(known ? file.Body : Encoding.ASCII.GetBytes("not found"));
        reply.Content.Headers.ContentType = new MediaTypeHeaderValue(known ? file.ContentType : "text/plain");
        return reply;
    }
}
