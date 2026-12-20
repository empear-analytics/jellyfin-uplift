using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Waits after a scan until no show under a folder of the test is named after a folder above its
/// own. Right after the first scan a show sometimes has the name of a folder above it (such as
/// the test's media folder) instead of its own; that race is a finding of its own, and suites
/// that record show names wait for it to pass.
/// </summary>
internal static class SeriesNames
{
    /// <summary>
    /// Waits up to ten seconds for the names to settle, then refreshes the shows still misnamed
    /// and waits again.
    /// </summary>
    /// <param name="factory">The server.</param>
    /// <param name="client">A client of a user who sees the shows.</param>
    /// <param name="user">That user's id.</param>
    /// <param name="root">The test's media folder.</param>
    /// <param name="pathPrefix">The start of the shows' paths as the server gives them, when it substitutes them; by default the media folder.</param>
    /// <returns>A task that ends when no show is misnamed, or after the second wait.</returns>
    public static async Task SettleAsync(AcceptanceApplicationFactory factory, HttpClient client, string user, string root, string? pathPrefix = null)
    {
        if (await WaitAsync(client, user, root, pathPrefix ?? root) is not { Length: > 0 } misnamed)
        {
            return;
        }

        await factory.WhileRefreshingAsync(async () =>
        {
            foreach (var id in misnamed)
            {
                using (await client.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=Default", UriKind.Relative), null, TestContext.Current.CancellationToken))
                {
                }
            }
        });
        await WaitAsync(client, user, root, pathPrefix ?? root);
    }

    private static async Task<string[]> WaitAsync(HttpClient client, string user, string root, string pathPrefix)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var shows = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Series&fields=Path", TestContext.Current.CancellationToken))!["Items"]!.AsArray();
            var misnamed = shows
                .Where(s => s!["Path"]?.GetValue<string>() is { } path && path.StartsWith(pathPrefix, StringComparison.Ordinal) && IsAboveName(path, root, s["Name"]?.GetValue<string>()))
                .Select(s => s!["Id"]!.GetValue<string>())
                .ToArray();
            if (misnamed.Length == 0 || DateTime.UtcNow > deadline)
            {
                return misnamed;
            }

            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }

    private static bool IsAboveName(string path, string root, string? name)
    {
        if (string.Equals(Path.GetFileName(root), name, StringComparison.Ordinal))
        {
            return true;
        }

        for (var folder = Path.GetDirectoryName(path); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
        {
            if (string.Equals(Path.GetFileName(folder), name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
