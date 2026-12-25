namespace Lexicon.Core.Autocomplete;

/// <summary>
/// Represents a single prefix autocomplete suggestion with its global term frequency.
/// </summary>
/// <param name="Term">Indexed normalized term.</param>
/// <param name="Frequency">Total occurrence count across indexed documents.</param>
public readonly record struct TrieEntry(string Term, int Frequency);

/// <summary>
/// Prefix trie storing global term frequencies for fast autocomplete lookups.
/// Maintains bounded per-node top-K caches (up to 16 entries) so <see cref="Suggest"/> runs in
/// <c>O(L + k)</c> time without traversing large subtrees.
/// </summary>
public sealed class PrefixTrie
{
    private const int MaxCachedSuggestions = 16;

    private readonly TrieNode _root = new();
    private int _termCount;

    /// <summary>
    /// Gets the number of unique terms currently stored in the trie.
    /// </summary>
    public int TermCount => _termCount;

    /// <summary>
    /// Inserts a term or increments its global frequency in the trie.
    /// </summary>
    /// <param name="term">Normalized non-empty term.</param>
    /// <param name="frequencyDelta">Positive occurrence count to add.</param>
    public void Add(string term, int frequencyDelta = 1)
    {
        if (string.IsNullOrEmpty(term) || frequencyDelta <= 0)
        {
            return;
        }

        var path = new TrieNode[term.Length + 1];
        var current = _root;
        path[0] = current;

        for (var i = 0; i < term.Length; i++)
        {
            var ch = term[i];
            if (!current.Children.TryGetValue(ch, out var next))
            {
                next = new TrieNode();
                current.Children[ch] = next;
            }

            current = next;
            path[i + 1] = current;
        }

        if (current.Term is null)
        {
            current.Term = term;
            _termCount++;
        }

        current.Frequency += frequencyDelta;
        var entry = new TrieEntry(term, current.Frequency);

        // Update bounded top-K caches along the ancestor path.
        for (var i = 0; i < path.Length; i++)
        {
            UpdateTopCache(path[i], entry);
        }
    }

