using System.Diagnostics;
using Lexicon.Application.Abstractions;
using Lexicon.Application.Common.Exceptions;
using Lexicon.Application.Common.Models;
using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;
using Lexicon.Infrastructure.Options;

namespace Lexicon.Infrastructure.Persistence;

public sealed class LexiconIndexStore : ISearchIndexPort, IDocumentStorePort
{
    private readonly SearchEngine _engine;
    private readonly LexiconApiOptions _options;
    private readonly IWatchedFoldersStore? _foldersStore;

    public LexiconIndexStore(
        SearchEngine engine,
        LexiconApiOptions options,
        IWatchedFoldersStore? foldersStore = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _foldersStore = foldersStore;
    }

    public SearchResult Search(string query, SearchOptions options) =>
        _engine.Search(query, options);

    public SuggestResult Suggest(string prefix, int limit) =>
        _engine.Suggest(prefix, limit);

    public IndexStatsSnapshot GetStats(WatcherStatusSnapshot watcherStatus)
    {
        var stats = _engine.Index.GetStats();
        var rssMb = Math.Round(Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0), 2);
        return new IndexStatsSnapshot(
            TotalDocuments: stats.TotalDocuments,
            UniqueTerms: stats.UniqueTerms,
            AvgTitleLength: Math.Round(stats.AvgTitleLength, 3),
            AvgHeadingLength: Math.Round(stats.AvgHeadingLength, 3),
            AvgBodyLength: Math.Round(stats.AvgBodyLength, 3),
            TotalBytesIndexed: stats.TotalBytesIndexed,
            LastIndexedUtc: stats.LastIndexedUtc,
            RssMb: rssMb,
            RootPath: _options.RootPath,
            Watcher: watcherStatus);
    }

    public DocumentListResult ListDocuments(int limit)
    {
        var stats = _engine.Index.GetStats();
        var docs = _engine.Index.GetRecentDocuments(limit);
        var items = new DocumentListItem[docs.Count];

        for (var i = 0; i < docs.Count; i++)
        {
            var doc = docs[i];
            var ticks = Math.Clamp(doc.LastWriteUtcTicks, DateTimeOffset.MinValue.Ticks, DateTimeOffset.MaxValue.Ticks);
            var modified = new DateTimeOffset(ticks, TimeSpan.Zero);
            items[i] = new DocumentListItem(
                Path: doc.RelativePath,
                Title: doc.Title,
                SizeBytes: doc.FileSizeBytes,
                LastModifiedUtc: modified,
                Snippet: BuildCompactSnippet(doc.SnippetText, 180));
        }

        return new DocumentListResult(stats.TotalDocuments, items);
    }

    private static string BuildCompactSnippet(string raw, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder(Math.Min(raw.Length, maxChars + 4));
        var prevSpace = true;

        for (var i = 0; i < raw.Length && builder.Length < maxChars; i++)
        {
            var ch = raw[i];
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                {
                    builder.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                builder.Append(ch);
                prevSpace = false;
            }
        }

        var trimmed = builder.ToString().Trim();
        return raw.Length > maxChars && trimmed.Length >= maxChars - 1 ? $"{trimmed}…" : trimmed;
    }

    public IndexDocumentResult IndexFile(string relativeOrFullPath)
    {
        var fullPath = ResolveAndValidateDocumentPath(relativeOrFullPath, out var root, out var relativePath);
        if (!File.Exists(fullPath))
        {
            throw new LexiconNotFoundException($"Document not found: {relativePath}");
        }

        if (!DocumentParser.TryParse(root, fullPath, out var parsed) || parsed is null)
        {
            throw new LexiconSecurityException($"Document could not be parsed safely (binary, oversized, or disallowed): {relativePath}");
        }

        if (!string.Equals(parsed.RelativePath, relativePath, StringComparison.Ordinal))
        {
            parsed = parsed with { RelativePath = relativePath };
        }

        var added = _engine.Index.UpsertDocument(parsed);
        var stats = _engine.Index.GetStats();
        return new IndexDocumentResult(relativePath, added, stats.TotalDocuments, stats.UniqueTerms);
    }

    public DeleteDocumentResult DeleteDocument(string relativePath)
    {
        var roots = GetAllowedRoots();
        var resolvedRelative = relativePath.Trim().Replace('\\', '/');
        if (roots.Count > 0)
        {
            _ = SafeFileReader.ResolveContainedPath(roots, resolvedRelative, out _, out resolvedRelative);
        }
        else if (resolvedRelative.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(s => s == "..") ||
                 resolvedRelative.Contains('\0'))
        {
            throw new LexiconSecurityException("Path traversal segments are forbidden.");
        }

        var deleted = _engine.Index.RemoveDocument(resolvedRelative);
        var stats = _engine.Index.GetStats();
        return new DeleteDocumentResult(resolvedRelative, deleted, stats.TotalDocuments, stats.UniqueTerms);
    }

    public IncrementalUpdateReport ReindexConfiguredFolders(
        IReadOnlyList<string> folders,
        CancellationToken cancellationToken)
    {
        var validFolders = folders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(Path.GetFullPath)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();

        if (validFolders.Length == 0 || !validFolders.Any(Directory.Exists))
        {
            throw new LexiconNotFoundException("Server RootPath is not configured or does not exist.");
        }

        var extFilter = _options.Extensions.Length > 0 ? _options.Extensions : null;

        if (validFolders.Length == 1)
        {
            return IncrementalIndexer.IndexDirectory(_engine.Index, validFolders[0], extFilter);
        }

        return ReindexMultipleFolders(validFolders, extFilter, cancellationToken);
    }

    public void PersistIfConfigured()
    {
        if (string.IsNullOrWhiteSpace(_options.IndexPath))
        {
            return;
        }

        var indexPath = Path.GetFullPath(_options.IndexPath);
        IndexSerializer.Save(_engine.Index, indexPath);
    }

    public DocumentPreviewResult GetPreview(string relativePath, int maxBytes = 65_536) =>
        SafeFileReader.ReadPreview(GetAllowedRoots(), relativePath, maxBytes);

    public string ResolveAndValidateDocumentPath(string path, out string matchedRoot, out string relativePath) =>
        SafeFileReader.ResolveContainedPath(GetAllowedRoots(), path, out matchedRoot, out relativePath);

    public IReadOnlyList<string> GetAllowedRoots()
    {
        var list = new List<string>();
        if (_foldersStore is not null)
        {
            foreach (var f in _foldersStore.GetFolders())
            {
                if (!string.IsNullOrWhiteSpace(f))
                {
                    list.Add(Path.GetFullPath(f));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(_options.RootPath))
        {
            var primary = Path.GetFullPath(_options.RootPath);
            if (!list.Contains(primary, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
            {
                list.Insert(0, primary);
            }
        }

        return list;
    }

    private IncrementalUpdateReport ReindexMultipleFolders(
        string[] folders,
        string[]? extensions,
        CancellationToken cancellationToken)
    {
        var startTs = Stopwatch.GetTimestamp();
        var allowedExtensions = DocumentParser.NormalizeExtensions(extensions);
        var previousStates = _engine.Index.GetFileStates();
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);

        int added = 0, updated = 0, unchanged = 0, skipped = 0;

        for (var i = 0; i < folders.Length; i++)
        {
            var root = folders[i];
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var filePath in EnumerateSafeFiles(root, allowedExtensions, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var info = new FileInfo(filePath);
                if (!info.Exists || !DocumentParser.IsSafeFileInRoot(root, info) || info.Length > DocumentParser.MaxFileSizeBytes)
                {
                    skipped++;
                    continue;
                }

                var innerRel = Path.GetRelativePath(root, filePath).Replace('\\', '/');
                var key = $"{i}:{innerRel}";
                seenPaths.Add(key);

                if (previousStates.TryGetValue(key, out var existing) &&
                    existing.FileSizeBytes == info.Length &&
                    existing.LastWriteUtcTicks == info.LastWriteTimeUtc.Ticks)
                {
                    unchanged++;
                    continue;
                }

                if (!DocumentParser.TryParse(root, filePath, out var parsed) || parsed is null)
                {
                    skipped++;
                    continue;
                }

                parsed = parsed with { RelativePath = key };
                if (previousStates.TryGetValue(key, out var prevAfterRead) &&
                    prevAfterRead.FileSizeBytes == parsed.FileSizeBytes &&
                    prevAfterRead.ContentHash == parsed.ContentHash)
                {
                    _engine.Index.TouchDocumentTimestamp(key, parsed.LastWriteUtcTicks);
                    unchanged++;
                    continue;
                }

                if (_engine.Index.UpsertDocument(parsed))
                {
                    added++;
                }
                else
                {
                    updated++;
                }
            }
        }

        var removed = 0;
        foreach (var existingPath in previousStates.Keys)
        {
            if (!seenPaths.Contains(existingPath) && _engine.Index.RemoveDocument(existingPath))
            {
                removed++;
            }
        }

        var stats = _engine.Index.GetStats();
        return new IncrementalUpdateReport(
            Added: added,
            Updated: updated,
            Removed: removed,
            Unchanged: unchanged,
            Skipped: skipped,
            TotalDocuments: stats.TotalDocuments,
            UniqueTerms: stats.UniqueTerms,
            ElapsedMs: Math.Round(Stopwatch.GetElapsedTime(startTs).TotalMilliseconds, 3));
    }

    private static IEnumerable<string> EnumerateSafeFiles(
        string rootDirectory,
        HashSet<string> allowedExtensions,
        CancellationToken cancellationToken)
    {
        var dirs = new Stack<string>();
        dirs.Push(rootDirectory);

        while (dirs.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentDir = dirs.Pop();

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var subDir in subDirs)
            {
                var name = Path.GetFileName(subDir);
                if (DocumentParser.IgnoredDirectories.Contains(name))
                {
                    continue;
                }

                try
                {
                    var dirInfo = new DirectoryInfo(subDir);
                    if (dirInfo.LinkTarget is not null || (dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                dirs.Push(subDir);
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(currentDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (allowedExtensions.Contains(Path.GetExtension(file)))
                {
                    yield return file;
                }
            }
        }
    }
}
