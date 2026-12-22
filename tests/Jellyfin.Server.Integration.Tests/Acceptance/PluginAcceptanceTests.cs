using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the plugins a server finds in its plugin folder at startup: what it makes
/// of their manifests (a newer version, an ABI from the future, a disabled one, a deleted one,
/// none at all, a broken one, an assembly outside the folder), and enabling, disabling and
/// uninstalling them over HTTP.
/// </summary>
/// <remarks>
/// A class of its own, as the plugin folder is read at startup: the folders are written before
/// the server starts. Their assemblies are not real assemblies, so loading them fails. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class PluginAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Plugins";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private const string Junk = "11111111-1111-4111-8111-111111111111";
    private const string Old = "22222222-2222-4222-8222-222222222222";
    private const string Future = "33333333-3333-4333-8333-333333333333";
    private const string Disabled = "44444444-4444-4444-8444-444444444444";
    private const string Deleted = "55555555-5555-4555-8555-555555555555";
    private const string Escaping = "66666666-6666-4666-8666-666666666666";

    private static readonly System.Collections.Generic.HashSet<AcceptanceApplicationFactory> _written = [];

    private readonly AcceptanceApplicationFactory _factory;

    public PluginAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
        lock (_written)
        {
            if (_written.Add(factory))
            {
                WritePlugins(Path.Combine(factory.Root, "plugins"));
            }
        }
    }

    [Fact]
    public async Task A_PluginsFoundAtStartup_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var plugins = Path.Combine(_factory.Root, "plugins");

        recorder.Note("-- folders left in the plugin folder: " + Folders(plugins));
        await recorder.SendAsync(HttpMethod.Get, "/Plugins", unordered: true);
        await recorder.SendAsync(HttpMethod.Get, $"/Plugins/{Junk}/1.0.0.0/Image");
        await recorder.SendAsync(HttpMethod.Get, $"/Plugins/{Old}/2.0.0.0/Image");
        await recorder.SendAsync(HttpMethod.Get, $"/Plugins/{Junk}/9.9.9.9/Image");
        await recorder.SendAsync(HttpMethod.Post, $"/Plugins/{Junk}/Manifest");
        await recorder.SendAsync(HttpMethod.Get, $"/Plugins/{Junk}/Configuration");
        await recorder.SendAsync(HttpMethod.Post, $"/Plugins/{Junk}/Configuration", "{}");

        recorder.Verify(Suite, "flow-found-at-startup");
    }

    [Fact]
    public async Task B_PluginStates_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var plugins = Path.Combine(_factory.Root, "plugins");

        recorder.Note("-- enable and disable");
        await recorder.SendAsync(HttpMethod.Post, $"/Plugins/{Disabled}/1.0.0.0/Enable");
        await recorder.SendAsync(HttpMethod.Post, $"/Plugins/{Junk}/1.0.0.0/Disable");
        await recorder.SendAsync(HttpMethod.Post, $"/Plugins/{Junk}/1.0.0.0/Enable");
        await recorder.SendAsync(HttpMethod.Post, $"/Plugins/{Future}/1.0.0.0/Disable");
        await recorder.SendAsync(HttpMethod.Post, $"/Plugins/{Junk}/9.9.9.9/Enable");
        await recorder.SendAsync(HttpMethod.Post, $"/Plugins/{Junk}/9.9.9.9/Disable");
        await recorder.SendAsync(HttpMethod.Get, "/Plugins", unordered: true);
        recorder.Note("-- meta.json of the disabled plugin, as saved: " + Meta(plugins, "Disabled Plugin_1.0.0.0"));

        recorder.Note("-- uninstall");
        await recorder.SendAsync(HttpMethod.Delete, $"/Plugins/{Escaping}/1.0.0.0");
        await recorder.SendAsync(HttpMethod.Delete, $"/Plugins/{Future}");
        await recorder.SendAsync(HttpMethod.Delete, $"/Plugins/{Junk}/9.9.9.9");
        await recorder.SendAsync(HttpMethod.Delete, $"/Plugins/{Deleted}/1.0.0.0");
        await recorder.SendAsync(HttpMethod.Get, "/Plugins", unordered: true);
        recorder.Note("-- folders left in the plugin folder: " + Folders(plugins));

        recorder.Verify(Suite, "flow-plugin-states");
    }

    private static string Folders(string plugins)
        => string.Join(", ", Directory.EnumerateDirectories(plugins).Select(Path.GetFileName).Order(StringComparer.Ordinal));

    private static string Meta(string plugins, string folder)
    {
        var path = Path.Combine(plugins, folder, "meta.json");
        if (!File.Exists(path))
        {
            return "(none)";
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return $"status {document.RootElement.GetProperty("status")}";
    }

    private static void WritePlugins(string plugins)
    {
        void Plugin(string folder, string? meta, params string[] dlls)
        {
            var path = Path.Combine(plugins, folder);
            Directory.CreateDirectory(path);
            if (meta is not null)
            {
                File.WriteAllText(Path.Combine(path, "meta.json"), meta);
            }

            foreach (var dll in dlls)
            {
                File.WriteAllText(Path.Combine(path, dll), "not really an assembly");
            }
        }

        static string Meta(string id, string name, string version, string status = "Active", string targetAbi = "10.9.0.0", string? imagePath = null, string[]? assemblies = null)
            => JsonSerializer.Serialize(new
            {
                category = "Acceptance",
                changelog = "First release.",
                description = $"The {name}, for the acceptance tests.",
                guid = id,
                name,
                overview = "A plugin that is not one.",
                owner = "acceptance",
                targetAbi,
                timestamp = "2020-01-01T00:00:00Z",
                version,
                status,
                autoUpdate = false,
                imagePath,
                assemblies = assemblies ?? []
            });

        Plugin("Junk Plugin_1.0.0.0", Meta(Junk, "Junk Plugin", "1.0.0.0", imagePath: "logo.png"), "Junk.dll");
        File.WriteAllBytes(Path.Combine(plugins, "Junk Plugin_1.0.0.0", "logo.png"), Convert.FromBase64String(Png));
        Plugin("Old Plugin_1.0.0.0", Meta(Old, "Old Plugin", "1.0.0.0"), "Old.dll");
        Plugin("Old Plugin_2.0.0.0", Meta(Old, "Old Plugin", "2.0.0.0"), "Old.dll");
        Plugin("Future Plugin_1.0.0.0", Meta(Future, "Future Plugin", "1.0.0.0", targetAbi: "99.0.0.0"), "Future.dll");
        Plugin("Disabled Plugin_1.0.0.0", Meta(Disabled, "Disabled Plugin", "1.0.0.0", status: "Disabled"), "Disabled.dll");
        Plugin("Deleted Plugin_1.0.0.0", Meta(Deleted, "Deleted Plugin", "1.0.0.0", status: "Deleted"), "Deleted.dll");
        Plugin("Escaping Plugin_1.0.0.0", Meta(Escaping, "Escaping Plugin", "1.0.0.0", assemblies: ["../outside.dll"]), "Escaping.dll");
        Plugin("Bare Plugin_3.1.0.0", null, "Bare.dll");
        Plugin("Broken Plugin_1.2.0.0", "{ not json", "Broken.dll");
        Plugin("Empty Plugin_1.0.0.0", Meta(Guid.Empty.ToString(), "Empty Plugin", "1.0.0.0"));
    }
}
