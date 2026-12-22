using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the server takes from the tags in audio files: FLAC files with Vorbis comments for
/// artists, album artists, genres, composers, dates, numbers, descriptions, labels, ReplayGain,
/// MusicBrainz ids and embedded lyrics; tags with stray characters and values that do not
/// parse; the same files in a library that prefers the nonstandard ARTISTS tags and splits on
/// its own delimiters, sparing a whitelisted name; and an audiobook with author, narrator,
/// cast and chapters.
/// </summary>
/// <remarks>
/// The FLAC files hold only their metadata blocks, which is all the tag reader needs; what
/// ffprobe would report comes from the stand-in of <see cref="ProbedMediaAcceptanceTests"/>.
/// </remarks>
public sealed class TaggedAudioAcceptanceTests : IClassFixture<TaggedAudioAcceptanceTests.TaggedAudioFactory>
{
    private const string Suite = "TaggedAudio";

    private const string Probe = """
        {
          "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_rate": "44100", "channels": 2, "bits_per_raw_sample": "16" } ],
          "format": { "format_name": "flac", "duration": "10.0", "bit_rate": "900000" }
        }
        """;

    private const string BookProbe = """
        {
          "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_rate": "44100", "channels": 1 } ],
          "chapters": [
            { "id": 0, "time_base": "1/1000", "start": 0, "start_time": "0.000000", "end": 4000, "end_time": "4.000000", "tags": { "title": "Prologue" } },
            { "id": 1, "time_base": "1/1000", "start": 4000, "start_time": "4.000000", "end": 10000, "end_time": "10.000000", "tags": { "title": "Chapter One" } }
          ],
          "format": { "format_name": "flac", "duration": "10.0" }
        }
        """;

    private static readonly (string Name, (string Key, string Value)[] Tags)[] _tracks =
    [
        ("01 - full.flac",
        [
            ("TITLE", "Full Song"), ("ARTIST", "Main Artist"), ("ARTIST", "Featured Artist"), ("ALBUMARTIST", "Main Artist"), ("ALBUM", "Tag Album"),
            ("GENRE", "Rock"), ("GENRE", "Indie/Pop"), ("COMPOSER", "Comp One"), ("COMPOSER", "Comp Two"), ("DATE", "2018-07-09"), ("TRACKNUMBER", "1"), ("DISCNUMBER", "2"),
            ("DESCRIPTION", "A description"), ("COMMENT", "A comment"), ("PUBLISHER", "Label Name"), ("REPLAYGAIN_TRACK_GAIN", "-6.5 dB"), ("REPLAYGAIN_ALBUM_GAIN", "-7.25 dB"),
            ("MUSICBRAINZ_ARTISTID", "11111111-1111-1111-1111-111111111111"), ("MUSICBRAINZ_ALBUMARTISTID", "22222222-2222-2222-2222-222222222222"),
            ("MUSICBRAINZ_ALBUMID", "33333333-3333-3333-3333-333333333333"), ("MUSICBRAINZ_RELEASEGROUPID", "44444444-4444-4444-4444-444444444444"),
            ("MUSICBRAINZ_RELEASETRACKID", "55555555-5555-5555-5555-555555555555"), ("MUSICBRAINZ_TRACKID", "66666666-6666-6666-6666-666666666666"),
            ("ARTISTS", "Main Artist; Featured Artist; Third Artist"), ("ALBUMARTISTS", "Main Artist; Album Guest"),
            ("LYRICS", "[00:01.00]First line\n[00:02.50]Second line")
        ]),
        ("02 - odd.flac",
        [
            ("TITLE", "Odd\0Song"), ("ARTIST", "AC/DC; Other Band"), ("ALBUM", "Tag Album"), ("GENRE", "Hard Rock;Blues"), ("DATE", "10000"),
            ("REPLAYGAIN_TRACK_GAIN", "loud"), ("REPLAYGAIN_ALBUM_GAIN", "-3"), ("MUSICBRAINZ_ARTISTID", "77777777-7777-7777-7777-777777777777/88888888-8888-8888-8888-888888888888"),
            ("LYRICS", "Just plain words\nwithout times")
        ]),
        ("03 - bare.flac", []),
    ];

    private readonly TaggedAudioFactory _factory;

