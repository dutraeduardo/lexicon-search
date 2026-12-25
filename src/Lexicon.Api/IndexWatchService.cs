using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lexicon.Api;

/// <summary>
/// Background service that monitors <see cref="LexiconApiOptions.RootPath"/> using
/// <see cref="FileSystemWatcher"/> and runs debounced, thread-safe incremental reindexing
/// when supported files are created, modified, renamed, or deleted.
/// </summary>
public sealed class IndexWatchService : BackgroundService
{
    private readonly SearchEngine _engine;
    private readonly LexiconApiOptions _options;
    private readonly ILogger<IndexWatchService> _logger;
    private readonly ReindexCoordinator _coordinator;
    private readonly bool _ownsCoordinator;
    private readonly object _debounceLock = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private CancellationTokenSource? _shutdownCts;
    private Task _activeReindexTask = Task.CompletedTask;
    private HashSet<string> _allowedExtensions = new(StringComparer.OrdinalIgnoreCase);
    private string _normalizedRoot = string.Empty;
    private string _normalizedIndexPath = string.Empty;
    private int _debounceMs;
    private int _pendingChanges;
    private int _reindexRuns;
    private bool _disposed;

    /// <summary>
    /// Initializes a new <see cref="IndexWatchService"/>.
    /// </summary>
    /// <param name="engine">Shared search engine whose index will be updated incrementally.</param>
    /// <param name="options">API options controlling watch mode, root path, extensions, and debounce.</param>
    /// <param name="logger">Structured logger instance.</param>
    /// <param name="coordinator">Optional shared coordinator serializing reindex cycles with <c>POST /api/v1/index</c>.</param>
    public IndexWatchService(
        SearchEngine engine,
        LexiconApiOptions options,
        ILogger<IndexWatchService> logger,
        ReindexCoordinator? coordinator = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        if (coordinator is null)
        {
            _coordinator = new ReindexCoordinator();
            _ownsCoordinator = true;
        }
        else
        {
            _coordinator = coordinator;
            _ownsCoordinator = false;
        }
    }

    /// <summary>
    /// Gets the total number of debounced reindexing passes completed by this service.
    /// </summary>
    public int ReindexRuns => Volatile.Read(ref _reindexRuns);

    /// <summary>
    /// Starts the <see cref="FileSystemWatcher"/> when <see cref="LexiconApiOptions.Watch"/> is enabled
    /// and a valid <see cref="LexiconApiOptions.RootPath"/> exists.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token signaled on host shutdown.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        if (!_options.Watch)
        {
            _logger.LogInformation("Index watcher disabled (set LEXICON_WATCH=true or --watch to enable).");
            return;
        }

        if (string.IsNullOrWhiteSpace(_options.RootPath))
        {
            _logger.LogWarning("Index watcher enabled, but RootPath is empty; watching skipped.");
            return;
        }

        _normalizedRoot = Path.GetFullPath(_options.RootPath);
        if (!Directory.Exists(_normalizedRoot))
        {
            _logger.LogWarning("Index watcher enabled, but RootPath does not exist: {RootPath}", _normalizedRoot);
            return;
        }

        _normalizedIndexPath = string.IsNullOrWhiteSpace(_options.IndexPath)
            ? string.Empty
            : Path.GetFullPath(_options.IndexPath);
        _allowedExtensions = DocumentParser.NormalizeExtensions(
            _options.Extensions.Length > 0 ? _options.Extensions : null);
        _debounceMs = Math.Clamp(_options.WatchDebounceMs, 50, 10_000);

        _debounceTimer = new Timer(OnDebounceElapsed, state: null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(_normalizedRoot)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName
        };

        _watcher.Created += OnFileChanged;
        _watcher.Changed += OnFileChanged;
        _watcher.Deleted += OnFileChanged;
        _watcher.Renamed += OnFileRenamed;
        _watcher.Error += OnWatcherError;
        _watcher.EnableRaisingEvents = true;

