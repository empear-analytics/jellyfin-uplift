using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// Movies whose files are symbolic links: a link to a file, a chain of links to a file, a chain
/// that ends at a file that is gone, a loop of links, a link to a link that is gone, and a plain
/// file. The files linked to lie outside the library. Recorded: which movies the scan finds, with
/// their size and path, and the path and size of the source the server would play.
/// </summary>
/// <remarks>
/// Where symbolic links cannot be made (Windows without the right to make them), that is recorded
/// and the rest is skipped.
/// </remarks>
public sealed class SymlinkTargetsAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SymlinkTargets";

    private readonly AcceptanceApplicationFactory _factory;

    public SymlinkTargetsAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SymlinkTargets_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var stamp = Path.GetFileName(_factory.Root);
        var movies = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "symlink-movies-" + stamp);
        var store = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "symlink-store-" + stamp);
        Directory.CreateDirectory(store);

        void Real(string name, int size) => File.WriteAllBytes(Path.Combine(store, name), Encoding.ASCII.GetBytes(new string('x', size)));

        void Link(string path, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.CreateSymbolicLink(path, target);
        }

        string Movie(string name) => Path.Combine(movies, name, name + ".mkv");

        try
        {
            Real("real-a.mkv", 1000);
            Real("real-b.mkv", 2000);
            Link(Movie("Linked (2020)"), Path.Combine(store, "real-a.mkv"));
            Link(Path.Combine(store, "hop2.mkv"), Path.Combine(store, "real-b.mkv"));
            Link(Path.Combine(store, "hop1.mkv"), Path.Combine(store, "hop2.mkv"));
            Link(Movie("Chained (2021)"), Path.Combine(store, "hop1.mkv"));
            Link(Path.Combine(store, "hop3.mkv"), Path.Combine(store, "gone.mkv"));
            Link(Movie("Broken Chain (2022)"), Path.Combine(store, "hop3.mkv"));
            Link(Path.Combine(store, "loop1.mkv"), Path.Combine(store, "loop2.mkv"));
            Link(Path.Combine(store, "loop2.mkv"), Path.Combine(store, "loop1.mkv"));
            Link(Movie("Loop (2023)"), Path.Combine(store, "loop1.mkv"));
            Link(Movie("Dangling (2024)"), Path.Combine(store, "never-there.mkv"));
            OfflineLibraries.Write(movies, "Plain (2025)/Plain (2025).mkv", new string('x', 3000));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            recorder.Note("symbolic links cannot be made here");
            recorder.Verify(Suite, "flow-symlink-targets");
            return;
        }

        recorder.Note("symbolic links made");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Symlink Movies", "movies", movies);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        string Rel(string? path)
        {
            if (path is null)
            {
                return "-";
            }

            path = path.Replace('\\', '/');
            foreach (var (root, label) in new[] { (movies, "movies"), (store, "store") })
            {
                var plain = root.Replace('\\', '/');
                var index = path.IndexOf(plain, StringComparison.Ordinal);
                if (index >= 0)
                {
                    return label + path[(index + plain.Length)..];
                }
            }

            return "?";
        }

        // A link that leads nowhere has the length of the path it holds, which differs from machine to machine.
        var linkLengths = new[] { "loop2.mkv", "loop1.mkv", "hop2.mkv", "hop1.mkv", "gone.mkv", "hop3.mkv", "never-there.mkv", "real-a.mkv", "real-b.mkv" }
            .Select(n => Encoding.UTF8.GetByteCount(Path.Combine(store, n)).ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToHashSet(StringComparer.Ordinal);
        string Size(JsonNode? size) => size is null ? "-" : linkLengths.Contains(size.ToString()) ? "<length of the link>" : size.ToString();

        var found = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaSources&enableImages=false", token))!["Items"]!.AsArray()
            .Where(m => m!["Path"]!.GetValue<string>().Replace('\\', '/').Contains(movies.Replace('\\', '/'), StringComparison.Ordinal))
            .OrderBy(m => m!["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        recorder.Note($"movies found: {found.Count}");
        foreach (var movie in found)
        {
            var source = movie!["MediaSources"]?.AsArray().FirstOrDefault();
            recorder.Note($"-- {movie["Name"]}: item at {Rel(movie["Path"]?.GetValue<string>())}, listed source size {Size(source?["Size"])}");
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri($"/Items/{movie["Id"]}/PlaybackInfo?userId={user}", UriKind.Relative), content, token);
            var info = response.IsSuccessStatusCode ? JsonNode.Parse(await response.Content.ReadAsStringAsync(token)) : null;
            foreach (var playable in info?["MediaSources"]?.AsArray() ?? [])
            {
                recorder.Note($"   playback source at {Rel(playable!["Path"]?.GetValue<string>())}, size {Size(playable["Size"])}");
            }

            if (info is null)
            {
                recorder.Note($"   playback info: {(int)response.StatusCode}");
            }
        }

        recorder.Verify(Suite, "flow-symlink-targets");
    }
}
