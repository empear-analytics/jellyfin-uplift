using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The NFO files and artwork saved with recordings of guide programmes that were edited before
/// they were recorded: a film given an original title, a tagline, a critic rating, provider ids
/// (IMDb, TMDb, TVDB and a TMDb collection), a director, a writer named twice in different case,
/// an actor and an uploaded logo; an episode given provider ids; and a programme left as the
/// guide made it. With recording NFO files and images on, each is recorded until it ends.
/// Recorded: the files written, the NFO files, and the sizes of the images.
/// </summary>
/// <remarks>
/// <see cref="RecordingArtworkAcceptanceTests"/> covers the artwork and NFO files of programmes
/// as the guide alone describes them.
/// </remarks>
public sealed class RecordingEditedProgramAcceptanceTests : IClassFixture<RecordingEditedProgramAcceptanceTests.EditedTunerFactory>
{
    private const string Suite = "RecordingEditedProgram";

    private static readonly (string Id, string Name, string Number, string Programme)[] _channels =
    [
        ("edit.movie", "Edit Movie", "51", $"""<title lang="en">Painted Film</title><desc lang="en">A film in colour.</desc><category lang="en">Movie</category><icon src="{UpstreamStub.FilesUrl}edit-poster.png" /><image type="backdrop">{UpstreamStub.FilesUrl}edit-backdrop.png</image>"""),
        ("edit.series", "Edit Series", "52", $"""<title lang="en">Painted Show</title><sub-title lang="en">First Stroke</sub-title><category lang="en">Series</category><category lang="en">Arts</category><episode-num system="xmltv_ns">0.2.</episode-num><image type="still">{UpstreamStub.FilesUrl}edit-still.png</image>"""),
        ("edit.plain", "Edit Plain", "53", """<title lang="en">Bare Programme</title>"""),
    ];

    private readonly EditedTunerFactory _factory;

    public RecordingEditedProgramAcceptanceTests(EditedTunerFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RecordingEditedProgram_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        foreach (var (id, _, _, _) in _channels)
        {
            UpstreamStub.Files[id + ".ts"] = (Encoding.ASCII.GetBytes($"G transport stream of {id} "), "video/mp2t");
        }

        UpstreamStub.Files["edit-poster.png"] = (Png(200, 300), "image/png");
        UpstreamStub.Files["edit-backdrop.png"] = (Png(640, 360), "image/png");
        UpstreamStub.Files["edit-still.png"] = (Png(320, 180), "image/png");

        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "recordingedited-" + Path.GetFileName(_factory.Root));
        var recordings = Path.Combine(folder, "recordings");
        Directory.CreateDirectory(recordings);

