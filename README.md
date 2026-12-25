# lexicon-search

A high-performance, zero-dependency local full-text search engine written in pure **C# .NET 9**. Implements an inverted index, **Okapi BM25F** ranked retrieval, **Prefix Trie** autocomplete, **Damerau-Levenshtein** fuzzy query expansion, atomic versioned binary persistence, incremental indexing, a CLI (`lexicon`), and a hardened ASP.NET Core Minimal API.

No Lucene.NET. No Elasticsearch. No NLP packages. Every core data structure and ranking algorithm is built from scratch in `Lexicon.Core`.

## Architecture

```text
                       +-----------------------------+
  CLI (lexicon) -----> |                             |
                       |        SearchEngine         |
  REST API (v1) -----> |  (Query / Suggest / Stats)  |
                       +--------------+--------------+
                                      |
                           ReaderWriterLockSlim
                       +--------------+--------------+
                       |        InvertedIndex        |
                       |  - Postings Lists (TF, Pos) |
                       |  - PrefixTrie (top-K cache) |
                       |  - Trigram + DL Matcher     |
                       |  - Document Metadata Store  |
                       +-------+-------------+-------+
                               |             |
                +--------------+             +---------------+
                v                                            v
     +--------------------+                       +--------------------+
     |    TextAnalyzer    |                       |  IndexSerializer   |
     | - Unicode FormD    |                       | - Magic: LEXI v1   |
     | - Code splitters   |                       | - Delta 7-bit ints |
     | - EN/PT stopwords  |                       | - FNV-1a checksum  |
     | - Light stemmer    |                       | - Atomic .tmp move |
     +--------------------+                       +--------------------+
```

## Core Engineering Highlights

- **Unicode & Code-Aware Text Analysis (`Analysis/TextAnalyzer.cs`):** NFD decomposition removes diacritics (`configuração` matches `configuracao`), invariant lowercasing, splits `camelCase`, `PascalCase`, `XMLHttpRequest`, `snake_case`, and `kebab-case` while preserving joined forms (`FilterChainManager` indexes `filter`, `chain`, `manager`, and `filterchainmanager`).
- **Inverted Index & Okapi BM25F (`Indexing/InvertedIndex.cs`, `Ranking/Bm25Scorer.cs`):** Thread-safe via `ReaderWriterLockSlim` (concurrent searches and suggestions never block each other or observe torn state during reindexing). Implements non-negative Okapi IDF $\ln(1 + (N - df + 0.5) / (df + 0.5))$ with per-field length normalization and boosts (`Title/Filename 2.5x`, `Headings 1.5x`, `Body 1.0x`), $k_1 = 1.2$, $b = 0.75$.
- **Contextual Snippet Generation (`Ranking/SnippetGenerator.cs`):** Sliding-window extractor picks the densest cluster of matching query terms, snaps to word boundaries, merges adjacent sub-token spans, and highlights matches (`**BM25**F`).
- **Prefix Trie Autocomplete (`Autocomplete/PrefixTrie.cs`):** Real prefix trie maintaining bounded per-node top-16 suggestion caches so `Suggest(prefix, limit)` runs in $O(L + k)$ without scanning large subtrees.
- **Damerau-Levenshtein Fuzzy Search (`Fuzzy/LevenshteinMatcher.cs`):** Optimal string alignment distance (substitution, insertion, deletion, adjacent transposition) with `stackalloc`/`ArrayPool` DP buffers, length-bucket and padded-trigram pruning, edit-distance penalties (`d=1: 0.72`, `d=2: 0.45`), and `did_you_mean` / `corrections` metadata.
- **Atomic Binary Storage & Incremental Indexing (`Storage/`):** Versioned `.lex` format (`LEXI` header, `FormatVersion = 1`, delta-encoded 7-bit varints, FNV-1a 64-bit integrity checksum, `IXEL` footer) written atomically (`*.tmp` + flush to disk + `File.Move`). Incremental scanner skips unchanged files using `(FileSizeBytes, LastWriteUtcTicks)` and falls back to FNV-1a content hashing.

## Measured Benchmarks

