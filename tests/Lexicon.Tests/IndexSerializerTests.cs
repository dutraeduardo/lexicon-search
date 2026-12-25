using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;
using Xunit;

namespace Lexicon.Tests;

public sealed class IndexSerializerTests
{
    [Fact]
    public void SaveAndLoadPreservesRankingsAndSuggestions()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"lexicon-ser-{Guid.NewGuid():N}.lex");
        try
        {
            using var originalIndex = new InvertedIndex();
            originalIndex.RootPath = "/virtual/repo";
            originalIndex.UpsertDocument(new ParsedDocument(
                "docs/bm25.md",
                "Okapi BM25 Ranking",
                "Field Boosts",
                "BM25F boosts title and filename matches over body text while normalizing document length.",
                90,
                123456,
                101));
            originalIndex.UpsertDocument(new ParsedDocument(
                "src/trie.cs",
                "PrefixTrie",
                "Autocomplete",
                "PrefixTrie stores global term frequency and returns top-K suggestions quickly.",
                78,
                223456,
                202));

            IndexSerializer.Save(originalIndex, tempFile);
            Assert.True(File.Exists(tempFile));

            using var loadedIndex = IndexSerializer.Load(tempFile);
            using var originalEngine = new SearchEngine(originalIndex);
            using var loadedEngine = new SearchEngine(loadedIndex);

            var origStats = originalIndex.GetStats();
            var loadStats = loadedIndex.GetStats();
            Assert.Equal(origStats.TotalDocuments, loadStats.TotalDocuments);
            Assert.Equal(origStats.UniqueTerms, loadStats.UniqueTerms);
            Assert.Equal(origStats.RootPath, loadStats.RootPath);

            var origSearch = originalEngine.Search("bm25 title", new SearchOptions { Fuzzy = true });
            var loadSearch = loadedEngine.Search("bm25 title", new SearchOptions { Fuzzy = true });
            Assert.Equal(origSearch.TotalHits, loadSearch.TotalHits);
            Assert.Equal(
                origSearch.Hits.Select(h => (h.Path, h.Score, h.Snippet)).ToArray(),
                loadSearch.Hits.Select(h => (h.Path, h.Score, h.Snippet)).ToArray());

            var origSuggest = originalEngine.Suggest("pre", 5);
            var loadSuggest = loadedEngine.Suggest("pre", 5);
            Assert.Equal(
                origSuggest.Suggestions.Select(s => (s.Term, s.Frequency)).ToArray(),
                loadSuggest.Suggestions.Select(s => (s.Term, s.Frequency)).ToArray());
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void CorruptIndexFileThrowsInvalidDataException()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"lexicon-bad-{Guid.NewGuid():N}.lex");
        try
        {
            File.WriteAllBytes(tempFile, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20]);
            Assert.Throws<InvalidDataException>(() => IndexSerializer.Load(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void RejectsMalformedCountsDeltasUnknownDocIdsAndTrailingBytes()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"lexicon-malformed-{Guid.NewGuid():N}.lex");
        try
        {
            // 1. Valid checksum, negative docCount.
            WriteSignedLexFile(tempFile, writer =>
            {
                writer.Write(0L); // totalBytesIndexed
                writer.Write(0L); // lastIndexedTicks
                writer.Write(true);
                writer.Write(false);
                writer.Write(true);
                writer.Write(1);
                writer.Write("/root");
                writer.Write(-1); // invalid negative docCount
            });
            Assert.Throws<InvalidDataException>(() => IndexSerializer.Load(tempFile));

            // 2. Valid checksum, posting references unknown DocId.
            WriteSignedLexFile(tempFile, writer =>
            {
                WriteHeaderBody(writer, docCount: 1);
                writer.Write7BitEncodedInt(1); // docId
                writer.Write("a.md");
                writer.Write("Title");
                writer.Write("Snippet");
                writer.Write7BitEncodedInt(1);
                writer.Write7BitEncodedInt(0);
                writer.Write7BitEncodedInt(1);
                writer.Write(10L);
                writer.Write(1L);
                writer.Write(1UL);

                writer.Write(1); // termCount
                writer.Write("alpha");
                writer.Write7BitEncodedInt(1);
                writer.Write7BitEncodedInt(1);
                writer.Write7BitEncodedInt(99); // unknown docId delta
                writer.Write7BitEncodedInt(1);
                writer.Write7BitEncodedInt(0);
                writer.Write7BitEncodedInt(0);
                writer.Write7BitEncodedInt(0);
            });
            Assert.Throws<InvalidDataException>(() => IndexSerializer.Load(tempFile));

            // 3. Valid checksum, trailing unconsumed bytes inside payload.
            WriteSignedLexFile(tempFile, writer =>
            {
                WriteHeaderBody(writer, docCount: 0);
                writer.Write(0); // termCount
                writer.Write((byte)0xFF); // unexpected trailing byte
            });
            Assert.Throws<InvalidDataException>(() => IndexSerializer.Load(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    private static void WriteHeaderBody(BinaryWriter writer, int docCount)
    {
        writer.Write(0L);
        writer.Write(0L);
        writer.Write(true);
        writer.Write(false);
        writer.Write(true);
        writer.Write(1);
        writer.Write("/root");
        writer.Write(docCount);
    }

    private static void WriteSignedLexFile(string path, Action<BinaryWriter> writePayload)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write("LEXI"u8);
        writer.Write(IndexSerializer.FormatVersion);
        writePayload(writer);
        writer.Flush();
        var body = ms.ToArray();
        var checksum = HashUtility.Fnv1a64(body);
        writer.Write(checksum);
        writer.Write("IXEL"u8);
        writer.Flush();
        File.WriteAllBytes(path, ms.ToArray());
    }
}
