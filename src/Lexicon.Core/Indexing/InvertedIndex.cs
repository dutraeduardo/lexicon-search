using Lexicon.Core.Analysis;
using Lexicon.Core.Autocomplete;
using Lexicon.Core.Fuzzy;
using Lexicon.Core.Ranking;

namespace Lexicon.Core.Indexing;

/// <summary>
/// Thread-safe inverted index coordinating postings lists, global field statistics,
/// a <see cref="PrefixTrie"/> for autocomplete, and a <see cref="LevenshteinMatcher"/>
/// for fuzzy vocabulary expansion.
/// </summary>
public sealed class InvertedIndex : IDisposable
{
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private readonly Dictionary<string, List<PostingEntry>> _postings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _termGlobalFreq = new(StringComparer.Ordinal);
    private readonly Dictionary<int, DocumentRecord> _documents = new();
    private readonly Dictionary<string, int> _pathToDocId = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Dictionary<string, int>> _docTermCounts = new();
    private readonly PrefixTrie _trie = new();
    private readonly LevenshteinMatcher _fuzzyMatcher = new();

    private volatile TextAnalyzer _analyzer;
    private int _nextDocId = 1;
    private long _totalTitleLength;
    private long _totalHeadingLength;
    private long _totalBodyLength;
    private long _totalBytesIndexed;
    private DateTimeOffset _lastIndexedUtc = DateTimeOffset.UtcNow;
    private string _rootPath = string.Empty;

    /// <summary>
    /// Initializes a new empty <see cref="InvertedIndex"/>.
    /// </summary>
    /// <param name="analyzerOptions">Optional text analyzer settings.</param>
    public InvertedIndex(AnalyzerOptions? analyzerOptions = null)
    {
        _analyzer = new TextAnalyzer(analyzerOptions);
    }

