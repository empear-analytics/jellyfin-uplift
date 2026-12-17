using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for channels, the content that plugins bring: the channel list and its
/// filters, features, folders of each kind and the items in them, the latest items, a channel
/// whose content changes, deleting an item through its channel, playback info from the
/// channel, a channel hidden from users and one that fails.
/// </summary>
/// <remarks>
/// The server has no channel of its own, so this class runs a server with three. They are
/// internal: the test server loads this assembly's public types as plugins, and a public
/// channel would be in every suite's server. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
public sealed class ChannelAcceptanceTests : IClassFixture<ChannelAcceptanceTests.ChannelFactory>
{
    private const string Suite = "Channels";

    private readonly ChannelFactory _factory;

    public ChannelAcceptanceTests(ChannelFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Channels_MatchRecording()
    {
        // A rerun in the same process starts from the channel's first generation and no requests.
        AcceptanceChannel.Generation = 1;
        AcceptanceChannel.Queries.Clear();
        AcceptanceChannel.MediaInfoRequests.Clear();
        AcceptanceChannel.Deleted.Clear();

        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);

        async Task<JsonArray> ItemsAsync(string url)
            => JsonNode.Parse(await client.GetStringAsync(url, token))!["Items"]!.AsArray();

        string Describe(JsonNode? item)
        {
            var tags = item!["Tags"]?.AsArray().Select(t => t!.GetValue<string>()) ?? [];
            return $"{item["Type"]}:{item["Name"]}{(item["IsFolder"]?.GetValue<bool>() == true ? "/" : string.Empty)}{(tags.Any() ? " [" + string.Join("+", tags) + "]" : string.Empty)}";
        }

        async Task NoteListAsync(string title, string url, bool keepOrder = false)
        {
            var response = await client.GetAsync(new Uri(url, UriKind.Relative), token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{title}: {(int)response.StatusCode} {response.StatusCode}");
                return;
            }

            var page = JsonNode.Parse(await response.Content.ReadAsStringAsync(token))!;
            var described = page["Items"]!.AsArray().Select(Describe);
            recorder.Note($"{title} ({page["TotalRecordCount"]}): {string.Join(", ", keepOrder ? described : described.Order(StringComparer.Ordinal))}");
        }

        await _factory.RunTaskAsync<Jellyfin.LiveTv.Channels.RefreshChannelsScheduledTask>();
        await NoteListAsync("channels", "/Channels");
        await NoteListAsync("channels for the user", $"/Channels?userId={user}");
        await NoteListAsync("channels with latest items", "/Channels?supportsLatestItems=true");
        await NoteListAsync("channels without latest items", "/Channels?supportsLatestItems=false");
        await NoteListAsync("channels that delete", "/Channels?supportsMediaDeletion=true");
        await NoteListAsync("favourite channels", $"/Channels?userId={user}&isFavorite=true");
        await NoteListAsync("channels from the second", "/Channels?startIndex=1&limit=1");

        // The features list every channel, the hidden one too.
        var channels = await ItemsAsync("/Channels");
        var features = JsonNode.Parse(await client.GetStringAsync("/Channels/Features", token))!.AsArray();
        string ChannelId(string name) => features.First(c => c!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        var acceptance = ChannelId("Acceptance Channel");
        var broken = ChannelId("Broken Channel");
        var hidden = ChannelId("Hidden Channel");
        var first = channels[0]!;
        recorder.Note($"a channel: {first["Name"]}, type {first["Type"]}, rating {first["OfficialRating"]?.ToString() ?? "-"}, folder {first["IsFolder"]}");

        await recorder.SendAsync(HttpMethod.Get, "/Channels/Features");
        await recorder.SendAsync(HttpMethod.Get, $"/Channels/{acceptance}/Features");
        await recorder.SendAsync(HttpMethod.Get, $"/Channels/{Guid.Empty:N}/Features");

        // The items, folder by folder.
        await NoteListAsync("root items", $"/Channels/{acceptance}/Items?userId={user}");
        var root = await ItemsAsync($"/Channels/{acceptance}/Items?userId={user}");
        foreach (var folder in root.Where(i => i!["IsFolder"]!.GetValue<bool>()).OrderBy(i => i!["Name"]!.GetValue<string>(), StringComparer.Ordinal))
        {
            await NoteListAsync($"in {folder!["Name"]}", $"/Channels/{acceptance}/Items?userId={user}&folderId={folder["Id"]}");
        }

        await NoteListAsync("root items sorted by name, descending", $"/Channels/{acceptance}/Items?userId={user}&sortBy=SortName&sortOrder=Descending", keepOrder: true);
        await NoteListAsync("root items that are folders", $"/Channels/{acceptance}/Items?userId={user}&filters=IsFolder");
        await NoteListAsync("root items, two from the second", $"/Channels/{acceptance}/Items?userId={user}&startIndex=1&limit=2");
        await NoteListAsync("items of the hidden channel", $"/Channels/{hidden}/Items?userId={user}");
        await NoteListAsync("items of the broken channel", $"/Channels/{broken}/Items?userId={user}");
        // Each new channel item is refreshed in the background; let that settle before the
        // queries that read the library rather than the channel.
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        recorder.Note("channel item queries: " + string.Join(", ", AcceptanceChannel.Queries.Order(StringComparer.Ordinal)));

        var movie = root.First(i => i!["Name"]!.GetValue<string>() == "Channel Movie")!["Id"]!.GetValue<string>();
        var details = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie}?userId={user}&fields=Genres,Studios,People,ProviderIds,Overview,ChannelInfo,CanDelete,Path,MediaSources", token))!;
        recorder.Note($"the movie: genres {string.Join("+", details["Genres"]!.AsArray().Select(g => g!.GetValue<string>()))}, studios {details["Studios"]!.AsArray().Count}, people {string.Join("+", details["People"]!.AsArray().Select(p => $"{p!["Name"]}/{p["Type"]}"))}, ids {string.Join("+", details["ProviderIds"]!.AsObject().Select(p => $"{p.Key}={p.Value}"))}, year {details["ProductionYear"]}, rating {details["OfficialRating"]}, channel {details["ChannelName"]}, can delete {details["CanDelete"]}, path {details["Path"]}, sources {details["MediaSources"]?.AsArray().Count}");

        await recorder.SendAsync(HttpMethod.Post, $"/Items/{movie}/PlaybackInfo?userId={user}", "{}");
        recorder.Note("media info asked for: " + string.Join(", ", AcceptanceChannel.MediaInfoRequests.Order(StringComparer.Ordinal)));

        // Latest items, by channel.
        await NoteListAsync("latest", $"/Channels/Items/Latest?userId={user}");
        await NoteListAsync("latest of the acceptance channel", $"/Channels/Items/Latest?userId={user}&channelIds={acceptance}");
        await NoteListAsync("latest of the broken channel", $"/Channels/Items/Latest?userId={user}&channelIds={broken}");
        await NoteListAsync("latest, two", $"/Channels/Items/Latest?userId={user}&limit=2");

        // The channel's content changes: a new data version, so the cache is not used.
        AcceptanceChannel.Generation = 2;
        await NoteListAsync("root items after the change", $"/Channels/{acceptance}/Items?userId={user}");
        var misc = (await ItemsAsync($"/Channels/{acceptance}/Items?userId={user}")).First(i => i!["Name"]!.GetValue<string>().StartsWith("Misc", StringComparison.Ordinal))!;
        await NoteListAsync($"in {misc["Name"]} after the change", $"/Channels/{acceptance}/Items?userId={user}&folderId={misc["Id"]}");
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteListAsync("root items again (from the cache)", $"/Channels/{acceptance}/Items?userId={user}");

        // Deleting through the channel: one it allows, one it does not.
        root = await ItemsAsync($"/Channels/{acceptance}/Items?userId={user}");
        string RootId(string name) => root.First(i => i!["Name"]!.GetValue<string>() == name)!["Id"]!.GetValue<string>();
        foreach (var name in new[] { "Channel Clip", "Channel Movie" })
        {
            using var response = await client.DeleteAsync(new Uri($"/Items/{RootId(name)}", UriKind.Relative), token);
            recorder.Note($"delete {name}: {(int)response.StatusCode} {response.StatusCode}");
        }

        recorder.Note("deleted by the channel: " + string.Join(", ", AcceptanceChannel.Deleted.Order(StringComparer.Ordinal)));
        await NoteListAsync("root items after deleting", $"/Channels/{acceptance}/Items?userId={user}");

        // The channels view and a favourite channel.
        var views = await ItemsAsync($"/UserViews?userId={user}");
        recorder.Note("views: " + string.Join(", ", views.Select(v => $"{v!["Name"]}/{v["CollectionType"]?.ToString() ?? "-"}").Order(StringComparer.Ordinal)));
        var channelsView = views.FirstOrDefault(v => v!["CollectionType"]?.ToString() == "livetv" || v!["CollectionType"]?.ToString() == "channels");
        if (channelsView is not null)
        {
            await NoteListAsync("in the channels view", $"/Items?userId={user}&parentId={channelsView["Id"]}");
        }

        using (await client.PostAsync(new Uri($"/UserFavoriteItems/{acceptance}?userId={user}", UriKind.Relative), null, token))
        {
        }

        await NoteListAsync("favourite channels after marking one", $"/Channels?userId={user}&isFavorite=true");
        await NoteListAsync("not favourite channels", $"/Channels?userId={user}&isFavorite=false");
        // Channel items are refreshed in the background after they are made; wait for that. The
        // refresh of the channel's series may add a season some time later, so seasons are left out.
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await NoteListAsync("channel items in /Items", $"/Items?userId={user}&recursive=true&channelIds={acceptance}&isFolder=false&excludeItemTypes=Season");

        await _factory.RunTaskAsync<Jellyfin.LiveTv.Channels.RefreshChannelsScheduledTask>();
        await NoteListAsync("channels after another refresh", "/Channels");

        recorder.Verify(Suite, "flow-channels");
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with the three channels added.
    /// </summary>
    public sealed class ChannelFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IChannel, AcceptanceChannel>();
                services.AddSingleton<IChannel, HiddenChannel>();
                services.AddSingleton<IChannel, BrokenChannel>();
            });
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A channel with folders of each kind, media of each kind, latest items, deletion, media
    /// info on request and a cache key. Its content changes when <see cref="Generation"/> does.
    /// </summary>
    internal sealed class AcceptanceChannel : IChannel, ISupportsLatestMedia, ISupportsDelete, IHasCacheKey, IRequiresMediaInfoCallback, IHasFolderAttributes
    {
        public static int Generation { get; set; } = 1;

        public static ConcurrentBag<string> Queries { get; } = [];

        public static ConcurrentBag<string> MediaInfoRequests { get; } = [];

        public static ConcurrentBag<string> Deleted { get; } = [];

        public string Name => "Acceptance Channel";

        public string Description => "A channel for the acceptance tests";

        public string DataVersion => Generation.ToString(CultureInfo.InvariantCulture);

        public string HomePageUrl => "https://channel.invalid";

        public ChannelParentalRating ParentalRating => ChannelParentalRating.UsPG13;

        public string[] Attributes => ["Recordings"];

        public InternalChannelFeatures GetChannelFeatures() => new()
        {
            MediaTypes = [ChannelMediaType.Video, ChannelMediaType.Audio],
            ContentTypes = [ChannelMediaContentType.Movie, ChannelMediaContentType.Episode, ChannelMediaContentType.Podcast],
            MaxPageSize = 50,
            DefaultSortFields = [ChannelItemSortField.Name, ChannelItemSortField.PremiereDate],
            SupportsSortOrderToggle = true,
            AutoRefreshLevels = 2,
            SupportsContentDownloading = true
        };

        public bool IsEnabledFor(string userId) => true;

        public string? GetCacheKey(string? userId) => "-generation" + Generation.ToString(CultureInfo.InvariantCulture);

        public Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
        {
            Queries.Add($"{query.FolderId ?? "root"}@{Generation}");
            var items = (query.FolderId ?? "root") switch
            {
                "root" => Root(),
                "shows" => [Media("episode-1", "Pilot", ChannelMediaType.Video, ChannelMediaContentType.Episode, Episode)],
                "albums" => [Media("song-1", "Channel Song", ChannelMediaType.Audio, ChannelMediaContentType.Song, Song)],
                "misc" => Generation == 1 ? [Media("misc-1", "Misc Video", ChannelMediaType.Video, ChannelMediaContentType.Clip)] : [Media("misc-2", "Other Misc Video", ChannelMediaType.Video, ChannelMediaContentType.Clip)],
                _ => new List<ChannelItemInfo>()
            };
            return Task.FromResult(new ChannelItemResult { Items = items, TotalRecordCount = items.Count });
        }

        public Task<IEnumerable<ChannelItemInfo>> GetLatestMedia(ChannelLatestMediaSearch request, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<ChannelItemInfo>>(Root().Where(i => i.Type == ChannelItemType.Media).ToList());

        public bool CanDelete(BaseItem item) => item.Name == "Channel Clip";

        public Task DeleteItem(string id, CancellationToken cancellationToken)
        {
            Deleted.Add(id);
            return Task.CompletedTask;
        }

        public Task<IEnumerable<MediaSourceInfo>> GetChannelItemMediaInfo(string id, CancellationToken cancellationToken)
        {
            MediaInfoRequests.Add(id);
            return Task.FromResult<IEnumerable<MediaSourceInfo>>(
            [
                Source($"https://channel.invalid/{id}-high.mp4", "High"),
                Source($"https://channel.invalid/{id}-low.mp4", "Low")
            ]);
        }

        public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken)
            => Task.FromResult(new DynamicImageResponse { HasImage = false });

        public IEnumerable<ImageType> GetSupportedChannelImages() => [ImageType.Primary];

        private static List<ChannelItemInfo> Root()
        {
            var items = new List<ChannelItemInfo>
            {
                Folder("shows", "Shows", ChannelFolderType.Series),
                Folder("albums", "Albums", ChannelFolderType.MusicAlbum),
                Folder("photos", "Photos", ChannelFolderType.PhotoAlbum),
                Folder("misc", Generation == 1 ? "Misc" : "Misc Renamed", ChannelFolderType.Container),
                Media("movie-1", "Channel Movie", ChannelMediaType.Video, ChannelMediaContentType.Movie, i =>
                {
                    i.Genres = ["Drama"];
                    i.Studios = ["Channel Studio"];
                    i.People = [new PersonInfo { Name = "Channel Director", Type = Jellyfin.Data.Enums.PersonKind.Director }];
                    i.ProviderIds = new Dictionary<string, string> { ["Imdb"] = "tt0000001" };
                    i.ProductionYear = 2001;
                    i.OfficialRating = "PG";
                    i.Overview = "A movie from a channel";
                    i.DateModified = Generation == 1 ? new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) : new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                }),
                Media("trailer-1", "Channel Trailer", ChannelMediaType.Video, ChannelMediaContentType.Trailer, i => i.TrailerTypes = [TrailerType.ComingSoonToTheaters]),
                Media("clip-1", "Channel Clip", ChannelMediaType.Video, ChannelMediaContentType.Clip),
                Media("live-1", "Channel Live", ChannelMediaType.Video, ChannelMediaContentType.Clip, i => i.IsLiveStream = true),
            };

            if (Generation == 1)
            {
                items.Add(Media("podcast-1", "Channel Podcast", ChannelMediaType.Audio, ChannelMediaContentType.Podcast));
            }

            return items;
        }

        private static void Episode(ChannelItemInfo info)
        {
            info.SeriesName = "Channel Show";
            info.IndexNumber = 1;
            info.ParentIndexNumber = 1;
        }

        private static void Song(ChannelItemInfo info)
        {
            info.Artists = ["Channel Artist"];
            info.AlbumArtists = ["Channel Artist"];
        }

        private static ChannelItemInfo Folder(string id, string name, ChannelFolderType folderType)
            => new() { Id = id, Name = name, Type = ChannelItemType.Folder, FolderType = folderType, DateModified = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) };

        private static ChannelItemInfo Media(string id, string name, ChannelMediaType mediaType, ChannelMediaContentType contentType, Action<ChannelItemInfo>? configure = null)
        {
            var info = new ChannelItemInfo
            {
                Id = id,
                Name = name,
                Type = ChannelItemType.Media,
                MediaType = mediaType,
                ContentType = contentType,
                RunTimeTicks = TimeSpan.FromMinutes(5).Ticks,
                DateCreated = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(id.Length),
                DateModified = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                MediaSources = [Source($"https://channel.invalid/{id}.mp4", "Default")]
            };
            configure?.Invoke(info);
            return info;
        }

        private static MediaSourceInfo Source(string path, string name) => new()
        {
            Path = path,
            Name = name,
            Protocol = MediaProtocol.Http,
            Container = "mp4",
            SupportsProbing = false,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            RunTimeTicks = TimeSpan.FromMinutes(5).Ticks
        };
    }

    /// <summary>
    /// A channel no user may see.
    /// </summary>
    internal sealed class HiddenChannel : IChannel
    {
        public string Name => "Hidden Channel";

        public string Description => "Never shown to users";

        public string DataVersion => "1";

        public string HomePageUrl => "https://hidden.invalid";

        public ChannelParentalRating ParentalRating => ChannelParentalRating.Adult;

        public InternalChannelFeatures GetChannelFeatures() => new() { MediaTypes = [ChannelMediaType.Photo], ContentTypes = [] };

        public bool IsEnabledFor(string userId) => false;

        public Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
            => Task.FromResult(new ChannelItemResult { Items = [], TotalRecordCount = 0 });

        public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken)
            => Task.FromResult(new DynamicImageResponse { HasImage = false });

        public IEnumerable<ImageType> GetSupportedChannelImages() => [];
    }

    /// <summary>
    /// A channel whose items always fail.
    /// </summary>
    internal sealed class BrokenChannel : IChannel, ISupportsLatestMedia
    {
        public string Name => "Broken Channel";

        public string Description => "Always fails";

        public string DataVersion => "1";

        public string HomePageUrl => "https://broken.invalid";

        public ChannelParentalRating ParentalRating => ChannelParentalRating.GeneralAudience;

        public InternalChannelFeatures GetChannelFeatures() => new() { MediaTypes = [], ContentTypes = [] };

        public bool IsEnabledFor(string userId) => true;

        public Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The broken channel failed");

        public Task<IEnumerable<ChannelItemInfo>> GetLatestMedia(ChannelLatestMediaSearch request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The broken channel failed");

        public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The broken channel failed");

        public IEnumerable<ImageType> GetSupportedChannelImages() => [ImageType.Primary];
    }
}
