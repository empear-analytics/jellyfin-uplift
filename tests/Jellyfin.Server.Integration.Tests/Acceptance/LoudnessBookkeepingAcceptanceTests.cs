using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the audio normalization task keeps and reports beyond the gains: the progress it reports
/// over three libraries that scan loudness (and one that does not), the lists of files it gives
/// ffmpeg for an album (one with a quote in its path), which album it leaves alone because it has
/// a gain already, and which measurements reach the database: an album measured on its own in a
/// library, and a track measured on its own in a library; then a second run, which measures again
/// what the first did not save. Recorded: the progress reported, the file lists, and the loudness
/// each item has in the database after each run.
/// </summary>
/// <remarks>
/// The task is run in process, so that its progress can be followed. The ffmpeg is the stand-in
/// of <see cref="StandInFfmpegAcceptanceTests"/>, which answers a measurement of a file with the
/// value kept next to it as "&lt;file&gt;.lufs" and a measurement of a list of files with -9.5
/// LUFS, keeping a copy of the list.
/// </remarks>
public sealed class LoudnessBookkeepingAcceptanceTests : IClassFixture<LoudnessBookkeepingAcceptanceTests.LoudnessBookkeepingFactory>
{
    private const string Suite = "LoudnessBookkeeping";

    private const string Probe = """
        {
          "streams": [ { "index": 0, "codec_name": "flac", "codec_type": "audio", "sample_rate": "44100", "channels": 2 } ],
          "format": { "format_name": "flac", "duration": "10.0" }
        }
        """;

    private readonly LoudnessBookkeepingFactory _factory;

    public LoudnessBookkeepingAcceptanceTests(LoudnessBookkeepingFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LoudnessBookkeeping_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        recorder.Note($"stand-in ffmpeg taken: {StandInFfmpegAcceptanceTests.Activate(_factory, tools)}");
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "bookkeeping-" + Path.GetFileName(_factory.Root));

        void Track(string relative, string album, string number, string? lufs, params (string Key, string Value)[] tags)
        {
            OfflineLibraries.Write(root, relative, TaggedAudioAcceptanceTests.Flac([("TITLE", Path.GetFileNameWithoutExtension(relative)), ("ARTIST", "Gain Artist"), ("ALBUMARTIST", "Gain Artist"), ("ALBUM", album), ("TRACKNUMBER", number), .. tags]));
            OfflineLibraries.Write(root, relative + ".probe.json", Probe);
            if (lufs is not null)
            {
                OfflineLibraries.Write(root, relative + ".lufs", lufs);
            }
        }

        Track("a/Gain Artist/It's Loud/01 - one.flac", "It's Loud", "1", "-11");
        Track("a/Gain Artist/It's Loud/02 - two.flac", "It's Loud", "2", "-13");
        Track("a/Gain Artist/Three Album/01 - one.flac", "Three Album", "1", "-9");
        Track("a/Gain Artist/Three Album/02 - two.flac", "Three Album", "2", "-10");
        Track("a/Gain Artist/Three Album/03 - three.flac", "Three Album", "3", "-12");
        Track("a/Gain Artist/Preset Album/01 - one.flac", "Preset Album", "1", "-14");
        Track("a/Gain Artist/Preset Album/02 - two.flac", "Preset Album", "2", "-15");
        Track("b/Gain Artist/Tagged Pair/01 - one.flac", "Tagged Pair", "1", "-20", ("REPLAYGAIN_TRACK_GAIN", "-4.5 dB"));
        Track("b/Gain Artist/Tagged Pair/02 - two.flac", "Tagged Pair", "2", "-20", ("REPLAYGAIN_TRACK_GAIN", "-5.5 dB"));
        Track("c/Gain Artist/Lone Album/01 - one.flac", "Lone Album", "1", "-6");
        Track("off/Gain Artist/Off Album/01 - one.flac", "Off Album", "1", "-16");
        Track("off/Gain Artist/Off Album/02 - two.flac", "Off Album", "2", "-17");

