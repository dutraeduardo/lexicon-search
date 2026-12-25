using System.Diagnostics;
using Lexicon.Core.Indexing;

namespace Lexicon.Core.Storage;

/// <summary>
/// Performs incremental directory indexing against an <see cref="InvertedIndex"/>.
/// Unchanged files are skipped using <c>(FileSizeBytes, LastWriteUtcTicks)</c> with a
/// secondary FNV-1a 64-bit content hash check when timestamps change.
/// </summary>
public static class IncrementalIndexer
{
    /// <summary>
    /// Incrementally scans <paramref name="rootDirectory"/>, skipping unchanged files,
    /// adding new files, updating modified files, and removing deleted files.
    /// </summary>
    /// <param name="index">Target inverted index.</param>
    /// <param name="rootDirectory">Root directory to scan recursively.</param>
    /// <param name="extensions">Optional allowed file extensions (defaults to <see cref="DocumentParser.DefaultExtensions"/>).</param>
    /// <returns>Summary counts and elapsed duration for the indexing pass.</returns>
    /// <exception cref="DirectoryNotFoundException">Thrown if <paramref name="rootDirectory"/> does not exist.</exception>
    public static IncrementalUpdateReport IndexDirectory(
        InvertedIndex index,
        string rootDirectory,
        IEnumerable<string>? extensions = null)
    {
        ArgumentNullException.ThrowIfNull(index);
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new ArgumentException("Root directory must not be empty.", nameof(rootDirectory));
        }

        var fullRoot = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Directory not found: {fullRoot}");
        }

        var startTs = Stopwatch.GetTimestamp();
        var allowedExtensions = DocumentParser.NormalizeExtensions(extensions);
        var previousStates = index.GetFileStates();
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);

        var added = 0;
        var updated = 0;
        var unchanged = 0;
        var skipped = 0;

        index.RootPath = fullRoot;

        foreach (var filePath in EnumerateFiles(fullRoot, allowedExtensions))
        {
            if (!DocumentParser.IsContainedInRoot(fullRoot, filePath))
            {
                skipped++;
                continue;
            }

            var relativePath = Path.GetRelativePath(fullRoot, filePath).Replace('\\', '/');

            FileInfo info;
            try
            {
                info = new FileInfo(filePath);
                if (!info.Exists || !DocumentParser.IsSafeFileInRoot(fullRoot, info) || info.Length > DocumentParser.MaxFileSizeBytes)
                {
                    skipped++;
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
                continue;
            }

            seenPaths.Add(relativePath);

            var ticks = info.LastWriteTimeUtc.Ticks;
            var size = info.Length;

            if (previousStates.TryGetValue(relativePath, out var existing))
            {
                if (existing.FileSizeBytes == size && existing.LastWriteUtcTicks == ticks)
                {
                    unchanged++;
                    continue;
                }
            }

            if (!DocumentParser.TryParse(fullRoot, filePath, out var parsed) || parsed is null)
            {
                skipped++;
                continue;
            }

            if (previousStates.TryGetValue(relativePath, out var prevAfterRead) &&
                prevAfterRead.FileSizeBytes == parsed.FileSizeBytes &&
                prevAfterRead.ContentHash == parsed.ContentHash)
            {
                index.TouchDocumentTimestamp(relativePath, parsed.LastWriteUtcTicks);
                unchanged++;
                continue;
            }

            var isNew = index.UpsertDocument(parsed);
            if (isNew)
            {
                added++;
            }
            else
            {
                updated++;
            }
        }

        var removed = 0;
        foreach (var existingPath in previousStates.Keys)
        {
            if (!seenPaths.Contains(existingPath))
            {
                if (index.RemoveDocument(existingPath))
                {
                    removed++;
                }
            }
        }

        var stats = index.GetStats();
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

    private static IEnumerable<string> EnumerateFiles(string rootDirectory, HashSet<string> allowedExtensions)
    {
        var dirs = new Stack<string>();
        dirs.Push(rootDirectory);

        while (dirs.Count > 0)
        {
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
                var dirName = Path.GetFileName(subDir);
                if (DocumentParser.IgnoredDirectories.Contains(dirName))
                {
                    continue;
                }

                // Never traverse directory symlinks/reparse points to avoid cycles and root escapes.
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
                var ext = Path.GetExtension(file);
                if (allowedExtensions.Contains(ext))
                {
                    yield return file;
                }
            }
        }
    }
}
