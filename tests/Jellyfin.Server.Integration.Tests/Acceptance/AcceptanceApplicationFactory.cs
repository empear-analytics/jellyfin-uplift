using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Data.Events;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.MediaEncoding.Transcoding;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Server.Integration.Tests.Acceptance;

/// <summary>
/// The in-memory test server for the acceptance tests: ffmpeg launches are replaced by a
/// <see cref="RecordingTranscodeManager"/>, and library items are created directly.
/// </summary>
public class AcceptanceApplicationFactory : JellyfinApplicationFactory
{
    private readonly SemaphoreSlim _setupLock = new(1, 1);
    private string? _accessToken;
    private string? _adminName;

    public AcceptanceApplicationFactory()
        : this(Path.Combine(Path.GetTempPath(), "jellyfin-test-data", "acceptance-host-" + Path.GetFileNameWithoutExtension(Path.GetRandomFileName())))
    {
    }

    private AcceptanceApplicationFactory(string root)
        : base(root)
    {
        Root = root;
    }

    /// <summary>
    /// Gets the server's root folder, which appears in recorded paths and is masked there.
    /// </summary>
    public string Root { get; }

    /// <summary>
    /// Gets the folder holding the real media files of <see cref="TestItem.RealFile"/> items, which
    /// appears in recorded paths and is masked there.
    /// </summary>
    public static string MediaFolder { get; } = Path.Combine(Path.GetTempPath(), "jellyfin-acceptance-media");

    /// <summary>
    /// Gets the access token of the authenticated client, once one has been created.
    /// </summary>
    public string AccessToken => _accessToken ?? string.Empty;

    /// <summary>
    /// Gets the recording transcode manager the server uses.
    /// </summary>
    public RecordingTranscodeManager Transcodes => Services.GetRequiredService<RecordingTranscodeManager>();

    /// <summary>
    /// Gets the requests the stub upstream server has received.
    /// </summary>
    public UpstreamLog Upstream => Services.GetRequiredService<UpstreamLog>();

    /// <summary>
    /// Creates a client authenticated as the server's administrator.
    /// </summary>
    /// <returns>The client.</returns>
    public async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        var client = CreateClient();
        if (_accessToken is null)
        {
            await _setupLock.WaitAsync(TestContext.Current.CancellationToken);
            try
            {
                _accessToken ??= await CompleteStartupAsync(client);
            }
            finally
            {
                _setupLock.Release();
            }
        }

