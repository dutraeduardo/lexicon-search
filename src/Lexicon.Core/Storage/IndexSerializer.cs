using System.Text;
using Lexicon.Core.Analysis;
using Lexicon.Core.Indexing;

namespace Lexicon.Core.Storage;

/// <summary>
/// Persists and restores <see cref="InvertedIndex"/> state using a custom versioned binary format
/// (<c>LEXI</c> magic header, format version 1, delta-encoded postings, FNV-1a integrity checksum,
/// and <c>IXEL</c> end marker). Writes are strictly atomic via temp file + flush + replace.
/// </summary>
public static class IndexSerializer
{
    /// <summary>
    /// Binary format version written and accepted by this serializer.
    /// </summary>
    public const int FormatVersion = 1;

    private static ReadOnlySpan<byte> MagicHeader => "LEXI"u8;
    private static ReadOnlySpan<byte> MagicFooter => "IXEL"u8;

    /// <summary>
    /// Atomically serializes the given index to <paramref name="filePath"/>.
    /// </summary>
    /// <param name="index">Index to save.</param>
    /// <param name="filePath">Destination <c>.lex</c> path.</param>
    public static void Save(InvertedIndex index, string filePath)
    {
        ArgumentNullException.ThrowIfNull(index);
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Index file path must not be empty.", nameof(filePath));
        }

        var fullPath = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        byte[] payload;
        using (var ms = new MemoryStream())
        using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            index.ReadLocked(view =>
            {
                writer.Write(MagicHeader);
                writer.Write(FormatVersion);
                writer.Write(view.TotalBytesIndexed);
                writer.Write(view.LastIndexedUtc.UtcTicks);

                var opts = view.Analyzer.Options;
                writer.Write(opts.RemoveStopwords);
                writer.Write(opts.EnableStemming);
                writer.Write(opts.IncludeJoinedIdentifiers);
                writer.Write(opts.MinTokenLength);
                writer.Write(view.RootPath);

                // Documents section
                writer.Write(view.Documents.Count);
                foreach (var doc in view.Documents.Values.OrderBy(static d => d.DocId))
                {
                    writer.Write7BitEncodedInt(doc.DocId);
                    writer.Write(doc.RelativePath);
                    writer.Write(doc.Title);
                    writer.Write(doc.SnippetText);
                    writer.Write7BitEncodedInt(doc.TitleLength);
                    writer.Write7BitEncodedInt(doc.HeadingLength);
                    writer.Write7BitEncodedInt(doc.BodyLength);
                    writer.Write(doc.FileSizeBytes);
                    writer.Write(doc.LastWriteUtcTicks);
                    writer.Write(doc.ContentHash);
                }

                // Vocabulary & delta-encoded postings section
                writer.Write(view.Postings.Count);
                foreach (var (term, entries) in view.Postings.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
                {
                    writer.Write(term);
                    writer.Write7BitEncodedInt(view.TermGlobalFreq.TryGetValue(term, out var gf) ? gf : 0);
                    writer.Write7BitEncodedInt(entries.Count);

                    var prevDocId = 0;
                    foreach (var entry in entries)
                    {
                        writer.Write7BitEncodedInt(entry.DocId - prevDocId);
                        prevDocId = entry.DocId;

                        writer.Write7BitEncodedInt(entry.TitleTf);
                        writer.Write7BitEncodedInt(entry.HeadingTf);
                        writer.Write7BitEncodedInt(entry.BodyTf);
                        writer.Write7BitEncodedInt(entry.Positions.Length);

                        var prevPos = 0;
                        foreach (var pos in entry.Positions)
                        {
                            writer.Write7BitEncodedInt(pos - prevPos);
                            prevPos = pos;
                        }
                    }
                }

                writer.Flush();
                return true;
            });

            var bodyBytes = ms.ToArray();
            var checksum = HashUtility.Fnv1a64(bodyBytes);
            writer.Write(checksum);
            writer.Write(MagicFooter);
            writer.Flush();
            payload = ms.ToArray();
        }

