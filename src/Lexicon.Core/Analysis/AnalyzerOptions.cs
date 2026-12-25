namespace Lexicon.Core.Analysis;

/// <summary>
/// Configuration options controlling tokenization, normalization, stopword removal, and stemming.
/// </summary>
public sealed record AnalyzerOptions
{
    /// <summary>
    /// Gets the default balanced analyzer configuration.
    /// </summary>
    public static AnalyzerOptions Default { get; } = new();

    /// <summary>
    /// Gets a value indicating whether common English and Portuguese stopwords are excluded.
    /// </summary>
    public bool RemoveStopwords { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether deterministic lightweight suffix stemming is applied.
    /// </summary>
    public bool EnableStemming { get; init; } = false;

    /// <summary>
    /// Gets a value indicating whether compound code identifiers also emit their joined normalized form.
    /// </summary>
    public bool IncludeJoinedIdentifiers { get; init; } = true;

    /// <summary>
    /// Gets the minimum normalized token length retained during analysis.
    /// </summary>
    public int MinTokenLength { get; init; } = 1;
}
