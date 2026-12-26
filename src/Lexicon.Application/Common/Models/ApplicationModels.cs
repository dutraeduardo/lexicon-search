namespace Lexicon.Application.Common.Models;

public enum SearchMode
{
    Exact = 0,
    Fuzzy = 1,
    Prefix = 2,
    Smart = 3
}

public sealed record WatcherStatusSnapshot(
    bool Enabled,
    bool Running,
    int ReindexRuns,
    int DebounceMs,
    IReadOnlyList<string> WatchedFolders,
    DateTimeOffset? LastReindexUtc,
    double LastLatencyMs);

public sealed record IndexStatsSnapshot(
    int TotalDocuments,
    int UniqueTerms,
    double AvgTitleLength,
    double AvgHeadingLength,
    double AvgBodyLength,
    long TotalBytesIndexed,
    DateTimeOffset LastIndexedUtc,
    double RssMb,
    string RootPath,
    WatcherStatusSnapshot Watcher);

public sealed record DocumentPreviewResult(
    string Path,
    string FullPath,
    string Title,
    long SizeBytes,
    int TotalLines,
    bool Truncated,
    string Content);

public sealed record IndexDocumentResult(
    string Path,
    bool Added,
    int TotalDocuments,
    int UniqueTerms);

public sealed record DeleteDocumentResult(
    string Path,
    bool Deleted,
    int TotalDocuments,
    int UniqueTerms);

public sealed record WatchedFoldersSnapshot(
    IReadOnlyList<string> WatchedFolders,
    bool WatcherActive,
    int ReindexRuns);

public sealed record DocumentListItem(
    string Path,
    string Title,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc,
    string Snippet);

public sealed record DocumentListResult(
    int TotalDocuments,
    IReadOnlyList<DocumentListItem> Documents);
