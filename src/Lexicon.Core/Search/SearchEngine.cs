using System.Diagnostics;
using Lexicon.Core.Indexing;
using Lexicon.Core.Ranking;

namespace Lexicon.Core.Search;

/// <summary>
/// High-level full-text search facade combining <see cref="InvertedIndex"/>,
/// <see cref="Bm25Scorer"/>, <see cref="SnippetGenerator"/>, prefix Trie autocomplete,
/// and Damerau-Levenshtein fuzzy expansion.
/// </summary>
public sealed class SearchEngine : IDisposable
{
    private readonly InvertedIndex _index;
    private readonly Bm25Scorer _scorer;

    /// <summary>
    /// Initializes a new <see cref="SearchEngine"/> wrapping the given index and optional BM25F scorer.
    /// </summary>
    /// <param name="index">Backing inverted index instance.</param>
    /// <param name="scorer">Optional BM25F scorer; defaults to <see cref="Bm25Options.Default"/>.</param>
    public SearchEngine(InvertedIndex? index = null, Bm25Scorer? scorer = null)
    {
        _index = index ?? new InvertedIndex();
        _scorer = scorer ?? new Bm25Scorer();
    }

    /// <summary>
    /// Gets the backing inverted index.
    /// </summary>
    public InvertedIndex Index => _index;

    /// <summary>
    /// Gets the active BM25F scorer.
    /// </summary>
    public Bm25Scorer Scorer => _scorer;

    /// <summary>
    /// Executes a ranked full-text search query against the index.
    /// </summary>
    /// <param name="query">Raw search query string.</param>
    /// <param name="options">Optional search options.</param>
    /// <returns>Ranked hits, applied fuzzy corrections, and query latency.</returns>
    public SearchResult Search(string? query, SearchOptions? options = null)
    {
        var opts = options ?? SearchOptions.Default;
        var limit = Math.Clamp(opts.Limit, 1, 200);
        var startTs = Stopwatch.GetTimestamp();

        if (string.IsNullOrWhiteSpace(query))
        {
            return new SearchResult(
                query ?? string.Empty,
                0,
                [],
                [],
                null,
                GetElapsedMs(startTs));
        }

        var result = _index.ReadLocked(view =>
        {
            var rawTokens = view.Analyzer.Analyze(query);
            if (rawTokens.Count == 0 || view.Documents.Count == 0)
            {
                return new SearchResult(query, 0, [], [], null, 0.0);
            }

            var totalDocs = view.Documents.Count;
            var avgTitle = (double)view.TotalTitleLength / totalDocs;
            var avgHeading = (double)view.TotalHeadingLength / totalDocs;
            var avgBody = (double)view.TotalBodyLength / totalDocs;

            var uniqueQueryTerms = new List<string>(rawTokens.Count);
            var seenTerms = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in rawTokens)
            {
                if (seenTerms.Add(token.Term))
                {
                    uniqueQueryTerms.Add(token.Term);
                }
            }

            var scores = new Dictionary<int, double>();
            var matchedPerDoc = new Dictionary<int, HashSet<string>>();
            var corrections = new List<FuzzyCorrection>();
            var correctionMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var highlightTerms = new HashSet<string>(StringComparer.Ordinal);

            foreach (var queryTerm in uniqueQueryTerms)
            {
                if (view.Postings.TryGetValue(queryTerm, out var exactPostings))
                {
                    highlightTerms.Add(queryTerm);
                    AccumulatePostings(
                        exactPostings,
                        queryTerm,
                        penalty: 1.0,
                        view.Documents,
                        totalDocs,
                        avgTitle,
                        avgHeading,
                        avgBody,
                        scores,
                        matchedPerDoc);
                }
                else if (opts.Fuzzy)
                {
                    var fuzzyMatches = view.FuzzyMatcher.FindMatches(queryTerm, opts.MaxFuzzyExpansions);
                    if (fuzzyMatches.Count > 0)
                    {
                        correctionMap[queryTerm] = fuzzyMatches[0].Term;
                        foreach (var fm in fuzzyMatches)
                        {
                            corrections.Add(new FuzzyCorrection(queryTerm, fm.Term, fm.Distance));
                            if (view.Postings.TryGetValue(fm.Term, out var fuzzyPostings))
                            {
                                highlightTerms.Add(fm.Term);
                                var penalty = _scorer.GetFuzzyPenalty(fm.Distance);
                                AccumulatePostings(
                                    fuzzyPostings,
                                    fm.Term,
                                    penalty,
                                    view.Documents,
                                    totalDocs,
                                    avgTitle,
                                    avgHeading,
                                    avgBody,
                                    scores,
                                    matchedPerDoc);
                            }
                        }
                    }
                }
            }

            if (scores.Count == 0)
            {
                return new SearchResult(query, 0, [], corrections, BuildDidYouMean(uniqueQueryTerms, correctionMap), 0.0);
            }

            var ranked = new List<(int DocId, double Score, string Title, string Path)>(scores.Count);
            foreach (var (docId, score) in scores)
            {
                var doc = view.Documents[docId];
                ranked.Add((docId, score, doc.Title, doc.RelativePath));
            }

            ranked.Sort(static (a, b) =>
            {
                var scoreCmp = b.Score.CompareTo(a.Score);
                if (scoreCmp != 0)
                {
                    return scoreCmp;
                }

                var titleCmp = string.CompareOrdinal(a.Title, b.Title);
                return titleCmp != 0 ? titleCmp : string.CompareOrdinal(a.Path, b.Path);
            });

            var take = Math.Min(limit, ranked.Count);
            var hits = new List<SearchHit>(take);
            for (var i = 0; i < take; i++)
            {
                var item = ranked[i];
                var doc = view.Documents[item.DocId];
                var matched = matchedPerDoc[item.DocId].OrderBy(static t => t, StringComparer.Ordinal).ToArray();
                var snippet = SnippetGenerator.Build(
                    doc.SnippetText,
                    view.Analyzer,
                    highlightTerms,
                    opts.SnippetLength,
                    opts.HighlightOpen,
                    opts.HighlightClose);

                hits.Add(new SearchHit(
                    doc.RelativePath,
                    doc.Title,
                    Math.Round(item.Score, 6),
                    snippet,
                    matched));
            }

            return new SearchResult(
                query,
                ranked.Count,
                hits,
                corrections,
                BuildDidYouMean(uniqueQueryTerms, correctionMap),
                0.0);
        });

