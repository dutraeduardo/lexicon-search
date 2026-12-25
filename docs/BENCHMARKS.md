# Benchmarks

Measured locally using the reproducible benchmark runner (`lexicon bench --docs 2500 --queries 500`, fixed PRNG seed `20261225`).

## Environment

- **CPU:** AMD Ryzen 7 5700G with Radeon Graphics (16 logical processors)
- **OS:** Fedora Linux 45 (Workstation Edition)
- **SDK / Runtime:** .NET SDK `9.0.321` / Runtime `9.0.23` (`Release` configuration)
- **Corpus:** 2,500 synthetic Markdown + C# documents (`3.321 MiB`, `6,395` unique terms)

## Human-Readable Output

```text
Lexicon Search Benchmark Report
  Runtime:     .NET 9.0.23 (Fedora Linux 45 (Workstation Edition), 16 vCPU)
  Corpus:      2500 docs, 3.321 MiB, 6395 unique terms (seed=20261225)
  Indexing:    934.23 ms | 2676.0 docs/s | 3.55 MiB/s
  Binary Size: 5.180 MiB | Managed Delta: 41.333 MiB
  Queries (500 each):
    Exact BM25F: p50=1.1906 ms | p95=5.5027 ms | p99=9.9474 ms | mean=2.0519 ms
    Fuzzy DL:    p50=0.6952 ms | p95=3.2578 ms | p99=5.9673 ms | mean=1.2028 ms
    Trie Prefix: p50=0.0051 ms | p95=0.0057 ms | p99=0.0076 ms | mean=0.0051 ms
```

## Raw JSON Output

```json
{
  "schema_version": 1,
  "seed": 20261225,
  "dotnet_version": "9.0.23",
  "os_description": "Fedora Linux 45 (Workstation Edition)",
  "processor_count": 16,
  "documents": 2500,
  "unique_terms": 6395,
  "queries": 500,
  "source_size_mb": 3.321,
  "binary_index_size_mb": 5.18,
  "managed_memory_mb": 41.326,
  "index_elapsed_ms": 932.89,
  "docs_per_second": 2679.9,
  "mb_per_second": 3.56,
  "exact_latency_ms": {
    "p50": 1.1645,
    "p95": 5.4525,
    "p99": 9.2864,
    "mean": 1.9774
  },
  "fuzzy_latency_ms": {
    "p50": 0.6854,
    "p95": 3.3632,
    "p99": 6.1352,
    "mean": 1.1729
  },
  "trie_latency_ms": {
    "p50": 0.0048,
    "p95": 0.0056,
    "p99": 0.0067,
    "mean": 0.005
  }
}
```

## Notes on Interpretation

- **Trie Prefix Autocomplete** achieves ~`5 µs` median latency because each trie node maintains a bounded top-16 suggestion cache (`O(L + k)` reads).
- **Exact BM25F** queries in this benchmark contain 2–3 high-frequency terms drawn from an ~85-word core vocabulary, matching a large fraction of the 2,500 documents per query and running `SnippetGenerator` for the top 10 hits.
- **Fuzzy DL** queries in this benchmark are single-term typos, so trigram pruning + Damerau-Levenshtein matching executes faster on average than dense multi-term exact queries with snippet re-tokenization.
- **Binary Index Size** (`5.180 MiB`) exceeds the raw corpus (`3.321 MiB`) because it stores full snippet preview text alongside delta-encoded postings lists, word positions, and analyzer configuration.