        OfflineLibraries.DisableRemoteFetchers(_factory);
        foreach (var (name, folder, scan) in new[] { ("Gain A", "a", true), ("Gain B", "b", true), ("Gain C", "c", true), ("Gain Off", "off", false) })
        {
            await OfflineLibraries.AddAsync(_factory, client, name, "music", Path.Combine(root, folder));
            await SetLoudnessScanAsync(client, name, scan, recorder);
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var library = _factory.Services.GetRequiredService<ILibraryManager>();
        var preset = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.MusicAlbum], Recursive = true })
            .First(a => a.Path?.StartsWith(root, StringComparison.Ordinal) == true && a.Name == "Preset Album");
        preset.NormalizationGain = -3f;
        await preset.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, token);
        recorder.Note("Preset Album given a gain of -3 before the task");

        var scanning = library.RootFolder.Children.Where(l => library.GetLibraryOptions(l).EnableLUFSScan).Select(l => l.Name);
        recorder.Note("libraries that scan loudness, in the task's order: " + string.Join(", ", scanning));

        var task = _factory.Services.GetRequiredService<ITaskManager>().ScheduledTasks.First(t => t.ScheduledTask.Key == "AudioNormalization").ScheduledTask;
        var temp = _factory.Services.GetRequiredService<IApplicationPaths>().TempDirectory;
        var albums = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.MusicAlbum], Recursive = true })
            .Where(a => a.Path?.StartsWith(root, StringComparison.Ordinal) == true)
            .ToDictionary(a => a.Id.ToString(), a => a.Name);
        var dbProvider = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        foreach (var run in new[] { "first run", "second run" })
        {
            recorder.Note($"-- {run}");
            var progress = new ProgressLog();
            await task.ExecuteAsync(progress, token);
            recorder.Note("progress reported: " + string.Join(" ", progress.Values.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture))));

            // The temporary folder is shared with the other servers of the test run: only this server's albums count.
            var mine = Directory.EnumerateFiles(temp).Select(f => (File: f, Name: Path.GetFileName(f)))
                .Select(f => (f.File, f.Name, Album: albums.FirstOrDefault(kv => f.Name.StartsWith(kv.Key, StringComparison.Ordinal)).Value))
                .Where(f => f.Album is not null)
                .OrderBy(f => f.Album, StringComparer.Ordinal)
                .ToList();
            recorder.Note($"concat lists left behind: {mine.Count(f => f.Name.EndsWith(".concat", StringComparison.Ordinal))}");
            foreach (var seen in mine.Where(f => f.Name.EndsWith(".seen", StringComparison.Ordinal)))
            {
                var named = seen.Name.EndsWith(".concat.seen", StringComparison.Ordinal) && seen.Name.Length == 36 + ".concat.seen".Length ? "its id + .concat" : "something else: " + seen.Name;
                recorder.Note($"file list given to ffmpeg for {seen.Album}, named {named}:");
                foreach (var line in await File.ReadAllLinesAsync(seen.File, token))
                {
                    recorder.Note("  " + line.Replace(root + Path.DirectorySeparatorChar, string.Empty, StringComparison.Ordinal));
                }

                File.Delete(seen.File);
            }

            recorder.Note("loudness in the database:");
            var db = await dbProvider.CreateDbContextAsync(token);
            await using (db.ConfigureAwait(false))
            {
                var stored = await db.BaseItems.Where(b => b.Path != null && b.Path.StartsWith(root)).Select(b => new { b.Path, b.Type, b.LUFS, b.NormalizationGain }).ToListAsync(token);
                foreach (var row in stored.Where(r => r.Type.EndsWith(".Audio", StringComparison.Ordinal) || r.Type.EndsWith(".MusicAlbum", StringComparison.Ordinal)).OrderBy(r => r.Path, StringComparer.Ordinal))
                {
                    recorder.Note($"  {row.Type[(row.Type.LastIndexOf('.') + 1)..]} {Path.GetRelativePath(root, row.Path!)}: LUFS {Show(row.LUFS)}, gain {Show(row.NormalizationGain)}");
                }
            }
        }

        recorder.Verify(Suite, "flow-loudness-bookkeeping");
    }

    private static string Show(float? value) => value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "-";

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

    private sealed class ProgressLog : IProgress<double>
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<double> _values = new();

        public IReadOnlyList<double> Values => _values.ToArray();

        public void Report(double value) => _values.Enqueue(value);
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it takes the stand-in for ffmpeg as its ffmpeg.
    /// </summary>
    public sealed class LoudnessBookkeepingFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
