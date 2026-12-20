using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a refresh does with the tags of audio files that changed after the first scan: a
/// refresh that keeps what an item already holds, one that replaces all metadata, and one that
/// meets locked fields and a locked item. The files use the second spelling of the MusicBrainz
/// tags, a unique file identifier, ReplayGain values with and without a "dB" suffix, a year
/// that only the probe knows, and audiobooks with and without a description, a comment and a
/// publisher. Albums take their MusicBrainz ids from their songs or from an album.nfo.
/// </summary>
/// <remarks>
/// The FLAC files hold only their metadata blocks, as in <see cref="TaggedAudioAcceptanceTests"/>;
/// the stand-in for ffprobe reads a .probe.json beside each file. MusicBrainz ids are words, not
/// GUIDs, so that the recording shows which id an item holds.
/// </remarks>
public sealed class AudioRetagAcceptanceTests : IClassFixture<AudioRetagAcceptanceTests.AudioRetagFactory>
{
    private const string Suite = "AudioRetag";

    private const string Probe = """
        {
          "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_rate": "44100", "channels": 2 } ],
          "format": { "format_name": "flac", "duration": "10.0" }
        }
        """;

    private const string DatedProbe = """
        {
          "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_rate": "44100", "channels": 2 } ],
          "format": { "format_name": "flac", "duration": "10.0", "tags": { "date": "1999" } }
        }
        """;

    private const string Mp3Probe = """
        {
          "streams": [ { "index": 0, "codec_name": "mp3", "codec_type": "audio", "sample_rate": "44100", "channels": 2 } ],
          "format": { "format_name": "mp3", "duration": "10.0" }
        }
        """;

    private static readonly Dictionary<string, string> _id3Frames = new(StringComparer.Ordinal)
    {
        ["TITLE"] = "TIT2", ["ALBUM"] = "TALB", ["ARTIST"] = "TPE1", ["TRACKNUMBER"] = "TRCK", ["DISCNUMBER"] = "TPOS", ["GENRE"] = "TCON"
    };

    private readonly AudioRetagFactory _factory;

    public AudioRetagAcceptanceTests(AudioRetagFactory factory)
    {
        _factory = factory;
    }

