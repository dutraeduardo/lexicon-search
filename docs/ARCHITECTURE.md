# Architecture & Engineering Design

## Design Goals

1. **Zero external search/NLP dependencies:** `Lexicon.Core` references only the .NET 9 base class library (`<PackageReference>` count = 0).
2. **Predictable concurrency:** Multiple readers execute BM25F queries, fuzzy expansions, and Trie suggestions concurrently while incremental reindexing writes atomically under `ReaderWriterLockSlim`.
3. **Portfolio-grade clarity:** Explicit contracts, nullable reference types enabled, XML documentation comments, and `TreatWarningsAsErrors=true`.

## Component Complexity

| Operation | Structure / Algorithm | Time Complexity | Notes |
| --- | --- | --- | --- |
| Query parsing | Single-pass state scanner | $O(Q)$ | Extracts `"exact phrase"`, `ext:`, `path:`, `-term`, and loose terms |
| Tokenization | Single-pass scanner + FormD | $O(C)$ | $C$ = input char count; fast ASCII path skips normalization allocation |
| Document insert | Inverted postings (sorted `DocId`) | $O(T \log P + T \cdot L \cdot K)$ | $T$ unique doc terms, $P$ postings len, $K=16$ cached Trie top entries |
| Exact search | Posting scan + BM25F + top-K sort | $O(\sum_{q} df_q + H \log H)$ | Snippets computed only for top `limit` hits |
| Phrase search | Multi-pointer `DocId` & `Positions[]` scan | $O(\sum df_t + \sum |pos_t|)$ | Strict adjacency (`pos[i+1] == pos[i] + 1`), BM25F boost, no fuzzy |
| Prefix suggest | `PrefixTrie` with per-node top-16 cache | $O(L + k)$ | Lazy rebuild after removals; heap/sort fallback when `limit > 16` |
| Fuzzy lookup | Padded trigram index + Damerau-Levenshtein | $O(\text{cand} \cdot a \cdot b)$ | `stackalloc` DP rows for short terms; length-bucket fallback for `len <= 5` |
| Incremental diff | `(Size, LastWriteUtcTicks)` + FNV-1a 64-bit | $O(F)$ stat / $O(M)$ read | Unchanged files are never read or re-tokenized |
| Live watch | `FileSystemWatcher` + debounce timer | $O(1)$ enqueue / single-flight | `500 ms` default debounce; ignores VCS/build dirs and `.lex` files |
| Atomic save | Memory buffer + FNV-1a + temp file move | $O(V + E)$ | `Flush(flushToDisk: true)` before `File.Move(..., overwrite: true)` |

## Concurrency Model

`InvertedIndex` uses a single `ReaderWriterLockSlim(LockRecursionPolicy.NoRecursion)`:

- **Read path (`Search`, `Suggest`, `GetStats`, `Save`):** acquires read lock via `ReadLocked<T>`, giving readers a consistent snapshot across postings, document metadata, `PrefixTrie`, and `LevenshteinMatcher`.
- **Write path (`UpsertDocument`, `RemoveDocument`, `TouchDocumentTimestamp`):** tokenizes the document *outside* the write lock to keep lock hold times minimal, then applies postings, Trie, and fuzzy-index updates together under the write lock.
- Verified with 16 concurrent reader tasks querying and suggesting continuously while a writer task updates and removes documents (`ConcurrencyTests.ConcurrentReadersDuringReindexingDoNotThrow`).

## Okapi BM25F Scoring Formula

For query term $t$ and document $d$:

$$\text{IDF}(t) = \ln\!\left(1 + \frac{N - df_t + 0.5}{df_t + 0.5}\right)$$

$$\text{tf}_{norm}(f) = \frac{\text{tf}_{d,f}}{1 - b + b \cdot \frac{|d_f|}{\text{avgdl}_f}}$$

$$\text{weightedTf} = 2.5 \cdot \text{tf}_{norm}(\text{title}) + 1.5 \cdot \text{tf}_{norm}(\text{heading}) + 1.0 \cdot \text{tf}_{norm}(\text{body})$$

$$\text{score}(d, t) = p(\text{dist}) \cdot \text{IDF}(t) \cdot \frac{\text{weightedTf} \cdot (k_1 + 1)}{\text{weightedTf} + k_1}$$

