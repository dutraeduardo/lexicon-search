# lexicon-search

A high-performance, local full-text search engine built in **C# .NET 9** (Clean Architecture + CQRS + MediatR) with a **100% native Rust desktop client** (`eframe`/`egui`, zero WebView, `#![forbid(unsafe_code)]`). Implements an inverted index, **Okapi BM25F** ranked retrieval, **Prefix Trie** autocomplete, **Damerau-Levenshtein** fuzzy query expansion, atomic versioned binary persistence, incremental indexing, a CLI (`lexicon`), and a hardened ASP.NET Core Minimal API.

No Lucene.NET. No Elasticsearch. No NLP packages. Every core data structure and ranking algorithm is built from scratch in `Lexicon.Core` with **zero external NuGet dependencies**.

## Architecture

```text
  lexicon-desktop (Rust egui/eframe) --+
  CLI (lexicon) -----------------------+--> Lexicon.Api (Minimal API, Rate Limiter, CSP)
                                       |         |  ISender (MediatR)
                                       |         v
                                       |    Lexicon.Application (CQRS, FluentValidation)
                                       |         |  Ports & Adapters
                                       |         v
                                       |    Lexicon.Infrastructure (Store, SafeFileReader, Watcher)
                                       |         |
                                       v         v
                                    Lexicon.Core (ZERO NuGet deps)
                                    - SearchEngine / QueryParser
                                    - InvertedIndex (ReaderWriterLockSlim)
                                    - Okapi BM25F & SnippetGenerator
                                    - PrefixTrie (top-16 cache)
                                    - Trigram + Damerau-Levenshtein
                                    - IndexSerializer (LEXI v1, FNV-1a)
```

## Core Engineering Highlights

- **Unicode & Code-Aware Text Analysis (`Analysis/TextAnalyzer.cs`):** NFD decomposition removes diacritics (`configuração` matches `configuracao`), invariant lowercasing, splits `camelCase`, `PascalCase`, `XMLHttpRequest`, `snake_case`, and `kebab-case` while preserving joined forms (`FilterChainManager` indexes `filter`, `chain`, `manager`, and `filterchainmanager`).
- **Query Parser & Exact Phrase Search (`Query/QueryParser.cs`):** Supports inline exact phrases (`"inverted index"`, `"ritual da separacao"`) matched strictly against `Positions[]` (`pos[i+1] == pos[i] + 1`) with BM25F phrase boost (`1.6x`) and fuzzy disabled inside quotes, plus `ext:md`, `path:docs`, and `-term` / `-"phrase"` exclusions while keeping `--fuzzy` active on loose terms.
- **Inverted Index & Okapi BM25F (`Indexing/InvertedIndex.cs`, `Ranking/Bm25Scorer.cs`):** Thread-safe via `ReaderWriterLockSlim` (concurrent searches and suggestions never block each other or observe torn state during reindexing). Implements non-negative Okapi IDF $\ln(1 + (N - df + 0.5) / (df + 0.5))$ with per-field length normalization and boosts (`Title/Filename 2.5x`, `Headings 1.5x`, `Body 1.0x`), $k_1 = 1.2$, $b = 0.75$.
- **Contextual Snippet Generation (`Ranking/SnippetGenerator.cs`):** Sliding-window extractor picks the densest cluster of matching query terms, snaps to word boundaries, merges adjacent sub-token spans, and highlights matches (`**BM25**F`).
- **Prefix Trie Autocomplete (`Autocomplete/PrefixTrie.cs`):** Real prefix trie maintaining bounded per-node top-16 suggestion caches so `Suggest(prefix, limit)` runs in $O(L + k)$ without scanning large subtrees.
- **Damerau-Levenshtein Fuzzy Search (`Fuzzy/LevenshteinMatcher.cs`):** Optimal string alignment distance (substitution, insertion, deletion, adjacent transposition) with `stackalloc`/`ArrayPool` DP buffers, length-bucket and padded-trigram pruning, edit-distance penalties (`d=1: 0.72`, `d=2: 0.45`), and `did_you_mean` / `corrections` metadata.
- **Atomic Binary Storage & Real-Time Watcher (`Storage/`, `Lexicon.Infrastructure/`):** Versioned `.lex` format (`LEXI` header, `FormatVersion = 1`, delta-encoded 7-bit varints, FNV-1a 64-bit integrity checksum, `IXEL` footer) written atomically (`*.tmp` + flush to disk + `File.Move`). Incremental scanner skips unchanged files via `(FileSizeBytes, LastWriteUtcTicks)` and FNV-1a content hash, and the API optionally watches configured folders via `FileSystemWatcher` with a `500 ms` debounce.
- **Clean Architecture & CQRS (`Lexicon.Application/`, `Lexicon.Infrastructure/`, `Lexicon.Api/`):** Strict inward-pointing layers with **MediatR** + **FluentValidation** (`LoggingBehavior` → `ValidationBehavior` → handler), typed domain/security exceptions (`400`/`403`/`404`), and per-IP fixed-window rate limiting (`429`).
- **Native Rust Desktop Client (`desktop/` -> `lexicon-desktop`):** 100% Rust GUI built with **`eframe`/`egui` 0.31** (`glow`, `wayland`, `x11`), zero WebView, `#![forbid(unsafe_code)]`, Smart Search default mode (**Inteligente** + **Exata**, **Aproximada**, **Prefixo**), 1-click common folder shortcuts with empty-folder validation, clickable file-type chips (`Todos`, `Markdown`, `Código`, `Config`), direct actions (`Abrir arquivo`, `Abrir pasta`, `Copiar caminho`, `Copiar trecho`, double-click/`Enter`), persisted Favorites, find-inside-preview with occurrence navigation (`Anterior`/`Próxima` + auto-scroll), rolling p50 latency tracker, and global shortcuts (`Ctrl+K`, `/`, `↑`/`↓`, `Enter`, `Esc`).
- **Smart Search Default Mode (`SearchEngine.cs` `v1.2.0`):** Combines high-priority filename/path matching (`hand`, `readme`, `app.rs`), real-time prefix & substring matching (including stopword-colliding mid-word prefixes), PT-BR accent- and case-insensitive normalization (`saude` ↔ `saúde`, `configuracao` ↔ `Configuração`, `mae` ↔ `mãe`), multi-term coordination, and automatic Damerau-Levenshtein fuzzy fallback when direct matching misses.

