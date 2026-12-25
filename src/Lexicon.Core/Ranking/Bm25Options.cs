namespace Lexicon.Core.Ranking;

/// <summary>
/// Parameters controlling Okapi BM25F scoring, field boosts, and fuzzy expansion penalties.
/// </summary>
public sealed record Bm25Options
{
    /// <summary>
    /// Gets the default BM25F scoring options (<c>k1 = 1.2</c>, <c>b = 0.75</c>).
    /// </summary>
    public static Bm25Options Default { get; } = new();

    /// <summary>
    /// Gets the term-frequency saturation parameter <c>k1</c>.
    /// </summary>
    public double K1 { get; init; } = 1.2;

    /// <summary>
    /// Gets the document-length normalization parameter <c>b</c> in <c>[0, 1]</c>.
    /// </summary>
    public double B { get; init; } = 0.75;

    /// <summary>
    /// Gets the boost factor applied to title and filename matches.
    /// </summary>
    public double TitleWeight { get; init; } = 2.5;

    /// <summary>
    /// Gets the boost factor applied to heading matches.
    /// </summary>
    public double HeadingWeight { get; init; } = 1.5;

    /// <summary>
    /// Gets the boost factor applied to body text matches.
    /// </summary>
    public double BodyWeight { get; init; } = 1.0;

    /// <summary>
    /// Gets the score multiplier for fuzzy matches at edit distance 1.
    /// </summary>
    public double FuzzyDistance1Penalty { get; init; } = 0.72;

    /// <summary>
    /// Gets the score multiplier for fuzzy matches at edit distance 2.
    /// </summary>
    public double FuzzyDistance2Penalty { get; init; } = 0.45;
}
