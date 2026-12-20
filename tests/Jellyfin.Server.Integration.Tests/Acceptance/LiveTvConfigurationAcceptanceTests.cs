using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Guide;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for configuring live TV over HTTP: tuner hosts, listings providers and
/// channel mappings, each followed by the guide refresh they start.
/// </summary>
/// <remarks>
/// A class of its own, so its server is not the one <see cref="LiveTvAcceptanceTests"/> reads
/// from. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class LiveTvConfigurationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LiveTv";

    private readonly AcceptanceApplicationFactory _factory;

    public LiveTvConfigurationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ConfigureTunerAndListings_MatchesRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var (m3u, xmltv) = LiveTvGuide.WriteFiles(_factory);

        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/Channels");
        var tuner = LiveTvGuide.Property(await recorder.SendAsync(HttpMethod.Post, "/LiveTv/TunerHosts", LiveTvGuide.TunerHostJson(m3u, "Configured tuner")), "Id");
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/Channels?sortBy=SortName");
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/Programs");

        await recorder.SendAsync(HttpMethod.Post, "/LiveTv/ListingProviders?validateListings=true", LiveTvGuide.ListingsProviderJson(m3u + ".missing.xml"));
        var provider = LiveTvGuide.Property(await recorder.SendAsync(HttpMethod.Post, "/LiveTv/ListingProviders?validateListings=true", LiveTvGuide.ListingsProviderJson(xmltv)), "Id");
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/Programs?sortBy=StartDate,SortName&limit=4");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/ListingProviders/Lineups?id={provider}");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/ChannelMappingOptions?providerId={provider}");

        await recorder.SendAsync(
            HttpMethod.Post,
            "/LiveTv/ChannelMappings",
            $$"""{"ProviderId":"{{provider}}","TunerChannelId":"news.acc","ProviderChannelId":"kids.acc"}""");
        await recorder.SendAsync(HttpMethod.Get, $"/LiveTv/ChannelMappingOptions?providerId={provider}");
        await recorder.SendAsync(
            HttpMethod.Post,
            "/LiveTv/ChannelMappings",
            $$"""{"ProviderId":"{{provider}}","TunerChannelId":"news.acc","ProviderChannelId":"news.acc"}""");

        await recorder.SendAsync(HttpMethod.Delete, $"/LiveTv/ListingProviders?id={provider}");
        await recorder.SendAsync(HttpMethod.Delete, $"/LiveTv/TunerHosts?id={tuner}");
        await _factory.RunTaskAsync<RefreshGuideScheduledTask>();
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/Channels");
        await recorder.SendAsync(HttpMethod.Get, "/LiveTv/Info");

        recorder.Verify(Suite, "flow-configure-tuner-and-listings");
    }
}
