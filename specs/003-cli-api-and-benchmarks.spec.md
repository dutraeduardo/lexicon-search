# Spec 003 — CLI, REST API & Reproducible Benchmarks

## Goal
Expose `Lexicon.Core` through a dependency-free CLI (`lexicon`), a hardened ASP.NET Core Minimal API (`Lexicon.Api`), and a reproducible synthetic benchmark runner reporting throughput and p50/p95/p99 latency.

## Invariants
- API `POST /api/v1/index` strictly reindexes only the server-configured `RootPath` (never accepts arbitrary client paths to prevent path traversal).
- API validates query parameters: `limit` clamped/validated to `1..50`, `q` and `prefix` capped at `256` characters, returning HTTP `400 Bad Request` on invalid input.
- API includes `X-Content-Type-Options: nosniff` and `Referrer-Policy: no-referrer` headers on all responses and serves `schema_version: 1` JSON payloads plus `/openapi.json`.
- CLI `bench` uses a fixed PRNG seed so benchmark corpora are reproducible across machines and CI runs.

## Contracts
- CLI commands: `index`, `search`, `suggest`, `stats`, `bench` (with `--json` support on query/stats/bench commands).
- API endpoints:
  - `GET /health`
  - `GET /openapi.json`
  - `GET /api/v1/search?q=...&limit=10&fuzzy=true`
  - `GET /api/v1/suggest?prefix=...&limit=8`
  - `GET /api/v1/stats`
  - `POST /api/v1/index`

## Failure Modes
- Missing required CLI flags or unknown subcommand prints usage to stderr and returns non-zero exit code.
- Missing index file returns clear error message with exit code `1`.
- API requests with empty `q`/`prefix`, `limit < 1`, `limit > 50`, or `q.Length > 256` return HTTP `400`.

## Acceptance Criteria
- `AC-11`: `GET /health`, `/api/v1/stats`, `/api/v1/search`, `/api/v1/suggest`, and `POST /api/v1/index` return expected `schema_version = 1` payloads and security headers.
- `AC-12`: Invalid API parameters (`limit=0`, `limit=99`, empty `q`, oversized `q`) return HTTP `400`.
- `AC-13`: `lexicon bench` outputs indexing throughput (`docs/s`, `MB/s`), index size, memory, and exact/fuzzy/Trie `p50`/`p95`/`p99`/mean latencies in ms.
