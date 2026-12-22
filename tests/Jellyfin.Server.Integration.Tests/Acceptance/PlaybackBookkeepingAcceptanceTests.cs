using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What playback reports keep for each user: the audio and subtitle tracks chosen, for a user who
/// remembers both (Remy), neither (Nora, who first remembered both), and subtitles only (Sami);
/// whether a report at the start of a movie or further in, without a playback start (which marks
/// it last played by itself), marks it last played; and a version of
/// a movie played to the end, which marks its other version played. Recorded: after each report,
/// the user's position, played state and whether a last played date is set, and the track indexes
/// stored for the user.
/// </summary>
/// <remarks>
/// A class of its own, with movies of its own an hour long (the run time is set in process, as the
/// files are no real media). The stored track indexes are read from the database.
/// </remarks>
public sealed class PlaybackBookkeepingAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "PlaybackBookkeeping";

    private const string Client = "Bookkeeping Client";

    private static readonly long _hour = TimeSpan.FromHours(1).Ticks;

    private readonly AcceptanceApplicationFactory _factory;

    public PlaybackBookkeepingAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PlaybackBookkeeping_MatchRecording()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "playback-bookkeeping-" + Path.GetFileName(_factory.Root));
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var dbProvider = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        foreach (var name in new[] { "Alpha (2001)", "Beta (2002)", "Gamma (2003)" })
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
        }

        OfflineLibraries.Write(root, "Twin (2020)/Twin (2020) - 1080p.mkv");
        OfflineLibraries.Write(root, "Twin (2020)/Twin (2020) - 720p.mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, admin, "Bookkeeping Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var videos = libraryManager.GetItemList(new InternalItemsQuery { Recursive = true, IsFolder = false, IncludeOwnedItems = true })
            .OfType<Video>()
            .Where(v => v.Path?.StartsWith(root, StringComparison.Ordinal) == true)
            .ToList();
        foreach (var video in videos)
        {
            video.RunTimeTicks = _hour;
            await video.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None);
        }

        Guid Movie(string file) => videos.First(v => Path.GetFileName(v.Path) == file).Id;
        var alpha = Movie("Alpha (2001).mkv");
        var beta = Movie("Beta (2002).mkv");
        var gamma = Movie("Gamma (2003).mkv");
        var twin1080 = Movie("Twin (2020) - 1080p.mkv");
        var twin720 = Movie("Twin (2020) - 720p.mkv");
        var primaryTwin = videos.First(v => (v.Id.Equals(twin1080) || v.Id.Equals(twin720)) && !v.PrimaryVersionId.HasValue).Id;
        var otherTwin = primaryTwin.Equals(twin1080) ? twin720 : twin1080;
        recorder.Note($"Twin's primary version: {(primaryTwin.Equals(twin1080) ? "1080p" : "720p")}");

        var (remyClient, remy) = await SignInAsync(admin, "Remy", "bk-remy");
        using var remyHttp = remyClient;
        var (noraClient, nora) = await SignInAsync(admin, "Nora", "bk-nora");
        using var noraHttp = noraClient;
        var (samiClient, sami) = await SignInAsync(admin, "Sami", "bk-sami");
        using var samiHttp = samiClient;
        await SetRememberAsync(admin, sami, audio: false, subtitles: true);

        async Task ReportAsync(string who, HttpClient client, Guid userId, Guid item, string label, object report)
        {
            using var response = await client.PostAsync(new Uri("/Sessions/Playing/Progress", UriKind.Relative), new StringContent(JsonSerializer.Serialize(report), Encoding.UTF8, "application/json"), token);
            recorder.Note($"{who}, {label}: {(int)response.StatusCode}; {await StateAsync(userId, item)}");
        }

        async Task StartAsync(HttpClient client, Guid item)
        {
            using var response = await client.PostAsync(new Uri("/Sessions/Playing", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { ItemId = item, PlaySessionId = "bk-" + item.ToString("N")[..8], PositionTicks = 0 }), Encoding.UTF8, "application/json"), token);
            response.EnsureSuccessStatusCode();
        }

        async Task<string> StateAsync(Guid userId, Guid item)
        {
            var data = JsonNode.Parse(await admin.GetStringAsync($"/Users/{userId:N}/Items/{item:N}", token))!["UserData"]!;
            var minutes = data["PlaybackPositionTicks"]!.GetValue<long>() / TimeSpan.TicksPerMinute;
            var db = await dbProvider.CreateDbContextAsync(token);
            await using (db)
            {
                var stored = await db.UserData.AsNoTracking().Where(u => u.UserId.Equals(userId) && u.ItemId.Equals(item)).Select(u => new { u.AudioStreamIndex, u.SubtitleStreamIndex }).ToListAsync(token);
                var tracks = stored.Count == 0 ? "no row" : string.Join(" / ", stored.Select(s => $"audio {s.AudioStreamIndex?.ToString(CultureInfo.InvariantCulture) ?? "-"}, subtitles {s.SubtitleStreamIndex?.ToString(CultureInfo.InvariantCulture) ?? "-"}"));
                return string.Create(CultureInfo.InvariantCulture, $"at {minutes} min, played {data["Played"]}, last played {(data["LastPlayedDate"] is null ? "not set" : "set")}, stored {tracks}");
            }
        }

        recorder.Note("-- Remy remembers audio and subtitles");
        await StartAsync(remyHttp, alpha);
        await ReportAsync("Remy", remyHttp, remy, alpha, "tracks 2 and 3, at the start", new { ItemId = alpha, PositionTicks = 0L, AudioStreamIndex = 2, SubtitleStreamIndex = 3 });
        await ReportAsync("Remy", remyHttp, remy, alpha, "the same tracks, no position", new { ItemId = alpha, AudioStreamIndex = 2, SubtitleStreamIndex = 3 });
        await ReportAsync("Remy", remyHttp, remy, alpha, "audio 1 only, no position", new { ItemId = alpha, AudioStreamIndex = 1 });
        await ReportAsync("Remy", remyHttp, remy, alpha, "subtitles 4 only, no position", new { ItemId = alpha, SubtitleStreamIndex = 4 });
        await ReportAsync("Remy", remyHttp, remy, alpha, "at 10 minutes", new { ItemId = alpha, PositionTicks = 10 * TimeSpan.TicksPerMinute });

        recorder.Note("-- the start of a movie, and further in, reported without a playback start");
        await ReportAsync("Remy", remyHttp, remy, beta, "at the start, no tracks", new { ItemId = beta, PositionTicks = 0L });
        await ReportAsync("Remy", remyHttp, remy, gamma, "at 20 minutes, no tracks", new { ItemId = gamma, PositionTicks = 20 * TimeSpan.TicksPerMinute });

        recorder.Note("-- Nora remembers both, then neither");
        await StartAsync(noraHttp, alpha);
        await ReportAsync("Nora", noraHttp, nora, alpha, "tracks 2 and 3", new { ItemId = alpha, AudioStreamIndex = 2, SubtitleStreamIndex = 3 });
        await SetRememberAsync(admin, nora, audio: false, subtitles: false);
        await ReportAsync("Nora", noraHttp, nora, alpha, "no tracks, no position", new { ItemId = alpha });
        await ReportAsync("Nora", noraHttp, nora, alpha, "tracks 1 and 2 again", new { ItemId = alpha, AudioStreamIndex = 1, SubtitleStreamIndex = 2 });

        recorder.Note("-- Sami remembers subtitles only");
        await StartAsync(samiHttp, alpha);
        await ReportAsync("Sami", samiHttp, sami, alpha, "subtitles 3 only", new { ItemId = alpha, SubtitleStreamIndex = 3 });
        await ReportAsync("Sami", samiHttp, sami, alpha, "audio 2 and subtitles 5", new { ItemId = alpha, AudioStreamIndex = 2, SubtitleStreamIndex = 5 });

        recorder.Note("-- one version of Twin played to the end");
        await StartAsync(remyHttp, primaryTwin);
        await ReportAsync("Remy", remyHttp, remy, primaryTwin, "the primary version at 58 minutes", new { ItemId = primaryTwin, PositionTicks = 58 * TimeSpan.TicksPerMinute });
        recorder.Note($"Remy, the other version: {await StateAsync(remy, otherTwin)}");

        recorder.Verify(Suite, "flow-playback-bookkeeping");
    }

    private static async Task SetRememberAsync(HttpClient admin, Guid userId, bool audio, bool subtitles)
    {
        var token = TestContext.Current.CancellationToken;
        var configuration = JsonNode.Parse(await admin.GetStringAsync($"/Users/{userId:N}", token))!["Configuration"]!.AsObject();
        configuration["RememberAudioSelections"] = audio;
        configuration["RememberSubtitleSelections"] = subtitles;
        using var response = await admin.PostAsync(new Uri($"/Users/{userId:N}/Configuration", UriKind.Relative), new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"), token);
        response.EnsureSuccessStatusCode();
    }

    private async Task<(HttpClient Client, Guid UserId)> SignInAsync(HttpClient admin, string name, string deviceId)
    {
        var token = TestContext.Current.CancellationToken;
        using var created = await admin.PostAsync(new Uri("/Users/New", UriKind.Relative), new StringContent(JsonSerializer.Serialize(new { Name = name, Password = name + "-secret" }), Encoding.UTF8, "application/json"), token);
        var userId = Guid.Parse(JsonNode.Parse(await created.Content.ReadAsStringAsync(token))!["Id"]!.GetValue<string>());
        var header = $"MediaBrowser Client=\"{Client}\", DeviceId=\"{deviceId}\", Device=\"{name}%27s%20device\", Version=\"1.0\"";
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
}