        var tmpPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            {
                fs.Write(payload);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tmpPath, fullPath, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(tmpPath);
            throw;
        }
    }

    /// <summary>
    /// Validates and loads an <see cref="InvertedIndex"/> from a binary <c>.lex</c> file.
    /// </summary>
    /// <param name="filePath">Source <c>.lex</c> path.</param>
    /// <returns>Hydrated <see cref="InvertedIndex"/> instance.</returns>
    /// <exception cref="FileNotFoundException">Thrown when <paramref name="filePath"/> does not exist.</exception>
    /// <exception cref="InvalidDataException">Thrown when header, version, checksum, or payload is invalid.</exception>
    public static InvertedIndex Load(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Index file path must not be empty.", nameof(filePath));
        }

        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Index file not found: {fullPath}", fullPath);
        }

        var raw = File.ReadAllBytes(fullPath);
        const int trailerLength = sizeof(ulong) + 4; // checksum + "IXEL"
        if (raw.Length < 4 + sizeof(int) + trailerLength)
        {
            throw new InvalidDataException("Index file is truncated or too small.");
        }

        if (!raw.AsSpan(0, 4).SequenceEqual(MagicHeader))
        {
            throw new InvalidDataException("Invalid index file header (expected LEXI magic bytes).");
        }

        if (!raw.AsSpan(raw.Length - 4, 4).SequenceEqual(MagicFooter))
        {
            throw new InvalidDataException("Invalid index file trailer (expected IXEL magic bytes).");
        }

        var bodyLength = raw.Length - trailerLength;
        var expectedChecksum = BitConverter.ToUInt64(raw.AsSpan(bodyLength, sizeof(ulong)));
        var actualChecksum = HashUtility.Fnv1a64(raw.AsSpan(0, bodyLength));
        if (expectedChecksum != actualChecksum)
        {
            throw new InvalidDataException("Index file checksum verification failed.");
        }

        try
        {
            using var ms = new MemoryStream(raw, 0, bodyLength, writable: false);
            using var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);

            _ = reader.ReadBytes(4); // LEXI
            var version = reader.ReadInt32();
            if (version != FormatVersion)
            {
                throw new InvalidDataException($"Unsupported index format version {version}; expected {FormatVersion}.");
            }

            var totalBytesIndexed = reader.ReadInt64();
            var lastIndexedTicks = reader.ReadInt64();
            var lastIndexedUtc = new DateTimeOffset(Math.Clamp(lastIndexedTicks, DateTimeOffset.MinValue.UtcTicks, DateTimeOffset.MaxValue.UtcTicks), TimeSpan.Zero);

            var analyzerOptions = new AnalyzerOptions
            {
                RemoveStopwords = reader.ReadBoolean(),
                EnableStemming = reader.ReadBoolean(),
                IncludeJoinedIdentifiers = reader.ReadBoolean(),
                MinTokenLength = Math.Max(1, reader.ReadInt32())
            };

            var rootPath = reader.ReadString();

            var docCount = reader.ReadInt32();
            if (docCount < 0)
            {
                throw new InvalidDataException("Negative document count in index file.");
            }

            var documents = new List<DocumentRecord>(docCount);
            for (var i = 0; i < docCount; i++)
            {
                var docId = reader.Read7BitEncodedInt();
                var relativePath = reader.ReadString();
                var title = reader.ReadString();
                var snippetText = reader.ReadString();
                var titleLength = reader.Read7BitEncodedInt();
                var headingLength = reader.Read7BitEncodedInt();
                var bodyLengthField = reader.Read7BitEncodedInt();
                var fileSizeBytes = reader.ReadInt64();
                var lastWriteTicks = reader.ReadInt64();
                var contentHash = reader.ReadUInt64();

                documents.Add(new DocumentRecord(
                    docId,
                    relativePath,
                    title,
                    snippetText,
                    titleLength,
                    headingLength,
                    bodyLengthField,
                    fileSizeBytes,
                    lastWriteTicks,
                    contentHash));
            }

            var termCount = reader.ReadInt32();
            if (termCount < 0)
            {
                throw new InvalidDataException("Negative vocabulary count in index file.");
            }

            var postings = new Dictionary<string, (int GlobalFreq, List<PostingEntry> Entries)>(termCount, StringComparer.Ordinal);
            for (var i = 0; i < termCount; i++)
            {
                var term = reader.ReadString();
                var globalFreq = reader.Read7BitEncodedInt();
                var postingCount = reader.Read7BitEncodedInt();
                var entries = new List<PostingEntry>(postingCount);

                var prevDocId = 0;
                for (var j = 0; j < postingCount; j++)
                {
                    var docId = prevDocId + reader.Read7BitEncodedInt();
                    prevDocId = docId;

                    var titleTf = reader.Read7BitEncodedInt();
                    var headingTf = reader.Read7BitEncodedInt();
                    var bodyTf = reader.Read7BitEncodedInt();
                    var posCount = reader.Read7BitEncodedInt();
                    var positions = posCount > 0 ? new int[posCount] : [];

                    var prevPos = 0;
                    for (var k = 0; k < posCount; k++)
                    {
                        var pos = prevPos + reader.Read7BitEncodedInt();
                        prevPos = pos;
                        positions[k] = pos;
                    }

                    entries.Add(new PostingEntry(docId, titleTf, headingTf, bodyTf, positions));
                }

                postings[term] = (globalFreq, entries);
            }

            var index = new InvertedIndex(analyzerOptions);
            index.ReplaceState(analyzerOptions, rootPath, totalBytesIndexed, lastIndexedUtc, documents, postings);
            return index;
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Unexpected end of stream while reading index file.", ex);
        }
    }

    private static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
