using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.LiveTv.Guide;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// A live TV setup for the acceptance tests, without the network: an M3U tuner and an XMLTV
/// guide, both local files, with four channels and programmes of every kind the
/// guide tells apart: news, sports, kids, movies and series episodes. One channel is marked
/// radio="true", which the M3U tuner ignores: all four are TV channels.
/// </summary>
/// <remarks>
/// The guide refresh keeps only programmes from an hour ago to seven days ahead, so the
/// programmes start at midnight UTC tomorrow: all of them are in the window whatever the time
/// of the run, and none is airing. Their dates differ from day to day and are masked in the
/// recordings; nothing else depends on the day.
/// </remarks>
internal sealed record LiveTvGuide(
    string TunerHostId,
    string ListingsProviderId,
    IReadOnlyDictionary<string, string> Channels,
    IReadOnlyDictionary<string, string> Programs,
    Guid UserId)
{
    private static readonly SemaphoreSlim _lock = new(1, 1);
    private static readonly Dictionary<AcceptanceApplicationFactory, LiveTvGuide> _guides = [];

    /// <summary>
    /// Gets the M3U playlist of the tuner.
    /// </summary>
    public const string M3u = """
        #EXTM3U
        #EXTINF:-1 tvg-id="news.acc" tvg-chno="1" tvg-name="Acceptance News" group-title="News",Acceptance News
        http://upstream.acceptance.test/live/news.ts
        #EXTINF:-1 tvg-id="movies.acc" tvg-chno="2" tvg-name="Acceptance Movies" group-title="Movies",Acceptance Movies
        http://upstream.acceptance.test/live/movies.ts
        #EXTINF:-1 tvg-id="kids.acc" tvg-chno="3" tvg-name="Acceptance Kids" group-title="Kids",Acceptance Kids
        http://upstream.acceptance.test/live/kids.ts
        #EXTINF:-1 tvg-id="radio.acc" tvg-chno="4" tvg-name="Acceptance Radio" radio="true",Acceptance Radio
        http://upstream.acceptance.test/live/radio.mp3
        """;

    /// <summary>
    /// Gets the server's live TV setup, creating it on first use.
    /// </summary>
    /// <param name="factory">The server.</param>
    /// <returns>The setup.</returns>
    public static async Task<LiveTvGuide> GetAsync(AcceptanceApplicationFactory factory)
    {
        await _lock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (!_guides.TryGetValue(factory, out var guide))
            {
                guide = await CreateAsync(factory);
                _guides[factory] = guide;
            }

            return guide;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Writes the M3U playlist and the XMLTV guide into the media folder.
    /// </summary>
    /// <param name="factory">The server.</param>
    /// <returns>The paths of the playlist and the guide.</returns>
    public static (string M3uPath, string XmlTvPath) WriteFiles(AcceptanceApplicationFactory factory)
    {
        var folder = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "livetv-" + Path.GetFileName(factory.Root));
        Directory.CreateDirectory(folder);
        var m3u = Path.Combine(folder, "channels.m3u");
        var xmltv = Path.Combine(folder, "guide.xml");
        File.WriteAllText(m3u, M3u.ReplaceLineEndings("\n") + "\n");
        File.WriteAllText(xmltv, XmlTv(DateTime.UtcNow.Date.AddDays(1)));
        return (m3u, xmltv);
    }

    /// <summary>
    /// Gets the JSON of a tuner host for the M3U playlist.
    /// </summary>
    /// <param name="path">The playlist's path.</param>
    /// <param name="name">The tuner's name.</param>
    /// <returns>The JSON.</returns>
    public static string TunerHostJson(string path, string name)
        => $$"""{"Type":"m3u","Url":{{JsonSerializer.Serialize(path)}},"FriendlyName":"{{name}}","ImportFavoritesOnly":false,"AllowHWTranscoding":false,"EnableStreamLooping":false,"TunerCount":2}""";

    /// <summary>
    /// Gets the JSON of an XMLTV listings provider.
    /// </summary>
    /// <param name="path">The guide's path.</param>
    /// <returns>The JSON.</returns>
    public static string ListingsProviderJson(string path)
        => $$"""{"Type":"xmltv","Path":{{JsonSerializer.Serialize(path)}},"EnableAllTuners":true,"MovieCategories":["Movie"],"KidsCategories":["Kids"],"NewsCategories":["News"],"SportsCategories":["Sports"]}""";

    /// <summary>
    /// Gets a string property of a JSON object.
    /// </summary>
    /// <param name="json">The JSON.</param>
    /// <param name="name">The property.</param>
    /// <returns>The value.</returns>
    public static string Property(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(name).GetString() ?? string.Empty;
    }

    private static async Task<LiveTvGuide> CreateAsync(AcceptanceApplicationFactory factory)
    {
        using var client = await factory.CreateAuthenticatedClientAsync();
        var (m3u, xmltv) = WriteFiles(factory);

        var tuner = await PostAsync(client, "/LiveTv/TunerHosts", TunerHostJson(m3u, "Acceptance tuner"));
        var provider = await PostAsync(client, "/LiveTv/ListingProviders?validateListings=true", ListingsProviderJson(xmltv));
        await factory.RunTaskAsync<RefreshGuideScheduledTask>();

        var admin = factory.Services.GetRequiredService<IUserManager>().GetUsers()
            .First(u => u.HasPermission(PermissionKind.IsAdministrator));
        var channels = await NamesToIdsAsync(client, $"/LiveTv/Channels?userId={admin.Id}");
        var programs = await NamesToIdsAsync(client, $"/LiveTv/Programs?userId={admin.Id}&sortBy=StartDate,SortName");
        Assert.Equal(4, channels.Count);
        Assert.NotEmpty(programs);

        return new LiveTvGuide(Property(tuner, "Id"), Property(provider, "Id"), channels, programs, admin.Id);
    }

    private static async Task<string> PostAsync(HttpClient client, string url, string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(url, content, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"POST {url}: {(int)response.StatusCode} {body}");
        return body;
    }

    private static async Task<Dictionary<string, string>> NamesToIdsAsync(HttpClient client, string url)
    {
        using var document = JsonDocument.Parse(await client.GetStringAsync(url, TestContext.Current.CancellationToken));
        // Episodes of a series share a name; the first one in the order asked for stands for it.
        return document.RootElement.GetProperty("Items").EnumerateArray()
            .Select(i => (Name: i.GetProperty("Name").GetString()!, Id: i.GetProperty("Id").GetString()!))
            .GroupBy(i => i.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
    }

    private static string XmlTv(DateTime day)
    {
        string Time(double hours) => day.AddHours(hours).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

        var programmes = new (string Channel, double Start, double Hours, string Body)[]
        {
            ("news.acc", 0, 1, """<title lang="en">Morning News</title><desc lang="en">The news of the morning.</desc><category lang="en">News</category><new />"""),
            ("news.acc", 1, 1, """<title lang="en">Weather Hour</title><category lang="en">News</category><previously-shown />"""),
            ("news.acc", 2, 2, """<title lang="en">Sports Tonight</title><desc lang="en">Live sports.</desc><category lang="en">Sports</category><live />"""),
            ("news.acc", 4, 1, """<title lang="en">Acceptance Report</title><sub-title lang="en">Episode Five</sub-title><desc lang="en">The fifth report.</desc><category lang="en">Series</category><episode-num system="xmltv_ns">0.4.</episode-num><episode-num system="onscreen">S01E05</episode-num>"""),
            ("news.acc", 28, 1, """<title lang="en">Acceptance Report</title><sub-title lang="en">Episode Six</sub-title><category lang="en">Series</category><episode-num system="xmltv_ns">0.5.</episode-num><premiere />"""),
            ("movies.acc", 0, 2, """<title lang="en">The Acceptance Movie</title><desc lang="en">A film about tests.</desc><credits><director>Dee Rector</director><actor role="Hero">Ann Actor</actor></credits><date>1999</date><category lang="en">Movie</category><category lang="en">Drama</category><rating system="MPAA"><value>PG-13</value></rating><star-rating><value>7.5/10</value></star-rating>"""),
            ("movies.acc", 2, 2, """<title lang="en">Sequel of Acceptance</title><date>2001</date><category lang="en">Movie</category><category lang="en">Action</category><premiere />"""),
            ("kids.acc", 0, 0.5, """<title lang="en">Cartoon Time</title><sub-title lang="en">The Start</sub-title><category lang="en">Kids</category><category lang="en">Series</category><episode-num system="xmltv_ns">1.1.</episode-num>"""),
            ("kids.acc", 0.5, 0.5, """<title lang="en">Cartoon Time</title><sub-title lang="en">The Middle</sub-title><category lang="en">Kids</category><category lang="en">Series</category><episode-num system="xmltv_ns">1.2.</episode-num>"""),
            ("radio.acc", 0, 3, """<title lang="en">Radio Show</title><desc lang="en">Music all morning.</desc><category lang="en">Music</category>"""),
        };

        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<tv generator-info-name=\"acceptance\">\n");
        foreach (var (id, name) in new[] { ("news.acc", "Acceptance News"), ("movies.acc", "Acceptance Movies"), ("kids.acc", "Acceptance Kids"), ("radio.acc", "Acceptance Radio") })
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <channel id=\"{id}\"><display-name lang=\"en\">{name}</display-name></channel>\n");
        }

        foreach (var (channel, start, hours, body) in programmes)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <programme start=\"{Time(start)}\" stop=\"{Time(start + hours)}\" channel=\"{channel}\">{body}</programme>\n");
        }

        return xml.Append("</tv>\n").ToString();
    }
}
