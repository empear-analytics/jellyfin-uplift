using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Emby.Server.Implementations;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server makes of the plugins in its plugin folder beyond their manifests: real plugin
/// assemblies (one whose manifest is updated from the plugin, one with another version, one with
/// another id, one waiting for a restart, one whose constructor throws, one with a type that cannot
/// load, one shipped twice), older versions of a plugin left beside a newer one, superseded
/// plugins, a target ABI equal to the server's, unreadable versions, assembly lists that point
/// outside the folder or to a missing file; and then how the manifests of installed plugins are
/// reconciled with a plugin repository that lists them.
/// </summary>
/// <remarks>
/// A class of its own, as the plugin folder is read at startup. The plugin assemblies are made
/// with System.Reflection.Emit before the server starts; the other assemblies are not real ones,
/// so loading them fails. For the reconciliation, the manifests on disk are rewritten after the
/// server has started and the repository is served by the upstream stub. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class PluginLifecycleAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PluginLifecycle";

    private static readonly Dictionary<string, string> _ids = new()
    {
        ["Emitted"] = "a1000000-0000-4000-8000-000000000001",
        ["Mismatch"] = "a1000000-0000-4000-8000-000000000002",
        ["Foreign"] = "a1000000-0000-4000-8000-000000000003",
        ["Foreign (assembly)"] = "a1000000-0000-4000-8000-000000000033",
        ["Restart"] = "a1000000-0000-4000-8000-000000000004",
        ["Throwing"] = "a1000000-0000-4000-8000-000000000005",
        ["Hollow"] = "a1000000-0000-4000-8000-000000000006",
        ["Twin"] = "a1000000-0000-4000-8000-000000000007",
        ["Multi"] = "b2000000-0000-4000-8000-000000000001",
        ["Held"] = "b2000000-0000-4000-8000-000000000002",
        ["Lone"] = "b2000000-0000-4000-8000-000000000003",
        ["Shadowed"] = "b2000000-0000-4000-8000-000000000004",
        ["Exact"] = "b2000000-0000-4000-8000-000000000005",
        ["Odd"] = "b2000000-0000-4000-8000-000000000006",
        ["Fenced"] = "b2000000-0000-4000-8000-000000000007",
        ["Listed"] = "b2000000-0000-4000-8000-000000000008",
        ["Kept"] = "c3000000-0000-4000-8000-000000000001",
        ["Filled"] = "c3000000-0000-4000-8000-000000000002",
        ["Misfiled"] = "c3000000-0000-4000-8000-000000000003",
        ["Stale"] = "c3000000-0000-4000-8000-000000000004",
        ["Null"] = "c3000000-0000-4000-8000-000000000005",
        ["Garbled"] = "c3000000-0000-4000-8000-000000000006",
        ["Missing"] = "c3000000-0000-4000-8000-000000000007",
        ["Paused"] = "c3000000-0000-4000-8000-000000000008",
        ["Other"] = "c3000000-0000-4000-8000-000000000099",
    };

    private static readonly string[] _reconciled = ["Kept", "Filled", "Misfiled", "Stale", "Null", "Garbled", "Missing", "Paused"];

    private static readonly string _serverVersion = typeof(ApplicationHost).Assembly.GetName().Version!.ToString();

    private static readonly HashSet<AcceptanceApplicationFactory> _written = [];

    private readonly AcceptanceApplicationFactory _factory;

    public PluginLifecycleAcceptanceTests(AcceptanceApplicationFactory factory)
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

    private enum PluginShape
    {
        Plugin,
        ThrowingPlugin,
        Hollow
    }

    [Fact]
    public async Task PluginLifecycle_MatchesRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var token = TestContext.Current.CancellationToken;
        var plugins = Path.Combine(_factory.Root, "plugins");

        var startup = new HttpRecorder(_factory, client);
        startup.Note("-- folders left in the plugin folder");
        foreach (var folder in Directory.EnumerateDirectories(plugins).Select(Path.GetFileName).Where(f => f != "configurations").Order(StringComparer.Ordinal))
        {
            startup.Note($"{folder}: {Meta(Path.Combine(plugins, folder!))}");
        }

        startup.Note("-- the plugins listed");
        var listed = JsonNode.Parse(await client.GetStringAsync("/Plugins", token))!.AsArray()
            .Where(p => Label(p!["Id"]!.GetValue<string>()) is not null)
            .Select(p => $"{p!["Name"]} {p["Version"]}: {p["Status"]}, id {Label(p["Id"]!.GetValue<string>())}, description \"{p["Description"]}\", can uninstall {p["CanUninstall"]}")
            .Order(StringComparer.Ordinal);
        foreach (var line in listed)
        {
            startup.Note(line);
        }

        startup.Verify(Suite, "flow-startup");

        var reconcile = new HttpRecorder(_factory, client);
        RewriteManifests(plugins);
        RegisterRepository();
        await reconcile.SendAsync(HttpMethod.Post, "/Repositories", JsonSerializer.Serialize(new[]
        {
            new { Name = "Lifecycle", Url = UpstreamStub.FilesUrl + "lifecycle/manifest.json", Enabled = true },
        }));
        using (var response = await client.GetAsync(new Uri("/Packages", UriKind.Relative), token))
        {
            reconcile.Note($"GET /Packages: {(int)response.StatusCode}");
        }

        reconcile.Note("-- the manifests after the catalog was read");
        foreach (var name in _reconciled)
        {
            reconcile.Note($"{name}: {Meta(Path.Combine(plugins, $"{name} Plugin_1.0.0.0"))}");
        }

        reconcile.Verify(Suite, "flow-reconcile");
    }

    private static string? Label(string id)
    {
        var guid = Guid.Parse(id);
        return _ids.FirstOrDefault(kv => Guid.Parse(kv.Value).Equals(guid)).Key;
    }

    private static string Meta(string folder)
    {
        var path = Path.Combine(folder, "meta.json");
        if (!File.Exists(path))
        {
            return "no meta.json";
        }

        var text = File.ReadAllText(path);
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return "meta.json is not JSON: " + text;
        }

        if (node is not JsonObject meta)
        {
            return "meta.json is " + text;
        }

        string Field(string name)
        {
            var value = meta.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
            return value switch
            {
                null => "-",
                JsonArray array => "[" + string.Join(", ", array.Select(a => a?.ToString())) + "]",
                _ when name == "guid" => Label(value.GetValue<string>()) ?? (Guid.Parse(value.GetValue<string>()).Equals(Guid.Empty) ? "empty" : "derived from the name"),
                _ when name == "timestamp" => DateTime.TryParse(value.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var time) ? (time.Year == 1 ? "none" : string.Create(CultureInfo.InvariantCulture, $"year {time.Year} month {time.Month}")) : value.ToString(),
                _ when value.ToString() == _serverVersion => "the server's version",
                _ => value.ToString()
            };
        }

        return string.Join(", ", new[] { "name", "guid", "version", "status", "targetAbi", "description", "category", "changelog", "overview", "owner", "timestamp", "imagePath", "autoUpdate", "assemblies" }
            .Select(f => $"{f} {Field(f)}"));
    }

    private static string Manifest(string id, string name, string version, string status = "Active", string targetAbi = "10.9.0.0", string[]? assemblies = null)
        => JsonSerializer.Serialize(new
        {
            category = "Acceptance",
            changelog = "First release.",
            description = $"The {name}, from its manifest.",
            guid = id,
            name,
            overview = "A plugin for the acceptance tests.",
            owner = "acceptance",
            targetAbi,
            timestamp = "2021-01-01T00:00:00Z",
            version,
            status,
            autoUpdate = false,
            imagePath = string.Empty,
            assemblies = assemblies ?? []
        });

    private static void WritePlugins(string plugins)
    {
        string Folder(string folder, string? manifest)
        {
            var path = Path.Combine(plugins, folder);
            Directory.CreateDirectory(path);
            if (manifest is not null)
            {
                File.WriteAllText(Path.Combine(path, "meta.json"), manifest);
            }

            return path;
        }

        void Junk(string folder, string? manifest, params string[] dlls)
        {
            var path = Folder(folder, manifest);
            foreach (var dll in dlls)
            {
                File.WriteAllText(Path.Combine(path, dll), "not really an assembly");
            }
        }

        // Real plugin assemblies.
        Emit(Folder("Emitted Plugin_1.0.0.0", Manifest(_ids["Emitted"], "Emitted Plugin", "1.0.0.0")), "Acceptance.Emitted", _ids["Emitted"], PluginShape.Plugin);
        Emit(Folder("Mismatch Plugin_2.0.0.0", Manifest(_ids["Mismatch"], "Mismatch Plugin", "2.0.0.0")), "Acceptance.Mismatch", _ids["Mismatch"], PluginShape.Plugin);
        Emit(Folder("Foreign Plugin_2.0.0.0", Manifest(_ids["Foreign"], "Foreign Plugin", "2.0.0.0")), "Acceptance.Foreign", _ids["Foreign (assembly)"], PluginShape.Plugin);
        Emit(Folder("Restart Plugin_1.5.0.0", Manifest(_ids["Restart"], "Restart Plugin", "1.5.0.0", status: "Restart")), "Acceptance.Restart", _ids["Restart"], PluginShape.Plugin);
        Emit(Folder("Throwing Plugin_1.0.0.0", Manifest(_ids["Throwing"], "Throwing Plugin", "1.0.0.0")), "Acceptance.Throwing", _ids["Throwing"], PluginShape.ThrowingPlugin);
        Emit(Folder("Hollow Plugin_1.0.0.0", Manifest(_ids["Hollow"], "Hollow Plugin", "1.0.0.0")), "Acceptance.Hollow", _ids["Hollow"], PluginShape.Hollow);
        var twin = Folder("Twin Plugin_1.0.0.0", Manifest(_ids["Twin"], "Twin Plugin", "1.0.0.0"));
        Emit(twin, "Acceptance.Twin", _ids["Twin"], PluginShape.Plugin);
        File.Copy(Path.Combine(twin, "Acceptance.Twin.dll"), Path.Combine(twin, "Acceptance.Twin.Copy.dll"));

        // Versions and states found in the folder.
        Junk("Multi Plugin_2.0.0.0", Manifest(_ids["Multi"], "Multi Plugin", "2.0.0.0"), "Multi.dll");
        Junk("Multi Plugin_9.0.0.0", Manifest(_ids["Multi"], "Multi Plugin", "9.0.0.0"), "Multi.dll");
        Junk("Multi Plugin_10.0.0.0", Manifest(_ids["Multi"], "Multi Plugin", "10.0.0.0"), "Multi.dll");
        Junk("Held Plugin_1.0.0.0", Manifest(_ids["Held"], "Held Plugin", "1.0.0.0"), "Held.dll");
        Junk("Held Plugin_2.0.0.0", Manifest(_ids["Held"], "Held Plugin", "2.0.0.0", status: "Disabled"), "Held.dll");
        Junk("Lone Plugin_1.0.0.0", Manifest(_ids["Lone"], "Lone Plugin", "1.0.0.0", status: "Superseded"), "Lone.dll");
        Junk("Shadowed Plugin_1.0.0.0", Manifest(_ids["Shadowed"], "Shadowed Plugin", "1.0.0.0", status: "Superseded"), "Shadowed.dll");
        Junk("Shadowed Plugin_2.0.0.0", Manifest(_ids["Shadowed"], "Shadowed Plugin", "2.0.0.0", status: "Disabled"), "Shadowed.dll");
        Junk("Exact Plugin_1.0.0.0", Manifest(_ids["Exact"], "Exact Plugin", "1.0.0.0", targetAbi: _serverVersion), "Exact.dll");
        Junk("Odd Plugin_1.0.0.0", Manifest(_ids["Odd"], "Odd Plugin", "not a version", targetAbi: "not a version either"), "Odd.dll");
        Junk("Fenced Plugin_0.9.0.0", Manifest(_ids["Fenced"], "Fenced Plugin", "0.9.0.0"), "Fenced.dll");
        Junk("Fenced Plugin_1.0.0.0", Manifest(_ids["Fenced"], "Fenced Plugin", "1.0.0.0", assemblies: ["../outside.dll"]), "Fenced.dll");
        Junk("Listed Plugin_1.0.0.0", Manifest(_ids["Listed"], "Listed Plugin", "1.0.0.0", assemblies: ["Absent.dll"]), "Present.dll");
        Junk("Loose Plugin_1.0.0.0", null, "Loose.dll");

        // Installed plugins the repository lists; their manifests are rewritten once the server runs.
        foreach (var name in _reconciled)
        {
            Junk($"{name} Plugin_1.0.0.0", Manifest(_ids[name], $"{name} Plugin", "1.0.0.0", status: name == "Paused" ? "Disabled" : "Active"), $"{name}.dll");
        }
    }

    private static void RewriteManifests(string plugins)
    {
        string ManifestPath(string name) => Path.Combine(plugins, $"{name} Plugin_1.0.0.0", "meta.json");

        File.WriteAllText(ManifestPath("Kept"), JsonSerializer.Serialize(new
        {
            category = "Local",
            changelog = "Local changelog.",
            description = "The local description.",
            guid = _ids["Kept"],
            name = "Kept Plugin (local)",
            overview = "The local overview.",
            owner = "local",
            targetAbi = "10.9.1.0",
            timestamp = "2021-06-01T00:00:00Z",
            version = "1.0.0.0",
            status = "Active",
            autoUpdate = false,
            imagePath = "local.png",
            assemblies = new[] { "Kept.dll" }
        }));
        File.WriteAllText(ManifestPath("Filled"), JsonSerializer.Serialize(new { guid = _ids["Filled"], version = "1.0.0.0", name = string.Empty, autoUpdate = true }));
        File.WriteAllText(ManifestPath("Misfiled"), Manifest(_ids["Other"], "Misfiled Plugin", "1.0.0.0"));
        File.WriteAllText(ManifestPath("Stale"), Manifest(_ids["Stale"], "Stale Plugin", "0.5.0.0"));
        File.WriteAllText(ManifestPath("Null"), "null");
        File.WriteAllText(ManifestPath("Garbled"), "{ not json");
        File.Delete(ManifestPath("Missing"));
        File.WriteAllText(ManifestPath("Paused"), Manifest(_ids["Paused"], "Paused Plugin", "1.0.0.0", status: "Disabled"));
    }

    private static void RegisterRepository()
    {
        var packages = _reconciled.Select(name => new
        {
            guid = _ids[name],
            name = $"{name} Plugin (repository)",
            description = "The repository description.",
            overview = "The repository overview.",
            owner = "repository",
            category = "Repository",
            versions = new[]
            {
                new
                {
                    version = "1.0.0.0",
                    changelog = "Repository changelog.",
                    targetAbi = "10.9.0.0",
                    sourceUrl = UpstreamStub.FilesUrl + $"lifecycle/{name}.zip",
                    checksum = "00000000000000000000000000000000",
                    timestamp = "2020-01-01T00:00:00Z"
                }
            }
        });
        UpstreamStub.Files["lifecycle/manifest.json"] = (JsonSerializer.SerializeToUtf8Bytes(packages), "application/json");
    }

    /// <summary>
    /// Writes a plugin assembly of version 1.0.0.0 with the given id. A plugin is a
    /// <see cref="BasePlugin{TConfigurationType}"/> named after the assembly; a throwing plugin's
    /// constructor throws; a hollow assembly holds a type that claims to be disposable without a
    /// Dispose method, so that its types cannot be loaded.
    /// </summary>
    private static void Emit(string folder, string name, string id, PluginShape shape)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(name) { Version = new Version(1, 0, 0, 0) }, typeof(object).Assembly);
        assembly.SetCustomAttribute(new CustomAttributeBuilder(typeof(GuidAttribute).GetConstructor([typeof(string)])!, [id]));
        var module = assembly.DefineDynamicModule(name);

        if (shape == PluginShape.Hollow)
        {
            var hollow = module.DefineType(name + ".Hollow", TypeAttributes.Public | TypeAttributes.Class, typeof(object), [typeof(IDisposable)]);
            hollow.DefineDefaultConstructor(MethodAttributes.Public);
            hollow.CreateType();
        }
        else
        {
            var baseType = typeof(BasePlugin<BasePluginConfiguration>);
            var type = module.DefineType(name + ".Plugin", TypeAttributes.Public | TypeAttributes.Class, baseType);
            var constructor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(IApplicationPaths), typeof(IXmlSerializer)]);
            var il = constructor.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Call, baseType.GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(IApplicationPaths), typeof(IXmlSerializer)])!);
            if (shape == PluginShape.ThrowingPlugin)
            {
                il.Emit(OpCodes.Ldstr, "The plugin cannot start.");
                il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor([typeof(string)])!);
                il.Emit(OpCodes.Throw);
            }
            else
            {
                il.Emit(OpCodes.Ret);
            }

            void Property(string property, string value)
            {
                var getter = type.DefineMethod("get_" + property, MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.SpecialName | MethodAttributes.HideBySig, typeof(string), Type.EmptyTypes);
                var body = getter.GetILGenerator();
                body.Emit(OpCodes.Ldstr, value);
                body.Emit(OpCodes.Ret);
                type.DefineProperty(property, PropertyAttributes.None, typeof(string), null).SetGetMethod(getter);
            }

            Property(nameof(BasePlugin.Name), name.Replace("Acceptance.", string.Empty, StringComparison.Ordinal) + " (assembly)");
            Property(nameof(BasePlugin.Description), "From the assembly.");
            type.CreateType();
        }

        assembly.Save(Path.Combine(folder, name + ".dll"));
    }
}