        return result with { LatencyMs = Math.Round(GetElapsedMs(startTs), 4) };
    }

    /// <summary>
    /// Returns top prefix autocomplete suggestions backed by the in-memory <see cref="Autocomplete.PrefixTrie"/>.
    /// </summary>
    /// <param name="prefix">Raw prefix string (diacritics and casing are normalized automatically).</param>
    /// <param name="limit">Maximum number of suggestions to return.</param>
    /// <returns>Ordered suggestions and lookup latency.</returns>
    public SuggestResult Suggest(string? prefix, int limit = 8)
    {
        var clampedLimit = Math.Clamp(limit, 1, 50);
        var startTs = Stopwatch.GetTimestamp();

        if (string.IsNullOrWhiteSpace(prefix))
        {
            return new SuggestResult(prefix ?? string.Empty, [], Math.Round(GetElapsedMs(startTs), 4));
        }

        var suggestions = _index.ReadLocked(view =>
        {
            var normalized = view.Analyzer.NormalizeTerm(prefix, applyStemming: false);
            if (normalized.Length == 0)
            {
                return Array.Empty<SuggestionItem>();
            }

            var entries = view.Trie.Suggest(normalized, clampedLimit);
            var items = new SuggestionItem[entries.Count];
            for (var i = 0; i < entries.Count; i++)
            {
                items[i] = new SuggestionItem(entries[i].Term, entries[i].Frequency);
            }

            return items;
        });

        return new SuggestResult(prefix, suggestions, Math.Round(GetElapsedMs(startTs), 4));
    }

    /// <summary>
    /// Releases the underlying inverted index resources.
    /// </summary>
    public void Dispose()
    {
        _index.Dispose();
    }

    private void AccumulatePostings(
        List<PostingEntry> postings,
        string matchedTerm,
        double penalty,
        Dictionary<int, DocumentRecord> documents,
        int totalDocs,
        double avgTitle,
        double avgHeading,
        double avgBody,
        Dictionary<int, double> scores,
        Dictionary<int, HashSet<string>> matchedPerDoc)
    {
        var df = postings.Count;
        foreach (var entry in postings)
        {
            if (!documents.TryGetValue(entry.DocId, out var doc))
            {
                continue;
            }

            var contribution = penalty * _scorer.ScoreTerm(
                df,
                totalDocs,
                entry.TitleTf,
                entry.HeadingTf,
                entry.BodyTf,
                doc.TitleLength,
                doc.HeadingLength,
                doc.BodyLength,
                avgTitle,
                avgHeading,
                avgBody);

            if (contribution <= 0.0)
            {
                continue;
            }

            scores[entry.DocId] = scores.TryGetValue(entry.DocId, out var current)
                ? current + contribution
                : contribution;

            if (!matchedPerDoc.TryGetValue(entry.DocId, out var matched))
            {
                matched = new HashSet<string>(StringComparer.Ordinal);
                matchedPerDoc[entry.DocId] = matched;
            }

            matched.Add(matchedTerm);
        }
    }

    private static string? BuildDidYouMean(List<string> originalTerms, Dictionary<string, string> replacements)
    {
        if (replacements.Count == 0)
        {
            return null;
        }

        var replaced = new string[originalTerms.Count];
        for (var i = 0; i < originalTerms.Count; i++)
        {
            var term = originalTerms[i];
            replaced[i] = replacements.TryGetValue(term, out var corrected) ? corrected : term;
        }

        return string.Join(' ', replaced);
    }

    private static double GetElapsedMs(long startTimestamp) =>
        Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
}
