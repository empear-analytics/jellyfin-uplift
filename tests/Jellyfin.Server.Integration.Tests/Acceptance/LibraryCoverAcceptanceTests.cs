using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The wide covers drawn for movie libraries whose names are hard to draw: a name too long for the
/// cover, names in Arabic and Hebrew (drawn right to left), a name with characters the default
/// font lacks (Japanese and an emoji, drawn with fallback fonts), and a name
/// that starts with emoji.
/// </summary>
/// <remarks>
/// Only the status, type and size of each cover are recorded, not its bytes: the fallback fonts
/// differ between machines.
/// </remarks>
public sealed class LibraryCoverAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "LibraryCovers";

    private const string Dynamic = "Dynamic Image Provider";

    private static readonly (string Folder, string Name)[] _libraries =
    [
        ("long", "A Library Whose Name Is Far Too Long To Fit Across The Cover Even When Small"),
        ("arabic", "أفلام العائلة"),
        ("hebrew", "סרטים ישנים"),
        ("fallback", "Films 映画 🎬 Mixed"),
        ("emoji", "🎞🎥 Reels"),
    ];

    private readonly AcceptanceApplicationFactory _factory;

    public LibraryCoverAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LibraryCovers_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "librarycovers-" + Path.GetFileName(_factory.Root));

        static byte[] Jpeg(int width, int height, SKColor color)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            return data.ToArray();
        }

        var colors = new[] { SKColors.SteelBlue, SKColors.IndianRed, SKColors.SeaGreen, SKColors.Goldenrod };
        foreach (var (folder, _) in _libraries)
        {
            for (var i = 0; i < 4; i++)
            {
                var movie = $"{folder}/Cover Movie {folder} {i + 1} (200{i})";
                OfflineLibraries.Write(root, $"{movie}/Cover Movie {folder} {i + 1} (200{i}).mkv", "not real media");
                OfflineLibraries.Write(root, $"{movie}/poster.jpg", Jpeg(200, 300, colors[i]));
                OfflineLibraries.Write(root, $"{movie}/fanart.jpg", Jpeg(320, 180, colors[i]));
            }
        }

        foreach (var (folder, name) in _libraries)
        {
            await OfflineLibraries.AddAsync(_factory, client, name, "movies", Path.Combine(root, folder), imageFetchers: [Dynamic]);
        }

        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var views = JsonNode.Parse(await client.GetStringAsync("/Library/VirtualFolders", token))!.AsArray();
        var targets = _libraries
            .Select(l => (l.Folder, Id: views.FirstOrDefault(v => v!["Locations"]!.AsArray().Any(p => p!.GetValue<string>().EndsWith(Path.DirectorySeparatorChar + l.Folder, StringComparison.Ordinal)))?["ItemId"]?.GetValue<string>()))
            .ToList();

        await _factory.WhileRefreshingAsync(async () =>
        {
            foreach (var (_, id) in targets)
            {
                if (id is not null)
                {
                    using (await client.PostAsync(new Uri($"/Items/{id}/Refresh?metadataRefreshMode=Default&imageRefreshMode=FullRefresh&replaceAllImages=true", UriKind.Relative), null, token))
                    {
                    }
                }
            }
        });

        foreach (var (folder, id) in targets)
        {
            var name = views.FirstOrDefault(v => v!["ItemId"]?.GetValue<string>() == id)?["Name"]?.GetValue<string>();
            if (id is null)
            {
                recorder.Note($"{folder}: library not found");
                continue;
            }

            using var response = await client.GetAsync(new Uri($"/Items/{id}/Images/Primary", UriKind.Relative), token);
            if (!response.IsSuccessStatusCode)
            {
                recorder.Note($"{folder} \"{name}\": {(int)response.StatusCode}");
                continue;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(token);
            using var image = SKBitmap.Decode(bytes);
            recorder.Note($"{folder} \"{name}\": {(int)response.StatusCode} {response.Content.Headers.ContentType}, {image?.Width}x{image?.Height}");
        }

        recorder.Verify(Suite, "flow-library-covers");
    }
}
