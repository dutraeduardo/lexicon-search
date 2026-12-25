using System.Buffers;

namespace Lexicon.Core.Fuzzy;

/// <summary>
/// Represents a fuzzy vocabulary match ranked by edit distance and global frequency.
/// </summary>
/// <param name="Term">Matched vocabulary term.</param>
/// <param name="Distance">Damerau-Levenshtein edit distance from the query term.</param>
/// <param name="Frequency">Global term frequency across the corpus.</param>
public readonly record struct FuzzyMatch(string Term, int Distance, int Frequency);

/// <summary>
/// Implements Damerau-Levenshtein (optimal string alignment) fuzzy matching with
/// length-bucket and character-trigram candidate pruning to avoid full vocabulary scans.
/// </summary>
public sealed class LevenshteinMatcher
{
    private readonly Dictionary<string, int> _vocabulary = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _trigramIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<int, HashSet<string>> _lengthBuckets = new();

    /// <summary>
    /// Gets the number of unique terms indexed for fuzzy matching.
    /// </summary>
    public int TermCount => _vocabulary.Count;

    /// <summary>
    /// Adds a term or updates its global frequency in the fuzzy index.
    /// </summary>
    /// <param name="term">Normalized non-empty term.</param>
    /// <param name="frequencyDelta">Positive occurrence count to add.</param>
    public void Add(string term, int frequencyDelta = 1)
    {
        if (string.IsNullOrEmpty(term) || frequencyDelta <= 0)
        {
            return;
        }

        if (_vocabulary.TryGetValue(term, out var existing))
        {
            _vocabulary[term] = existing + frequencyDelta;
            return;
        }

        _vocabulary[term] = frequencyDelta;
        if (!_lengthBuckets.TryGetValue(term.Length, out var bucket))
        {
            bucket = new HashSet<string>(StringComparer.Ordinal);
            _lengthBuckets[term.Length] = bucket;
        }

        bucket.Add(term);

        foreach (var trigram in ExtractTrigrams(term))
        {
            if (!_trigramIndex.TryGetValue(trigram, out var terms))
            {
                terms = new HashSet<string>(StringComparer.Ordinal);
                _trigramIndex[trigram] = terms;
            }

            terms.Add(term);
        }
    }

    /// <summary>
    /// Decrements a term's frequency and removes it from trigram and length indexes if it reaches zero.
    /// </summary>
    /// <param name="term">Normalized term to decrement.</param>
    /// <param name="frequencyDelta">Positive occurrence count to subtract.</param>
    public void Remove(string term, int frequencyDelta)
    {
        if (string.IsNullOrEmpty(term) || frequencyDelta <= 0)
        {
            return;
        }

        if (!_vocabulary.TryGetValue(term, out var existing))
        {
            return;
        }

        var next = existing - frequencyDelta;
        if (next > 0)
        {
            _vocabulary[term] = next;
            return;
        }

        _vocabulary.Remove(term);
        if (_lengthBuckets.TryGetValue(term.Length, out var bucket))
        {
            bucket.Remove(term);
            if (bucket.Count == 0)
            {
                _lengthBuckets.Remove(term.Length);
            }
        }

        foreach (var trigram in ExtractTrigrams(term))
        {
            if (_trigramIndex.TryGetValue(trigram, out var terms))
            {
                terms.Remove(term);
                if (terms.Count == 0)
                {
                    _trigramIndex.Remove(trigram);
                }
            }
        }
    }

    /// <summary>
    /// Clears all terms and auxiliary indexes.
    /// </summary>
    public void Clear()
    {
        _vocabulary.Clear();
        _trigramIndex.Clear();
        _lengthBuckets.Clear();
    }

    /// <summary>
    /// Computes the default maximum edit distance allowed for a term of the given length:
    /// <c>0</c> for lengths &lt;= 2, <c>1</c> for lengths 3..5, and <c>2</c> for lengths &gt;= 6.
    /// </summary>
    /// <param name="length">Length of the query term.</param>
    /// <returns>Recommended maximum edit distance.</returns>
    public static int GetDefaultMaxDistance(int length) => length switch
    {
        <= 2 => 0,
        <= 5 => 1,
        _ => 2
    };

    /// <summary>
    /// Computes the exact Damerau-Levenshtein (optimal string alignment) distance between two strings,
    /// supporting insertion, deletion, substitution, and adjacent character transposition.
    /// </summary>
    /// <param name="source">First string.</param>
    /// <param name="target">Second string.</param>
    /// <param name="maxDistance">Optional early-exit threshold; returns <c>maxDistance + 1</c> when exceeded.</param>
    /// <returns>Edit distance, or a value greater than <paramref name="maxDistance"/> if outside threshold.</returns>
    public static int DamerauLevenshteinDistance(ReadOnlySpan<char> source, ReadOnlySpan<char> target, int maxDistance = int.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDistance);

        if (source.SequenceEqual(target))
        {
            return 0;
        }

        var n = source.Length;
        var m = target.Length;
        if (Math.Abs(n - m) > maxDistance)
        {
            return maxDistance == int.MaxValue ? Math.Abs(n - m) : maxDistance + 1;
        }

        if (n == 0)
        {
            return m;
        }

        if (m == 0)
        {
            return n;
        }

