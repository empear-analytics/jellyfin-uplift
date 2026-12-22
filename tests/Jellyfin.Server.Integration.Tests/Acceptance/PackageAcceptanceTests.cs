using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for plugin repositories and packages: setting the repositories, listing
/// their packages merged across repositories, and installing packages, good and bad (a wrong
/// checksum, not a zip, a missing download, a name that leaves the plugin folder).
/// </summary>
/// <remarks>
/// A class of its own, as installing changes the plugin folder. The repositories and packages are
/// served by the stub upstream server (<see cref="UpstreamStub.Files"/>), so nothing goes to the
/// network; the repositories are set before anything asks for packages. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class PackageAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Packages";

    private const string Acme = "a1a1a1a1-0000-4000-8000-000000000001";
    private const string Broken = "b2b2b2b2-0000-4000-8000-000000000002";
    private const string NotZip = "c3c3c3c3-0000-4000-8000-000000000003";
    private const string MissingFile = "d4d4d4d4-0000-4000-8000-000000000004";
    private const string Escape = "e5e5e5e5-0000-4000-8000-000000000005";

    private readonly AcceptanceApplicationFactory _factory;

    public PackageAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RepositoriesAndPackages_MatchRecording()
    {
        RegisterFiles();
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var plugins = Path.Combine(_factory.Root, "plugins");
        string Url(string name) => UpstreamStub.FilesUrl + name;

        await recorder.SendAsync(HttpMethod.Post, "/Repositories", JsonSerializer.Serialize(new[]
        {
            new { Name = "Acceptance", Url = Url("repo/manifest.json"), Enabled = true },
            new { Name = "Second", Url = Url("repo/second.json"), Enabled = true },
            new { Name = "Missing", Url = Url("repo/missing.json"), Enabled = true },
            new { Name = "Broken", Url = Url("repo/broken.json"), Enabled = true },
            new { Name = "Off", Url = Url("repo/off.json"), Enabled = false }
        }));
        await recorder.SendAsync(HttpMethod.Get, "/Repositories");
        _factory.Upstream.Requests.Clear();
        await recorder.SendAsync(HttpMethod.Get, "/Packages", unordered: true);
        await recorder.SendAsync(HttpMethod.Get, "/Packages/Acme");
        await recorder.SendAsync(HttpMethod.Get, $"/Packages/Acme?assemblyGuid={Acme}");
        await recorder.SendAsync(HttpMethod.Get, $"/Packages/Acme?assemblyGuid={Broken}");
        await recorder.SendAsync(HttpMethod.Get, "/Packages/NoSuch");
        NoteUpstream(recorder);

        recorder.Note("-- install");
        await recorder.SendAsync(HttpMethod.Post, $"/Packages/Installed/Acme?assemblyGuid={Acme}&version=1.0.0.0&repositoryUrl={Uri.EscapeDataString(Url("repo/manifest.json"))}");
        NoteUpstream(recorder);
        NotePlugins(recorder, plugins);
        await recorder.SendAsync(HttpMethod.Post, $"/Packages/Installed/Acme?assemblyGuid={Acme}");
        NoteUpstream(recorder);
        NotePlugins(recorder, plugins);
        await recorder.SendAsync(HttpMethod.Post, $"/Packages/Installed/Acme?assemblyGuid={Acme}&version=9.9.9.9");
        foreach (var (name, guid) in new[] { ("Bad Sum", Broken), ("Not Zip", NotZip), ("Missing File", MissingFile), ("..%2FEscape", Escape) })
        {
            await recorder.SendAsync(HttpMethod.Post, $"/Packages/Installed/{name.Replace(" ", "%20", StringComparison.Ordinal)}?assemblyGuid={guid}");
            NoteUpstream(recorder);
        }

        NotePlugins(recorder, plugins);
        await recorder.SendAsync(HttpMethod.Delete, $"/Packages/Installing/{Guid.Empty}");
        await recorder.SendAsync(HttpMethod.Delete, "/Packages/Installing/0badc0de000040008000000000000001");
        await recorder.SendAsync(HttpMethod.Get, "/Plugins", unordered: true);

        recorder.Verify(Suite, "flow-repositories-and-packages");
    }

    private static void RegisterFiles()
    {
        var good = Zip("Acme.dll");
        var newer = Zip("Acme.dll", "Acme.Extra.dll");
        UpstreamStub.Files["pkg/acme-1.0.zip"] = (good, "application/zip");
        UpstreamStub.Files["pkg/acme-1.1.zip"] = (newer, "application/zip");
        UpstreamStub.Files["pkg/bad-sum.zip"] = (good, "application/zip");
        UpstreamStub.Files["pkg/not-zip.tar.gz"] = (good, "application/gzip");
        UpstreamStub.Files["pkg/escape.zip"] = (good, "application/zip");
        UpstreamStub.Files["repo/broken.json"] = (Encoding.UTF8.GetBytes("{ this is not json"), "application/json");
        UpstreamStub.Files["repo/off.json"] = (Encoding.UTF8.GetBytes("[]"), "application/json");

        static object Version(string version, string file, byte[] body, string targetAbi = "10.9.0.0", string? checksum = null) => new
        {
            version,
            changelog = $"Version {version}.",
            targetAbi,
            sourceUrl = UpstreamStub.FilesUrl + file,
#pragma warning disable CA5351 // The package manager checks each download against its MD5 checksum
            checksum = checksum ?? Convert.ToHexString(MD5.HashData(body)).ToLowerInvariant(),
#pragma warning restore CA5351
            timestamp = "2020-01-01T00:00:00Z"
        };

        static object Package(string guid, string name, params object[] versions) => new
        {
            guid,
            name,
            description = $"The {name} package.",
            overview = "A package that is not one.",
            owner = "acceptance",
            category = "General",
            imageUrl = UpstreamStub.FilesUrl + "pkg/image.png",
            versions
        };

        var manifest = new[]
        {
            Package(Acme, "Acme", Version("1.0.0.0", "pkg/acme-1.0.zip", good), Version("3.0.0.0", "pkg/acme-1.1.zip", newer, targetAbi: "99.0.0.0")),
            Package(Broken, "Bad Sum", Version("1.0.0.0", "pkg/bad-sum.zip", good, checksum: "0000")),
            Package(NotZip, "Not Zip", Version("1.0.0.0", "pkg/not-zip.tar.gz", good)),
            Package(MissingFile, "Missing File", Version("1.0.0.0", "pkg/nowhere.zip", good)),
            Package(Escape, "../Escape", Version("1.0.0.0", "pkg/escape.zip", good))
        };
        var second = new[] { Package(Acme, "Acme", Version("1.1.0.0", "pkg/acme-1.1.zip", newer)) };
        UpstreamStub.Files["repo/manifest.json"] = (JsonSerializer.SerializeToUtf8Bytes(manifest), "application/json");
        UpstreamStub.Files["repo/second.json"] = (JsonSerializer.SerializeToUtf8Bytes(second), "application/json");
    }

    private static byte[] Zip(params string[] names)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            foreach (var name in names)
            {
                var entry = zip.CreateEntry(name);
                entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var writer = new StreamWriter(entry.Open());
                writer.Write("not really an assembly");
            }
        }

        return memory.ToArray();
    }

    private void NoteUpstream(HttpRecorder recorder)
    {
        var requests = _factory.Upstream.Requests.Where(r => r.StartsWith("GET files/", StringComparison.Ordinal)).ToList();
        _factory.Upstream.Requests.Clear();
        recorder.Note("-- fetched: " + (requests.Count == 0 ? "nothing" : string.Join(", ", requests.Distinct().Order(StringComparer.Ordinal))));
    }

    private static void NotePlugins(HttpRecorder recorder, string plugins)
    {
        var folders = Directory.Exists(plugins)
            ? Directory.EnumerateDirectories(plugins)
                .Where(d => Path.GetFileName(d) != "configurations")
                .Select(d => Path.GetFileName(d) + " [" + string.Join(", ", Directory.EnumerateFiles(d).Select(Path.GetFileName).Order(StringComparer.Ordinal)) + "]")
                .Order(StringComparer.Ordinal)
            : Enumerable.Empty<string>();
        recorder.Note("-- plugin folder: " + string.Join("; ", folders));
    }
}