    public TaggedAudioAcceptanceTests(TaggedAudioFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task TaggedAudio_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "tagged-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);

        foreach (var library in new[] { "standard", "custom" })
        {
            foreach (var (name, tags) in _tracks)
            {
                var relative = $"{library}/Tag Artist/Tag Album/{name}";
                OfflineLibraries.Write(root, relative, Flac(tags));
                OfflineLibraries.Write(root, relative + ".probe.json", Probe);
            }
        }

        const string Book = "books/Book Author/Tagged Book/Tagged Book.flac";
        OfflineLibraries.Write(root, Book, Flac([("TITLE", "Tagged Book"), ("ALBUM", "Tagged Book"), ("ALBUMARTIST", "Book Author"), ("ARTIST", "Book Author"), ("ARTIST", "Voice Actor"), ("COMPOSER", "The Narrator"), ("GENRE", "Fiction")]));
        OfflineLibraries.Write(root, Book + ".probe.json", BookProbe);

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Tagged Standard", "music", Path.Combine(root, "standard"));
        await OfflineLibraries.AddAsync(_factory, client, "Tagged Custom", "music", Path.Combine(root, "custom"));
        await OfflineLibraries.AddAsync(_factory, client, "Tagged Books", "books", Path.Combine(root, "books"));
        await SetOptionsAsync(client, "Tagged Custom", recorder);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Audio,AudioBook&fields=Path,Genres,Overview,People,Studios,ProviderIds,ProductionYear,PremiereDate,Chapters&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var item in items)
        {
            recorder.Note($"-- {Path.GetRelativePath(root, item["Path"]!.GetValue<string>()).Replace('\\', '/')}");
            recorder.Note($"name \"{item["Name"]}\", type {item["Type"]}, album {item["Album"]?.ToString() ?? "-"}, year {item["ProductionYear"]?.ToString() ?? "-"}, premiere {item["PremiereDate"]?.ToString() ?? "-"}, track {item["IndexNumber"]?.ToString() ?? "-"}, disc {item["ParentIndexNumber"]?.ToString() ?? "-"}, gain {item["NormalizationGain"]?.ToString() ?? "-"}, lyrics {item["HasLyrics"]?.ToString() ?? "-"}");
            recorder.Note($"artists [{Names(item["Artists"])}], album artists [{Names(item["AlbumArtists"], "Name")}], genres [{Names(item["Genres"])}], studios [{Names(item["Studios"], "Name")}]");
            recorder.Note($"overview \"{item["Overview"]?.ToString() ?? "-"}\"");
            recorder.Note($"people [{string.Join(", ", (item["People"] as JsonArray ?? []).Select(p => $"{p!["Name"]} ({p["Type"]})"))}]");
            recorder.Note($"provider ids {string.Join(", ", (item["ProviderIds"] as JsonObject ?? []).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"))}");
            foreach (var chapter in (item["Chapters"] as JsonArray ?? []).OfType<JsonObject>())
            {
                recorder.Note($"  chapter {chapter["Name"]} at {chapter["StartPositionTicks"]}");
            }

            if (item["HasLyrics"]?.GetValue<bool>() == true)
            {
                using var response = await client.GetAsync(new Uri($"/Audio/{item["Id"]}/Lyrics", UriKind.Relative), token);
                var lyrics = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
                recorder.Note($"  lyrics {(int)response.StatusCode}: {string.Join(" | ", (lyrics?["Lyrics"] as JsonArray ?? []).Select(l => $"{l!["Start"]?.ToString() ?? "-"} {l["Text"]}"))}");
            }
        }

        recorder.Verify(Suite, "flow-tagged-audio");
    }

    private static string Names(JsonNode? array, string? property = null)
        => string.Join(", ", (array as JsonArray ?? []).Select(n => property is null ? n!.ToString() : n![property]!.ToString()));

    private static async Task SetOptionsAsync(HttpClient client, string name, HttpRecorder recorder)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == name)!;
        var options = folder["LibraryOptions"]!.AsObject();
        options["PreferNonstandardArtistsTag"] = true;
        options["UseCustomTagDelimiters"] = true;
        options["CustomTagDelimiters"] = new JsonArray("/", ";");
        options["DelimiterWhitelist"] = new JsonArray("AC/DC");
        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token);
        recorder.Note($"{name}: nonstandard artist tags, delimiters / and ;, whitelist AC/DC: {(int)response.StatusCode}");
    }

    /// <summary>
    /// A FLAC file of only its STREAMINFO block (10 s of 44.1 kHz 16-bit stereo) and a Vorbis comment block.
    /// </summary>
    internal static byte[] Flac((string Key, string Value)[] tags)
    {
        var bytes = new List<byte>();
        bytes.AddRange("fLaC"u8.ToArray());
        bytes.AddRange([0x00, 0x00, 0x00, 34]);
        bytes.AddRange([0x10, 0x00, 0x10, 0x00, 0, 0, 0, 0, 0, 0]);
        var info = (44100UL << 44) | (1UL << 41) | (15UL << 36) | 441000UL;
        for (var shift = 56; shift >= 0; shift -= 8)
        {
            bytes.Add((byte)(info >> shift));
        }

        bytes.AddRange(new byte[16]);

        var comment = new List<byte>();
        void Text(string text)
        {
            var utf8 = Encoding.UTF8.GetBytes(text);
            comment.AddRange(BitConverter.GetBytes(utf8.Length));
            comment.AddRange(utf8);
        }

        Text("acceptance");
        comment.AddRange(BitConverter.GetBytes(tags.Length));
        foreach (var (key, value) in tags)
        {
            Text(key + "=" + value);
        }

        bytes.AddRange([0x84, (byte)(comment.Count >> 16), (byte)(comment.Count >> 8), (byte)comment.Count]);
        bytes.AddRange(comment);
        return [.. bytes];
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class TaggedAudioFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
