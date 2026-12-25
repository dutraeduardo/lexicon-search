using Lexicon.Core.Fuzzy;
using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Xunit;

namespace Lexicon.Tests;

public sealed class LevenshteinMatcherTests
{
    [Theory]
    [InlineData("search", "search", 0)]
    [InlineData("levenshtin", "levenshtein", 1)]
    [InlineData("hte", "the", 1)]          // adjacent transposition
    [InlineData("invertd", "inverted", 1)]  // deletion/insertion
    [InlineData("cat", "cut", 1)]           // substitution
    [InlineData("kitten", "sittin", 2)]
    [InlineData("abcdef", "uvwxyz", 6)]
    public void ComputesExactDamerauLevenshteinDistance(string a, string b, int expected)
    {
        Assert.Equal(expected, LevenshteinMatcher.DamerauLevenshteinDistance(a, b));
    }

    [Fact]
    public void RespectsMaxDistanceAndPrefersCloserThenMoreFrequentMatches()
    {
        var matcher = new LevenshteinMatcher();
        matcher.Add("levenshtein", 5);
        matcher.Add("search", 20);
        matcher.Add("searcx", 1);
        matcher.Add("seach", 10);
        matcher.Add("completelydifferent", 100);

        var matches = matcher.FindMatches("serch", maxResults: 3);
        Assert.NotEmpty(matches);
        Assert.Equal("search", matches[0].Term);
        Assert.Equal(1, matches[0].Distance);
        Assert.DoesNotContain(matches, m => m.Term == "completelydifferent");
    }

    [Fact]
    public void ShortTermsRespectTightMaxDistance()
    {
        var matcher = new LevenshteinMatcher();
        matcher.Add("go", 10);
        matcher.Add("to", 10);
        Assert.Empty(matcher.FindMatches("xy", maxResults: 5));
        Assert.Equal(0, LevenshteinMatcher.GetDefaultMaxDistance(2));
        Assert.Equal(1, LevenshteinMatcher.GetDefaultMaxDistance(4));
        Assert.Equal(2, LevenshteinMatcher.GetDefaultMaxDistance(9));
    }

    [Fact]
    public void FuzzySearchRecoversTypoAndReportsCorrection()
    {
        using var engine = new SearchEngine();
        engine.Index.UpsertDocument(new ParsedDocument(
            "docs/fuzzy.md",
            "Fuzzy Search Algorithms",
            "Damerau-Levenshtein",
            "We implement Damerau-Levenshtein distance with trigram pruning for fast typo recovery.",
            88,
            10,
            11));

        var exactOnly = engine.Search("levenshtin", new SearchOptions { Fuzzy = false });
        Assert.Equal(0, exactOnly.TotalHits);
        Assert.Empty(exactOnly.Corrections);

        var fuzzy = engine.Search("levenshtin", new SearchOptions { Fuzzy = true });
        Assert.Equal(1, fuzzy.TotalHits);
        Assert.Equal("docs/fuzzy.md", fuzzy.Hits[0].Path);
        Assert.Contains(fuzzy.Corrections, c => c.Original == "levenshtin" && c.Corrected == "levenshtein" && c.Distance == 1);
        Assert.Equal("levenshtein", fuzzy.DidYouMean);
    }

    [Fact]
    public void RejectsNegativeMaxDistanceAndEmptyRemovePath()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LevenshteinMatcher.DamerauLevenshteinDistance("abc", "def", maxDistance: -1));

        using var index = new InvertedIndex();
        Assert.False(index.RemoveDocument(string.Empty));
    }
}
