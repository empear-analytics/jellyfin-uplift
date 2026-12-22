using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Networking.Manager;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Who may reach the server, and which address it gives them, for clients on different networks:
/// the server's network interfaces are mocked (two private networks and a public one, and an
/// IPv6 one), and requests come from loopback, from each private network, and from public IPv4
/// and IPv6 addresses, under remote access on and off, an allowlist, a blocklist, narrower local
/// subnets, a bind address, and published server URLs. Only documentation and private address
/// ranges are used.
/// </summary>
public sealed class NetworkAccessAcceptanceTests : IClassFixture<NetworkAccessAcceptanceTests.NetworkAccessFactory>
{
    private const string Suite = "NetworkAccess";

    private const string Interfaces = "10.20.30.40/24,2,eth2|172.16.5.1/16,3,eth3|203.0.113.10/24,4,eth4|2001:db8:1::10/64,5,eth5";

    private static readonly (string Name, IPAddress? Address)[] _clients =
    [
        ("loopback", null),
        ("first LAN", IPAddress.Parse("10.20.30.99")),
        ("second LAN", IPAddress.Parse("172.16.9.9")),
        ("public", IPAddress.Parse("198.51.100.7")),
        ("other public", IPAddress.Parse("192.0.2.55")),
        ("public IPv6", IPAddress.Parse("2001:db8:ffff::5")),
    ];

    private readonly NetworkAccessFactory _factory;

    public NetworkAccessAcceptanceTests(NetworkAccessFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task NetworkAccess_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var original = await client.GetStringAsync("/System/Configuration/network", token);

        var settings = new (string Name, Action<JsonObject> Change)[]
        {
            ("the mocked interfaces", _ => { }),
            ("published server URLs", c => c["PublishedServerUriBySubnet"] = new JsonArray("10.20.30.0/24=https://lan.example.org/jf", "external=https://public.example.org/media", "eth3=http://second.example.org:8080")),
            ("one published URL for all", c => c["PublishedServerUriBySubnet"] = new JsonArray("all=https://everyone.example.org")),
            ("bound to the second LAN address", c => c["LocalNetworkAddresses"] = new JsonArray("172.16.5.1")),
            ("only the first LAN is local", c => c["LocalNetworkSubnets"] = new JsonArray("10.20.30.0/24")),
            ("IPv6 on", c => c["EnableIPv6"] = true),
            ("IPv6 only", c =>
            {
                c["EnableIPv6"] = true;
                c["EnableIPv4"] = false;
            }),
            ("remote access off", c => c["EnableRemoteAccess"] = false),
            ("an allowlist of one public network", c =>
            {
                c["RemoteIPFilter"] = new JsonArray("198.51.100.0/24");
                c["IsRemoteIPFilterBlacklist"] = false;
            }),
            ("a blocklist of one public address", c =>
            {
                c["RemoteIPFilter"] = new JsonArray("198.51.100.7");
                c["IsRemoteIPFilterBlacklist"] = true;
            }),

            // A finding: an emptied filter list leaves the last filter in place, now read as an
            // allowlist, so only the address that was blocked gets in.
            ("the filter emptied again", _ => { }),
        };

        try
        {
            NetworkManager.MockNetworkSettings = Interfaces;
            foreach (var (name, change) in settings)
            {
                var configuration = JsonNode.Parse(original)!.AsObject();
                change(configuration);
                using (var saved = await client.PostAsync(new Uri("/System/Configuration/network", UriKind.Relative), new StringContent(configuration.ToJsonString(), Encoding.UTF8, "application/json"), token))
                {
                    recorder.Note($"-- {name} (saved {(int)saved.StatusCode})");
                }

                foreach (var (clientName, address) in _clients)
                {
                    var (publicStatus, publicBody) = await SendAsync("/System/Info/Public", address, authenticated: false);
                    var local = publicStatus == 200 ? JsonNode.Parse(publicBody)!["LocalAddress"]?.ToString() : "-";
                    var (endpointStatus, endpointBody) = await SendAsync("/System/Endpoint", address, authenticated: true);
                    var endpoint = endpointStatus == 200 ? JsonNode.Parse(endpointBody)! : null;
                    recorder.Note($"{clientName}: public info {publicStatus} at {local}; endpoint {endpointStatus}{(endpoint is null ? string.Empty : $" local {endpoint["IsLocal"]} in network {endpoint["IsInNetwork"]}")}");
                }
            }
        }
        finally
        {
            NetworkManager.MockNetworkSettings = string.Empty;
            using (await client.PostAsync(new Uri("/System/Configuration/network", UriKind.Relative), new StringContent(original, Encoding.UTF8, "application/json"), token))
            {
            }
        }

        recorder.Verify(Suite, "flow-network-access");
    }

    private async Task<(int Status, string Body)> SendAsync(string path, IPAddress? address, bool authenticated)
    {
        var context = await _factory.Server.SendAsync(
            c =>
            {
                c.Request.Method = HttpMethods.Get;
                c.Request.Path = path;
                c.Connection.RemoteIpAddress = address;
                if (authenticated)
                {
                    c.Request.Headers[AuthHelper.AuthHeaderName] = AuthHelper.DummyAuthHeader + $", Token={_factory.AccessToken}";
                }
            },
            TestContext.Current.CancellationToken);
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
    }

#pragma warning disable CA1034 // The suite's xUnit class fixture; nested to keep it with its only user
    /// <summary>
    /// The acceptance server of this suite alone, as its network settings are changed.
    /// </summary>
    public sealed class NetworkAccessFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
