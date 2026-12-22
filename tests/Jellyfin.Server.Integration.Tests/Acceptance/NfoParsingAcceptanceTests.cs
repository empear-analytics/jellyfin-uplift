using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.XbmcMetadata.Parsers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the NFO parser makes of one element at a time, read straight from small NFO files: years
/// and community ratings at the edges of what is taken, critic ratings that are not numbers, an
/// empty aspect ratio, locked fields that are blank, trailer links in both YouTube forms, unique
/// ids and provider id elements, artwork given as files (twice for one type, missing, not a path)
/// and as links, links after the XML for a movie and for a plain video, a file that is only a
/// link, truncated files and files with empty elements before others, an XML declaration before
/// a season's root; and the play state an NFO gives a movie that has an id, for the user the NFO
/// options name, for a user that does not exist, and for no user. Recorded: per file, the fields
/// the parser set.
/// </summary>
/// <remarks>
/// A scan parses an NFO into a new item that has no id yet, so it cannot keep a play state; the
/// parser is called here in process on items that have one, as a refresh of a known item does.
/// </remarks>
public sealed class NfoParsingAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "NfoParsing";

    private readonly AcceptanceApplicationFactory _factory;

    public NfoParsingAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NfoParsing_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var folder = Path.Combine(_factory.Root, "nfo-parsing");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "poster.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(folder, "other-poster.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(folder, "backdrop.jpg"), [1, 2, 3]);

        var services = _factory.Services;
        var directoryService = new DirectoryService(services.GetRequiredService<IFileSystem>());
        var movieParser = new MovieNfoParser(NullLogger.Instance, services.GetRequiredService<IConfigurationManager>(), services.GetRequiredService<IProviderManager>(), services.GetRequiredService<IUserManager>(), services.GetRequiredService<IUserDataManager>(), directoryService);
        var seasonParser = new SeasonNfoParser(NullLogger.Instance, services.GetRequiredService<IConfigurationManager>(), services.GetRequiredService<IProviderManager>(), services.GetRequiredService<IUserManager>(), services.GetRequiredService<IUserDataManager>(), directoryService);

        string Write(string name, string text)
        {
            var path = Path.Combine(folder, name + ".nfo");
            File.WriteAllText(path, text.Replace("{folder}", folder, StringComparison.Ordinal), new UTF8Encoding(false));
            return path;
        }

        string Describe(BaseItem item, MetadataResult<Video>? result)
        {
            var parts = new System.Collections.Generic.List<string> { $"name {item.Name ?? "-"}" };
            void Add(string label, object? value, object? unset = null)
            {
                if (value is not null && !Equals(value, unset))
                {
                    parts.Add($"{label} {Convert.ToString(value, CultureInfo.InvariantCulture)}");
                }
            }

            Add("year", item.ProductionYear);
            Add("community rating", item.CommunityRating);
            Add("critic rating", item.CriticRating);
            if (item is Video video)
            {
                Add("aspect ratio", video.AspectRatio is null ? null : $"\"{video.AspectRatio}\"");
                Add("3D", video.Video3DFormat);
                Add("subtitles", video.HasSubtitles, false);
            }

            Add("locked", item.IsLocked, false);
            Add("locked fields", item.LockedFields.Length == 0 ? null : string.Join("|", item.LockedFields));
            Add("trailers", item.RemoteTrailers.Count == 0 ? null : string.Join(" ", item.RemoteTrailers.Select(t => t.Url)));
            Add("provider ids", item.ProviderIds.Count == 0 ? null : string.Join(" ", item.ProviderIds.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")));
            if (result is not null)
            {
                Add("image files", result.Images.Count == 0 ? null : string.Join(" ", result.Images.Select(i => $"{i.Type}={Path.GetFileName(i.FileInfo.FullName)}")));
                Add("image links", result.RemoteImages.Count == 0 ? null : string.Join(" ", result.RemoteImages.Select(i => $"{i.Type}={i.Url}")));
            }

            return string.Join(", ", parts);
        }

        void Parse(string name, string text, Video? item = null)
        {
            var path = Write(name, text);
            var result = new MetadataResult<Video> { Item = item ?? new Movie { Name = null } };
            try
            {
                movieParser.Fetch(result, path, token);
                recorder.Note($"{name}: {Describe(result.Item, result)}");
            }
            catch (Exception e) when (e is System.Xml.XmlException or ArgumentException or FormatException)
            {
                recorder.Note($"{name}: {e.GetType().Name}, {Describe(result.Item, result)}");
            }
        }

        string Movie(string body) => $"<movie>{body}</movie>";

        recorder.Note("-- edges");
        Parse("year 1849", Movie("<title>Y</title><year>1849</year>"));
        Parse("year 1850", Movie("<title>Y</title><year>1850</year>"));
        Parse("year 1851", Movie("<title>Y</title><year>1851</year>"));
        Parse("community rating -0.5", Movie("<title>R</title><communityrating>-0.5</communityrating>"));
        Parse("community rating 0", Movie("<title>R</title><communityrating>0</communityrating>"));
        Parse("community rating 10", Movie("<title>R</title><communityrating>10</communityrating>"));
        Parse("community rating 10.5", Movie("<title>R</title><communityrating>10.5</communityrating>"));
        Parse("community rating 7,5", Movie("<title>R</title><communityrating>7,5</communityrating>"));
        Parse("community rating not a number", Movie("<title>R</title><communityrating>high</communityrating>"));
        Parse("critic rating 85", Movie("<title>C</title><criticrating>85</criticrating>"));
        Parse("critic rating not a number", Movie("<title>C</title><criticrating>great</criticrating>"));
        Parse("aspect ratio empty", Movie("<title>A</title><aspectratio></aspectratio>"));
        Parse("aspect ratio 2.35:1", Movie("<title>A</title><aspectratio>2.35:1</aspectratio>"));
        Parse("locked fields blank", Movie("<title>L</title><lockedfields>   </lockedfields>"));
        Parse("locked fields and lock", Movie("<title>L</title><lockedfields>Name|Genres</lockedfields><lockdata>true</lockdata>"));

        recorder.Note("-- trailers and ids");
        Parse("trailers", Movie("<title>T</title><trailer>plugin://plugin.video.youtube/?action=play_video&amp;videoid=old1</trailer><trailer>plugin://plugin.video.youtube/play/?video_id=new2</trailer><trailer>https://trailers.example/t.mp4</trailer>"));
        Parse("unique ids", Movie("<title>U</title><uniqueid type=\"ImdbId\">tt0000001</uniqueid><uniqueid type=\"tvdb\">77</uniqueid><uniqueid/><uniqueid>untyped</uniqueid>"));
        Parse("provider id elements", Movie("<title>P</title><imdb_id>tt0000002</imdb_id><tmdbcolid>10</tmdbcolid><TmdbId>550</TmdbId><unknownid>x</unknownid>"));

        recorder.Note("-- artwork");
        Parse("artwork", Movie("<title>Art</title><thumb aspect=\"poster\">{folder}/poster.jpg</thumb><thumb aspect=\"poster\">{folder}/other-poster.jpg</thumb><thumb aspect=\"banner\">{folder}/missing-banner.jpg</thumb><thumb aspect=\"logo\">not a path</thumb><thumb aspect=\"season.poster\">{folder}/poster.jpg</thumb><thumb aspect=\"clearart\">https://art.example/clear.png</thumb><fanart><thumb>{folder}/backdrop.jpg</thumb></fanart><fanart/>"));

        recorder.Note("-- links");
        Parse("links after the XML, movie", Movie("<title>Linked</title>") + "\nhttps://www.imdb.com/title/tt0111161/ https://www.themoviedb.org/movie/550");
        Parse("links after the XML, plain video", Movie("<title>Linked Video</title>") + "\nhttps://www.imdb.com/title/tt0111161/ https://www.themoviedb.org/movie/550", new Video { Name = null });
        Parse("only a link", "https://www.imdb.com/title/tt0111162/");
        Parse("a closing tag first, then a link", "</x> https://www.imdb.com/title/tt0111163/");

        recorder.Note("-- broken and empty elements");
        Parse("truncated", "<movie><title>Cut</title><plot>never ends");
        Parse("ratings cut at the end", "<movie><title>Deep</title><ratings><rating name=\"imdb\"><value>5</value>");
        Parse("empty file", string.Empty);
        Parse("empty root", "<movie/>");
        Parse("empty elements first", Movie("<fileinfo/><ratings/><title>After Empty</title><year>2001</year>"));
        Parse("empty stream details", Movie("<fileinfo><streamdetails/></fileinfo><title>After Streams</title>"));
        Parse("empty rating and subtitle", Movie("<ratings><rating/><rating name=\"x\"><value>6</value></rating></ratings><fileinfo><streamdetails><subtitle/><subtitle><language>eng</language></subtitle><video><format3d>HSBS</format3d></video></streamdetails></fileinfo><title>After Subtitles</title>"));
        Parse("comments and text between elements", Movie("<!-- a --><title>Commented</title> text <year>2002</year><!-- b -->"));

        var seasonPath = Write("season with declaration", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- written by hand -->\n<season><title>Declared Season</title><year>2003</year></season>");
        var season = new MetadataResult<Season> { Item = new Season() };
        seasonParser.Fetch(season, seasonPath, token);
        recorder.Note($"season with declaration: name {season.Item.Name ?? "-"}, year {season.Item.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? "-"}");

        recorder.Note("-- play state for a movie with an id");
        var adminId = System.Text.Json.Nodes.JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var admin = services.GetRequiredService<IUserManager>().GetUserById(Guid.Parse(adminId))!;
        var userData = services.GetRequiredService<IUserDataManager>();
        async Task NfoUserAsync(string? userId)
        {
            using var response = await client.PostAsync(
                new Uri("/System/Configuration/xbmcmetadata", UriKind.Relative),
                new StringContent($$"""{"UserId":{{(userId is null ? "null" : $"\"{userId}\"")}},"ReleaseDateFormat":"yyyy-MM-dd","SaveImagePathsInNfo":false,"EnablePathSubstitution":false,"EnableExtraThumbsDuplication":false}""", Encoding.UTF8, "application/json"),
                token);
            response.EnsureSuccessStatusCode();
        }

        void PlayState(string label, Video movie)
        {
            var data = userData.GetUserData(admin, movie)!;
            recorder.Note($"{label}: played {data.Played}, play count {data.PlayCount}, last played {data.LastPlayedDate?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "-"}");
        }

        const string Watched = "<title>{0}</title><watched>true</watched><playcount>3</playcount><lastplayed>2020-05-06 07:08:09</lastplayed>";
        var named = library.Movies[0];
        var ghost = library.Movies[1];
        var nobody = library.Movies[2];
        await NfoUserAsync(adminId);
        PlayState("before, movie for the named user", named);
        Parse("play state, the named user", Movie(string.Format(CultureInfo.InvariantCulture, Watched, named.Name)), named);
        PlayState("after, movie for the named user", named);
        await NfoUserAsync(Guid.Parse("e5e5e5e5-0000-4000-8000-000000000001").ToString());
        Parse("play state, a user that does not exist", Movie(string.Format(CultureInfo.InvariantCulture, Watched, ghost.Name)), ghost);
        PlayState("after, movie for a user that does not exist", ghost);
        await NfoUserAsync(null);
        Parse("play state, no user", Movie(string.Format(CultureInfo.InvariantCulture, Watched, nobody.Name)), nobody);
        PlayState("after, movie for no user", nobody);

        recorder.Verify(Suite, "flow-nfo-parsing");
    }
}
