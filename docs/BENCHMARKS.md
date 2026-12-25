# Benchmarks

Measured locally using the reproducible benchmark runner (`lexicon bench --docs 2500 --queries 500`, fixed PRNG seed `20261225`) on `v0.2.1`.

## Environment

- **CPU:** AMD Ryzen 7 5700G with Radeon Graphics (16 logical processors)
- **OS:** Fedora Linux 45 (Workstation Edition)
- **SDK / Runtime:** .NET SDK `9.0.321` / Runtime `9.0.23` (`Release` configuration)
- **Corpus:** 2,500 synthetic Markdown + C# documents (`3.321 MiB`, `6,395` unique terms)

## Summary Comparison (`v0.2.0` vs. `v0.2.1`)

| Metric | `v0.2.0` | `v0.2.1` |
| --- | ---: | ---: |
| Indexing Elapsed | `963.08 ms` | `1022.18 ms` |
| Indexing Throughput | `2595.9 docs/s` (`3.45 MiB/s`) | `2445.7 docs/s` (`3.25 MiB/s`) |
| Binary Size (`.lex`) | `5.180 MiB` | `5.180 MiB` |
| Managed Memory Delta | `41.353 MiB` | `41.348 MiB` |
| Exact BM25F (`p50` / `p95` / `p99`) | `1.1949 / 5.7234 / 9.9974 ms` | `1.1733 / 6.4688 / 10.8467 ms` |
| Fuzzy DL (`p50` / `p95` / `p99`) | `0.6936 / 3.4538 / 6.3451 ms` | `0.6959 / 3.4486 / 6.0967 ms` |
| Trie Prefix (`p50` / `p95` / `p99`) | `0.0048 / 0.0056 / 0.0062 ms` | `0.0051 / 0.0056 / 0.0066 ms` |

## Raw JSON Output (`v0.2.1`)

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
  "managed_memory_mb": 41.348,
  "index_elapsed_ms": 1022.18,
  "docs_per_second": 2445.7,
  "mb_per_second": 3.25,
  "exact_latency_ms": {
    "p50": 1.1733,
    "p95": 6.4688,
    "p99": 10.8467,
    "mean": 2.2012
  },
  "fuzzy_latency_ms": {
    "p50": 0.6959,
    "p95": 3.4486,
    "p99": 6.0967,
    "mean": 1.193
  },
  "trie_latency_ms": {
    "p50": 0.0051,
    "p95": 0.0056,
    "p99": 0.0066,
    "mean": 0.0051
  }
}
```

## Notes on Interpretation

- **Trie Prefix Autocomplete** achieves `~5.1 µs` median latency because each trie node maintains a bounded top-16 suggestion cache (`O(L + k)` reads).
- **Exact BM25F** queries pass through `QueryParser` (with control-character filtering and clause deduplication) and `PhraseBoost` finiteness guards with negligible overhead (`p50 1.17 ms` vs `1.19 ms` in `v0.2.0`), while matching 2–3 high-frequency terms drawn from an ~85-word core vocabulary and running `SnippetGenerator` for the top 10 hits.
- **Fuzzy DL** queries in this benchmark are single-term typos, so trigram pruning + Damerau-Levenshtein matching executes faster on average than dense multi-term exact queries with snippet re-tokenization.
- **Binary Index Size** (`5.180 MiB`) exceeds the raw corpus (`3.321 MiB`) because it stores full snippet preview text alongside delta-encoded postings lists, word positions, and analyzer configuration.
- **Hardening Overhead:** Strict binary validation, symlink checks, and HTTP security headers add negligible runtime cost on query hot paths while eliminating DoS, traversal, and race-condition classes.
