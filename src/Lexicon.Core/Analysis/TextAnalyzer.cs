using System.Globalization;
using System.Text;

namespace Lexicon.Core.Analysis;

/// <summary>
/// Represents a single normalized token emitted by <see cref="TextAnalyzer"/> along with its position
/// and original character span inside the source text.
/// </summary>
/// <param name="Term">Normalized token string used for indexing and querying.</param>
/// <param name="Position">Zero-based logical token position within the analyzed field.</param>
/// <param name="StartOffset">Character offset where the source segment starts.</param>
/// <param name="Length">Length of the source segment in UTF-16 code units.</param>
public readonly record struct Token(string Term, int Position, int StartOffset, int Length);

/// <summary>
/// Unicode-aware text analyzer supporting diacritic folding, code identifier splitting
/// (<c>camelCase</c>, <c>PascalCase</c>, <c>snake_case</c>, <c>kebab-case</c>),
/// optional EN/PT-BR stopword filtering, and optional light stemming.
/// </summary>
public sealed class TextAnalyzer
{
    private readonly AnalyzerOptions _options;

    /// <summary>
    /// Initializes a new <see cref="TextAnalyzer"/> with the specified options.
    /// </summary>
    /// <param name="options">Optional analyzer configuration; defaults to <see cref="AnalyzerOptions.Default"/>.</param>
    public TextAnalyzer(AnalyzerOptions? options = null)
    {
        _options = options ?? AnalyzerOptions.Default;
    }

    /// <summary>
    /// Gets the active analyzer options.
    /// </summary>
    public AnalyzerOptions Options => _options;

    /// <summary>
    /// Analyzes raw text into an ordered sequence of normalized tokens.
    /// </summary>
    /// <param name="text">Input text to tokenize.</param>
    /// <returns>List of normalized tokens with positions and original offsets.</returns>
    public List<Token> Analyze(string? text)
    {
        var tokens = new List<Token>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return tokens;
        }

        var span = text.AsSpan();
        var position = 0;
        var i = 0;

        while (i < span.Length)
        {
            while (i < span.Length && !IsTokenChar(span[i]))
            {
                i++;
            }

            if (i >= span.Length)
            {
                break;
            }

            var wordStart = i;
            while (i < span.Length && IsTokenChar(span[i]))
            {
                i++;
            }

            var wordLen = i - wordStart;
            var wordSpan = span.Slice(wordStart, wordLen);

            // Split on underscore first so snake_case / SCREAMING_SNAKE_CASE yield components + joined form.
            var hasUnderscore = wordSpan.IndexOf('_') >= 0;
            var subRanges = SplitIdentifier(wordSpan);

            if (subRanges.Count > 1)
            {
                var startPosition = position;
                foreach (var (subStart, subLen) in subRanges)
                {
                    var normalized = NormalizeTermCore(wordSpan.Slice(subStart, subLen), applyStemming: _options.EnableStemming);
                    if (ShouldKeep(normalized, filterStopwords: _options.RemoveStopwords))
                    {
                        tokens.Add(new Token(normalized, position, wordStart + subStart, subLen));
                        position++;
                    }
                }

                if (_options.IncludeJoinedIdentifiers)
                {
                    var joined = NormalizeJoinedIdentifier(wordSpan, hasUnderscore);
                    if (joined.Length >= _options.MinTokenLength &&
                        (!_options.RemoveStopwords || !Stopwords.Contains(joined)))
                    {
                        tokens.Add(new Token(joined, startPosition, wordStart, wordLen));
                        if (position == startPosition)
                        {
                            position++;
                        }
                    }
                }
            }
            else if (subRanges.Count == 1)
            {
                var (subStart, subLen) = subRanges[0];
                var normalized = NormalizeTermCore(wordSpan.Slice(subStart, subLen), applyStemming: _options.EnableStemming);
                if (ShouldKeep(normalized, filterStopwords: _options.RemoveStopwords))
                {
                    tokens.Add(new Token(normalized, position, wordStart + subStart, subLen));
                    position++;
                }
            }
        }

        return tokens;
    }

    /// <summary>
    /// Normalizes a single query term or prefix without stopword removal.
    /// </summary>
    /// <param name="rawTerm">Raw term or prefix string.</param>
    /// <param name="applyStemming">Whether to apply light stemming if enabled in options.</param>
    /// <returns>Lowercase, diacritic-folded term.</returns>
    public string NormalizeTerm(string? rawTerm, bool applyStemming = false)
    {
        if (string.IsNullOrWhiteSpace(rawTerm))
        {
            return string.Empty;
        }

        return NormalizeTermCore(rawTerm.AsSpan().Trim(), applyStemming && _options.EnableStemming);
    }

    /// <summary>
    /// Removes diacritics via Unicode FormD decomposition and lowercases using invariant culture.
    /// </summary>
    /// <param name="text">Input text.</param>
    /// <returns>Normalized lowercase, diacritic-free string.</returns>
    public static string FoldDiacriticsAndLower(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return string.Empty;
        }

        var isAsciiLowerOrDigit = true;
        foreach (var ch in text)
        {
            if (ch > 127 || (ch >= 'A' && ch <= 'Z'))
            {
                isAsciiLowerOrDigit = false;
                break;
            }
        }

        if (isAsciiLowerOrDigit)
        {
            return new string(text);
        }

        var decomposed = text.ToString().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }

    private string NormalizeTermCore(ReadOnlySpan<char> slice, bool applyStemming)
    {
        var folded = FoldDiacriticsAndLower(slice);
        if (folded.Length == 0)
        {
            return string.Empty;
        }

        return applyStemming ? LightStemmer.Stem(folded) : folded;
    }

    private static string NormalizeJoinedIdentifier(ReadOnlySpan<char> wordSpan, bool hasUnderscore)
    {
        if (!hasUnderscore)
        {
            return FoldDiacriticsAndLower(wordSpan);
        }

        var sb = new StringBuilder(wordSpan.Length);
        foreach (var ch in wordSpan)
        {
            if (ch != '_')
            {
                sb.Append(ch);
            }
        }

        return FoldDiacriticsAndLower(sb.ToString().AsSpan());
    }

    private bool ShouldKeep(string term, bool filterStopwords)
    {
        if (term.Length < _options.MinTokenLength)
        {
            return false;
        }

        if (filterStopwords && Stopwords.Contains(term))
        {
            return false;
        }

        return true;
    }

    private static bool IsTokenChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

    private static List<(int Start, int Length)> SplitIdentifier(ReadOnlySpan<char> word)
    {
        var parts = new List<(int Start, int Length)>(4);
        var start = 0;

        for (var i = 0; i < word.Length; i++)
        {
            var current = word[i];
            if (current == '_')
            {
                if (i > start)
                {
                    parts.Add((start, i - start));
                }

                start = i + 1;
                continue;
            }

            if (i <= start)
            {
                continue;
            }

            var prev = word[i - 1];
            var isLowerToUpper = char.IsLower(prev) && char.IsUpper(current);
            var isAcronymEnd = char.IsUpper(prev) && char.IsUpper(current) &&
                               i + 1 < word.Length && char.IsLower(word[i + 1]);
            var isLetterDigitBoundary = (char.IsLetter(prev) && char.IsDigit(current)) ||
                                        (char.IsDigit(prev) && char.IsLetter(current));

            if (isLowerToUpper || isAcronymEnd || isLetterDigitBoundary)
            {
                parts.Add((start, i - start));
                start = i;
            }
        }

        if (start < word.Length)
        {
            parts.Add((start, word.Length - start));
        }

        return parts;
    }
}