        client.DefaultRequestHeaders.AddAuthHeader(_accessToken);
        return client;
    }

    /// <summary>
    /// Creates the library item for a test item, once, with its media streams.
    /// </summary>
    /// <param name="testItem">The test item.</param>
    /// <returns>The item id.</returns>
    public async Task<Guid> EnsureItemAsync(TestItem testItem)
    {
        var libraryManager = Services.GetRequiredService<ILibraryManager>();
        var extension = testItem.IsAudio ? ".flac" : ".mkv";
        string path;
        Guid id;
        if (testItem.RealFile || testItem.RemoteUrl is not null)
        {
            // A real file, so direct streaming works, or a remote stream; the id is fixed because
            // a file's path is not.
            path = testItem.RemoteUrl ?? Path.Combine(MediaFolder, testItem.Name + extension);
            id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance/" + testItem.Name)).AsSpan(0, 16));
        }
        else
        {
            path = "/acceptance/media/" + testItem.Name + extension;
            id = libraryManager.GetNewItemId(path, testItem.IsAudio ? typeof(AudioItem) : typeof(Movie));
        }

        await _setupLock.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            if (libraryManager.GetItemById(id) is null)
            {
                if (testItem.RealFile)
                {
                    Directory.CreateDirectory(MediaFolder);
                    await File.WriteAllBytesAsync(path, Encoding.ASCII.GetBytes("fLaC acceptance test content " + testItem.Name), TestContext.Current.CancellationToken);
                }

                var root = libraryManager.RootFolder;
                BaseItem item = testItem.IsAudio ? new AudioItem() : new Movie();
                item.Id = id;
                item.Name = testItem.Name;
                item.Path = path;
                item.Container = testItem.IsAudio ? "flac" : "mkv";
                item.RunTimeTicks = TimeSpan.FromSeconds(20).Ticks;
                item.ParentId = root.Id;
                item.DateCreated = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                item.DateModified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                libraryManager.CreateItem(item, root);
                Services.GetRequiredService<IMediaStreamRepository>().SaveMediaStreams(id, testItem.Streams(), CancellationToken.None);
            }
        }
        finally
        {
            _setupLock.Release();
        }

        return id;
    }

    /// <summary>
    /// Completes the startup wizard and waits for the library scan that completing it queues.
    /// </summary>
    /// <remarks>
    /// The server queues that scan in the background (LibraryManager.ConfigurationUpdated). The
    /// scan deletes every item whose file it does not find on disk, which is every item
    /// <see cref="EnsureItemAsync"/> creates, so an item created while it runs could disappear and
    /// later requests for it return 404. That happened when the machine was loaded and the scan
    /// was slow; waiting for it to finish before any item is created makes the order fixed.
    /// </remarks>
    /// <param name="client">An unauthenticated client.</param>
    /// <returns>The administrator's access token.</returns>
    private async Task<string> CompleteStartupAsync(HttpClient client)
    {
        var accessToken = string.Empty;
        await WaitForLibraryScanAsync(async () => accessToken = await AuthHelper.CompleteStartupAsync(client));
        return accessToken;
    }

    /// <summary>
    /// Scans the library and waits for the scan to finish.
    /// </summary>
    /// <remarks>
    /// ILibraryManager.ValidateMediaLibrary only queues the scan task and returns at once, so
    /// awaiting it waits for nothing; see <see cref="CompleteStartupAsync"/> for why a scan
    /// running in the background breaks the tests.
    /// </remarks>
    /// <returns>A task that completes when the scan has finished.</returns>
    public async Task ScanLibraryAsync()
    {
        await WaitForLibraryScanAsync(() => Services.GetRequiredService<ILibraryManager>()
            .ValidateMediaLibrary(new Progress<double>(), CancellationToken.None));
        await FixMisnamedShowsAsync();
    }

    /// <summary>
    /// Queues a scheduled task, cancelling a run of it in progress, and waits for the queued run
    /// to finish.
    /// </summary>
    /// <remarks>
    /// Saving a tuner host or a listings provider queues the guide refresh in the background, and
    /// each save cancels the run the previous one started. Waiting for a run that started after
    /// this call makes sure the last configuration change is in the guide.
    /// </remarks>
    /// <typeparam name="T">The task.</typeparam>
    /// <returns>A task that completes when the run has finished.</returns>
    public async Task RunTaskAsync<T>()
        where T : IScheduledTask
    {
        var taskManager = Services.GetRequiredService<ITaskManager>();
        var worker = taskManager.ScheduledTasks.First(t => t.ScheduledTask is T);
        var queued = DateTime.UtcNow;
        taskManager.CancelIfRunningAndQueue<T>();
        var deadline = DateTime.UtcNow.AddMinutes(5);
        while (worker.State != TaskState.Idle || worker.LastExecutionResult is null || worker.LastExecutionResult.StartTimeUtc < queued)
        {
            if (DateTime.UtcNow > deadline)
            {
                var last = worker.LastExecutionResult;
                var lastRun = last is null ? "none" : $"{last.Status}, started {(last.StartTimeUtc < queued ? "before" : "after")} it was queued, {last.ErrorMessage ?? "no error"}";
                throw new TimeoutException($"{typeof(T).Name} did not finish within five minutes: state {worker.State}, progress {worker.CurrentProgress?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}, last run {lastRun}.");
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Equal(TaskCompletionStatus.Completed, worker.LastExecutionResult.Status);
    }

    /// <summary>
    /// Adds the library that holds the collections, as the first new collection would, and waits
    /// for the scan that starts.
    /// </summary>
    /// <remarks>
    /// The first collection adds this library, which starts a scan in the background while the
    /// collection is being made. A scan that overlaps a collection being made or changed can save
    /// it without its members, and a playlist without its items; adding the library first keeps
    /// that scan apart from them.
    /// </remarks>
    /// <returns>A task that completes when the scan has finished.</returns>
    public async Task AddCollectionsLibraryAsync()
    {
        await Services.GetRequiredService<ICollectionManager>().GetCollectionsFolder(true);
        await RunTaskAsync<RefreshMediaLibraryTask>();
    }

    /// <summary>
    /// Sends a request that queues metadata refreshes, and waits for them to end, so that they do
    /// not change items while later requests read them.
    /// </summary>
    /// <remarks>
    /// The provider manager raises its refresh event for folders only, and a refresh may change
    /// nothing, so there is nothing of the refreshed item's own to wait for. The manager works
    /// through its queue one item at a time, highest priority first; a refresh of an empty marker
    /// folder queued behind the others, at the lowest priority, ends after them. A library scan
    /// removes the marker, which is no library; when it is gone it is made and queued again.
    /// </remarks>
    /// <param name="send">Sends the request.</param>
    /// <returns>A task that completes when the refreshes have ended.</returns>
    public async Task WhileRefreshingAsync(Func<Task> send)
    {
        var libraryManager = Services.GetRequiredService<ILibraryManager>();
        var providers = Services.GetRequiredService<IProviderManager>();
        var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("acceptance/refresh-marker")).AsSpan(0, 16));
        void EnsureMarker()
        {
            if (libraryManager.GetItemById(id) is null)
            {
                var path = Path.Combine(MediaFolder, "refresh-marker-" + Path.GetFileName(Root));
                Directory.CreateDirectory(path);
                var root = libraryManager.RootFolder;
                libraryManager.CreateItem(new Folder { Id = id, Name = "refresh-marker", Path = path, ParentId = root.Id }, root);
            }
        }

        EnsureMarker();

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(object? sender, GenericEventArgs<BaseItem> e)
        {
            if (e.Argument.Id.Equals(id))
            {
                done.TrySetResult();
            }
        }

        providers.RefreshCompleted += OnCompleted;
        try
        {
            await send();
            var deadline = DateTime.UtcNow.AddMinutes(2);
            while (true)
            {
                EnsureMarker();
                providers.QueueRefresh(id, new MetadataRefreshOptions(new DirectoryService(Services.GetRequiredService<IFileSystem>())), RefreshPriority.Low);
                try
                {
                    await done.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
                    break;
                }
                catch (TimeoutException) when (DateTime.UtcNow < deadline)
                {
                    // Still busy, or the marker was removed by a scan: queue it again.
                }
            }

            await FixMisnamedShowsAsync();
        }
        finally
        {
            providers.RefreshCompleted -= OnCompleted;
        }
    }

    /// <summary>
    /// Refreshes the shows of the tests that are named after a folder above their own.
    /// </summary>
    /// <remarks>
    /// Right after a scan a show is sometimes named after a folder above its own (such as the
    /// test's media folder) instead of its own folder or NFO title. That race is a finding of its
    /// own; so that recordings do not depend on it, such a show is refreshed, and each time this
    /// happens a line is added to series-name-fixes.log in <see cref="MediaFolder"/> and written to
    /// the test output (not to the recordings). Nothing is waited for when no show is misnamed.
    /// </remarks>
    private async Task FixMisnamedShowsAsync()
    {
        var libraryManager = Services.GetRequiredService<ILibraryManager>();
        var misnamed = libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Series], Recursive = true })
            .Where(s => s.Path is { } path && path.StartsWith(MediaFolder, StringComparison.Ordinal) && IsNamedAfterFolderAbove(path, s.Name))
            .ToList();
        if (misnamed.Count == 0)
        {
            return;
        }

        var fileSystem = Services.GetRequiredService<IFileSystem>();
        foreach (var show in misnamed)
        {
            var wrong = show.Name;
            await show.RefreshMetadata(
                new MetadataRefreshOptions(new DirectoryService(fileSystem)) { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ImageRefreshMode = MetadataRefreshMode.Default },
                TestContext.Current.CancellationToken);
            var after = libraryManager.GetItemById(show.Id)?.Name;
            var line = $"{DateTime.UtcNow:O} {TestContext.Current.Test?.TestDisplayName}: show at {Path.GetFileName(show.Path)} was named \"{wrong}\", after a refresh \"{after}\"";
            TestContext.Current.TestOutputHelper?.WriteLine("series-name fix: " + line);
            await File.AppendAllTextAsync(Path.Combine(MediaFolder, "series-name-fixes.log"), line + Environment.NewLine, TestContext.Current.CancellationToken);
        }

        static bool IsNamedAfterFolderAbove(string path, string? name)
        {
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

    private async Task WaitForLibraryScanAsync(Func<Task> trigger)
    {
        var taskManager = Services.GetRequiredService<ITaskManager>();
        var scanned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnTaskCompleted(object? sender, TaskCompletionEventArgs e)
        {
            // A scan the trigger cancelled also completes; wait for the one that ran to the end.
            if (e.Task.ScheduledTask is RefreshMediaLibraryTask && e.Result.Status == TaskCompletionStatus.Completed)
            {
                scanned.TrySetResult();
            }
        }

        taskManager.TaskCompleted += OnTaskCompleted;
        try
        {
            await trigger();
            await scanned.Task.WaitAsync(TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            taskManager.TaskCompleted -= OnTaskCompleted;
        }
    }

    /// <summary>
    /// Masks what differs between runs and machines: the access token, the server root and the
    /// media folder, each as is, escaped for a URL, with forward slashes and in ffmpeg's filter escaping (C\:/...),
    /// and the administrator's name as a JSON string, which the startup wizard takes from the
    /// operating system's account.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The masked text.</returns>
    public string Mask(string text)
    {
        if (_accessToken is not null)
        {
            text = text.Replace(_accessToken, "<token>", StringComparison.Ordinal);
            _adminName ??= Services.GetRequiredService<IUserManager>().GetUsers()
                .First(u => u.HasPermission(PermissionKind.IsAdministrator)).Username;
            text = text.Replace("\"" + _adminName + "\"", "\"<admin>\"", StringComparison.Ordinal);
        }

        foreach (var (folder, label) in new[] { (Root, "<root>"), (MediaFolder, "<media>") })
        {
            var forward = folder.Replace('\\', '/');
            text = text.Replace(Uri.EscapeDataString(folder), label, StringComparison.OrdinalIgnoreCase)
                .Replace(folder, label, StringComparison.Ordinal)
                .Replace(folder.Replace("\\", "\\\\", StringComparison.Ordinal), label, StringComparison.Ordinal)
                .Replace(forward.Replace(":", "\\:", StringComparison.Ordinal), label, StringComparison.Ordinal)
                .Replace(forward, label, StringComparison.Ordinal);
        }

        return text;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _setupLock.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITranscodeManager>();
            services.AddSingleton<TranscodeManager>();
            services.AddSingleton<RecordingTranscodeManager>();
            services.AddSingleton<ITranscodeManager>(sp => sp.GetRequiredService<RecordingTranscodeManager>());

            // Remote media is fetched from the stub upstream server; other hosts are reached as usual.
            services.AddSingleton<UpstreamLog>();
            services.AddHttpClient(NamedClient.Default)
                .ConfigurePrimaryHttpMessageHandler(sp => new UpstreamStub(sp.GetRequiredService<UpstreamLog>())
                {
                    InnerHandler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }
                });
        });
    }
}
