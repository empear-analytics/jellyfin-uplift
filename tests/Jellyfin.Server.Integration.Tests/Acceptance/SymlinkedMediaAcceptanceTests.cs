using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What a movie library makes of media that are symbolic links: a link to a file, a link to a
/// link to a file, a link whose target is missing, two links that point at each other, and a
/// link to a folder; with the size the server reports for each. Where the system does not allow
/// symbolic links to be made, that is recorded instead.
/// </summary>
public sealed class SymlinkedMediaAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "SymlinkedMedia";

    private readonly AcceptanceApplicationFactory _factory;

    public SymlinkedMediaAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SymlinkedMedia_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "symlinks-" + Path.GetFileName(_factory.Root));
        var library = Path.Combine(root, "library");
        var targets = Path.Combine(root, "targets");

        OfflineLibraries.Write(targets, "Real Target.mkv", new string('x', 1234));
        OfflineLibraries.Write(targets, "Chain Target.mkv", new string('y', 2345));
        OfflineLibraries.Write(targets, "Linked Folder (2007)/Linked Folder (2007).mkv", new string('z', 3456));
        OfflineLibraries.Write(library, "Plain Movie (2001)/Plain Movie (2001).mkv", new string('p', 999));
        Directory.CreateDirectory(Path.Combine(library, "Direct Link (2002)"));
        Directory.CreateDirectory(Path.Combine(library, "Chained Link (2003)"));
        Directory.CreateDirectory(Path.Combine(library, "Broken Link (2004)"));
        Directory.CreateDirectory(Path.Combine(library, "Looped Link (2005)"));
        Directory.CreateDirectory(Path.Combine(targets, "chain"));

        try
        {
            File.CreateSymbolicLink(Path.Combine(library, "Direct Link (2002)", "Direct Link (2002).mkv"), Path.Combine(targets, "Real Target.mkv"));
            File.CreateSymbolicLink(Path.Combine(targets, "chain", "middle.mkv"), Path.Combine(targets, "Chain Target.mkv"));
            File.CreateSymbolicLink(Path.Combine(library, "Chained Link (2003)", "Chained Link (2003).mkv"), Path.Combine(targets, "chain", "middle.mkv"));
            File.CreateSymbolicLink(Path.Combine(library, "Broken Link (2004)", "Broken Link (2004).mkv"), Path.Combine(targets, "Missing Target.mkv"));
            File.CreateSymbolicLink(Path.Combine(library, "Looped Link (2005)", "Looped Link (2005).mkv"), Path.Combine(library, "Looped Link (2005)", "other.mkv.link"));
            File.CreateSymbolicLink(Path.Combine(library, "Looped Link (2005)", "other.mkv.link"), Path.Combine(library, "Looped Link (2005)", "Looped Link (2005).mkv"));
            Directory.CreateSymbolicLink(Path.Combine(library, "Linked Folder (2007)"), Path.Combine(targets, "Linked Folder (2007)"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            recorder.Note($"symbolic links cannot be made here: {ex.GetType().Name}");
            recorder.Verify(Suite, "flow-symlinked-media");
            return;
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Linked Movies", "movies", library);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path,MediaSources&enableImages=false", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]?.GetValue<string>().StartsWith(root, StringComparison.Ordinal) == true)
            .OrderBy(m => m["Name"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToList();
        foreach (var movie in movies)
        {
            var source = (movie["MediaSources"] as JsonArray)?.FirstOrDefault();
            recorder.Note($"{movie["Name"]}: path {Path.GetRelativePath(root, movie["Path"]!.GetValue<string>()).Replace('\\', '/')}, size {source?["Size"]?.ToString() ?? "-"}");
        }

        var found = movies.Select(m => m["Name"]!.GetValue<string>()).ToList();
        recorder.Note("not in the library: " + string.Join(", ", new[] { "Plain Movie", "Direct Link", "Chained Link", "Broken Link", "Looped Link", "Linked Folder" }.Where(n => !found.Any(f => f.StartsWith(n, StringComparison.Ordinal)))));
        recorder.Verify(Suite, "flow-symlinked-media");
    }
}
