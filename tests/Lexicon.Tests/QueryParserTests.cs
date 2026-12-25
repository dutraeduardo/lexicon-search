using Lexicon.Core.Indexing;
using Lexicon.Core.Query;
using Lexicon.Core.Search;
using Xunit;

namespace Lexicon.Tests;

public sealed class QueryParserTests
{
    [Fact]
    public void ParsesPhrasesFiltersExclusionsAndLooseTerms()
    {
        var parsed = QueryParser.Parse("\"inverted index\" ext:md ext:.CS path:src/Core -legacy -\"old api\" bm25");

        Assert.Equal(["bm25"], parsed.Terms);
        Assert.Equal(["inverted index"], parsed.Phrases);
        Assert.Equal(["legacy", "old api"], parsed.ExcludedTerms);
        Assert.Equal([".md", ".cs"], parsed.Extensions);
        Assert.Equal(["src/Core"], parsed.PathFilters);
        Assert.True(parsed.HasPositiveClauses);
        Assert.True(parsed.HasFilters);
    }

    [Fact]
    public void HandlesUnclosedQuoteAndEmptyFiltersGracefully()
    {
        var parsed = QueryParser.Parse("ext: path: - \"ritual da separacao");

        Assert.Empty(parsed.Extensions);
        Assert.Empty(parsed.PathFilters);
        Assert.Empty(parsed.ExcludedTerms);
        Assert.Equal(["ritual da separacao"], parsed.Phrases);
    }

    [Fact]
    public void ExactPhraseMatchesAdjacentOrderAndRejectsReversedOrDistantTerms()
    {
        using var engine = CreateSampleEngine();

        var exact = engine.Search("\"inverted index\"");
        Assert.Equal(2, exact.TotalHits);
        Assert.Contains(exact.Hits, h => h.Path == "docs/guide.md");
        Assert.Contains(exact.Hits, h => h.Path == "docs/phrase-boost.md");
        Assert.DoesNotContain(exact.Hits, h => h.Path == "docs/reversed.md");
        Assert.DoesNotContain(exact.Hits, h => h.Path == "docs/distant.md");

        var ptPhrase = engine.Search("\"ritual da separacao\"");
        Assert.Equal(1, ptPhrase.TotalHits);
        Assert.Equal("notes/ritual.md", ptPhrase.Hits[0].Path);

        // Fuzzy must stay strictly disabled inside double quotes.
        var typoInPhrase = engine.Search("\"invrted index\"", new SearchOptions { Fuzzy = true });
        Assert.Equal(0, typoInPhrase.TotalHits);
        Assert.Empty(typoInPhrase.Corrections);
    }

    [Fact]
    public void ExactPhraseReceivesBm25fRelevanceBoostOverNonAdjacentTerms()
    {
        using var engine = new SearchEngine();
        engine.Index.UpsertDocument(new ParsedDocument(
            "a.md", "Note A", "", "inverted index scoring fundamentals", 36, 1, 1));
        engine.Index.UpsertDocument(new ParsedDocument(
            "b.md", "Note B", "", "inverted alpha index scoring fundamentals", 42, 1, 2));

        var phraseResult = engine.Search("\"inverted index\"", new SearchOptions { PhraseBoost = 1.6 });
        Assert.Single(phraseResult.Hits);
        Assert.Equal("a.md", phraseResult.Hits[0].Path);

        var looseResult = engine.Search("inverted index");
        Assert.Equal(2, looseResult.TotalHits);
        Assert.True(phraseResult.Hits[0].Score > looseResult.Hits.First(h => h.Path == "a.md").Score);
    }

    [Fact]
    public void ExactPhraseWithLooseFuzzyTermAppliesFuzzyOnlyOutsideQuotes()
    {
        using var engine = CreateSampleEngine();

        var result = engine.Search("\"inverted index\" levenshtin", new SearchOptions { Fuzzy = true });
        Assert.Equal(2, result.TotalHits);
        Assert.Equal("docs/phrase-boost.md", result.Hits[0].Path);
        Assert.Contains(result.Corrections, c => c.Original == "levenshtin" && c.Corrected == "levenshtein");
        Assert.True(result.Hits[0].Score > result.Hits[1].Score);
    }

    [Fact]
    public void FiltersByExtensionPathAndExclusion()
    {
        using var engine = CreateSampleEngine();

        var onlyCs = engine.Search("index ext:cs");
        Assert.Equal(1, onlyCs.TotalHits);
        Assert.Equal("src/Lexicon.Core/Engine.cs", onlyCs.Hits[0].Path);

        var multiExt = engine.Search("index ext:md ext:cs");
        Assert.True(multiExt.TotalHits >= 3);

        var pathCore = engine.Search("index path:Core");
        Assert.Single(pathCore.Hits);
        Assert.Equal("src/Lexicon.Core/Engine.cs", pathCore.Hits[0].Path);

        var pathDocs = engine.Search("ext:md path:docs -legacy");
        Assert.DoesNotContain(pathDocs.Hits, h => h.Path == "docs/legacy.md");
        Assert.Contains(pathDocs.Hits, h => h.Path == "docs/guide.md");

        var negatedDiacritic = engine.Search("ritual -separação");
        Assert.Equal(0, negatedDiacritic.TotalHits);
    }

    [Fact]
    public void StripsControlCharsDeduplicatesClausesAndGuardsNanPhraseBoost()
    {
        var parsed = QueryParser.Parse("\"inverted index\" \"INVERTED INDEX\" -legacy -LEGACY bm25\0score");
        Assert.Single(parsed.Phrases);
        Assert.Single(parsed.ExcludedTerms);
        Assert.Equal(["bm25", "score"], parsed.Terms);

        using var engine = CreateSampleEngine();
        var nanResult = engine.Search("\"inverted index\"", new SearchOptions { PhraseBoost = double.NaN });
        Assert.Equal(2, nanResult.TotalHits);
        Assert.All(nanResult.Hits, hit => Assert.True(double.IsFinite(hit.Score) && hit.Score > 0));
    }

    private static SearchEngine CreateSampleEngine()
    {
        var engine = new SearchEngine();
        engine.Index.UpsertDocument(new ParsedDocument(
            "docs/guide.md",
            "Guide",
            "",
            "Building a fast inverted index with BM25F ranking.",
            50, 1, 1));
        engine.Index.UpsertDocument(new ParsedDocument(
            "docs/phrase-boost.md",
            "Phrase Boost",
            "",
            "An inverted index supports levenshtein fuzzy matching cleanly.",
            63, 1, 2));
        engine.Index.UpsertDocument(new ParsedDocument(
            "docs/reversed.md",
            "Reversed",
            "",
            "The index inverted order should not match exact phrase queries.",
            63, 1, 3));
        engine.Index.UpsertDocument(new ParsedDocument(
            "docs/distant.md",
            "Distant",
            "",
            "This inverted structure uses many words before mentioning index again.",
            70, 1, 4));
        engine.Index.UpsertDocument(new ParsedDocument(
            "docs/legacy.md",
            "Legacy Notes",
            "",
            "Legacy index design kept for archive reference only.",
            52, 1, 5));
        engine.Index.UpsertDocument(new ParsedDocument(
            "src/Lexicon.Core/Engine.cs",
            "Engine",
            "src Lexicon.Core Engine.cs",
            "public sealed class Engine { public void QueryIndex() {} }",
            58, 1, 6));
        engine.Index.UpsertDocument(new ParsedDocument(
            "notes/ritual.md",
            "Ritual",
            "",
            "Registro do ritual da separação dos conceitos principais.",
            57, 1, 7));
        return engine;
    }
}
