using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which members of a collection each user sees when the members come from different libraries:
/// a movie of a library the user may open and one of a library the user may not, a version and an
/// extra (seen through the movie they belong to), a remote movie in each library, and a genre; for
/// the administrator, a user limited to one library, and a user who may open every library but has
/// one blocked from an older version of the server.
/// </summary>
/// <remarks>
/// The files are not real media. The remote movies, which no scan would find, and the blocked
/// library, which only an older server set, are made in process.
/// </remarks>
public sealed class LinkedChildAccessAcceptanceTests : IClassFixture<LinkedChildAccessAcceptanceTests.LinkedChildAccessFactory>
{
    private const string Suite = "LinkedChildAccess";

    private readonly LinkedChildAccessFactory _factory;

    public LinkedChildAccessAcceptanceTests(LinkedChildAccessFactory factory)
    {
        _factory = factory;
    }

    private static StringContent Body(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static Guid IdOf(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes("linkedchildaccess:" + key)).AsSpan(0, 16));

    [Fact]
    public async Task LinkedChildAccess_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var adminId = JsonNode.Parse(await admin.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "linkedchildaccess-" + Path.GetFileName(_factory.Root));
        foreach (var file in new[]
        {
            "open/Seen (2001)/Seen (2001).mkv",
            "open/Seen (2001)/extras/Making Of.mkv",
            "open/Film (2000)/Film (2000) - 1080p.mkv",
            "open/Film (2000)/Film (2000) - 720p.mkv",
            "closed/Hidden (2002)/Hidden (2002).mkv",
        })
        {
            OfflineLibraries.Write(root, file);
        }

