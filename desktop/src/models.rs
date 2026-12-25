use serde::{Deserialize, Serialize};
use std::collections::VecDeque;
use std::path::{Path, PathBuf};

pub const DEFAULT_API_URL: &str = "http://127.0.0.1:5000";
pub const MAX_HISTORY_ITEMS: usize = 12;
pub const MAX_LATENCY_SAMPLES: usize = 64;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, Default)]
#[serde(rename_all = "lowercase")]
pub enum ThemeMode {
    #[default]
    Dark,
    Light,
}

impl ThemeMode {
    pub fn label(self) -> &'static str {
        match self {
            Self::Dark => "Tema Escuro",
            Self::Light => "Tema Claro",
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum SearchMode {
    Exact,
    Fuzzy,
    Prefix,
}

impl SearchMode {
    pub fn as_query_param(self) -> &'static str {
        match self {
            Self::Exact => "exact",
            Self::Fuzzy => "fuzzy",
            Self::Prefix => "prefix",
        }
    }

    pub fn label(self) -> &'static str {
        match self {
            Self::Exact => "Exata",
            Self::Fuzzy => "Aproximada",
            Self::Prefix => "Prefixo",
        }
    }

    pub fn tooltip(self) -> &'static str {
        match self {
            Self::Exact => "Encontra exatamente as palavras digitadas, sem variações.",
            Self::Fuzzy => "Tolera pequenos erros de digitação e acentos (padrão recomendado).",
            Self::Prefix => "Encontra palavras que começam com o texto que você digitou.",
        }
    }
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct FuzzyCorrection {
    pub original: String,
    pub corrected: String,
    pub distance: i32,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct SearchHit {
    pub path: String,
    pub title: String,
    pub score: f64,
    pub snippet: String,
    #[serde(default)]
    pub matched_terms: Vec<String>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct SearchResponse {
    pub schema_version: i32,
    pub query: String,
    #[serde(default)]
    pub mode: Option<String>,
    pub total_hits: usize,
    #[serde(default)]
    pub did_you_mean: Option<String>,
    #[serde(default)]
    pub corrections: Vec<FuzzyCorrection>,
    pub latency_ms: f64,
    #[serde(default)]
    pub hits: Vec<SearchHit>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct DocumentListItem {
    pub path: String,
    pub title: String,
    #[serde(default)]
    pub size_bytes: u64,
    #[serde(default)]
    pub last_modified_utc: Option<String>,
    #[serde(default)]
    pub snippet: String,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct DocumentsResponse {
    pub schema_version: i32,
    pub total_documents: usize,
    #[serde(default)]
    pub documents: Vec<DocumentListItem>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct SuggestionItem {
    pub term: String,
    pub frequency: usize,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct SuggestResponse {
    pub schema_version: i32,
    pub prefix: String,
    pub latency_ms: f64,
    #[serde(default)]
    pub suggestions: Vec<SuggestionItem>,
}

#[derive(Debug, Clone, Default, Deserialize, Serialize)]
pub struct WatcherStatus {
    #[serde(default)]
    pub enabled: bool,
    #[serde(default)]
    pub running: bool,
    #[serde(default)]
    pub reindex_runs: usize,
    #[serde(default)]
    pub debounce_ms: u64,
    #[serde(default)]
    pub watched_folders: Vec<String>,
    #[serde(default)]
    pub last_reindex_utc: Option<String>,
    #[serde(default)]
    pub last_latency_ms: f64,
}

#[derive(Debug, Clone, Default, Deserialize, Serialize)]
pub struct StatsResponse {
    #[serde(default)]
    pub schema_version: i32,
    #[serde(default)]
    pub total_documents: usize,
    #[serde(default)]
    pub unique_terms: usize,
    #[serde(default)]
    pub total_bytes_indexed: u64,
    #[serde(default)]
    pub last_indexed_utc: Option<String>,
    #[serde(default)]
    pub rss_mb: f64,
    #[serde(default)]
    pub root_path: String,
    #[serde(default)]
    pub watcher: WatcherStatus,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct ReindexResponse {
    pub schema_version: i32,
    pub added: usize,
    pub updated: usize,
    pub removed: usize,
    pub unchanged: usize,
    pub skipped: usize,
    pub total_documents: usize,
    pub unique_terms: usize,
    pub elapsed_ms: f64,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct PreviewResponse {
    pub schema_version: i32,
    pub path: String,
    #[serde(default)]
    pub full_path: String,
    pub title: String,
    pub size_bytes: u64,
    pub total_lines: usize,
    pub truncated: bool,
    pub content: String,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
pub struct FoldersResponse {
    pub schema_version: i32,
    #[serde(default)]
    pub watched_folders: Vec<String>,
    #[serde(default)]
    pub watcher_active: bool,
    #[serde(default)]
    pub reindex_runs: usize,
}

#[derive(Debug, Clone, Deserialize)]
pub struct ApiErrorBody {
    #[serde(default)]
    pub error: String,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SnippetSpan {
    pub text: String,
    pub highlighted: bool,
}

/// Splits BM25 snippet markers (`**match**`) into alternating normal/highlighted spans.
pub fn parse_snippet_spans(snippet: &str) -> Vec<SnippetSpan> {
    let mut spans = Vec::new();
    let mut remaining = snippet;
    let mut highlighted = false;

    while let Some(pos) = remaining.find("**") {
        let segment = &remaining[..pos];
        if !segment.is_empty() {
            spans.push(SnippetSpan {
                text: segment.to_string(),
                highlighted,
            });
        }
        remaining = &remaining[pos + 2..];
        highlighted = !highlighted;
    }

    if !remaining.is_empty() {
        spans.push(SnippetSpan {
            text: remaining.to_string(),
            highlighted,
        });
    }

    spans
}

/// Extracts searchable display terms from a user query (skipping filters and exclusions).
pub fn extract_highlight_terms(query: &str, matched_terms: &[String]) -> Vec<String> {
    let mut terms: Vec<String> = Vec::new();

    for raw in query.split_whitespace() {
        let cleaned = raw
            .trim_matches(|c: char| matches!(c, '"' | '\'' | '(' | ')' | ',' | ';' | ':'))
            .trim();
        if cleaned.is_empty() || cleaned.starts_with('-') {
            continue;
        }
        let lower = cleaned.to_lowercase();
        if lower.starts_with("ext:") || lower.starts_with("path:") || lower.starts_with("tipo:") {
            continue;
        }
        if cleaned.chars().count() >= 2 && !terms.iter().any(|t| t.eq_ignore_ascii_case(cleaned)) {
            terms.push(cleaned.to_string());
        }
    }

    for matched in matched_terms {
        let trimmed = matched.trim();
        if trimmed.chars().count() >= 2 && !terms.iter().any(|t| t.eq_ignore_ascii_case(trimmed)) {
            terms.push(trimmed.to_string());
        }
    }

    // Prefer longer terms first so overlapping matches highlight the fullest phrase.
    terms.sort_by_key(|t| std::cmp::Reverse(t.len()));
    terms.truncate(12);
    terms
}

/// Returns non-overlapping UTF-8-safe byte ranges in `text` matching any term (case-insensitive).
pub fn find_highlight_ranges(text: &str, terms: &[String], max_matches: usize) -> Vec<(usize, usize)> {
    if text.is_empty() || terms.is_empty() || max_matches == 0 {
        return Vec::new();
    }

    // Lowercase per char while tracking exact byte offsets in the original string.
    let mut lowered = String::with_capacity(text.len());
    let mut map_offsets: Vec<usize> = Vec::with_capacity(text.len() + 1);
    for (byte_idx, ch) in text.char_indices() {
        for lc in ch.to_lowercase() {
            let start = lowered.len();
            lowered.push(lc);
            let added = lowered.len() - start;
            for _ in 0..added {
                map_offsets.push(byte_idx);
            }
        }
    }
    map_offsets.push(text.len());

    let lowered_terms: Vec<String> = terms
        .iter()
        .map(|t| t.to_lowercase())
        .filter(|t| !t.is_empty())
        .collect();
    if lowered_terms.is_empty() {
        return Vec::new();
    }

    let mut ranges: Vec<(usize, usize)> = Vec::new();
    let mut cursor = 0;

    while cursor < lowered.len() && ranges.len() < max_matches {
        let mut best: Option<(usize, usize)> = None;
        for term in &lowered_terms {
            if let Some(rel) = lowered[cursor..].find(term.as_str()) {
                let start = cursor + rel;
                let end = start + term.len();
                match best {
                    None => best = Some((start, end)),
                    Some((b_start, b_end)) => {
                        if start < b_start || (start == b_start && end > b_end) {
                            best = Some((start, end));
                        }
                    }
                }
            }
        }

        let Some((l_start, l_end)) = best else {
            break;
        };

        let orig_start = map_offsets.get(l_start).copied().unwrap_or(text.len());
        let orig_end = map_offsets.get(l_end).copied().unwrap_or(text.len());
        if orig_start < orig_end
            && text.is_char_boundary(orig_start)
            && text.is_char_boundary(orig_end)
        {
            ranges.push((orig_start, orig_end));
        }

        cursor = l_end.max(cursor + 1);
    }

    ranges
}

/// Normalizes the API base URL (trimming trailing slashes and defaulting empty input).
pub fn normalize_api_url(raw: &str) -> String {
    let trimmed = raw.trim().trim_end_matches('/');
    if trimmed.is_empty() {
        return DEFAULT_API_URL.to_string();
    }
    if trimmed.starts_with("http://") || trimmed.starts_with("https://") {
        trimmed.to_string()
    } else {
        format!("http://{trimmed}")
    }
}

/// Extracts a clean file extension badge from a relative or multi-root path.
pub fn file_extension_badge(path: &str) -> String {
    let clean = strip_multi_root_prefix(path);
    match clean.rsplit_once('.') {
        Some((_, ext)) if !ext.is_empty() && ext.len() <= 6 => ext.to_ascii_uppercase(),
        _ => "ARQ".to_string(),
    }
}

/// Strips internal multi-root numeric prefixes like `0:docs/file.md` -> `docs/file.md`.
pub fn strip_multi_root_prefix(path: &str) -> &str {
    if let Some((prefix, rest)) = path.split_once(':') {
        if !prefix.is_empty() && prefix.chars().all(|c| c.is_ascii_digit()) {
            return rest;
        }
    }
    path
}

/// Returns true for source/config files better rendered in monospace font.
pub fn is_code_file(path: &str) -> bool {
    let clean = strip_multi_root_prefix(path);
    let Some((_, ext)) = clean.rsplit_once('.') else {
        return false;
    };
    matches!(
        ext.to_ascii_lowercase().as_str(),
        "rs" | "cs" | "py" | "js" | "jsx" | "ts" | "tsx" | "json" | "toml" | "yaml" | "yml"
            | "xml" | "html" | "css" | "sh" | "bash" | "sql" | "go" | "java" | "c" | "cpp" | "h"
            | "mjs" | "cjs" | "csproj" | "sln"
    )
}

/// Returns a short, human-friendly folder name from an absolute path.
pub fn friendly_folder_name(path: &str) -> String {
    let trimmed = path.trim().trim_end_matches(['/', '\\']);
    if trimmed.is_empty() {
        return path.to_string();
    }
    Path::new(trimmed)
        .file_name()
        .and_then(|n| n.to_str())
        .filter(|s| !s.is_empty())
        .map(ToString::to_string)
        .unwrap_or_else(|| trimmed.to_string())
}

/// Builds a clear path label describing where a 0-result search ran.
pub fn empty_search_location_label(folders: &[String], root_path: &str) -> String {
    if !folders.is_empty() {
        if folders.len() == 1 {
            return folders[0].clone();
        }
        return folders.join(", ");
    }
    if !root_path.trim().is_empty() {
        return root_path.trim().to_string();
    }
    "pastas monitoradas".to_string()
}

/// Formats byte counts using Brazilian Portuguese decimal comma conventions.
pub fn format_file_size_pt(bytes: u64) -> String {
    if bytes < 1024 {
        format!("{bytes} B")
    } else if bytes < 1024 * 1024 {
        let kb = bytes as f64 / 1024.0;
        format!("{kb:.1} KB").replace('.', ",")
    } else {
        let mb = bytes as f64 / (1024.0 * 1024.0);
        format!("{mb:.1} MB").replace('.', ",")
    }
}

/// Steps keyboard selection safely within `0..len` without panicking on empty lists.
pub fn step_selection(current: Option<usize>, len: usize, delta: isize) -> Option<usize> {
    if len == 0 {
        return None;
    }
    let next = match current {
        None => {
            if delta >= 0 {
                0
            } else {
                len - 1
            }
        }
        Some(idx) => {
            let max_idx = (len - 1) as isize;
            let raw = (idx as isize).saturating_add(delta);
            raw.clamp(0, max_idx) as usize
        }
    };
    Some(next)
}

/// Rolling latency tracker for displaying current and p50 latency in the Settings modal.
#[derive(Debug, Clone, Default)]
pub struct LatencyTracker {
    samples: VecDeque<f64>,
    last_ms: f64,
}

impl LatencyTracker {
    pub fn record(&mut self, ms: f64) {
        if !ms.is_finite() || ms < 0.0 {
            return;
        }
        self.last_ms = ms;
        if self.samples.len() >= MAX_LATENCY_SAMPLES {
            self.samples.pop_front();
        }
        self.samples.push_back(ms);
    }

    pub fn last(&self) -> f64 {
        self.last_ms
    }

    pub fn p50(&self) -> f64 {
        if self.samples.is_empty() {
            return 0.0;
        }
        let mut sorted: Vec<f64> = self.samples.iter().copied().collect();
        sorted.sort_by(|a, b| a.total_cmp(b));
        let mid = sorted.len() / 2;
        if sorted.len() % 2 == 1 {
            sorted[mid]
        } else {
            (sorted[mid - 1] + sorted[mid]) / 2.0
        }
    }
}

/// Persisted local desktop preferences (API URL, preferred mode, theme, recent queries).
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct AppConfig {
    pub api_url: String,
    pub mode: SearchMode,
    #[serde(default)]
    pub theme: ThemeMode,
    #[serde(default)]
    pub history: Vec<String>,
}

impl Default for AppConfig {
    fn default() -> Self {
        Self {
            api_url: DEFAULT_API_URL.to_string(),
            mode: SearchMode::Fuzzy,
            theme: ThemeMode::Dark,
            history: Vec::new(),
        }
    }
}

impl AppConfig {
    pub fn push_history(&mut self, query: &str) {
        let trimmed = query.trim();
        if trimmed.is_empty() {
            return;
        }
        self.history
            .retain(|item| !item.eq_ignore_ascii_case(trimmed));
        self.history.insert(0, trimmed.to_string());
        self.history.truncate(MAX_HISTORY_ITEMS);
    }

    pub fn config_path() -> Option<PathBuf> {
        dirs::config_dir().map(|dir| dir.join("lexicon-desktop").join("config.json"))
    }

    pub fn load() -> Self {
        let Some(path) = Self::config_path() else {
            return Self::default();
        };
        let Ok(raw) = std::fs::read_to_string(path) else {
            return Self::default();
        };
        serde_json::from_str::<Self>(&raw).unwrap_or_default()
    }

    pub fn save(&self) {
        let Some(path) = Self::config_path() else {
            return;
        };
        if let Some(parent) = path.parent() {
            let _ = std::fs::create_dir_all(parent);
        }
        if let Ok(json) = serde_json::to_string_pretty(self) {
            let _ = std::fs::write(path, json);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_snippet_highlights_cleanly() {
        let spans = parse_snippet_spans("Olá **BM25F** e **Trie**");
        assert_eq!(spans.len(), 4);
        assert!(!spans[0].highlighted);
        assert_eq!(spans[0].text, "Olá ");
        assert!(spans[1].highlighted);
        assert_eq!(spans[1].text, "BM25F");
        assert!(!spans[2].highlighted);
        assert_eq!(spans[2].text, " e ");
        assert!(spans[3].highlighted);
        assert_eq!(spans[3].text, "Trie");
    }

    #[test]
    fn extracts_highlight_terms_without_filters_or_exclusions() {
        let terms = extract_highlight_terms(
            "\"handoff\" ext:md -rascunho busca",
            &["handoff".to_string(), "arquivo".to_string()],
        );
        assert!(terms.iter().any(|t| t == "handoff"));
        assert!(terms.iter().any(|t| t == "busca"));
        assert!(terms.iter().any(|t| t == "arquivo"));
        assert!(!terms.iter().any(|t| t.contains("ext:")));
        assert!(!terms.iter().any(|t| t.contains("rascunho")));
    }

    #[test]
    fn finds_case_insensitive_utf8_highlight_ranges() {
        let text = "Atenção: o arquivo de HANDOFF contém ação rápida.";
        let terms = vec!["handoff".to_string(), "ação".to_string()];
        let ranges = find_highlight_ranges(text, &terms, 10);
        assert_eq!(ranges.len(), 2);
        assert_eq!(&text[ranges[0].0..ranges[0].1], "HANDOFF");
        assert_eq!(&text[ranges[1].0..ranges[1].1], "ação");
    }

    #[test]
    fn formats_friendly_names_sizes_and_locations() {
        assert_eq!(friendly_folder_name("/home/linux/CerebroMae"), "CerebroMae");
        assert_eq!(friendly_folder_name("/home/linux/Notas/"), "Notas");
        assert_eq!(format_file_size_pt(512), "512 B");
        assert_eq!(format_file_size_pt(4300), "4,2 KB");
        assert_eq!(format_file_size_pt(2_621_440), "2,5 MB");
        assert_eq!(
            empty_search_location_label(&["/home/linux/CerebroMae".to_string()], ""),
            "/home/linux/CerebroMae"
        );
        assert_eq!(strip_multi_root_prefix("0:notas/plano.md"), "notas/plano.md");
        assert!(is_code_file("src/main.rs"));
        assert!(!is_code_file("docs/guia.md"));
    }

    #[test]
    fn uses_portuguese_mode_labels_and_tooltips() {
        assert_eq!(SearchMode::Exact.label(), "Exata");
        assert_eq!(SearchMode::Fuzzy.label(), "Aproximada");
        assert_eq!(SearchMode::Prefix.label(), "Prefixo");
        assert!(!SearchMode::Fuzzy.tooltip().is_empty());
    }

    #[test]
    fn loads_legacy_config_without_theme_field() {
        let legacy = r#"{"api_url":"http://127.0.0.1:5000","mode":"fuzzy","history":["teste"]}"#;
        let parsed: AppConfig = serde_json::from_str(legacy).expect("legacy config should parse");
        assert_eq!(parsed.theme, ThemeMode::Dark);
        assert_eq!(parsed.mode, SearchMode::Fuzzy);
        assert_eq!(parsed.history, vec!["teste"]);
    }

    #[test]
    fn normalizes_api_urls() {
        assert_eq!(normalize_api_url(""), DEFAULT_API_URL);
        assert_eq!(
            normalize_api_url("http://127.0.0.1:5000///"),
            "http://127.0.0.1:5000"
        );
        assert_eq!(normalize_api_url("localhost:8080/"), "http://localhost:8080");
    }

    #[test]
    fn computes_p50_latency_accurately() {
        let mut tracker = LatencyTracker::default();
        assert_eq!(tracker.p50(), 0.0);
        tracker.record(10.0);
        tracker.record(2.0);
        tracker.record(4.0);
        tracker.record(f64::NAN);
        assert_eq!(tracker.last(), 4.0);
        assert_eq!(tracker.p50(), 4.0);
        tracker.record(6.0);
        assert_eq!(tracker.p50(), 5.0);
    }

    #[test]
    fn deduplicates_and_caps_search_history() {
        let mut cfg = AppConfig::default();
        for i in 0..20 {
            cfg.push_history(&format!("query-{i}"));
        }
        assert_eq!(cfg.history.len(), MAX_HISTORY_ITEMS);
        assert_eq!(cfg.history[0], "query-19");

        cfg.push_history("QUERY-18");
        assert_eq!(cfg.history[0], "QUERY-18");
        assert_eq!(cfg.history.len(), MAX_HISTORY_ITEMS);
    }

    #[test]
    fn steps_selection_without_panic() {
        assert_eq!(step_selection(None, 0, 1), None);
        assert_eq!(step_selection(None, 3, 1), Some(0));
        assert_eq!(step_selection(None, 3, -1), Some(2));
        assert_eq!(step_selection(Some(2), 3, 1), Some(2));
        assert_eq!(step_selection(Some(0), 3, -1), Some(0));
        assert_eq!(step_selection(Some(0), 3, 1), Some(1));
    }

    #[test]
    fn extracts_extension_badge() {
        assert_eq!(file_extension_badge("src/Lexicon.Core/Search.cs"), "CS");
        assert_eq!(file_extension_badge("0:docs/README.md"), "MD");
        assert_eq!(file_extension_badge("Makefile"), "ARQ");
    }

    #[test]
    fn deserializes_documents_and_search_payloads() {
        let docs_json = r#"{
            "schema_version": 1,
            "total_documents": 2,
            "documents": [
                {
                    "path": "notas/handoff.md",
                    "title": "Handoff",
                    "size_bytes": 1024,
                    "last_modified_utc": "2026-12-25T12:00:00Z",
                    "snippet": "Resumo do projeto"
                }
            ]
        }"#;
        let docs: DocumentsResponse = serde_json::from_str(docs_json).expect("docs json");
        assert_eq!(docs.total_documents, 2);
        assert_eq!(docs.documents[0].title, "Handoff");

        let search_json = r#"{
            "schema_version": 1,
            "query": "bm25",
            "mode": "fuzzy",
            "total_hits": 1,
            "did_you_mean": null,
            "corrections": [],
            "latency_ms": 0.42,
            "hits": [
                {
                    "path": "docs/ranking.md",
                    "title": "Ranking",
                    "score": 3.14,
                    "snippet": "Okapi **BM25**F scoring",
                    "matched_terms": ["bm25"]
                }
            ]
        }"#;
        let res: SearchResponse = serde_json::from_str(search_json).expect("search json");
        assert_eq!(res.total_hits, 1);
    }
}
