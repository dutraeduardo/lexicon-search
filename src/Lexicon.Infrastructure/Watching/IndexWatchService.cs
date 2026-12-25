using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Models;
using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;
using Lexicon.Infrastructure.Concurrency;
using Lexicon.Infrastructure.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lexicon.Infrastructure.Watching;

public sealed class IndexWatchService : BackgroundService, IWatchedFoldersStore
{
    private readonly SearchEngine _engine;
    private readonly LexiconApiOptions _options;
    private readonly ILogger<IndexWatchService> _logger;
    private readonly IReindexCoordinator _coordinator;
    private readonly bool _ownsCoordinator;
    private readonly object _stateLock = new();

    private readonly List<FileSystemWatcher> _watchers = [];
    private List<string> _watchedFolders = [];
    private Timer? _debounceTimer;
    private CancellationTokenSource? _shutdownCts;
    private Task _activeReindexTask = Task.CompletedTask;
    private HashSet<string> _allowedExtensions = new(StringComparer.OrdinalIgnoreCase);
    private string _normalizedIndexPath = string.Empty;
    private int _debounceMs;
    private int _pendingChanges;
    private int _reindexRuns;
    private long _lastReindexUtcTicks;
    private double _lastLatencyMs;
    private bool _running;
    private bool _disposed;

    public IndexWatchService(
        SearchEngine engine,
        LexiconApiOptions options,
        ILogger<IndexWatchService> logger,
        IReindexCoordinator? coordinator = null)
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

