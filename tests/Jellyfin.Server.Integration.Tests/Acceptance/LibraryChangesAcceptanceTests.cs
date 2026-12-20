using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a client holding a session is told when the library changes: the "LibraryChanged" message
/// that follows a library being added, a movie changed in the editor and a movie file removed, as
/// the administrator's session and a user's session without access to the library receive them,
/// and the refresh progress of the library folder that the administrator's session is sent.
/// Recorded: the items, by name, each message names under each of its lists.
/// </summary>
/// <remarks>
/// The server collects changes for a window (shortened here to a second) and sends them together;
/// the messages of a window are merged by name, since how a scan splits into windows is not fixed.
/// </remarks>
public sealed class LibraryChangesAcceptanceTests : IClassFixture<LibraryChangesAcceptanceTests.LibraryChangesFactory>
{
    private const string Suite = "LibraryChanges";
    private const string ViewerDevice = "library-changes-viewer";

    private readonly LibraryChangesFactory _factory;

    public LibraryChangesAcceptanceTests(LibraryChangesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LibraryChanges_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var sessions = _factory.Services.GetRequiredService<ISessionManager>();

        var configuration = JsonNode.Parse(await admin.GetStringAsync("/System/Configuration", token))!.AsObject();
        configuration["LibraryUpdateDuration"] = 1;
        using (var content = new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"))
        using (var response = await admin.PostAsync(new Uri("/System/Configuration", UriKind.Relative), content, token))
        {
            recorder.Note($"update window of one second: {(int)response.StatusCode}");
        }

        var (viewer, viewerId) = await SignInAsync(admin, "Viewer");
        using var viewerClient = viewer;
        await viewerClient.PostAsync(new Uri("/Sessions/Capabilities?playableMediaTypes=Video", UriKind.Relative), null, token);

        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "librarychanges-" + Path.GetFileName(_factory.Root), "Shelf");
        OfflineLibraries.Write(root, "Alpha (2001)/Alpha (2001).mkv");
        OfflineLibraries.Write(root, "Beta (2002)/Beta (2002).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);

        await FlushAsync(null);
        var adminLog = new Capture();
        var viewerLog = new Capture();
        foreach (var s in sessions.Sessions.Where(s => s.UserId.ToString("N") == adminId))
        {
            s.AddController(adminLog);
        }

        sessions.Sessions.First(s => s.DeviceId == ViewerDevice).AddController(viewerLog);

        recorder.Note("-- a library is added");
        await OfflineLibraries.AddAsync(_factory, admin, "Changing", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await FlushAsync(adminLog);
        var names = await NamesAsync(admin, adminId);
        Note(recorder, "administrator", adminLog, names);
        Note(recorder, "viewer", viewerLog, names);

        var movies = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&enableImages=false", token))!["Items"]!.AsArray();
        var alpha = movies.First(m => m!["Name"]!.ToString() == "Alpha (2001)")!["Id"]!.GetValue<string>();

        recorder.Note("-- a movie is changed in the editor");
        var dto = JsonNode.Parse(await admin.GetStringAsync($"/Items/{alpha}?userId={adminId}", token))!.AsObject();
        dto["Overview"] = "Edited overview";
        using (var edit = await admin.PostAsync(new Uri($"/Items/{alpha}", UriKind.Relative), new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"edit: {(int)edit.StatusCode}");
        }

        await FlushAsync(adminLog);
        Note(recorder, "administrator", adminLog, names);
        Note(recorder, "viewer", viewerLog, names);

        recorder.Note("-- a movie file is removed");
        Directory.Delete(Path.Combine(root, "Beta (2002)"), true);
        await _factory.ScanLibraryAsync();
        await FlushAsync(adminLog);
        Note(recorder, "administrator", adminLog, names);
        Note(recorder, "viewer", viewerLog, names);

        recorder.Verify(Suite, "library-changes");
    }

    // The window starts at the first change of a batch with the length the setting had then, and
    // changes made at startup opened one of thirty seconds; the window is closed by hand and the
    // messages are awaited, so that each batch is sent when the test asks for it.
    private async Task FlushAsync(Capture? log)
    {
        var notifier = _factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Emby.Server.Implementations.EntryPoints.LibraryChangedNotifier>().Single();
        var field = typeof(Emby.Server.Implementations.EntryPoints.LibraryChangedNotifier).GetField("_libraryUpdateTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        for (var round = 0; round < 5; round++)
        {
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            var timer = (Timer?)field.GetValue(notifier);
            if (timer is null)
            {
                break;
            }

            timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            await Task.Delay(1500, TestContext.Current.CancellationToken);
        }

        if (log is not null)
        {
            await QuietAsync(log);
        }
    }

    private static async Task QuietAsync(Capture log)
    {
        // The window is a second; a quiet spell longer than that means the batches have been sent.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var seen = -1;
        var quietSince = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
            if (log.Count != seen)
            {
                seen = log.Count;
                quietSince = DateTime.UtcNow;
            }
            else if (DateTime.UtcNow - quietSince > TimeSpan.FromSeconds(3))
            {
                return;
            }
        }
    }

    private static async Task<Dictionary<string, string>> NamesAsync(HttpClient admin, string userId)
    {
        var token = TestContext.Current.CancellationToken;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={userId}&recursive=true&enableImages=false", token))!["Items"]!.AsArray())
        {
            map[item!["Id"]!.ToString()] = item["Name"]!.ToString();
        }

        foreach (var folder in JsonNode.Parse(await admin.GetStringAsync("/Library/VirtualFolders", token))!.AsArray())
        {
            map[folder!["ItemId"]!.ToString()] = "library " + folder["Name"];
        }

        foreach (var view in JsonNode.Parse(await admin.GetStringAsync($"/UserViews?userId={userId}", token))!["Items"]!.AsArray())
        {
            map[view!["Id"]!.ToString()] = "view " + view["Name"];
        }

        return map;
    }

    private static void Note(HttpRecorder recorder, string who, Capture log, Dictionary<string, string> names)
    {
        var changed = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var progress = new SortedSet<string>(StringComparer.Ordinal);
        var messages = 0;
        foreach (var (type, node) in log.Drain())
        {
            if (type == SessionMessageType.LibraryChanged)
            {
                messages++;
                foreach (var (key, value) in node)
                {
                    if (value is not JsonArray array)
                    {
                        continue;
                    }

                    var set = changed.TryGetValue(key, out var s) ? s : changed[key] = new SortedSet<string>(StringComparer.Ordinal);
                    foreach (var id in array)
                    {
                        set.Add(names.TryGetValue(id!.ToString(), out var name) ? name : "(unknown)");
                    }
                }
            }
            else if (type == SessionMessageType.RefreshProgress)
            {
                var id = node["ItemId"]!.ToString();
                var percent = node["Progress"]!.ToString();
                if (percent is "0" or "100")
                {
                    progress.Add($"{(names.TryGetValue(id, out var name) ? name : "(unknown)")} {percent}");
                }
            }
        }

        recorder.Note($"{who}: {(messages > 0 ? "LibraryChanged received" : "no LibraryChanged")}");
        foreach (var key in changed.Keys.Order(StringComparer.Ordinal))
        {
            recorder.Note($"  {key}: {string.Join(", ", changed[key])}");
        }

        recorder.Note($"  refresh progress: {(progress.Count == 0 ? "-" : string.Join(", ", progress))}");
    }

    private async Task<(HttpClient Client, string UserId)> SignInAsync(HttpClient admin, string name)
    {
        var token = TestContext.Current.CancellationToken;
        using var created = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = name, Password = name + "-secret" }), Encoding.UTF8, "application/json"), token);
        var userId = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
        var policy = JsonNode.Parse(await admin.GetStringAsync($"/Users/{userId}", token))!["Policy"]!.AsObject();
        policy["EnableAllFolders"] = false;
        policy["EnabledFolders"] = new JsonArray();
        using (await admin.PostAsync(new Uri($"/Users/{userId}/Policy", UriKind.Relative), new StringContent(policy.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
        }

        var header = $"MediaBrowser Client=\"Acceptance\", DeviceId=\"{ViewerDevice}\", Device=\"Viewer%20device\", Version=\"10.8.0\"";
        using var anonymous = _factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
        using var response = await anonymous.PostAsync(
            new Uri("/Users/AuthenticateByName", UriKind.Relative),
            new StringContent(JsonSerializer.Serialize(new { Username = name, Pw = name + "-secret" }), Encoding.UTF8, "application/json"),
            token);
        response.EnsureSuccessStatusCode();
        var accessToken = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["AccessToken"]!.GetValue<string>();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={accessToken}");
        return (client, userId);
    }

    private sealed class Capture : ISessionController
    {
        private readonly Lock _lock = new();
        private readonly List<(SessionMessageType Type, JsonObject Node)> _messages = [];

        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _messages.Count;
                }
            }
        }

        public bool IsSessionActive => true;

        public bool SupportsMediaControl => false;

        public Task SendMessage<T>(SessionMessageType name, Guid messageId, T data, CancellationToken cancellationToken)
        {
            if (name is SessionMessageType.LibraryChanged or SessionMessageType.RefreshProgress)
            {
                var node = JsonSerializer.SerializeToNode(data, data!.GetType(), JsonDefaults.Options)!.AsObject();
                lock (_lock)
                {
                    _messages.Add((name, node));
                }
            }

            return Task.CompletedTask;
        }

        public List<(SessionMessageType Type, JsonObject Node)> Drain()
        {
            lock (_lock)
            {
                var all = _messages.ToList();
                _messages.Clear();
                return all;
            }
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone.
    /// </summary>
    public sealed class LibraryChangesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