        var rowLen = m + 1;
        var needed = rowLen * 3;
        int[]? rented = null;
        var buffer = needed <= 256
            ? stackalloc int[needed]
            : (rented = ArrayPool<int>.Shared.Rent(needed)).AsSpan(0, needed);

        try
        {
            var prevPrev = buffer.Slice(0, rowLen);
            var prev = buffer.Slice(rowLen, rowLen);
            var curr = buffer.Slice(rowLen * 2, rowLen);

            for (var j = 0; j <= m; j++)
            {
                prev[j] = j;
            }

            for (var i = 1; i <= n; i++)
            {
                curr[0] = i;
                var rowMin = curr[0];
                var sc = source[i - 1];

                for (var j = 1; j <= m; j++)
                {
                    var tc = target[j - 1];
                    var cost = sc == tc ? 0 : 1;

                    var deletion = prev[j] + 1;
                    var insertion = curr[j - 1] + 1;
                    var substitution = prev[j - 1] + cost;
                    var best = Math.Min(Math.Min(deletion, insertion), substitution);

                    if (i > 1 && j > 1 && sc == target[j - 2] && source[i - 2] == tc)
                    {
                        var transposition = prevPrev[j - 2] + 1;
                        if (transposition < best)
                        {
                            best = transposition;
                        }
                    }

                    curr[j] = best;
                    if (best < rowMin)
                    {
                        rowMin = best;
                    }
                }

                if (rowMin > maxDistance)
                {
                    return maxDistance + 1;
                }

                var tmp = prevPrev;
                prevPrev = prev;
                prev = curr;
                curr = tmp;
            }

            return prev[m];
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<int>.Shared.Return(rented);
            }
        }
    }

    /// <summary>
    /// Finds the closest fuzzy vocabulary matches for <paramref name="queryTerm"/> ordered by
    /// ascending edit distance, descending corpus frequency, and ordinal term order.
    /// </summary>
    /// <param name="queryTerm">Normalized query term.</param>
    /// <param name="maxResults">Maximum number of corrections to return.</param>
    /// <param name="maxDistanceOverride">Optional explicit edit distance cap.</param>
    /// <returns>Ordered list of matching vocabulary corrections.</returns>
    public IReadOnlyList<FuzzyMatch> FindMatches(string? queryTerm, int maxResults = 3, int? maxDistanceOverride = null)
    {
        if (string.IsNullOrEmpty(queryTerm) || maxResults <= 0 || _vocabulary.Count == 0)
        {
            return [];
        }

        var maxDist = maxDistanceOverride ?? GetDefaultMaxDistance(queryTerm.Length);
        if (maxDist <= 0)
        {
            return [];
        }

        var candidates = GatherCandidates(queryTerm, maxDist);
        var matches = new List<FuzzyMatch>();
        var querySpan = queryTerm.AsSpan();

        foreach (var candidate in candidates)
        {
            if (string.Equals(candidate, queryTerm, StringComparison.Ordinal))
            {
                continue;
            }

            if (Math.Abs(candidate.Length - queryTerm.Length) > maxDist)
            {
                continue;
            }

            var dist = DamerauLevenshteinDistance(querySpan, candidate.AsSpan(), maxDist);
            if (dist > 0 && dist <= maxDist)
            {
                matches.Add(new FuzzyMatch(candidate, dist, _vocabulary[candidate]));
            }
        }

        matches.Sort(static (a, b) =>
        {
            var distCmp = a.Distance.CompareTo(b.Distance);
            if (distCmp != 0)
            {
                return distCmp;
            }

            var freqCmp = b.Frequency.CompareTo(a.Frequency);
            return freqCmp != 0 ? freqCmp : string.CompareOrdinal(a.Term, b.Term);
        });

        if (matches.Count > maxResults)
        {
            matches.RemoveRange(maxResults, matches.Count - maxResults);
        }

        return matches;
    }

    private HashSet<string> GatherCandidates(string queryTerm, int maxDist)
    {
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        var queryLen = queryTerm.Length;

        // Collect candidates via padded trigrams first for sub-linear pruning.
        foreach (var trigram in ExtractTrigrams(queryTerm))
        {
            if (_trigramIndex.TryGetValue(trigram, out var terms))
            {
                foreach (var term in terms)
                {
                    if (Math.Abs(term.Length - queryLen) <= maxDist)
                    {
                        candidates.Add(term);
                    }
                }
            }
        }

        // For short terms or sparse trigram hits, include length-bucket candidates so recall stays exact.
        if (queryLen <= 5 || candidates.Count == 0)
        {
            var minLen = Math.Max(1, queryLen - maxDist);
            var maxLen = queryLen + maxDist;
            for (var len = minLen; len <= maxLen; len++)
            {
                if (_lengthBuckets.TryGetValue(len, out var bucket))
                {
                    foreach (var term in bucket)
                    {
                        candidates.Add(term);
                    }
                }
            }
        }

        return candidates;
    }

    private static IEnumerable<string> ExtractTrigrams(string term)
    {
        var padded = string.Concat("^", term, "$");
        if (padded.Length < 3)
        {
            yield break;
        }

        for (var i = 0; i <= padded.Length - 3; i++)
        {
            yield return padded.Substring(i, 3);
        }
    }
}
