using Lexicon.Application.Abstractions;
using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;
using Lexicon.Infrastructure.Concurrency;
using Lexicon.Infrastructure.Options;
using Lexicon.Infrastructure.Persistence;
using Lexicon.Infrastructure.Watching;
using Microsoft.Extensions.DependencyInjection;

namespace Lexicon.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddLexiconInfrastructure(
        this IServiceCollection services,
        LexiconApiOptions apiOptions)
    {
        ArgumentNullException.ThrowIfNull(apiOptions);

        var configuredRoot = string.IsNullOrWhiteSpace(apiOptions.RootPath)
            ? string.Empty
            : Path.GetFullPath(apiOptions.RootPath);
        var configuredIndexPath = string.IsNullOrWhiteSpace(apiOptions.IndexPath)
            ? string.Empty
            : Path.GetFullPath(apiOptions.IndexPath);

        apiOptions.RootPath = configuredRoot;
        apiOptions.IndexPath = configuredIndexPath;

        InvertedIndex initialIndex;
        if (!string.IsNullOrEmpty(configuredIndexPath) && File.Exists(configuredIndexPath))
        {
            initialIndex = IndexSerializer.Load(configuredIndexPath);
        }
        else
        {
            initialIndex = new InvertedIndex();
            if (!string.IsNullOrEmpty(configuredRoot) && Directory.Exists(configuredRoot))
            {
                var extFilter = apiOptions.Extensions.Length > 0 ? apiOptions.Extensions : null;
                IncrementalIndexer.IndexDirectory(initialIndex, configuredRoot, extFilter);
                if (!string.IsNullOrEmpty(configuredIndexPath))
                {
                    IndexSerializer.Save(initialIndex, configuredIndexPath);
                }
            }
        }

        services.AddSingleton(apiOptions);
        services.AddSingleton(new SearchEngine(initialIndex));
        services.AddSingleton<ReindexCoordinator>();
        services.AddSingleton<IReindexCoordinator>(sp => sp.GetRequiredService<ReindexCoordinator>());
        services.AddSingleton<IndexWatchService>();
        services.AddSingleton<IWatchedFoldersStore>(sp => sp.GetRequiredService<IndexWatchService>());
        services.AddHostedService(sp => sp.GetRequiredService<IndexWatchService>());
        services.AddSingleton<LexiconIndexStore>();
        services.AddSingleton<ISearchIndexPort>(sp => sp.GetRequiredService<LexiconIndexStore>());
        services.AddSingleton<IDocumentStorePort>(sp => sp.GetRequiredService<LexiconIndexStore>());

        return services;
    }
}
