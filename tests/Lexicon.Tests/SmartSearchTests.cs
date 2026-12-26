using Lexicon.Application;
using Lexicon.Application.Common.Models;
using Lexicon.Application.Queries.SearchDocuments;
using Lexicon.Core.Indexing;
using Lexicon.Core.Query;
using Lexicon.Core.Search;
using Lexicon.Infrastructure;
using Lexicon.Infrastructure.Options;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Lexicon.Tests;

public sealed class SmartSearchTests
{
    private static ParsedDocument MakeDoc(string relativePath, string content) =>
        DocumentParser.ParseContent(
            relativePath,
            content,
            fileSizeBytes: content.Length,
            lastWriteUtcTicks: DateTimeOffset.UtcNow.Ticks,
            contentHash: 1UL);

    [Fact]
    public void MatchesFilenameAndPathWithHighPriority()
    {
        using var index = new InvertedIndex();
        index.UpsertDocument(MakeDoc("README.md", "# Lexicon Engine\nMotor local de indexação textual."));
        index.UpsertDocument(MakeDoc("docs/handoff.md", "# Resumo da Sessão\nPróximos passos de entrega."));
        index.UpsertDocument(MakeDoc("desktop/src/app.rs", "pub struct LexiconDesktopApp { pub query: String }"));
        index.UpsertDocument(MakeDoc("notes/application.md", "# Application Notes\napp app app rs notas gerais."));

        using var engine = new SearchEngine(index);
        var smart = new SearchOptions { Smart = true, Limit = 10 };

        var readmeHit = engine.Search("readme", smart);
        Assert.True(readmeHit.TotalHits >= 1);
        Assert.Equal("README.md", readmeHit.Hits[0].Path);

        var handoffHit = engine.Search("hand", smart);
        Assert.True(handoffHit.TotalHits >= 1);
        Assert.Equal("docs/handoff.md", handoffHit.Hits[0].Path);

        var appRsHit = engine.Search("app.rs", smart);
        Assert.True(appRsHit.TotalHits >= 1);
        Assert.Equal("desktop/src/app.rs", appRsHit.Hits[0].Path);

        var folderPathHit = engine.Search("desktop/src", smart);
        Assert.True(folderPathHit.TotalHits >= 1);
        Assert.Equal("desktop/src/app.rs", folderPathHit.Hits[0].Path);
    }

    [Fact]
    public void MatchesPartialPrefixAndSubstringInRealTime()
    {
        using var index = new InvertedIndex();
        index.UpsertDocument(MakeDoc("docs/arquitetura.md", "# Visão\nObservabilidade e arquitetura hexagonal moderna."));
        index.UpsertDocument(MakeDoc("docs/operacao.md", "# Operação\nServidor local, parâmetro seguro e comando rápido."));
        index.UpsertDocument(MakeDoc("docs/combinado.md", "# Produção\nArquitetura limpa integrada ao servidor principal."));

        using var engine = new SearchEngine(index);
        var smart = new SearchOptions { Smart = true, Limit = 10 };

        // Prefix match
        var prefix = engine.Search("observ", smart);
        Assert.Equal(1, prefix.TotalHits);
        Assert.Equal("docs/arquitetura.md", prefix.Hits[0].Path);

        // Internal substring match
        var substring = engine.Search("quitetu", smart);
        Assert.True(substring.TotalHits >= 2);

        // Prefixes that collide with PT-BR stopwords while user is mid-word ("ser", "para", "com")
        Assert.Contains(engine.Search("ser", smart).Hits, h => h.Path == "docs/operacao.md");
        Assert.Contains(engine.Search("para", smart).Hits, h => h.Path == "docs/operacao.md");
        Assert.Contains(engine.Search("com", smart).Hits, h => h.Path == "docs/operacao.md");

        // Multi-word query with PT-BR connecting stopword "de" ranks combined doc #1
        var multi = engine.Search("arquitetura de servidor", smart);
        Assert.True(multi.TotalHits >= 1);
        Assert.Equal("docs/combinado.md", multi.Hits[0].Path);
    }

