# Benchmarks

Measured locally using the reproducible benchmark runner (`lexicon bench --docs 2500 --queries 500`, fixed PRNG seed `20261225`) on `v0.2.0`.

## Environment

- **CPU:** AMD Ryzen 7 5700G with Radeon Graphics (16 logical processors)
- **OS:** Fedora Linux 45 (Workstation Edition)
- **SDK / Runtime:** .NET SDK `9.0.321` / Runtime `9.0.23` (`Release` configuration)
- **Corpus:** 2,500 synthetic Markdown + C# documents (`3.321 MiB`, `6,395` unique terms)

## Human-Readable Output (`v0.2.0`)

```text
Lexicon Search Benchmark Report
  Runtime:     .NET 9.0.23 (Fedora Linux 45 (Workstation Edition), 16 vCPU)
  Corpus:      2500 docs, 3.321 MiB, 6395 unique terms (seed=20261225)
  Indexing:    963.08 ms | 2595.9 docs/s | 3.45 MiB/s
  Binary Size: 5.180 MiB | Managed Delta: 41.353 MiB
  Queries (500 each):
    Exact BM25F: p50=1.1949 ms | p95=5.7234 ms | p99=9.9974 ms | mean=2.0520 ms
    Fuzzy DL:    p50=0.6936 ms | p95=3.4538 ms | p99=6.3451 ms | mean=1.1943 ms
    Trie Prefix: p50=0.0048 ms | p95=0.0056 ms | p99=0.0062 ms | mean=0.0050 ms
```

## Raw JSON Output (`v0.2.0`)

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
  "managed_memory_mb": 41.346,
  "index_elapsed_ms": 942.15,
  "docs_per_second": 2653.5,
  "mb_per_second": 3.53,
  "exact_latency_ms": {
    "p50": 1.2091,
    "p95": 5.6624,
    "p99": 9.2362,
    "mean": 2.0471
  },
  "fuzzy_latency_ms": {
    "p50": 0.6991,
    "p95": 3.6701,
    "p99": 6.3303,
    "mean": 1.199
  },
  "trie_latency_ms": {
    "p50": 0.0048,
    "p95": 0.0055,
    "p99": 0.0062,
    "mean": 0.0049
  }
}
```

## Notes on Interpretation

- **Trie Prefix Autocomplete** achieves `~4.8 µs` median latency because each trie node maintains a bounded top-16 suggestion cache (`O(L + k)` reads).
- **Exact BM25F** queries in this benchmark now pass through `QueryParser` with virtually zero overhead compared to `v0.1.0` (`p50 1.19 ms` vs `1.19 ms`), while matching 2–3 high-frequency terms drawn from an ~85-word core vocabulary and running `SnippetGenerator` for the top 10 hits.
- **Fuzzy DL** queries in this benchmark are single-term typos, so trigram pruning + Damerau-Levenshtein matching executes faster on average than dense multi-term exact queries with snippet re-tokenization.
- **Binary Index Size** (`5.180 MiB`) exceeds the raw corpus (`3.321 MiB`) because it stores full snippet preview text alongside delta-encoded postings lists, word positions, and analyzer configuration.