    /// <summary>
    /// A MusicBrainz id, the same for the same name and version: the server keeps only ids that are GUIDs.
    /// </summary>
    private static string Id(string name, int version)
        => new Guid(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name + "/" + version.ToString(CultureInfo.InvariantCulture))).AsSpan(0, 16)).ToString();

    private static (string Key, string Value)[] Song(int version, string title, string album, int number, (string Key, string Value)[] extra)
    {
        var tags = new List<(string, string)> { ("TITLE", $"{title} v{version}"), ("ALBUM", $"{album} v{version}"), ("TRACKNUMBER", (number + (10 * (version - 1))).ToString(CultureInfo.InvariantCulture)), ("DISCNUMBER", version.ToString(CultureInfo.InvariantCulture)) };
        tags.AddRange(extra);
        return [.. tags];
    }

    /// <summary>
    /// The files of the music and book libraries as they are tagged at the given version.
    /// </summary>
    private static (string Relative, string ProbeJson, (string Key, string Value)[] Tags)[] Files(int version)
    {
        var v = version.ToString(CultureInfo.InvariantCulture);
        return
        [
            // Two songs that share their album's MusicBrainz ids, under the standard tag names.
            ("music/Retag Artist/Id Album/01 - first.flac", Probe, Song(version, "First", "Id Album", 1, [
                ("ARTIST", $"Id Artist {v}"), ("ALBUMARTIST", $"Id Album Artist {v}"), ("GENRE", $"Genre {v}"), ("GENRE", "Shared"), ("DATE", $"201{v}-05-06"),
                ("MUSICBRAINZ_ALBUMID", Id("album-a", version)), ("MUSICBRAINZ_RELEASEGROUPID", Id("group-a", version)), ("MUSICBRAINZ_ALBUMARTISTID", Id("albumartist-a", version)),
                ("REPLAYGAIN_TRACK_GAIN", $"-3.{v}"), ("REPLAYGAIN_ALBUM_GAIN", $"-4.{v} db")
            ])),
            ("music/Retag Artist/Id Album/02 - second.flac", Probe, Song(version, "Second", "Id Album", 2, [
                ("ARTIST", $"Id Artist {v}"), ("ARTIST", "Guest"), ("ALBUMARTIST", $"Id Album Artist {v}"), ("GENRE", $"Genre {v}"),
                ("MUSICBRAINZ_ALBUMID", Id("album-a", version)), ("MUSICBRAINZ_RELEASEGROUPID", Id("group-a", version)), ("MUSICBRAINZ_ALBUMARTISTID", Id("albumartist-a", version)),
                ("REPLAYGAIN_TRACK_GAIN", $"+1.{v} DB"), ("REPLAYGAIN_ALBUM_GAIN", $"-4.{v} db")
            ])),

            // MP3 files tagged the way MusicBrainz Picard tags them: the ids in user text frames
            // under their second spelling, and the recording of the second song as a unique file
            // identifier owned by MusicBrainz. A FLAC file in the same album has an identifier
            // from another owner.
            ("music/Retag Artist/Alt Album/01 - alt.mp3", Mp3Probe, Song(version, "Alt", "Alt Album", 1, [
                ("ARTIST", $"Alt Artist {v}"), ("GENRE", $"Alt Genre {v}"),
                ("TXXX:MusicBrainz Artist Id", Id("artist-alt", version)), ("TXXX:MusicBrainz Album Artist Id", Id("albumartist-alt", version)), ("TXXX:MusicBrainz Album Id", Id("album-alt", version)),
                ("TXXX:MusicBrainz Release Group Id", Id("group-alt", version)), ("TXXX:MusicBrainz Release Track Id", Id("track-alt", version)), ("TXXX:MusicBrainz Track Id", Id("recording-alt", version))
            ])),
            ("music/Retag Artist/Alt Album/02 - ufid.mp3", Mp3Probe, Song(version, "Ufid", "Alt Album", 2, [
                ("ARTIST", $"Alt Artist {v}"), ("TXXX:MusicBrainz Album Artist Id", Id("albumartist-alt", version)), ("TXXX:MusicBrainz Album Id", Id("album-alt", version)),
                ("TXXX:MusicBrainz Release Group Id", Id("group-alt", version)), ("UFID", $"http://musicbrainz.org\0{Id("recording-ufid", version)}")
            ])),
            ("music/Retag Artist/Alt Album/03 - other ufid.flac", Probe, Song(version, "Other Ufid", "Alt Album", 3, [
                ("ARTIST", $"Alt Artist {v}"), ("UFID", $"http://example.org\0{Id("other-ufid", version)}")
            ])),

            // An album whose MusicBrainz ids come from its album.nfo; its songs have none. The first
            // song loses its artist tags at version 3, the second never had an album artist tag
            // and has no date: its year comes from the probe.
            ("music/Retag Artist/Nfo Album/01 - nfo.flac", Probe, version < 3
                ? Song(version, "Nfo", "Nfo Album", 1, [("ARTIST", $"Nfo Artist {v}"), ("ALBUMARTIST", $"Nfo Album Artist {v}")])
                : Song(version, "Nfo", "Nfo Album", 1, [])),
            ("music/Retag Artist/Nfo Album/02 - undated.flac", DatedProbe, Song(version, "Undated", "Nfo Album", 2, [("ARTIST", $"Undated Artist {v}")])),

            // Audiobooks: one with a description, a comment and a publisher, one with a comment
            // only and no album artist, so its author comes from the artist tag.
            ("books/Book Author/Described Book/Described Book.flac", Probe,
            [
                ("TITLE", $"Described Book v{v}"), ("ALBUM", "Described Book"), ("ALBUMARTIST", $"Book Author {v}"), ("ARTIST", $"Book Author {v}"), ("ARTIST", $"Reader {v}"),
                ("DESCRIPTION", $"Description {v}"), ("COMMENT", $"Comment {v}"), ("PUBLISHER", $"Publisher {v}")
            ]),
            ("books/Book Author/Commented Book/Commented Book.flac", Probe,
            [
                ("TITLE", $"Commented Book v{v}"), ("ALBUM", "Commented Book"), ("ARTIST", $"Artist Author {v}"), ("COMPOSER", $"Narrator {v}"), ("COMMENT", $"Only a comment {v}")
            ]),
        ];
    }

    private static string AlbumNfo(int version)
    {
        var v = version.ToString(CultureInfo.InvariantCulture);
        return $"""
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <album>
              <title>Nfo Album</title>
              <artist>Nfo File Artist {v}</artist>
              <uniqueid type="MusicBrainzAlbumArtist">{Id("albumartist-nfo", version)}</uniqueid>
              <uniqueid type="MusicBrainzAlbum">{Id("album-nfo", version)}</uniqueid>
              <uniqueid type="MusicBrainzReleaseGroup">{Id("group-nfo", version)}</uniqueid>
            </album>
            """;
    }

    [Fact]
    public async Task AudioRetag_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "retag-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        void WriteVersion(int version)
        {
            foreach (var (relative, probe, tags) in Files(version))
            {
                OfflineLibraries.Write(root, relative, relative.EndsWith(".mp3", StringComparison.Ordinal) ? Mp3(tags) : TaggedAudioAcceptanceTests.Flac(tags));
                OfflineLibraries.Write(root, relative + ".probe.json", probe);
            }

            OfflineLibraries.Write(root, "music/Retag Artist/Nfo Album/album.nfo", AlbumNfo(version));
        }

        WriteVersion(1);
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Retag Music", "music", Path.Combine(root, "music"));
        await OfflineLibraries.AddAsync(_factory, client, "Retag Books", "books", Path.Combine(root, "books"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        await RecordAsync("first scan");

        // Version 2 everywhere; a refresh that keeps what the items hold.
        WriteVersion(2);
        await RefreshAsync(replaceAll: false);
        await RecordAsync("files retagged, refresh without replacing");

        // Locks, version 3, and a refresh that replaces all metadata.
        var items = await ItemsAsync();
        await LockAsync(items, "01 - first.flac", lockData: false, "Genres", "Cast", "Name");
        await LockAsync(items, "Described Book.flac", lockData: false, "Overview");
        await LockAsync(items, "02 - second.flac", lockData: true);
        WriteVersion(3);
        await RefreshAsync(replaceAll: true);
        await RecordAsync("first song locks genres, cast and name; described book locks its overview; second song is locked; files retagged, refresh replacing all");

        recorder.Verify(Suite, "flow-audio-retag");

        async Task<List<JsonObject>> ItemsAsync()
            => JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Audio,AudioBook,MusicAlbum&fields=Path,Genres,Overview,People,Studios,ProviderIds,ProductionYear,PremiereDate,LockedFields&enableImages=false", token))!["Items"]!.AsArray()
                .OfType<JsonObject>()
                .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
                .OrderBy(i => i["Type"]!.GetValue<string>() == "MusicAlbum" ? 1 : 0)
                .ThenBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
                .ToList();

        async Task RefreshAsync(bool replaceAll)
        {
            var all = await ItemsAsync();
            foreach (var targets in new[] { all.Where(i => i["Type"]!.GetValue<string>() != "MusicAlbum"), all.Where(i => i["Type"]!.GetValue<string>() == "MusicAlbum") })
            {
                await RefreshItemsAsync(targets.ToList(), replaceAll);
            }
        }

        async Task RefreshItemsAsync(List<JsonObject> targets, bool replaceAll)
        {
            await _factory.WhileRefreshingAsync(async () =>
            {
                foreach (var item in targets)
                {
                    using (await client.PostAsync(new Uri($"/Items/{item["Id"]}/Refresh?metadataRefreshMode=FullRefresh&imageRefreshMode=None&replaceAllMetadata={(replaceAll ? "true" : "false")}&replaceAllImages=false", UriKind.Relative), null, token))
                    {
                    }
                }
            });
        }

        async Task LockAsync(List<JsonObject> all, string fileName, bool lockData, params string[] fields)
        {
            var id = all.First(i => Path.GetFileName(i["Path"]!.GetValue<string>()) == fileName)["Id"]!.GetValue<string>();
            var dto = JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!.AsObject();
            dto["LockedFields"] = new JsonArray(fields.Select(f => (JsonNode)f).ToArray());
            dto["LockData"] = lockData;
            using var response = await client.PostAsync(new Uri($"/Items/{id}", UriKind.Relative), new StringContent(dto.ToJsonString(), Encoding.UTF8, "application/json"), token);
            recorder.Note($"lock {fileName}: data {lockData}, fields [{string.Join(", ", fields)}]: {(int)response.StatusCode}");
        }

        async Task RecordAsync(string stage)
        {
            recorder.Note($"== {stage}");
            foreach (var item in await ItemsAsync())
            {
                var path = Path.GetRelativePath(root, item["Path"]!.GetValue<string>()).Replace('\\', '/');
                var premiere = item["PremiereDate"]?.ToString();
                recorder.Note($"-- {path} ({item["Type"]})");
                recorder.Note($"name \"{item["Name"]}\", album {item["Album"]?.ToString() ?? "-"}, track {item["IndexNumber"]?.ToString() ?? "-"}, disc {item["ParentIndexNumber"]?.ToString() ?? "-"}, year {item["ProductionYear"]?.ToString() ?? "-"}, premiere year {(premiere is null ? "-" : premiere[..4])}, gain {item["NormalizationGain"]?.ToString() ?? "-"}");
                recorder.Note($"artists [{Names(item["Artists"])}], album artists [{Names(item["AlbumArtists"], "Name")}], genres [{Names(item["Genres"])}], studios [{Names(item["Studios"], "Name")}]");
                recorder.Note($"overview \"{item["Overview"]?.ToString() ?? "-"}\"");
                recorder.Note($"people [{string.Join(", ", (item["People"] as JsonArray ?? []).Select(p => $"{p!["Name"]} ({p["Type"]})"))}]");
                recorder.Note($"provider ids {string.Join(", ", (item["ProviderIds"] as JsonObject ?? []).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"))}");
            }
        }
    }

    /// <summary>
    /// An MP3 file of an ID3v2.3 tag and a few silent MPEG-1 layer III frames. Tags named like the
    /// Vorbis comments of <see cref="Song"/> become text frames, "TXXX:name" a user text frame
    /// and UFID a unique file identifier whose owner and identifier are split at the null character.
    /// </summary>
    private static byte[] Mp3((string Key, string Value)[] tags)
    {
        var frames = new List<byte>();
        foreach (var (key, value) in tags)
        {
            string id;
            byte[] data;
            if (key.StartsWith("TXXX:", StringComparison.Ordinal))
            {
                id = "TXXX";
                data = [0, .. Encoding.Latin1.GetBytes(key[5..]), 0, .. Encoding.Latin1.GetBytes(value)];
            }
            else if (key == "UFID")
            {
                id = "UFID";
                data = Encoding.Latin1.GetBytes(value);
            }
            else
            {
                id = _id3Frames[key];
                data = [0, .. Encoding.Latin1.GetBytes(value)];
            }

            frames.AddRange(Encoding.ASCII.GetBytes(id));
            frames.AddRange([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, 0, 0]);
            frames.AddRange(data);
        }

        var bytes = new List<byte>();
        bytes.AddRange("ID3"u8.ToArray());
        bytes.AddRange([3, 0, 0]);
        var size = frames.Count;
        bytes.AddRange([(byte)((size >> 21) & 0x7F), (byte)((size >> 14) & 0x7F), (byte)((size >> 7) & 0x7F), (byte)(size & 0x7F)]);
        bytes.AddRange(frames);
        for (var i = 0; i < 20; i++)
        {
            bytes.AddRange([0xFF, 0xFB, 0x90, 0x64]);
            bytes.AddRange(new byte[413]);
        }

        return [.. bytes];
    }

    private static string Names(JsonNode? array, string? property = null)
        => string.Join(", ", (array as JsonArray ?? []).Select(n => property is null ? n!.ToString() : n![property]!.ToString()));

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class AudioRetagFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
