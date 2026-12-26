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
            var optionExtensions = NormalizeOptionExtensions(opts.Extensions);
            if ((parsed.IsEmpty && optionExtensions.Count == 0) || view.Documents.Count == 0)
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
                        MatchesFilters(doc, parsed.Extensions, optionExtensions, parsed.PathFilters))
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

            // Extract loose positive terms (Smart and Prefix modes also keep mid-word stopword prefixes).
            var uniqueLooseTerms = opts.Smart || opts.Prefix
                ? ExtractSmartTerms(parsed.Terms, query, view.Analyzer)
                : ExtractStandardLooseTerms(parsed.Terms, view.Analyzer);

            var scores = new Dictionary<int, double>();
            var matchedPerDoc = new Dictionary<int, HashSet<string>>();
            var corrections = new List<FuzzyCorrection>();
            var correctionMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var highlightTerms = new HashSet<string>(StringComparer.Ordinal);

            // Filter-only query (e.g. "ext:md path:docs" or "ext:cs -legacy").
            if (!hadAnyPhrase && uniqueLooseTerms.Count == 0 && (!opts.Smart || parsed.Terms.Count == 0))
            {
                if (!parsed.HasFilters && optionExtensions.Count == 0)
                {
                    return new SearchResult(query, 0, [], [], null, 0.0);
                }

                foreach (var (docId, doc) in view.Documents)
                {
                    if (excludedDocs is not null && excludedDocs.Contains(docId))
                    {
                        continue;
                    }

                    if (MatchesFilters(doc, parsed.Extensions, optionExtensions, parsed.PathFilters))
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
                                optionExtensions,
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

                if (opts.Smart)
                {
                    var docConceptMatches = new Dictionary<int, HashSet<string>>();
                    var (directlyMatchedTerms, filenameMatchedDocsPerTerm) = ScoreSmartFilenameAndPath(
                        parsed.Terms,
                        query,
                        view.Documents,
                        requiredDocs,
                        excludedDocs,
                        parsed.Extensions,
                        optionExtensions,
                        parsed.PathFilters,
                        scores,
                        matchedPerDoc,
                        highlightTerms);

                    foreach (var (termKey, docSet) in filenameMatchedDocsPerTerm)
                    {
                        foreach (var dId in docSet)
                        {
                            RecordConceptMatch(docConceptMatches, dId, termKey);
                        }
                    }

                    var unmatchedTerms = new List<string>();

                    foreach (var queryTerm in uniqueLooseTerms)
                    {
                        if (scoredPhraseTerms.Contains(queryTerm))
                        {
                            continue;
                        }

                        var termMatched = directlyMatchedTerms.Contains(queryTerm);
                        var scoresBefore = SnapshotScores(scores);

                        // 1. Exact token match
                        if (view.Postings.TryGetValue(queryTerm, out var exactPostings))
                        {
                            termMatched = true;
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
                                optionExtensions,
                                parsed.PathFilters,
                                scores,
                                matchedPerDoc);
                        }

                        // 2. Prefix match via in-memory Trie
                        if (queryTerm.Length >= 2)
                        {
                            var prefixMatches = view.Trie.Suggest(queryTerm, 8);
                            foreach (var pm in prefixMatches)
                            {
                                if (pm.Term.Equals(queryTerm, StringComparison.Ordinal))
                                {
                                    continue;
                                }

                                if (view.Postings.TryGetValue(pm.Term, out var prefPostings))
                                {
                                    termMatched = true;
                                    highlightTerms.Add(pm.Term);
                                    AccumulatePostings(
                                        prefPostings,
                                        pm.Term,
                                        penalty: 0.82,
                                        view.Documents,
                                        totalDocs,
                                        avgTitle,
                                        avgHeading,
                                        avgBody,
                                        requiredDocs,
                                        excludedDocs,
                                        parsed.Extensions,
                                        optionExtensions,
                                        parsed.PathFilters,
                                        scores,
                                        matchedPerDoc);
                                }
                            }
                        }

                        // 3. Substring vocabulary match
                        if (queryTerm.Length >= 3 && !Stopwords.Contains(queryTerm))
                        {
                            var substringTerms = FindTopSubstringTerms(view.Postings, view.TermGlobalFreq, queryTerm, maxMatches: 8);
                            foreach (var subTerm in substringTerms)
                            {
                                if (view.Postings.TryGetValue(subTerm, out var subPostings))
                                {
                                    termMatched = true;
                                    highlightTerms.Add(subTerm);
                                    AccumulatePostings(
                                        subPostings,
                                        subTerm,
                                        penalty: 0.68,
                                        view.Documents,
                                        totalDocs,
                                        avgTitle,
                                        avgHeading,
                                        avgBody,
                                        requiredDocs,
                                        excludedDocs,
                                        parsed.Extensions,
                                        optionExtensions,
                                        parsed.PathFilters,
                                        scores,
                                        matchedPerDoc);
                                }
                            }
                        }

                        RecordIncreasedScoreConcepts(scoresBefore, scores, docConceptMatches, queryTerm);

                        if (!termMatched)
                        {
                            unmatchedTerms.Add(queryTerm);
                        }
                    }

                    // 4. Automatic Fuzzy fallback when terms miss directly
                    foreach (var unmatched in unmatchedTerms)
                    {
                        if (unmatched.Length < 3 || Stopwords.Contains(unmatched))
                        {
                            continue;
                        }

                        var fuzzyMatches = view.FuzzyMatcher.FindMatches(unmatched, opts.MaxFuzzyExpansions);
                        if (fuzzyMatches.Count > 0)
                        {
                            var scoresBefore = SnapshotScores(scores);
                            correctionMap[unmatched] = fuzzyMatches[0].Term;
                            foreach (var fm in fuzzyMatches)
                            {
                                corrections.Add(new FuzzyCorrection(unmatched, fm.Term, fm.Distance));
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
                                        optionExtensions,
                                        parsed.PathFilters,
                                        scores,
                                        matchedPerDoc);
                                }
                            }

                            RecordIncreasedScoreConcepts(scoresBefore, scores, docConceptMatches, unmatched);
                        }
                    }

                    // Multi-term coordination: documents matching all query concepts rank decisively above partial-concept hits.
                    var totalConcepts = uniqueLooseTerms.Count;
                    if (totalConcepts >= 2 && scores.Count > 1)
                    {
                        var docIds = new List<int>(scores.Keys);
                        foreach (var dId in docIds)
                        {
                            var matchedCount = docConceptMatches.TryGetValue(dId, out var set)
                                ? Math.Min(set.Count, totalConcepts)
                                : 1;
                            if (matchedCount >= totalConcepts)
                            {
                                scores[dId] += 4.0 * totalConcepts;
                            }
                            else
                            {
                                var ratio = (double)matchedCount / totalConcepts;
                                scores[dId] *= 0.2 * ratio;
                            }
                        }
                    }
                }
                else if (opts.Prefix)
                {
                    foreach (var queryTerm in uniqueLooseTerms)
                    {
                        if (scoredPhraseTerms.Contains(queryTerm))
                        {
                            continue;
                        }

                        var suggestions = view.Trie.Suggest(queryTerm, 8);
                        if (suggestions.Count > 0)
                        {
                            if (!suggestions[0].Term.Equals(queryTerm, StringComparison.Ordinal))
                            {
                                correctionMap[queryTerm] = suggestions[0].Term;
                            }

                            var addedCorrections = 0;
                            foreach (var sug in suggestions)
                            {
                                var isExact = sug.Term.Equals(queryTerm, StringComparison.Ordinal);
                                if (!isExact && addedCorrections < 3)
                                {
                                    corrections.Add(new FuzzyCorrection(queryTerm, sug.Term, 0));
                                    addedCorrections++;
                                }

                                if (view.Postings.TryGetValue(sug.Term, out var prefPostings))
                                {
                                    highlightTerms.Add(sug.Term);
                                    AccumulatePostings(
                                        prefPostings,
                                        sug.Term,
                                        penalty: isExact ? 1.0 : 0.9,
                                        view.Documents,
                                        totalDocs,
                                        avgTitle,
                                        avgHeading,
                                        avgBody,
                                        requiredDocs,
                                        excludedDocs,
                                        parsed.Extensions,
                                        optionExtensions,
                                        parsed.PathFilters,
                                        scores,
                                        matchedPerDoc);
                                }
                            }
                        }
                    }
                }
                else
                {
                    // Score loose terms outside quotes (exact match or explicit fuzzy expansion).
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
                                optionExtensions,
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
                                            optionExtensions,
                                            parsed.PathFilters,
                                            scores,
                                            matchedPerDoc);
                                    }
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
        IReadOnlyList<string> optionExtensions,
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

            if (!MatchesFilters(doc, extensions, optionExtensions, pathFilters))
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

    private static List<string> ExtractStandardLooseTerms(IReadOnlyList<string> rawTerms, TextAnalyzer analyzer)
    {
        if (rawTerms.Count == 0)
        {
            return [];
        }

        var tokens = analyzer.Analyze(string.Join(' ', rawTerms));
        var unique = new List<string>(tokens.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in tokens)
        {
            if (seen.Add(token.Term))
            {
                unique.Add(token.Term);
            }
        }

        return unique;
    }

    private static List<string> ExtractSmartTerms(IReadOnlyList<string> rawTerms, string fullQuery, TextAnalyzer analyzer)
    {
        if (rawTerms.Count == 0)
        {
            return [];
        }

        var rawAnalyzer = analyzer.Options.RemoveStopwords
            ? new TextAnalyzer(analyzer.Options with { RemoveStopwords = false })
            : analyzer;

        var allTokens = rawAnalyzer.Analyze(string.Join(' ', rawTerms));
        if (allTokens.Count == 0)
        {
            return [];
        }

        var nonStop = new List<string>(allTokens.Count);
        var seenNonStop = new HashSet<string>(StringComparer.Ordinal);
        var allUnique = new List<string>(allTokens.Count);
        var seenAll = new HashSet<string>(StringComparer.Ordinal);

        foreach (var token in allTokens)
        {
            if (seenAll.Add(token.Term))
            {
                allUnique.Add(token.Term);
            }

            if (!Stopwords.Contains(token.Term) && seenNonStop.Add(token.Term))
            {
                nonStop.Add(token.Term);
            }
        }

        if (nonStop.Count == 0)
        {
            // Every token is a stopword (e.g. user is mid-word typing "ser", "para", "com", "for"): keep them for prefix/filename matching.
            return allUnique;
        }

        // Also preserve a trailing >=3-char stopword if the user is actively typing the last word (no trailing whitespace).
        if (fullQuery.Length > 0 && !char.IsWhiteSpace(fullQuery[^1]))
        {
            var lastToken = allTokens[^1].Term;
            if (lastToken.Length >= 3 && Stopwords.Contains(lastToken) && seenNonStop.Add(lastToken))
            {
                nonStop.Add(lastToken);
            }
        }

        return nonStop;
    }

    private static Dictionary<int, double> SnapshotScores(Dictionary<int, double> scores) =>
        scores.Count == 0 ? new Dictionary<int, double>() : new Dictionary<int, double>(scores);

    private static void RecordConceptMatch(Dictionary<int, HashSet<string>> map, int docId, string concept)
    {
        if (!map.TryGetValue(docId, out var set))
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            map[docId] = set;
        }

        set.Add(concept);
    }

    private static void RecordIncreasedScoreConcepts(
        Dictionary<int, double> before,
        Dictionary<int, double> after,
        Dictionary<int, HashSet<string>> conceptMap,
        string concept)
    {
        foreach (var (docId, newScore) in after)
        {
            if (!before.TryGetValue(docId, out var oldScore) || newScore > oldScore)
            {
                RecordConceptMatch(conceptMap, docId, concept);
            }
        }
    }

    private static (HashSet<string> MatchedTerms, Dictionary<string, HashSet<int>> MatchedDocsByTerm) ScoreSmartFilenameAndPath(
        IReadOnlyList<string> rawTerms,
        string fullQuery,
        Dictionary<int, DocumentRecord> documents,
        HashSet<int>? requiredDocs,
        HashSet<int>? excludedDocs,
        IReadOnlyList<string> queryExtensions,
        IReadOnlyList<string> optionExtensions,
        IReadOnlyList<string> pathFilters,
        Dictionary<int, double> scores,
        Dictionary<int, HashSet<string>> matchedPerDoc,
        HashSet<string> highlightTerms)
    {
        var matchedQueryTerms = new HashSet<string>(StringComparer.Ordinal);
        var matchedDocsByTerm = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        if (rawTerms.Count == 0)
        {
            return (matchedQueryTerms, matchedDocsByTerm);
        }

        var foldedSegments = new List<string>(rawTerms.Count);
        var nonStopSegments = new List<string>(rawTerms.Count);

        for (var i = 0; i < rawTerms.Count; i++)
        {
            var seg = TextAnalyzer.FoldDiacriticsAndLower(rawTerms[i].AsSpan().Trim().Trim("/\\"));
            if (seg.Length < 2)
            {
                continue;
            }

            foldedSegments.Add(seg);
            if (!Stopwords.Contains(seg))
            {
                nonStopSegments.Add(seg);
            }
            else if (i == rawTerms.Count - 1 && seg.Length >= 3 && fullQuery.Length > 0 && !char.IsWhiteSpace(fullQuery[^1]))
            {
                nonStopSegments.Add(seg);
            }
        }

        var activeSegments = nonStopSegments.Count > 0 ? nonStopSegments : foldedSegments;
        if (activeSegments.Count == 0)
        {
            return (matchedQueryTerms, matchedDocsByTerm);
        }

        var segmentScale = 1.0 / activeSegments.Count;

        foreach (var doc in documents.Values)
        {
            if (requiredDocs is not null && !requiredDocs.Contains(doc.DocId))
            {
                continue;
            }

            if (excludedDocs is not null && excludedDocs.Contains(doc.DocId))
            {
                continue;
            }

            if (!MatchesFilters(doc, queryExtensions, optionExtensions, pathFilters))
            {
                continue;
            }

            var cleanRel = InvertedIndex.StripMultiRootPrefix(doc.RelativePath).Replace('\\', '/');
            var foldedPath = TextAnalyzer.FoldDiacriticsAndLower(cleanRel);
            var slashIdx = foldedPath.LastIndexOf('/');
            var fileName = slashIdx >= 0 ? foldedPath[(slashIdx + 1)..] : foldedPath;
            var dotIdx = fileName.LastIndexOf('.');
            var fileStem = dotIdx > 0 ? fileName[..dotIdx] : fileName;
            var foldedTitle = TextAnalyzer.FoldDiacriticsAndLower(doc.Title);

            foreach (var seg in activeSegments)
            {
                var boost = 0.0;
                if (fileName.Equals(seg, StringComparison.Ordinal) ||
                    fileStem.Equals(seg, StringComparison.Ordinal) ||
                    foldedPath.Equals(seg, StringComparison.Ordinal))
                {
                    boost = 18.0;
                }
                else if (fileName.StartsWith(seg, StringComparison.Ordinal) ||
                         fileStem.StartsWith(seg, StringComparison.Ordinal))
                {
                    boost = 12.0;
                }
                else if ((seg.Contains('/', StringComparison.Ordinal) && foldedPath.Contains(seg, StringComparison.Ordinal)) ||
                         (seg.Contains('.', StringComparison.Ordinal) && fileName.Contains(seg, StringComparison.Ordinal)))
                {
                    boost = 11.0;
                }
                else if (seg.Length >= 3 && fileName.Contains(seg, StringComparison.Ordinal))
                {
                    boost = 8.5;
                }
                else if (seg.Length >= 3 &&
                         (foldedPath.Contains(seg, StringComparison.Ordinal) || foldedTitle.Contains(seg, StringComparison.Ordinal)))
                {
                    boost = 5.5;
                }

                if (boost <= 0.0)
                {
                    continue;
                }

                var scaledBoost = boost * segmentScale;
                scores[doc.DocId] = scores.TryGetValue(doc.DocId, out var cur) ? cur + scaledBoost : scaledBoost;
                if (!matchedPerDoc.TryGetValue(doc.DocId, out var docMatched))
                {
                    docMatched = new HashSet<string>(StringComparer.Ordinal);
                    matchedPerDoc[doc.DocId] = docMatched;
                }

                var labelTerm = fileStem.Length > 0 ? fileStem : seg;
                docMatched.Add(labelTerm);
                highlightTerms.Add(labelTerm);
                matchedQueryTerms.Add(seg);
                RecordConceptMatch(matchedDocsByTerm, seg, doc.DocId);
                foreach (var part in seg.Split(['/', '.', '-', '_'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part.Length >= 1)
                    {
                        matchedQueryTerms.Add(part);
                        highlightTerms.Add(part);
                        RecordConceptMatch(matchedDocsByTerm, part, doc.DocId);
                    }
                }
            }
        }

        return (matchedQueryTerms, matchedDocsByTerm);
    }

    private static void RecordConceptMatch(Dictionary<string, HashSet<int>> map, string term, int docId)
    {
        if (!map.TryGetValue(term, out var set))
        {
            set = new HashSet<int>();
            map[term] = set;
        }

        set.Add(docId);
    }

    private static List<string> FindTopSubstringTerms(
        Dictionary<string, List<PostingEntry>> postings,
        Dictionary<string, int> globalFreq,
        string substring,
        int maxMatches)
    {
        var candidates = new List<(string Term, int Freq)>();
        foreach (var term in postings.Keys)
        {
            if (term.Length <= substring.Length || term.StartsWith(substring, StringComparison.Ordinal))
            {
                continue;
            }

            if (term.Contains(substring, StringComparison.Ordinal))
            {
                var freq = globalFreq.TryGetValue(term, out var gf) ? gf : 1;
                candidates.Add((term, freq));
            }
        }

        if (candidates.Count == 0)
        {
            return [];
        }

        candidates.Sort(static (a, b) =>
        {
            var cmp = b.Freq.CompareTo(a.Freq);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Term, b.Term);
        });

        var take = Math.Min(maxMatches, candidates.Count);
        var result = new List<string>(take);
        for (var i = 0; i < take; i++)
        {
            result.Add(candidates[i].Term);
        }

        return result;
    }

    private static List<string> NormalizeOptionExtensions(IReadOnlyList<string>? rawExtensions)
    {
        if (rawExtensions is null || rawExtensions.Count == 0)
        {
            return [];
        }

        var list = new List<string>(rawExtensions.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawExtensions)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var normalized = part.StartsWith('.') ? part.ToLowerInvariant() : "." + part.ToLowerInvariant();
                if (normalized.Length > 1 && seen.Add(normalized))
                {
                    list.Add(normalized);
                }
            }
        }

        return list;
    }

    private static bool MatchesFilters(
        DocumentRecord doc,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string> optionExtensions,
        IReadOnlyList<string> pathFilters)
    {
        if (extensions.Count > 0 || optionExtensions.Count > 0)
        {
            var docExt = Path.GetExtension(doc.RelativePath);
            if (extensions.Count > 0 && !ContainsExtension(extensions, docExt))
            {
                return false;
            }

            if (optionExtensions.Count > 0 && !ContainsExtension(optionExtensions, docExt))
            {
                return false;
            }
        }

        if (pathFilters.Count > 0)
        {
            var foldedPath = TextAnalyzer.FoldDiacriticsAndLower(InvertedIndex.StripMultiRootPrefix(doc.RelativePath));
            for (var i = 0; i < pathFilters.Count; i++)
            {
                var foldedFilter = TextAnalyzer.FoldDiacriticsAndLower(pathFilters[i]);
                if (foldedFilter.Length > 0 && !foldedPath.Contains(foldedFilter, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool ContainsExtension(IReadOnlyList<string> allowed, string docExt)
    {
        for (var i = 0; i < allowed.Count; i++)
        {
            if (docExt.Equals(allowed[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