        var options = JsonNode.Parse(await client.GetStringAsync("/System/Configuration/livetv", token))!.AsObject();
        options["RecordingPath"] = recordings;
        options["MovieRecordingPath"] = string.Empty;
        options["SeriesRecordingPath"] = string.Empty;
        options["EnableRecordingSubfolders"] = false;
        options["SaveRecordingNFO"] = true;
        options["SaveRecordingImages"] = true;
        using (var response = await client.PostAsync(new Uri("/System/Configuration/livetv", UriKind.Relative), new StringContent(options.ToJsonString(), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"recording folder, NFO files and images on: {(int)response.StatusCode}");
        }

        var guide = Path.Combine(folder, "guide.xml");
        await File.WriteAllTextAsync(guide, XmlTv(DateTime.UtcNow), token);
        using (var response = await client.PostAsync(new Uri("/LiveTv/ListingProviders?validateListings=true", UriKind.Relative), new StringContent(LiveTvGuide.ListingsProviderJson(guide), Encoding.UTF8, "application/json"), token))
        {
            recorder.Note($"listings: {(int)response.StatusCode}");
        }

        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        var airing = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Programs?userId={user}&isAiring=true", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(p => p["Name"]!.GetValue<string>() is "Painted Film" or "Painted Show" or "Bare Programme")
            .OrderBy(p => p["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note("airing: " + string.Join(", ", airing.Select(p => $"{p["Name"]} (movie {p["IsMovie"]}, series {p["IsSeries"]})")));

        async Task EditAsync(string id, Action<JsonObject> change)
        {
            var item = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}/Items/{id}", token))!.AsObject();
            change(item);
            using var response = await client.PostAsync(new Uri($"/Items/{id}", UriKind.Relative), new StringContent(item.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"{item["Name"]} edited: {(int)response.StatusCode}");
        }

        var film = airing.First(p => p["Name"]!.GetValue<string>() == "Painted Film")["Id"]!.GetValue<string>();
        await EditAsync(film, item =>
        {
            item["OriginalTitle"] = "Film Peint";
            item["Taglines"] = new JsonArray("Every frame a brushstroke.");
            item["PremiereDate"] = "2004-03-15T12:00:00.0000000Z";
            item["CriticRating"] = 88;
            item["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0000042", ["Tmdb"] = "4242", ["Tvdb"] = "424242", ["TmdbCollection"] = "777" };
            item["People"] = new JsonArray(
                new JsonObject { ["Name"] = "Dee Rector", ["Type"] = "Director" },
                new JsonObject { ["Name"] = "Wren Writer", ["Type"] = "Writer" },
                new JsonObject { ["Name"] = "wren writer", ["Type"] = "Writer" },
                new JsonObject { ["Name"] = "Ann Actor", ["Type"] = "Actor", ["Role"] = "Painter" });
        });
        using (var logo = new StringContent(Convert.ToBase64String(Png(400, 100)), Encoding.ASCII, "image/png"))
        using (var response = await client.PostAsync(new Uri($"/Items/{film}/Images/Logo", UriKind.Relative), logo, token))
        {
            recorder.Note($"Painted Film given a logo: {(int)response.StatusCode}");
        }

        var people = JsonNode.Parse(await client.GetStringAsync($"/Users/{user}/Items/{film}?fields=People", token))!["People"]?.AsArray() ?? [];
        recorder.Note($"Painted Film's people after the edit: {(people.Count == 0 ? "none" : string.Join(", ", people.Select(p => $"{p!["Name"]} ({p["Type"]})")))}");

        var show = airing.First(p => p["Name"]!.GetValue<string>() == "Painted Show")["Id"]!.GetValue<string>();
        await EditAsync(show, item => item["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0000043", ["Tvdb"] = "434343", ["Tmdb"] = "4343", ["Zap2It"] = "EP0043" });

        foreach (var program in airing)
        {
            var defaults = JsonNode.Parse(await client.GetStringAsync($"/LiveTv/Timers/Defaults?programId={program["Id"]}", token))!;
            defaults["PrePaddingSeconds"] = 0;
            defaults["PostPaddingSeconds"] = 0;
            using var response = await client.PostAsync(new Uri("/LiveTv/Timers", UriKind.Relative), new StringContent(defaults.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"timer for {program["Name"]}: {(int)response.StatusCode}");
        }

        // Wait until every timer has gone: a finished recording's timer is removed.
        JsonArray timers = [];
        for (var attempt = 0; attempt < 900; attempt++)
        {
            timers = JsonNode.Parse(await client.GetStringAsync("/LiveTv/Timers", token))!["Items"]!.AsArray();
            if (timers.Count == 0)
            {
                break;
            }

            await Task.Delay(100, token);
        }

        recorder.Note("timers left: " + string.Join(", ", timers.Select(t => $"{t!["Name"]}={t["Status"]}").Order(StringComparer.Ordinal)));
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        static string Dates(string text)
            => System.Text.RegularExpressions.Regex.Replace(text, @"\d{4}[-_]\d{2}[-_]\d{2}([ T_]\d{2}[:_]\d{2}([:_]\d{2})?)?", "<date>");

        recorder.Note("-- files after recording");
        var files = Directory.GetFiles(recordings, "*", SearchOption.AllDirectories)
            .Select(f => (Path: f, Shown: Dates(Path.GetRelativePath(recordings, f).Replace('\\', '/'))))
            .OrderBy(f => f.Shown, StringComparer.Ordinal);
        foreach (var (path, shown) in files)
        {
            if (shown.EndsWith(".png", StringComparison.Ordinal) || shown.EndsWith(".jpg", StringComparison.Ordinal) || shown.EndsWith(".webp", StringComparison.Ordinal))
            {
                using var codec = SKCodec.Create(path);
                recorder.Note($"{shown}: {(codec is null ? "not an image" : $"{codec.Info.Width}x{codec.Info.Height}")}");
            }
            else
            {
                recorder.Note(shown);
            }

            if (shown.EndsWith(".nfo", StringComparison.Ordinal))
            {
                recorder.Note(Dates(await File.ReadAllTextAsync(path, token)).ReplaceLineEndings("\n").TrimEnd());
            }
        }

        recorder.Verify(Suite, "flow-recording-edited-program");
    }

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Goldenrod);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static string XmlTv(DateTime now)
    {
        string Time(double seconds) => now.AddSeconds(seconds).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name, _, _) in _channels)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        foreach (var (id, _, _, programme) in _channels)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(-600)}\" stop=\"{Time(30)}\" channel=\"{id}\">{programme}</programme>\n");
        }

        return xml.Append("</tv>\n").ToString();
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server with the suite's tuner.
    /// </summary>
    public sealed class EditedTunerFactory : AcceptanceApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<ITunerHost, EditedTuner>());
        }
    }
#pragma warning restore CA1034

    /// <summary>
    /// A tuner whose channels stream the upstream stub's files.
    /// </summary>
    internal sealed class EditedTuner : ITunerHost
    {
        public string Name => "Edited Tuner";

        public string Type => "acceptance-edited";

        public bool IsSupported => true;

        public Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
            => Task.FromResult(_channels.Select(c => new ChannelInfo
            {
                Id = "edittuner_" + c.Id,
                Name = c.Name,
                Number = c.Number,
                TunerChannelId = c.Id,
                ChannelType = ChannelType.TV,
                Path = UpstreamStub.FilesUrl + c.Id + ".ts",
                TunerHostId = "edit-tuner"
            }).ToList());

        public Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
            => Task.FromException<ILiveStream>(new FileNotFoundException("The edited tuner opens no streams"));

        public Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
        {
            var channel = _channels.FirstOrDefault(c => "edittuner_" + c.Id == channelId);
            if (channel.Id is null)
            {
                return Task.FromResult(new List<MediaSourceInfo>());
            }

            return Task.FromResult(new List<MediaSourceInfo>
            {
                new()
                {
                    Id = "source-" + channel.Id,
                    Path = UpstreamStub.FilesUrl + channel.Id + ".ts",
                    Protocol = MediaProtocol.Http,
                    Container = "ts",
                    RequiresOpening = false,
                    IsInfiniteStream = true,
                    SupportsProbing = false,
                    SupportsDirectPlay = false,
                    SupportsDirectStream = true,
                    MediaStreams =
                    [
                        new MediaStream { Type = MediaStreamType.Video, Index = 0, Codec = "mpeg2video" },
                        new MediaStream { Type = MediaStreamType.Audio, Index = 1, Codec = "mp2" }
                    ]
                }
            });
        }

        public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
            => Task.FromResult(new List<TunerHostInfo>());

        public Task Validate(TunerHostInfo info) => Task.CompletedTask;
    }
}