        _watchedFolders = BuildInitialFolders(options);
    }

    public int ReindexRuns => Volatile.Read(ref _reindexRuns);

    public IReadOnlyList<string> GetFolders()
    {
        lock (_stateLock)
        {
            return _watchedFolders.ToArray();
        }
    }

    public WatcherStatusSnapshot GetStatus()
    {
        lock (_stateLock)
        {
            var ticks = Interlocked.Read(ref _lastReindexUtcTicks);
            DateTimeOffset? lastUtc = ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
            return new WatcherStatusSnapshot(
                Enabled: _options.Watch,
                Running: _running,
                ReindexRuns: Volatile.Read(ref _reindexRuns),
                DebounceMs: Math.Clamp(_options.WatchDebounceMs, 50, 10_000),
                WatchedFolders: _watchedFolders.ToArray(),
                LastReindexUtc: lastUtc,
                LastLatencyMs: Math.Round(Volatile.Read(ref _lastLatencyMs), 3));
        }
    }

    public Task<WatchedFoldersSnapshot> UpdateFoldersAsync(
        IReadOnlyList<string> folders,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var normalized = folders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => Path.GetFullPath(f.Trim()))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToList();

        lock (_stateLock)
        {
            _watchedFolders = normalized;
            _options.WatchedFolders = normalized.ToArray();
            if (normalized.Count > 0)
            {
                _options.RootPath = normalized[0];
            }

            if (_options.Watch && _running && !_disposed)
            {
                RebuildWatchersUnsafe();
            }
        }

        return Task.FromResult(new WatchedFoldersSnapshot(
            WatchedFolders: normalized.ToArray(),
            WatcherActive: _running,
            ReindexRuns: Volatile.Read(ref _reindexRuns)));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        lock (_stateLock)
        {
            _shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _normalizedIndexPath = string.IsNullOrWhiteSpace(_options.IndexPath)
                ? string.Empty
                : Path.GetFullPath(_options.IndexPath);
            _allowedExtensions = DocumentParser.NormalizeExtensions(
                _options.Extensions.Length > 0 ? _options.Extensions : null);
            _debounceMs = Math.Clamp(_options.WatchDebounceMs, 50, 10_000);
        }

        if (!_options.Watch)
        {
            _logger.LogInformation("Index watcher disabled (set LEXICON_WATCH=true or --watch to enable).");
            return;
        }

        lock (_stateLock)
        {
            if (_watchedFolders.Count == 0)
            {
                _logger.LogWarning("Index watcher enabled, but no RootPath/WatchedFolders configured; watching skipped.");
                return;
            }

            _debounceTimer = new Timer(OnDebounceElapsed, state: null, Timeout.Infinite, Timeout.Infinite);
            RebuildWatchersUnsafe();
            _running = _watchers.Count > 0;
        }

        if (!_running)
        {
            _logger.LogWarning("Index watcher enabled, but none of the configured folders exist.");
            return;
        }

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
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

    private void RebuildWatchersUnsafe()
    {
        DisposeWatchersUnsafe();

        foreach (var folder in _watchedFolders)
        {
            if (!Directory.Exists(folder))
            {
                _logger.LogWarning("Watched folder does not exist: {Folder}", folder);
                continue;
            }

            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName
            };

            watcher.Created += OnFileChanged;
            watcher.Changed += OnFileChanged;
            watcher.Deleted += OnFileChanged;
            watcher.Renamed += OnFileRenamed;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);

            _logger.LogInformation(
                "Index watcher active on {RootPath} (debounce={DebounceMs} ms, extensions={Extensions}).",
                folder,
                _debounceMs,
                string.Join(',', _allowedExtensions.OrderBy(static e => e, StringComparer.OrdinalIgnoreCase)));
        }

        _running = _watchers.Count > 0;
    }

    private void DisposeWatchersUnsafe()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= OnFileChanged;
            watcher.Changed -= OnFileChanged;
            watcher.Deleted -= OnFileChanged;
            watcher.Renamed -= OnFileRenamed;
            watcher.Error -= OnWatcherError;
            watcher.Dispose();
        }

        _watchers.Clear();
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

        string[] roots;
        string indexPath;
        HashSet<string> allowedExt;
        lock (_stateLock)
        {
            roots = _watchedFolders.ToArray();
            indexPath = _normalizedIndexPath;
            allowedExt = _allowedExtensions;
        }

        string? matchingRoot = null;
        foreach (var root in roots)
        {
            if (DocumentParser.IsContainedInRoot(root, normalizedFull))
            {
                matchingRoot = root;
                break;
            }
        }

        if (matchingRoot is null)
        {
            return true;
        }

        if (!string.IsNullOrEmpty(indexPath))
        {
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (normalizedFull.Equals(indexPath, cmp) ||
                (normalizedFull.StartsWith(indexPath + ".", cmp) &&
                 normalizedFull.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        var relative = Path.GetRelativePath(matchingRoot, normalizedFull).Replace('\\', '/');
        foreach (var seg in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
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

        try
        {
            if (File.Exists(normalizedFull))
            {
                var fileInfo = new FileInfo(normalizedFull);
                if (!DocumentParser.IsSafeFileInRoot(matchingRoot, fileInfo))
                {
                    return true;
                }
            }
            else if (Directory.Exists(normalizedFull))
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        if (ext.Length == 0)
        {
            return false;
        }

        return !allowedExt.Contains(ext);
    }

    private void ScheduleReindex()
    {
        lock (_stateLock)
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
        lock (_stateLock)
        {
            if (_disposed || _shutdownCts is null || _shutdownCts.IsCancellationRequested)
            {
                return;
            }

            var token = _shutdownCts.Token;
            _activeReindexTask = _activeReindexTask.ContinueWith(
                _ => RunReindex(token),
                token,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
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

            string[] folders;
            string indexPath;
            lock (_stateLock)
            {
                folders = _watchedFolders.ToArray();
                indexPath = _normalizedIndexPath;
            }

            if (folders.Length == 0)
            {
                return;
            }

            var store = new Lexicon.Infrastructure.Persistence.LexiconIndexStore(_engine, _options, this);
            var report = store.ReindexConfiguredFolders(folders, cancellationToken);

            if (!string.IsNullOrEmpty(indexPath) &&
                (report.Added > 0 || report.Updated > 0 || report.Removed > 0))
            {
                IndexSerializer.Save(_engine.Index, indexPath);
            }

            Volatile.Write(ref _lastLatencyMs, report.ElapsedMs);
            Interlocked.Exchange(ref _lastReindexUtcTicks, DateTimeOffset.UtcNow.UtcTicks);
            var runs = Interlocked.Increment(ref _reindexRuns);

            _logger.LogInformation(
                "Auto-reindexed {FolderCount} folder(s): added={Added} updated={Updated} removed={Removed} unchanged={Unchanged} total_docs={TotalDocuments} elapsed_ms={ElapsedMs:F2} (events={EventCount}, runs={Runs})",
                folders.Length,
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
            _logger.LogError(ex, "Auto-reindex failed.");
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
        lock (_stateLock)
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
        lock (_stateLock)
        {
            _running = false;
            try
            {
                _debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                _shutdownCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            DisposeWatchersUnsafe();
        }
    }

    private static List<string> BuildInitialFolders(LexiconApiOptions options)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var list = new List<string>();

        if (!string.IsNullOrWhiteSpace(options.RootPath))
        {
            list.Add(Path.GetFullPath(options.RootPath));
        }

        foreach (var f in options.WatchedFolders)
        {
            if (string.IsNullOrWhiteSpace(f))
            {
                continue;
            }

            var full = Path.GetFullPath(f);
            if (!list.Contains(full, cmp))
            {
                list.Add(full);
            }
        }

        return list;
    }

    public override void Dispose()
    {
        Task pending;
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _running = false;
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
