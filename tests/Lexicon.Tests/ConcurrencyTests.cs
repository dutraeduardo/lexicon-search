using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Xunit;

namespace Lexicon.Tests;

public sealed class ConcurrencyTests
{
    [Fact]
    public async Task ConcurrentReadersDuringReindexingDoNotThrow()
    {
        using var engine = new SearchEngine();
        for (var i = 0; i < 40; i++)
        {
            engine.Index.UpsertDocument(new ParsedDocument(
                $"docs/init-{i}.md",
                $"Document {i} BM25",
                "Architecture",
                $"Inverted index concurrency test document {i} with trie autocomplete and fuzzy levenshtein search.",
                100,
                i,
                (ulong)i));
        }

        using var cts = new CancellationTokenSource();
        var writerTask = Task.Run(() =>
        {
            for (var round = 0; round < 120; round++)
            {
                var docId = round % 40;
                engine.Index.UpsertDocument(new ParsedDocument(
                    $"docs/init-{docId}.md",
                    $"Document {docId} Round {round}",
                    "Updated Heading",
                    $"Updated inverted index entry {round} with FilterChainManager and bm25 ranking.",
                    82,
                    round + 100,
                    (ulong)(round + 100)));

                if (round % 10 == 0)
                {
                    engine.Index.RemoveDocument($"docs/temp-{round}.md");
                }
            }
        });

        var readerTasks = Enumerable.Range(0, 16).Select(readerId => Task.Run(() =>
        {
            var queries = new[] { "bm25", "inverted index", "levenshtin", "FilterChainManager" };
            var prefixes = new[] { "in", "bm", "tr", "fi" };

            for (var i = 0; i < 150; i++)
            {
                var q = queries[(readerId + i) % queries.Length];
                var search = engine.Search(q, new SearchOptions { Limit = 5, Fuzzy = i % 2 == 0 });
                Assert.NotNull(search.Hits);

                var suggest = engine.Suggest(prefixes[(readerId + i) % prefixes.Length], 6);
                Assert.NotNull(suggest.Suggestions);
            }
        })).ToArray();

        await Task.WhenAll(readerTasks.Append(writerTask));
        cts.Cancel();

        var finalStats = engine.Index.GetStats();
        Assert.Equal(40, finalStats.TotalDocuments);
    }
}
