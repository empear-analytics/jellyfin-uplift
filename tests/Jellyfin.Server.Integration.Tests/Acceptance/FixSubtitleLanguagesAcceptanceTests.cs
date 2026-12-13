using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Server.Migrations.Routines;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that repairs the subtitle download languages of libraries, run on libraries
/// whose languages were saved as older servers saved them: bibliographic codes ("ger", "fre"),
/// a code given twice in its two forms ("ger" and "deu"), two-letter codes and English names,
/// and a code the server does not know; and a library with no languages. The migration is run
/// twice. Recorded: each library's subtitle download languages.
/// </summary>
/// <remarks>
/// The routine is internal to the server, so it is found by name and run, as in
/// <see cref="MergeDuplicatePeopleAcceptanceTests"/>, in a scope of the server's container.
/// </remarks>
public sealed class FixSubtitleLanguagesAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "FixSubtitleLanguages";

    private readonly AcceptanceApplicationFactory _factory;

    public FixSubtitleLanguagesAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FixSubtitleLanguages_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "fix-subtitle-languages-" + Path.GetFileName(_factory.Root));

        var libraries = new[]
        {
            ("Languages Bibliographic", new[] { "ger", "fre", "eng" }),
            ("Languages Twice", new[] { "ger", "deu", "GER" }),
            ("Languages Other Forms", new[] { "sv", "English", "xx-unknown" }),
            ("Languages None", Array.Empty<string>()),
        };

        OfflineLibraries.DisableRemoteFetchers(_factory);
        foreach (var (name, _) in libraries)
        {
            OfflineLibraries.Write(root, $"{name}/Some Film (2020)/Some Film (2020).mkv");
            await OfflineLibraries.AddAsync(_factory, client, name, "movies", Path.Combine(root, name));
        }

        async Task<JsonArray> FoldersAsync()
            => JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();

        foreach (var (name, languages) in libraries)
        {
            var folder = (await FoldersAsync()).First(f => f!["Name"]!.GetValue<string>() == name)!;
            var options = folder["LibraryOptions"]!.AsObject();
            options["SubtitleDownloadLanguages"] = new JsonArray(languages.Select(l => (JsonNode)l).ToArray());
            var body = new JsonObject { ["Id"] = folder["ItemId"]!.GetValue<string>(), ["LibraryOptions"] = options.DeepClone() };
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri("/Library/VirtualFolders/LibraryOptions", UriKind.Relative), content, token);
            recorder.Note($"{name}: languages [{string.Join(", ", languages)}] saved: {(int)response.StatusCode}");
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            foreach (var folder in (await FoldersAsync()).OfType<JsonObject>().Where(f => f["Name"]!.GetValue<string>().StartsWith("Languages ", StringComparison.Ordinal)).OrderBy(f => f["Name"]!.GetValue<string>(), StringComparer.Ordinal))
            {
                var languages = folder["LibraryOptions"]?["SubtitleDownloadLanguages"] as JsonArray ?? [];
                recorder.Note($"{folder["Name"]}: [{string.Join(", ", languages.Select(l => l!.ToString()))}]");
            }
        }

        await NoteAsync("as saved");

        async Task MigrateAsync()
        {
            var type = typeof(MergeDuplicatePeople).Assembly.GetType("Jellyfin.Server.Migrations.Routines.FixLibrarySubtitleDownloadLanguages", true)!;
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
                await (Task)type.GetMethod("PerformAsync")!.Invoke(routine, [token])!;
            }
        }

        await MigrateAsync();
        await NoteAsync("after the migration");

        await MigrateAsync();
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-fix-subtitle-languages");
    }
}
