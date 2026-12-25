# Spec 002 — Prefix Trie, Fuzzy Search & Incremental Binary Storage

## Goal
Add fast prefix autocomplete (`PrefixTrie`), Damerau-Levenshtein fuzzy query expansion (`LevenshteinMatcher`), atomic versioned binary serialization (`IndexSerializer`), and incremental directory indexing (`IncrementalIndexer`).

## Invariants
- `PrefixTrie.Suggest(prefix, limit)` returns top-K terms ordered by `(Frequency DESC, Term ASC)` in `O(L + k)` using per-node cached top suggestions when `limit <= 16` (with exact heap/sort fallback otherwise).
- `LevenshteinMatcher` implements true Damerau-Levenshtein (substitution, insertion, deletion, adjacent transposition) with zero-allocation DP buffers for short terms and length/trigram candidate pruning.
- Fuzzy expansion applies only when a query term has no exact match and `fuzzy = true`, penalizing edit distance (`dist=1 -> 0.72`, `dist=2 -> 0.45`).
- Binary persistence uses magic header `LEXI`, `FormatVersion = 1`, trailing integrity checksum + end marker `IXEL`, and atomic write (`*.tmp` + flush to disk + `File.Move(..., overwrite: true)`).
- Re-indexing an unchanged directory skips unchanged files using `LastWriteUtcTicks`, `FileSizeBytes`, and FNV-1a 64-bit content hash.

## Contracts
- `PrefixTrie.Suggest(string prefix, int limit)` returns `IReadOnlyList<TrieEntry>`.
- `LevenshteinMatcher.FindMatches(string queryTerm, int maxResults, int? maxDistanceOverride)` returns `IReadOnlyList<FuzzyMatch>`.
- `IndexSerializer.Save(InvertedIndex index, string filePath)` writes atomic `.lex` file.
- `IndexSerializer.Load(string filePath, AnalyzerOptions? overrideOptions)` validates header/version/checksum and restores identical rankings and suggestions.
- `IncrementalIndexer.IndexDirectory(string rootPath, IReadOnlyCollection<string>? extensions)` returns `IncrementalUpdateReport(Added, Updated, Removed, Unchanged, Skipped, TotalDocs, UniqueTerms, ElapsedMs)`.

## Failure Modes
- Corrupt, truncated, or wrong-magic `.lex` file throws `InvalidDataException`.
- Unknown prefix returns empty list without throwing.
- Failed write leaves any existing `.lex` file intact and deletes the temporary file.

## Acceptance Criteria
- `AC-06`: `PrefixTrie` orders matches by global frequency, handles missing prefixes, and normalizes accented input.
- `AC-07`: `LevenshteinMatcher` computes exact Damerau-Levenshtein distances (0, 1, 2, adjacent transposition) and respects max edit distance limits.
- `AC-08`: Fuzzy search recovers typo queries (e.g. `levenshtin` -> `levenshtein`) and reports applied corrections.
- `AC-09`: `IncrementalIndexer` accurately reports `Added`, `Updated`, `Removed`, and `Unchanged` across directory mutations.
- `AC-10`: `IndexSerializer` save/load round-trip produces identical search scores, ordering, and Trie suggestions.
