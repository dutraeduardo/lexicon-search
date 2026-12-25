use serde::{Deserialize, Serialize};
use std::collections::VecDeque;
use std::path::PathBuf;

pub const DEFAULT_API_URL: &str = "http://127.0.0.1:5000";
pub const MAX_HISTORY_ITEMS: usize = 15;
pub const MAX_LATENCY_SAMPLES: usize = 64;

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
            Self::Exact => "Exact",
            Self::Fuzzy => "Fuzzy",
            Self::Prefix => "Prefix/Trie",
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
    let clean = path.split(':').next_back().unwrap_or(path);
    match clean.rsplit_once('.') {
        Some((_, ext)) if !ext.is_empty() && ext.len() <= 8 => ext.to_ascii_uppercase(),
        _ => "FILE".to_string(),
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

/// Rolling latency tracker for displaying current and p50 latency in ms.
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

/// Persisted local desktop preferences (API URL, preferred mode, recent queries).
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct AppConfig {
    pub api_url: String,
    pub mode: SearchMode,
    pub history: Vec<String>,
}

impl Default for AppConfig {
    fn default() -> Self {
        Self {
            api_url: DEFAULT_API_URL.to_string(),
            mode: SearchMode::Fuzzy,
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
        let spans = parse_snippet_spans("Hello **BM25F** and **Trie** search");
        assert_eq!(spans.len(), 5);
        assert!(!spans[0].highlighted);
        assert_eq!(spans[0].text, "Hello ");
        assert!(spans[1].highlighted);
        assert_eq!(spans[1].text, "BM25F");
        assert!(!spans[2].highlighted);
        assert_eq!(spans[2].text, " and ");
        assert!(spans[3].highlighted);
        assert_eq!(spans[3].text, "Trie");
        assert!(!spans[4].highlighted);
        assert_eq!(spans[4].text, " search");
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
        assert_eq!(file_extension_badge("Makefile"), "FILE");
    }

    #[test]
    fn deserializes_search_and_stats_payloads() {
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
        let parsed: Result<SearchResponse, _> = serde_json::from_str(search_json);
        assert!(parsed.is_ok());
        if let Ok(res) = parsed {
            assert_eq!(res.total_hits, 1);
            assert_eq!(res.hits.len(), 1);
        }

        let stats_json = r#"{
            "schema_version": 1,
            "total_documents": 12,
            "unique_terms": 450,
            "rss_mb": 42.5,
            "root_path": "/tmp/docs",
            "watcher": {
                "enabled": true,
                "running": true,
                "reindex_runs": 3,
                "debounce_ms": 500,
                "watched_folders": ["/tmp/docs"],
                "last_latency_ms": 1.25
            }
        }"#;
        let stats: Result<StatsResponse, _> = serde_json::from_str(stats_json);
        assert!(stats.is_ok());
        if let Ok(s) = stats {
            assert_eq!(s.total_documents, 12);
            assert!(s.watcher.running);
        }
    }
}
