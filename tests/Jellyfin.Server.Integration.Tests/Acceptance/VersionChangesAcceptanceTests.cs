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
/// What becomes of a movie's versions and parts when their files change: a version deleted and
/// one added between scans, a version that lost its link to the primary, a part of a stacked
/// movie deleted; and how marking a movie played or unplayed carries over to its other versions
/// and to a movie with one version only.
/// </summary>
/// <remarks>
/// The files are not real media. Items are looked up in process by the ids the server derives
/// from their paths, as versions and parts are owned items that queries leave out.
/// </remarks>
public sealed class VersionChangesAcceptanceTests : IClassFixture<VersionChangesAcceptanceTests.VersionChangesFactory>
{
    private const string Suite = "VersionChanges";

    private static readonly string[] _files =
    [
        "Film (2000)/Film (2000) - 1080p.mkv",
        "Film (2000)/Film (2000) - 720p.mkv",
        "Film (2000)/Film (2000) - 480p.mkv",
        "Film (2000)/Film (2000) - 4K.mkv",
        "Stacked (2001)/Stacked (2001) - part1.mkv",
        "Stacked (2001)/Stacked (2001) - part2.mkv",
        "Stacked (2001)/Stacked (2001) - part3.mkv",
        "Single (2002)/Single (2002).mkv",
    ];

    private readonly VersionChangesFactory _factory;

    public VersionChangesAcceptanceTests(VersionChangesFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task VersionChanges_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "versionchanges-" + Path.GetFileName(_factory.Root));
        string Full(string relative) => Path.Combine([root, .. relative.Split('/')]);
        string Relative(string? path) => path is null ? "-" : Path.GetRelativePath(root, path).Replace('\\', '/');

        foreach (var file in _files.Where(f => !f.Contains("4K", StringComparison.Ordinal)))
        {
            OfflineLibraries.Write(root, file);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Version Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        Record("after the scan");

        // Between scans: the 720p version is deleted and a 4K version added; the 480p version
        // forgets its primary; the third part of the stacked movie is deleted.
        File.Delete(Full("Film (2000)/Film (2000) - 720p.mkv"));
        OfflineLibraries.Write(root, "Film (2000)/Film (2000) - 4K.mkv");
        File.Delete(Full("Stacked (2001)/Stacked (2001) - part3.mkv"));
        if (Find("Film (2000)/Film (2000) - 480p.mkv") is Video loose)
        {
            loose.PrimaryVersionId = null;
            await loose.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        Record("after files changed and a second scan");

        // A resume point on two versions, then the movie is marked played and unplayed; the same
        // for the movie with one version.
        var film = Find("Film (2000)/Film (2000) - 1080p.mkv")?.Id ?? Find("Film (2000)/Film (2000) - 480p.mkv")!.Id;
        var single = Find("Single (2002)/Single (2002).mkv")!.Id;
        foreach (var version in new[] { "Film (2000)/Film (2000) - 480p.mkv", "Film (2000)/Film (2000) - 4K.mkv", "Single (2002)/Single (2002).mkv" })
        {
            if (Find(version) is { } item)
            {
                using (await client.PostAsync(new Uri($"/UserItems/{item.Id:N}/UserData?userId={user}", UriKind.Relative), new StringContent("{\"PlaybackPositionTicks\":300000000}", Encoding.UTF8, "application/json"), token))
                {
                }
            }
        }

        await UserDataAsync("resume points set");
        await recorder.SendAsync(HttpMethod.Post, $"/UserPlayedItems/{film:N}?userId={user}");
        await recorder.SendAsync(HttpMethod.Post, $"/UserPlayedItems/{single:N}?userId={user}");
        await UserDataAsync("the film and the single movie marked played");
        await recorder.SendAsync(HttpMethod.Delete, $"/UserPlayedItems/{film:N}?userId={user}");
        await UserDataAsync("the film marked unplayed");

        recorder.Verify(Suite, "version-changes");

        BaseItem? Find(string relative)
            => new[] { typeof(Movie), typeof(Video) }.Select(t => libraryManager.GetItemById(libraryManager.GetNewItemId(Full(relative), t))).FirstOrDefault(i => i is not null);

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
                recorder.Note($"{file}: {video.GetType().Name} \"{video.Name}\", owner {owner}, primary {primary}, versions [{string.Join(", ", video.LocalAlternateVersions.Select(Relative))}], parts [{string.Join(", ", video.AdditionalParts.Select(Relative))}]");
            }
        }

        async Task UserDataAsync(string stage)
        {
            recorder.Note($"== {stage}");
            foreach (var file in _files)
            {
                if (Find(file) is { } item)
                {
                    var data = JsonNode.Parse(await client.GetStringAsync($"/UserItems/{item.Id:N}/UserData?userId={user}", token))!;
                    recorder.Note($"{file}: played {data["Played"]}, position {data["PlaybackPositionTicks"]}, play count {data["PlayCount"]}");
                }
            }
        }
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it deletes media files.
    /// </summary>
    public sealed class VersionChangesFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
