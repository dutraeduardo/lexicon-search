using System.Diagnostics;
using System.Text;
using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;

namespace Lexicon.Cli;

/// <summary>
/// Reproducible synthetic benchmark runner measuring indexing throughput, index size,
/// memory footprint, and exact / fuzzy / Trie autocomplete latency percentiles.
/// </summary>
public static class BenchmarkRunner
{
    private const int DefaultSeed = 20261225;

    private static readonly string[] Vocabulary =
    [
        "inverted", "index", "bm25", "ranking", "scoring", "postings", "trie", "autocomplete",
        "levenshtein", "damerau", "fuzzy", "trigram", "tokenizer", "analyzer", "unicode",
        "diacritics", "configuracao", "normalizacao", "busca", "semantica", "stemmer", "stopwords",
        "concurrency", "reader", "writer", "lock", "snapshot", "incremental", "serializer",
        "atomic", "checksum", "pipeline", "scheduler", "latency", "throughput", "benchmark",
        "telemetry", "metrics", "storage", "binary", "delta", "compression", "snippet",
        "highlight", "context", "window", "heading", "metadata", "document", "parser",
        "FilterChainManager", "QueryPlannerService", "InvertedIndexStore", "PostingListWriter",
        "http_connection_pool", "token_bucket_limiter", "zero-copy-reader", "async-checkpoint",
        "elasticsearch", "algorithm", "architecture", "distributed", "replication", "partition",
        "sharding", "consistency", "durability", "observability", "profiling", "allocation",
        "vectorization", "cache", "locality", "prefetch", "memory", "footprint", "gc",
        "dotnet", "csharp", "compiler", "runtime", "minimal", "api", "openapi", "healthcheck"
    ];

    private static readonly string[] ExactQueryPool =
    [
        "inverted index",
        "bm25 ranking",
        "FilterChainManager",
        "configuracao busca",
        "atomic checksum serializer",
        "trie autocomplete",
        "token_bucket_limiter",
        "reader writer lock concurrency",
        "unicode diacritics normalizacao",
        "delta compression postings",
        "snippet highlight window",
        "incremental parser metadata",
        "zero-copy-reader pipeline",
        "dotnet csharp runtime",
        "latency throughput benchmark"
    ];

    private static readonly string[] FuzzyQueryPool =
    [
        "levenshtin",
        "invertd",
        "autocmplete",
        "concurency",
        "serialzer",
        "toknizer",
        "benchmrk",
        "configurcao",
        "algorthm",
        "archtecture",
        "normlizacao",
        "compresson"
    ];

    private static readonly string[] PrefixPool =
    [
        "in", "inv", "bm", "tr", "le", "co", "se", "to", "pr", "ca", "fi", "no", "au", "de", "be"
    ];

