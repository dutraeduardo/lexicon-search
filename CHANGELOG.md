# Changelog

All notable changes to `lexicon-search` are documented in this file.

## [1.2.0] - 2026-12-26

### Added & Changed
- **Smart Search Default Mode (`Inteligente`, Backend `.NET 9` & Desktop Rust):**
  - Added `SearchOptions.Smart` (`SearchMode.Smart`, default across `SearchDocumentsQuery`, `GET /api/v1/search`, and `lexicon-desktop`) combining:
    1. High-priority normalized filename, stem, and relative path matching (`hand`, `readme`, `app.rs`, `desktop/src`) even when a Markdown H1 differs from the filename.
    2. Real-time partial prefix (`PrefixTrie`) and substring matching, preserving mid-word prefixes that collide with PT-BR stopwords (`ser`, `para`, `com`) and multi-term coordination ranking.
    3. Full PT-BR diacritic- and case-insensitive normalization across content, titles, filenames, and `path:` filters (`saude` ↔ `saúde`, `configuracao` ↔ `Configuração`, `mae` ↔ `mãe`).
    4. Automatic Damerau-Levenshtein fuzzy fallback when direct/partial matching misses, filling `corrections` and `did_you_mean`.
  - Preserved advanced modes (**Exata**, **Aproximada**, **Prefixo**) with clear tooltips and inline explanation for **Inteligente**.
- **Multi-Extension Filtering (`QueryParser`, `SearchEngine`, API, Desktop):**
  - `QueryParser` now supports comma-separated extensions (`ext:cs,rs,ts,py`), and `GET /api/v1/search` accepts optional `&ext=...` with strict validation.
  - Added clickable file-type chips in `lexicon-desktop`: **Todos**, **Markdown (.md)**, **Código (.cs, .rs, .ts, .py)**, and **Config (.json, .yml, .toml)** filtering both live searches and recent documents.
- **Friendly Folder Picker, Direct Actions, Favorites & In-Preview Search (`lexicon-desktop`):**
  - Added 1-click shortcut chips for existing common folders (`~/SecondBrain`, `~/projetos`, `~/Documentos`, `~/CerebroMae`), `~/` path expansion, and clear PT-BR validation errors for missing or empty directories.
  - Added double-click and `Enter` to open the selected file in the default system app (`xdg-open` / `open` / `explorer`).
  - Added preview action buttons: **Abrir arquivo**, **Abrir pasta**, **Copiar caminho**, **Copiar trecho**, and **Favorito / Fixar** (star toggle persisted in `config.json` v2 with automatic v1 -> `Smart` migration and sidebar quick-access list).
  - Added in-preview search bar (PT-BR accent-insensitive) showing occurrence count (`X de Y ocorrências`), circular **Anterior** / **Próxima** buttons, distinct active highlight color, and auto-scroll to the active line.
  - Global keyboard shortcuts: `Ctrl+K` / `/` focuses search, `↑`/`↓` navigates, `Enter` opens selected file, `Esc` clears in cascade.
- **Specs & Tests (Strict TDD Red -> Green -> Refactor):**
  - Added `specs/007-smart-search-and-desktop-features.spec.md` and `AC-28..AC-36` in `harness/traceability.json`.
  - Updated `OpenApiSpec` and `/health` version to `1.2.0`.
  - **62/62** xUnit tests (.NET 9, 0 warnings) and **18/18** Rust unit tests (`cargo test`, 0 warnings).

## [1.1.0] - 2026-12-25

### Changed & Added
- **Redesign completo de UI/UX do `lexicon-desktop` (100% Rust nativo, `eframe`/`egui`):**
  - Interface 100% em português claro e humano no estilo Spotlight/Raycast, removendo termos técnicos e mistura de idiomas da tela principal.
  - Barra de busca ampla e centralizada com foco automático (`"Buscar nos seus arquivos e notas..."`), botão interno de limpeza e pílulas grandes de modo com tooltips: **Exata**, **Aproximada** (padrão) e **Prefixo**.
  - Badge discreto **Conectado** / **Desconectado** e botão **Ajustes** (com ícones vetoriais nativos via `egui::Painter`, sem depender de fontes de emoji) concentrando URL da API, latência (`last`/`p50`), RSS, status do monitoramento automático, reindexação manual e alternância **Tema Escuro / Tema Claro** (persistida em `config.json` com compatibilidade retroativa).
  - Paleta de alto contraste (WCAG AA/AAA) para ambos os temas, tipografia ampliada (títulos `16px`, snippets/preview `14–14.5px`, rótulos `13px`) e espaçamentos generosos.
  - Painel esquerdo enxuto com **Pastas monitoradas** (nomes amigáveis, `+ Adicionar pasta` inline, `Atualizar índice`) e **Buscas recentes** clicáveis.
  - **Zero tela vazia:** exibição imediata de **Arquivos indexados** ao abrir com a busca vazia; quando a busca retorna 0 resultados, exibe exatamente a pasta monitorada pesquisada com botões de 1 clique **Tentar busca aproximada** e **Limpar busca**.
  - Preview de leitura confortável com cabeçalho destacado, **Copiar caminho**, **Abrir pasta**, tipografia adaptativa (proporcional para notas/Markdown e monoespaçada para código) e destaque visual seguro para UTF-8 no termo buscado.
