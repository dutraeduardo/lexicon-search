using Lexicon.Core.Autocomplete;
using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Xunit;

namespace Lexicon.Tests;

public sealed class PrefixTrieTests
{
    [Fact]
    public void SuggestOrdersByDescendingFrequencyThenAlphabetical()
    {
        var trie = new PrefixTrie();
        trie.Add("index", 10);
        trie.Add("inverted", 25);
        trie.Add("indexer", 10);
        trie.Add("incremental", 15);
        trie.Add("unrelated", 100);

        var suggestions = trie.Suggest("in", 4);
        Assert.Equal(4, suggestions.Count);
        Assert.Equal("inverted", suggestions[0].Term);
        Assert.Equal("incremental", suggestions[1].Term);
        Assert.Equal("index", suggestions[2].Term);
        Assert.Equal("indexer", suggestions[3].Term);
    }

    [Fact]
    public void MissingPrefixReturnsEmptyList()
    {
        var trie = new PrefixTrie();
        trie.Add("bm25", 5);
        trie.Add("binary", 8);

        Assert.Empty(trie.Suggest("zzz", 5));
        Assert.Empty(trie.Suggest("b", 0));
    }

    [Fact]
    public void RemovePrunesZeroFrequencyTermAndUpdatesSuggestions()
    {
        var trie = new PrefixTrie();
        trie.Add("search", 20);
        trie.Add("serializer", 5);
        trie.Remove("search", 20);

        Assert.Equal(1, trie.TermCount);
        var suggestions = trie.Suggest("se", 5);
        Assert.Single(suggestions);
        Assert.Equal("serializer", suggestions[0].Term);
    }

    [Fact]
    public void SearchEngineSuggestNormalizesAccentedPrefix()
    {
        using var engine = new SearchEngine();
        engine.Index.UpsertDocument(new ParsedDocument(
            "docs/config.md",
            "Configuração do Motor",
            "Normalização",
            "Configuração avançada de indexação e configuração incremental.",
            64,
            100,
            1));

        var result = engine.Suggest("CONFIGUÇ", 5);
        // "configuç" won't match "configuracao"; verify normalized accented prefix "configuraç" matches.
        Assert.Empty(result.Suggestions);

        var matched = engine.Suggest("configuraç", 5);
        Assert.Contains(matched.Suggestions, s => s.Term == "configuracao");
    }
}