    /// <summary>
    /// Executes the synthetic benchmark suite and returns structured metrics.
    /// </summary>
    /// <param name="docCount">Number of synthetic documents to generate (clamped to <c>100..50000</c>).</param>
    /// <param name="queryCount">Number of queries per benchmark workload (clamped to <c>50..10000</c>).</param>
    /// <returns>Measured throughput, memory, binary size, and latency percentile report.</returns>
    public static BenchmarkReport Run(int docCount, int queryCount)
    {
        docCount = Math.Clamp(docCount, 100, 50000);
        queryCount = Math.Clamp(queryCount, 50, 10000);

        var rng = new Random(DefaultSeed);
        var docs = GenerateCorpus(docCount, rng);
        var totalSourceBytes = docs.Sum(static d => d.FileSizeBytes);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var memBefore = GC.GetTotalMemory(forceFullCollection: true);

        using var engine = new SearchEngine();
        var indexStart = Stopwatch.GetTimestamp();
        foreach (var doc in docs)
        {
            engine.Index.UpsertDocument(doc);
        }

        var indexElapsedMs = Stopwatch.GetElapsedTime(indexStart).TotalMilliseconds;
        var memAfter = GC.GetTotalMemory(forceFullCollection: false);
        var stats = engine.Index.GetStats();

        var tempIndexPath = Path.Combine(Path.GetTempPath(), $"lexicon-bench-{Guid.NewGuid():N}.lex");
        long binarySizeBytes;
        try
        {
            IndexSerializer.Save(engine.Index, tempIndexPath);
            binarySizeBytes = new FileInfo(tempIndexPath).Length;
        }
        finally
        {
            if (File.Exists(tempIndexPath))
            {
                File.Delete(tempIndexPath);
            }
        }

        // Warm-up passes to exclude JIT compilation from latency percentiles.
        for (var i = 0; i < 20; i++)
        {
            _ = engine.Search(ExactQueryPool[i % ExactQueryPool.Length], new SearchOptions { Limit = 10, Fuzzy = false });
            _ = engine.Search(FuzzyQueryPool[i % FuzzyQueryPool.Length], new SearchOptions { Limit = 10, Fuzzy = true });
            _ = engine.Suggest(PrefixPool[i % PrefixPool.Length], 8);
        }

        var exactLatencies = MeasureExact(engine, queryCount);
        var fuzzyLatencies = MeasureFuzzy(engine, queryCount);
        var trieLatencies = MeasureTrie(engine, queryCount);

        var seconds = Math.Max(0.0001, indexElapsedMs / 1000.0);
        var docsPerSec = docCount / seconds;
        var mbPerSec = (totalSourceBytes / (1024.0 * 1024.0)) / seconds;

        return new BenchmarkReport(
            SchemaVersion: 1,
            Seed: DefaultSeed,
            DotnetVersion: Environment.Version.ToString(),
            OsDescription: System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            ProcessorCount: Environment.ProcessorCount,
            Documents: docCount,
            UniqueTerms: stats.UniqueTerms,
            Queries: queryCount,
            SourceSizeMb: Math.Round(totalSourceBytes / (1024.0 * 1024.0), 3),
            BinaryIndexSizeMb: Math.Round(binarySizeBytes / (1024.0 * 1024.0), 3),
            ManagedMemoryMb: Math.Round(Math.Max(0, memAfter - memBefore) / (1024.0 * 1024.0), 3),
            IndexElapsedMs: Math.Round(indexElapsedMs, 2),
            DocsPerSecond: Math.Round(docsPerSec, 1),
            MbPerSecond: Math.Round(mbPerSec, 2),
            ExactLatencyMs: ComputeStats(exactLatencies),
            FuzzyLatencyMs: ComputeStats(fuzzyLatencies),
            TrieLatencyMs: ComputeStats(trieLatencies));
    }

    private static List<ParsedDocument> GenerateCorpus(int count, Random rng)
    {
        var docs = new List<ParsedDocument>(count);
        var sb = new StringBuilder(1024);

        for (var i = 0; i < count; i++)
        {
            var isMarkdown = i % 2 == 0;
            var ext = isMarkdown ? ".md" : ".cs";
            var topicA = Vocabulary[rng.Next(Vocabulary.Length)];
            var topicB = Vocabulary[rng.Next(Vocabulary.Length)];
            var topicC = Vocabulary[rng.Next(Vocabulary.Length)];
            var relPath = $"corpus/part-{i / 250:D2}/doc-{i:D5}-{topicA.ToLowerInvariant()}{ext}";

            sb.Clear();
            string title;
            string headings;
            if (isMarkdown)
            {
                title = $"{topicA} {topicB} Engineering Note {i}";
                headings = $"Overview of {topicC} Architecture and {topicA} Tradeoffs";
                sb.Append("# ").AppendLine(title);
                sb.AppendLine();
                sb.Append("## ").AppendLine(headings);
            }
            else
            {
                title = $"{topicA}{i}";
                headings = $"{relPath.Replace('/', ' ')} {topicB} {topicC}";
                sb.Append("namespace Lexicon.Sample.").Append(topicA).AppendLine(";");
                sb.Append("public sealed class ").Append(topicA).Append("Handler").Append(i).AppendLine(" {");
            }

            var wordCount = rng.Next(90, 170);
            for (var w = 0; w < wordCount; w++)
            {
                if (w > 0 && w % 18 == 0)
                {
                    sb.AppendLine();
                }

                sb.Append(Vocabulary[rng.Next(Vocabulary.Length)]).Append(' ');
            }

            if (!isMarkdown)
            {
                sb.AppendLine("\n}");
            }

            var body = sb.ToString();
            var bytes = Encoding.UTF8.GetByteCount(body);
            docs.Add(new ParsedDocument(relPath, title, headings, body, bytes, i, (ulong)i));
        }

        return docs;
    }