- **API `.NET 9` (`GET /api/v1/documents`):**
  - Novo endpoint leve `GET /api/v1/documents?limit=N` (`1..200`, padrão `50`) seguindo Clean Architecture + CQRS/MediatR (`ListDocumentsQuery`, `InvertedIndex.GetRecentDocuments`, `LexiconIndexStore.ListDocuments`) com cabeçalhos de segurança e documentação em `OpenApiSpec`.
  - Fallback gracioso no desktop caso conectado temporariamente a uma instância anterior sem o endpoint (`HTTP 404`).
- **Specs & Testes:**
  - Adicionada `specs/006-desktop-ui-redesign.spec.md` e rastreabilidade `AC-23..AC-27` em `harness/traceability.json`.
  - **56/56** testes xUnit (.NET 9, 0 warnings) e **13/13** testes unitários Rust (`cargo test`).

## [1.0.0] - 2026-12-25

### Added
- **Clean Architecture & CQRS (`Lexicon.Application`, `Lexicon.Infrastructure`):**
  - Split solution into strict inward-pointing layers while keeping `Lexicon.Core` **zero-dependency** (`<PackageReference>` count = 0, `GenerateDocumentationFile=true`, `TreatWarningsAsErrors=true`).
  - Added `Lexicon.Application` with **MediatR 12.4.1** and **FluentValidation 11.11.0**, implementing `LoggingBehavior` and `ValidationBehavior` pipeline behaviors, ports (`ISearchIndexPort`, `IDocumentPreviewPort`, `IWatchedFoldersStore`, `IReindexCoordinator`), and typed domain/security exceptions (`LexiconSecurityException`, `LexiconNotFoundException`).
  - Implemented CQRS commands (`IndexDocumentCommand`, `DeleteDocumentCommand`, `ReindexDirectoryCommand`, `UpdateWatchedFoldersCommand`) and queries (`SearchDocumentsQuery`, `AutocompleteQuery`, `GetDocumentPreviewQuery`, `GetIndexStatsQuery`).
  - Added `Lexicon.Infrastructure` housing `LexiconIndexStore`, `SafeFileReader` (root containment, symlink/binary guards, multi-root prefix support), `IndexWatchService`, `ReindexCoordinator`, and `LexiconApiOptions`.
- **Native Rust Desktop Client (`desktop/` -> `lexicon-desktop`):**
  - Built 100% native Rust desktop app using **`eframe`/`egui` 0.31** (`glow`, `wayland`, `x11`), zero WebView, zero Electron/Tauri, and **`#![forbid(unsafe_code)]`** in both `lib.rs` and `main.rs`.
  - Asynchronous non-blocking HTTP client (`ureq`), debounced as-you-type search (`Exact`, `Fuzzy`, `Prefix/Trie`), real-time Trie suggestion chips, highlighted BM25F snippets, document preview panel with copy-path & open-directory (`xdg-open`/`open`/`explorer`), watched-folders editor, rolling p50 latency tracker, persistent local config (`~/.config/lexicon-desktop/config.json`), and keyboard navigation (`Ctrl+K`, `/`, `Up`/`Down`, `Enter`, `Esc`).
- **API v1.0.0 Endpoints & Rate Limiting (`Lexicon.Api`):**
  - Migrated all Minimal API handlers to dispatch via `ISender` (MediatR) with global exception-to-HTTP mapping (`400` validation, `403` security/traversal, `404` missing, `429` rate limit).
  - Added `mode=exact|fuzzy|prefix` query parameter on `GET /api/v1/search`, `POST /api/v1/documents`, `DELETE /api/v1/documents`, `GET /api/v1/documents/preview`, `GET /api/v1/folders`, and `PUT /api/v1/folders` (rejecting relative paths, control chars, and system roots like `/etc`).
  - Added per-IP fixed-window rate limiting (`LEXICON_RATE_LIMIT_PER_MIN`) and updated `OpenApiSpec` (`1.0.0`) and `Dockerfile` (all 4 backend projects).
- **Tests & CI:**
  - Added `ArchitectureAndCqrsTests` enforcing assembly dependency boundaries, full CQRS command/query pipeline execution, validation, and path-traversal/symlink rejection (**56/56** xUnit tests PASS, plus Rust unit tests in `desktop/`).
  - Updated `.github/workflows/ci.yml` with a `desktop-rust` job running `cargo test` and `cargo build --release`.

## [0.2.2] - 2026-12-25

