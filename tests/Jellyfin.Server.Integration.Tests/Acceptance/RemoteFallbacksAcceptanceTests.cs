using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How the overview and tagline of three remote providers, run in order, are kept when some answer
/// in the library's language (English) and some in another (German): German first and English
/// after, twice; English, then German, then English again; German alone; German last; English with
/// no text; an id that cannot be valid; a provider that fails; one that answers nothing; and one
/// that cancels; an NFO's text followed by English providers; and a German overview followed by an
/// English tagline. Recorded: per movie, the overview, tagline and provider ids after the scan, and
/// after a refresh that replaces all metadata, what the refresh returned or threw, which providers
/// were asked, and whether the movie was stamped as refreshed.
/// </summary>
/// <remarks>
/// The movies are read by the stand-in ffprobe of <see cref="StandInFfmpegAcceptanceTests"/>, so
/// only the suite's providers can fail a refresh. The three providers are the suite's own, added to this server alone. Each answers by the plan
/// of the movie it is asked about: in a language, with or without an overview and a tagline, or by
/// failing, answering nothing or cancelling (cancelling only when armed, after the scan).
/// </remarks>
public sealed class RemoteFallbacksAcceptanceTests : IClassFixture<RemoteFallbacksAcceptanceTests.RemoteFallbacksFactory>
{
    private const string Suite = "RemoteFallbacks";

    private const string Probe = """
        {
          "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "avg_frame_rate": "25/1" } ],
          "format": { "format_name": "matroska,webm", "duration": "600.0" }
        }
        """;

    private static readonly string[] _providers = ["Fallback A", "Fallback B", "Fallback C"];

    // Per movie, the answer of providers A, B and C: "de" or "en" with an overview and a tagline,
    // "de-" or "en-" with neither, "de-o" or "en-t" with only an overview or only a tagline, "fail",
    // "none" (no metadata), "cancel" (cancels when armed, else answers nothing) or "badid" (English
    // text and an invalid Tmdb id). "Local Text" also has an NFO with a plot and a tagline.
    private static readonly Dictionary<string, string[]> _plans = new(StringComparer.Ordinal)
    {
        ["German First"] = ["de", "en", "en"],
        ["Sandwich"] = ["en", "de", "en"],
        ["German Alone"] = ["de", "en-", "en-"],
        ["German Last"] = ["en-", "en-", "de"],
        ["English Silent"] = ["en-", "none", "en"],
        ["Bad Ids"] = ["badid", "none", "none"],
        ["Failing"] = ["de", "fail", "en"],
        ["Nothing"] = ["none", "none", "none"],
        ["Cancelled"] = ["en", "cancel", "en"],
        ["Local Text"] = ["en", "de", "en"],
        ["Split Fields"] = ["de-o", "en-t", "en"],
    };

    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> _asked = new();

    private static volatile bool _cancelArmed;

    private readonly RemoteFallbacksFactory _factory;

    public RemoteFallbacksAcceptanceTests(RemoteFallbacksFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RemoteFallbacks_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "fallbacks-" + Path.GetFileName(_factory.Root));
        foreach (var name in _plans.Keys)
        {
            OfflineLibraries.Write(root, $"{name} (2020)/{name} (2020).mkv", "not real media");
            OfflineLibraries.Write(root, $"{name} (2020)/{name} (2020).mkv.probe.json", Probe);
        }

        OfflineLibraries.Write(root, "Local Text (2020)/Local Text (2020).nfo", "<movie><title>Local Text</title><plot>Overview from the NFO</plot><tagline>Tagline from the NFO</tagline></movie>");

        var host = _factory.Services.GetRequiredService<IServerApplicationHost>();
        var providerManager = _factory.Services.GetRequiredService<IProviderManager>();
        providerManager.AddParts(
            host.GetExports<IImageProvider>(),
            host.GetExports<IMetadataService>(),
            [.. host.GetExports<IMetadataProvider>(), .. _providers.Select((n, i) => new PlannedProvider(n, i))],
            host.GetExports<IMetadataSaver>(),
            host.GetExports<IExternalId>(),
            host.GetExports<IExternalUrlProvider>());
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        foreach (var options in configuration.Configuration.MetadataOptions)
        {
            options.DisabledMetadataFetchers = [.. options.DisabledMetadataFetchers.Where(n => !n.StartsWith("Fallback ", StringComparison.Ordinal))];
        }

        configuration.SaveConfiguration();
        await AddLibraryAsync(client, "Fallback Movies", root, token);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var fileSystem = _factory.Services.GetRequiredService<IFileSystem>();
        BaseItem Movie(string name)
            => libraryManager.FindByPath(Path.Combine(root, $"{name} (2020)", $"{name} (2020).mkv"), false) ?? throw new InvalidOperationException("Not found: " + name);