Default parameters: $k_1 = 1.2$, $b = 0.75$, fuzzy penalties $p(0) = 1.0$, $p(1) = 0.72$, $p(2) = 0.45$.

## Binary Index Format (`LEXI` v1)

```text
+---------------------------------------------------------------+
| Header:   "LEXI" (4 bytes ASCII)                              |
| Version:  int32 LE (1)                                        |
| Stats:    TotalBytesIndexed (int64), LastIndexedUtcTicks (i64)|
| Analyzer: RemoveStopwords (bool), EnableStemming (bool),      |
|           IncludeJoinedIdentifiers (bool), MinTokenLen (i32)  |
| RootPath: 7-bit length-prefixed UTF-8 string                  |
+---------------------------------------------------------------+
| Documents:                                                    |
|   DocCount (int32)                                            |
|   Repeated DocCount times:                                    |
|     DocId (7-bit), RelativePath, Title, SnippetText,          |
|     TitleLen, HeadingLen, BodyLen (7-bit ints),               |
|     FileSizeBytes (i64), LastWriteUtcTicks (i64), Hash (u64)  |
+---------------------------------------------------------------+
| Vocabulary & Postings:                                        |
|   TermCount (int32)                                           |
|   Repeated TermCount times (sorted ordinal):                  |
|     Term (UTF-8), GlobalFreq (7-bit), PostingCount (7-bit)    |
|     Repeated PostingCount times (DocId delta-encoded):        |
|       DocIdDelta, TitleTf, HeadingTf, BodyTf, PosCount,       |
|       PositionDeltas[] (all 7-bit encoded ints)               |
+---------------------------------------------------------------+
| Trailer:                                                      |
|   FNV-1a 64-bit checksum of all preceding bytes (uint64 LE)   |
|   Footer: "IXEL" (4 bytes ASCII)                              |
+---------------------------------------------------------------+
```

Any magic mismatch, unsupported version, checksum failure, oversized file (`> 256 MiB`), negative/unbounded count, duplicate `DocId`/path, unknown posting `DocId`, non-increasing delta, corrupt 7-bit varint, trailing unconsumed payload byte, or truncation throws `InvalidDataException`.

Note: `PostingEntry.Positions[]` stores ordered token positions from the document `Body` field (which includes the Markdown H1 line and full file content in `DocumentParser.ParseContent`).

## Security Boundaries (`Lexicon.Api`)

- **Path Traversal & Symlink Protection:** `POST /api/v1/index` ignores any client-supplied body/query path and reindexes strictly the server-configured `Lexicon:RootPath` (`LEXICON_ROOT_PATH`). `DocumentParser.IsContainedInRoot` enforces trailing-separator-safe containment (blocking sibling-prefix collisions), `IncrementalIndexer` skips directory symlinks (preventing recursion loops), and file symlinks resolving outside root are rejected.
- **Reindex Serialization:** Both `POST /api/v1/index` and `IndexWatchService` coordinate through `ReindexCoordinator` (`SemaphoreSlim(1, 1)`) so concurrent reindex/persist cycles never overwrite each other out of order.
- **Input Validation:** `q` and `prefix` must be single-valued, non-empty, $\le 256$ chars, and free of control characters; `limit` must be a single integer in `1..50`; `fuzzy` must be a single boolean; invalid values return HTTP `400 Bad Request`.
- **Response Hardening:** All responses include strict `Content-Security-Policy` (`default-src 'none'`, SHA-256 `script-src` hash, zero `'unsafe-inline'` scripts, `frame-ancestors 'none'`), `X-Frame-Options: DENY`, `Permissions-Policy`, `Cross-Origin-Opener-Policy: same-origin`, `Cross-Origin-Resource-Policy: same-origin`, `X-Content-Type-Options: nosniff`, and `Referrer-Policy: no-referrer`. Responses under `/api/*` also include `Cache-Control: no-store`.
- **Safe Document Ingestion:** Skips files $> 2$ MiB, binary files (NUL byte in first 8 KiB), escaping/dangling symlinks, and build/VCS directories (`.git`, `node_modules`, `bin`, `obj`, `target`, `.godot`, etc.).
- **Safe Binary Loading:** `IndexSerializer.Load` enforces `MaxIndexFileSizeBytes` (256 MiB), validates all counts/deltas/references/trailing bytes, and maps malformed payloads strictly to `InvalidDataException`.