    [Fact]
    public void NormalizesPortugueseAccentsAndCasingAcrossContentAndPaths()
    {
        using var index = new InvertedIndex();
        index.UpsertDocument(MakeDoc("saude/guia-medico.md", "# Guia de Saúde\nRotina preventiva de saúde e bem-estar."));
        index.UpsertDocument(MakeDoc("Configuração/sistema.toml", "# Configuração Principal\nporta = 5000"));
        index.UpsertDocument(MakeDoc("familia/lembretes.md", "# Recados da Mãe\nLigar para a mãe às 18h."));

        using var engine = new SearchEngine(index);
        var smart = new SearchOptions { Smart = true, Limit = 10 };

        var saude = engine.Search("saude", smart);
        Assert.Equal(1, saude.TotalHits);
        Assert.Equal("saude/guia-medico.md", saude.Hits[0].Path);

        var saudeUpper = engine.Search("SAÚDE", smart);
        Assert.Equal(1, saudeUpper.TotalHits);
        Assert.Equal("saude/guia-medico.md", saudeUpper.Hits[0].Path);

        var config = engine.Search("configuracao", smart);
        Assert.Equal(1, config.TotalHits);
        Assert.Equal("Configuração/sistema.toml", config.Hits[0].Path);

        var configPathFilter = engine.Search("porta path:configuracao", smart);
        Assert.Equal(1, configPathFilter.TotalHits);
        Assert.Equal("Configuração/sistema.toml", configPathFilter.Hits[0].Path);

        var mae = engine.Search("mae", smart);
        Assert.Equal(1, mae.TotalHits);
        Assert.Equal("familia/lembretes.md", mae.Hits[0].Path);
        Assert.Contains("**", mae.Hits[0].Snippet, StringComparison.Ordinal);
    }

    [Fact]
    public void AutomaticallyFallsBackToFuzzyWhenDirectSearchMisses()
    {
        using var index = new InvertedIndex();
        index.UpsertDocument(MakeDoc("README.md", "# Lexicon\nBusca textual instantânea."));
        index.UpsertDocument(MakeDoc("docs/handoff.md", "# Sessão\nEntrega concluída."));
        index.UpsertDocument(MakeDoc("notas/saude.md", "# Saúde\nExames anuais e configuração do prontuário."));

        using var engine = new SearchEngine(index);
        var smart = new SearchOptions { Smart = true, Limit = 10 };

        // Direct partial match should NOT emit spurious fuzzy corrections
        var direct = engine.Search("hand", smart);
        Assert.Equal(1, direct.TotalHits);
        Assert.Empty(direct.Corrections);

        // 1-letter typos automatically recover via Fuzzy fallback
        var typoSaude = engine.Search("saudr", smart);
        Assert.Equal(1, typoSaude.TotalHits);
        Assert.Equal("notas/saude.md", typoSaude.Hits[0].Path);
        Assert.NotEmpty(typoSaude.Corrections);
        Assert.Equal("saude", typoSaude.DidYouMean);

        var typoConfig = engine.Search("configurcao", smart);
        Assert.Equal(1, typoConfig.TotalHits);
        Assert.Equal("notas/saude.md", typoConfig.Hits[0].Path);
        Assert.Equal("configuracao", typoConfig.DidYouMean);

        var typoFilename = engine.Search("readmr", smart);
        Assert.Equal(1, typoFilename.TotalHits);
        Assert.Equal("README.md", typoFilename.Hits[0].Path);
    }

    [Fact]
    public async Task FiltersByMultipleExtensionsAndDefaultsCqrsToSmartMode()
    {
        var parsed = QueryParser.Parse("busca ext:cs,rs,ts,py");
        Assert.Equal([".cs", ".rs", ".ts", ".py"], parsed.Extensions);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"lexicon-smart-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "guia.md"), "# Configuração\nGuia em Markdown.");
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "motor.rs"), "// Configuração em Rust\npub fn configurar() {}");
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "app.toml"), "# Configuração TOML\nmodo = \"smart\"");

            var services = new ServiceCollection();
            services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
            services.AddLexiconApplication();
            services.AddLexiconInfrastructure(new LexiconApiOptions { RootPath = tempRoot, Watch = false });

            await using var provider = services.BuildServiceProvider();
            var sender = provider.GetRequiredService<ISender>();

            // Default SearchDocumentsQuery mode is Smart
            var defaultQuery = new SearchDocumentsQuery("configur");
            Assert.Equal(SearchMode.Smart, defaultQuery.Mode);

            var allHits = await sender.Send(defaultQuery);
            Assert.Equal(3, allHits.TotalHits);

            var codeOnly = await sender.Send(new SearchDocumentsQuery(
                "configur",
                Limit: 10,
                Mode: SearchMode.Smart,
                Extensions: [".cs", ".rs", ".ts", ".py"]));
            Assert.Equal(1, codeOnly.TotalHits);
            Assert.Equal("motor.rs", codeOnly.Hits[0].Path);

            // Exact mode still rejects partial prefix "configur"
            var exactMiss = await sender.Send(new SearchDocumentsQuery("configur", Limit: 10, Mode: SearchMode.Exact));
            Assert.Equal(0, exactMiss.TotalHits);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
