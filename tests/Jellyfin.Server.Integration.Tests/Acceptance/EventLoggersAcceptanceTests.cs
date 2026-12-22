using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the activity log says when a scheduled task ends, and when a subtitle or a lyric download
/// fails. Tasks that fail with both error messages, with only the long one, and with none, after
/// running for no time up to some years; a task that is done and one that was cancelled, which are
/// not logged; a task of each kind. Downloads that fail for a movie, an episode with and without
/// numbers, a track with and without album artists, and a music video with and without artists.
/// The events go through the server's own event manager, as the task manager and the subtitle and
/// lyric managers send them. Recorded: each new entry of the activity log, read over HTTP.
/// </summary>
public sealed class EventLoggersAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "EventLoggers";

    private readonly AcceptanceApplicationFactory _factory;

    public EventLoggersAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EventLoggers_MatchRecording()
    {
        var library = await AcceptanceLibrary.GetAsync(_factory);
        using var admin = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, admin);
        var events = _factory.Services.GetRequiredService<IEventManager>();
        var workers = _factory.Services.GetRequiredService<ITaskManager>().ScheduledTasks;
        var configurable = workers.First(w => w.ScheduledTask is CleanActivityLogTask);
        var plain = workers.First(w => w.ScheduledTask is RefreshMediaLibraryTask);
        var labels = new Dictionary<string, string>();
        var seen = await LastEntryAsync(admin);

        async Task Show(string what)
        {
            var entries = JsonNode.Parse(await admin.GetStringAsync("/System/ActivityLog/Entries?hasUserId=false&limit=500", TestContext.Current.CancellationToken))!["Items"]!.AsArray()
                .Where(e => e!["Id"]!.GetValue<long>() > seen)
                .Where(e => e!["Type"]!.GetValue<string>() is "TaskFailed" or "SubtitleDownloadFailure" or "LyricDownloadFailure")
                .OrderBy(e => e!["Id"]!.GetValue<long>())
                .ToList();
            recorder.Note($"{what}: {entries.Count} new entries");
            foreach (var entry in entries)
            {
                seen = Math.Max(seen, entry!["Id"]!.GetValue<long>());
                var item = entry["ItemId"]?.GetValue<string>();
                recorder.Note($"  {entry["Type"]} [{entry["Severity"]}] {entry["Name"]}");
                recorder.Note($"    short: {entry["ShortOverview"]?.GetValue<string>() ?? "<none>"}");
                recorder.Note($"    overview: {(entry["Overview"]?.GetValue<string>() ?? "<none>").ReplaceLineEndings(" | ")}");
                recorder.Note($"    item: {(item is null ? "<none>" : labels.GetValueOrDefault(item, "<other>"))}");
            }
        }

        recorder.Note("-- scheduled tasks that end");
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var runs = new (string What, IScheduledTaskWorker Worker, TaskCompletionStatus Status, TimeSpan Time, string? Error, string? Long)[]
        {
            ("failed with both messages, after no time", configurable, TaskCompletionStatus.Failed, TimeSpan.Zero, "It broke", "At the second step"),
            ("failed with only the long message, after one second", configurable, TaskCompletionStatus.Failed, TimeSpan.FromSeconds(1), null, "Only the long story"),
            ("failed with no message, after minutes and seconds", plain, TaskCompletionStatus.Failed, new TimeSpan(0, 59, 2), string.Empty, string.Empty),
            ("failed after one hour", plain, TaskCompletionStatus.Failed, TimeSpan.FromHours(1), "Late", null),
            ("failed after a day and two hours", plain, TaskCompletionStatus.Failed, new TimeSpan(1, 2, 0, 0), "Later", null),
            ("failed after 31 days", plain, TaskCompletionStatus.Failed, TimeSpan.FromDays(31), "Much later", null),
            ("failed after 400 days, 3 hours, 4 minutes and 5 seconds", plain, TaskCompletionStatus.Failed, new TimeSpan(400, 3, 4, 5), "Over a year", null),
            ("failed after 800 days", plain, TaskCompletionStatus.Failed, TimeSpan.FromDays(800), "Over two years", null),
            ("done", configurable, TaskCompletionStatus.Completed, TimeSpan.FromSeconds(3), null, null),
            ("cancelled", plain, TaskCompletionStatus.Cancelled, TimeSpan.FromSeconds(3), null, null),
            ("aborted", plain, TaskCompletionStatus.Aborted, TimeSpan.FromSeconds(3), "Stopped", null),
        };
        foreach (var run in runs)
        {
            await events.PublishAsync(new TaskCompletionEventArgs(run.Worker, new TaskResult
            {
                StartTimeUtc = start,
                EndTimeUtc = start + run.Time,
                Status = run.Status,
                Name = run.Worker.Name,
                Key = run.Worker.ScheduledTask.Key,
                Id = run.Worker.Id,
                ErrorMessage = run.Error,
                LongErrorMessage = run.Long
            }));
            await Show(run.What);
        }

        recorder.Note("-- downloads that fail");
        var movie = library.Movies[0];
        var episode = library.Episodes[0];
        var track = library.Tracks[0];
        labels[movie.Id.ToString("N")] = "movie";
        labels[episode.Id.ToString("N")] = "episode";
        labels[track.Id.ToString("N")] = "track";
        labels[Guid.Empty.ToString("N")] = "<empty>";
        var items = new (string What, BaseItem Item)[]
        {
            ("a movie", movie),
            ("an episode", episode),
            ("an episode without numbers", new Episode { Name = "Loose End", SeriesName = "Loose Show" }),
            ("a track", track),
            ("a track without album artists", new AudioItem { Name = "Lone Song", Artists = ["Only Artist"], AlbumArtists = [] }),
            ("a music video", new MusicVideo { Name = "Clip", Artists = ["Clip Artist", "Second Artist"] }),
            ("a music video without artists", new MusicVideo { Name = "Bare Clip", Artists = [] }),
        };
        foreach (var (what, item) in items)
        {
            await events.PublishAsync(new SubtitleDownloadFailureEventArgs { Item = item, Provider = "Edge Subtitles", Exception = new InvalidOperationException("No subtitles today") });
            await events.PublishAsync(new LyricDownloadFailureEventArgs { Item = item, Provider = "Edge Lyrics", Exception = new InvalidOperationException("No lyrics today") });
            await Show(what);
        }

        recorder.Verify(Suite, "flow-event-loggers");
    }

    private static async Task<long> LastEntryAsync(System.Net.Http.HttpClient admin)
    {
        var items = JsonNode.Parse(await admin.GetStringAsync("/System/ActivityLog/Entries?limit=500", TestContext.Current.CancellationToken))!["Items"]!.AsArray();
        return items.Count == 0 ? 0 : items.Max(e => e!["Id"]!.GetValue<long>());
    }
}