    /// <summary>
    /// Decrements a term's frequency and prunes dead branches when its frequency reaches zero.
    /// </summary>
    /// <param name="term">Normalized term to decrement.</param>
    /// <param name="frequencyDelta">Positive occurrence count to subtract.</param>
    public void Remove(string term, int frequencyDelta)
    {
        if (string.IsNullOrEmpty(term) || frequencyDelta <= 0)
        {
            return;
        }

        var path = new TrieNode[term.Length + 1];
        var chars = term.ToCharArray();
        var current = _root;
        path[0] = current;

        for (var i = 0; i < term.Length; i++)
        {
            if (!current.Children.TryGetValue(chars[i], out var next))
            {
                return;
            }

            current = next;
            path[i + 1] = current;
        }

        if (current.Term is null)
        {
            return;
        }

        current.Frequency -= frequencyDelta;
        if (current.Frequency <= 0)
        {
            current.Frequency = 0;
            current.Term = null;
            _termCount--;

            for (var i = path.Length - 1; i >= 1; i--)
            {
                var node = path[i];
                if (node.Term is null && node.Children.Count == 0)
                {
                    path[i - 1].Children.Remove(chars[i - 1]);
                }
                else
                {
                    break;
                }
            }
        }

        // Invalidate caches along the path when the affected term was cached there.
        for (var i = 0; i < path.Length; i++)
        {
            var node = path[i];
            if (node.TopCache is null)
            {
                continue;
            }

            for (var j = 0; j < node.TopCache.Count; j++)
            {
                if (string.Equals(node.TopCache[j].Term, term, StringComparison.Ordinal))
                {
                    node.TopCache = null;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Clears all stored terms and caches.
    /// </summary>
    public void Clear()
    {
        _root.Children.Clear();
        _root.TopCache = null;
        _root.Term = null;
        _root.Frequency = 0;
        _termCount = 0;
    }

    /// <summary>
    /// Returns up to <paramref name="limit"/> terms matching <paramref name="prefix"/>,
    /// ordered by descending global frequency and then ordinal alphabetical order.
    /// </summary>
    /// <param name="prefix">Normalized prefix string.</param>
    /// <param name="limit">Maximum number of suggestions to return.</param>
    /// <returns>Ordered list of top matching suggestions.</returns>
    public IReadOnlyList<TrieEntry> Suggest(string? prefix, int limit = 8)
    {
        if (limit <= 0 || _termCount == 0)
        {
            return [];
        }

        var current = _root;
        if (!string.IsNullOrEmpty(prefix))
        {
            for (var i = 0; i < prefix.Length; i++)
            {
                if (!current.Children.TryGetValue(prefix[i], out var next))
                {
                    return [];
                }

                current = next;
            }
        }

        if (limit <= MaxCachedSuggestions)
        {
            var cache = current.TopCache;
            if (cache is not null)
            {
                var take = Math.Min(limit, cache.Count);
                var result = new TrieEntry[take];
                for (var i = 0; i < take; i++)
                {
                    result[i] = cache[i];
                }

                return result;
            }

            var rebuilt = CollectSorted(current, MaxCachedSuggestions);
            current.TopCache = rebuilt;
            var count = Math.Min(limit, rebuilt.Count);
            var slice = new TrieEntry[count];
            for (var i = 0; i < count; i++)
            {
                slice[i] = rebuilt[i];
            }

            return slice;
        }

        return CollectSorted(current, limit);
    }

    private static void UpdateTopCache(TrieNode node, TrieEntry entry)
    {
        var cache = node.TopCache;
        if (cache is null)
        {
            // Leave null if it was invalidated by a removal; it will lazily rebuild on next read.
            return;
        }

        var existingIdx = -1;
        for (var i = 0; i < cache.Count; i++)
        {
            if (string.Equals(cache[i].Term, entry.Term, StringComparison.Ordinal))
            {
                existingIdx = i;
                break;
            }
        }

        if (existingIdx >= 0)
        {
            cache.RemoveAt(existingIdx);
        }
        else if (cache.Count == MaxCachedSuggestions && CompareEntries(entry, cache[^1]) >= 0)
        {
            return;
        }

        var insertIdx = 0;
        while (insertIdx < cache.Count && CompareEntries(cache[insertIdx], entry) < 0)
        {
            insertIdx++;
        }

        if (insertIdx < MaxCachedSuggestions)
        {
            cache.Insert(insertIdx, entry);
            if (cache.Count > MaxCachedSuggestions)
            {
                cache.RemoveAt(MaxCachedSuggestions);
            }
        }
    }

    private static List<TrieEntry> CollectSorted(TrieNode startNode, int limit)
    {
        var matches = new List<TrieEntry>();
        var stack = new Stack<TrieNode>();
        stack.Push(startNode);

        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.Term is not null && node.Frequency > 0)
            {
                matches.Add(new TrieEntry(node.Term, node.Frequency));
            }

            foreach (var child in node.Children.Values)
            {
                stack.Push(child);
            }
        }

        matches.Sort(CompareEntries);
        if (matches.Count > limit)
        {
            matches.RemoveRange(limit, matches.Count - limit);
        }

        return matches;
    }

    private static int CompareEntries(TrieEntry a, TrieEntry b)
    {
        var freqCmp = b.Frequency.CompareTo(a.Frequency);
        return freqCmp != 0 ? freqCmp : string.CompareOrdinal(a.Term, b.Term);
    }

    private sealed class TrieNode
    {
        public Dictionary<char, TrieNode> Children { get; } = new();
        public string? Term { get; set; }
        public int Frequency { get; set; }
        public List<TrieEntry>? TopCache { get; set; } = new(MaxCachedSuggestions);
    }
}
