using FluentValidation;
using Lexicon.Application;
using Lexicon.Application.Commands.DeleteDocument;
using Lexicon.Application.Commands.IndexDocument;
using Lexicon.Application.Commands.ReindexDirectory;
using Lexicon.Application.Commands.UpdateWatchedFolders;
using Lexicon.Application.Common.Exceptions;
using Lexicon.Application.Common.Models;
using Lexicon.Application.Queries.Autocomplete;
using Lexicon.Application.Queries.GetDocumentPreview;
using Lexicon.Application.Queries.GetIndexStats;
using Lexicon.Application.Queries.SearchDocuments;
using Lexicon.Core.Search;
using Lexicon.Infrastructure;
using Lexicon.Infrastructure.Options;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Lexicon.Tests;

public sealed class ArchitectureAndCqrsTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly ServiceProvider _provider;
    private readonly ISender _sender;

    public ArchitectureAndCqrsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"lexicon-cqrs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        File.WriteAllText(
            Path.Combine(_tempRoot, "architecture.md"),
            "# Clean Architecture\nCQRS with MediatR keeps handlers decoupled from HTTP.");
        File.WriteAllText(
            Path.Combine(_tempRoot, "trie.cs"),
            "public class PrefixAutocomplete { public string PrefixTerm { get; set; } = string.Empty; }");

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddLexiconApplication();
        services.AddLexiconInfrastructure(new LexiconApiOptions
        {
            RootPath = _tempRoot,
            Watch = false,
            WatchDebounceMs = 100
        });

        _provider = services.BuildServiceProvider();
        _sender = _provider.GetRequiredService<ISender>();
    }

    [Fact]
    public void CleanArchitectureLayerBoundariesAreEnforced()
    {
        var coreRefs = typeof(SearchEngine).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();
        Assert.DoesNotContain(coreRefs, r => r.StartsWith("Lexicon.", StringComparison.Ordinal));
        Assert.DoesNotContain(coreRefs, r => r.StartsWith("MediatR", StringComparison.Ordinal));
        Assert.DoesNotContain(coreRefs, r => r.StartsWith("FluentValidation", StringComparison.Ordinal));

        var appRefs = typeof(Lexicon.Application.DependencyInjection).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();
        Assert.Contains("Lexicon.Core", appRefs);
        Assert.DoesNotContain("Lexicon.Infrastructure", appRefs);
        Assert.DoesNotContain("Lexicon.Api", appRefs);

        var infraRefs = typeof(Lexicon.Infrastructure.DependencyInjection).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();
        Assert.Contains("Lexicon.Core", infraRefs);
        Assert.Contains("Lexicon.Application", infraRefs);
        Assert.DoesNotContain("Lexicon.Api", infraRefs);
    }

    [Fact]
    public async Task AllCqrsCommandsAndQueriesExecuteThroughMediatRPipeline()
    {
        // GetIndexStatsQuery
        var initialStats = await _sender.Send(new GetIndexStatsQuery());
        Assert.Equal(2, initialStats.TotalDocuments);
        Assert.True(initialStats.UniqueTerms > 0);
        Assert.False(initialStats.Watcher.Running);

        // SearchDocumentsQuery (Exact, Fuzzy, Prefix)
        var exact = await _sender.Send(new SearchDocumentsQuery("mediatr", Limit: 5, SearchMode.Exact));
        Assert.Equal(1, exact.TotalHits);

        var fuzzyMissInExact = await _sender.Send(new SearchDocumentsQuery("mediatrr", Limit: 5, SearchMode.Exact));
        Assert.Equal(0, fuzzyMissInExact.TotalHits);

        var fuzzyHit = await _sender.Send(new SearchDocumentsQuery("mediatrr", Limit: 5, SearchMode.Fuzzy));
        Assert.True(fuzzyHit.TotalHits >= 1);

        var prefixHit = await _sender.Send(new SearchDocumentsQuery("arch", Limit: 5, SearchMode.Prefix));
        Assert.True(prefixHit.TotalHits >= 1);

        // AutocompleteQuery
        var suggest = await _sender.Send(new AutocompleteQuery("pre", Limit: 5));
        Assert.NotEmpty(suggest.Suggestions);

        // GetDocumentPreviewQuery
        var preview = await _sender.Send(new GetDocumentPreviewQuery("architecture.md"));
        Assert.Contains("CQRS with MediatR", preview.Content);
        Assert.False(preview.Truncated);

        // IndexDocumentCommand
        var extraFile = Path.Combine(_tempRoot, "notes.md");
        await File.WriteAllTextAsync(extraFile, "# Release\nVersionOneToken");
        var indexRes = await _sender.Send(new IndexDocumentCommand("notes.md"));
        Assert.True(indexRes.Added);
        Assert.Equal(3, indexRes.TotalDocuments);

        // DeleteDocumentCommand
        var delRes = await _sender.Send(new DeleteDocumentCommand("notes.md"));
        Assert.True(delRes.Deleted);
        Assert.Equal(2, delRes.TotalDocuments);

        // ReindexDirectoryCommand (re-picks up notes.md)
        var reindex = await _sender.Send(new ReindexDirectoryCommand());
        Assert.Equal(1, reindex.Added);
        Assert.Equal(3, reindex.TotalDocuments);

        // UpdateWatchedFoldersCommand
        var updatedFolders = await _sender.Send(new UpdateWatchedFoldersCommand([_tempRoot]));
        Assert.Single(updatedFolders.WatchedFolders);
    }

    [Fact]
    public async Task PipelineValidationAndPathTraversalSecurityAreEnforced()
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            _sender.Send(new SearchDocumentsQuery("", Limit: 5, SearchMode.Fuzzy)));

        await Assert.ThrowsAsync<ValidationException>(() =>
            _sender.Send(new SearchDocumentsQuery("ok", Limit: 99, SearchMode.Fuzzy)));

        await Assert.ThrowsAsync<ValidationException>(() =>
            _sender.Send(new AutocompleteQuery("pre\0bad", Limit: 5)));

        await Assert.ThrowsAsync<ValidationException>(() =>
            _sender.Send(new UpdateWatchedFoldersCommand(["/etc"])));

        await Assert.ThrowsAsync<LexiconSecurityException>(() =>
            _sender.Send(new GetDocumentPreviewQuery("../outside.txt")));

        await Assert.ThrowsAsync<LexiconSecurityException>(() =>
            _sender.Send(new IndexDocumentCommand("../../etc/passwd")));

        await Assert.ThrowsAsync<LexiconSecurityException>(() =>
            _sender.Send(new DeleteDocumentCommand("../escape.md")));

        await Assert.ThrowsAsync<LexiconSecurityException>(() =>
            _sender.Send(new ReindexDirectoryCommand("/tmp")));

        await Assert.ThrowsAsync<LexiconNotFoundException>(() =>
            _sender.Send(new GetDocumentPreviewQuery("nonexistent.md")));
    }

    public void Dispose()
    {
        _provider.Dispose();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
