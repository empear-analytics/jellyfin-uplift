using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// XMLTV guides from different sources, one at a time: a guide downloaded as it is and gzipped, a
/// download named .gz that is not gzipped, an empty download, a download that is not found (refreshed a
/// second time soon after), and a local guide read in a preferred language. After each guide
/// refresh the programmes of a channel are listed, with the downloads the server made.
/// </summary>
public sealed class XmlTvSourceAcceptanceTests : IClassFixture<SeriesTimerAcceptanceTests.SeriesTunerFactory>
{
    private const string Suite = "XmlTvSources";

    private readonly SeriesTimerAcceptanceTests.SeriesTunerFactory _factory;

    public XmlTvSourceAcceptanceTests(SeriesTimerAcceptanceTests.SeriesTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task XmlTvSources_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "xmltvsources-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(folder);

        // The guide starts at the next whole hour, at least an hour from now.
        var baseTime = DateTime.UtcNow.Date.AddHours(DateTime.UtcNow.Hour + 2);
        var plain = Encoding.UTF8.GetBytes(XmlTv(baseTime, "Plain"));
        var zipped = new MemoryStream();
        using (var gzip = new GZipStream(zipped, CompressionLevel.Fastest, leaveOpen: true))
        {
            var bytes = Encoding.UTF8.GetBytes(XmlTv(baseTime, "Zipped"));
            await gzip.WriteAsync(bytes, token);
        }

        UpstreamStub.Files["xmltvsources-plain.xml"] = (plain, "application/xml");
        UpstreamStub.Files["xmltvsources-zipped.xml.gz"] = (zipped.ToArray(), "application/gzip");
        UpstreamStub.Files["xmltvsources-fake.xml.gz"] = (Encoding.UTF8.GetBytes(XmlTv(baseTime, "Fake")), "application/gzip");
        UpstreamStub.Files["xmltvsources-empty.xml"] = (Array.Empty<byte>(), "application/xml");
        var local = Path.Combine(folder, "local.xml");
        await File.WriteAllTextAsync(local, XmlTv(baseTime, "Local"), token);

        async Task UseAsync(string title, string path, string? language = null, bool validate = false, int refreshes = 1)
        {
            recorder.Note("-- " + title);
            var provider = JsonNode.Parse(LiveTvGuide.ListingsProviderJson(path))!.AsObject();
            if (language is not null)
            {
                provider["PreferredLanguage"] = language;
            }

            string? id = null;
            using (var response = await client.PostAsync(new Uri($"/LiveTv/ListingProviders?validateListings={(validate ? "true" : "false")}", UriKind.Relative), new StringContent(provider.ToJsonString(), Encoding.UTF8, "application/json"), token))
            {
                var body = await response.Content.ReadAsStringAsync(token);
                recorder.Note($"provider saved{(validate ? " with validation" : string.Empty)}: {(int)response.StatusCode}");
                if (response.IsSuccessStatusCode)
                {
                    id = JsonNode.Parse(body)!["Id"]!.GetValue<string>();
                }
            }

            if (id is null)
            {
                id = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/livetv", token))!["ListingProviders"]!.AsArray()
                    .Select(p => p!["Id"]!.GetValue<string>()).LastOrDefault();
            }

            for (var refresh = 1; refresh <= refreshes; refresh++)
            {
                _factory.Upstream.Requests.Clear();
                await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
                var downloads = _factory.Upstream.Requests.Where(r => r.Contains("xmltvsources-", StringComparison.Ordinal)).ToList();
                var programs = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&fields=Overview", token))!["Items"]!.AsArray();
                var names = programs.Select(p => $"{p!["Name"]}{(p["Overview"] is null ? string.Empty : $" ({p["Overview"]})")}").Order(StringComparer.Ordinal);
                recorder.Note($"refresh {refresh}: downloads {(downloads.Count == 0 ? "none" : string.Join(", ", downloads))}; programmes {string.Join(", ", names)}");
            }

            if (id is not null)
            {
                using var response = await client.DeleteAsync(new Uri($"/LiveTv/ListingProviders?id={id}", UriKind.Relative), token);
                recorder.Note($"provider removed: {(int)response.StatusCode}");
            }
        }

        await UseAsync("a guide downloaded as it is", UpstreamStub.FilesUrl + "xmltvsources-plain.xml");
        await UseAsync("a gzipped guide", UpstreamStub.FilesUrl + "xmltvsources-zipped.xml.gz");
        await UseAsync("a guide named .gz that is not gzipped", UpstreamStub.FilesUrl + "xmltvsources-fake.xml.gz");
        await UseAsync("an empty guide", UpstreamStub.FilesUrl + "xmltvsources-empty.xml");
        await UseAsync("a guide that is not found, refreshed twice", UpstreamStub.FilesUrl + "xmltvsources-missing.xml", refreshes: 2);
        await UseAsync("a guide that is not found, validated", UpstreamStub.FilesUrl + "xmltvsources-missing-too.xml", validate: true);
        await UseAsync("a local guide in German", local, language: "de");
        await UseAsync("a local guide in a language it lacks", local, language: "fr");

        recorder.Verify(Suite, "flow-xmltv-sources");
    }

    private static string XmlTv(DateTime baseTime, string label)
    {
        string Time(double hours) => baseTime.AddHours(hours).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";
        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        xml.Append("  <channel id=\"st.sd\"><display-name lang=\"en\">Series SD</display-name></channel>\n");
        xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(3)}\" stop=\"{Time(4)}\" channel=\"st.sd\"><title lang=\"en\">{label} Morning</title><title lang=\"de\">{label} Morgen</title><desc lang=\"en\">English text</desc><desc lang=\"de\">Deutscher Text</desc></programme>\n");
        xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(5)}\" stop=\"{Time(6)}\" channel=\"st.sd\"><title lang=\"de\">{label} Nur Deutsch</title></programme>\n");
        return xml.Append("</tv>\n").ToString();
    }
}
