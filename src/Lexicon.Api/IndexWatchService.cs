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
    private readonly SemaphoreSlim _reindexGate = new(1, 1);
    private readonly object _debounceLock = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private CancellationToken _stoppingToken;
    private HashSet<string> _allowedExtensions = new(StringComparer.OrdinalIgnoreCase);
    private string _normalizedRoot = string.Empty;
    private string _normalizedIndexPath = string.Empty;
    private int _debounceMs;
    private int _pendingChanges;
    private bool _disposed;

    /// <summary>
    /// Initializes a new <see cref="IndexWatchService"/>.
    /// </summary>
    /// <param name="engine">Shared search engine whose index will be updated incrementally.</param>
    /// <param name="options">API options controlling watch mode, root path, extensions, and debounce.</param>
    /// <param name="logger">Structured logger instance.</param>
    public IndexWatchService(
        SearchEngine engine,
        LexiconApiOptions options,
        ILogger<IndexWatchService> logger)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Gets the total number of debounced reindexing passes completed by this service.
    /// </summary>
    public int ReindexRuns { get; private set; }

    /// <summary>
    /// Starts the <see cref="FileSystemWatcher"/> when <see cref="LexiconApiOptions.Watch"/> is enabled
    /// and a valid <see cref="LexiconApiOptions.RootPath"/> exists.
    /// </summary>
    /// <param name="stoppingToken">Cancellation token signaled on host shutdown.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;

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
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
            EnableRaisingEvents = true
        };

        _watcher.Created += OnFileChanged;
        _watcher.Changed += OnFileChanged;
        _watcher.Deleted += OnFileChanged;
        _watcher.Renamed += OnFileRenamed;
        _watcher.Error += OnWatcherError;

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
            StopWatcher();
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

        // Never trigger reindexing loops when the persisted .lex file itself is written.
        if (!string.IsNullOrEmpty(_normalizedIndexPath) &&
            (normalizedFull.Equals(_normalizedIndexPath, StringComparison.OrdinalIgnoreCase) ||
             normalizedFull.StartsWith(_normalizedIndexPath + ".tmp", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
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

        // Allow directory-level events (empty extension) to pass through when deletions/renames happen.
        if (ext.Length == 0)
        {
            return Directory.Exists(normalizedFull);
        }

        return !_allowedExtensions.Contains(ext);
    }

    private void ScheduleReindex()
    {
        lock (_debounceLock)
        {
            if (_disposed || _stoppingToken.IsCancellationRequested || _debounceTimer is null)
            {
                return;
            }

            Interlocked.Increment(ref _pendingChanges);
            _debounceTimer.Change(_debounceMs, Timeout.Infinite);
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        if (_disposed || _stoppingToken.IsCancellationRequested)
        {
            return;
        }

        _ = Task.Run(RunReindexAsync, _stoppingToken);
    }

    private async Task RunReindexAsync()
    {
        if (!await _reindexGate.WaitAsync(0, _stoppingToken).ConfigureAwait(false))
        {
            // Another reindex is currently running; reschedule so trailing edits are not lost.
            ScheduleReindex();
            return;
        }

        try
        {
            var events = Interlocked.Exchange(ref _pendingChanges, 0);
            if (events == 0)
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

            ReindexRuns++;
            _logger.LogInformation(
                "Auto-reindexed {RootPath}: added={Added} updated={Updated} removed={Removed} unchanged={Unchanged} total_docs={TotalDocuments} elapsed_ms={ElapsedMs:F2} (events={EventCount})",
                _normalizedRoot,
                report.Added,
                report.Updated,
                report.Removed,
                report.Unchanged,
                report.TotalDocuments,
                report.ElapsedMs,
                events);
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
            _reindexGate.Release();
        }
    }

    private void StopWatcher()
    {
        lock (_debounceLock)
        {
            _debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Created -= OnFileChanged;
            _watcher.Changed -= OnFileChanged;
            _watcher.Deleted -= OnFileChanged;
            _watcher.Renamed -= OnFileRenamed;
            _watcher.Error -= OnWatcherError;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    /// <summary>
    /// Releases watcher, debounce timer, and synchronization resources.
    /// </summary>
    public override void Dispose()
    {
        lock (_debounceLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }

        StopWatcher();
        _reindexGate.Dispose();
        base.Dispose();
    }
}
