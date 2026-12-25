namespace Lexicon.Core.Ranking;

/// <summary>
/// Implements Okapi BM25F scoring with per-field length normalization and configurable field boosts
/// (Title/Filename, Headings, Body).
/// </summary>
public sealed class Bm25Scorer
{
    private readonly Bm25Options _options;

    /// <summary>
    /// Initializes a new <see cref="Bm25Scorer"/> with the specified parameters.
    /// </summary>
    /// <param name="options">Optional scoring parameters; defaults to <see cref="Bm25Options.Default"/>.</param>
    public Bm25Scorer(Bm25Options? options = null)
    {
        _options = options ?? Bm25Options.Default;
    }

    /// <summary>
    /// Gets the active scoring options.
    /// </summary>
    public Bm25Options Options => _options;

    /// <summary>
    /// Computes the standard Lucene/Okapi non-negative inverse document frequency:
    /// <c>ln(1 + (N - df + 0.5) / (df + 0.5))</c>.
    /// </summary>
    /// <param name="documentFrequency">Number of documents containing the term.</param>
    /// <param name="totalDocuments">Total number of indexed documents (<c>N</c>).</param>
    /// <returns>Strictly positive IDF value when <paramref name="totalDocuments"/> &gt; 0.</returns>
    public static double ComputeIdf(int documentFrequency, int totalDocuments)
    {
        if (totalDocuments <= 0 || documentFrequency <= 0)
        {
            return 0.0;
        }

        var numerator = totalDocuments - documentFrequency + 0.5;
        var denominator = documentFrequency + 0.5;
        return Math.Log(1.0 + Math.Max(0.0, numerator) / denominator);
    }

    /// <summary>
    /// Computes the BM25F score contribution for a single term in a single document.
    /// </summary>
    /// <param name="documentFrequency">Number of documents containing the term.</param>
    /// <param name="totalDocuments">Total indexed document count.</param>
    /// <param name="titleTf">Term frequency inside the title/filename field.</param>
    /// <param name="headingTf">Term frequency inside headings.</param>
    /// <param name="bodyTf">Term frequency inside the body field.</param>
    /// <param name="titleLength">Token count of the document title/filename field.</param>
    /// <param name="headingLength">Token count of the document headings field.</param>
    /// <param name="bodyLength">Token count of the document body field.</param>
    /// <param name="avgTitleLength">Average title token count across the corpus.</param>
    /// <param name="avgHeadingLength">Average heading token count across the corpus.</param>
    /// <param name="avgBodyLength">Average body token count across the corpus.</param>
    /// <returns>The non-negative BM25F relevance score contribution.</returns>
    public double ScoreTerm(
        int documentFrequency,
        int totalDocuments,
        int titleTf,
        int headingTf,
        int bodyTf,
        int titleLength,
        int headingLength,
        int bodyLength,
        double avgTitleLength,
        double avgHeadingLength,
        double avgBodyLength)
    {
        var weightedTf =
            (_options.TitleWeight * NormalizeFieldTf(titleTf, titleLength, avgTitleLength)) +
            (_options.HeadingWeight * NormalizeFieldTf(headingTf, headingLength, avgHeadingLength)) +
            (_options.BodyWeight * NormalizeFieldTf(bodyTf, bodyLength, avgBodyLength));

        if (weightedTf <= 0.0)
        {
            return 0.0;
        }

        var idf = ComputeIdf(documentFrequency, totalDocuments);
        var k1 = _options.K1;
        return idf * ((weightedTf * (k1 + 1.0)) / (weightedTf + k1));
    }

    /// <summary>
    /// Returns the multiplicative score penalty for a fuzzy match at the given edit distance.
    /// </summary>
    /// <param name="editDistance">Damerau-Levenshtein edit distance (0 for exact matches).</param>
    /// <returns>Penalty factor in <c>(0, 1]</c>.</returns>
    public double GetFuzzyPenalty(int editDistance) => editDistance switch
    {
        <= 0 => 1.0,
        1 => _options.FuzzyDistance1Penalty,
        2 => _options.FuzzyDistance2Penalty,
        _ => Math.Max(0.15, _options.FuzzyDistance2Penalty * Math.Pow(0.6, editDistance - 2))
    };

    private double NormalizeFieldTf(int tf, int fieldLength, double avgFieldLength)
    {
        if (tf <= 0)
        {
            return 0.0;
        }

        if (avgFieldLength <= 0.0)
        {
            return tf;
        }

        var lengthRatio = Math.Max(0.0, fieldLength) / avgFieldLength;
        var norm = 1.0 - _options.B + (_options.B * lengthRatio);
        return tf / Math.Max(0.1, norm);
    }
}
