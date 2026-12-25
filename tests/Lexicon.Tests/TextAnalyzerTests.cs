using Lexicon.Core.Analysis;
using Xunit;

namespace Lexicon.Tests;

public sealed class TextAnalyzerTests
{
    [Fact]
    public void NormalizesPortugueseDiacritics()
    {
        var analyzer = new TextAnalyzer();
        var accented = analyzer.Analyze("Configuração avançada de indexação e busca semântica");
        var plain = analyzer.Analyze("configuracao avancada de indexacao e busca semantica");

        Assert.Equal(
            plain.Select(t => t.Term).ToArray(),
            accented.Select(t => t.Term).ToArray());

        Assert.Contains(accented, t => t.Term == "configuracao");
        Assert.Contains(accented, t => t.Term == "indexacao");
        Assert.Contains(accented, t => t.Term == "semantica");
    }

    [Fact]
    public void SplitsCodeIdentifiersAndKeepsJoinedForm()
    {
        var analyzer = new TextAnalyzer();
        var pascalTerms = analyzer.Analyze("FilterChainManager").Select(t => t.Term).ToHashSet();
        Assert.Contains("filter", pascalTerms);
        Assert.Contains("chain", pascalTerms);
        Assert.Contains("manager", pascalTerms);
        Assert.Contains("filterchainmanager", pascalTerms);

        var snakeTerms = analyzer.Analyze("http_connection_pool").Select(t => t.Term).ToHashSet();
        Assert.Contains("http", snakeTerms);
        Assert.Contains("connection", snakeTerms);
        Assert.Contains("pool", snakeTerms);
        Assert.Contains("httpconnectionpool", snakeTerms);

        var kebabTerms = analyzer.Analyze("zero-copy-reader").Select(t => t.Term).ToHashSet();
        Assert.Contains("zero", kebabTerms);
        Assert.Contains("copy", kebabTerms);
        Assert.Contains("reader", kebabTerms);

        var acronymTerms = analyzer.Analyze("XMLHttpRequest").Select(t => t.Term).ToHashSet();
        Assert.Contains("xml", acronymTerms);
        Assert.Contains("http", acronymTerms);
        Assert.Contains("request", acronymTerms);
        Assert.Contains("xmlhttprequest", acronymTerms);
    }

    [Fact]
    public void FiltersStopwordsAndAppliesLightStemming()
    {
        var withoutStopwords = new TextAnalyzer(new AnalyzerOptions
        {
            RemoveStopwords = true,
            EnableStemming = false
        });
        var terms = withoutStopwords.Analyze("The quick search engine para indexação de documentos").Select(t => t.Term).ToList();
        Assert.DoesNotContain("the", terms);
        Assert.DoesNotContain("para", terms);
        Assert.DoesNotContain("de", terms);
        Assert.Contains("search", terms);
        Assert.Contains("indexacao", terms);

        var stemmed = new TextAnalyzer(new AnalyzerOptions
        {
            RemoveStopwords = true,
            EnableStemming = true
        });
        var enTerms = stemmed.Analyze("indexing searching").Select(t => t.Term).ToList();
        Assert.Contains("index", enTerms);
        Assert.Contains("search", enTerms);

        var ptTerms = stemmed.Analyze("rapidamente").Select(t => t.Term).ToList();
        Assert.Contains("rapida", ptTerms);
    }

    [Fact]
    public void EmptyAndWhitespaceInputsReturnNoTokens()
    {
        var analyzer = new TextAnalyzer();
        Assert.Empty(analyzer.Analyze(null));
        Assert.Empty(analyzer.Analyze(string.Empty));
        Assert.Empty(analyzer.Analyze("   \t\r\n  "));
    }
}
