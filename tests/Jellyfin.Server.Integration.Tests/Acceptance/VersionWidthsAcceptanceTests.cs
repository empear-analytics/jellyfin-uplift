using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Encoder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// In which order a movie lists its versions when they are .strm files whose addresses differ only
/// in case: before anything is probed, and after playback was asked for each version, which probes
/// it. The versions have pictures of different widths, pictures without a width, or no picture.
/// </summary>
/// <remarks>
/// The addresses point at this machine and are never fetched. The stand-in for ffprobe of this
/// suite looks each address up, case and all, in a list next to it and prints what is listed.
/// </remarks>
public sealed class VersionWidthsAcceptanceTests : IClassFixture<VersionWidthsAcceptanceTests.VersionWidthsFactory>
{
    private const string Suite = "VersionWidths";

    private const string Format = "\"format\": { \"format_name\": \"mpegts\", \"duration\": \"600.0\", \"bit_rate\": \"1000000\" }";

    private static readonly (string Version, string Address, string Streams)[] _versions =
    [
        ("A", "http://127.0.0.1:9/film.ts", Audio()),
        ("B", "http://127.0.0.1:9/FILM.ts", Picture(640)),
        ("C", "http://127.0.0.1:9/Film.ts", Audio()),
        ("D", "http://127.0.0.1:9/fILM.ts", Picture(null)),
        ("E", "http://127.0.0.1:9/FiLm.ts", Picture(3840)),
        ("F", "http://127.0.0.1:9/fIlM.ts", Picture(1280)),
    ];

    private readonly VersionWidthsFactory _factory;

    public VersionWidthsAcceptanceTests(VersionWidthsFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task VersionWidths_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "versionwidths-" + Path.GetFileName(_factory.Root));
        UseListedProbe(root);
        foreach (var (version, address, _) in _versions)
        {
            OfflineLibraries.Write(root, $"Film (2000)/Film (2000) - {version}.strm", address + "\n");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Width Movies", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movie = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path&enableImages=false", token))!["Items"]!.AsArray()
            .First(i => i!["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))!["Id"]!.GetValue<string>();
        var sources = await SourcesAsync(movie);
        recorder.Note($"before probing, the movie: {Describe(sources)}");

        var ids = sources.OrderBy(s => s["Name"]!.GetValue<string>(), StringComparer.Ordinal).Select(s => (Name: s["Name"]!.GetValue<string>(), Id: s["Id"]!.GetValue<string>())).ToArray();
        foreach (var (name, id) in ids)
        {
            using var response = await client.PostAsync(new Uri($"/Items/{id}/PlaybackInfo?userId={user}", UriKind.Relative), new StringContent("{}", Encoding.UTF8, "application/json"), token);
            recorder.Note($"playback asked for {name}: {(int)response.StatusCode}");
        }

        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);
        recorder.Note($"after probing, the movie: {Describe(await SourcesAsync(movie))}");
        foreach (var (name, id) in ids)
        {
            recorder.Note($"version {name}: {Describe(await SourcesAsync(id))}");
        }

        recorder.Verify(Suite, "version-widths");

        async Task<JsonObject[]> SourcesAsync(string id)
            => JsonNode.Parse(await client.GetStringAsync($"/Items/{id}?userId={user}", token))!["MediaSources"]!.AsArray().OfType<JsonObject>().ToArray();

        static string Describe(JsonObject[] list)
            => "[" + string.Join(", ", list.Select(s => $"{s["Name"]} {Path.GetFileName(s["Path"]!.GetValue<string>())} {Width(s)}")) + "]";

        static string Width(JsonObject source)
        {
            var video = source["MediaStreams"]?.AsArray().FirstOrDefault(m => m!["Type"]?.ToString() == "Video");
            return video is null ? "no picture" : video["Width"]?.ToString() ?? "no width";
        }
    }

    private static string Audio()
        => "{ \"streams\": [ { \"index\": 0, \"codec_name\": \"aac\", \"codec_type\": \"audio\", \"channels\": 2, \"sample_rate\": \"48000\" } ], " + Format + " }";

    private static string Picture(int? width)
    {
        var size = width is null ? ", \"display_aspect_ratio\": \"16:9\"" : $", \"width\": {width}, \"height\": {width * 9 / 16}";
        return "{ \"streams\": [ { \"index\": 0, \"codec_name\": \"h264\", \"codec_type\": \"video\"" + size + " } ], " + Format + " }";
    }

    /// <summary>
    /// Makes the media encoder run a stand-in for ffprobe that prints what the list next to it gives
    /// for the address after -i, compared with case; for anything else it fails.
    /// </summary>
    private void UseListedProbe(string root)
    {
        Directory.CreateDirectory(root);
        var list = Path.Combine(root, "probes.tsv");
        File.WriteAllText(list, string.Concat(_versions.Select(v => v.Address + "\t" + v.Streams + "\n")));
        string script;
        if (OperatingSystem.IsWindows())
        {
            script = Path.Combine(root, "ffprobe.cmd");
            File.WriteAllText(script, "@echo off\r\n:next\r\nif \"%~1\"==\"\" exit /b 1\r\nif \"%~1\"==\"-i\" goto found\r\nshift\r\ngoto next\r\n:found\r\nset \"input=%~2\"\r\nfor /f \"usebackq tokens=1,* delims=\t\" %%a in (\"" + list + "\") do if \"%%a\"==\"%input%\" (echo %%b& exit /b 0)\r\nexit /b 1\r\n");
        }
        else
        {
            script = Path.Combine(root, "ffprobe");
            File.WriteAllText(script, "#!/bin/sh\nwhile [ $# -gt 0 ]; do\n  if [ \"$1\" = \"-i\" ]; then\n    while IFS='\t' read -r address streams; do\n      if [ \"$address\" = \"$2\" ]; then\n        printf '%s\\n' \"$streams\"\n        exit 0\n      fi\n    done < '" + list + "'\n    exit 1\n  fi\n  shift\ndone\nexit 1\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var encoder = (MediaEncoder)_factory.Services.GetRequiredService<IMediaEncoder>();
        typeof(MediaEncoder).GetField("_ffprobePath", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(encoder, script);
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as its media encoder runs the stand-in for ffprobe.
    /// </summary>
    public sealed class VersionWidthsFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
