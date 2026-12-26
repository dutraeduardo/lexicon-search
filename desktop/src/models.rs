use serde::{Deserialize, Serialize};
use std::collections::VecDeque;
use std::path::{Path, PathBuf};

pub const DEFAULT_API_URL: &str = "http://127.0.0.1:5000";
pub const MAX_HISTORY_ITEMS: usize = 12;
pub const MAX_FAVORITES: usize = 32;
pub const MAX_LATENCY_SAMPLES: usize = 64;
pub const CURRENT_CONFIG_VERSION: u32 = 2;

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

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, Default)]
#[serde(rename_all = "lowercase")]
pub enum SearchMode {
    #[default]
    Smart,
    Exact,
    Fuzzy,
    Prefix,
}

impl SearchMode {
    pub const ALL: [Self; 4] = [Self::Smart, Self::Exact, Self::Fuzzy, Self::Prefix];

    pub fn as_query_param(self) -> &'static str {
        match self {
            Self::Smart => "smart",
            Self::Exact => "exact",
            Self::Fuzzy => "fuzzy",
            Self::Prefix => "prefix",
        }
    }

    pub fn label(self) -> &'static str {
        match self {
            Self::Smart => "Inteligente",
            Self::Exact => "Exata",
            Self::Fuzzy => "Aproximada",
            Self::Prefix => "Prefixo",
        }
    }

    pub fn tooltip(self) -> &'static str {
        match self {
            Self::Smart => "Encontra por nome de arquivo, palavra parcial, sem acento e corrige erros automaticamente (padrão).",
            Self::Exact => "Encontra exatamente as palavras digitadas, sem variações.",
            Self::Fuzzy => "Tolera pequenos erros de digitação (1 ou 2 letras trocadas).",
            Self::Prefix => "Encontra palavras que começam com o texto que você digitou.",
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum FileTypeFilter {
    #[default]
    All,
    Markdown,
    Code,
    Config,
}

impl FileTypeFilter {
    pub const ALL: [Self; 4] = [Self::All, Self::Markdown, Self::Code, Self::Config];

    pub fn label(self) -> &'static str {
        match self {
            Self::All => "Todos",
            Self::Markdown => "Markdown (.md)",
            Self::Code => "Código (.cs, .rs, .ts, .py)",
            Self::Config => "Config (.json, .yml, .toml)",
        }
    }

    pub fn as_ext_query_param(self) -> Option<&'static str> {
        match self {
            Self::All => None,
            Self::Markdown => Some("md,markdown"),
            Self::Code => Some("cs,rs,ts,py"),
            Self::Config => Some("json,yml,yaml,toml"),
        }
    }

    pub fn matches_path(self, path: &str) -> bool {
        if self == Self::All {
            return true;
        }
        let clean = strip_multi_root_prefix(path);
        let Some((_, ext)) = clean.rsplit_once('.') else {
            return false;
        };
        let lower = ext.to_ascii_lowercase();
        match self {
            Self::All => true,
            Self::Markdown => matches!(lower.as_str(), "md" | "markdown"),
            Self::Code => matches!(lower.as_str(), "cs" | "rs" | "ts" | "py"),
            Self::Config => matches!(lower.as_str(), "json" | "yml" | "yaml" | "toml"),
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

/// Folds common Portuguese/Latin diacritics and lowercases a string while preserving character mapping.
pub fn fold_pt_lower_char(ch: char, out: &mut String) {
    if ('\u{0300}'..='\u{036F}').contains(&ch) {
        return;
    }
    let mapped = match ch {
        'á' | 'à' | 'â' | 'ã' | 'ä' | 'Á' | 'À' | 'Â' | 'Ã' | 'Ä' => Some('a'),
        'é' | 'è' | 'ê' | 'ë' | 'É' | 'È' | 'Ê' | 'Ë' => Some('e'),
        'í' | 'ì' | 'î' | 'ï' | 'Í' | 'Ì' | 'Î' | 'Ï' => Some('i'),
        'ó' | 'ò' | 'ô' | 'õ' | 'ö' | 'Ó' | 'Ò' | 'Ô' | 'Õ' | 'Ö' => Some('o'),
        'ú' | 'ù' | 'û' | 'ü' | 'Ú' | 'Ù' | 'Û' | 'Ü' => Some('u'),
        'ç' | 'Ç' => Some('c'),
        'ñ' | 'Ñ' => Some('n'),
        'ý' | 'ÿ' | 'Ý' => Some('y'),
        _ => None,
    };
    if let Some(ascii) = mapped {
        out.push(ascii);
    } else {
        for lc in ch.to_lowercase() {
            out.push(lc);
        }
    }
}

pub fn fold_pt_lower_str(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    for ch in input.chars() {
        fold_pt_lower_char(ch, &mut out);
    }
    out
}

/// Returns non-overlapping UTF-8-safe byte ranges in `text` matching any term (case- and PT-BR accent-insensitive).
pub fn find_highlight_ranges(text: &str, terms: &[String], max_matches: usize) -> Vec<(usize, usize)> {
    if text.is_empty() || terms.is_empty() || max_matches == 0 {
        return Vec::new();
    }

    // Fold diacritics and lowercase per char while tracking exact byte offsets in the original string.
    let mut folded = String::with_capacity(text.len());
    let mut map_offsets: Vec<usize> = Vec::with_capacity(text.len() + 1);
    for (byte_idx, ch) in text.char_indices() {
        let start = folded.len();
        fold_pt_lower_char(ch, &mut folded);
        let added = folded.len() - start;
        for _ in 0..added {
            map_offsets.push(byte_idx);
        }
    }
    map_offsets.push(text.len());

    let mut folded_terms: Vec<String> = terms
        .iter()
        .map(|t| fold_pt_lower_str(t.trim()))
        .filter(|t| !t.is_empty())
        .collect();
    folded_terms.sort_by_key(|t| std::cmp::Reverse(t.len()));
    folded_terms.dedup();
    if folded_terms.is_empty() {
        return Vec::new();
    }

    let mut ranges: Vec<(usize, usize)> = Vec::new();
    let mut cursor = 0;

    while cursor < folded.len() && ranges.len() < max_matches {
        let mut best: Option<(usize, usize)> = None;
        for term in &folded_terms {
            if let Some(rel) = folded[cursor..].find(term.as_str()) {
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

/// Circularly steps the active occurrence index (`Anterior` / `Próxima`) across `0..total`.
pub fn step_occurrence_index(current: Option<usize>, total: usize, delta: isize) -> Option<usize> {
    if total == 0 {
        return None;
    }
    let next = match current {
        None => {
            if delta >= 0 {
                0
            } else {
                total - 1
            }
        }
        Some(idx) => {
            let clamped = idx.min(total - 1) as isize;
            (clamped + delta).rem_euclid(total as isize) as usize
        }
    };
    Some(next)
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ActiveLineSplit<'a> {
    pub before: &'a str,
    pub active_line: &'a str,
    pub after: &'a str,
    pub active_start: usize,
    pub active_end: usize,
}

/// Splits multi-line text at `\n` boundaries around `active_range` for O(1)-widget auto-scrolling.
pub fn split_content_around_active_line(
    content: &str,
    active_range: (usize, usize),
) -> ActiveLineSplit<'_> {
    let pos = active_range.0.min(content.len());
    let safe_pos = floor_char_boundary_str(content, pos);
    let line_start = content[..safe_pos]
        .rfind('\n')
        .map(|idx| idx + 1)
        .unwrap_or(0);
    let line_end = content[safe_pos..]
        .find('\n')
        .map(|rel| safe_pos + rel)
        .unwrap_or(content.len());

    ActiveLineSplit {
        before: &content[..line_start],
        active_line: &content[line_start..line_end],
        after: &content[line_end..],
        active_start: line_start,
        active_end: line_end,
    }
}

fn floor_char_boundary_str(s: &str, mut idx: usize) -> usize {
    idx = idx.min(s.len());
    while idx > 0 && !s.is_char_boundary(idx) {
        idx -= 1;
    }
    idx
}

fn ceil_char_boundary_str(s: &str, mut idx: usize) -> usize {
    idx = idx.min(s.len());
    while idx < s.len() && !s.is_char_boundary(idx) {
        idx += 1;
    }
    idx
}

/// Extracts a clean excerpt around the active match (or strips `**` markers from a search snippet).
pub fn extract_copy_excerpt(
    content: &str,
    active_range: Option<(usize, usize)>,
    fallback_snippet: &str,
) -> String {
    if !content.is_empty() {
        if let Some((start, end)) = active_range {
            if start < content.len() {
                let s = floor_char_boundary_str(content, start);
                let e = ceil_char_boundary_str(content, end.max(s));
                let line_start = content[..s].rfind('\n').map(|i| i + 1).unwrap_or(0);
                let prev_line_start = if line_start > 1 {
                    content[..line_start - 1]
                        .rfind('\n')
                        .map(|i| i + 1)
                        .unwrap_or(0)
                } else {
                    0
                };
                let line_end = content[e..]
                    .find('\n')
                    .map(|rel| e + rel)
                    .unwrap_or(content.len());
                let next_line_end = if line_end < content.len() {
                    content[line_end + 1..]
                        .find('\n')
                        .map(|rel| line_end + 1 + rel)
                        .unwrap_or(content.len())
                } else {
                    content.len()
                };
                let excerpt = content[prev_line_start..next_line_end].trim();
                if !excerpt.is_empty() {
                    return excerpt.to_string();
                }
            }
        }
    }

    if !fallback_snippet.trim().is_empty() {
        let joined: String = parse_snippet_spans(fallback_snippet)
            .into_iter()
            .map(|sp| sp.text)
            .collect();
        let trimmed = joined.trim();
        if !trimmed.is_empty() {
            return trimmed.to_string();
        }
    }

    let end = floor_char_boundary_str(content, 280);
    content[..end].trim().to_string()
}

/// Resolves a relative or multi-root (`0:path`) API document path into a local filesystem `PathBuf`.
pub fn resolve_local_full_path(
    api_path: &str,
    watched_folders: &[String],
    root_path: &str,
    preview: Option<&PreviewResponse>,
) -> Option<PathBuf> {
    if let Some(prev) = preview {
        if prev.path == api_path && !prev.full_path.trim().is_empty() {
            return Some(PathBuf::from(prev.full_path.trim()));
        }
    }

    if let Some((prefix, rest)) = api_path.split_once(':') {
        if !prefix.is_empty() && prefix.chars().all(|c| c.is_ascii_digit()) {
            if let Ok(idx) = prefix.parse::<usize>() {
                if let Some(folder) = watched_folders.get(idx) {
                    if !folder.trim().is_empty() {
                        return Some(Path::new(folder.trim()).join(rest));
                    }
                }
            }
        }
    }

    let clean = strip_multi_root_prefix(api_path).trim();
    if clean.is_empty() {
        return None;
    }
    let candidate = Path::new(clean);
    if candidate.is_absolute() {
        return Some(candidate.to_path_buf());
    }

    if let Some(first) = watched_folders.first() {
        if !first.trim().is_empty() {
            return Some(Path::new(first.trim()).join(clean));
        }
    }

    if !root_path.trim().is_empty() {
        return Some(Path::new(root_path.trim()).join(clean));
    }

    None
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct CommonFolderShortcut {
    pub label: String,
    pub path: PathBuf,
    pub is_empty: bool,
}

/// Expands a leading `~` or `~/` using the provided home directory (or `dirs::home_dir()`).
pub fn expand_tilde_path(raw: &str, home_override: Option<&Path>) -> String {
    let trimmed = raw.trim();
    if trimmed == "~" || trimmed.starts_with("~/") || trimmed.starts_with("~\\") {
        let home = home_override
            .map(Path::to_path_buf)
            .or_else(dirs::home_dir);
        if let Some(h) = home {
            if trimmed == "~" {
                return h.to_string_lossy().into_owned();
            }
            return h.join(&trimmed[2..]).to_string_lossy().into_owned();
        }
    }
    trimmed.to_string()
}

/// Checks whether a directory contains at least one indexable text/code/config file (bounded fast scan).
pub fn directory_has_indexable_files(dir: &Path) -> bool {
    const IGNORED_DIRS: &[&str] = &[
        ".git",
        ".hg",
        ".svn",
        "node_modules",
        "bin",
        "obj",
        "target",
        ".godot",
        "dist",
        "build",
        "__pycache__",
        ".venv",
        "venv",
        ".idea",
        ".vs",
        "TestResults",
    ];
    const ALLOWED_EXTS: &[&str] = &[
        "md", "markdown", "cs", "rs", "py", "ts", "tsx", "js", "jsx", "txt", "json", "yml",
        "yaml", "toml", "sql", "sh",
    ];

    let mut stack = vec![dir.to_path_buf()];
    let mut visited = 0_usize;

    while let Some(current) = stack.pop() {
        let Ok(entries) = std::fs::read_dir(&current) else {
            continue;
        };
        for entry in entries.flatten() {
            visited += 1;
            if visited > 1500 {
                // Bounded scan: treat large directories as non-empty so UI never stalls.
                return true;
            }
            let Ok(ft) = entry.file_type() else {
                continue;
            };
            if ft.is_symlink() {
                continue;
            }
            let name = entry.file_name();
            let name_str = name.to_string_lossy();
            if ft.is_dir() {
                if !IGNORED_DIRS.iter().any(|ig| ig.eq_ignore_ascii_case(&name_str)) {
                    stack.push(entry.path());
                }
            } else if ft.is_file() {
                if let Some((_, ext)) = name_str.rsplit_once('.') {
                    if ALLOWED_EXTS.iter().any(|al| al.eq_ignore_ascii_case(ext)) {
                        return true;
                    }
                }
            }
        }
    }

    false
}

/// Discovers common user directories (`~/SecondBrain`, `~/projetos`, `~/Documentos`, `~/CerebroMae`) that exist on disk.
pub fn discover_common_folders(home: &Path) -> Vec<CommonFolderShortcut> {
    const CANDIDATES: &[&str] = &["SecondBrain", "projetos", "Documentos", "CerebroMae"];
    let mut out = Vec::new();
    for name in CANDIDATES {
        let candidate = home.join(name);
        if candidate.is_dir() {
            let is_empty = !directory_has_indexable_files(&candidate);
            out.push(CommonFolderShortcut {
                label: format!("~/{name}"),
                path: candidate,
                is_empty,
            });
        }
    }
    out
}

/// Validates a candidate directory before adding it to watched folders, returning a clear PT-BR error if missing or empty.
pub fn validate_folder_candidate(raw: &str, home_override: Option<&Path>) -> Result<String, String> {
    let expanded = expand_tilde_path(raw, home_override);
    if expanded.is_empty() {
        return Err("Informe o caminho de uma pasta.".to_string());
    }
    let path = Path::new(&expanded);
    if !path.exists() {
        return Err(format!("A pasta \"{}\" não existe.", expanded));
    }
    if !path.is_dir() {
        return Err(format!("O caminho \"{}\" não é uma pasta.", expanded));
    }

    let mut has_any_entry = false;
    if let Ok(mut rd) = std::fs::read_dir(path) {
        has_any_entry = rd.next().is_some();
    }
    let friendly = friendly_folder_name(&expanded);
    if !has_any_entry {
        return Err(format!(
            "A pasta \"{friendly}\" está vazia — adicione arquivos nela ou escolha outra pasta."
        ));
    }
    if !directory_has_indexable_files(path) {
        return Err(format!(
            "A pasta \"{friendly}\" está vazia de arquivos compatíveis (.md, .txt, código ou config)."
        ));
    }

    Ok(expanded)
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

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct FavoriteItem {
    pub path: String,
    pub title: String,
}

/// Persisted local desktop preferences (API URL, preferred mode, theme, recent queries, pinned favorites).
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct AppConfig {
    #[serde(default)]
    pub config_version: u32,
    pub api_url: String,
    #[serde(default)]
    pub mode: SearchMode,
    #[serde(default)]
    pub theme: ThemeMode,
    #[serde(default)]
    pub history: Vec<String>,
    #[serde(default)]
    pub favorites: Vec<FavoriteItem>,
}

impl Default for AppConfig {
    fn default() -> Self {
        Self {
            config_version: CURRENT_CONFIG_VERSION,
            api_url: DEFAULT_API_URL.to_string(),
            mode: SearchMode::Smart,
            theme: ThemeMode::Dark,
            history: Vec::new(),
            favorites: Vec::new(),
        }
    }
}

impl AppConfig {
    pub fn from_json_migrated(raw: &str) -> Self {
        let Ok(mut parsed) = serde_json::from_str::<Self>(raw) else {
            return Self::default();
        };
        if parsed.config_version < CURRENT_CONFIG_VERSION {
            parsed.mode = SearchMode::Smart;
            parsed.config_version = CURRENT_CONFIG_VERSION;
        }
        parsed
    }

    pub fn is_favorite(&self, path: &str) -> bool {
        let clean = strip_multi_root_prefix(path);
        self.favorites
            .iter()
            .any(|f| f.path == path || strip_multi_root_prefix(&f.path) == clean)
    }

    pub fn toggle_favorite(&mut self, path: &str, title: &str) -> bool {
        let clean = strip_multi_root_prefix(path);
        if let Some(pos) = self
            .favorites
            .iter()
            .position(|f| f.path == path || strip_multi_root_prefix(&f.path) == clean)
        {
            self.favorites.remove(pos);
            false
        } else {
            let display_title = if title.trim().is_empty() {
                friendly_folder_name(clean)
            } else {
                title.trim().to_string()
            };
            self.favorites.insert(
                0,
                FavoriteItem {
                    path: path.to_string(),
                    title: display_title,
                },
            );
            self.favorites.truncate(MAX_FAVORITES);
            true
        }
    }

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
        let Ok(raw) = std::fs::read_to_string(&path) else {
            return Self::default();
        };
        let raw_has_v2 = raw.contains("\"config_version\"");
        let cfg = Self::from_json_migrated(&raw);
        if !raw_has_v2 {
            cfg.save();
        }
        cfg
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

    #[test]
    fn smart_mode_is_default_and_chips_filter_extensions() {
        assert_eq!(SearchMode::default(), SearchMode::Smart);
        assert_eq!(SearchMode::Smart.as_query_param(), "smart");
        assert_eq!(SearchMode::Smart.label(), "Inteligente");
        assert!(!SearchMode::Smart.tooltip().is_empty());
        assert_eq!(
            SearchMode::ALL,
            [
                SearchMode::Smart,
                SearchMode::Exact,
                SearchMode::Fuzzy,
                SearchMode::Prefix
            ]
        );

        let def_cfg = AppConfig::default();
        assert_eq!(def_cfg.mode, SearchMode::Smart);
        assert_eq!(def_cfg.config_version, CURRENT_CONFIG_VERSION);

        // Legacy v1 config migrates default fuzzy mode to Smart once
        let legacy_v1 = r#"{"api_url":"http://127.0.0.1:5000","mode":"fuzzy","history":["nota"]}"#;
        let migrated = AppConfig::from_json_migrated(legacy_v1);
        assert_eq!(migrated.mode, SearchMode::Smart);
        assert_eq!(migrated.config_version, CURRENT_CONFIG_VERSION);

        // v2 config preserves explicit user choice (e.g. Exact)
        let explicit_v2 =
            r#"{"config_version":2,"api_url":"http://127.0.0.1:5000","mode":"exact","history":[]}"#;
        let kept = AppConfig::from_json_migrated(explicit_v2);
        assert_eq!(kept.mode, SearchMode::Exact);

        assert_eq!(FileTypeFilter::All.label(), "Todos");
        assert_eq!(FileTypeFilter::Markdown.label(), "Markdown (.md)");
        assert_eq!(FileTypeFilter::Code.label(), "Código (.cs, .rs, .ts, .py)");
        assert_eq!(FileTypeFilter::Config.label(), "Config (.json, .yml, .toml)");

        assert_eq!(FileTypeFilter::All.as_ext_query_param(), None);
        assert_eq!(FileTypeFilter::Code.as_ext_query_param(), Some("cs,rs,ts,py"));

        assert!(FileTypeFilter::Markdown.matches_path("0:docs/handoff.md"));
        assert!(!FileTypeFilter::Markdown.matches_path("src/app.rs"));
        assert!(FileTypeFilter::Code.matches_path("desktop/src/app.rs"));
        assert!(FileTypeFilter::Code.matches_path("src/Program.cs"));
        assert!(FileTypeFilter::Code.matches_path("scripts/tool.py"));
        assert!(FileTypeFilter::Code.matches_path("ui/index.ts"));
        assert!(!FileTypeFilter::Code.matches_path("config.toml"));
        assert!(FileTypeFilter::Config.matches_path("config.toml"));
        assert!(FileTypeFilter::Config.matches_path("appsettings.json"));
        assert!(FileTypeFilter::Config.matches_path(".github/workflows/ci.yml"));
    }

    #[test]
    fn discovers_common_folders_and_validates_empty_directories() {
        let unique = format!(
            "lexicon-rust-folders-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map(|d| d.as_nanos())
                .unwrap_or(0)
        );
        let fake_home = std::env::temp_dir().join(unique);
        let sb = fake_home.join("SecondBrain");
        let proj = fake_home.join("projetos");
        let mae = fake_home.join("CerebroMae");
        std::fs::create_dir_all(&sb).expect("create SecondBrain");
        std::fs::create_dir_all(&proj).expect("create empty projetos");
        std::fs::create_dir_all(&mae).expect("create CerebroMae");
        std::fs::write(sb.join("index.md"), "# Wiki").expect("write md");
        std::fs::write(mae.join("saude.md"), "# Saúde").expect("write md");

        let shortcuts = discover_common_folders(&fake_home);
        let names: Vec<&str> = shortcuts.iter().map(|s| s.label.as_str()).collect();
        assert_eq!(names, vec!["~/SecondBrain", "~/projetos", "~/CerebroMae"]);
        assert!(!shortcuts[0].is_empty);
        assert!(shortcuts[1].is_empty);
        assert!(!shortcuts[2].is_empty);

        let expanded = expand_tilde_path("~/SecondBrain", Some(&fake_home));
        assert_eq!(expanded, sb.to_string_lossy());

        assert!(validate_folder_candidate("~/SecondBrain", Some(&fake_home)).is_ok());
        let empty_err =
            validate_folder_candidate("~/projetos", Some(&fake_home)).expect_err("empty folder");
        assert!(empty_err.to_lowercase().contains("vazia"));

        let missing_err = validate_folder_candidate("~/NaoExiste", Some(&fake_home))
            .expect_err("missing folder");
        assert!(missing_err.to_lowercase().contains("não existe"));

        let _ = std::fs::remove_dir_all(&fake_home);
    }

    #[test]
    fn persists_favorites_resolves_paths_and_extracts_excerpts() {
        let mut cfg = AppConfig::default();
        assert!(!cfg.is_favorite("docs/handoff.md"));
        assert!(cfg.toggle_favorite("docs/handoff.md", "Handoff"));
        assert!(cfg.is_favorite("docs/handoff.md"));

        let raw = serde_json::to_string(&cfg).expect("serialize favorites");
        let reloaded: AppConfig = serde_json::from_str(&raw).expect("deserialize favorites");
        assert!(reloaded.is_favorite("docs/handoff.md"));
        assert_eq!(reloaded.favorites[0].title, "Handoff");

        assert!(!cfg.toggle_favorite("docs/handoff.md", "Handoff"));
        assert!(!cfg.is_favorite("docs/handoff.md"));

        let folders = vec!["/home/linux/SecondBrain".to_string(), "/home/linux/projetos".to_string()];
        assert_eq!(
            resolve_local_full_path("notas/dia.md", &folders[..1], "", None),
            Some(PathBuf::from("/home/linux/SecondBrain/notas/dia.md"))
        );
        assert_eq!(
            resolve_local_full_path("1:lexicon/app.rs", &folders, "", None),
            Some(PathBuf::from("/home/linux/projetos/lexicon/app.rs"))
        );

        let content = "Linha 1 introdutória.\nLinha 2 com Configuração de Saúde importante.\nLinha 3 final.";
        let start = content.find("Configuração").expect("find word");
        let end = start + "Configuração".len();
        let excerpt = extract_copy_excerpt(content, Some((start, end)), "");
        assert!(excerpt.contains("Configuração de Saúde"));

        let from_snippet = extract_copy_excerpt("", None, "Resumo **BM25F** sem marcadores");
        assert_eq!(from_snippet, "Resumo BM25F sem marcadores");
    }

    #[test]
    fn accent_insensitive_preview_matches_and_occurrence_navigation() {
        let text = "Configuração inicial\nRotina de Saúde da Mãe\nMais saúde diária";
        let terms = vec![
            "configuracao".to_string(),
            "saude".to_string(),
            "mae".to_string(),
        ];
        let ranges = find_highlight_ranges(text, &terms, 50);
        assert_eq!(ranges.len(), 4);
        assert_eq!(&text[ranges[0].0..ranges[0].1], "Configuração");
        assert_eq!(&text[ranges[1].0..ranges[1].1], "Saúde");
        assert_eq!(&text[ranges[2].0..ranges[2].1], "Mãe");
        assert_eq!(&text[ranges[3].0..ranges[3].1], "saúde");

        assert_eq!(step_occurrence_index(None, 0, 1), None);
        assert_eq!(step_occurrence_index(Some(0), 4, 1), Some(1));
        assert_eq!(step_occurrence_index(Some(3), 4, 1), Some(0));
        assert_eq!(step_occurrence_index(Some(0), 4, -1), Some(3));

        let split = split_content_around_active_line(text, ranges[1]);
        assert_eq!(split.before, "Configuração inicial\n");
        assert_eq!(split.active_line, "Rotina de Saúde da Mãe");
        assert_eq!(split.after, "\nMais saúde diária");
        assert_eq!(split.active_start, "Configuração inicial\n".len());
    }
}
