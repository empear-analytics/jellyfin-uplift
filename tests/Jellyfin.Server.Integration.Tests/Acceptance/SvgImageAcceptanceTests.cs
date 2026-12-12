using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for SVG images uploaded to an item: a safe one is measured and rendered; one
/// that declares entities, links to outside resources or imports outside style sheets is refused
/// when the server measures or renders it.
/// </summary>
/// <remarks>
/// A class of its own, on the shared library; each SVG becomes the primary image of the first
/// movie in turn. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class SvgImageAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SvgImages";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private const string Inner = "<svg xmlns='http://www.w3.org/2000/svg' width='4' height='4'><rect width='4' height='4'/></svg>";

    private const string InnerOutside = "<svg xmlns='http://www.w3.org/2000/svg'><image href='http://outside.example.org/x.png'/></svg>";

    private static readonly (string Name, string Svg)[] _svgs =
    [
        ("a safe drawing", """<svg xmlns="http://www.w3.org/2000/svg" width="40" height="20"><rect width="40" height="20" fill="#336699"/><circle cx="10" cy="10" r="5" fill="red"/></svg>"""),
        ("a reference inside the document", """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="20" height="20"><defs><rect id="r" width="20" height="20"/></defs><use xlink:href="#r"/></svg>"""),
        ("an embedded PNG", $"""<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/png;base64,{Png}" width="20" height="20"/></svg>"""),
        ("an embedded SVG", $"""<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/svg+xml;base64,{Convert.ToBase64String(Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><image href='http://outside.example.org/x.png'/></svg>"))}"/></svg>"""),
        ("an entity declaration", """<?xml version="1.0"?><!DOCTYPE svg [<!ENTITY secret SYSTEM "file:///etc/passwd">]><svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><text>&secret;</text></svg>"""),
        ("a link to an outside image", """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="20" height="20"><image xlink:href="http://outside.example.org/x.png" width="20" height="20"/></svg>"""),
        ("a local file", """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="file:///etc/hosts" width="20" height="20"/></svg>"""),
        ("an outside style sheet", """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><style>@import url("http://outside.example.org/x.css"); rect { fill: blue; }</style><rect width="20" height="20"/></svg>"""),
        ("an outside URL in a style attribute", """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><rect width="20" height="20" style="fill: url(http://outside.example.org/p.svg#g)"/></svg>"""),
        ("a fragment URL in a style attribute", """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><defs><linearGradient id="g"/></defs><rect width="20" height="20" style="fill: url(#g)"/></svg>"""),
        ("not XML at all", "this is <not an svg"),
        ("a URL-encoded embedded SVG", $"""<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/svg+xml,{Uri.EscapeDataString(Inner)}"/></svg>"""),
        ("a URL-encoded embedded SVG with an outside link", $"""<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/svg+xml,{Uri.EscapeDataString(InnerOutside)}"/></svg>"""),
        ("a gzipped embedded SVG", $"""<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/svg+xml;base64,{Gzip(Encoding.UTF8.GetBytes(Inner))}"/></svg>"""),
        ("a gzipped embedded SVG with an outside link", $"""<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/svg+xml;base64,{Gzip(Encoding.UTF8.GetBytes(InnerOutside))}"/></svg>"""),
        ("a gzipped embedded SVG over 16 MiB", $"""<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/svg+xml;base64,{Gzip(new byte[17 * 1024 * 1024])}"/></svg>"""),
        ("an embedded SVG that is not gzip after all", $"""<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/svg+xml;base64,{Convert.ToBase64String([0x1F, 0x8B, 0x00, 0x01, 0x02, 0x03, 0x04, 0x05])}"/></svg>"""),
        ("a data URI without a comma", """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/svg+xml;base64"/></svg>"""),
        ("a data URI that is not base64", """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><image href="data:image/svg+xml;base64,!!not*base64!!"/></svg>"""),
        ("embedded SVGs nested five deep", Nest(5)),
        ("embedded SVGs nested three deep", Nest(3)),
        ("a bare outside @import", """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><style>@import "http://outside.example.org/x.css"; rect { fill: blue; }</style><rect width="20" height="20"/></svg>"""),
        ("a bare @import of an embedded style sheet", """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20"><style>@import 'data:text/css,rect{fill:red}'; @import nothing</style><rect width="20" height="20"/></svg>""")
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public SvgImageAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SvgUploads_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client) { MaskEtags = true };
        var movie = library.Movies[0].Id.ToString("N");

        foreach (var (name, svg) in _svgs)
        {
            recorder.Note($"-- {name}");
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/Images/Primary", Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)), "image/svg+xml");
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images");
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images/Primary?format=Png&maxWidth=10");
            await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images/Primary");
            await recorder.SendAsync(HttpMethod.Delete, $"/Items/{movie}/Images/Primary");
        }

        recorder.Verify(Suite, "flow-svg-uploads");
    }

    private static string Gzip(byte[] content)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
        {
            gzip.Write(content);
        }

        return Convert.ToBase64String(output.ToArray());
    }

    private static string Nest(int depth)
    {
        var svg = Inner;
        for (var i = 0; i < depth; i++)
        {
            svg = $"<svg xmlns='http://www.w3.org/2000/svg' width='4' height='4'><image href='data:image/svg+xml;base64,{Convert.ToBase64String(Encoding.UTF8.GetBytes(svg))}'/></svg>";
        }

        return svg;
    }
}
