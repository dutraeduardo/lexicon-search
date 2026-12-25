using Lexicon.Core.Search;
using Lexicon.Core.Storage;
using Lexicon.Infrastructure.Concurrency;
using Lexicon.Infrastructure.Options;
using Lexicon.Infrastructure.Watching;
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

            // Delete the created file and wait for the reindex pass (including ReindexRuns increment) to complete.
            var runsBeforeDelete = watcher.ReindexRuns;
            File.Delete(addedPath);
            await WaitUntilAsync(
                () => engine.Search("updatedtoken").TotalHits == 0 && watcher.ReindexRuns > runsBeforeDelete,
                timeoutMs: 4000);

            Assert.True(watcher.ReindexRuns >= 1);

            // Allow any trailing filesystem event / Save completion from the delete pass to settle.
            await Task.Delay(250);

            // Atomic temp file pattern (.lex.<guid>.tmp) and sibling prefix paths must be ignored.
            var runsBefore = watcher.ReindexRuns;
            await File.WriteAllTextAsync($"{indexPath}.{Guid.NewGuid():N}.tmp", "tempignoredtoken");
            await Task.Delay(350);
            Assert.Equal(runsBefore, watcher.ReindexRuns);
            Assert.Equal(0, engine.Search("tempignoredtoken").TotalHits);
        }
        finally
        {
            await watcher.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task WatcherIgnoresOutOfRootSymlinkEscapesAndCoordinatesReindex()
    {
        var outsideDir = Path.Combine(Path.GetTempPath(), $"lexicon-watch-out-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outsideDir);
        try
        {
            var outsideFile = Path.Combine(outsideDir, "outside.md");
            await File.WriteAllTextAsync(outsideFile, "# Outside\nsecretwatchescape");
            var linkPath = Path.Combine(_tempRoot, "escape-link.md");
            File.CreateSymbolicLink(linkPath, outsideFile);

            var indexPath = Path.Combine(_tempRoot, "coord.lex");
            using var engine = new SearchEngine();
            using var coordinator = new ReindexCoordinator();
            IncrementalIndexer.IndexDirectory(engine.Index, _tempRoot);
            IndexSerializer.Save(engine.Index, indexPath);

            var options = new LexiconApiOptions
            {
                RootPath = _tempRoot,
                IndexPath = indexPath,
                Watch = true,
                WatchDebounceMs = 80
            };

            using var watcher = new IndexWatchService(engine, options, NullLogger<IndexWatchService>.Instance, coordinator);
            await watcher.StartAsync(CancellationToken.None);
            try
            {
                // Hold coordinator briefly to verify watcher does not deadlock or corrupt state.
                await coordinator.EnterAsync(CancellationToken.None);
                try
                {
                    await File.WriteAllTextAsync(outsideFile, "# Outside\nsecretwatchescape updated");
                    await File.WriteAllTextAsync(Path.Combine(_tempRoot, "coord.md"), "# Coord\ncoordinatedtoken");
                }
                finally
                {
                    coordinator.Release();
                }

                await WaitUntilAsync(() => engine.Search("coordinatedtoken").TotalHits == 1, timeoutMs: 4000);
                Assert.Equal(0, engine.Search("secretwatchescape").TotalHits);
                Assert.True(watcher.ReindexRuns >= 1);
            }
            finally
            {
                await watcher.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            if (Directory.Exists(outsideDir))
            {
                Directory.Delete(outsideDir, recursive: true);
            }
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
