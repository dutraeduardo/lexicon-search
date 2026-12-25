using Lexicon.Core.Ranking;
using Xunit;

namespace Lexicon.Tests;

public sealed class Bm25ScorerTests
{
    private readonly Bm25Scorer _scorer = new();

    [Fact]
    public void ScoreIsStrictlyMonotonicInTermFrequency()
    {
        var s1 = _scorer.ScoreTerm(10, 100, 0, 0, 1, 5, 10, 100, 5, 10, 100);
        var s2 = _scorer.ScoreTerm(10, 100, 0, 0, 2, 5, 10, 100, 5, 10, 100);
        var s5 = _scorer.ScoreTerm(10, 100, 0, 0, 5, 5, 10, 100, 5, 10, 100);

        Assert.True(s1 > 0);
        Assert.True(s2 > s1);
        Assert.True(s5 > s2);
        // Saturation: marginal gain from 1->2 exceeds gain from 4->5.
        var s4 = _scorer.ScoreTerm(10, 100, 0, 0, 4, 5, 10, 100, 5, 10, 100);
        Assert.True((s2 - s1) > (s5 - s4));
    }

    [Fact]
    public void RareTermHasHigherIdfThanCommonTerm()
    {
        var rareIdf = Bm25Scorer.ComputeIdf(documentFrequency: 2, totalDocuments: 1000);
        var commonIdf = Bm25Scorer.ComputeIdf(documentFrequency: 500, totalDocuments: 1000);
        var universalIdf = Bm25Scorer.ComputeIdf(documentFrequency: 1000, totalDocuments: 1000);

        Assert.True(rareIdf > commonIdf);
        Assert.True(commonIdf > universalIdf);
        Assert.True(universalIdf > 0);
    }

    [Fact]
    public void ShorterDocumentScoresHigherForEqualTermFrequency()
    {
        var shortDoc = _scorer.ScoreTerm(10, 100, 0, 0, 2, 5, 10, bodyLength: 40, 5, 10, avgBodyLength: 100);
        var longDoc = _scorer.ScoreTerm(10, 100, 0, 0, 2, 5, 10, bodyLength: 300, 5, 10, avgBodyLength: 100);

        Assert.True(shortDoc > longDoc);
    }

    [Fact]
    public void TitleWeightExceedsHeadingWeightWhichExceedsBodyWeight()
    {
        var titleHit = _scorer.ScoreTerm(10, 100, titleTf: 1, headingTf: 0, bodyTf: 0, 5, 10, 100, 5, 10, 100);
        var headingHit = _scorer.ScoreTerm(10, 100, titleTf: 0, headingTf: 1, bodyTf: 0, 5, 10, 100, 5, 10, 100);
        var bodyHit = _scorer.ScoreTerm(10, 100, titleTf: 0, headingTf: 0, bodyTf: 1, 5, 10, 100, 5, 10, 100);

        Assert.True(titleHit > headingHit);
        Assert.True(headingHit > bodyHit);
    }

    [Fact]
    public void ZeroAverageLengthsDoNotCauseNaNOrDivideByZero()
    {
        var score = _scorer.ScoreTerm(1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0);
        Assert.False(double.IsNaN(score));
        Assert.False(double.IsInfinity(score));
        Assert.True(score > 0);
    }
}
