using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// In which order a movie lists its versions when their pictures are of different widths: the
/// version asked for first, then the others as they are found, not by width; asked through the
/// movie, through each version, and for playback.
/// </summary>
/// <remarks>
/// The files are not real media; the stand-in for ffprobe of <see cref="ProbedMediaAcceptanceTests"/>
/// gives each version its width. The versions are named so that the order they are found in is
/// not the order of their widths.
/// </remarks>
public sealed class VersionOrderAcceptanceTests : IClassFixture<VersionOrderAcceptanceTests.VersionOrderFactory>
{
    private const string Suite = "VersionOrder";

    private static readonly (string Name, int Width)[] _versions = [("Film (2000) - A.mkv", 640), ("Film (2000) - B.mkv", 3840), ("Film (2000) - C.mkv", 1280), ("Film (2000) - D.mkv", 1920)];

    private readonly VersionOrderFactory _factory;

    public VersionOrderAcceptanceTests(VersionOrderFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task VersionOrder_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "versionorder-" + Path.GetFileName(_factory.Root));
        ProbedMediaAcceptanceTests.UseStandInProbe(_factory, root);
        foreach (var (name, width) in _versions)
        {
            OfflineLibraries.Write(root, "Film (2000)/" + name, [0x1A, 0x45, 0xDF, 0xA3]);
            OfflineLibraries.Write(root, "Film (2000)/" + name + ".probe.json", $$"""
                { "streams": [ { "index": 0, "codec_name": "h264", "codec_type": "video", "width": {{width}}, "height": {{width * 9 / 16}} } ], "format": { "format_name": "matroska", "duration": "600.0", "bit_rate": "1000000" } }
                """);
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Ordered Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path&enableImages=false", token))!["Items"]!.AsArray()
            .First(i => i!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var sources = await SourcesAsync(movie);
        recorder.Note($"the movie: {Describe(sources)}");
        foreach (var source in sources.OrderBy(s => s["Path"]!.GetValue<string>(), StringComparer.Ordinal))
        {
            var id = source["Id"]!.GetValue<string>();
            recorder.Note($"version {Path.GetFileName(source["Path"]!.GetValue<string>())}: {Describe(await SourcesAsync(id))}");
        }

        var playback = JsonNode.Parse(await client.GetStringAsync($"/Items/{movie}/PlaybackInfo?userId={user}", token))!["MediaSources"]!.AsArray().OfType<JsonObject>().ToArray();
        recorder.Note($"for playback: {Describe(playback)}");

        recorder.Verify(Suite, "version-order");

        async Task<JsonObject[]> SourcesAsync(string id)
            => JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!["MediaSources"]!.AsArray().OfType<JsonObject>().ToArray();

        static string Describe(JsonObject[] list)
            => "[" + string.Join(", ", list.Select(s => $"{Path.GetFileName(s["Path"]!.GetValue<string>())} {s["MediaStreams"]?.AsArray().FirstOrDefault(m => m!["Type"]?.ToString() == "Video")?["Width"]?.ToString() ?? "-"}")) + "]";
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class VersionOrderFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
