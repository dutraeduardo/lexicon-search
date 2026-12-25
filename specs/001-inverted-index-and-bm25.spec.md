# Spec 001 — Inverted Index & Okapi BM25F

## Goal
Implement a zero-dependency, thread-safe inverted index, Unicode-aware code/prose text analyzer, document parser, Okapi BM25F scorer, and contextual snippet generator in pure C# .NET 9 (`Lexicon.Core`).

## Invariants
- `Lexicon.Core` MUST have zero external NuGet dependencies.
- All reads/writes on `InvertedIndex` are synchronized via `ReaderWriterLockSlim` so concurrent search/suggest calls never observe torn state during reindexing.
- BM25 IDF is strictly positive and strictly decreasing with document frequency `df`.
- BM25 score is strictly monotonically increasing with term frequency `tf` and rewards shorter documents (`b > 0`).
- Title/filename matches (`2.5x`) outrank heading matches (`1.5x`), which outrank body matches (`1.0x`) for equal TF and normalized length.
- Binary files (containing NUL bytes) and files larger than 2 MiB are skipped during indexing.

## Contracts
- `TextAnalyzer.Analyze(string text)` returns ordered `Token` items with normalized terms, positions, and original character offsets.
- `DocumentParser.TryParse(string rootDir, string filePath, out ParsedDocument? doc)` extracts title, headings, body, file size, timestamp, and content hash.
- `InvertedIndex` maps normalized terms to sorted `PostingEntry(DocId, TitleTf, HeadingTf, BodyTf, Positions[])`.
- `Bm25Scorer.ScoreTerm(int df, int totalDocs, int titleTf, int headingTf, int bodyTf, int titleLen, int headingLen, int bodyLen, double avgTitleLen, double avgHeadingLen, double avgBodyLen)` returns non-negative relevance score.
- `SnippetGenerator.Build(string text, IReadOnlySet<string> queryTerms, int windowLength)` extracts the highest-density context window with highlighted matches.

## Failure Modes
- Empty or whitespace-only input produces zero tokens and zero results (never throws).
- Unreadable/deleted file during scan is skipped gracefully.
- Division by zero when `AvgTitleLength`, `AvgHeadingLength`, or `AvgBodyLength` is 0 is guarded explicitly.

## Acceptance Criteria
- `AC-01`: Portuguese diacritics normalize identically (`configuração` == `configuracao`).
- `AC-02`: Code identifiers (`FilterChainManager`, `snake_case`, `kebab-case`) split into component tokens and keep joined identifier form.
- `AC-03`: EN and PT-BR stopwords are filtered when enabled; light stemming folds simple inflections.
- `AC-04`: BM25F satisfies TF monotonicity, rare-term IDF dominance, length normalization, and Title > Heading > Body weighting.
- `AC-05`: 16 concurrent reader tasks querying and suggesting during live reindexing complete with zero exceptions.
