using System.Text.Json;
using Lexicon.Core.Indexing;
using Lexicon.Core.Search;
using Lexicon.Core.Storage;

namespace Lexicon.Cli;

/// <summary>
/// Entry point for the <c>lexicon</c> full-text search command-line tool.
/// </summary>
public static class Program
{
    private const string DefaultIndexFile = "lexicon.lex";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    /// <summary>
    /// Runs the CLI command specified in <paramref name="args"/>.
    /// </summary>
    /// <param name="args">Command-line arguments passed to the <c>lexicon</c> executable.</param>
    /// <returns>Exit code (<c>0</c> on success, <c>1</c> on usage or input error).</returns>
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage(Console.Out);
            return args.Length == 0 ? 1 : 0;
        }

        var command = args[0].ToLowerInvariant();
        var rest = args[1..];

        try
        {
            return command switch
            {
                "index" => RunIndex(rest),
                "search" => RunSearch(rest),
                "suggest" => RunSuggest(rest),
                "stats" => RunStats(rest),
                "bench" => RunBench(rest),
                _ => UnknownCommand(command)
            };
        }
        catch (Exception ex) when (ex is ArgumentException or DirectoryNotFoundException or FileNotFoundException or InvalidDataException)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int RunIndex(string[] args)
    {
        var parsed = ParseArgs(args);
        if (parsed.Positionals.Count < 1)
        {
            Console.Error.WriteLine("Error: 'index' requires a <directory> argument.");
            return 1;
        }

        var directory = parsed.Positionals[0];
        var outPath = parsed.GetOption("--out", DefaultIndexFile);
        var extRaw = parsed.GetOption("--ext", string.Empty);
        var extensions = string.IsNullOrWhiteSpace(extRaw)
            ? null
            : extRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var index = File.Exists(outPath) ? IndexSerializer.Load(outPath) : new InvertedIndex();
        using (index)
        {
            var report = IncrementalIndexer.IndexDirectory(index, directory, extensions);
            IndexSerializer.Save(index, outPath);

            if (parsed.HasFlag("--json"))
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    schema_version = 1,
                    index_path = Path.GetFullPath(outPath),
                    report.Added,
                    report.Updated,
                    report.Removed,
                    report.Unchanged,
                    report.Skipped,
                    report.TotalDocuments,
                    report.UniqueTerms,
                    report.ElapsedMs
                }, JsonOptions));
            }
            else
            {
                Console.WriteLine($"Indexed {Path.GetFullPath(directory)} -> {Path.GetFullPath(outPath)}");
                Console.WriteLine($"  Added: {report.Added} | Updated: {report.Updated} | Removed: {report.Removed} | Unchanged: {report.Unchanged} | Skipped: {report.Skipped}");
                Console.WriteLine($"  Total Docs: {report.TotalDocuments} | Unique Terms: {report.UniqueTerms} | Elapsed: {report.ElapsedMs:F2} ms");
            }
        }

        return 0;
    }

    private static int RunSearch(string[] args)
    {
        var parsed = ParseArgs(args);
        if (parsed.Positionals.Count < 1)
        {
            Console.Error.WriteLine("Error: 'search' requires a <query> argument.");
            return 1;
        }

        var query = string.Join(' ', parsed.Positionals);
        var indexPath = parsed.GetOption("--index", DefaultIndexFile);
        var limit = parsed.GetIntOption("--limit", 10, 1, 100);
        var fuzzy = parsed.HasFlag("--fuzzy");
        var asJson = parsed.HasFlag("--json");

        using var engine = new SearchEngine(IndexSerializer.Load(indexPath));
        var result = engine.Search(query, new SearchOptions { Limit = limit, Fuzzy = fuzzy });

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                schema_version = 1,
                result.Query,
                result.TotalHits,
                result.DidYouMean,
                result.Corrections,
                result.LatencyMs,
                result.Hits
            }, JsonOptions));
            return 0;
        }

        Console.WriteLine($"Query: \"{result.Query}\" — {result.TotalHits} hit(s) in {result.LatencyMs:F3} ms");
        if (result.Corrections.Count > 0)
        {
            var corr = string.Join(", ", result.Corrections.Select(c => $"{c.Original} -> {c.Corrected} (d={c.Distance})"));
            Console.WriteLine($"Fuzzy corrections: {corr}");
            if (!string.IsNullOrEmpty(result.DidYouMean))
            {
                Console.WriteLine($"Did you mean: {result.DidYouMean}");
            }
        }

        Console.WriteLine();
        for (var i = 0; i < result.Hits.Count; i++)
        {
            var hit = result.Hits[i];
            Console.WriteLine($"{i + 1}. [{hit.Score:F4}] {hit.Title} ({hit.Path})");
            if (!string.IsNullOrWhiteSpace(hit.Snippet))
            {
                Console.WriteLine($"   {hit.Snippet}");
            }
        }

        return 0;
    }

    private static int RunSuggest(string[] args)
    {
        var parsed = ParseArgs(args);
        if (parsed.Positionals.Count < 1)
        {
            Console.Error.WriteLine("Error: 'suggest' requires a <prefix> argument.");
            return 1;
        }

        var prefix = parsed.Positionals[0];
        var indexPath = parsed.GetOption("--index", DefaultIndexFile);
        var limit = parsed.GetIntOption("--limit", 8, 1, 50);
        var asJson = parsed.HasFlag("--json");

        using var engine = new SearchEngine(IndexSerializer.Load(indexPath));
        var result = engine.Suggest(prefix, limit);

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                schema_version = 1,
                result.Prefix,
                result.LatencyMs,
                result.Suggestions
            }, JsonOptions));
            return 0;
        }

        Console.WriteLine($"Prefix: \"{result.Prefix}\" — {result.Suggestions.Count} suggestion(s) in {result.LatencyMs:F3} ms");
        foreach (var item in result.Suggestions)
        {
            Console.WriteLine($"  - {item.Term} ({item.Frequency})");
        }

        return 0;
    }

    private static int RunStats(string[] args)
    {
        var parsed = ParseArgs(args);
        var indexPath = parsed.GetOption("--index", DefaultIndexFile);
        var asJson = parsed.HasFlag("--json");
        var fileSize = File.Exists(indexPath) ? new FileInfo(indexPath).Length : 0;

        using var index = IndexSerializer.Load(indexPath);
        var stats = index.GetStats();

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                schema_version = 1,
                index_path = Path.GetFullPath(indexPath),
                index_size_bytes = fileSize,
                stats.TotalDocuments,
                stats.UniqueTerms,
                stats.AvgTitleLength,
                stats.AvgHeadingLength,
                stats.AvgBodyLength,
                stats.TotalBytesIndexed,
                stats.LastIndexedUtc,
                stats.RootPath
            }, JsonOptions));
            return 0;
        }

        Console.WriteLine($"Index: {Path.GetFullPath(indexPath)} ({fileSize / 1024.0:F1} KiB)");
        Console.WriteLine($"  Root Path:        {stats.RootPath}");
        Console.WriteLine($"  Documents:        {stats.TotalDocuments}");
        Console.WriteLine($"  Unique Terms:     {stats.UniqueTerms}");
        Console.WriteLine($"  Avg Title Len:    {stats.AvgTitleLength:F2} tokens");
        Console.WriteLine($"  Avg Heading Len:  {stats.AvgHeadingLength:F2} tokens");
        Console.WriteLine($"  Avg Body Len:     {stats.AvgBodyLength:F2} tokens");
        Console.WriteLine($"  Indexed Source:   {stats.TotalBytesIndexed / (1024.0 * 1024.0):F2} MiB");
        Console.WriteLine($"  Last Indexed UTC: {stats.LastIndexedUtc:O}");
        return 0;
    }

    private static int RunBench(string[] args)
    {
        var parsed = ParseArgs(args);
        var docs = parsed.GetIntOption("--docs", 2500, 100, 50000);
        var queries = parsed.GetIntOption("--queries", 500, 50, 10000);
        var asJson = parsed.HasFlag("--json");

        var report = BenchmarkRunner.Run(docs, queries);

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            return 0;
        }

        Console.WriteLine("Lexicon Search Benchmark Report");
        Console.WriteLine($"  Runtime:     .NET {report.DotnetVersion} ({report.OsDescription}, {report.ProcessorCount} vCPU)");
        Console.WriteLine($"  Corpus:      {report.Documents} docs, {report.SourceSizeMb:F3} MiB, {report.UniqueTerms} unique terms (seed={report.Seed})");
        Console.WriteLine($"  Indexing:    {report.IndexElapsedMs:F2} ms | {report.DocsPerSecond:F1} docs/s | {report.MbPerSecond:F2} MiB/s");
        Console.WriteLine($"  Binary Size: {report.BinaryIndexSizeMb:F3} MiB | Managed Delta: {report.ManagedMemoryMb:F3} MiB");
        Console.WriteLine($"  Queries ({report.Queries} each):");
        Console.WriteLine($"    Exact BM25F: p50={report.ExactLatencyMs.P50:F4} ms | p95={report.ExactLatencyMs.P95:F4} ms | p99={report.ExactLatencyMs.P99:F4} ms | mean={report.ExactLatencyMs.Mean:F4} ms");
        Console.WriteLine($"    Fuzzy DL:    p50={report.FuzzyLatencyMs.P50:F4} ms | p95={report.FuzzyLatencyMs.P95:F4} ms | p99={report.FuzzyLatencyMs.P99:F4} ms | mean={report.FuzzyLatencyMs.Mean:F4} ms");
        Console.WriteLine($"    Trie Prefix: p50={report.TrieLatencyMs.P50:F4} ms | p95={report.TrieLatencyMs.P95:F4} ms | p99={report.TrieLatencyMs.P99:F4} ms | mean={report.TrieLatencyMs.Mean:F4} ms");
        return 0;
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Error: Unknown command '{command}'.");
        PrintUsage(Console.Error);
        return 1;
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("lexicon — Local full-text search engine (BM25F, Phrase, Trie, Damerau-Levenshtein)");
        writer.WriteLine();
        writer.WriteLine("Usage:");
        writer.WriteLine("  lexicon index <directory> [--out <file.lex>] [--ext .md,.cs,...] [--json]");
        writer.WriteLine("  lexicon search \"<query>\" [--index <file.lex>] [--limit 10] [--fuzzy] [--json]");
        writer.WriteLine("  lexicon suggest \"<prefix>\" [--index <file.lex>] [--limit 8] [--json]");
        writer.WriteLine("  lexicon stats [--index <file.lex>] [--json]");
        writer.WriteLine("  lexicon bench [--docs 2500] [--queries 500] [--json]");
        writer.WriteLine();
        writer.WriteLine("Query syntax:");
        writer.WriteLine("  \"exact phrase\"   Match adjacent terms in order (BM25F phrase boost, no fuzzy)");
        writer.WriteLine("  ext:md           Filter by file extension (repeatable, OR semantics)");
        writer.WriteLine("  path:docs        Filter by relative path segment (case-insensitive)");
        writer.WriteLine("  -term            Exclude documents containing term (or -\"exact phrase\")");
    }

    private static ParsedArgs ParseArgs(string[] args)
    {
        var positionals = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                if (token is "--fuzzy" or "--json")
                {
                    flags.Add(token);
                }
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    options[token] = args[++i];
                }
                else
                {
                    throw new ArgumentException($"Option '{token}' requires a value.");
                }
            }
            else
            {
                positionals.Add(token);
            }
        }

        return new ParsedArgs(positionals, options, flags);
    }

    private sealed record ParsedArgs(
        List<string> Positionals,
        Dictionary<string, string> Options,
        HashSet<string> Flags)
    {
        public bool HasFlag(string name) => Flags.Contains(name);

        public string GetOption(string name, string fallback) =>
            Options.TryGetValue(name, out var value) ? value : fallback;

        public int GetIntOption(string name, int fallback, int min, int max)
        {
            if (!Options.TryGetValue(name, out var raw))
            {
                return fallback;
            }

            if (!int.TryParse(raw, out var value) || value < min || value > max)
            {
                throw new ArgumentException($"Option '{name}' must be an integer between {min} and {max}.");
            }

            return value;
        }
    }
}
