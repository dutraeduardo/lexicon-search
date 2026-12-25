using Lexicon.Api;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lexicon.Tests;

public sealed class IndexWatchServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public IndexWatchServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"lexicon-watch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        File.WriteAllText(Path.Combine(_tempRoot, "initial.md"), "# Initial\nOriginal alpha content.");
    }

    [Fact]
    public async Task WatcherDebouncesAndReindexesCreateModifyDeleteWhileIgnoringExcludedPaths()
    {
        var indexPath = Path.Combine(_tempRoot, "watch.lex");
        using var engine = new SearchEngine();
        IncrementalIndexer.IndexDirectory(engine.Index, _tempRoot);
        IndexSerializer.Save(engine.Index, indexPath);

        var options = new LexiconApiOptions
        {
            RootPath = _tempRoot,
            IndexPath = indexPath,
            Watch = true,
            WatchDebounceMs = 120
        };

        using var watcher = new IndexWatchService(engine, options, NullLogger<IndexWatchService>.Instance);
        await watcher.StartAsync(CancellationToken.None);

        try
        {
            // Ignored directory & unsupported extension should not be indexed.
            var gitDir = Path.Combine(_tempRoot, ".git");
            Directory.CreateDirectory(gitDir);
            File.WriteAllText(Path.Combine(gitDir, "ignored.md"), "secretignoredtoken");
            File.WriteAllText(Path.Combine(_tempRoot, "notes.bin"), "ignoredbinarytoken");

            // Create a supported file.
            var addedPath = Path.Combine(_tempRoot, "added.md");
            await File.WriteAllTextAsync(addedPath, "# Added\nRealtime watchertoken indexed.");

            await WaitUntilAsync(() => engine.Search("watchertoken").TotalHits == 1, timeoutMs: 4000);
            Assert.Equal(0, engine.Search("secretignoredtoken").TotalHits);
            Assert.Equal(0, engine.Search("ignoredbinarytoken").TotalHits);

            // Modify the created file.
            await File.WriteAllTextAsync(addedPath, "# Added\nRealtime updatedtoken indexed.");
            await WaitUntilAsync(
                () => engine.Search("updatedtoken").TotalHits == 1 && engine.Search("watchertoken").TotalHits == 0,
                timeoutMs: 4000);

            // Delete the created file.
            File.Delete(addedPath);
            await WaitUntilAsync(() => engine.Search("updatedtoken").TotalHits == 0, timeoutMs: 4000);

            Assert.True(watcher.ReindexRuns >= 1);
        }
        finally
        {
            await watcher.StopAsync(CancellationToken.None);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.True(predicate(), $"Timed out waiting for watcher condition after {timeoutMs} ms.");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }
}