        _logger.LogInformation(
            "Index watcher active on {RootPath} (debounce={DebounceMs} ms, extensions={Extensions}).",
            _normalizedRoot,
            _debounceMs,
            string.Join(',', _allowedExtensions.OrderBy(static e => e, StringComparer.OrdinalIgnoreCase)));

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Graceful host shutdown.
        }
        finally
        {
            await StopWatcherAsync().ConfigureAwait(false);
        }
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (ShouldIgnorePath(e.FullPath))
        {
            return;
        }

        ScheduleReindex();
    }

    private void OnFileRenamed(object sender, RenamedEventArgs e)
    {
        if (ShouldIgnorePath(e.OldFullPath) && ShouldIgnorePath(e.FullPath))
        {
            return;
        }

        ScheduleReindex();
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _logger.LogWarning(e.GetException(), "FileSystemWatcher reported an error; scheduling fallback reindex.");
        ScheduleReindex();
    }

    private bool ShouldIgnorePath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return true;
        }

        string normalizedFull;
        try
        {
            normalizedFull = Path.GetFullPath(fullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        if (!DocumentParser.IsContainedInRoot(_normalizedRoot, normalizedFull))
        {
            return true;
        }

        // Never trigger reindexing loops when the persisted .lex file or its atomic .<guid>.tmp sibling is written.
        if (!string.IsNullOrEmpty(_normalizedIndexPath))
        {
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (normalizedFull.Equals(_normalizedIndexPath, cmp) ||
                (normalizedFull.StartsWith(_normalizedIndexPath + ".", cmp) &&
                 normalizedFull.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        var relative = Path.GetRelativePath(_normalizedRoot, normalizedFull).Replace('\\', '/');
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            if (DocumentParser.IgnoredDirectories.Contains(seg))
            {
                return true;
            }
        }

        var ext = Path.GetExtension(normalizedFull);
        if (ext.Equals(".lex", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Skip symlinks pointing outside RootPath while allowing deletion events inside RootPath.
        try
        {
            if (File.Exists(normalizedFull))
            {
                var fileInfo = new FileInfo(normalizedFull);
                if (!DocumentParser.IsSafeFileInRoot(_normalizedRoot, fileInfo))
                {
                    return true;
                }
            }
            else if (Directory.Exists(normalizedFull))
            {
                // Directory creation/modification events (including symlinks) do not require a pass;
                // file events inside real directories fire separately, while deletions fall through below.
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        // Allow directory-level deletion/rename events (empty extension) to purge stale indexed entries.
        if (ext.Length == 0)
        {
            return false;
        }

        return !_allowedExtensions.Contains(ext);
    }

    private void ScheduleReindex()
    {
        lock (_debounceLock)
        {
            if (_disposed || _debounceTimer is null || _shutdownCts is null || _shutdownCts.IsCancellationRequested)
            {
                return;
            }

            Interlocked.Increment(ref _pendingChanges);
            try
            {
                _debounceTimer.Change(_debounceMs, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                // Disposed concurrently during host shutdown.
            }
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        Task? toRun = null;
        lock (_debounceLock)
        {
            if (_disposed || _shutdownCts is null || _shutdownCts.IsCancellationRequested)
            {
                return;
            }

            var token = _shutdownCts.Token;
            toRun = _activeReindexTask.ContinueWith(
                _ => RunReindex(token),
                token,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            _activeReindexTask = toRun;
        }
    }

    private void RunReindex(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        bool entered;
        try
        {
            entered = _coordinator.TryEnter();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (!entered)
        {
            // Another reindex (watcher or POST /api/v1/index) is running; reschedule so trailing edits are not lost.
            ScheduleReindex();
            return;
        }

        try
        {
            var events = Interlocked.Exchange(ref _pendingChanges, 0);
            if (events == 0 || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var extFilter = _options.Extensions.Length > 0 ? _options.Extensions : null;
            var report = IncrementalIndexer.IndexDirectory(_engine.Index, _normalizedRoot, extFilter);

            if (!string.IsNullOrEmpty(_normalizedIndexPath) &&
                (report.Added > 0 || report.Updated > 0 || report.Removed > 0))
            {
                IndexSerializer.Save(_engine.Index, _normalizedIndexPath);
            }

            var runs = Interlocked.Increment(ref _reindexRuns);
            _logger.LogInformation(
                "Auto-reindexed {RootPath}: added={Added} updated={Updated} removed={Removed} unchanged={Unchanged} total_docs={TotalDocuments} elapsed_ms={ElapsedMs:F2} (events={EventCount}, runs={Runs})",
                _normalizedRoot,
                report.Added,
                report.Updated,
                report.Removed,
                report.Unchanged,
                report.TotalDocuments,
                report.ElapsedMs,
                events,
                runs);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Auto-reindex failed for {RootPath}.", _normalizedRoot);
        }
        finally
        {
            try
            {
                _coordinator.Release();
            }
            catch (ObjectDisposedException)
            {
                // Coordinator disposed during shutdown.
            }
        }
    }

    private async Task StopWatcherAsync()
    {
        StopWatcher();
        Task pending;
        lock (_debounceLock)
        {
            pending = _activeReindexTask;
        }

        try
        {
            await pending.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
    }

    private void StopWatcher()
    {
        FileSystemWatcher? watcherToDispose;
        lock (_debounceLock)
        {
            try
            {
                _debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }

            try
            {
                _shutdownCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }

            watcherToDispose = _watcher;
            _watcher = null;
        }

        if (watcherToDispose is not null)
        {
            watcherToDispose.EnableRaisingEvents = false;
            watcherToDispose.Created -= OnFileChanged;
            watcherToDispose.Changed -= OnFileChanged;
            watcherToDispose.Deleted -= OnFileChanged;
            watcherToDispose.Renamed -= OnFileRenamed;
            watcherToDispose.Error -= OnWatcherError;
            watcherToDispose.Dispose();
        }
    }

    /// <summary>
    /// Releases watcher, debounce timer, and synchronization resources.
    /// </summary>
    public override void Dispose()
    {
        Task pending;
        lock (_debounceLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
            pending = _activeReindexTask;
        }

        StopWatcher();
        try
        {
            pending.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // Expected during disposal.
        }

        _shutdownCts?.Dispose();
        _shutdownCts = null;
        if (_ownsCoordinator)
        {
            _coordinator.Dispose();
        }

        base.Dispose();
    }
}
