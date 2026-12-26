namespace Lexicon.Core.Search;

/// <summary>
/// Options controlling query execution and snippet formatting.
/// </summary>
public sealed record SearchOptions
{
    /// <summary>
    /// Gets the default search options.
    /// </summary>
    public static SearchOptions Default { get; } = new();

    /// <summary>
    /// Gets the maximum number of ranked documents returned.
    /// </summary>
    public int Limit { get; init; } = 10;

    /// <summary>
    /// Gets a value indicating whether Smart Search mode is enabled (combining high-priority filename/path
    /// matching, partial prefix and substring matching, PT-BR diacritic folding, and automatic fuzzy fallback).
    /// </summary>
    public bool Smart { get; init; } = false;

    /// <summary>
    /// Gets a value indicating whether missing query terms trigger Damerau-Levenshtein fuzzy expansion.
    /// </summary>
    public bool Fuzzy { get; init; } = false;

    /// <summary>
    /// Gets a value indicating whether query terms expand via the in-memory prefix Trie.
    /// </summary>
    public bool Prefix { get; init; } = false;

    /// <summary>
    /// Gets an optional explicit list of allowed file extensions (e.g. <c>[".cs", ".rs"]</c>) applied with OR semantics.
    /// </summary>
    public IReadOnlyList<string>? Extensions { get; init; }

    /// <summary>
    /// Gets the maximum number of fuzzy term expansions per missing query term.
    /// </summary>
    public int MaxFuzzyExpansions { get; init; } = 3;

    /// <summary>
    /// Gets the target character length for generated context snippets.
    /// </summary>
    public int SnippetLength { get; init; } = 180;

    /// <summary>
    /// Gets the opening marker inserted around highlighted snippet terms.
    /// </summary>
    public string HighlightOpen { get; init; } = "**";

    /// <summary>
    /// Gets the closing marker inserted around highlighted snippet terms.
    /// </summary>
    public string HighlightClose { get; init; } = "**";

    /// <summary>
    /// Gets the BM25F relevance multiplier applied to multi-term exact phrase matches.
    /// Values greater than <c>1.0</c> boost documents where phrase terms appear adjacently in order.
    /// </summary>
    public double PhraseBoost { get; init; } = 1.6;
}

/// <summary>
/// Describes a fuzzy correction applied to a query term with no exact match.
/// </summary>
/// <param name="Original">Normalized query term entered by the user.</param>
/// <param name="Corrected">Matched vocabulary term expanded into the query.</param>
/// <param name="Distance">Damerau-Levenshtein edit distance between the terms.</param>
public sealed record FuzzyCorrection(string Original, string Corrected, int Distance);

/// <summary>
/// A single ranked document hit returned by <see cref="SearchEngine.Search"/>.
/// </summary>
/// <param name="Path">Normalized relative file path.</param>
/// <param name="Title">Document title or filename.</param>
/// <param name="Score">Computed BM25F relevance score.</param>
/// <param name="Snippet">Highlighted context snippet.</param>
/// <param name="MatchedTerms">Unique indexed terms that contributed to this hit.</param>
public sealed record SearchHit(
    string Path,
    string Title,
    double Score,
    string Snippet,
    IReadOnlyList<string> MatchedTerms);

/// <summary>
/// Complete result payload for a full-text search query.
/// </summary>
/// <param name="Query">Original query string.</param>
/// <param name="TotalHits">Total matching documents before truncation by <see cref="SearchOptions.Limit"/>.</param>
/// <param name="Hits">Top ranked hits.</param>
/// <param name="Corrections">Fuzzy spelling corrections applied, if any.</param>
/// <param name="DidYouMean">Optional suggested query string when corrections were applied.</param>
/// <param name="LatencyMs">Query execution latency in milliseconds.</param>
public sealed record SearchResult(
    string Query,
    int TotalHits,
    IReadOnlyList<SearchHit> Hits,
    IReadOnlyList<FuzzyCorrection> Corrections,
    string? DidYouMean,
    double LatencyMs);

/// <summary>
/// A single prefix autocomplete suggestion.
/// </summary>
/// <param name="Term">Suggested vocabulary term.</param>
/// <param name="Frequency">Global term frequency across the corpus.</param>
public sealed record SuggestionItem(string Term, int Frequency);

/// <summary>
/// Result payload for a Trie prefix autocomplete query.
/// </summary>
/// <param name="Prefix">Original prefix input.</param>
/// <param name="Suggestions">Top ordered term suggestions.</param>
/// <param name="LatencyMs">Lookup latency in milliseconds.</param>
public sealed record SuggestResult(
    string Prefix,
    IReadOnlyList<SuggestionItem> Suggestions,
    double LatencyMs);