        OfflineLibraries.Write(root, "open/Seen (2001)/movie.nfo", "<movie><title>Seen</title><genre>Shelf Genre</genre></movie>");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, admin, "Open Shelf", "movies", Path.Combine(root, "open"));
        await OfflineLibraries.AddAsync(_factory, admin, "Closed Shelf", "movies", Path.Combine(root, "closed"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await admin.GetStringAsync($"/Items?userId={adminId}&recursive=true&includeItemTypes=Movie&fields=Path&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .ToList();
        string Movie(string name) => movies.First(m => m["Name"]!.GetValue<string>().StartsWith(name, StringComparison.Ordinal))["Id"]!.GetValue<string>();
        var seen = Movie("Seen");
        var hidden = Movie("Hidden");
        var version = JsonNode.Parse(await admin.GetStringAsync($"/Items/{Movie("Film")}?userId={adminId}", token))!["MediaSources"]!.AsArray()
            .First(s => s!["Path"]!.GetValue<string>().EndsWith("720p.mkv", StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var extra = JsonNode.Parse(await admin.GetStringAsync($"/Items/{seen}/SpecialFeatures?userId={adminId}", token))!.AsArray().First()!["Id"]!.GetValue<string>();
        var genre = JsonNode.Parse(await admin.GetStringAsync($"/Genres/Shelf%20Genre?userId={adminId}", token))!["Id"]!.GetValue<string>();

        // A remote movie beside each library's movie.
        Guid Remote(string name, string sibling)
        {
            var parent = (Folder)libraryManager.GetItemById(libraryManager.GetItemById(Guid.Parse(sibling))!.ParentId)!;
            var movie = new Movie { Id = IdOf(name), Name = name, Path = "http://127.0.0.1:9/" + name.Replace(' ', '-') + ".mkv", ParentId = parent.Id };
            libraryManager.CreateItem(movie, parent);
            return movie.Id;
        }

        var remoteOpen = Remote("Remote Open", seen);
        var remoteClosed = Remote("Remote Closed", hidden);

        string[] members = [seen, hidden, version, extra, remoteOpen.ToString("N"), remoteClosed.ToString("N"), genre];
        var collection = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Post, $"/Collections?name=Shelf%20Mix&ids={string.Join(',', members)}"))!["Id"]!.GetValue<string>();
        for (var attempt = 0; attempt < 300 && await CountAsync(admin, adminId) < members.Length; attempt++)
        {
            await Task.Delay(100, token);
        }

        var folders = JsonNode.Parse(await admin.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().ToDictionary(f => f!["Name"]!.GetValue<string>(), f => f!["ItemId"]!.GetValue<string>());

        var lee = await NewUserAsync("Lee", p =>
        {
            p["EnableAllFolders"] = false;
            p["EnabledFolders"] = new JsonArray(folders["Open Shelf"], folders["Collections"]);
        });
        var ash = await NewUserAsync("Ash", _ => { });
        var userManager = _factory.Services.GetRequiredService<IUserManager>();
        var ashUser = userManager.GetUserById(Guid.Parse(ash.Id))!;
        ashUser.SetPreference(PreferenceKind.BlockedMediaFolders, [Guid.Parse(folders["Closed Shelf"])]);
        await userManager.UpdateUserAsync(ashUser);

        await ShowAsync("the administrator", admin, adminId);
        using (var leeClient = await SignInAsync("Lee"))
        {
            await ShowAsync("Lee, who may open the open shelf only", leeClient, lee.Id);
        }

        using (var ashClient = await SignInAsync("Ash"))
        {
            await ShowAsync("Ash, who has the closed shelf blocked", ashClient, ash.Id);
        }

        recorder.Verify(Suite, "linked-child-access");

        async Task<int> CountAsync(HttpClient client, string userId)
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={userId}&parentId={collection}&enableImages=false", token))!["Items"]!.AsArray().Count;

        async Task ShowAsync(string who, HttpClient client, string userId)
        {
            using var response = await client.GetAsync(new Uri($"/Items?userId={userId}&parentId={collection}&sortBy=SortName&enableImages=false", UriKind.Relative), token);
            var names = response.IsSuccessStatusCode
                ? string.Join(", ", JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["Items"]!.AsArray().Select(i => $"{i!["Name"]} ({i["Type"]})"))
                : string.Empty;
            var libraries = string.Join(", ", JsonNode.Parse(await client.GetStringAsync($"/UserViews?userId={userId}", token))!["Items"]!.AsArray().Select(v => v!["Name"]!.ToString()).Where(n => n.Contains("Shelf", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            recorder.Note($"{who}: libraries [{libraries}], members {(int)response.StatusCode} [{names}]");
        }

        async Task<(string Id, string Password)> NewUserAsync(string name, Action<JsonObject> policy)
        {
            var password = name.ToLowerInvariant() + "-secret";
            using var created = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), Body(new { Name = name, Password = password }), token);
            var id = JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>();
            var current = JsonNode.Parse(await admin.GetStringAsync($"/Users/{id}", token))!["Policy"]!.AsObject();
            policy(current);
            using var saved = await admin.PostAsync(new Uri($"/Users/{id}/Policy", UriKind.Relative), new StringContent(current.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"{name} created: {(int)created.StatusCode}, policy {(int)saved.StatusCode}");
            return (id, password);
        }

        async Task<HttpClient> SignInAsync(string name)
        {
            var header = $"MediaBrowser Client=\"Linked Child Access\", DeviceId=\"linked-{name.ToLowerInvariant()}\", Device=\"{name}\", Version=\"10.8.0\"";
            using var anonymous = _factory.CreateClient();
            anonymous.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header);
            using var response = await anonymous.PostAsync(new Uri("/Users/AuthenticateByName", UriKind.Relative), Body(new { Username = name, Pw = name.ToLowerInvariant() + "-secret" }), token);
            var accessToken = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!["AccessToken"]!.GetValue<string>();
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add(AuthHelper.AuthHeaderName, header + $", Token={accessToken}");
            return client;
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it adds users and items no scan finds.
    /// </summary>
    public sealed class LinkedChildAccessFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
