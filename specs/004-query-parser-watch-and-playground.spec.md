# Spec 004 — Query Parser, Phrase Search, Live Watcher & Playground

**Status:** Active (`v0.2.0`)

## Goal
Extend `lexicon-search` with structured inline query parsing (exact phrases `"..."`, `ext:`, `path:`, `-term` exclusions), real-time incremental reindexing via `FileSystemWatcher` with safe debouncing, a zero-dependency local HTML search playground at `GET /`, and user-space CLI installation (`~/.local/bin/lexicon`).

## Invariants
- `Lexicon.Core` stays 100% pure C# .NET 9 with zero external NuGet packages, `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, and `<GenerateDocumentationFile>true</GenerateDocumentationFile>` (zero `CS1591` warnings).
- Exact phrase terms are matched strictly using `PostingEntry.Positions` adjacency (`pos[i+1] == pos[i] + 1`) and never expanded with fuzzy matching; loose terms outside quotes retain optional fuzzy expansion.
- `IndexWatchService` ignores build/VCS directories (`DocumentParser.IgnoredDirectories`) and the persisted `.lex` index file itself to avoid reindex loops.
- `GET /` escapes all dynamic text safely and loads zero external assets or CDN scripts.
- Local installer (`scripts/install-local.sh`) requires no `sudo`.

## Contracts
- `QueryParser.Parse(string? rawQuery)` returns `ParsedQuery` containing `Terms`, `Phrases`, `ExcludedTerms`, `Extensions`, and `PathFilters`.
- `SearchOptions.PhraseBoost` controls the multiplicative bonus applied to exact phrase relevance contributions.
- `IndexWatchService` activates when `LEXICON_WATCH=true` (or `Lexicon:Watch=true` / `--watch`) and debounces bursts using `LEXICON_WATCH_DEBOUNCE_MS` (default `500 ms`).
- `GET /` returns `200 OK` with `text/html; charset=utf-8` and security headers (`X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`).

## Failure Modes
- Unclosed double quote in query: treated gracefully as a phrase running to end of input.
- Missing/invalid `ext:` or `path:` filter value (e.g. `ext:`): ignored safely without throwing.
- Burst filesystem saves or temporary editor files: coalesced via debounce timer and filtered by supported extension + ignored directory rules.
- Deleted/unreadable file during watch event: skipped cleanly without crashing the host service.

## Acceptance Criteria
- `AC-14`: `QueryParser` parses exact phrases (`"..."`), `ext:`, `path:`, and `-term` exclusions while preserving free-text queries.
- `AC-15`: Exact phrase search matches adjacent ordered terms (`pos[i+1] == pos[i] + 1`), rejects reversed/distant terms, boosts BM25F relevance, and keeps fuzzy expansion disabled inside quotes.
- `AC-16`: `ext:`, `path:`, and `-term` filters constrain search results accurately (case-insensitive, diacritic-folded exclusions).
- `AC-17`: `IndexWatchService` debounces filesystem changes and updates the live index automatically while ignoring excluded directories and the `.lex` output file.
- `AC-18`: `GET /` serves the self-contained HTML search playground with security headers, and `/api/v1/search` supports phrases and structured filters.
