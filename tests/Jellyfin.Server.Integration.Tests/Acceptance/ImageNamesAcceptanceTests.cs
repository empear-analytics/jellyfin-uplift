using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Each name the server knows an image by next to the media, one item at a time: a movie, a
/// collection, a show and an album for each name a primary image may have, and movies, a show
/// and an album with the other kinds (logo, art, disc, banner, thumb, numbered backdrops),
/// in their own folders and in a folder shared by two movies. Recorded: the image types and
/// file names each item got from the scan.
/// </summary>
/// <remarks>
/// A class of its own, with libraries of its own that save metadata next to the media, and no
/// remote fetcher. The media are not real; the images are a one-pixel PNG. Where a name is
/// expected not to count (a plain name in a shared folder, a numbered backdrop after a gap of
/// three), the file is there all the same, so the recording shows it is passed over.
/// </remarks>
public sealed class ImageNamesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "ImageNames";

    // A 1x1 PNG.
    private static readonly byte[] _png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly AcceptanceApplicationFactory _factory;

    public ImageNamesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ImageNames_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "image-names-" + Path.GetFileName(_factory.Root));

        void Images(string folder, params string[] names)
        {
            foreach (var name in names)
            {
                OfflineLibraries.Write(root, $"{folder}/{name}.png", _png);
            }
        }

        // Movies: one name for the primary image each; then the other kinds.
        var year = 2001;
        foreach (var name in new[] { "poster", "folder", "cover", "default", "movie" })
        {
            var movie = $"Movie {name} ({year++})";
            OfflineLibraries.Write(root, $"movies/{movie}/{movie}.mkv");
            Images($"movies/{movie}", name);
        }

        OfflineLibraries.Write(root, "movies/Kinds One (2010)/Kinds One (2010).mkv");
        Images("movies/Kinds One (2010)", "clearlogo", "cdart", "thumb", "background", "background-1", "background-2", "art", "art-1", "backdrop", "backdrop1");
        OfflineLibraries.Write(root, "movies/Kinds Two (2011)/Kinds Two (2011).mkv");
        Images("movies/Kinds Two (2011)", "discart", "fanart", "fanart-1", "fanart-3", "fanart-7", "Kinds Two (2011)-fanart");

        // Two movies in one folder: only names that start with the movie's own name count.
        OfflineLibraries.Write(root, "movies/Shared/Mixed One (2012).mkv");
        OfflineLibraries.Write(root, "movies/Shared/Mixed Two (2013).mkv");
        Images("movies/Shared", "Mixed One (2012)-cover", "Mixed One (2012)-logo", "Mixed One (2012)-clearart", "Mixed One (2012)-banner", "Mixed One (2012)-landscape", "Mixed One (2012)-disc", "Mixed One (2012)-fanart", "Mixed One (2012)-fanart-1");
        Images("movies/Shared", "Mixed Two (2013)-movie", "Mixed Two (2013)-backdrop", "Mixed Two (2013)-backdrop1", "poster", "logo", "fanart");

        // Collections: one name for the primary image each, and disc art.
        foreach (var name in new[] { "poster", "folder", "cover", "default" })
        {
            Images($"movies/Set {name} [boxset]", name);
        }

        Images("movies/Set disc [boxset]", "cdart");

        // Shows: one name for the primary image each; season images kept in the show's folder.
        foreach (var name in new[] { "poster", "folder", "cover", "default", "show" })
        {
            OfflineLibraries.Write(root, $"shows/Show {name}/Season 01/Show {name} S01E01.mkv");
            Images($"shows/Show {name}", name);
        }

        OfflineLibraries.Write(root, "shows/Seasons/Season 01/Seasons S01E01.mkv");
        OfflineLibraries.Write(root, "shows/Seasons/Season 02/Seasons S02E01.mkv");
        OfflineLibraries.Write(root, "shows/Seasons/Specials/Seasons S00E01.mkv");
        Images("shows/Seasons", "season1-poster", "season01-fanart", "season01-landscape", "season02-banner", "season-specials-banner", "specials-poster");

        // Albums: one name for the cover each, and disc art.
        var track = 1;
        foreach (var name in new[] { "folder", "poster", "cover", "jacket", "default", "albumart", "cdart" })
        {
            var album = $"Album {name}";
            OfflineLibraries.Write(root, $"music/Band/{album}/01 - Track.flac", TaggedAudioAcceptanceTests.Flac([("TITLE", $"Track {track++}"), ("ARTIST", "Band"), ("ALBUMARTIST", "Band"), ("ALBUM", album)]));
            Images($"music/Band/{album}", name);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        foreach (var (name, type, folder) in new[] { ("Name Movies", "movies", "movies"), ("Name Shows", "tvshows", "shows"), ("Name Music", "music", "music") })
        {
            await OfflineLibraries.AddAsync(_factory, client, name, type, Path.Combine(root, folder), saveLocalMetadata: true);
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        foreach (var type in new[] { "Movie", "BoxSet", "Series", "Season", "MusicAlbum" })
        {
            var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes={type}&fields=Path&enableImages=false", token))!["Items"]!.AsArray()
                .OfType<JsonObject>()
                .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
                .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
                .ToList();
            recorder.Note($"-- {type}: {items.Count}");
            foreach (var item in items)
            {
                var images = JsonNode.Parse(await client.GetStringAsync($"/Items/{item["Id"]}/Images", token))!.AsArray()
                    .OfType<JsonObject>()
                    .Select(i => $"{i["ImageType"]} {Path.GetFileName(i["Path"]!.GetValue<string>())}");
                var name = type == "Season" ? $"{Path.GetFileName(Path.GetDirectoryName(item["Path"]!.GetValue<string>()))} / {item["Name"]}" : item["Name"]!.GetValue<string>();
                recorder.Note($"{name}: {string.Join(", ", images)}");
            }
        }

        recorder.Verify(Suite, "flow-image-names");
    }
}
