using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// What the database clean-up task says and reports while it removes items whose parent is gone:
/// a run that is cancelled before it starts, then a run over a dead movie with extracted data, a
/// dead movie without any, a dead folder without a path and a dead movie one of whose extracted
/// folders cannot be deleted. Recorded: per run, the task's own log lines, the progress it
/// reported (in order of size, as each report is posted on its own), which items are left and which
/// extracted folders are there.
/// </summary>
/// <remarks>
/// A class of its own. The task is run in process with a logger of its own, so that its lines can
/// be read; the dead items are made in process below the placeholder item, as in DeadItems. The
/// folder that cannot be deleted holds a file in a read-only sub-folder (on Windows a read-only
/// file); it is made writable again at the end.
/// </remarks>
public sealed class CleanDatabaseRunAcceptanceTests : IClassFixture<AcceptanceApplicationFactory>
{
    private const string Suite = "CleanDatabaseRun";

    private readonly AcceptanceApplicationFactory _factory;

    public CleanDatabaseRunAcceptanceTests(AcceptanceApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CleanDatabaseRun_MatchesRecording()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync();
        var recorder = new HttpRecorder(_factory, client);
        var token = TestContext.Current.CancellationToken;
        var root = Path.Combine(AcceptanceApplicationFactory.MediaFolder, "clean-run-" + Path.GetFileName(_factory.Root));
        var libraryManager = _factory.Services.GetRequiredService<ILibraryManager>();
        var pathManager = _factory.Services.GetRequiredService<IPathManager>();
        var dbProvider = _factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();

        OfflineLibraries.Write(root, "movies/Alive (2020)/Alive (2020).mkv");
        OfflineLibraries.Write(root, "movies/Alive (2020)/Alive (2020).nfo", "<?xml version=\"1.0\" encoding=\"utf-8\"?><movie><title>Alive</title></movie>");
        OfflineLibraries.Write(root, "elsewhere/Dead With Data (2021).mkv");
        OfflineLibraries.Write(root, "elsewhere/Dead Bare (2022).mkv");
        OfflineLibraries.Write(root, "elsewhere/Dead Stuck (2023).mkv");
        OfflineLibraries.DisableRemoteFetchers(_factory);
        await OfflineLibraries.AddAsync(_factory, client, "Clean Run Movies", "movies", Path.Combine(root, "movies"));
        await _factory.ScanLibraryAsync();
        await _factory.WhileRefreshingAsync(() => Task.CompletedTask);

        static Guid IdOf(string name) => new(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance-clean-run/" + name)).AsSpan(0, 16));
        var alive = libraryManager.GetItemList(new InternalItemsQuery { Name = "Alive", Recursive = true }).Single(i => i.Path?.StartsWith(root, StringComparison.Ordinal) == true);
        var withData = new Movie { Id = IdOf("with-data"), Name = "Dead With Data", Path = Path.Combine(root, "elsewhere", "Dead With Data (2021).mkv"), ParentId = BaseItemRepository.PlaceholderId };
        var bare = new Movie { Id = IdOf("bare"), Name = "Dead Bare", Path = Path.Combine(root, "elsewhere", "Dead Bare (2022).mkv"), ParentId = BaseItemRepository.PlaceholderId };
        var pathless = new Folder { Id = IdOf("pathless"), Name = "Dead Pathless Folder", ParentId = BaseItemRepository.PlaceholderId };
        var stuck = new Movie { Id = IdOf("stuck"), Name = "Dead Stuck", Path = Path.Combine(root, "elsewhere", "Dead Stuck (2023).mkv"), ParentId = BaseItemRepository.PlaceholderId };
        foreach (var item in new BaseItem[] { withData, bare, pathless, stuck })
        {
            libraryManager.CreateItem(item, null);
        }

        var extracted = new Dictionary<string, IReadOnlyList<string>>
        {
            ["Alive"] = pathManager.GetExtractedDataPaths(alive),
            ["Dead With Data"] = pathManager.GetExtractedDataPaths(withData),
            ["Dead Bare"] = pathManager.GetExtractedDataPaths(bare),
            ["Dead Stuck"] = pathManager.GetExtractedDataPaths(stuck),
        };
        foreach (var name in new[] { "Alive", "Dead With Data", "Dead Stuck" })
        {
            foreach (var path in extracted[name])
            {
                Directory.CreateDirectory(path);
                await File.WriteAllTextAsync(Path.Combine(path, "extracted.bin"), "extracted", token);
            }
        }

        // The first extracted folder of Dead Stuck (its attachments) cannot be deleted.
        var locked = Path.Combine(extracted["Dead Stuck"][0], "locked");
        var lockedFile = Path.Combine(locked, "font.ttf");
        Directory.CreateDirectory(locked);
        await File.WriteAllTextAsync(lockedFile, "font", token);
        Lock(true);

        var items = new (string Name, Guid Id)[] { ("Alive", alive.Id), ("Dead With Data", withData.Id), ("Dead Bare", bare.Id), ("Dead Pathless Folder", pathless.Id), ("Dead Stuck", stuck.Id) };
        try
        {
            using (var cancelled = new CancellationTokenSource())
            {
                await cancelled.CancelAsync();
                await RunAsync("a run cancelled before it starts", cancelled.Token);
            }

            await RunAsync("a run", token);
            await RunAsync("a second run, with nothing left to clean", token);
        }
        finally
        {
            Lock(false);
        }

        recorder.Verify(Suite, "flow-clean-database-run");

        async Task RunAsync(string step, CancellationToken runToken)
        {
            recorder.Note($"== {step}");
            var logger = new CollectingLogger();
            var progress = new ProgressLog();
            var task = new CleanDatabaseScheduledTask(libraryManager, logger, dbProvider, pathManager);
            try
            {
                await task.Run(progress, runToken);
                recorder.Note("the run ended");
            }
            catch (OperationCanceledException ex)
            {
                recorder.Note($"the run threw {ex.GetType().Name}");
            }

            // Each report is posted to the thread pool by the Progress<double> in between, so the
            // values arrive in any order and some time after the run.
            var values = await progress.SettleAsync(token);
            recorder.Note("progress reported: " + string.Join(" ", values.Order().Select(v => v.ToString("0.##", CultureInfo.InvariantCulture))));
            foreach (var line in logger.Lines)
            {
                recorder.Note("log " + _factory.Mask(line));
            }

            var dead = libraryManager.GetItemIds(new InternalItemsQuery { HasDeadParentId = true }).ToHashSet();
            foreach (var (name, id) in items)
            {
                var item = libraryManager.GetItemById(id);
                recorder.Note($"{name}: {(item is null ? "gone" : dead.Contains(id) ? "there, parent gone" : "there")}");
            }

            foreach (var (name, paths) in extracted)
            {
                recorder.Note($"{name}'s extracted folders: {Folders(paths)}");
            }

            recorder.Note($"Dead Stuck's file: {(File.Exists(stuck.Path) ? "there" : "gone")}, its locked font: {(File.Exists(lockedFile) ? "there" : "gone")}");
        }

        void Lock(bool locking)
        {
            if (!File.Exists(lockedFile))
            {
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(lockedFile, locking ? FileAttributes.ReadOnly : FileAttributes.Normal);
            }
            else
            {
                File.SetUnixFileMode(locked, locking
                    ? UnixFileMode.UserRead | UnixFileMode.UserExecute
                    : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        static string Folders(IReadOnlyList<string> paths)
        {
            var kinds = new[] { "attachments", "subtitles", "trickplay", "trickplay beside the media", "chapter images" };
            return string.Join(", ", paths.Select((p, i) => $"{(i < kinds.Length ? kinds[i] : "folder " + i)} {(Directory.Exists(p) ? "there" : "gone")}"));
        }
    }

    private sealed class ProgressLog : IProgress<double>
    {
        private readonly ConcurrentQueue<double> _values = new();

        public void Report(double value) => _values.Enqueue(value);

        public async Task<double[]> SettleAsync(CancellationToken token)
        {
            var count = -1;
            while (count != _values.Count)
            {
                count = _values.Count;
                await Task.Delay(300, token);
            }

            return _values.ToArray();
        }
    }

    private sealed class CollectingLogger : ILogger<CleanDatabaseScheduledTask>
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IEnumerable<string> Lines => _lines;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => _lines.Enqueue($"{logLevel}: {formatter(state, exception)}");
    }
}
