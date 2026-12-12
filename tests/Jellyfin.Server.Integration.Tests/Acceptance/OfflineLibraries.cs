using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Libraries of real files that a scan reads without going on the network: writes their files,
/// turns every remote metadata and image fetcher off, and adds the libraries.
/// </summary>
internal static class OfflineLibraries
{
    /// <summary>
    /// Writes a file, creating its folder.
    /// </summary>
    /// <param name="root">The folder the path is relative to.</param>
    /// <param name="relative">The file's path, with '/' between folders.</param>
    /// <param name="text">The file's content.</param>
    public static void Write(string root, string relative, string text = "not really media")
    {
        var path = Path.Combine([root, .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>
    /// Writes a binary file, creating its folder.
    /// </summary>
    /// <param name="root">The folder the path is relative to.</param>
    /// <param name="relative">The file's path, with '/' between folders.</param>
    /// <param name="bytes">The file's content.</param>
    public static void Write(string root, string relative, byte[] bytes)
    {
        var path = Path.Combine([root, .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>
    /// Turns every remote fetcher off, for any type: for items outside the libraries (people,
    /// genres, studios) through the server's metadata options; the libraries' own items get it
    /// through the type options of <see cref="AddAsync"/>.
    /// </summary>
    /// <param name="factory">The server.</param>
    /// <param name="keepImageFetchers">Image fetchers to leave on, such as those that read covers from the files.</param>
    public static void DisableRemoteFetchers(AcceptanceApplicationFactory factory, params string[] keepImageFetchers)
    {
        var configuration = factory.Services.GetRequiredService<IServerConfigurationManager>();
        var plugins = factory.Services.GetRequiredService<IProviderManager>().GetAllMetadataPlugins();
        configuration.Configuration.MetadataOptions = [.. plugins.Select(s => new MetadataOptions
        {
            ItemType = s.ItemType,
            DisabledMetadataFetchers = Names(s, MetadataPluginType.MetadataFetcher),
            DisabledImageFetchers = [.. Names(s, MetadataPluginType.ImageFetcher).Except(keepImageFetchers)]
        })];
        configuration.SaveConfiguration();
    }

    /// <summary>
    /// Adds a library whose items use no remote fetcher, without scanning it.
    /// </summary>
    /// <param name="factory">The server.</param>
    /// <param name="client">An administrator's client.</param>
    /// <param name="name">The library's name.</param>
    /// <param name="collectionType">The library's type, such as movies; null for a mixed one.</param>
    /// <param name="folder">The library's folder.</param>
    /// <param name="saveNfo">Whether edits are saved to NFO files.</param>
    /// <param name="automaticCollections">Whether movies of a set are put in a collection.</param>
    /// <param name="saveLocalMetadata">Whether images are saved next to the media.</param>
    /// <param name="realtimeMonitor">Whether changes to the folder are watched.</param>
    /// <param name="imageFetchers">The image fetchers to use, such as those that read covers from the files.</param>
    /// <returns>A task that completes when the library is added.</returns>
    public static async Task AddAsync(AcceptanceApplicationFactory factory, HttpClient client, string name, string? collectionType, string folder, bool saveNfo = false, bool automaticCollections = false, bool saveLocalMetadata = false, bool realtimeMonitor = false, string[]? imageFetchers = null)
    {
        var plugins = factory.Services.GetRequiredService<IProviderManager>().GetAllMetadataPlugins();
        var typeOptions = plugins.Select(s =>
        {
            var images = Names(s, MetadataPluginType.ImageFetcher).Intersect(imageFetchers ?? []).ToArray();
            return new { Type = s.ItemType, MetadataFetchers = Array.Empty<string>(), MetadataFetcherOrder = Array.Empty<string>(), ImageFetchers = images, ImageFetcherOrder = images };
        }).ToArray();
        var options = JsonSerializer.Serialize(new
        {
            LibraryOptions = new
            {
                EnableRealtimeMonitor = realtimeMonitor,
                EnableChapterImageExtraction = false,
                ExtractChapterImagesDuringLibraryScan = false,
                EnableTrickplayImageExtraction = false,
                ExtractTrickplayImagesDuringLibraryScan = false,
                EnableEmbeddedTitles = false,
                EnableEmbeddedExtrasTitles = false,
                SaveLocalMetadata = saveLocalMetadata,
                AutomaticallyAddToCollection = automaticCollections,
                MetadataSavers = saveNfo ? new[] { "Nfo" } : Array.Empty<string>(),
                LocalMetadataReaderOrder = new[] { "Nfo" },
                TypeOptions = typeOptions
            }
        });
        var type = collectionType is null ? string.Empty : "&collectionType=" + collectionType;
        Directory.CreateDirectory(folder);
        using var response = await client.PostAsync(
            $"/Library/VirtualFolders?name={Uri.EscapeDataString(name)}{type}&paths={Uri.EscapeDataString(folder)}",
            new StringContent(options, System.Text.Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static string[] Names(MetadataPluginSummary summary, MetadataPluginType type)
        => [.. summary.Plugins.Where(p => p.Type == type).Select(p => p.Name)];
}
