using System.IO;
using System.Text;
using System.Threading.Tasks;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Which ffmpeg builds the server's check takes, by what "ffmpeg -version" prints: the check is
/// run again after each change to the stand-in's answer. Cases: a release build, avconv, a
/// release older than the minimum, a git build whose libraries are all new enough, one with an
/// old library, one with a library missing, no output at all, and a build whose filters lack the
/// options the server asks about. Recorded: whether the check took the build, and the version
/// and filter options the server then reports.
/// </summary>
/// <remarks>
/// The ffmpeg is the stand-in of <see cref="StandInFfmpegAcceptanceTests"/>, whose canned answers
/// this suite rewrites in its own folder.
/// </remarks>
public sealed class EncoderVersionsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "EncoderVersions";

    private const string Libraries = """
        libavutil      59.  8.100 / 59.  8.100
        libavcodec     61.  3.100 / 61.  3.100
        libavformat    61.  1.100 / 61.  1.100
        libavdevice    61.  1.100 / 61.  1.100
        libavfilter    10.  1.100 / 10.  1.100
        libswscale      8.  1.100 /  8.  1.100
        libswresample   5.  1.100 /  5.  1.100
        """;

    private readonly AcceptanceApplicationFactory _factory;

    public EncoderVersionsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EncoderVersions_MatchRecording()
    {
        var tools = await StandInFfmpegAcceptanceTests.PrepareAsync(_factory);
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var token = TestContext.Current.CancellationToken;
        var output = new StringBuilder();
        output.Append("first check: ").Append(StandInFfmpegAcceptanceTests.Activate(_factory, tools)).Append('\n');
        var encoder = _factory.Services.GetRequiredService<IMediaEncoder>();
        var version = Path.Combine(tools, "version.txt");
        var options = Path.Combine(tools, "options.txt");
        var original = await File.ReadAllTextAsync(version, token);
        var originalOptions = await File.ReadAllTextAsync(options, token);

        async Task CheckAsync(string title, string versionText, string? optionsText = null)
        {
            await File.WriteAllTextAsync(version, versionText.ReplaceLineEndings("\n"), token);
            await File.WriteAllTextAsync(options, optionsText ?? originalOptions, token);
            var taken = encoder.SetFFmpegPath();
            output.Append(title).Append(": taken ").Append(taken)
                .Append(", version ").Append(encoder.EncoderVersion?.ToString() ?? "-")
                .Append(", pause key ").Append(encoder.IsPkeyPauseSupported)
                .Append(", cuda scale format ").Append(encoder.SupportsFilterWithOption(FilterOptionType.ScaleCudaFormat))
                .Append(", tonemap opencl bt2390 ").Append(encoder.SupportsFilterWithOption(FilterOptionType.TonemapOpenclBt2390))
                .Append(", overlay vaapi eof ").Append(encoder.SupportsFilterWithOption(FilterOptionType.OverlayVaapiFrameSync))
                .Append(", strip bsf ").Append(encoder.SupportsBitStreamFilterWithOption(BitStreamFilterOptionType.HevcMetadataRemoveDovi))
                .Append('\n');
        }

        await CheckAsync("avconv", "avconv version 12, Copyright (c) 2000-2016 the Libav developers\n" + Libraries);
        await CheckAsync("release 4.3.2, older than the minimum", "ffmpeg version 4.3.2 Copyright (c) 2000-2021 the FFmpeg developers\n" + Libraries);
        await CheckAsync("release 4.4", "ffmpeg version 4.4 Copyright (c) 2000-2021 the FFmpeg developers\n" + Libraries);
        await CheckAsync("git build, libraries new enough", "ffmpeg version N-112233-gabcdef0123 Copyright (c) 2000-2024 the FFmpeg developers\n" + Libraries);
        await CheckAsync("git build, an old libavcodec", "ffmpeg version N-112233-gabcdef0123 Copyright (c) 2000-2024 the FFmpeg developers\n" + Libraries.Replace("libavcodec     61.  3.100", "libavcodec     57. 10.100", System.StringComparison.Ordinal));
        await CheckAsync("git build, no libswresample", "ffmpeg version N-112233-gabcdef0123 Copyright (c) 2000-2024 the FFmpeg developers\n" + Libraries.Replace("libswresample   5.  1.100 /  5.  1.100", string.Empty, System.StringComparison.Ordinal));
        await CheckAsync("no output", string.Empty);
        await CheckAsync("release 7.0.1, filters without options", original, "  nothing of interest here\n");
        await CheckAsync("release 7.0.1 again", original);

        RecordedOutput.Verify(Suite, "encoder-versions", output.ToString().TrimEnd('\n'));
    }
}
