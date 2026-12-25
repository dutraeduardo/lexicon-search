using System.Text;
using Lexicon.Core.Analysis;

namespace Lexicon.Core.Ranking;

/// <summary>
/// Extracts the highest-density matching context window from document text and highlights matched terms.
/// </summary>
public static class SnippetGenerator
{
    /// <summary>
    /// Builds a concise highlighted snippet centered on the densest cluster of matching query terms.
    /// </summary>
    /// <param name="content">Source document text.</param>
    /// <param name="analyzer">Analyzer used to match normalized token spans.</param>
    /// <param name="queryTerms">Set of normalized query terms to match and highlight.</param>
    /// <param name="maxLength">Approximate target length of the snippet window in characters.</param>
    /// <param name="highlightOpen">Opening highlight marker (e.g. <c>**</c>).</param>
    /// <param name="highlightClose">Closing highlight marker (e.g. <c>**</c>).</param>
    /// <returns>Highlighted snippet text.</returns>
    public static string Build(
        string? content,
        TextAnalyzer analyzer,
        IReadOnlySet<string> queryTerms,
        int maxLength = 180,
        string highlightOpen = "**",
        string highlightClose = "**")
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return string.Empty;
        }

        var normalizedContent = content.ReplaceLineEndings(" ").Trim();
        if (normalizedContent.Length == 0)
        {
            return string.Empty;
        }

        maxLength = Math.Clamp(maxLength, 40, 500);

        var matches = new List<(int Start, int Length, string Term)>();
        if (queryTerms.Count > 0)
        {
            var tokens = analyzer.Analyze(normalizedContent);
            foreach (var token in tokens)
            {
                if (queryTerms.Contains(token.Term))
                {
                    matches.Add((token.StartOffset, token.Length, token.Term));
                }
            }
        }

        if (matches.Count == 0)
        {
            return TrimWindow(normalizedContent, 0, Math.Min(normalizedContent.Length, maxLength));
        }

        // Deduplicate overlapping spans (e.g. joined identifier + sub-token).
        matches.Sort(static (a, b) =>
        {
            var cmp = a.Start.CompareTo(b.Start);
            return cmp != 0 ? cmp : b.Length.CompareTo(a.Length);
        });

        var deduped = new List<(int Start, int Length, string Term)>(matches.Count);
        var lastEnd = -1;
        foreach (var match in matches)
        {
            if (match.Start >= lastEnd)
            {
                if (deduped.Count > 0 && match.Start == lastEnd)
                {
                    // Merge adjacent sub-tokens (e.g. "BM" + "25") so output reads "**BM25**" instead of "**BM****25**".
                    var prev = deduped[^1];
                    deduped[^1] = (prev.Start, prev.Length + match.Length, prev.Term);
                }
                else
                {
                    deduped.Add(match);
                }

                lastEnd = match.Start + match.Length;
            }
        }

        // Sliding window maximizing (distinct matched terms, total hits).
        var bestStart = deduped[0].Start;
        var bestDistinct = 0;
        var bestTotal = 0;
        var distinctCounter = new Dictionary<string, int>(StringComparer.Ordinal);
        var right = 0;

        for (var left = 0; left < deduped.Count; left++)
        {
            while (right < deduped.Count && deduped[right].Start + deduped[right].Length - deduped[left].Start <= maxLength)
            {
                var term = deduped[right].Term;
                distinctCounter[term] = distinctCounter.TryGetValue(term, out var count) ? count + 1 : 1;
                right++;
            }

            var totalInWindow = right - left;
            var distinctInWindow = distinctCounter.Count;
            if (distinctInWindow > bestDistinct || (distinctInWindow == bestDistinct && totalInWindow > bestTotal))
            {
                bestDistinct = distinctInWindow;
                bestTotal = totalInWindow;
                bestStart = deduped[left].Start;
            }

            var leftTerm = deduped[left].Term;
            if (distinctCounter.TryGetValue(leftTerm, out var lc))
            {
                if (lc <= 1)
                {
                    distinctCounter.Remove(leftTerm);
                }
                else
                {
                    distinctCounter[leftTerm] = lc - 1;
                }
            }
        }

        var windowStart = Math.Max(0, bestStart - (maxLength / 5));
        var windowEnd = Math.Min(normalizedContent.Length, windowStart + maxLength);
        if (windowEnd - windowStart < maxLength && windowStart > 0)
        {
            windowStart = Math.Max(0, windowEnd - maxLength);
        }

        // Snap to word boundaries where possible.
        if (windowStart > 0)
        {
            var prevSpace = normalizedContent.LastIndexOf(' ', Math.Min(windowStart + 12, normalizedContent.Length - 1));
            if (prevSpace > 0 && prevSpace < bestStart)
            {
                windowStart = prevSpace + 1;
            }
        }

        if (windowEnd < normalizedContent.Length)
        {
            var nextSpace = normalizedContent.IndexOf(' ', windowEnd);
            if (nextSpace > windowEnd && nextSpace - windowEnd < 20)
            {
                windowEnd = nextSpace;
            }
        }

        var sb = new StringBuilder(maxLength + 32);
        if (windowStart > 0)
        {
            sb.Append('…');
        }

        var cursor = windowStart;
        foreach (var match in deduped)
        {
            var matchEnd = match.Start + match.Length;
            if (matchEnd <= windowStart)
            {
                continue;
            }

            if (match.Start >= windowEnd)
            {
                break;
            }

            var clippedStart = Math.Max(windowStart, match.Start);
            var clippedEnd = Math.Min(windowEnd, matchEnd);

            if (clippedStart > cursor)
            {
                sb.Append(normalizedContent, cursor, clippedStart - cursor);
            }

            sb.Append(highlightOpen);
            sb.Append(normalizedContent, clippedStart, clippedEnd - clippedStart);
            sb.Append(highlightClose);
            cursor = clippedEnd;
        }

        if (cursor < windowEnd)
        {
            sb.Append(normalizedContent, cursor, windowEnd - cursor);
        }

        if (windowEnd < normalizedContent.Length)
        {
            sb.Append('…');
        }

        return sb.ToString();
    }

    private static string TrimWindow(string text, int start, int length)
    {
        if (length >= text.Length)
        {
            return text;
        }

        var end = start + length;
        var lastSpace = text.LastIndexOf(' ', end);
        if (lastSpace > start + (length / 2))
        {
            end = lastSpace;
        }

        return string.Concat(text.AsSpan(start, end - start), "…");
    }
}
