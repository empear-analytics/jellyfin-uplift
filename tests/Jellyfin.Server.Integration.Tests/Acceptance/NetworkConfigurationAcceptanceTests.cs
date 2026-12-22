using System;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Acceptance tests for the network settings, which the server applies at once: local subnets
/// and addresses, published server URLs, IPv6, virtual interfaces, known proxies, the remote
/// address filter and remote access; and what the server then says about its address and about
/// the caller's.
/// </summary>
/// <remarks>
/// A class of its own, as the settings apply to the whole server. The test server's requests
/// come from 127.0.0.1. Set JELLYFIN_ACCEPTANCE_RECORD=1 to (re)record.
/// </remarks>
[TestCaseOrderer(typeof(OrdinalTestCaseOrderer))]
public sealed class NetworkConfigurationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "Network";

    private readonly AcceptanceApplicationFactory _factory;

    public NetworkConfigurationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NetworkSettings_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var original = JsonNode.Parse(await recorder.SendAsync(HttpMethod.Get, "/System/Configuration/network"))!.AsObject();

        var variants = new (string Name, Action<JsonObject> Change)[]
        {
            ("local subnets and addresses", c =>
            {
                c["LocalNetworkSubnets"] = new JsonArray("192.168.50.0/24", "10.0.0.0/8", "fd00::/8", "not-a-subnet", "300.1.1.1/24");
                c["LocalNetworkAddresses"] = new JsonArray("127.0.0.1", "not-an-address");
            }),
            ("published server URLs", c => c["PublishedServerUriBySubnet"] = new JsonArray(
                "127.0.0.1/8=http://loopback.example.org:8096",
                "internal=http://lan.example.org/other-base",
                "external=https://public.example.org",
                "192.168.50.0/24=http://lan50.example.org",
                "lo=http://interface.example.org",
                "no-equals-sign",
                "all=")),
            ("published URL for all", c => c["PublishedServerUriBySubnet"] = new JsonArray("all=https://everyone.example.org:8920")),
            ("IPv6 on, IPv4 off", c =>
            {
                c["EnableIPv6"] = true;
                c["EnableIPv4"] = false;
            }),
            ("virtual interfaces ignored", c =>
            {
                c["IgnoreVirtualInterfaces"] = true;
                c["VirtualInterfaceNames"] = new JsonArray("veth", "lo", "docker");
            }),
            ("known proxies", c => c["KnownProxies"] = new JsonArray("127.0.0.1", "10.1.1.1", "192.168.0.0/16", "::1")),
            ("remote filter, allow list", c =>
            {
                c["RemoteIPFilter"] = new JsonArray("203.0.113.0/24", "198.51.100.7");
                c["IsRemoteIPFilterBlacklist"] = false;
            }),
            ("remote filter, block list of the caller", c =>
            {
                c["RemoteIPFilter"] = new JsonArray("127.0.0.1");
                c["IsRemoteIPFilterBlacklist"] = true;
            }),
            ("remote access off", c => c["EnableRemoteAccess"] = false),
            ("local subnet that leaves out the caller", c =>
            {
                c["LocalNetworkSubnets"] = new JsonArray("192.168.50.0/24");
                c["EnableRemoteAccess"] = false;
            }),
            ("ports and HTTPS", c =>
            {
                c["InternalHttpPort"] = 18096;
                c["PublicHttpPort"] = 28096;
                c["PublicHttpsPort"] = 28920;
                c["RequireHttps"] = true;
            })
        };

        foreach (var (name, change) in variants)
        {
            recorder.Note($"-- {name}");
            var configuration = original.DeepClone().AsObject();
            change(configuration);
            await recorder.SendAsync(HttpMethod.Post, "/System/Configuration/network", configuration.ToJsonString());
            await recorder.SendAsync(HttpMethod.Get, "/System/Info");
            await recorder.SendAsync(HttpMethod.Get, "/System/Info/Public");
            await recorder.SendAsync(HttpMethod.Get, "/System/Endpoint");
        }

        recorder.Note("-- back to the original settings");
        await recorder.SendAsync(HttpMethod.Post, "/System/Configuration/network", original.ToJsonString());
        await recorder.SendAsync(HttpMethod.Get, "/System/Info/Public");
        await recorder.SendAsync(HttpMethod.Get, "/System/Configuration/network");

        recorder.Verify(Suite, "flow-network-settings");
    }
}