## Measured Benchmarks (`v0.2.1`)

Host: **AMD Ryzen 7 5700G (16 threads), Fedora Linux 45, .NET SDK 9.0.321 (Runtime 9.0.23)**  
Corpus: **2,500 synthetic Markdown + C# documents (3.321 MiB, 6,395 unique terms, seed `20261225`)**

| Metric | Result |
| --- | ---: |
| Indexing Elapsed | `1022.18 ms` |
| Indexing Throughput | `2,445.7 docs/s` (`3.25 MiB/s`) |
| Binary `.lex` Size | `5.180 MiB` (includes positions + snippets) |
| Managed Memory Delta | `41.348 MiB` |
| Exact BM25F Latency (500 queries) | `p50 1.17 ms` · `p95 6.47 ms` · `p99 10.85 ms` · `mean 2.20 ms` |
| Fuzzy DL Latency (500 queries) | `p50 0.70 ms` · `p95 3.45 ms` · `p99 6.10 ms` · `mean 1.19 ms` |
| Trie Autocomplete Latency (500 queries) | `p50 0.0051 ms` · `p95 0.0056 ms` · `p99 0.0066 ms` · `mean 0.0051 ms` |

See [docs/BENCHMARKS.md](docs/BENCHMARKS.md) for raw JSON output and methodology notes, [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for complexity and binary format specifications, and [docs/GUIDE_PT_BR.md](docs/GUIDE_PT_BR.md) for the complete Portuguese guide (algorithms, Obsidian usage, and interview notes).

## Quick Start

### Install Locally (No `sudo`)

```bash
bash scripts/install-local.sh
lexicon --help
```

This publishes `Lexicon.Cli` in Release mode to `~/.local/share/lexicon-search/cli/` and installs the `~/.local/bin/lexicon` wrapper. Uninstall anytime with `bash scripts/uninstall-local.sh`.

### Build & Test

```bash
dotnet build LexiconSearch.sln -c Release
dotnet test LexiconSearch.sln -c Release
```

### CLI Usage

```bash
# Index a folder incrementally into a binary .lex file
lexicon index ./my-notes --out notes.lex --ext .md,.cs,.ts,.txt

# Exact phrase search + inline filters
lexicon search '"inverted index" ext:md path:docs -legacy' --index notes.lex --limit 10

# Typo-tolerant fuzzy search (fuzzy applies only to loose terms outside quotes)
lexicon search "levenshteinn" --index notes.lex --fuzzy

# Prefix autocomplete (Trie)
lexicon suggest "inv" --index notes.lex --limit 8

# Index statistics & JSON output
lexicon stats --index notes.lex --json

# Reproducible benchmark
lexicon bench --docs 2500 --queries 500
```

### REST API (`v1.2.0`), Live Watcher & Web Playground

```bash
# Serve read/search/reindex endpoints strictly jailed to LEXICON_ROOT_PATH
# Open http://127.0.0.1:5000/ for the self-contained HTML Search Playground
LEXICON_ROOT_PATH=/path/to/docs LEXICON_WATCH=true ASPNETCORE_URLS=http://127.0.0.1:5000 \
  dotnet run --project src/Lexicon.Api -c Release
```

Endpoints (`schema_version: 1`, hardened with strict SHA-256 `Content-Security-Policy`, `X-Frame-Options: DENY`, `Permissions-Policy`, COOP/CORP, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store` on `/api/*`, and fixed-window rate limiting via `LEXICON_RATE_LIMIT_PER_MIN`):

- `GET /` (zero-dependency HTML Search Playground with live Trie autocomplete & chips)
- `GET /health`
- `GET /openapi.json`
- `GET /api/v1/search?q=saude&limit=10&mode=smart&ext=md,markdown` (`smart` default, plus `exact`, `fuzzy`, `prefix`; optional comma-separated `ext` filter; legacy `fuzzy=true|false` supported)
- `GET /api/v1/documents?limit=50` (recently modified indexed documents)
- `GET /api/v1/suggest?prefix=inv&limit=8`
- `GET /api/v1/stats`
- `POST /api/v1/index` (reindexes **only** server-configured `RootPath` / watched folders)
- `POST /api/v1/documents` & `DELETE /api/v1/documents?path=...` (single-document incremental update, root-jailed)
- `GET /api/v1/documents/preview?path=...&max_bytes=65536` (safe text preview, blocks traversal/symlinks/binaries)
- `GET /api/v1/folders` & `PUT /api/v1/folders` (manage watched folders, rejects relative paths and system roots like `/etc`)

### Native Rust Desktop Client (`lexicon-desktop`)

```bash
# Build & test (100% Rust, eframe/egui, no WebView, #![forbid(unsafe_code)])
cd desktop
cargo test
cargo build --release

# Run (defaults to http://127.0.0.1:5000, configurable in the sidebar)
./target/release/lexicon-desktop
```

### Docker

```bash
docker build -t lexicon-search-api .
docker run --rm -p 8080:8080 -v /path/to/docs:/data:ro -e LEXICON_ROOT_PATH=/data lexicon-search-api
```

## Project Layout

```text
lexicon-search/
├── src/
│   ├── Lexicon.Core/           # Pure C# .NET 9 library (zero external NuGet packages)
│   ├── Lexicon.Application/    # Clean Architecture CQRS (MediatR, FluentValidation, Ports)
│   ├── Lexicon.Infrastructure/ # Index store, SafeFileReader, IndexWatchService, ReindexCoordinator
│   ├── Lexicon.Api/            # ASP.NET Core Minimal API, rate limiter, OpenAPI & GET / Playground
│   └── Lexicon.Cli/            # Dependency-free CLI + reproducible benchmark runner
├── desktop/                    # 100% Rust native client (lexicon-desktop, eframe/egui, no WebView)
├── tests/
│   └── Lexicon.Tests/          # 62 xUnit unit, Smart Search, CQRS, architecture, concurrency, security & HTTP tests
├── specs/                      # SDD specifications (AC-01..AC-36)
├── harness/                    # Spec-to-test traceability matrix
├── docs/                       # Architecture, benchmarks & PT-BR guide
└── scripts/                    # Local installer, uninstaller & deterministic harness check
```