    /// <summary>
    /// Gets the active text analyzer configuration.
    /// </summary>
    public AnalyzerOptions AnalyzerOptions
    {
        get
        {
            _lock.EnterReadLock();
            try
            {
                return _analyzer.Options;
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }
    }

    /// <summary>
    /// Gets or sets the root directory path associated with this index.
    /// </summary>
    public string RootPath
    {
        get
        {
            _lock.EnterReadLock();
            try
            {
                return _rootPath;
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }
        set
        {
            _lock.EnterWriteLock();
            try
            {
                _rootPath = value ?? string.Empty;
            }
            finally
            {
                _lock.ExitWriteLock();
            }
        }
    }

    /// <summary>
    /// Adds or replaces a parsed document inside the index under the write lock.
    /// </summary>
    /// <param name="document">Parsed document to index.</param>
    /// <returns><see langword="true"/> if a new document was added; <see langword="false"/> if an existing document was replaced.</returns>
    public bool UpsertDocument(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        // Tokenize outside the write lock so readers remain unblocked during analysis.
        var analyzed = PrepareDocument(document, _analyzer);

        _lock.EnterWriteLock();
        try
        {
            var isNew = true;
            int docId;
            if (_pathToDocId.TryGetValue(document.RelativePath, out var existingId))
            {
                RemoveDocumentUnsafe(existingId);
                docId = existingId;
                isNew = false;
            }
            else
            {
                docId = _nextDocId++;
            }

            InsertPreparedDocumentUnsafe(docId, analyzed);
            _lastIndexedUtc = DateTimeOffset.UtcNow;
            return isNew;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Removes a document by relative path if present.
    /// </summary>
    /// <param name="relativePath">Normalized forward-slash relative path.</param>
    /// <returns><see langword="true"/> if removed; otherwise <see langword="false"/>.</returns>
    public bool RemoveDocument(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath))
        {
            return false;
        }

        var normalized = relativePath.Replace('\\', '/');
        _lock.EnterWriteLock();
        try
        {
            if (!_pathToDocId.TryGetValue(normalized, out var docId))
            {
                return false;
            }

            RemoveDocumentUnsafe(docId);
            _lastIndexedUtc = DateTimeOffset.UtcNow;
            return true;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Clears all documents, postings, trie entries, and statistics.
    /// </summary>
    public void Clear()
    {
        _lock.EnterWriteLock();
        try
        {
            _postings.Clear();
            _termGlobalFreq.Clear();
            _documents.Clear();
            _pathToDocId.Clear();
            _docTermCounts.Clear();
            _trie.Clear();
            _fuzzyMatcher.Clear();
            _nextDocId = 1;
            _totalTitleLength = 0;
            _totalHeadingLength = 0;
            _totalBodyLength = 0;
            _totalBytesIndexed = 0;
            _lastIndexedUtc = DateTimeOffset.UtcNow;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Updates only the cached modification timestamp for an unchanged file whose content hash matched.
    /// </summary>
    /// <param name="relativePath">Forward-slash relative path.</param>
    /// <param name="newLastWriteUtcTicks">Updated UTC timestamp in ticks.</param>
    public void TouchDocumentTimestamp(string relativePath, long newLastWriteUtcTicks)
    {
        _lock.EnterWriteLock();
        try
        {
            if (_pathToDocId.TryGetValue(relativePath, out var docId) && _documents.TryGetValue(docId, out var rec))
            {
                _documents[docId] = rec with { LastWriteUtcTicks = newLastWriteUtcTicks };
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Returns a point-in-time snapshot of global index statistics.
    /// </summary>
    /// <returns>Current <see cref="IndexStats"/>.</returns>
    public IndexStats GetStats()
    {
        _lock.EnterReadLock();
        try
        {
            var count = _documents.Count;
            return new IndexStats(
                TotalDocuments: count,
                UniqueTerms: _postings.Count,
                AvgTitleLength: count > 0 ? (double)_totalTitleLength / count : 0.0,
                AvgHeadingLength: count > 0 ? (double)_totalHeadingLength / count : 0.0,
                AvgBodyLength: count > 0 ? (double)_totalBodyLength / count : 0.0,
                TotalBytesIndexed: _totalBytesIndexed,
                LastIndexedUtc: _lastIndexedUtc,
                RootPath: _rootPath);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Returns a snapshot of indexed document file metadata keyed by relative path for incremental diffing.
    /// </summary>
    /// <returns>Dictionary mapping relative path to <c>(FileSizeBytes, LastWriteUtcTicks, ContentHash)</c>.</returns>
    public Dictionary<string, (long FileSizeBytes, long LastWriteUtcTicks, ulong ContentHash)> GetFileStates()
    {
        _lock.EnterReadLock();
        try
        {
            var map = new Dictionary<string, (long, long, ulong)>(_documents.Count, StringComparer.Ordinal);
            foreach (var doc in _documents.Values)
            {
                map[doc.RelativePath] = (doc.FileSizeBytes, doc.LastWriteUtcTicks, doc.ContentHash);
            }

            return map;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Returns the most recently modified indexed documents, ordered newest first.
    /// </summary>
    /// <param name="limit">Maximum number of documents to return.</param>
    /// <returns>List of <see cref="DocumentRecord"/> ordered by descending modification timestamp.</returns>
    public IReadOnlyList<DocumentRecord> GetRecentDocuments(int limit)
    {
        if (limit <= 0)
        {
            return [];
        }

        _lock.EnterReadLock();
        try
        {
            return _documents.Values
                .OrderByDescending(d => d.LastWriteUtcTicks)
                .ThenBy(d => d.RelativePath, StringComparer.OrdinalIgnoreCase)
                .Take(limit)
                .ToArray();
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Executes a read-locked callback with direct consistent access to internal index structures.
    /// </summary>
    /// <typeparam name="T">Return type of the read operation.</typeparam>
    /// <param name="action">Callback invoked under the read lock.</param>
    /// <returns>Result returned by <paramref name="action"/>.</returns>
    internal T ReadLocked<T>(Func<ReadView, T> action)
    {
        _lock.EnterReadLock();
        try
        {
            var view = new ReadView(
                _analyzer,
                _postings,
                _termGlobalFreq,
                _documents,
                _trie,
                _fuzzyMatcher,
                _totalTitleLength,
                _totalHeadingLength,
                _totalBodyLength,
                _totalBytesIndexed,
                _lastIndexedUtc,
                _rootPath);
            return action(view);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Atomically replaces the entire index state (used during binary deserialization).
    /// </summary>
    internal void ReplaceState(
        AnalyzerOptions analyzerOptions,
        string rootPath,
        long totalBytesIndexed,
        DateTimeOffset lastIndexedUtc,
        List<DocumentRecord> documents,
        Dictionary<string, (int GlobalFreq, List<PostingEntry> Entries)> postings)
    {
        _lock.EnterWriteLock();
        try
        {
            _analyzer = new TextAnalyzer(analyzerOptions);
            _rootPath = rootPath;
            _totalBytesIndexed = totalBytesIndexed;
            _lastIndexedUtc = lastIndexedUtc;

            _postings.Clear();
            _termGlobalFreq.Clear();
            _documents.Clear();
            _pathToDocId.Clear();
            _docTermCounts.Clear();
            _trie.Clear();
            _fuzzyMatcher.Clear();
            _totalTitleLength = 0;
            _totalHeadingLength = 0;
            _totalBodyLength = 0;

            var maxDocId = 0;
            foreach (var doc in documents)
            {
                _documents[doc.DocId] = doc;
                _pathToDocId[doc.RelativePath] = doc.DocId;
                _docTermCounts[doc.DocId] = new Dictionary<string, int>(StringComparer.Ordinal);
                _totalTitleLength += doc.TitleLength;
                _totalHeadingLength += doc.HeadingLength;
                _totalBodyLength += doc.BodyLength;
                if (doc.DocId > maxDocId)
                {
                    maxDocId = doc.DocId;
                }
            }

            _nextDocId = maxDocId + 1;

            foreach (var (term, data) in postings)
            {
                _postings[term] = data.Entries;
                _termGlobalFreq[term] = data.GlobalFreq;
                _trie.Add(term, data.GlobalFreq);
                _fuzzyMatcher.Add(term, data.GlobalFreq);

                foreach (var entry in data.Entries)
                {
                    var totalTf = entry.TitleTf + entry.HeadingTf + entry.BodyTf;
                    if (_docTermCounts.TryGetValue(entry.DocId, out var counts))
                    {
                        counts[term] = totalTf;
                    }
                }
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Releases the underlying <see cref="ReaderWriterLockSlim"/>.
    /// </summary>
    public void Dispose()
    {
        _lock.Dispose();
    }

    private static PreparedDocument PrepareDocument(ParsedDocument doc, TextAnalyzer analyzer)
    {
        var titleTokens = analyzer.Analyze(doc.Title);
        var headingTokens = analyzer.Analyze(doc.Headings);
        var bodyTokens = analyzer.Analyze(doc.Body);
        var pathTokens = analyzer.Analyze(StripMultiRootPrefix(doc.RelativePath));

        var termData = new Dictionary<string, TermAccumulator>(StringComparer.Ordinal);

        foreach (var token in titleTokens)
        {
            if (!termData.TryGetValue(token.Term, out var acc))
            {
                acc = new TermAccumulator();
                termData[token.Term] = acc;
            }

            acc.TitleTf++;
        }

        var extraPathTitleTokens = 0;
        foreach (var token in pathTokens)
        {
            if (!termData.TryGetValue(token.Term, out var acc))
            {
                acc = new TermAccumulator();
                termData[token.Term] = acc;
            }

            if (acc.TitleTf == 0)
            {
                acc.TitleTf = 1;
                extraPathTitleTokens++;
            }
        }

        foreach (var token in headingTokens)
        {
            if (!termData.TryGetValue(token.Term, out var acc))
            {
                acc = new TermAccumulator();
                termData[token.Term] = acc;
            }

            acc.HeadingTf++;
        }

        foreach (var token in bodyTokens)
        {
            if (!termData.TryGetValue(token.Term, out var acc))
            {
                acc = new TermAccumulator();
                termData[token.Term] = acc;
            }

            acc.BodyTf++;
            acc.Positions.Add(token.Position);
        }

        var snippetSource = doc.Body.Length <= DocumentParser.MaxSnippetSourceChars
            ? doc.Body
            : doc.Body[..DocumentParser.MaxSnippetSourceChars];

        return new PreparedDocument(
            doc.RelativePath,
            doc.Title,
            snippetSource,
            titleTokens.Count + extraPathTitleTokens,
            headingTokens.Count,
            bodyTokens.Count,
            doc.FileSizeBytes,
            doc.LastWriteUtcTicks,
            doc.ContentHash,
            termData);
    }

    internal static string StripMultiRootPrefix(string path)
    {
        var colonIdx = path.IndexOf(':');
        if (colonIdx > 0)
        {
            var allDigits = true;
            for (var i = 0; i < colonIdx; i++)
            {
                if (!char.IsAsciiDigit(path[i]))
                {
                    allDigits = false;
                    break;
                }
            }

            if (allDigits)
            {
                return path[(colonIdx + 1)..];
            }
        }

        return path;
    }

    private void InsertPreparedDocumentUnsafe(int docId, PreparedDocument prepared)
    {
        var record = new DocumentRecord(
            docId,
            prepared.RelativePath,
            prepared.Title,
            prepared.SnippetText,
            prepared.TitleLength,
            prepared.HeadingLength,
            prepared.BodyLength,
            prepared.FileSizeBytes,
            prepared.LastWriteUtcTicks,
            prepared.ContentHash);

        _documents[docId] = record;
        _pathToDocId[prepared.RelativePath] = docId;
        _totalTitleLength += prepared.TitleLength;
        _totalHeadingLength += prepared.HeadingLength;
        _totalBodyLength += prepared.BodyLength;
        _totalBytesIndexed += prepared.FileSizeBytes;

        var docCounts = new Dictionary<string, int>(prepared.Terms.Count, StringComparer.Ordinal);
        _docTermCounts[docId] = docCounts;

        foreach (var (term, acc) in prepared.Terms)
        {
            var entry = new PostingEntry(
                docId,
                acc.TitleTf,
                acc.HeadingTf,
                acc.BodyTf,
                acc.Positions.Count > 0 ? acc.Positions.ToArray() : []);

            if (!_postings.TryGetValue(term, out var list))
            {
                list = new List<PostingEntry>();
                _postings[term] = list;
            }

            InsertSortedByDocId(list, entry);

            var totalTf = acc.TitleTf + acc.HeadingTf + acc.BodyTf;
            docCounts[term] = totalTf;
            _termGlobalFreq[term] = _termGlobalFreq.TryGetValue(term, out var gf) ? gf + totalTf : totalTf;
            _trie.Add(term, totalTf);
            _fuzzyMatcher.Add(term, totalTf);
        }
    }

    private void RemoveDocumentUnsafe(int docId)
    {
        if (!_documents.Remove(docId, out var doc))
        {
            return;
        }

        _pathToDocId.Remove(doc.RelativePath);
        _totalTitleLength -= doc.TitleLength;
        _totalHeadingLength -= doc.HeadingLength;
        _totalBodyLength -= doc.BodyLength;
        _totalBytesIndexed -= doc.FileSizeBytes;

        if (!_docTermCounts.Remove(docId, out var docCounts))
        {
            return;
        }

        foreach (var (term, totalTf) in docCounts)
        {
            if (_postings.TryGetValue(term, out var list))
            {
                var idx = BinarySearchDocId(list, docId);
                if (idx >= 0)
                {
                    list.RemoveAt(idx);
                }

                if (list.Count == 0)
                {
                    _postings.Remove(term);
                }
            }

            if (_termGlobalFreq.TryGetValue(term, out var gf))
            {
                var next = gf - totalTf;
                if (next <= 0)
                {
                    _termGlobalFreq.Remove(term);
                }
                else
                {
                    _termGlobalFreq[term] = next;
                }
            }

            _trie.Remove(term, totalTf);
            _fuzzyMatcher.Remove(term, totalTf);
        }
    }

    private static void InsertSortedByDocId(List<PostingEntry> list, PostingEntry entry)
    {
        if (list.Count == 0 || list[^1].DocId < entry.DocId)
        {
            list.Add(entry);
            return;
        }

        var lo = 0;
        var hi = list.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (list[mid].DocId < entry.DocId)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        list.Insert(lo, entry);
    }

    private static int BinarySearchDocId(List<PostingEntry> list, int docId)
    {
        var lo = 0;
        var hi = list.Count - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var cmp = list[mid].DocId.CompareTo(docId);
            if (cmp == 0)
            {
                return mid;
            }

            if (cmp < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return -1;
    }

    private sealed class TermAccumulator
    {
        public int TitleTf { get; set; }
        public int HeadingTf { get; set; }
        public int BodyTf { get; set; }
        public List<int> Positions { get; } = new(4);
    }

    private sealed record PreparedDocument(
        string RelativePath,
        string Title,
        string SnippetText,
        int TitleLength,
        int HeadingLength,
        int BodyLength,
        long FileSizeBytes,
        long LastWriteUtcTicks,
        ulong ContentHash,
        Dictionary<string, TermAccumulator> Terms);

    internal readonly record struct ReadView(
        TextAnalyzer Analyzer,
        Dictionary<string, List<PostingEntry>> Postings,
        Dictionary<string, int> TermGlobalFreq,
        Dictionary<int, DocumentRecord> Documents,
        PrefixTrie Trie,
        LevenshteinMatcher FuzzyMatcher,
        long TotalTitleLength,
        long TotalHeadingLength,
        long TotalBodyLength,
        long TotalBytesIndexed,
        DateTimeOffset LastIndexedUtc,
        string RootPath);
}
