using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The artwork and NFO files the server writes beside a Live TV recording when it starts, from
/// the guide's programmes: a film with a poster, a backdrop, a still and a star rating; an episode
/// of a series with a poster and a still, a rating and kids' categories; and a news programme
/// whose icon is not found. The timers are cancelled once the files are there. Recorded: the files
/// in the recordings folder, the NFO files' text, and the artwork's sizes.
/// </summary>
/// <remarks>
/// The ffmpeg and ffprobe are the stand-ins of <see cref="StandInFfmpegAcceptanceTests"/>; each
/// recording's stand-in ffmpeg keeps running until its timer is cancelled. The artwork is served by
/// <see cref="UpstreamStub"/>. Dates are masked.
/// </remarks>
public sealed partial class RecordingArtworkAcceptanceTests : IClassFixture<RecordingArtworkAcceptanceTests.ArtworkTunerFactory>
{
    private const string Suite = "RecordingArtwork";

    private static readonly string Sources = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "recording-artwork-sources");

    private static readonly (string Id, string Name, string Number)[] TunerChannels =
    [
        ("art.film", "Artwork Films", "51"),
        ("art.show", "Artwork Shows", "52"),
        ("art.news", "Artwork News", "53"),
    ];

    // A 1x1 PNG.
    private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly ArtworkTunerFactory _factory;

    public RecordingArtworkAcceptanceTests(ArtworkTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RecordingArtwork_MatchesRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);

        foreach (var (id, _, _) in TunerChannels)
        {
            OfflineLibraries.Write(Sources, id + ".mkv", "a matroska stream");
            OfflineLibraries.Write(Sources, id + ".mkv.transcode", "hold");
        }

        foreach (var name in new[] { "film-poster.png", "film-backdrop.png", "film-still.png", "show-poster.png", "show-still.png" })
        {
            UpstreamStub.Files["recording-artwork-" + name] = (_png, "image/png");
        }

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "recording-artwork-" + Path.GetFileName(_factory.Root));
        Directory.CreateDirectory(folder);
        var guide = Path.Combine(folder, "guide.xml");
        await File.WriteAllTextAsync(guide, XmlTv(DateTime.UtcNow), token);

        async Task PostAsync(string url, string json)
        {
            using var response = await client.PostAsync(new Uri(url, UriKind.Relative), new StringContent(json, Encoding.UTF8, "application/json"), token);
            recorder.Note($"POST {url.Split('?')[0]}: {(int)response.StatusCode} {response.StatusCode}");
        }

        await PostAsync("/LiveTv/ListingProviders?validateListings=true", LiveTvGuide.ListingsProviderJson(guide));
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();

        var airing = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&isAiring=true&fields=Genres", token))!["Items"]!.AsArray();
        recorder.Note("airing: " + string.Join("; ", airing.Select(p => $"{p!["Name"]}: rating {p["OfficialRating"]?.ToString() ?? "-"}, community rating {p["CommunityRating"]?.ToString() ?? "-"}, genres {string.Join("+", p["Genres"]?.AsArray().Select(g => g!.ToString()) ?? [])}, images {string.Join("+", (p["ImageTags"] as JsonObject ?? []).Select(i => i.Key).Order(StringComparer.Ordinal))}").Order(StringComparer.Ordinal)));

        foreach (var program in airing)
        {
            var timer = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={program!["Id"]}", token))!;
            timer["PrePaddingSeconds"] = 0;
            timer["PostPaddingSeconds"] = 0;
            await PostAsync("/LiveTv/Timers", timer.ToJsonString());
        }

        async Task<JsonArray> TimersAsync()
            => JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray();

        var recordings = Path.Combine(_factory.Services.GetRequiredService<IApplicationPaths>().DataPath, "livetv", "recordings");
        List<string> Files() => Directory.Exists(recordings)
            ? Directory.GetFiles(recordings, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(recordings, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList()
            : [];

        // The NFO files and the artwork are written when a recording starts: wait for all three
        // recordings to run, and for their files (the film's four, the show's three and its
        // series NFO, the news programme's NFO) to stop changing.
        for (var attempt = 0; attempt < 200 && (await TimersAsync()).Count(t => t!["Status"]!.GetValue<string>() == "InProgress") < 3; attempt++)
        {
            await Task.Delay(100, token);
        }

        var seen = string.Empty;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            await Task.Delay(200, token);
            var now = string.Join("|", Files().Select(f => f + ":" + new FileInfo(Path.Combine(recordings, f)).Length));
            if (now == seen && attempt > 4)
            {
                break;
            }

            seen = now;
        }

        recorder.Note("timers: " + string.Join(", ", (await TimersAsync()).Select(t => $"{t!["Name"]}={t["Status"]}").Order(StringComparer.Ordinal)));
        foreach (var timer in await TimersAsync())
        {
            using var response = await client.DeleteAsync(new Uri($"/LiveTv/Timers/{timer!["Id"]}", UriKind.Relative), token);
            recorder.Note($"cancel {timer["Name"]}: {(int)response.StatusCode} {response.StatusCode}");
        }

        for (var attempt = 0; attempt < 200 && (await TimersAsync()).Any(t => t!["Status"]!.GetValue<string>() == "InProgress"); attempt++)
        {
            await Task.Delay(100, token);
        }

        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        foreach (var file in Files())
        {
            var path = Path.Combine(recordings, file);
            if (file.EndsWith(".nfo", StringComparison.Ordinal))
            {
                var text = (await File.ReadAllTextAsync(path, token)).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Dates(l.Trim()));
                recorder.Note($"{Dates(file)}: {string.Join(" ", text)}");
            }
            else if (file.EndsWith(".png", StringComparison.Ordinal) || file.EndsWith(".jpg", StringComparison.Ordinal))
            {
                recorder.Note($"{Dates(file)}: {new FileInfo(path).Length} bytes, the PNG served {(await File.ReadAllBytesAsync(path, token)).SequenceEqual(_png)}");
            }
            else
            {
                recorder.Note($"{Dates(file)}: \"{(await File.ReadAllTextAsync(path, token)).Trim()}\"");
            }
        }

        recorder.Note("artwork asked for: " + string.Join(", ", _factory.Upstream.Requests.Where(r => r.Contains("recording-artwork-", StringComparison.Ordinal)).Select(r => r.Replace("recording-artwork-", string.Empty, StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal)));
        recorder.Verify(Suite, "flow-recording-artwork");
    }

    [GeneratedRegex(@"\d{4}[-_]\d{2}[-_]\d{2}([ T_]\d{2}[:_]\d{2}([:_]\d{2})?)?")]
    private static partial Regex DatePattern();

    private static string Dates(string text) => DatePattern().Replace(text, "<date>");

    private static string XmlTv(DateTime now)
    {
        string Time(double minutes) => now.AddMinutes(minutes).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";
        const string Art = UpstreamStub.FilesUrl + "recording-artwork-";

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name, _) in TunerChannels)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        xml.Append(CultureInfo.InvariantCulture, $"""
              <programme start="{Time(-10)}" stop="{Time(50)}" channel="art.film"><title lang="en">Artwork Film</title><desc lang="en">A film with artwork.</desc><date>2010</date><category lang="en">Movie</category><category lang="en">Drama</category><icon src="{Art}film-poster.png" /><image type="backdrop">{Art}film-backdrop.png</image><image type="still">{Art}film-still.png</image><star-rating><value>7.5/10</value></star-rating></programme>
              <programme start="{Time(-5)}" stop="{Time(25)}" channel="art.show"><title lang="en">Artwork Show</title><sub-title lang="en">The Pilot</sub-title><desc lang="en">An episode with artwork.</desc><episode-num system="xmltv_ns">0.0.</episode-num><category lang="en">Series</category><category lang="en">Kids</category><icon src="{Art}show-poster.png" /><image type="still">{Art}show-still.png</image><rating><value>TV-Y</value></rating></programme>
              <programme start="{Time(-5)}" stop="{Time(25)}" channel="art.news"><title lang="en">Artwork News</title><category lang="en">News</category><icon src="{Art}news-missing.png" /><rating><value>TV-G</value></rating></programme>

            """);
        return xml.Append("</tv>\n").ToString();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with <see cref="ArtworkTuner"/> added.
    /// </summary>
    public sealed class ArtworkTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, ArtworkTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner with three channels whose streams are Matroska files.
    /// </summary>
    internal sealed class ArtworkTuner : ITunerHost
    {
        public string Name => "Artwork Acceptance Tuner";

        public string Type => "acceptance-artwork";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(TunerChannels.Select(c => new ChannelInfo
            {
                Id = "acceptance_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                TunerChannelId = c.Id,
                ChannelType = ChannelType.TV,
                Path = Path.Combine(Sources, c.Id + ".mkv"),
                TunerHostId = "acceptance-artwork-tuner"
            }).ToList());

        public Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
            => Task.FromException<ILiveStream>(new FileNotFoundException("The acceptance tuner opens no streams"));

        public Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
        {
            var channel = TunerChannels.FirstOrDefault(c => "acceptance_" + c.Id == channelId);
            if (channel.Id is null)
            {
                return Task.FromResult(new List<MediaSourceInfo>());
            }

            return Task.FromResult(new List<MediaSourceInfo>
            {
                new()
                {
                    Id = "source-" + channel.Id,
                    Path = Path.Combine(Sources, channel.Id + ".mkv"),
                    Protocol = MediaProtocol.File,
                    Container = "mkv",
                    RequiresOpening = false,
                    IsInfiniteStream = true,
                    SupportsProbing = false,
                    SupportsDirectPlay = false,
                    SupportsDirectStream = true,
                    MediaStreams =
                    [
                        new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = "h264" },
                        new MediaStream { Type = MediaStreamType.Audio, Index = 1, Codec = "aac" }
                    ]
                }
            });
        }

        public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
            => Task.FromResult(new List<TunerHostInfo>());

        public Task Validate(TunerHostInfo info) => Task.CompletedTask;
    }
}
