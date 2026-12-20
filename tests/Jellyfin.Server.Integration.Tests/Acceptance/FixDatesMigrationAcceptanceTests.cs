using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Migrations.Routines;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The migration that turns the dates older servers stored in local time into universal time, run
/// on a movie whose dates, chapter image date and image date were left as they left them: some
/// set, some the empty date (the first of January of the year 1), some not set. The migration is
/// run twice. Recorded: what became of each date, as unchanged, cleared, or moved by the local
/// offset, so the recording does not depend on the time zone of the machine. The database turns a
/// date written in local time into universal time as it stores it, so what is left for the
/// migration is clearing the empty dates.
/// </summary>
/// <remarks>
/// The migration does nothing where local time is universal time, so the test is skipped there.
/// As in <see cref="MergeDuplicatePeopleAcceptanceTests"/>, the routine is run in a scope of the
/// server's container, and the dates are written to the database directly.
/// </remarks>
public sealed class FixDatesMigrationAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "FixDatesMigration";

    private readonly AcceptanceApplicationFactory _factory;

    public FixDatesMigrationAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FixDatesMigration_MatchRecording()
    {
        Assert.SkipWhen(TimeZoneInfo.Local.Equals(TimeZoneInfo.Utc), "The migration does nothing where local time is universal time.");

        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var user = JsonNode.Parse(await client.GetStringAsync("/Users/Me", token))!["Id"]!.GetValue<string>();
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "fix-dates-" + Path.GetFileName(_factory.Root));

        OfflineLibraries.Write(root, "Dated (2020)/Dated (2020).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Fix Dates", "movies", root);
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        var id = Guid.Parse(JsonNode.Parse(await client.GetStringAsync($"/Items?userId={user}&recursive=true&includeItemTypes=Movie&fields=Path", token))!["Items"]!.AsArray()
            .OfType<JsonObject>()
            .First(m => m["Path"]!.GetValue<string>().StartsWith(root, StringComparison.Ordinal))["Id"]!.GetValue<string>());
        var imageId = Guid.Parse("8c8c8c8c-0000-4000-8000-000000000001");

        var set = new DateTime(2024, 7, 15, 18, 30, 0, DateTimeKind.Unspecified);
        var empty = new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var dbFactory = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        var db = await dbFactory.CreateDbContextAsync(token);
        await using (db)
        {
            await db.BaseItems.Where(b => b.Id.Equals(id)).ExecuteUpdateAsync(
                s => s.SetProperty(b => b.DateCreated, set)
                    .SetProperty(b => b.DateModified, empty)
                    .SetProperty(b => b.DateLastMediaAdded, (DateTime?)null)
                    .SetProperty(b => b.DateLastRefreshed, set)
                    .SetProperty(b => b.DateLastSaved, empty),
                token);
            var item = await db.BaseItems.SingleAsync(b => b.Id.Equals(id), token);
            db.Chapters.Add(new Chapter { ItemId = id, Item = item, ChapterIndex = 0, StartPositionTicks = 0, Name = "Opening", ImageDateModified = set });
            db.Chapters.Add(new Chapter { ItemId = id, Item = item, ChapterIndex = 1, StartPositionTicks = 600_000_000, Name = "Middle", ImageDateModified = empty });
            db.BaseItemImageInfos.Add(new BaseItemImageInfo { Id = imageId, ItemId = id, Item = item, Path = "poster.jpg", ImageType = ImageInfoImageType.Primary, Width = 10, Height = 15, DateModified = set });
            await db.SaveChangesAsync(token);
        }

        string Describe(DateTime? stored)
        {
            if (stored is null)
            {
                return "not set";
            }

            var value = DateTime.SpecifyKind(stored.Value, DateTimeKind.Unspecified);
            if (value == set)
            {
                return "as written";
            }

            if (value == empty)
            {
                return "the empty date";
            }

            return value == DateTime.SpecifyKind(set, DateTimeKind.Local).ToUniversalTime() ? "moved by the local offset" : "another date";
        }

        async Task NoteAsync(string title)
        {
            recorder.Note("-- " + title);
            var context = await dbFactory.CreateDbContextAsync(token);
            await using (context)
            {
                var item = await context.BaseItems.AsNoTracking().SingleAsync(b => b.Id.Equals(id), token);
                recorder.Note($"movie: created {Describe(item.DateCreated)}, modified {Describe(item.DateModified)}, last media added {Describe(item.DateLastMediaAdded)}, last refreshed {Describe(item.DateLastRefreshed)}, last saved {Describe(item.DateLastSaved)}");
                foreach (var chapter in await context.Chapters.AsNoTracking().Where(c => c.ItemId.Equals(id)).OrderBy(c => c.ChapterIndex).ToListAsync(token))
                {
                    recorder.Note($"chapter {chapter.Name}: image modified {Describe(chapter.ImageDateModified)}");
                }

                var image = await context.BaseItemImageInfos.AsNoTracking().SingleAsync(i => i.Id.Equals(imageId), token);
                recorder.Note($"image: modified {Describe(image.DateModified)}");
            }
        }

        await NoteAsync("as an older server left them");

        async Task MigrateAsync()
        {
            var scope = _factory.Services.CreateAsyncScope();
            await using (scope)
            {
                var routine = ActivatorUtilities.CreateInstance<FixDates>(scope.ServiceProvider);
                await routine.PerformAsync(token);
            }
        }

        await MigrateAsync();
        await NoteAsync("after the migration");

        await MigrateAsync();
        await NoteAsync("after the migration is run again");

        recorder.Verify(Suite, "flow-fix-dates-migration");
    }
}
