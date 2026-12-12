using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The cross-origin headers the server sends with the default origins and with a list of
/// allowed origins (a simple request and a preflight, from an allowed origin and another one), and
/// where it redirects requests without a base URL and with one set while it runs.
/// </summary>
/// <remarks>
/// Redirects are not followed, so their status and target are recorded.
/// </remarks>
public sealed class CorsAndBaseUrlAcceptanceTests : IClassFixture<CorsAndBaseUrlAcceptanceTests.CorsAndBaseUrlFactory>
{
    private const string Suite = "CorsAndBaseUrl";

    private readonly CorsAndBaseUrlFactory _factory;

    public CorsAndBaseUrlAcceptanceTests(CorsAndBaseUrlFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CorsAndBaseUrl_MatchRecording()
    {
        using var authenticated = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, authenticated);
        var token = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        foreach (var header in authenticated.DefaultRequestHeaders)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
        }

        async Task SendAsync(string title, HttpMethod method, string path, string? origin = null, bool preflight = false)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (origin is not null)
            {
                request.Headers.TryAddWithoutValidation("Origin", origin);
            }

            if (preflight)
            {
                request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");
                request.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "Authorization");
            }

            using var response = await client.SendAsync(request, token);
            string Header(string name) => response.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : "-";
            var cors = origin is null ? string.Empty : $", allow origin {Header("Access-Control-Allow-Origin")}, credentials {Header("Access-Control-Allow-Credentials")}{(preflight ? $", methods {Header("Access-Control-Allow-Methods")}, headers {Header("Access-Control-Allow-Headers")}" : string.Empty)}";
            var location = response.Headers.Location is { } l ? $", to {l}" : string.Empty;
            recorder.Note($"{title}: {(int)response.StatusCode}{location}{cors}");
        }

        var configuration = _factory.Services.GetRequiredService<IServerConfigurationManager>();

        recorder.Note("-- default origins");
        await SendAsync("from any origin", HttpMethod.Get, "/System/Info/Public", "https://anywhere.example");
        await SendAsync("preflight from any origin", HttpMethod.Options, "/Sessions/Capabilities", "https://anywhere.example", preflight: true);

        recorder.Note("-- two allowed origins");
        configuration.Configuration.CorsHosts = ["https://allowed.example", "https://other-allowed.example"];
        configuration.SaveConfiguration();
        await SendAsync("from an allowed origin", HttpMethod.Get, "/System/Info/Public", "https://allowed.example");
        await SendAsync("from another origin", HttpMethod.Get, "/System/Info/Public", "https://elsewhere.example");
        await SendAsync("preflight from an allowed origin", HttpMethod.Options, "/Sessions/Capabilities", "https://other-allowed.example", preflight: true);
        await SendAsync("preflight from another origin", HttpMethod.Options, "/Sessions/Capabilities", "https://elsewhere.example", preflight: true);

        recorder.Note("-- one origin that is the wildcard");
        configuration.Configuration.CorsHosts = ["*"];
        configuration.SaveConfiguration();
        await SendAsync("from any origin", HttpMethod.Get, "/System/Info/Public", "https://anywhere.example");

        recorder.Note("-- no base URL");
        await SendAsync("the root", HttpMethod.Get, "/");
        await SendAsync("health", HttpMethod.Get, "/health");
        await SendAsync("an API path", HttpMethod.Get, "/System/Info/Public");

        recorder.Note("-- a base URL set while the server runs");
        var network = configuration.GetNetworkConfiguration();
        network.BaseUrl = "/jf";
        configuration.SaveConfiguration(NetworkConfigurationStore.StoreKey, network);
        await SendAsync("the root", HttpMethod.Get, "/");
        await SendAsync("health", HttpMethod.Get, "/health");
        await SendAsync("health with a slash", HttpMethod.Get, "/health/");
        await SendAsync("an API path without the base URL", HttpMethod.Get, "/System/Info/Public");
        await SendAsync("the base URL", HttpMethod.Get, "/jf");
        await SendAsync("the base URL with a slash", HttpMethod.Get, "/jf/");
        await SendAsync("an API path under the base URL", HttpMethod.Get, "/jf/System/Info/Public");
        await SendAsync("the base URL in other case", HttpMethod.Get, "/JF/System/Info/Public");

        network.BaseUrl = string.Empty;
        configuration.SaveConfiguration(NetworkConfigurationStore.StoreKey, network);
        await SendAsync("back without a base URL, an API path", HttpMethod.Get, "/System/Info/Public");

        recorder.Verify(Suite, "flow-cors-and-base-url");
    }

#pragma warning disable CA1034 // Nested types should not be visible: the fixture belongs to this suite alone.
    /// <summary>
    /// The acceptance server of this suite alone, as it changes the allowed origins and the base URL.
    /// </summary>
    public sealed class CorsAndBaseUrlFactory : AcceptanceApplicationFactory
    {
    }
#pragma warning restore CA1034
}