    private static double[] MeasureExact(SearchEngine engine, int count)
    {
        var samples = new double[count];
        for (var i = 0; i < count; i++)
        {
            var q = ExactQueryPool[i % ExactQueryPool.Length];
            var ts = Stopwatch.GetTimestamp();
            _ = engine.Search(q, new SearchOptions { Limit = 10, Fuzzy = false });
            samples[i] = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
        }

        return samples;
    }

    private static double[] MeasureFuzzy(SearchEngine engine, int count)
    {
        var samples = new double[count];
        for (var i = 0; i < count; i++)
        {
            var q = FuzzyQueryPool[i % FuzzyQueryPool.Length];
            var ts = Stopwatch.GetTimestamp();
            _ = engine.Search(q, new SearchOptions { Limit = 10, Fuzzy = true });
            samples[i] = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
        }

        return samples;
    }

    private static double[] MeasureTrie(SearchEngine engine, int count)
    {
        var samples = new double[count];
        for (var i = 0; i < count; i++)
        {
            var prefix = PrefixPool[i % PrefixPool.Length];
            var ts = Stopwatch.GetTimestamp();
            _ = engine.Suggest(prefix, 8);
            samples[i] = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
        }

        return samples;
    }

    private static LatencyStats ComputeStats(double[] samples)
    {
        Array.Sort(samples);
        var mean = samples.Average();
        return new LatencyStats(
            P50: Math.Round(Percentile(samples, 0.50), 4),
            P95: Math.Round(Percentile(samples, 0.95), 4),
            P99: Math.Round(Percentile(samples, 0.99), 4),
            Mean: Math.Round(mean, 4));
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0)
        {
            return 0.0;
        }

        var idx = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(idx, 0, sorted.Length - 1)];
    }
}

/// <summary>
/// Percentile latency summary in milliseconds.
/// </summary>
/// <param name="P50">Median (50th percentile) latency in milliseconds.</param>
/// <param name="P95">95th percentile latency in milliseconds.</param>
/// <param name="P99">99th percentile latency in milliseconds.</param>
/// <param name="Mean">Arithmetic mean latency in milliseconds.</param>
public sealed record LatencyStats(double P50, double P95, double P99, double Mean);

/// <summary>
/// Structured output produced by <c>lexicon bench</c>.
/// </summary>
/// <param name="SchemaVersion">JSON schema version emitted by the report.</param>
/// <param name="Seed">Fixed PRNG seed used to generate the synthetic corpus.</param>
/// <param name="DotnetVersion">.NET runtime version string.</param>
/// <param name="OsDescription">Operating system description.</param>
/// <param name="ProcessorCount">Logical processor count on the host.</param>
/// <param name="Documents">Number of indexed synthetic documents.</param>
/// <param name="UniqueTerms">Number of unique vocabulary terms indexed.</param>
/// <param name="Queries">Number of queries executed per latency workload.</param>
/// <param name="SourceSizeMb">Total raw corpus size in MiB.</param>
/// <param name="BinaryIndexSizeMb">Serialized <c>.lex</c> index size in MiB.</param>
/// <param name="ManagedMemoryMb">Managed heap delta after indexing in MiB.</param>
/// <param name="IndexElapsedMs">Total indexing duration in milliseconds.</param>
/// <param name="DocsPerSecond">Measured indexing throughput in documents per second.</param>
/// <param name="MbPerSecond">Measured indexing throughput in MiB per second.</param>
/// <param name="ExactLatencyMs">Latency statistics for exact BM25F queries.</param>
/// <param name="FuzzyLatencyMs">Latency statistics for Damerau-Levenshtein fuzzy queries.</param>
/// <param name="TrieLatencyMs">Latency statistics for prefix Trie autocomplete queries.</param>
public sealed record BenchmarkReport(
    int SchemaVersion,
    int Seed,
    string DotnetVersion,
    string OsDescription,
    int ProcessorCount,
    int Documents,
    int UniqueTerms,
    int Queries,
    double SourceSizeMb,
    double BinaryIndexSizeMb,
    double ManagedMemoryMb,
    double IndexElapsedMs,
    double DocsPerSecond,
    double MbPerSecond,
    LatencyStats ExactLatencyMs,
    LatencyStats FuzzyLatencyMs,
    LatencyStats TrieLatencyMs);
