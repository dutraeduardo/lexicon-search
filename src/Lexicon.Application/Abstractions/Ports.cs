using Lexicon.Application.Common.Models;
using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;

namespace Lexicon.Application.Abstractions;

public interface ISearchIndexPort
{
    SearchResult Search(string query, SearchOptions options);

    SuggestResult Suggest(string prefix, int limit);

    IndexStatsSnapshot GetStats(WatcherStatusSnapshot watcherStatus);

    DocumentListResult ListDocuments(int limit);

    IndexDocumentResult IndexFile(string relativeOrFullPath);

    DeleteDocumentResult DeleteDocument(string relativePath);

    IncrementalUpdateReport ReindexConfiguredFolders(IReadOnlyList<string> folders, CancellationToken cancellationToken);

    void PersistIfConfigured();

    IReadOnlyList<string> GetAllowedRoots();
}

public interface IDocumentStorePort
{
    DocumentPreviewResult GetPreview(string relativePath, int maxBytes = 65_536);

    string ResolveAndValidateDocumentPath(string path, out string matchedRoot, out string relativePath);
}

public interface IReindexCoordinator : IDisposable
{
    bool TryEnter();

    Task EnterAsync(CancellationToken cancellationToken);

    void Release();
}

public interface IWatchedFoldersStore
{
    IReadOnlyList<string> GetFolders();

    WatcherStatusSnapshot GetStatus();

    Task<WatchedFoldersSnapshot> UpdateFoldersAsync(IReadOnlyList<string> folders, CancellationToken cancellationToken);
}
