using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a refresh of a movie, without a library scan, repairs in its versions and parts: a
/// version and a part whose items were removed while their files stayed, a version that lost
/// track of being in a folder of its own, a part whose file was deleted, a stacked movie given a
/// new title; and how marking a movie played carries over to a movie merged with it as a version.
/// </summary>
/// <remarks>
/// Which of two merged movies holds the other depends on their ids, so it is not recorded.
/// The files are not real media. Items are removed and read in process by the ids the server
/// derives from their paths, as versions and parts are owned items that queries leave out.
/// </remarks>
public sealed class VersionRepairAcceptanceTests : IClassFixture<VersionRepairAcceptanceTests.VersionRepairFactory>
{
    private const string Suite = "VersionRepair";

    private static readonly string[] _files =
    [
        "Film (2000)/Film (2000) - 1080p.mkv",
        "Film (2000)/Film (2000) - 720p.mkv",
        "Stacked (2001)/Stacked (2001) - part1.mkv",
        "Stacked (2001)/Stacked (2001) - part2.mkv",
        "Stacked (2001)/Stacked (2001) - part3.mkv",
        "Merged A (2003)/Merged A (2003).mkv",
        "Merged B (2003)/Merged B (2003).mkv",
    ];

    private readonly VersionRepairFactory _factory;

    public VersionRepairAcceptanceTests(VersionRepairFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task VersionRepair_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "versionrepair-" + Path.GetFileName(_factory.Root));
        string Full(string relative) => Path.Combine([root, .. relative.Split('/')]);
        string Relative(string? path) => path is null ? "-" : Path.GetRelativePath(root, path).Replace('\\', '/');

        foreach (var file in _files)
        {
            OfflineLibraries.Write(root, file);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Repair Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        Record("after the scan");

        var film = Primary("Film (2000)/Film (2000) - 1080p.mkv", "Film (2000)/Film (2000) - 720p.mkv");
        var otherVersion = film.Path == Full("Film (2000)/Film (2000) - 1080p.mkv") ? "Film (2000)/Film (2000) - 720p.mkv" : "Film (2000)/Film (2000) - 1080p.mkv";
        var stacked = Find("Stacked (2001)/Stacked (2001) - part1.mkv")!;

        recorder.Note("-- the other version's and the second part's items removed, their files kept; both movies refreshed");
        libraryManager.DeleteItem(Find(otherVersion)!, new DeleteOptions { DeleteFileLocation = false });
        libraryManager.DeleteItem(Find("Stacked (2001)/Stacked (2001) - part2.mkv")!, new DeleteOptions { DeleteFileLocation = false });
        Record("removed");
        await RefreshAsync(film.Id, "Default");
        await RefreshAsync(stacked.Id, "Default");
        Record("after the refreshes");

        recorder.Note("-- the other version marked as being in a folder with other movies; the film refreshed");
        if (Find(otherVersion) is Video mixed)
        {
            mixed.IsInMixedFolder = !mixed.IsInMixedFolder;
            await mixed.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);
        }

        Record("marked");
        await RefreshAsync(film.Id, "Default");
        Record("after the refresh");

        recorder.Note("-- the third part's file deleted; the stacked movie renamed and refreshed, without a scan");
        File.Delete(Full("Stacked (2001)/Stacked (2001) - part3.mkv"));
        var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{stacked.Id:N}?userId={user}", token))!.AsObject();
        dto["Name"] = "Renamed Stack";
        using (await client.PostAsync(new Uri($"/Items/{stacked.Id:N}", UriKind.Relative), new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
        }

        await RefreshAsync(stacked.Id, "Default");
        Record("after the refresh");

        recorder.Note("-- the two Merged movies merged as versions, then the one holding the other marked played and unplayed");
        var a = Find("Merged A (2003)/Merged A (2003).mkv")!.Id;
        var b = Find("Merged B (2003)/Merged B (2003).mkv")!.Id;
        await recorder.SendAsync(HttpMethod.Post, $"/Videos/MergeVersions?ids={a:N},{b:N}");
        var holder = new[] { a, b }.Select(id => libraryManager.GetItemById(id)).OfType<Video>().First(v => v.LinkedAlternateVersions.Length > 0);
        recorder.Note($"one of them holds the other: {holder.LinkedAlternateVersions.Length} linked");
        using (var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, new Uri($"/UserPlayedItems/{holder.Id:N}?userId={user}", UriKind.Relative)), token))
        {
            recorder.Note($"marked played: {(int)response.StatusCode}");
        }

        await PlayedAsync("marked played");
        using (var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, new Uri($"/UserPlayedItems/{holder.Id:N}?userId={user}", UriKind.Relative)), token))
        {
            recorder.Note($"marked unplayed: {(int)response.StatusCode}");
        }

        await PlayedAsync("marked unplayed");

        recorder.Verify(Suite, "version-repair");

        BaseItem? Find(string relative)
            => new[] { typeof(Movie), typeof(Video) }.Select(t => libraryManager.GetItemById(libraryManager.GetNewItemId(Full(relative), t))).FirstOrDefault(i => i is not null);

        Video Primary(params string[] candidates)
            => candidates.Select(Find).OfType<Video>().First(v => v.OwnerId.Equals(Guid.Empty));

        async Task RefreshAsync(Guid id, string mode)
            => await _factory.WhileRefreshingAsync(async () =>
            {
                using (await client.PostAsync(new Uri($"/Items/{id:N}/Refresh?metadataRefreshMode={mode}&imageRefreshMode=None", UriKind.Relative), null, token))
                {
                }
            });

        void Record(string stage)
        {
            recorder.Note($"== {stage}");
            foreach (var file in _files)
            {
                if (Find(file) is not Video video)
                {
                    recorder.Note($"{file}: no item");
                    continue;
                }

                var owner = video.OwnerId.Equals(Guid.Empty) ? "-" : Relative(libraryManager.GetItemById(video.OwnerId)?.Path);
                var primary = video.PrimaryVersionId is { } p ? Relative(libraryManager.GetItemById(p)?.Path) : "-";
                var linked = libraryManager.GetLocalAlternateVersionIds(video).Select(id => Relative(libraryManager.GetItemById(id)?.Path));
                recorder.Note($"{file}: {video.GetType().Name} \"{video.Name}\", owner {owner}, primary {primary}, mixed folder {video.IsInMixedFolder}, linked versions [{string.Join(", ", linked)}], parts [{string.Join(", ", video.AdditionalParts.Select(Relative))}]");
            }
        }

        async Task PlayedAsync(string stage)
        {
            foreach (var (name, id) in new[] { ("Merged A", a), ("Merged B", b) })
            {
                var data = JsonNode.Parse(await client.GetStringAsync($"/UserItems/{id:N}/UserData?userId={user}", token))!;
                recorder.Note($"{stage}: {name} played {data["Played"]}");
            }
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it removes items and deletes files.
    /// </summary>
    public sealed class VersionRepairFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
