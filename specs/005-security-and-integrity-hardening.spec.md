# Spec 005 — Security & Integrity Hardening

**Status:** Active (`v0.2.1`)

## Goal
Harden `lexicon-search` against malformed binary `.lex` indexes, symlink loops and root-escape path traversal, `IndexWatchService` debounce/shutdown/concurrency races, duplicate or control-character HTTP query parameters, and missing browser security headers on the local playground.

## Invariants
- `Lexicon.Core` keeps zero external NuGet dependencies, `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, and `<GenerateDocumentationFile>true</GenerateDocumentationFile>` (zero `CS1591` warnings).
- Binary format `LEXI` v1 stays backwards-compatible with `v0.1.0` and `v0.2.0` index files.
- Recursive indexing never follows directory symlinks and never reads file symlinks whose resolved target escapes the configured root directory.
- `POST /api/v1/index` and `IndexWatchService` serialize incremental reindex + persist cycles through a shared `SemaphoreSlim` gate (`ReindexCoordinator`).
- `GET /` serves the inline playground under a strict `Content-Security-Policy` using a SHA-256 hash in `script-src` (no `'unsafe-inline'` for scripts).

## Contracts
- `DocumentParser.IsContainedInRoot(string rootDirectory, string candidatePath)` performs trailing-separator-safe prefix checks against `Path.GetFullPath(rootDirectory)`.
- `IndexSerializer.Load(string filePath)` throws `InvalidDataException` on oversized files (`> 256 MiB`), negative/unbounded counts, duplicate doc IDs/paths, unknown posting doc IDs, non-increasing delta doc IDs or positions, unconsumed trailing body bytes, or corrupt 7-bit integers.
- `IndexWatchService` matches `IndexSerializer`'s atomic temp-file pattern (`{indexPath}.{guid}.tmp`), rejects out-of-root/sibling-prefix events, skips symlinks escaping `RootPath`, updates `ReindexRuns` atomically, and drains in-flight reindexing cleanly on shutdown.
- `Lexicon.Api` emits `Content-Security-Policy`, `X-Frame-Options: DENY`, `Permissions-Policy`, `Cross-Origin-Opener-Policy: same-origin`, `Cross-Origin-Resource-Policy: same-origin`, `X-Content-Type-Options: nosniff`, and `Referrer-Policy: no-referrer`, and rejects duplicate query parameters or control characters with `400 Bad Request`.

## Failure Modes
- Crafted or truncated `.lex` file with negative/huge counts or bad deltas: rejected with `InvalidDataException` before large allocations.
- Symlink directory pointing to an ancestor or symlink file pointing outside root: skipped safely without hangs or data leakage.
- Concurrent `POST /api/v1/index` and watcher debounce ticks: serialized via `ReindexCoordinator` without losing updates or writing out-of-order `.lex` snapshots.
- Non-JSON error body returned to the playground JS: handled gracefully without throwing an unhandled parse error.

## Acceptance Criteria
- `AC-19`: `IndexSerializer.Load` rejects malformed counts, negative/non-increasing deltas, unknown doc IDs, duplicate docs, corrupt 7-bit integers, and trailing body bytes with `InvalidDataException`.
- `AC-20`: `IncrementalIndexer` and `DocumentParser` skip directory symlinks (preventing recursion loops) and reject file symlinks resolving outside `rootDirectory`.
- `AC-21`: `IndexWatchService` ignores sibling-prefix/out-of-root events, `{indexPath}.{guid}.tmp` temp files, and escaping symlinks; `ReindexRuns` is atomic and shutdown awaits in-flight reindexing cleanly.
- `AC-22`: `Lexicon.Api` enforces strict SHA-256 CSP (no `script-src 'unsafe-inline'`), `X-Frame-Options: DENY`, `Permissions-Policy`, COOP/CORP, and rejects duplicate query parameters and control characters with `400 Bad Request`.
