# Changelog

All notable changes to `lexicon-search` are documented in this file.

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
