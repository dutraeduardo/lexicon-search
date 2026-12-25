using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;
using Xunit;

namespace Lexicon.Tests;

public sealed class IncrementalIndexerTests
{
    [Fact]
    public void TracksAddUpdateRemoveAndUnchanged()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"lexicon-inc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var alphaPath = Path.Combine(tempDir, "alpha.md");
            var betaPath = Path.Combine(tempDir, "beta.md");
            var binaryPath = Path.Combine(tempDir, "blob.txt");
            var ignoredDir = Path.Combine(tempDir, "node_modules");
            Directory.CreateDirectory(ignoredDir);
            var ignoredFile = Path.Combine(ignoredDir, "skip.md");

            File.WriteAllText(alphaPath, "# Alpha\nInitial inverted index content.");
            File.WriteAllText(betaPath, "# Beta\nOriginal beta document.");
            File.WriteAllBytes(binaryPath, [65, 66, 0, 67, 68]); // NUL byte => binary skipped
            File.WriteAllText(ignoredFile, "# Ignored\nShould never be indexed.");

            using var index = new InvertedIndex();
            var first = IncrementalIndexer.IndexDirectory(index, tempDir);
            Assert.Equal(2, first.Added);
            Assert.Equal(0, first.Updated);
            Assert.Equal(0, first.Removed);
            Assert.Equal(0, first.Unchanged);
            Assert.Equal(1, first.Skipped);
            Assert.Equal(2, first.TotalDocuments);

            // Second run with no changes skips everything.
            var second = IncrementalIndexer.IndexDirectory(index, tempDir);
            Assert.Equal(0, second.Added);
            Assert.Equal(0, second.Updated);
            Assert.Equal(0, second.Removed);
            Assert.Equal(2, second.Unchanged);

            // Modify beta, remove alpha, add gamma.
            File.WriteAllText(betaPath, "# Beta\nUpdated beta document with bm25 scoring.");
            File.SetLastWriteTimeUtc(betaPath, DateTime.UtcNow.AddSeconds(5));
            File.Delete(alphaPath);
            var gammaPath = Path.Combine(tempDir, "gamma.cs");
            File.WriteAllText(gammaPath, "public class FilterChainManager {}");

            var third = IncrementalIndexer.IndexDirectory(index, tempDir);
            Assert.Equal(1, third.Added);
            Assert.Equal(1, third.Updated);
            Assert.Equal(1, third.Removed);
            Assert.Equal(0, third.Unchanged);
            Assert.Equal(2, third.TotalDocuments);

            using var engine = new SearchEngine(index);
            Assert.Equal(0, engine.Search("alpha").TotalHits);
            Assert.Equal(1, engine.Search("bm25").TotalHits);
            Assert.Equal(1, engine.Search("FilterChainManager").TotalHits);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SkipsEscapingFileSymlinksAndDirectorySymlinkLoops()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"lexicon-sym-{Guid.NewGuid():N}");
        var outsideDir = Path.Combine(Path.GetTempPath(), $"lexicon-out-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(outsideDir);

        try
        {
            var safeFile = Path.Combine(tempDir, "safe.md");
            var secretFile = Path.Combine(outsideDir, "secret.md");
            File.WriteAllText(safeFile, "# Safe\nValid internal document.");
            File.WriteAllText(secretFile, "# Secret\nconfidentialescapetoken");

            var fileLink = Path.Combine(tempDir, "escape.md");
            var dirLink = Path.Combine(tempDir, "loop");
            File.CreateSymbolicLink(fileLink, secretFile);
            Directory.CreateSymbolicLink(dirLink, tempDir);

            using var index = new InvertedIndex();
            var report = IncrementalIndexer.IndexDirectory(index, tempDir);

            Assert.Equal(1, report.TotalDocuments);
            Assert.True(report.Skipped >= 1);

            using var engine = new SearchEngine(index);
            Assert.Equal(1, engine.Search("internal").TotalHits);
            Assert.Equal(0, engine.Search("confidentialescapetoken").TotalHits);

            Assert.False(DocumentParser.IsContainedInRoot(tempDir, tempDir + "2/file.md"));
            Assert.False(DocumentParser.TryParse(tempDir, secretFile, out _));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }

            if (Directory.Exists(outsideDir))
            {
                Directory.Delete(outsideDir, recursive: true);
            }
        }
    }
}
