using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations;
using Jellyfin.Server.Migrations.PreStartupRoutines;
using MediaBrowser.Controller;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration, run before the server starts, that rewrites an older server's encoding.xml in
/// the current format: run with no encoding.xml, with one that is not XML, with an old one whose
/// choices are all known names in other letter cases, and with an old one whose choices are
/// unknown. Recorded: whether the file is rewritten, and the text of each rewritten file.
/// </summary>
/// <remarks>
/// The routine is made with the server's application paths, as at startup. The server's own
/// encoding.xml is put back afterwards; the server reads its encoding options once, so its
/// running state is not touched.
/// </remarks>
public sealed class EncodingOptionsMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "EncodingOptionsMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public EncodingOptionsMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EncodingOptionsMigration_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var paths = _factory.Services.GetService<ServerApplicationPaths>() ?? (ServerApplicationPaths)_factory.Services.GetRequiredService<IServerApplicationPaths>();
        var loggers = _factory.Services.GetRequiredService<ILoggerFactory>();
        var file = Path.Combine(paths.ConfigurationDirectoryPath, "encoding.xml");
        var original = File.Exists(file) ? await File.ReadAllTextAsync(file, token) : null;

        async Task RunAsync(string title, string? old)
        {
            recorder.Note("-- " + title);
            if (old is null)
            {
                File.Delete(file);
            }
            else
            {
                await File.WriteAllTextAsync(file, old, token);
            }

            new MigrateEncodingOptions(paths, loggers).Perform();

            if (!File.Exists(file))
            {
                recorder.Note("no encoding.xml");
                return;
            }

            var text = await File.ReadAllTextAsync(file, token);
            if (text == old)
            {
                recorder.Note("encoding.xml left as it was");
                return;
            }

            foreach (var line in text.Split('\n').Select(l => l.TrimEnd('\r')))
            {
                recorder.Note(line);
            }
        }

        try
        {
            await RunAsync("with no encoding.xml", null);
            await RunAsync("with an encoding.xml that is not XML", "this is not XML");
            await RunAsync(
                "with an old encoding.xml naming known choices",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <EncodingOptions xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
                  <EncodingThreadCount>3</EncodingThreadCount>
                  <TranscodingTempPath>/old/transcodes</TranscodingTempPath>
                  <EnableFallbackFont>true</EnableFallbackFont>
                  <DownMixAudioBoost>1.5</DownMixAudioBoost>
                  <DownMixStereoAlgorithm>Dave750</DownMixStereoAlgorithm>
                  <MaxMuxingQueueSize>4096</MaxMuxingQueueSize>
                  <EnableThrottling>true</EnableThrottling>
                  <ThrottleDelaySeconds>120</ThrottleDelaySeconds>
                  <HardwareAccelerationType>VAAPI</HardwareAccelerationType>
                  <EncoderAppPath>/old/ffmpeg</EncoderAppPath>
                  <VaapiDevice>/dev/dri/renderD129</VaapiDevice>
                  <EnableTonemapping>true</EnableTonemapping>
                  <TonemappingAlgorithm>Hable</TonemappingAlgorithm>
                  <TonemappingMode>MAX</TonemappingMode>
                  <TonemappingRange>TV</TonemappingRange>
                  <TonemappingDesat>0.5</TonemappingDesat>
                  <TonemappingPeak>120</TonemappingPeak>
                  <H264Crf>20</H264Crf>
                  <H265Crf>25</H265Crf>
                  <EncoderPreset>VeryFast</EncoderPreset>
                  <DeinterlaceDoubleRate>true</DeinterlaceDoubleRate>
                  <DeinterlaceMethod>bwdif</DeinterlaceMethod>
                  <EnableHardwareEncoding>false</EnableHardwareEncoding>
                  <AllowHevcEncoding>true</AllowHevcEncoding>
                  <HardwareDecodingCodecs><string>h264</string><string>hevc</string></HardwareDecodingCodecs>
                  <AllowOnDemandMetadataBasedKeyframeExtractionForExtensions><string>mkv</string></AllowOnDemandMetadataBasedKeyframeExtractionForExtensions>
                </EncodingOptions>
                """);
            await RunAsync(
                "with an old encoding.xml naming unknown choices",
                """
                <?xml version="1.0" encoding="utf-8"?>
                <EncodingOptions>
                  <HardwareAccelerationType>warp drive</HardwareAccelerationType>
                  <TonemappingAlgorithm>sparkle</TonemappingAlgorithm>
                  <TonemappingMode>sideways</TonemappingMode>
                  <TonemappingRange>bwdif</TonemappingRange>
                  <EncoderPreset>instant</EncoderPreset>
                  <DeinterlaceMethod>sideways</DeinterlaceMethod>
                </EncodingOptions>
                """);
        }
        finally
        {
            if (original is null)
            {
                File.Delete(file);
            }
            else
            {
                await File.WriteAllTextAsync(file, original, token);
            }
        }

        recorder.Verify(Suite, "flow-encoding-options-migration");
    }
}
