# Changelog

All notable changes to `lexicon-search` are documented in this file.

## [0.2.0] - 2026-12-25

### Added
- **Query Parser & Exact Phrase Search (`Lexicon.Core/Query/QueryParser.cs`, `SearchEngine.cs`):**
  - Inline double-quoted exact phrase queries (`"inverted index"`, `"ritual da separacao"`) evaluated strictly against posting `Positions[]` (`pos[i+1] == pos[i] + 1`) with configurable BM25F `PhraseBoost` (default `1.6x`) and fuzzy disabled inside quotes.
  - Inline GitHub/Obsidian-style filters: `ext:` (repeatable, OR semantics), `path:` (case-insensitive relative path filter), and `-term` / `-"phrase"` exclusions with Unicode diacritic folding.
  - Full backwards compatibility with free-text queries and `--fuzzy` expansion on loose terms outside quotes.
- **Real-Time Auto-Reindexing (`Lexicon.Api/IndexWatchService.cs`):**
  - Optional `BackgroundService` backed by `FileSystemWatcher` activated via `LEXICON_WATCH=true`, `Lexicon:Watch=true`, or `--watch` with safe debouncing (`500 ms` default, `LEXICON_WATCH_DEBOUNCE_MS`).
  - Ignores VCS/build directories (`.git`, `bin`, `obj`, `node_modules`, `target`, etc.) and `.lex` index files to prevent feedback loops; updates live index thread-safely via `IncrementalIndexer` + `ReaderWriterLockSlim` with structured logs.
- **Local Search Playground (`GET /`, `Lexicon.Api/PlaygroundHtml.cs`):**
  - Self-contained, zero-dependency HTML/CSS/JS playground with real-time `/api/v1/suggest` autocomplete, example chips (`"inverted index"`, `ext:md`, `path:docs ext:md`, `bm25 -legacy`), fuzzy toggle, XSS-safe highlighted snippets, latency in `ms`, and live index stats.
- **Local CLI Installer (`scripts/install-local.sh`, `scripts/uninstall-local.sh`):**
  - No-`sudo` Release publisher installing `Lexicon.Cli` to `~/.local/share/lexicon-search/cli/` and exposing `~/.local/bin/lexicon`.
- **Documentation & Spec (`docs/GUIDE_PT_BR.md`, `specs/004-query-parser-watch-and-playground.spec.md`):**
  - Comprehensive Portuguese guide covering every algorithm, daily/Obsidian workflows, and engineering interview talking points.
  - Updated `README.md`, `docs/ARCHITECTURE.md`, `docs/BENCHMARKS.md`, OpenAPI spec (`0.2.0`), and `harness/traceability.json` (`AC-14..AC-18`).
- **Tests:** Expanded xUnit suite to 42 tests covering `QueryParser`, exact phrase matching/boost/fuzzy isolation, `ext:`/`path:`/`-term`, `IndexWatchService` debounce/filtering, and `GET /` playground.

## [0.1.0] - 2026-12-25

### Added
- **Lexicon.Core** (pure C# .NET 9, zero external NuGet dependencies):
  - `TextAnalyzer`, `Stopwords` (EN + PT-BR), and `LightStemmer` with Unicode FormD diacritic folding and code identifier splitting (`camelCase`, `PascalCase`, `snake_case`, `kebab-case`, acronyms).
  - Thread-safe `InvertedIndex` guarded by `ReaderWriterLockSlim` with `DocumentParser` (Markdown/code extraction, binary and >2 MiB filtering).
  - `Bm25Scorer` implementing Okapi BM25F (`k1=1.2`, `b=0.75`, Title `2.5x`, Headings `1.5x`, Body `1.0x`) and `SnippetGenerator` with adjacent highlight-span merging.
  - `PrefixTrie` autocomplete with bounded per-node top-16 caches (`O(L + k)` reads).
  - `LevenshteinMatcher` implementing Damerau-Levenshtein distance with `stackalloc`/`ArrayPool` buffers and trigram + length-bucket pruning.
  - `IndexSerializer` (`LEXI` v1 binary format, delta-encoded 7-bit postings, FNV-1a checksum, `IXEL` footer, atomic temp-file swap).
  - `IncrementalIndexer` skipping unchanged files via size, UTC timestamp, and FNV-1a content hash.
- **Lexicon.Cli (`lexicon`):** `index`, `search`, `suggest`, `stats`, and reproducible `bench` commands with optional `--json` output.
- **Lexicon.Api:** ASP.NET Core Minimal API with `/health`, `/openapi.json`, `/api/v1/search`, `/api/v1/suggest`, `/api/v1/stats`, and server-jailed `POST /api/v1/index` plus security headers and strict query validation.
- **Tests & CI:** 35 xUnit tests (unit, concurrency, serialization, HTTP integration), multi-stage `Dockerfile`, SDD specs, `scripts/harness-check.mjs`, and GitHub Actions workflow.
