using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;
using Xunit;

namespace Lexicon.Tests;

public sealed class IndexSerializerTests
{
    [Fact]
    public void SaveAndLoadPreservesRankingsAndSuggestions()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"lexicon-ser-{Guid.NewGuid():N}.lex");
        try
        {
            using var originalIndex = new InvertedIndex();
            originalIndex.RootPath = "/virtual/repo";
            originalIndex.UpsertDocument(new ParsedDocument(
                "docs/bm25.md",
                "Okapi BM25 Ranking",
                "Field Boosts",
                "BM25F boosts title and filename matches over body text while normalizing document length.",
                90,
                123456,
                101));
            originalIndex.UpsertDocument(new ParsedDocument(
                "src/trie.cs",
                "PrefixTrie",
                "Autocomplete",
                "PrefixTrie stores global term frequency and returns top-K suggestions quickly.",
                78,
                223456,
                202));

            IndexSerializer.Save(originalIndex, tempFile);
            Assert.True(File.Exists(tempFile));

            using var loadedIndex = IndexSerializer.Load(tempFile);
            using var originalEngine = new SearchEngine(originalIndex);
            using var loadedEngine = new SearchEngine(loadedIndex);

            var origStats = originalIndex.GetStats();
            var loadStats = loadedIndex.GetStats();
            Assert.Equal(origStats.TotalDocuments, loadStats.TotalDocuments);
            Assert.Equal(origStats.UniqueTerms, loadStats.UniqueTerms);
            Assert.Equal(origStats.RootPath, loadStats.RootPath);

            var origSearch = originalEngine.Search("bm25 title", new SearchOptions { Fuzzy = true });
            var loadSearch = loadedEngine.Search("bm25 title", new SearchOptions { Fuzzy = true });
            Assert.Equal(origSearch.TotalHits, loadSearch.TotalHits);
            Assert.Equal(
                origSearch.Hits.Select(h => (h.Path, h.Score, h.Snippet)).ToArray(),
                loadSearch.Hits.Select(h => (h.Path, h.Score, h.Snippet)).ToArray());

            var origSuggest = originalEngine.Suggest("pre", 5);
            var loadSuggest = loadedEngine.Suggest("pre", 5);
            Assert.Equal(
                origSuggest.Suggestions.Select(s => (s.Term, s.Frequency)).ToArray(),
                loadSuggest.Suggestions.Select(s => (s.Term, s.Frequency)).ToArray());
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void CorruptIndexFileThrowsInvalidDataException()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"lexicon-bad-{Guid.NewGuid():N}.lex");
        try
        {
            File.WriteAllBytes(tempFile, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20]);
            Assert.Throws<InvalidDataException>(() => IndexSerializer.Load(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
