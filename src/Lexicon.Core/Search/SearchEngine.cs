using System.Diagnostics;
using Lexicon.Core.Analysis;
using Lexicon.Core.Indexing;
using Lexicon.Core.Query;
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
            var parsed = QueryParser.Parse(query);
            if (parsed.IsEmpty || view.Documents.Count == 0)
            {
                return new SearchResult(query, 0, [], [], null, 0.0);
            }

            var totalDocs = view.Documents.Count;
            var avgTitle = (double)view.TotalTitleLength / totalDocs;
            var avgHeading = (double)view.TotalHeadingLength / totalDocs;
            var avgBody = (double)view.TotalBodyLength / totalDocs;

            // Build excluded document set from -term / -"phrase" clauses.
            HashSet<int>? excludedDocs = null;
            if (parsed.ExcludedTerms.Count > 0)
            {
                excludedDocs = new HashSet<int>();
                foreach (var excludedRaw in parsed.ExcludedTerms)
                {
                    var excludedSeq = ExtractSequentialTerms(view.Analyzer.Analyze(excludedRaw));
                    if (excludedSeq.Count == 0)
                    {
                        continue;
                    }

                    if (excludedSeq.Count == 1)
                    {
                        if (view.Postings.TryGetValue(excludedSeq[0], out var exPostings))
                        {
                            foreach (var entry in exPostings)
                            {
                                excludedDocs.Add(entry.DocId);
                            }
                        }
                    }
                    else
                    {
                        var exPhraseMatches = FindPhraseMatches(view.Postings, excludedSeq);
                        foreach (var docId in exPhraseMatches.Keys)
                        {
                            excludedDocs.Add(docId);
                        }
                    }
                }
            }

            // Evaluate exact phrases strictly using PostingEntry.Positions (no fuzzy expansion inside quotes).
            var analyzedPhrases = new List<(List<string> Terms, Dictionary<int, int> Matches)>(parsed.Phrases.Count);
            HashSet<int>? requiredDocs = null;
            var hadAnyPhrase = parsed.Phrases.Count > 0;

            foreach (var rawPhrase in parsed.Phrases)
            {
                var seqTerms = ExtractSequentialTerms(view.Analyzer.Analyze(rawPhrase));
                if (seqTerms.Count == 0)
                {
                    return new SearchResult(query, 0, [], [], null, 0.0);
                }

                var matches = FindPhraseMatches(view.Postings, seqTerms);
                if (matches.Count == 0)
                {
                    return new SearchResult(query, 0, [], [], null, 0.0);
                }

                // Filter matches against ext:, path:, and -term constraints.
                var filteredDocIds = new HashSet<int>();
                foreach (var docId in matches.Keys)
                {
                    if (excludedDocs is not null && excludedDocs.Contains(docId))
                    {
                        continue;
                    }

                    if (view.Documents.TryGetValue(docId, out var doc) &&
                        MatchesFilters(doc, parsed.Extensions, parsed.PathFilters))
                    {
                        filteredDocIds.Add(docId);
                    }
                }

                if (filteredDocIds.Count == 0)
                {
                    return new SearchResult(query, 0, [], [], null, 0.0);
                }

                if (requiredDocs is null)
                {
                    requiredDocs = filteredDocIds;
                }
                else
                {
                    requiredDocs.IntersectWith(filteredDocIds);
                    if (requiredDocs.Count == 0)
                    {
                        return new SearchResult(query, 0, [], [], null, 0.0);
                    }
                }

                analyzedPhrases.Add((seqTerms, matches));
            }

            // Extract loose positive terms (fuzzy expansion remains enabled only for these terms).
            var looseTokens = parsed.Terms.Count > 0
                ? view.Analyzer.Analyze(string.Join(' ', parsed.Terms))
                : [];

            var uniqueLooseTerms = new List<string>(looseTokens.Count);
            var seenLooseTerms = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in looseTokens)
            {
                if (seenLooseTerms.Add(token.Term))
                {
                    uniqueLooseTerms.Add(token.Term);
                }
            }

            var scores = new Dictionary<int, double>();
            var matchedPerDoc = new Dictionary<int, HashSet<string>>();
            var corrections = new List<FuzzyCorrection>();
            var correctionMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var highlightTerms = new HashSet<string>(StringComparer.Ordinal);

            // Filter-only query (e.g. "ext:md path:docs" or "ext:cs -legacy").
            if (!hadAnyPhrase && uniqueLooseTerms.Count == 0)
            {
                if (!parsed.HasFilters)
                {
                    return new SearchResult(query, 0, [], [], null, 0.0);
                }

                foreach (var (docId, doc) in view.Documents)
                {
                    if (excludedDocs is not null && excludedDocs.Contains(docId))
                    {
                        continue;
                    }

                    if (MatchesFilters(doc, parsed.Extensions, parsed.PathFilters))
                    {
                        scores[docId] = 1.0;
                        matchedPerDoc[docId] = new HashSet<string>(StringComparer.Ordinal);
                    }
                }
            }
            else
            {
                // Score exact phrase terms (no fuzzy) and apply BM25F phrase relevance bonus.
                var scoredPhraseTerms = new HashSet<string>(StringComparer.Ordinal);
                var safePhraseBoost = double.IsFinite(opts.PhraseBoost)
                    ? Math.Clamp(opts.PhraseBoost, 1.0, 10.0)
                    : 1.0;
                var phraseBoostFactor = safePhraseBoost - 1.0;

                foreach (var (seqTerms, matches) in analyzedPhrases)
                {
                    var uniqueInPhrase = new List<string>(seqTerms.Count);
                    var seenInPhrase = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var term in seqTerms)
                    {
                        if (seenInPhrase.Add(term))
                        {
                            uniqueInPhrase.Add(term);
                            highlightTerms.Add(term);
                        }
                    }

                    foreach (var term in uniqueInPhrase)
                    {
                        if (scoredPhraseTerms.Add(term) && view.Postings.TryGetValue(term, out var phrasePostings))
                        {
                            AccumulatePostings(
                                phrasePostings,
                                term,
                                penalty: 1.0,
                                view.Documents,
                                totalDocs,
                                avgTitle,
                                avgHeading,
                                avgBody,
                                requiredDocs,
                                excludedDocs,
                                parsed.Extensions,
                                parsed.PathFilters,
                                scores,
                                matchedPerDoc);
                        }
                    }

                    // Apply bonus only for multi-term exact adjacent phrases.
                    if (seqTerms.Count >= 2 && phraseBoostFactor > 0.0 && requiredDocs is not null)
                    {
                        foreach (var term in uniqueInPhrase)
                        {
                            if (!view.Postings.TryGetValue(term, out var termPostings))
                            {
                                continue;
                            }

                            var df = termPostings.Count;
                            foreach (var entry in termPostings)
                            {
                                if (!requiredDocs.Contains(entry.DocId) || !matches.TryGetValue(entry.DocId, out var occCount))
                                {
                                    continue;
                                }

                                if (!view.Documents.TryGetValue(entry.DocId, out var doc))
                                {
                                    continue;
                                }

                                var baseContribution = _scorer.ScoreTerm(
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

                                if (baseContribution > 0.0)
                                {
                                    var bonusScale = phraseBoostFactor * (1.0 + 0.15 * Math.Min(occCount - 1, 4));
                                    scores[entry.DocId] = scores.TryGetValue(entry.DocId, out var cur)
                                        ? cur + (baseContribution * bonusScale)
                                        : baseContribution * bonusScale;
                                }
                            }
                        }
                    }
                }

                // Score loose terms outside quotes (exact match or fuzzy expansion).
                foreach (var queryTerm in uniqueLooseTerms)
                {
                    if (scoredPhraseTerms.Contains(queryTerm))
                    {
                        continue;
                    }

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
                            requiredDocs,
                            excludedDocs,
                            parsed.Extensions,
                            parsed.PathFilters,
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
                                        requiredDocs,
                                        excludedDocs,
                                        parsed.Extensions,
                                        parsed.PathFilters,
                                        scores,
                                        matchedPerDoc);
                                }
                            }
                        }
                    }
                }
            }

            if (scores.Count == 0)
            {
                return new SearchResult(query, 0, [], corrections, BuildDidYouMean(uniqueLooseTerms, correctionMap), 0.0);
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
                BuildDidYouMean(uniqueLooseTerms, correctionMap),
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
        HashSet<int>? requiredDocs,
        HashSet<int>? excludedDocs,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string> pathFilters,
        Dictionary<int, double> scores,
        Dictionary<int, HashSet<string>> matchedPerDoc)
    {
        var df = postings.Count;
        foreach (var entry in postings)
        {
            if (requiredDocs is not null && !requiredDocs.Contains(entry.DocId))
            {
                continue;
            }

            if (excludedDocs is not null && excludedDocs.Contains(entry.DocId))
            {
                continue;
            }

            if (!documents.TryGetValue(entry.DocId, out var doc))
            {
                continue;
            }

            if (!MatchesFilters(doc, extensions, pathFilters))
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

    private static List<string> ExtractSequentialTerms(List<Token> tokens)
    {
        var result = new List<string>(tokens.Count);
        var seenPositions = new HashSet<int>();
        foreach (var token in tokens)
        {
            // Skip duplicate positions (e.g. joined camelCase/snake_case forms emitted at startPosition).
            if (seenPositions.Add(token.Position))
            {
                result.Add(token.Term);
            }
        }

        return result;
    }

    private static Dictionary<int, int> FindPhraseMatches(
        Dictionary<string, List<PostingEntry>> postings,
        List<string> seqTerms)
    {
        var matches = new Dictionary<int, int>();
        if (seqTerms.Count == 0)
        {
            return matches;
        }

        var termLists = new List<PostingEntry>[seqTerms.Count];
        for (var i = 0; i < seqTerms.Count; i++)
        {
            if (!postings.TryGetValue(seqTerms[i], out var list) || list.Count == 0)
            {
                return matches;
            }

            termLists[i] = list;
        }

        if (seqTerms.Count == 1)
        {
            foreach (var entry in termLists[0])
            {
                var count = entry.TitleTf + entry.HeadingTf + entry.BodyTf;
                matches[entry.DocId] = Math.Max(1, count);
            }

            return matches;
        }

        // Multi-pointer intersection over sorted PostingEntry lists by DocId.
        var cursors = new int[termLists.Length];
        var positionsBuffer = new int[termLists.Length][];

        while (cursors[0] < termLists[0].Count)
        {
            var candidateDocId = termLists[0][cursors[0]].DocId;
            var allAligned = true;

            for (var i = 1; i < termLists.Length; i++)
            {
                var list = termLists[i];
                var idx = cursors[i];
                while (idx < list.Count && list[idx].DocId < candidateDocId)
                {
                    idx++;
                }

                cursors[i] = idx;
                if (idx >= list.Count)
                {
                    return matches;
                }

                if (list[idx].DocId > candidateDocId)
                {
                    // Advance cursor 0 to at least list[idx].DocId on next iteration.
                    var targetDocId = list[idx].DocId;
                    while (cursors[0] < termLists[0].Count && termLists[0][cursors[0]].DocId < targetDocId)
                    {
                        cursors[0]++;
                    }

                    allAligned = false;
                    break;
                }
            }

            if (!allAligned)
            {
                continue;
            }

            for (var i = 0; i < termLists.Length; i++)
            {
                positionsBuffer[i] = termLists[i][cursors[i]].Positions;
            }

            var occ = CountAdjacentOccurrences(positionsBuffer);
            if (occ > 0)
            {
                matches[candidateDocId] = occ;
            }

            cursors[0]++;
        }

        return matches;
    }

    private static int CountAdjacentOccurrences(int[][] termPositions)
    {
        var first = termPositions[0];
        if (first.Length == 0)
        {
            return 0;
        }

        var posCursors = new int[termPositions.Length];
        var count = 0;

        for (var p0 = 0; p0 < first.Length; p0++)
        {
            var startPos = first[p0];
            var matched = true;

            for (var k = 1; k < termPositions.Length; k++)
            {
                var arr = termPositions[k];
                var target = startPos + k;
                var idx = posCursors[k];

                while (idx < arr.Length && arr[idx] < target)
                {
                    idx++;
                }

                posCursors[k] = idx;
                if (idx >= arr.Length || arr[idx] != target)
                {
                    matched = false;
                    if (idx >= arr.Length)
                    {
                        return count;
                    }

                    break;
                }
            }

            if (matched)
            {
                count++;
            }
        }

        return count;
    }

    private static bool MatchesFilters(
        DocumentRecord doc,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string> pathFilters)
    {
        if (extensions.Count > 0)
        {
            var docExt = Path.GetExtension(doc.RelativePath);
            var extMatched = false;
            for (var i = 0; i < extensions.Count; i++)
            {
                if (docExt.Equals(extensions[i], StringComparison.OrdinalIgnoreCase))
                {
                    extMatched = true;
                    break;
                }
            }

            if (!extMatched)
            {
                return false;
            }
        }

        if (pathFilters.Count > 0)
        {
            var path = doc.RelativePath;
            for (var i = 0; i < pathFilters.Count; i++)
            {
                if (!path.Contains(pathFilters[i], StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        return true;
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