### Fixed & Polished
- **Core Thread-Safety & Input Guards (`InvertedIndex.cs`, `LevenshteinMatcher.cs`):**
  - Marked `_analyzer` as `volatile` in `InvertedIndex` for safe lock-free tokenization against concurrent `ReplaceState`.
  - Guarded `InvertedIndex.RemoveDocument` to return `false` on null/empty paths without throwing.
  - Guarded `LevenshteinMatcher.DamerauLevenshteinDistance` with `ArgumentOutOfRangeException.ThrowIfNegative(maxDistance)`.
  - Fixed XML `<returns>` documentation on `InvertedIndex.GetFileStates()`.
- **Watcher Startup & Shutdown Safety (`IndexWatchService.cs`):**
  - Subscribed `FileSystemWatcher` event handlers (`Created`, `Changed`, `Deleted`, `Renamed`, `Error`) before setting `EnableRaisingEvents = true` to avoid dropping events during startup.
  - Detached `_watcher` under `_debounceLock` in `StopWatcher()` before disabling/disposing outside the lock, and simplified the redundant directory branch in `ShouldIgnorePath`.
- **XML Docs, Release Metadata & Tests:** Completed `<param>`/`<returns>` XML docs across `Lexicon.Cli` and `Lexicon.Api` public members (`Program.Main`, `BenchmarkRunner.Run`, `LatencyStats`, `BenchmarkReport`, `OpenApiSpec.Build`, `ReindexCoordinator.EnterAsync`); stabilized `IndexWatchServiceTests` against `ReindexRuns` increment race after delete; bumped OpenAPI version to `0.2.2`; added regression coverage bringing xUnit tests to **53/53 PASS** (0 warnings, 0 `CS1591`).

## [0.2.1] - 2026-12-25

### Security & Integrity Hardening
- **Symlink & Path Containment (`DocumentParser.cs`, `IncrementalIndexer.cs`):**
  - Added `DocumentParser.IsContainedInRoot` (trailing-separator-safe prefix check blocking sibling-prefix collisions like `/tmp/app` vs. `/tmp/app2`) and `DocumentParser.IsSafeFileInRoot`.
  - Directory symlinks/reparse points are skipped during recursive indexing to prevent infinite recursion loops and root escapes; file symlinks resolving outside the configured root are skipped safely.
- **Binary Serializer Hardening (`IndexSerializer.cs`):**
  - Added `MaxIndexFileSizeBytes` (256 MiB) cap on `Load`, validated all counts/lengths/frequencies/file sizes against negative and unbounded values, enforced unique `DocId`/paths, strictly increasing `DocId`/position deltas, valid posting `DocId` references, and exact `ms.Position == bodyLength` (no trailing garbage inside checksummed body).
  - Wrapped `FormatException`, `ArgumentOutOfRangeException`, and `OverflowException` into `InvalidDataException` while keeping `LEXI` v1 backwards-compatible.
- **Watcher Race & Loop Fixes (`IndexWatchService.cs`, `ReindexCoordinator.cs`):**
  - Fixed atomic temp-file exclusion to match `IndexSerializer`'s real `{indexPath}.{guid}.tmp` naming pattern.
  - Enforced strict root containment and symlink-escape filtering in `ShouldIgnorePath` (while keeping deletion events inside root working).
  - Made `ReindexRuns` atomic (`Interlocked.Increment` + `Volatile.Read`), eliminated timer/disposal races and `ExecuteSynchronously` lock re-entrancy, and introduced `ReindexCoordinator` to serialize `IndexWatchService` and `POST /api/v1/index`.
- **Query Parser & Engine Guards (`QueryParser.cs`, `SearchEngine.cs`):**
  - Filtered ASCII control characters cleanly and deduplicated repeated phrases and exclusions (case-insensitive).
  - Guarded `SearchOptions.PhraseBoost` against `NaN`/`Infinity` values.
- **API & Playground Hardening (`Program.cs`, `PlaygroundHtml.cs`, `OpenApiSpec.cs`):**
  - Added strict `Content-Security-Policy` with precomputed SHA-256 hash in `script-src` (zero `'unsafe-inline'` for scripts), `X-Frame-Options: DENY`, `Permissions-Policy`, `Cross-Origin-Opener-Policy: same-origin`, `Cross-Origin-Resource-Policy: same-origin`, and `Cache-Control: no-store` on `/api/*`.
  - Rejected duplicate query parameters (`Count > 1`) and control characters with HTTP `400 Bad Request`.
  - Hardened `PlaygroundHtml` error handling for non-JSON API error bodies; bumped OpenAPI version to `0.2.1`.
- **SDD, Harness & Tests:** Added `specs/005-security-and-integrity-hardening.spec.md`, tightened `scripts/harness-check.mjs` (`GenerateDocumentationFile`, `Content-Security-Policy`, `X-Frame-Options`), extended `harness/traceability.json` (`AC-01..AC-22`), and grew the xUnit suite to **52/52 PASS**.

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
