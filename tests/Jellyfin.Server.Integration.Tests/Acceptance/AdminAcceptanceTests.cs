using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for administration endpoints: browsing and validating server folders,
/// scheduled tasks (start, stop, triggers), downloading a remote image for an item, and the
/// activity log with its filters.
/// </summary>
/// <remarks>
/// A class of its own, because it starts tasks and changes an item's images. Remote images are
/// served by <see cref="UpstreamStub"/>. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class AdminAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Admin";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly AcceptanceApplicationFactory _factory;

    public AdminAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task A_Environment_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "browse-" + Path.GetFileName(_factory.Root));
        OfflineLibraries.Write(root, "b-folder/inner/file.txt", "x");
        OfflineLibraries.Write(root, "a-folder/file.txt", "x");
        OfflineLibraries.Write(root, "top.txt", "x");
        OfflineLibraries.Write(root, ".hidden/file.txt", "x");
        var file = Path.Combine(root, "top.txt");
        string Q(string path) => Uri.EscapeDataString(path);
        string Body(object value) => JsonSerializer.Serialize(value);

        await recorder.SendAsync(HttpMethod.Get, $"/Environment/DirectoryContents?path={Q(root)}", unordered: true);
        await recorder.SendAsync(HttpMethod.Get, $"/Environment/DirectoryContents?path={Q(root)}&includeDirectories=true", unordered: true);
        await recorder.SendAsync(HttpMethod.Get, $"/Environment/DirectoryContents?path={Q(root)}&includeFiles=true", unordered: true);
        await recorder.SendAsync(HttpMethod.Get, $"/Environment/DirectoryContents?path={Q(root)}&includeFiles=true&includeDirectories=true", unordered: true);
        await recorder.SendAsync(HttpMethod.Get, $"/Environment/DirectoryContents?path={Q(Path.Combine(root, "b-folder"))}&includeDirectories=true", unordered: true);
        await recorder.SendAsync(HttpMethod.Get, $"/Environment/DirectoryContents?path={Q(Path.Combine(root, "no-such-folder"))}&includeDirectories=true");
        await recorder.SendAsync(HttpMethod.Get, $"/Environment/DirectoryContents?path={Q(@"\\nas")}&includeDirectories=true");

        await recorder.SendAsync(HttpMethod.Get, $"/Environment/ParentPath?path={Q(Path.Combine(root, "b-folder", "inner"))}");
        await recorder.SendAsync(HttpMethod.Get, $"/Environment/ParentPath?path={Q(@"\\nas\share")}");
        await recorder.SendAsync(HttpMethod.Get, $"/Environment/ParentPath?path={Q(@"\\nas")}");
        await recorder.SendAsync(HttpMethod.Get, "/Environment/ParentPath?path=%2F");
        await recorder.SendAsync(HttpMethod.Get, "/Environment/DefaultDirectoryBrowser");

        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", Body(new { Path = root }));
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", Body(new { Path = file }));
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", Body(new { Path = Path.Combine(root, "missing") }));
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", Body(new { Path = file, IsFile = true }));
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", Body(new { Path = root, IsFile = true }));
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", Body(new { Path = root, IsFile = false }));
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", Body(new { Path = file, IsFile = false }));
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", Body(new { Path = root, ValidateWritable = true }));
        await recorder.SendAsync(HttpMethod.Post, "/Environment/ValidatePath", Body(new { Path = Path.Combine(root, "missing"), ValidateWritable = true }));
        recorder.Note("files left in the folder: " + Directory.GetFiles(root).Length);

        recorder.Verify(Suite, "flow-environment");
    }

    [Fact]
    public async Task B_ScheduledTasks_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var tasks = JsonNode.Parse(await client.GetStringAsync("/ScheduledTasks", TestContext.Current.CancellationToken))!.AsArray();
        string Id(string key) => tasks.First(t => t!["Key"]!.GetValue<string>() == key)!["Id"]!.GetValue<string>();

        async Task NoteTasksAsync(string query)
        {
            var list = JsonNode.Parse(await client.GetStringAsync("/ScheduledTasks" + query, TestContext.Current.CancellationToken))!.AsArray();
            recorder.Note($"/ScheduledTasks{query} -> {list.Count}: " + string.Join(", ", list.Select(t => t!["Key"]!.GetValue<string>()).Order(StringComparer.Ordinal)));
        }

        async Task NoteTaskAsync(string id)
        {
            var task = JsonNode.Parse(await client.GetStringAsync($"/ScheduledTasks/{id}", TestContext.Current.CancellationToken))!;
            var triggers = task["Triggers"]!.AsArray().Select(t => $"{t!["Type"]}(interval {t["IntervalTicks"]}, time {t["TimeOfDayTicks"]}, day {t["DayOfWeek"]}, max {t["MaxRuntimeTicks"]})");
            recorder.Note($"{task["Key"]}: {task["State"]}, last result {task["LastExecutionResult"]?["Status"]}, triggers: {string.Join("; ", triggers)}");
        }

        async Task WaitIdleAsync(string id)
        {
            for (var attempt = 0; attempt < 300; attempt++)
            {
                var task = JsonNode.Parse(await client.GetStringAsync($"/ScheduledTasks/{id}", TestContext.Current.CancellationToken))!;
                if (task["State"]!.GetValue<string>() == "Idle" && task["LastExecutionResult"] is JsonObject)
                {
                    return;
                }

                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
        }

        await NoteTasksAsync(string.Empty);
        await NoteTasksAsync("?isHidden=false");
        await NoteTasksAsync("?isHidden=true");
        await NoteTasksAsync("?isEnabled=true");
        await NoteTasksAsync("?isEnabled=false");

        var clean = Id("CleanActivityLog");
        var transcodes = Id("DeleteTranscodeFiles");
        await recorder.SendAsync(HttpMethod.Get, "/ScheduledTasks/no-such-task");
        await recorder.SendAsync(HttpMethod.Post, "/ScheduledTasks/Running/no-such-task");
        await recorder.SendAsync(HttpMethod.Delete, "/ScheduledTasks/Running/no-such-task");
        await recorder.SendAsync(HttpMethod.Post, "/ScheduledTasks/no-such-task/Triggers", "[]");

        await recorder.SendAsync(HttpMethod.Delete, $"/ScheduledTasks/Running/{clean}");
        await recorder.SendAsync(HttpMethod.Post, $"/ScheduledTasks/Running/{clean}");
        await WaitIdleAsync(clean);
        await NoteTaskAsync(clean);
        await recorder.SendAsync(HttpMethod.Post, $"/ScheduledTasks/Running/{transcodes}");
        await WaitIdleAsync(transcodes);
        await NoteTaskAsync(transcodes);

        var hour = TimeSpan.FromHours(1).Ticks;
        var triggerSets = new object[]
        {
            new object[] { new { Type = "IntervalTrigger", IntervalTicks = 6 * hour } },
            new object[] { new { Type = "DailyTrigger", TimeOfDayTicks = 3 * hour, MaxRuntimeTicks = hour } },
            new object[] { new { Type = "WeeklyTrigger", TimeOfDayTicks = 2 * hour, DayOfWeek = "Sunday" } },
            new object[] { new { Type = "StartupTrigger" }, new { Type = "IntervalTrigger", IntervalTicks = 24 * hour } },
            Array.Empty<object>(),
        };
        foreach (var set in triggerSets)
        {
            await recorder.SendAsync(HttpMethod.Post, $"/ScheduledTasks/{clean}/Triggers", JsonSerializer.Serialize(set));
            await NoteTaskAsync(clean);
        }

        await recorder.SendAsync(HttpMethod.Post, $"/ScheduledTasks/{clean}/Triggers", "[{\"Type\":\"NoSuchTrigger\"}]");
        await NoteTaskAsync(clean);
        await recorder.SendAsync(HttpMethod.Post, $"/ScheduledTasks/{clean}/Triggers", "not json");

        recorder.Verify(Suite, "flow-scheduled-tasks");
    }

    [Fact]
    public async Task C_RemoteImages_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var movie = library.Movies[0].Id.ToString("N");
        var track = library.Tracks[0].Id.ToString("N");
        var prefix = "admin-" + Path.GetFileName(_factory.Root) + "-";
        UpstreamStub.Files[prefix + "poster.png"] = (Convert.FromBase64String(Png), "image/png");
        UpstreamStub.Files[prefix + "backdrop.jpg"] = (Convert.FromBase64String(Png), "image/png");
        UpstreamStub.Files[prefix + "page.html"] = ("<html></html>"u8.ToArray(), "text/html");
        string Url(string name) => Uri.EscapeDataString(UpstreamStub.FilesUrl + prefix + name);

        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/RemoteImages/Providers");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{track}/RemoteImages/Providers");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{Guid.NewGuid():N}/RemoteImages/Providers");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/RemoteImages");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/RemoteImages?type=Backdrop&startIndex=0&limit=5&includeAllLanguages=true");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/RemoteImages?providerName=No%20Such%20Provider");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{Guid.NewGuid():N}/RemoteImages");

        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/RemoteImages/Download?type=Primary&imageUrl={Url("poster.png")}");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/RemoteImages/Download?type=Backdrop&imageUrl={Url("backdrop.jpg")}");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/RemoteImages/Download?type=Backdrop&imageUrl={Url("backdrop.jpg")}");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/RemoteImages/Download?type=Logo&imageUrl={Url("page.html")}");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/RemoteImages/Download?type=Thumb&imageUrl={Url("missing.png")}");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/RemoteImages/Download?type=Thumb");
        await recorder.SendAsync(HttpMethod.Post, $"/Items/{Guid.NewGuid():N}/RemoteImages/Download?type=Primary&imageUrl={Url("poster.png")}");
        await recorder.SendAsync(HttpMethod.Get, $"/Items/{movie}/Images");
        recorder.Note("upstream: " + string.Join(", ", _factory.Upstream.Requests.Where(r => r.Contains(prefix, StringComparison.Ordinal)).Select(r => r.Replace(prefix, string.Empty, StringComparison.Ordinal))));

        recorder.Verify(Suite, "flow-remote-images");
    }

    [Fact]
    public async Task D_ActivityLog_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        string Body(object value) => JsonSerializer.Serialize(value);

        // Events that are logged: a user made, a failed and a good sign-in, a user deleted.
        using var response = await client.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent(Body(new { Name = "Logged User", Password = "logged-secret" }), System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        var created = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();
        using (var anonymous = _factory.CreateClient())
        {
            anonymous.DefaultRequestHeaders.Add("Authorization", "MediaBrowser Client=\"Acceptance\", Device=\"Logger\", DeviceId=\"activity-device\", Version=\"1.0\"");
            foreach (var password in new[] { "wrong", "logged-secret" })
            {
                using var signIn = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), new StringContent(Body(new { Username = "Logged User", Pw = password }), System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
                recorder.Note($"sign-in with {password}: {(int)signIn.StatusCode}");
            }
        }

        await client.DeleteAsync(new Uri($"/Users/{created}", UriKind.Relative), TestContext.Current.CancellationToken);
        await Task.Delay(500, TestContext.Current.CancellationToken);

        async Task NoteAsync(string query)
        {
            using var answer = await client.GetAsync(new Uri("/System/ActivityLog/Entries" + query, UriKind.Relative), TestContext.Current.CancellationToken);
            if (!answer.IsSuccessStatusCode)
            {
                recorder.Note($"{Label(query)} -> {(int)answer.StatusCode}");
                return;
            }

            var result = JsonNode.Parse(await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;
            var types = result["Items"]!.AsArray().Select(e => $"{e!["Type"]}/{e["Severity"]}").Order(StringComparer.Ordinal);
            recorder.Note($"{Label(query)} -> total {result["TotalRecordCount"]}, page {result["Items"]!.AsArray().Count}: {string.Join(", ", types)}");
        }

        var minDate = Uri.EscapeDataString(DateTime.UtcNow.AddDays(-1).ToString("o"));
        var maxDate = Uri.EscapeDataString(DateTime.UtcNow.AddDays(1).ToString("o"));
        string Label(string query) => query.Replace(minDate, "<yesterday>", StringComparison.Ordinal).Replace(maxDate, "<tomorrow>", StringComparison.Ordinal);
        await NoteAsync("?type=UserCreated");
        await NoteAsync("?type=UserCreated&name=Logged");
        await NoteAsync("?type=UserDeleted&hasUserId=false");
        await NoteAsync("?type=AuthenticationFailed");
        await NoteAsync("?type=AuthenticationFailed&severity=Error");
        await NoteAsync("?type=AuthenticationFailed&severity=Information");
        await NoteAsync("?type=AuthenticationSucceeded");
        await NoteAsync("?type=AuthenticationSucceeded&username=Logged%20User");
        await NoteAsync("?type=AuthenticationSucceeded&hasUserId=true&overview=activity");
        await NoteAsync("?type=AuthenticationSucceeded&shortOverview=Logger");
        await NoteAsync($"?type=UserCreated&minDate={minDate}&maxDate={maxDate}");
        await NoteAsync($"?type=UserCreated&maxDate={minDate}");
        await NoteAsync($"?itemId={Guid.NewGuid():N}");
        await NoteAsync("?type=UserCreated&sortBy=Name&sortOrder=Descending");
        await NoteAsync("?type=UserCreated&sortBy=DateCreated&sortBy=Type&sortBy=Username&sortBy=ShortOverview&sortBy=Overiew&sortBy=Item&sortBy=LogSeverity&sortOrder=Ascending");
        await NoteAsync("?sortBy=Item&sortOrder=Descending&limit=3");
        foreach (var sort in new[] { "Name", "Overiew", "ShortOverview", "Type", "Item", "DateCreated", "Username", "LogSeverity" })
        {
            await NoteAsync($"?type=UserCreated&sortBy={sort}");
        }

        // The sort field for the overview is spelt Overiew; the right spelling is refused.
        await recorder.SendAsync(HttpMethod.Get, "/System/ActivityLog/Entries?sortBy=Overview&limit=1");
        await NoteAsync("?type=UserCreated&startIndex=0&limit=1");
        await NoteAsync("?type=UserDeleted&limit=1&sortBy=DateCreated&sortOrder=Descending");
        await NoteAsync("?type=UserCreated&severity=NoSuchLevel");

        recorder.Verify(Suite, "flow-activity-log");
    }
}
