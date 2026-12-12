using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The package catalog built from several plugin repositories served by the upstream stub: three
/// repositories that each list some versions of the same package (merged into one ordered list),
/// a repository whose manifest is JSON null, one whose address is not a URL, one with an
/// unsupported scheme, and a version whose target ABI is not a version. A version is installed,
/// installed again, and then updated by the plugin update task.
/// </summary>
public sealed class PackageCatalogAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PackageCatalog";

    private const string Merged = "f6f6f6f6-0000-4000-8000-000000000006";

    private const string OddAbi = "a7a7a7a7-0000-4000-8000-000000000007";

    private readonly AcceptanceApplicationFactory _factory;

    public PackageCatalogAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PackageCatalog_MatchRecording()
    {
        RegisterFiles();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var plugins = Path.Combine(_factory.Root, "plugins");
        string Url(string name) => UpstreamStub.FilesUrl + "catalog/" + name;

        await recorder.SendAsync(HttpMethod.Post, "/Repositories", JsonSerializer.Serialize(new[]
        {
            new { Name = "Even", Url = Url("even.json"), Enabled = true },
            new { Name = "Odd", Url = Url("odd.json"), Enabled = true },
            new { Name = "Newest", Url = Url("newest.json"), Enabled = true },
            new { Name = "Null", Url = Url("null.json"), Enabled = true },
            new { Name = "Not a URL", Url = "not a url at all", Enabled = true },
            new { Name = "Unsupported scheme", Url = "ftp://upstream.acceptance.test/catalog/even.json", Enabled = true },
        }));

        async Task CatalogAsync(string title, string path)
        {
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), token);
            var body = await response.Content.ReadAsStringAsync(token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{title}: {(int)response.StatusCode}");
                return;
            }

            var node = JsonNode.Parse(body)!;
            var packages = node is JsonArray array ? array : new JsonArray(node.DeepClone());
            recorder.Note($"{title}: {(int)response.StatusCode}");
            foreach (var package in packages.OrderBy(p => p!["name"]!.GetValue<string>(), StringComparer.Ordinal))
            {
                var versions = package!["versions"]!.AsArray().Select(v => $"{v!["version"]} ({v["repositoryName"]}, abi {v["targetAbi"]})");
                recorder.Note($"  {package["name"]}: {string.Join(", ", versions)}");
            }
        }

        _factory.Upstream.Requests.Clear();
        await CatalogAsync("catalog", "/Packages");
        recorder.Note("fetched: " + string.Join(", ", _factory.Upstream.Requests.Where(r => r.StartsWith("GET files/catalog/", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal)));
        await CatalogAsync("the merged package", "/Packages/Merged");

        async Task InstallAsync(string title, string query)
        {
            using var response = await client.PostAsync(new Uri($"/Packages/Installed/Merged?assemblyGuid={Merged}{query}", UriKind.Relative), null, token);
            recorder.Note($"install {title}: {(int)response.StatusCode}");
            var folders = Directory.Exists(plugins)
                ? Directory.EnumerateDirectories(plugins).Select(Path.GetFileName).Where(d => d != "configurations").Order(StringComparer.Ordinal)
                : Enumerable.Empty<string?>();
            recorder.Note("  plugin folders: " + string.Join(", ", folders));
        }

        await InstallAsync("1.1", "&version=1.1.0.0");
        await InstallAsync("1.1 again", "&version=1.1.0.0");
        await InstallAsync("1.3 from the Odd repository", $"&version=1.3.0.0&repositoryUrl={Uri.EscapeDataString(Url("odd.json"))}");

        await _factory.RunTaskAsync<PluginUpdateTask>();
        var installed = JsonNode.Parse(await client.GetStringAsync("/Plugins", token))!.AsArray()
            .Where(p => p!["Id"]!.GetValue<string>().Replace("-", string.Empty, StringComparison.Ordinal) == Merged.Replace("-", string.Empty, StringComparison.Ordinal))
            .Select(p => $"{p!["Name"]} {p["Version"]} {p["Status"]}");
        recorder.Note("after the update task, plugins: " + string.Join(", ", installed.Order(StringComparer.Ordinal)));
        var after = Directory.Exists(plugins)
            ? Directory.EnumerateDirectories(plugins).Select(Path.GetFileName).Where(d => d != "configurations").Order(StringComparer.Ordinal)
            : Enumerable.Empty<string?>();
        recorder.Note("after the update task, plugin folders: " + string.Join(", ", after));

        recorder.Verify(Suite, "flow-package-catalog");
    }

    private static void RegisterFiles()
    {
        static void Serve(string name, byte[] body, string type) => UpstreamStub.Files["catalog/" + name] = (body, type);

        static object Version(string version, string targetAbi = "10.9.0.0")
        {
            var body = Zip($"Merged.{version}.dll");
            Serve($"merged-{version}.zip", body, "application/zip");
            return new
            {
                version,
                changelog = $"Version {version}.",
                targetAbi,
                sourceUrl = UpstreamStub.FilesUrl + $"catalog/merged-{version}.zip",
#pragma warning disable CA5351 // The package manager checks each download against its MD5 checksum
                checksum = Convert.ToHexString(MD5.HashData(body)).ToLowerInvariant(),
#pragma warning restore CA5351
                timestamp = "2020-01-01T00:00:00Z"
            };
        }

        static object Package(string guid, string name, params object[] versions) => new
        {
            guid,
            name,
            description = $"The {name} package.",
            overview = "A package that is not one.",
            owner = "acceptance",
            category = "General",
            versions
        };

        static byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value);

        Serve("even.json", Json(new[] { Package(Merged, "Merged", Version("1.4.0.0"), Version("1.2.0.0"), Version("1.0.0.0")), Package(OddAbi, "Odd Abi", Version("2.0.0.0", targetAbi: "not a version")) }), "application/json");
        Serve("odd.json", Json(new[] { Package(Merged, "Merged", Version("1.5.0.0"), Version("1.3.0.0"), Version("1.1.0.0"), Version("0.9.0.0")) }), "application/json");
        Serve("newest.json", Json(new[] { Package(Merged, "Merged", Version("1.6.0.0"), Version("1.4.0.0")) }), "application/json");
        Serve("null.json", Encoding.UTF8.GetBytes("null"), "application/json");
    }

    private static byte[] Zip(string name)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry(name);
            using var stream = entry.Open();
            stream.Write(Encoding.UTF8.GetBytes("not a real assembly: " + name));
        }

        return memory.ToArray();
    }
}