Host: **AMD Ryzen 7 5700G (16 threads), Fedora Linux 45, .NET SDK 9.0.321 (Runtime 9.0.23)**  
Corpus: **2,500 synthetic Markdown + C# documents (3.321 MiB, 6,395 unique terms, seed `20261225`)**

| Metric | Result |
| --- | ---: |
| Indexing Elapsed | `934.23 ms` |
| Indexing Throughput | `2,676.0 docs/s` (`3.55 MiB/s`) |
| Binary `.lex` Size | `5.180 MiB` (includes positions + snippets) |
| Managed Memory Delta | `41.333 MiB` |
| Exact BM25F Latency (500 queries) | `p50 1.19 ms` · `p95 5.50 ms` · `p99 9.95 ms` · `mean 2.05 ms` |
| Fuzzy DL Latency (500 queries) | `p50 0.70 ms` · `p95 3.26 ms` · `p99 5.97 ms` · `mean 1.20 ms` |
| Trie Autocomplete Latency (500 queries) | `p50 0.0051 ms` · `p95 0.0057 ms` · `p99 0.0076 ms` · `mean 0.0051 ms` |

See [docs/BENCHMARKS.md](docs/BENCHMARKS.md) for raw JSON output and methodology notes, and [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for complexity and binary format specifications.

## Quick Start

### Build & Test

```bash
dotnet build LexiconSearch.sln -c Release
dotnet test LexiconSearch.sln -c Release
```

### CLI Usage

```bash
# Index a folder incrementally into a binary .lex file
dotnet run --project src/Lexicon.Cli -c Release -- index ./my-notes --out notes.lex --ext .md,.cs,.ts,.txt

# Ranked exact search
dotnet run --project src/Lexicon.Cli -c Release -- search "bm25 ranking" --index notes.lex --limit 10

# Typo-tolerant fuzzy search
dotnet run --project src/Lexicon.Cli -c Release -- search "levenshteinn" --index notes.lex --fuzzy

# Prefix autocomplete (Trie)
dotnet run --project src/Lexicon.Cli -c Release -- suggest "inv" --index notes.lex --limit 8

# Index statistics & JSON output
dotnet run --project src/Lexicon.Cli -c Release -- stats --index notes.lex --json

# Reproducible benchmark
dotnet run --project src/Lexicon.Cli -c Release -- bench --docs 2500 --queries 500
```

### REST API Usage

```bash
# Serve read/search/reindex endpoints strictly jailed to LEXICON_ROOT_PATH
LEXICON_ROOT_PATH=/path/to/docs ASPNETCORE_URLS=http://127.0.0.1:5080 \
  dotnet run --project src/Lexicon.Api -c Release
```

Endpoints (`schema_version: 1`, hardened with `X-Content-Type-Options: nosniff` and `Referrer-Policy: no-referrer`):

- `GET /health`
- `GET /openapi.json`
- `GET /api/v1/search?q=bm25&limit=10&fuzzy=true`
- `GET /api/v1/suggest?prefix=inv&limit=8`
- `GET /api/v1/stats`
- `POST /api/v1/index` (reindexes **only** the server-configured `RootPath`; never accepts client paths)

### Docker

```bash
docker build -t lexicon-search-api .
docker run --rm -p 8080:8080 -v /path/to/docs:/data:ro -e LEXICON_ROOT_PATH=/data lexicon-search-api
```

## Project Layout

```text
lexicon-search/
├── src/
│   ├── Lexicon.Core/    # Pure C# .NET 9 library (zero external NuGet packages)
│   ├── Lexicon.Cli/     # Dependency-free CLI + reproducible benchmark runner
│   └── Lexicon.Api/     # ASP.NET Core Minimal API + OpenAPI 3.1 JSON
├── tests/
│   └── Lexicon.Tests/   # 35 xUnit unit, concurrency, serialization & HTTP tests
├── specs/               # SDD specifications (AC-01..AC-13)
├── harness/             # Spec-to-test traceability matrix
├── docs/                # Architecture & benchmark reports
└── scripts/             # Deterministic harness validation script
```
