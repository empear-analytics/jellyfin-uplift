using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// How a scan reads discs and 3D videos in movie, show and home video libraries: disc folders
/// (VIDEO_TS with and without VOB files, BDMV, VIDEO_TS.IFO next to the VOB files), disc images
/// named after DVD or Blu-ray and one that is not a disc image at all, placeholder files for each
/// stub type, and 3D videos under the Kodi and the Media Browser naming. Each item's type, video
/// type, image type, 3D format and placeholder flag are listed.
/// </summary>
public sealed class DiscFormatAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "DiscFormats";

    private static readonly string[] _movieFiles =
    [
        "Dvd Image (2001)/Dvd Image (2001).iso",
        "Bluray Image (2002)/Bluray Image (2002).iso",
        "Plain Image (2003)/Plain Image (2003).iso",
        "Old Image (2004)/Old Image (2004).img",
        "Stub One (2005)/Stub One (2005).dvd.disc",
        "Stub Two (2006)/Stub Two (2006).bd50.disc",
        "Stub Three (2007)/Stub Three (2007).hddvd.disc",
        "Stub Four (2008)/Stub Four (2008).vhs.disc",
        "Stub Five (2009)/Stub Five (2009).HDTV.disc",
        "Stub Six (2010)/Stub Six (2010).disc",
        "Full Side (2011)/Full Side (2011).fsbs.mkv",
        "Full Top (2012)/Full Top (2012).ftab.mkv",
        "Kodi Side (2013)/Kodi Side (2013).3d.sbs.mkv",
        "Kodi Top (2014)/Kodi Top (2014).3d.tab.mkv",
        "Kodi Half Top (2015)/Kodi Half Top (2015).3d.htab.mkv",
        "Side Three (2016)/Side Three (2016).sbs3d.mkv",
        "Plain Side (2017)/Plain Side (2017).sbs.mkv",
        "Plain Top (2018)/Plain Top (2018).tab.mkv",
        "Multi View (2019)/Multi View (2019).mvc.mkv",
        "Not Three (2020)/Not Three (2020).3d.mkv",
    ];

    private static readonly string[] _showFiles =
    [
        "Disc Show/Season 01/Disc Show S01E01/VIDEO_TS/VTS_01_1.VOB",
        "Disc Show/Season 01/Disc Show S01E02/BDMV/index.bdmv",
        "Disc Show/Season 01/Disc Show S01E03/VIDEO_TS.IFO",
        "Disc Show/Season 01/Disc Show S01E03/VTS_01_1.VOB",
        "Disc Show/Season 01/Disc Show S01E04/VIDEO_TS/VIDEO_TS.IFO",
        "Disc Show/Season 01/Disc Show S01E05.iso",
        "Disc Show/Season 01/Disc Show S01E06.3d.hsbs.mkv",
        "Disc Show/Season 01/Disc Show S01E07.dvd.disc",
    ];

    private static readonly string[] _homeFiles =
    [
        "Holiday/VIDEO_TS/VTS_01_1.VOB",
        "Holiday/VIDEO_TS/VIDEO_TS.IFO",
        "Wedding/BDMV/index.bdmv",
        "Party/VIDEO_TS.IFO",
        "Party/VTS_01_1.VOB",
        "Trip.3d.htab.mkv",
        "Picnic.fsbs.mkv",
        "Birthday bluray.iso",
        "Garden.iso",
        "Lake.dvd.disc",
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public DiscFormatAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DiscFormats_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        OfflineLibraries.DisableRemoteFetchers(_factory);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "discformats-" + Path.GetFileName(_factory.Root));
        foreach (var (folder, files) in new[] { ("movies", _movieFiles), ("shows", _showFiles), ("home", _homeFiles) })
        {
            foreach (var file in files)
            {
                OfflineLibraries.Write(Path.Combine(root, folder), file);
            }
        }

        await OfflineLibraries.AddAsync(_factory, client, "Disc Movies", "movies", Path.Combine(root, "movies"));
        await OfflineLibraries.AddAsync(_factory, client, "Disc Shows", "tvshows", Path.Combine(root, "shows"));
        await OfflineLibraries.AddAsync(_factory, client, "Disc Home", "homevideos", Path.Combine(root, "home"));
        await _factory.ScanLibraryAsync();

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&isFolder=false&fields=Path", token))!["Items"]!.AsArray();
        var lines = items
            .Where(i => i!["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .Select(i =>
            {
                var path = Path.GetRelativePath(root, i!["Path"]!.GetValue<string>()).Replace('\\', '/');
                var flags = string.Join(
                    ", ",
                    new[] { "VideoType", "IsoType", "Video3DFormat" }.Where(f => i[f] is not null).Select(f => $"{f} {i[f]}")
                        .Concat(i["IsPlaceHolder"]?.GetValue<bool>() == true ? ["placeholder"] : Array.Empty<string>()));
                return $"{path}: {i["Type"]} \"{i["Name"]}\"{(flags.Length == 0 ? string.Empty : " - " + flags)}";
            })
            .Order(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            recorder.Note(line);
        }

        foreach (var (title, filter) in new[] { ("3D", "is3D=true"), ("not 3D", "is3D=false"), ("placeholders", "isPlaceHolder=true"), ("disc folders", "videoTypes=Dvd,BluRay"), ("images", "videoTypes=Iso") })
        {
            var found = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie,Episode,Video&{filter}&fields=Path", token))!["Items"]!.AsArray()
                .Where(f => f!["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true);
            recorder.Note($"-- {title}: {string.Join(", ", found.Select(f => f!["Name"]!.GetValue<string>()).Order(StringComparer.Ordinal))}");
        }

        recorder.Verify(Suite, "flow-disc-formats");
    }
}