        void Show(string name)
        {
            var movie = Movie(name);
            var ids = string.Join(", ", movie.ProviderIds.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
            recorder.Note($"  {name} [{string.Join(' ', _plans[name])}]: overview {movie.Overview ?? "-"}; tagline {movie.Tagline ?? "-"}; ids {ids}");
        }

        recorder.Note("-- after the scan");
        foreach (var name in _plans.Keys)
        {
            Show(name);
        }

        recorder.Note("-- after a refresh replacing all metadata, with cancelling armed");
        _cancelArmed = true;
        try
        {
            foreach (var name in _plans.Keys)
            {
                var before = Movie(name).DateLastRefreshed;
                _asked.Clear();
                var outcome = "ended";
                try
                {
                    var options = new MetadataRefreshOptions(new DirectoryService(fileSystem))
                    {
                        MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                        ImageRefreshMode = MetadataRefreshMode.None,
                        ReplaceAllMetadata = true,
                    };
                    var type = await providerManager.RefreshSingleItem(Movie(name), options, token);
                    outcome = $"ended with {type}";
                }
                catch (OperationCanceledException ex)
                {
                    outcome = "threw " + ex.GetType().Name;
                }

                Show(name);
                recorder.Note($"    refresh {outcome}; asked {string.Join(' ', _asked.Where(a => a.StartsWith(name + ":", StringComparison.Ordinal)).Select(a => a[^1]))}; stamped as refreshed: {Movie(name).DateLastRefreshed > before}");
            }
        }
        finally
        {
            _cancelArmed = false;
        }

        recorder.Verify(Suite, "flow-remote-fallbacks");
    }

    private static async Task AddLibraryAsync(HttpClient client, string name, string folder, CancellationToken token)
    {
        var options = JsonSerializer.Serialize(new
        {
            LibraryOptions = new
            {
                EnableRealtimeMonitor = false,
                EnableChapterImageExtraction = false,
                ExtractChapterImagesDuringLibraryScan = false,
                EnableTrickplayImageExtraction = false,
                ExtractTrickplayImagesDuringLibraryScan = false,
                EnableEmbeddedTitles = false,
                PreferredMetadataLanguage = "en",
                MetadataCountryCode = "US",
                MetadataSavers = Array.Empty<string>(),
                TypeOptions = new[] { new { Type = "Movie", MetadataFetchers = _providers, MetadataFetcherOrder = _providers, ImageFetchers = Array.Empty<string>(), ImageFetcherOrder = Array.Empty<string>() } },
            }
        });
        Directory.CreateDirectory(folder);
        using var response = await client.PostAsync(
            $"/Library/VirtualFolders?name={Uri.EscapeDataString(name)}&collectionType=movies&paths={Uri.EscapeDataString(folder)}",
            new StringContent(options, Encoding.UTF8, "application/json"),
            token);
        response.EnsureSuccessStatusCode();
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its metadata providers are changed.
    /// </summary>
    public sealed class RemoteFallbacksFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034

    /// <summary>
    /// A movie provider answering by the plan of the movie it is asked about.
    /// </summary>
    internal sealed class PlannedProvider : IRemoteMetadataProvider<Movie, MovieInfo>
    {
        private readonly int _index;

        public PlannedProvider(string name, int index)
        {
            Name = name;
            _index = index;
        }

        public string Name { get; }

        public Task<MetadataResult<Movie>> GetMetadata(MovieInfo info, CancellationToken cancellationToken)
        {
            var name = info.Name.Split(" (")[0];
            var plan = _plans.TryGetValue(name, out var answers) ? answers[_index] : "none";
            var letter = Name[^1];
            _asked.Enqueue($"{name}:{letter}");
            switch (plan)
            {
                case "fail":
                    throw new InvalidOperationException($"Provider {letter} failed.");
                case "cancel" when _cancelArmed:
                    throw new OperationCanceledException($"Provider {letter} cancelled.");
                case "none":
                case "cancel":
                    return Task.FromResult(new MetadataResult<Movie> { ResultLanguage = "en" });
            }

            var language = plan[..2] == "ba" ? "en" : plan[..2];
            var overview = plan.Length == 2 || plan == "badid" || plan.EndsWith("-o", StringComparison.Ordinal);
            var tagline = plan.Length == 2 || plan == "badid" || plan.EndsWith("-t", StringComparison.Ordinal);
            var result = new MetadataResult<Movie>
            {
                HasMetadata = true,
                ResultLanguage = language,
                Item = new Movie
                {
                    Name = name,
                    Overview = overview ? $"Overview from {letter} ({language})" : null,
                    Tagline = tagline ? $"Tagline from {letter} ({language})" : null,
                },
            };
            result.Item.SetProviderId("Tvdb", $"{_index + 1}00");
            if (plan == "badid")
            {
                result.Item.ProviderIds["Tmdb"] = "not a number";
                result.Item.SetProviderId("Imdb", "tt0000042");
            }

            return Task.FromResult(result);
        }

        public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken)
            => Task.FromResult(Enumerable.Empty<RemoteSearchResult>());

        public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
