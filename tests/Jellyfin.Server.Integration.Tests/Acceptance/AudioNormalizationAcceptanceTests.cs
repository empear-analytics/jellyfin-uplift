using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The audio normalization task, which measures the loudness (LUFS) of albums and tracks with
/// ffmpeg: an album of three tracks, one of which ffmpeg gives no loudness for; an album of one
/// track; tracks that carry ReplayGain tags already; a library that does not scan loudness; and
/// a second run, which has nothing left to measure. Recorded: the normalization gains the
/// server then reports for tracks and albums.
/// </summary>
/// <remarks>
/// The ffmpeg is the stand-in of <see cref="StandInFfmpegAcceptanceTests"/>, which answers a
/// measurement of a file with the value kept next to it as "&lt;file&gt;.lufs", and a measurement
/// of a whole album with -9.5 LUFS.
/// </remarks>
public sealed class AudioNormalizationAcceptanceTests : IClassFixture<AudioNormalizationAcceptanceTests.AudioNormalizationFactory>
{
    private const string Suite = "AudioNormalization";

    private const string Probe = """
        {
          "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_rate": "44100", "channels": 2 } ],
          "format": { "format_name": "flac", "duration": "10.0" }
        }
        """;

    private readonly AudioNormalizationFactory _factory;

    public AudioNormalizationAcceptanceTests(AudioNormalizationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AudioNormalization_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");

        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "loudness-" + Path.GetFileName(_factory.Root));

        void Track(string relative, string title, string? lufs, params (string Key, string Value)[] tags)
        {
            OfflineLibraries.Write(root, relative, TaggedAudioAcceptanceTests.Flac([("TITLE", title), ("ARTIST", "Loud Artist"), ("ALBUMARTIST", "Loud Artist"), .. tags]));
            OfflineLibraries.Write(root, relative + ".probe.json", Probe);
            if (lufs is not null)
            {
                OfflineLibraries.Write(root, relative + ".lufs", lufs);
            }
        }

        Track("scanned/Loud Artist/Loud Album/01 - first.flac", "First", "-12.25", ("ALBUM", "Loud Album"), ("TRACKNUMBER", "1"));
        Track("scanned/Loud Artist/Loud Album/02 - second.flac", "Second", "-20", ("ALBUM", "Loud Album"), ("TRACKNUMBER", "2"));
        Track("scanned/Loud Artist/Loud Album/03 - unmeasured.flac", "Unmeasured", null, ("ALBUM", "Loud Album"), ("TRACKNUMBER", "3"));
        Track("scanned/Loud Artist/Single Album/01 - only.flac", "Only", "-8", ("ALBUM", "Single Album"), ("TRACKNUMBER", "1"));
        Track("scanned/Loud Artist/Tagged Album/01 - tagged.flac", "Tagged One", "-30", ("ALBUM", "Tagged Album"), ("TRACKNUMBER", "1"), ("REPLAYGAIN_TRACK_GAIN", "-4.5 dB"));
        Track("scanned/Loud Artist/Tagged Album/02 - tagged.flac", "Tagged Two", "-30", ("ALBUM", "Tagged Album"), ("TRACKNUMBER", "2"), ("REPLAYGAIN_TRACK_GAIN", "-5.5 dB"));
        Track("unscanned/Loud Artist/Quiet Album/01 - quiet.flac", "Quiet", "-14", ("ALBUM", "Quiet Album"), ("TRACKNUMBER", "1"));

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Loudness Scanned", "music", Path.Combine(root, "scanned"));
        await OfflineLibraries.AddAsync(_factory, client, "Loudness Unscanned", "music", Path.Combine(root, "unscanned"));
        await SetLoudnessScanAsync(client, "Loudness Scanned", true, recorder);
        await SetLoudnessScanAsync(client, "Loudness Unscanned", false, recorder);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        await NoteGainsAsync(client, recorder, user, root, "before the task");
        await RunTaskAsync(client, recorder, "first run");
        await NoteGainsAsync(client, recorder, user, root, "after the first run");
        await RunTaskAsync(client, recorder, "second run");
        await NoteGainsAsync(client, recorder, user, root, "after the second run");

        recorder.Verify(Suite, "flow-audio-normalization");
    }

    private static async Task NoteGainsAsync(HttpClient client, HttpRecorder recorder, string user, string root, string title)
    {
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"-- {title}");
        var items = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Audio,MusicAlbum&fields=Path&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(i => i["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(i => i["Path"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var item in items)
        {
            recorder.Note($"{item["Type"]} {Path.GetRelativePath(root, item["Path"]!.GetValue<string>()).Replace('\\', '/')}: gain {item["NormalizationGain"]?.ToString() ?? "-"}, album gain {item["AlbumNormalizationGain"]?.ToString() ?? "-"}");
        }
    }

    private static async Task SetLoudnessScanAsync(HttpClient client, string name, bool enabled, HttpRecorder recorder)
    {
        var token = TestContext.Current.CancellationToken;
        var folder = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray().First(f => f!["Name"]!.GetValue<string>() == name)!;
        var options = folder["LibraryOptions"]!.AsObject();
        options["EnableLUFSScan"] = enabled;
        var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
        using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), token);
        recorder.Note($"{name}: loudness scan {(enabled ? "on" : "off")}: {(int)response.StatusCode}");
    }

    private static async Task RunTaskAsync(HttpClient client, HttpRecorder recorder, string title)
    {
        var token = TestContext.Current.CancellationToken;
        var task = JsonNode.Parse(await client.GetStringAsync("/ScheduledTasks", token))!.AsArray().First(t => t!["Key"]!.GetValue<string>() == "AudioNormalization")!;
        var id = task["Id"]!.GetValue<string>();
        var before = task["LastExecutionResult"]?["EndTimeUtc"]?.GetValue<string>();
        using (await client.PostAsync(new Uri($"/ScheduledTasks/Running/{id}", UriKind.Relative), null, token))
        {
        }

        for (var attempt = 0; attempt < 600; attempt++)
        {
            var state = JsonNode.Parse(await client.GetStringAsync($"/ScheduledTasks/{id}", token))!;
            var end = state["LastExecutionResult"]?["EndTimeUtc"]?.GetValue<string>();
            if (state["State"]!.GetValue<string>() == "Idle" && end is not null && end != before)
            {
                recorder.Note($"audio normalization, {title}: {state["LastExecutionResult"]!["Status"]}");
                return;
            }

            await Task.Delay(100, token);
        }

        recorder.Note($"audio normalization, {title}: did not finish");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class AudioNormalizationFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
