using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Migrations.Routines;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that makes every user data row an item holds for a user say the same thing,
/// run on movies left as older servers left them: one with a row under its own key and two older
/// rows under keys of earlier incarnations (one played more recently, a favourite, the other
/// played long ago), one whose older row agrees with its own, and one with its own row alone.
/// The migration is run twice. Recorded: each movie's rows, and before the migration the state
/// the server reports (after it, the server still serves what it holds in memory, as the
/// migration normally runs before the server starts).
/// </summary>
/// <remarks>
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container, and the older rows are written to the database directly.
/// </remarks>
public sealed class HarmonizeUserDataAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "HarmonizeUserData";

    private readonly AcceptanceApplicationFactory _factory;

    public HarmonizeUserDataAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HarmonizeUserData_MatchRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var userId = Guid.Parse(user);
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "harmonize-user-data-" + Path.GetFileName(_factory.Root));

        foreach (var name in new[] { "Conflicting (2020)", "Agreeing (2021)", "Alone (2022)" })
        {
            OfflineLibraries.Write(root, $"{name}/{name}.mkv");
        }

        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Harmonize User Data", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var movies = JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .Where(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))
            .ToDictionary(m => Path.GetFileNameWithoutExtension(m["Path"]!.GetValue<string>()), m => Guid.Parse(m["Id"]!.GetValue<string>()), StringComparer.Ordinal);

        // The state the user produced on this server.
        foreach (var (name, id) in movies)
        {
            var body = new JsonObject { ["PlaybackPositionTicks"] = 1_200_000_000L, ["PlayCount"] = 1, ["Played"] = false, ["IsFavorite"] = false, ["LastPlayedDate"] = "2024-03-01T20:00:00Z" };
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri($"/UserItems/{id:N}/UserData?userId={user}", UriKind.Relative), content, token);
            recorder.Note($"{name}: progress saved: {(int)response.StatusCode}");
        }

        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        async Task NoteAsync(string title, bool served = true)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                foreach (var (name, id) in movies.OrderBy(m => m.Key, StringComparer.Ordinal))
                {
                    var rows = await context.UserData.Where(u => u.ItemId.Equals(id) && u.UserId.Equals(userId)).ToListAsync(token);
                    var described = rows
                        .Select(r => $"{(r.CustomDataKey.StartsWith("older-", StringComparison.Ordinal) ? r.CustomDataKey : "own key")}: position {r.PlaybackPositionTicks}, plays {r.PlayCount}, played {r.Played}, favourite {r.IsFavorite}, last {r.LastPlayedDate:yyyy-MM-dd}")
                        .Order(StringComparer.Ordinal);
                    recorder.Note($"{name} rows: {string.Join(" | ", described)}");
                    if (!served)
                    {
                        continue;
                    }

                    var data = JsonNode.Parse(await client.GetStringAsync($"/Items/{id:N}?userId={user}", token))!["UserData"]!;
                    recorder.Note($"{name} as served: position {data["PlaybackPositionTicks"]}, plays {data["PlayCount"]}, played {data["Played"]}, favourite {data["IsFavorite"]}");
                }
            }
        }

        await NoteAsync("as the user left them");

        var db = await dbFactory.CreateDbContextAsync(token);
        await using (db)
        {
            UserData Older(Guid item, string key, long position, int plays, bool played, bool favourite, DateTime last)
                => new() { ItemId = item, Item = null, UserId = userId, User = null, CustomDataKey = key, PlaybackPositionTicks = position, PlayCount = plays, Played = played, IsFavorite = favourite, LastPlayedDate = last };

            db.UserData.Add(Older(movies["Conflicting (2020)"], "older-recent", 0, 3, true, true, new DateTime(2025, 6, 1, 21, 0, 0, DateTimeKind.Utc)));
            db.UserData.Add(Older(movies["Conflicting (2020)"], "older-ancient", 50_000_000, 0, false, false, new DateTime(2019, 1, 1, 12, 0, 0, DateTimeKind.Utc)));
            db.UserData.Add(Older(movies["Agreeing (2021)"], "older-same", 1_200_000_000, 1, false, false, new DateTime(2024, 3, 1, 20, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync(token);
        }

        await NoteAsync("with the rows older servers left");

        async Task MigrateAsync()
        {
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance<HarmonizeConflictingUserData>(scope.ServiceProvider);
                await routine.PerformAsync(token);
            }
        }

        await MigrateAsync();
        await NoteAsync("after the migration", served: false);

        await MigrateAsync();
        await NoteAsync("after the migration is run again", served: false);

        recorder.Verify(Suite, "flow-harmonize-user-data");
    }
}
