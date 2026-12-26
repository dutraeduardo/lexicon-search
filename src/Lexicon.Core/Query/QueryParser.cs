using System.Text;

namespace Lexicon.Core.Query;

/// <summary>
/// Structured representation of a parsed user query supporting loose terms,
/// exact phrases (<c>"..."</c>), negated terms (<c>-term</c>), and inline
/// <c>ext:</c> / <c>path:</c> filters.
/// </summary>
/// <param name="Terms">Loose positive query terms outside double quotes.</param>
/// <param name="Phrases">Exact phrase strings extracted from double-quoted segments.</param>
/// <param name="ExcludedTerms">Terms prefixed with <c>-</c> that must not appear in matching documents.</param>
/// <param name="Extensions">Normalized lowercase file extensions with leading dot (e.g. <c>.md</c>, <c>.cs</c>).</param>
/// <param name="PathFilters">Normalized forward-slash relative path substrings (case-insensitive match).</param>
public sealed record ParsedQuery(
    IReadOnlyList<string> Terms,
    IReadOnlyList<string> Phrases,
    IReadOnlyList<string> ExcludedTerms,
    IReadOnlyList<string> Extensions,
    IReadOnlyList<string> PathFilters)
{
    /// <summary>
    /// Gets an empty parsed query instance.
    /// </summary>
    public static ParsedQuery Empty { get; } = new([], [], [], [], []);

    /// <summary>
    /// Gets a value indicating whether the query contains any positive terms or exact phrases.
    /// </summary>
    public bool HasPositiveClauses => Terms.Count > 0 || Phrases.Count > 0;

    /// <summary>
    /// Gets a value indicating whether the query contains any <c>ext:</c>, <c>path:</c>, or exclusion filters.
    /// </summary>
    public bool HasFilters => Extensions.Count > 0 || PathFilters.Count > 0 || ExcludedTerms.Count > 0;

    /// <summary>
    /// Gets a value indicating whether the parsed query contains nothing to evaluate.
    /// </summary>
    public bool IsEmpty => !HasPositiveClauses && !HasFilters;
}

/// <summary>
/// Parses GitHub/Obsidian-style search queries into structured clauses:
/// exact phrases (<c>"inverted index"</c>), extension filters (<c>ext:md</c>),
/// relative path filters (<c>path:docs</c>), and exclusions (<c>-legacy</c>).
/// </summary>
public static class QueryParser
{
    /// <summary>
    /// Parses a raw query string into structured terms, exact phrases, exclusions, and filters.
    /// Unclosed double quotes are handled gracefully by consuming through the end of the input.
    /// </summary>
    /// <param name="rawQuery">Raw user query string.</param>
    /// <returns>Structured <see cref="ParsedQuery"/> instance.</returns>
    public static ParsedQuery Parse(string? rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return ParsedQuery.Empty;
        }

        var terms = new List<string>();
        var phrases = new List<string>();
        var excluded = new List<string>();
        var extensions = new List<string>();
        var pathFilters = new List<string>();

        var seenPhrase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenExcluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPath = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var i = 0;
        var len = rawQuery.Length;

        while (i < len)
        {
            // Skip leading whitespace and ASCII control characters.
            while (i < len && (char.IsWhiteSpace(rawQuery[i]) || char.IsControl(rawQuery[i])))
            {
                i++;
            }

            if (i >= len)
            {
                break;
            }

            // Exact phrase starting with a double quote.
            if (rawQuery[i] == '"')
            {
                var phrase = ReadQuoted(rawQuery, ref i);
                if (!string.IsNullOrWhiteSpace(phrase) && seenPhrase.Add(phrase))
                {
                    phrases.Add(phrase);
                }

                continue;
            }

            // Negated clause starting with '-' (e.g. -legacy or -"old api").
            if (rawQuery[i] == '-' && i + 1 < len && !char.IsWhiteSpace(rawQuery[i + 1]) && !char.IsControl(rawQuery[i + 1]))
            {
                i++;
                if (rawQuery[i] == '"')
                {
                    var negPhrase = ReadQuoted(rawQuery, ref i);
                    if (!string.IsNullOrWhiteSpace(negPhrase) && seenExcluded.Add(negPhrase))
                    {
                        excluded.Add(negPhrase);
                    }
                }
                else
                {
                    var negToken = ReadToken(rawQuery, ref i);
                    if (!string.IsNullOrWhiteSpace(negToken) && seenExcluded.Add(negToken))
                    {
                        excluded.Add(negToken);
                    }
                }

                continue;
            }

            var token = ReadToken(rawQuery, ref i);
            if (string.IsNullOrWhiteSpace(token))
            {
                continue;
            }

            if (TryParseFilter(token, "ext:", out var extValue))
            {
                foreach (var part in extValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var normalized = NormalizeExtension(part);
                    if (normalized is not null && seenExt.Add(normalized))
                    {
                        extensions.Add(normalized);
                    }
                }

                continue;
            }

            if (TryParseFilter(token, "path:", out var pathValue))
            {
                var normalized = pathValue.Replace('\\', '/').Trim('/');
                if (normalized.Length > 0 && seenPath.Add(normalized))
                {
                    pathFilters.Add(normalized);
                }

                continue;
            }

            terms.Add(token);
        }

        return new ParsedQuery(terms, phrases, excluded, extensions, pathFilters);
    }

    private static string ReadQuoted(string input, ref int index)
    {
        // Consume opening quote.
        index++;
        var sb = new StringBuilder();
        while (index < input.Length)
        {
            var ch = input[index++];
            if (ch == '"')
            {
                break;
            }

            if (ch == '\\' && index < input.Length && (input[index] == '"' || input[index] == '\\'))
            {
                sb.Append(input[index++]);
                continue;
            }

            if (!char.IsControl(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Trim();
    }

    private static string ReadToken(string input, ref int index)
    {
        var start = index;
        while (index < input.Length && !char.IsWhiteSpace(input[index]) && !char.IsControl(input[index]) && input[index] != '"')
        {
            index++;
        }

        return input[start..index].Trim();
    }

    private static bool TryParseFilter(string token, string prefix, out string value)
    {
        if (token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = token[prefix.Length..].Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static string? NormalizeExtension(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var withDot = trimmed.StartsWith('.') ? trimmed : "." + trimmed;
        return withDot.Length > 1 ? withDot.ToLowerInvariant() : null;
    }
}
