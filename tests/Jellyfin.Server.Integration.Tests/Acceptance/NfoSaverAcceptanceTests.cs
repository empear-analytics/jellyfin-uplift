using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for what the NFO saver writes beyond the basics: stream details, 3D formats,
/// the play state of the configured user, image paths with path substitution, and the provider
/// ids that have elements of their own.
/// </summary>
/// <remarks>
/// A class of its own, with offline libraries of its own that save NFO files. The streams of the
/// movie are set on the server, as the files are not real media. Set
/// JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed partial class NfoSaverAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NfoSaver";

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private const string Fields = "Path,Overview,Genres,Tags,Studios,People,ProviderIds,SortName,OriginalTitle,Taglines,ProductionLocations,CustomRating,OfficialRating,LockedFields,RemoteTrailers";

    private readonly AcceptanceApplicationFactory _factory;

    public NfoSaverAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SavedDetails_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", TestContext.Current.CancellationToken))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "nfo-saver-" + Path.GetFileName(_factory.Root));
        var png = Convert.FromBase64String(Png);

        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration/xbmcmetadata", JsonSerializer.Serialize(new
        {
            UserId = user,
            ReleaseDateFormat = "yyyy-MM-dd",
            SaveImagePathsInNfo = true,
            EnablePathSubstitution = true,
            EnableExtraThumbsDuplication = true
        }));
        var system = JsonNode.Parse(await client.GetStringAsync("/System/Configuration", TestContext.Current.CancellationToken))!.AsObject();
        system["PathSubstitutions"] = new JsonArray(new JsonObject { ["From"] = root, ["To"] = "smb://nas/media" });
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration", system.ToJsonString());

        OfflineLibraries.Write(root, "movies/Saved (2010)/Saved (2010).mkv");
        OfflineLibraries.Write(root, "movies/Saved (2010)/poster.png", png);
        OfflineLibraries.Write(root, "movies/Saved (2010)/fanart.png", png);
        OfflineLibraries.Write(root, "movies/Half (2011)/Half (2011).3d.hsbs.mkv");
        OfflineLibraries.Write(root, "movies/Full (2012)/Full (2012).3d.ftab.mkv");
        OfflineLibraries.Write(root, "movies/Mvc (2013)/Mvc (2013).3d.mvc.mkv");
        OfflineLibraries.Write(root, "shows/Saved Show/Season 1/Saved Show S01E01.mkv");
        OfflineLibraries.Write(root, "music/Saved Band/Saved Album/01 - Saved Song.mp3");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Saver Movies", "movies", Path.Combine(root, "movies"), saveNfo: true);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Saver Shows", "tvshows", Path.Combine(root, "shows"), saveNfo: true);
        await OfflineLibraries.AddAsync(_factory, client, "Nfo Saver Music", "music", Path.Combine(root, "music"), saveNfo: true);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await SeriesNames.SettleAsync(_factory, client, user, root, "smb://nas/media");

        async Task<JsonObject> Find(string type, string prefix)
        {
            var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&fields=Path", TestContext.Current.CancellationToken))!["Items"]!.AsArray();
            var found = items.FirstOrDefault(i => i!["Name"]!.GetValue<string>().StartsWith(prefix, StringComparison.Ordinal) && i["Path"]!.GetValue<string>().StartsWith("smb://nas/media", StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"No {type} {prefix} in: " + string.Join(", ", items.Select(i => i!["Name"] + " @ " + i["Path"])));
            var id = found["Id"]!.GetValue<string>();
            return JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}&fields={Fields}", TestContext.Current.CancellationToken))!.AsObject();
        }

        async Task Edit(JsonObject item, string nfo, Action<JsonObject> change)
        {
            change(item);
            await recorder.SendAsync(HttpMethod.Post, $"/Items/{item["Id"]}", item.ToJsonString());
            await NoteFileAsync(recorder, root, nfo);
        }

        recorder.Note("-- a movie with streams, artwork, play state and every field");
        var saved = await Find("Movie", "Saved");
        _factory.Services.GetRequiredService<IMediaStreamRepository>().SaveMediaStreams(
            Guid.Parse(saved["Id"]!.GetValue<string>()),
            [
                new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "mpeg4", CodecTag = "XVID", BitRate = 2000000, Width = 1280, Height = 720, AspectRatio = "16:9", RealFrameRate = 23.976f, IsInterlaced = true, IsDefault = true, Language = "eng" },
                new MediaStream { Index = 1, Type = MediaStreamType.Video, Codec = "mpeg4", CodecTag = "DX50 divx", Width = 640, Height = 360 },
                new MediaStream { Index = 2, Type = MediaStreamType.Audio, Codec = "ac3", Channels = 6, SampleRate = 48000, BitRate = 448000, Language = "fre", IsDefault = true, IsOriginal = true },
                new MediaStream { Index = 3, Type = MediaStreamType.Subtitle, Codec = "srt", Language = "eng\u0001", IsForced = true },
                new MediaStream { Index = 4, Type = MediaStreamType.EmbeddedImage, Codec = "png" }
            ],
            CancellationToken.None);
        await recorder.SendAsync(HttpMethod.Post, $"/UserPlayedItems/{saved["Id"]}?userId={user}&datePlayed=2020-01-02T03:04:05Z");
        await recorder.SendAsync(HttpMethod.Post, $"/UserFavoriteItems/{saved["Id"]}?userId={user}");
        await Edit(saved, "movies/Saved (2010)/movie.nfo", m =>
        {
            m["OriginalTitle"] = "Sauvé";
            m["ForcedSortName"] = "Saved, The";
            m["CustomRating"] = "Grown-ups";
            m["CommunityRating"] = 7.5;
            m["CriticRating"] = 88;
            m["RunTimeTicks"] = 61234567890L;
            m["ProductionLocations"] = new JsonArray("France", "Belgium");
            m["PreferredMetadataLanguage"] = "fr";
            m["PreferredMetadataCountryCode"] = "FR";
            m["RemoteTrailers"] = new JsonArray(new JsonObject { ["Url"] = "https://www.youtube.com/watch?v=abc123" }, new JsonObject { ["Url"] = "https://trailers.example.org/t.mp4" });
            m["ProviderIds"] = new JsonObject { ["Imdb"] = "tt0000100", ["Tmdb"] = "100", ["TmdbCollection"] = "1000", ["Custom"] = "c-100" };
            m["People"] = new JsonArray(
                new JsonObject { ["Name"] = "Ann Actor", ["Role"] = "Lead", ["Type"] = "Actor" },
                new JsonObject { ["Name"] = "Gus Guest", ["Type"] = "GuestStar" },
                new JsonObject { ["Name"] = "Wri Ter", ["Type"] = "Writer" },
                new JsonObject { ["Name"] = "Pro Ducer", ["Type"] = "Producer" });
        });

        recorder.Note("-- 3D movies");
        foreach (var (name, folder, file) in new[] { ("Half", "Half (2011)", "movie.nfo"), ("Full", "Full (2012)", "movie.nfo"), ("Mvc", "Mvc (2013)", "movie.nfo") })
        {
            var movie = await Find("Movie", name);
            await Edit(movie, $"movies/{folder}/{file}", m => m["Overview"] = "In 3D.");
        }

        recorder.Note("-- a series, an episode, an artist and an album with ids of their own");
        await Edit(await Find("Series", "Saved Show"), "shows/Saved Show/tvshow.nfo", s =>
        {
            s["ProviderIds"] = new JsonObject { ["Tvdb"] = "200", ["Zap2It"] = "EP000200", ["Imdb"] = "tt0000200" };
            s["PremiereDate"] = "2015-01-02T00:00:00.0000000Z";
            s["EndDate"] = "2016-01-02T00:00:00.0000000Z";
        });
        await Edit(await Find("Episode", "Saved Show"), "shows/Saved Show/Season 1/Saved Show S01E01.nfo", e =>
        {
            e["Overview"] = "An episode.";
            e["PremiereDate"] = "2015-01-02T00:00:00.0000000Z";
        });
        await Edit(await Find("MusicArtist", "Saved Band"), "music/Saved Band/artist.nfo", a =>
        {
            a["ProviderIds"] = new JsonObject { ["AudioDbArtist"] = "300", ["MusicBrainzArtist"] = "mb-300" };
            a["PremiereDate"] = "1990-01-01T00:00:00.0000000Z";
            a["Tags"] = new JsonArray("loud");
            a["Genres"] = new JsonArray("Rock");
        });
        await Edit(await Find("MusicAlbum", "Saved Album"), "music/Saved Band/Saved Album/album.nfo", a =>
        {
            a["ProviderIds"] = new JsonObject { ["AudioDbAlbum"] = "400", ["MusicBrainzAlbumArtist"] = "mb-aa-400", ["MusicBrainzReleaseGroup"] = "mb-rg-400" };
            a["CriticRating"] = 70;
        });

        recorder.Verify(Suite, "flow-saved-details");
    }

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}")]
    private static partial Regex NfoTimePattern();

    private static async Task NoteFileAsync(HttpRecorder recorder, string root, string relative)
    {
        var path = Path.Combine(root, relative);
        var text = File.Exists(path) ? await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken) : "(no file)";
        recorder.Note($"-- {relative}:\n{NfoTimePattern().Replace(text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd(), "<time>")}");
    }
}
