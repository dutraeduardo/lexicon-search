namespace Lexicon.Core.Indexing;

/// <summary>
/// Compact posting list entry representing a term's occurrences within a single document.
/// </summary>
/// <param name="DocId">Internal numeric document identifier.</param>
/// <param name="TitleTf">Term frequency in the title and filename field.</param>
/// <param name="HeadingTf">Term frequency in the headings field.</param>
/// <param name="BodyTf">Term frequency in the body text field.</param>
/// <param name="Positions">Ordered token positions in the body text field.</param>
public readonly record struct PostingEntry(
    int DocId,
    int TitleTf,
    int HeadingTf,
    int BodyTf,
    int[] Positions);

/// <summary>
/// Stored metadata and snippet preview text for an indexed document.
/// </summary>
/// <param name="DocId">Internal numeric document identifier.</param>
/// <param name="RelativePath">Normalized forward-slash path relative to the indexed root.</param>
/// <param name="Title">Extracted document title or filename.</param>
/// <param name="SnippetText">Stored text preview used to generate highlighted snippets.</param>
/// <param name="TitleLength">Analyzed token count of the title/filename field.</param>
/// <param name="HeadingLength">Analyzed token count of the headings field.</param>
/// <param name="BodyLength">Analyzed token count of the body field.</param>
/// <param name="FileSizeBytes">Original file size in bytes.</param>
/// <param name="LastWriteUtcTicks">UTC last write timestamp in ticks.</param>
/// <param name="ContentHash">FNV-1a 64-bit hash of the raw UTF-8 file content.</param>
public sealed record DocumentRecord(
    int DocId,
    string RelativePath,
    string Title,
    string SnippetText,
    int TitleLength,
    int HeadingLength,
    int BodyLength,
    long FileSizeBytes,
    long LastWriteUtcTicks,
    ulong ContentHash);

/// <summary>
/// Parsed document produced by <see cref="DocumentParser"/> before indexing.
/// </summary>
/// <param name="RelativePath">Normalized forward-slash relative path.</param>
/// <param name="Title">Extracted title (first Markdown H1 or filename).</param>
/// <param name="Headings">Extracted headings text.</param>
/// <param name="Body">Full body content.</param>
/// <param name="FileSizeBytes">Original file size in bytes.</param>
/// <param name="LastWriteUtcTicks">UTC last write timestamp in ticks.</param>
/// <param name="ContentHash">FNV-1a 64-bit hash of the raw file bytes.</param>
public sealed record ParsedDocument(
    string RelativePath,
    string Title,
    string Headings,
    string Body,
    long FileSizeBytes,
    long LastWriteUtcTicks,
    ulong ContentHash);

/// <summary>
/// Snapshot of global inverted index statistics.
/// </summary>
/// <param name="TotalDocuments">Total indexed document count.</param>
/// <param name="UniqueTerms">Total unique normalized vocabulary terms.</param>
/// <param name="AvgTitleLength">Average title token length.</param>
/// <param name="AvgHeadingLength">Average heading token length.</param>
/// <param name="AvgBodyLength">Average body token length.</param>
/// <param name="TotalBytesIndexed">Cumulative size of indexed source files in bytes.</param>
/// <param name="LastIndexedUtc">UTC timestamp of the last indexing operation.</param>
/// <param name="RootPath">Root directory associated with this index.</param>
public sealed record IndexStats(
    int TotalDocuments,
    int UniqueTerms,
    double AvgTitleLength,
    double AvgHeadingLength,
    double AvgBodyLength,
    long TotalBytesIndexed,
    DateTimeOffset LastIndexedUtc,
    string RootPath);

/// <summary>
/// Summary report returned by <see cref="Storage.IncrementalIndexer.IndexDirectory"/>.
/// </summary>
/// <param name="Added">Number of newly indexed files.</param>
/// <param name="Updated">Number of modified files reindexed.</param>
/// <param name="Removed">Number of deleted files removed from the index.</param>
/// <param name="Unchanged">Number of unchanged files skipped.</param>
/// <param name="Skipped">Number of files ignored (binary, oversized, or unreadable).</param>
/// <param name="TotalDocuments">Resulting total documents in the index.</param>
/// <param name="UniqueTerms">Resulting unique vocabulary terms in the index.</param>
/// <param name="ElapsedMs">Elapsed wall-clock time in milliseconds.</param>
public sealed record IncrementalUpdateReport(
    int Added,
    int Updated,
    int Removed,
    int Unchanged,
    int Skipped,
    int TotalDocuments,
    int UniqueTerms,
    double ElapsedMs);
