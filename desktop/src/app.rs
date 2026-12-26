use crate::client::{ClientError, LexiconClient};
use crate::models::{
    discover_common_folders, empty_search_location_label, extract_copy_excerpt,
    extract_highlight_terms, file_extension_badge, find_highlight_ranges, format_file_size_pt,
    friendly_folder_name, is_code_file, normalize_api_url, parse_snippet_spans,
    resolve_local_full_path, split_content_around_active_line, step_occurrence_index,
    step_selection, strip_multi_root_prefix, validate_folder_candidate, AppConfig,
    CommonFolderShortcut, DocumentListItem, DocumentsResponse, FileTypeFilter, FoldersResponse,
    LatencyTracker, PreviewResponse, ReindexResponse, SearchMode, SearchResponse, StatsResponse,
    SuggestResponse, SuggestionItem, ThemeMode,
};
use crate::theme::{
    apply_theme, paint_close_icon, paint_file_icon, paint_folder_icon, paint_gear_icon,
    paint_search_icon, paint_sidebar_icon, paint_star_icon, Palette,
};
use eframe::egui::{
    self, vec2, Align, Align2, Color32, CornerRadius, FontId, Key, Layout, Margin, RichText,
    ScrollArea, Sense, Stroke, TextFormat,
};
use std::path::Path;
use std::process::Command;
use std::sync::mpsc::{self, Receiver, Sender};
use std::thread;
use std::time::{Duration, Instant};

const DEBOUNCE_MS: u64 = 120;
const STATS_REFRESH_SECS: u64 = 6;
const RECENT_DOCS_LIMIT: usize = 60;
const MAX_PREVIEW_HIGHLIGHTS: usize = 300;

enum WorkerEvent {
    Search {
        req_id: u64,
        result: Result<SearchResponse, ClientError>,
    },
    Suggest {
        req_id: u64,
        result: Result<SuggestResponse, ClientError>,
    },
    Documents(Result<DocumentsResponse, ClientError>),
    Stats(Result<StatsResponse, ClientError>),
    Preview {
        path: String,
        result: Result<PreviewResponse, ClientError>,
    },
    Reindex(Result<ReindexResponse, ClientError>),
    FoldersUpdated(Result<FoldersResponse, ClientError>),
}

#[derive(Clone, Copy)]
enum ToastKind {
    Success,
    Error,
}

pub struct LexiconDesktopApp {
    client: LexiconClient,
    tx: Sender<WorkerEvent>,
    rx: Receiver<WorkerEvent>,
    config: AppConfig,

    api_url_input: String,
    api_online: bool,
    last_stats_poll: Instant,
    docs_loaded_once: bool,
    docs_endpoint_missing: bool,

    query: String,
    active_search_terms: Vec<String>,
    file_filter: FileTypeFilter,
    focus_search_next: bool,
    debounce_deadline: Option<Instant>,
    search_req_id: u64,
    suggest_req_id: u64,
    searching: bool,
    loading_docs: bool,
    reindexing: bool,
    loading_preview: bool,

    indexed_docs: Vec<DocumentListItem>,
    selected_doc: Option<usize>,

    search_result: Option<SearchResponse>,
    suggestions: Vec<SuggestionItem>,
    show_suggestions: bool,
    selected_suggestion: Option<usize>,
    selected_hit: Option<usize>,

    stats: StatsResponse,
    latency: LatencyTracker,

    preview: Option<PreviewResponse>,
    preview_error: Option<String>,
    preview_find_query: String,
    preview_active_occ: Option<usize>,
    preview_scroll_to_active: bool,
    last_error: Option<String>,

    toast: Option<(String, ToastKind, Instant)>,

    adding_folder: bool,
    new_folder_input: String,
    folder_validation_error: Option<String>,
    common_folders: Vec<CommonFolderShortcut>,
    focus_folder_next: bool,
    editable_folders: Vec<String>,
    folders_dirty: bool,

    show_sidebar: bool,
    show_settings: bool,
}

impl LexiconDesktopApp {
    pub fn new(cc: &eframe::CreationContext<'_>) -> Self {
        let config = AppConfig::load();
        apply_theme(&cc.egui_ctx, config.theme);

        let (tx, rx) = mpsc::channel();
        let api_url_input = config.api_url.clone();
        let client = LexiconClient::new();
        let common_folders = dirs::home_dir()
            .map(|h| discover_common_folders(&h))
            .unwrap_or_default();

        let mut app = Self {
            client,
            tx,
            rx,
            config,
            api_url_input,
            api_online: false,
            last_stats_poll: Instant::now() - Duration::from_secs(STATS_REFRESH_SECS),
            docs_loaded_once: false,
            docs_endpoint_missing: false,
            query: String::new(),
            active_search_terms: Vec::new(),
            file_filter: FileTypeFilter::All,
            focus_search_next: true,
            debounce_deadline: None,
            search_req_id: 0,
            suggest_req_id: 0,
            searching: false,
            loading_docs: false,
            reindexing: false,
            loading_preview: false,
            indexed_docs: Vec::new(),
            selected_doc: None,
            search_result: None,
            suggestions: Vec::new(),
            show_suggestions: false,
            selected_suggestion: None,
            selected_hit: None,
            stats: StatsResponse::default(),
            latency: LatencyTracker::default(),
            preview: None,
            preview_error: None,
            preview_find_query: String::new(),
            preview_active_occ: None,
            preview_scroll_to_active: false,
            last_error: None,
            toast: None,
            adding_folder: false,
            new_folder_input: String::new(),
            folder_validation_error: None,
            common_folders,
            focus_folder_next: false,
            editable_folders: Vec::new(),
            folders_dirty: false,
            show_sidebar: true,
            show_settings: false,
        };

        app.spawn_stats(&cc.egui_ctx);
        app.spawn_documents(&cc.egui_ctx);
        app
    }

    fn palette(&self) -> Palette {
        Palette::for_mode(self.config.theme)
    }

    fn base_url(&self) -> String {
        normalize_api_url(&self.config.api_url)
    }

    fn show_toast(&mut self, msg: impl Into<String>, kind: ToastKind) {
        self.toast = Some((msg.into(), kind, Instant::now() + Duration::from_secs(3)));
    }

    fn clear_search(&mut self) {
        self.query.clear();
        self.active_search_terms.clear();
        self.debounce_deadline = None;
        self.search_result = None;
        self.suggestions.clear();
        self.show_suggestions = false;
        self.selected_suggestion = None;
        self.selected_hit = None;
        self.searching = false;
        self.focus_search_next = true;
    }

    fn schedule_search(&mut self) {
        let trimmed = self.query.trim();
        if trimmed.is_empty() {
            self.active_search_terms.clear();
            self.debounce_deadline = None;
            self.search_result = None;
            self.suggestions.clear();
            self.show_suggestions = false;
            self.selected_suggestion = None;
            self.selected_hit = None;
            self.searching = false;
            return;
        }
        self.debounce_deadline = Some(Instant::now() + Duration::from_millis(DEBOUNCE_MS));
    }

    fn trigger_search_now(&mut self, ctx: &egui::Context, save_history: bool) {
        let trimmed = self.query.trim().to_string();
        if trimmed.is_empty() {
            self.clear_search();
            return;
        }

        if save_history {
            self.config.push_history(&trimmed);
            self.config.save();
        }

        self.debounce_deadline = None;
        self.searching = true;
        self.last_error = None;
        self.active_search_terms = extract_highlight_terms(&trimmed, &[]);
        self.search_req_id = self.search_req_id.wrapping_add(1);
        self.suggest_req_id = self.suggest_req_id.wrapping_add(1);

        let search_id = self.search_req_id;
        let suggest_id = self.suggest_req_id;
        let mode = self.config.mode;
        let filter = self.file_filter;
        let base_url = self.base_url();

        let client_s = self.client.clone();
        let tx_s = self.tx.clone();
        let ctx_s = ctx.clone();
        let q_s = trimmed.clone();
        thread::spawn(move || {
            let result = client_s.search(&base_url, &q_s, mode, filter, 30);
            let _ = tx_s.send(WorkerEvent::Search {
                req_id: search_id,
                result,
            });
            ctx_s.request_repaint();
        });

        let client_t = self.client.clone();
        let tx_t = self.tx.clone();
        let ctx_t = ctx.clone();
        let base_url_t = self.base_url();
        let prefix_token = trimmed
            .split_whitespace()
            .next_back()
            .unwrap_or(&trimmed)
            .to_string();
        thread::spawn(move || {
            let result = client_t.suggest(&base_url_t, &prefix_token, 6);
            let _ = tx_t.send(WorkerEvent::Suggest {
                req_id: suggest_id,
                result,
            });
            ctx_t.request_repaint();
        });
    }

    fn spawn_documents(&mut self, ctx: &egui::Context) {
        if self.loading_docs {
            return;
        }
        self.loading_docs = true;
        let client = self.client.clone();
        let tx = self.tx.clone();
        let ctx_c = ctx.clone();
        let base_url = self.base_url();
        thread::spawn(move || {
            let result = client.list_documents(&base_url, RECENT_DOCS_LIMIT);
            let _ = tx.send(WorkerEvent::Documents(result));
            ctx_c.request_repaint();
        });
    }

    fn spawn_stats(&mut self, ctx: &egui::Context) {
        self.last_stats_poll = Instant::now();
        let client = self.client.clone();
        let tx = self.tx.clone();
        let ctx_c = ctx.clone();
        let base_url = self.base_url();
        thread::spawn(move || {
            let result = client.stats(&base_url);
            let _ = tx.send(WorkerEvent::Stats(result));
            ctx_c.request_repaint();
        });
    }

    fn spawn_preview(&mut self, ctx: &egui::Context, path: String) {
        self.loading_preview = true;
        self.preview_error = None;
        let client = self.client.clone();
        let tx = self.tx.clone();
        let ctx_c = ctx.clone();
        let base_url = self.base_url();
        thread::spawn(move || {
            let result = client.preview(&base_url, &path);
            let _ = tx.send(WorkerEvent::Preview { path, result });
            ctx_c.request_repaint();
        });
    }

    fn spawn_reindex(&mut self, ctx: &egui::Context) {
        if self.reindexing {
            return;
        }
        self.reindexing = true;
        let client = self.client.clone();
        let tx = self.tx.clone();
        let ctx_c = ctx.clone();
        let base_url = self.base_url();
        thread::spawn(move || {
            let result = client.reindex(&base_url);
            let _ = tx.send(WorkerEvent::Reindex(result));
            ctx_c.request_repaint();
        });
    }

    fn spawn_update_folders(&mut self, ctx: &egui::Context) {
        let folders = self.editable_folders.clone();
        let client = self.client.clone();
        let tx = self.tx.clone();
        let ctx_c = ctx.clone();
        let base_url = self.base_url();
        thread::spawn(move || {
            let result = client.update_folders(&base_url, &folders);
            let _ = tx.send(WorkerEvent::FoldersUpdated(result));
            ctx_c.request_repaint();
        });
    }

    fn drain_events(&mut self, ctx: &egui::Context) {
        while let Ok(event) = self.rx.try_recv() {
            match event {
                WorkerEvent::Search { req_id, result } => {
                    if req_id != self.search_req_id {
                        continue;
                    }
                    self.searching = false;
                    match result {
                        Ok(res) => {
                            self.api_online = true;
                            self.latency.record(res.latency_ms);
                            self.selected_hit = if res.hits.is_empty() { None } else { Some(0) };
                            if let Some(first) = res.hits.first() {
                                self.active_search_terms =
                                    extract_highlight_terms(&res.query, &first.matched_terms);
                                let p = first.path.clone();
                                self.spawn_preview(ctx, p);
                            } else {
                                self.active_search_terms =
                                    extract_highlight_terms(&res.query, &[]);
                                self.preview = None;
                                self.preview_error = None;
                            }
                            self.search_result = Some(res);
                            self.last_error = None;
                        }
                        Err(err) => {
                            if matches!(err, ClientError::Connection(_)) {
                                self.api_online = false;
                            }
                            self.last_error = Some(err.friendly_message());
                        }
                    }
                }
                WorkerEvent::Suggest { req_id, result } => {
                    if req_id != self.suggest_req_id {
                        continue;
                    }
                    if let Ok(res) = result {
                        self.suggestions = res.suggestions;
                        self.show_suggestions =
                            !self.suggestions.is_empty() && !self.query.trim().is_empty();
                        self.selected_suggestion = None;
                    }
                }
                WorkerEvent::Documents(result) => {
                    self.loading_docs = false;
                    self.docs_loaded_once = true;
                    match result {
                        Ok(res) => {
                            self.api_online = true;
                            self.docs_endpoint_missing = false;
                            self.indexed_docs = res.documents;
                            if self.search_result.is_none() && self.preview.is_none() {
                                if let Some(first) = self.indexed_docs.first() {
                                    self.selected_doc = Some(0);
                                    let p = first.path.clone();
                                    self.spawn_preview(ctx, p);
                                }
                            }
                        }
                        Err(ClientError::NotFound(_)) => {
                            self.docs_endpoint_missing = true;
                            self.indexed_docs.clear();
                        }
                        Err(ClientError::Connection(_)) => {
                            self.api_online = false;
                        }
                        Err(_) => {}
                    }
                }
                WorkerEvent::Stats(result) => match result {
                    Ok(stats) => {
                        let was_offline = !self.api_online;
                        self.api_online = true;
                        if !self.folders_dirty {
                            if !stats.watcher.watched_folders.is_empty() {
                                self.editable_folders = stats.watcher.watched_folders.clone();
                            } else if !stats.root_path.is_empty() {
                                self.editable_folders = vec![stats.root_path.clone()];
                            }
                        }
                        let count_changed = stats.total_documents != self.stats.total_documents;
                        self.stats = stats;
                        if was_offline || (count_changed && !self.loading_docs) {
                            self.last_error = None;
                            self.spawn_documents(ctx);
                        }
                    }
                    Err(err) => {
                        self.api_online = false;
                        if self.last_error.is_none() && self.query.trim().is_empty() {
                            self.last_error = Some(err.friendly_message());
                        }
                    }
                },
                WorkerEvent::Preview { path, result } => {
                    self.loading_preview = false;
                    match result {
                        Ok(prev) => {
                            let same_file = self
                                .preview
                                .as_ref()
                                .is_some_and(|cur| cur.path == prev.path);
                            if !same_file {
                                self.preview_active_occ = None;
                                self.preview_scroll_to_active = false;
                            }
                            self.preview = Some(prev);
                            self.preview_error = None;
                        }
                        Err(err) => {
                            self.preview = None;
                            self.preview_active_occ = None;
                            let clean = strip_multi_root_prefix(&path);
                            self.preview_error = Some(format!(
                                "Não foi possível abrir a visualização de \"{clean}\": {}",
                                err.friendly_message()
                            ));
                        }
                    }
                }
                WorkerEvent::Reindex(result) => {
                    self.reindexing = false;
                    match result {
                        Ok(rep) => {
                            self.api_online = true;
                            self.show_toast(
                                format!(
                                    "Índice atualizado: {} arquivos prontos para busca.",
                                    rep.total_documents
                                ),
                                ToastKind::Success,
                            );
                            self.spawn_stats(ctx);
                            self.spawn_documents(ctx);
                            if !self.query.trim().is_empty() {
                                self.trigger_search_now(ctx, false);
                            }
                        }
                        Err(err) => {
                            let msg = err.friendly_message();
                            self.last_error = Some(msg.clone());
                            self.show_toast(format!("Falha ao atualizar índice: {msg}"), ToastKind::Error);
                        }
                    }
                }
                WorkerEvent::FoldersUpdated(result) => match result {
                    Ok(res) => {
                        self.folders_dirty = false;
                        self.editable_folders = res.watched_folders;
                        self.show_toast(
                            "Pastas monitoradas atualizadas com sucesso.",
                            ToastKind::Success,
                        );
                        self.spawn_stats(ctx);
                        self.spawn_documents(ctx);
                        if !self.query.trim().is_empty() {
                            self.trigger_search_now(ctx, false);
                        }
                    }
                    Err(err) => {
                        let msg = err.friendly_message();
                        self.last_error = Some(msg.clone());
                        self.show_toast(
                            format!("Não foi possível aplicar as pastas: {msg}"),
                            ToastKind::Error,
                        );
                    }
                },
            }
        }
    }

    fn apply_suggestion(&mut self, ctx: &egui::Context, term: &str) {
        let mut parts: Vec<String> = self
            .query
            .split_whitespace()
            .map(ToString::to_string)
            .collect();
        if let Some(last) = parts.last_mut() {
            *last = term.to_string();
            self.query = parts.join(" ");
        } else {
            self.query = term.to_string();
        }
        self.show_suggestions = false;
        self.selected_suggestion = None;
        self.focus_search_next = true;
        self.trigger_search_now(ctx, true);
    }

    fn handle_keyboard(&mut self, ctx: &egui::Context) {
        let ctrl_k = ctx.input(|i| i.modifiers.command && i.key_pressed(Key::K));
        let slash = ctx.input(|i| !i.modifiers.any() && i.key_pressed(Key::Slash));
        if ctrl_k || (slash && !ctx.wants_keyboard_input()) {
            self.focus_search_next = true;
        }

        if ctx.input(|i| i.key_pressed(Key::Escape)) {
            if self.show_settings {
                self.show_settings = false;
                return;
            }
            if self.adding_folder {
                self.adding_folder = false;
                self.new_folder_input.clear();
                self.folder_validation_error = None;
                return;
            }
            if self.show_suggestions {
                self.show_suggestions = false;
                self.selected_suggestion = None;
                return;
            }
            if !self.preview_find_query.is_empty() {
                self.preview_find_query.clear();
                self.preview_active_occ = None;
                return;
            }
            if !self.query.is_empty() {
                self.clear_search();
                return;
            }
        }

        if self.show_settings {
            return;
        }

        let down = ctx.input(|i| i.key_pressed(Key::ArrowDown));
        let up = ctx.input(|i| i.key_pressed(Key::ArrowUp));
        let enter = ctx.input(|i| i.key_pressed(Key::Enter));

        if self.show_suggestions && !self.suggestions.is_empty() {
            if down {
                self.selected_suggestion =
                    step_selection(self.selected_suggestion, self.suggestions.len(), 1);
                return;
            } else if up {
                self.selected_suggestion =
                    step_selection(self.selected_suggestion, self.suggestions.len(), -1);
                return;
            } else if enter {
                if let Some(idx) = self.selected_suggestion {
                    if let Some(item) = self.suggestions.get(idx) {
                        let term = item.term.clone();
                        self.apply_suggestion(ctx, &term);
                        return;
                    }
                }
            }
        }

        if let Some(res) = self.search_result.as_ref() {
            if !res.hits.is_empty() && (down || up || enter) {
                let len = res.hits.len();
                if enter && self.debounce_deadline.is_none() && self.query.trim() == res.query.trim()
                {
                    if let Some(idx) = self.selected_hit {
                        if let Some(hit) = res.hits.get(idx) {
                            let path = hit.path.clone();
                            self.open_api_document(&path);
                            return;
                        }
                    }
                }
                let mut to_preview: Option<(String, Vec<String>, String)> = None;
                if down {
                    self.selected_hit = step_selection(self.selected_hit, len, 1);
                } else if up {
                    self.selected_hit = step_selection(self.selected_hit, len, -1);
                }
                if down || up {
                    if let Some(idx) = self.selected_hit {
                        if let Some(hit) = res.hits.get(idx) {
                            to_preview = Some((
                                hit.path.clone(),
                                hit.matched_terms.clone(),
                                res.query.clone(),
                            ));
                        }
                    }
                }
                if let Some((path, matched, q)) = to_preview {
                    self.active_search_terms = extract_highlight_terms(&q, &matched);
                    self.spawn_preview(ctx, path);
                }
            }
        } else if self.query.trim().is_empty() {
            let filtered = self.filtered_indexed_docs();
            if !filtered.is_empty() && (down || up || enter) {
                let len = filtered.len();
                if enter && !ctx.wants_keyboard_input() {
                    if let Some(idx) = self.selected_doc {
                        if let Some(doc) = filtered.get(idx) {
                            let path = doc.path.clone();
                            self.open_api_document(&path);
                            return;
                        }
                    }
                }
                if down {
                    self.selected_doc = step_selection(self.selected_doc, len, 1);
                } else if up {
                    self.selected_doc = step_selection(self.selected_doc, len, -1);
                }
                if down || up {
                    if let Some(idx) = self.selected_doc {
                        if let Some(doc) = filtered.get(idx) {
                            let path = doc.path.clone();
                            self.active_search_terms.clear();
                            self.spawn_preview(ctx, path);
                        }
                    }
                }
            }
        }
    }

    fn filtered_indexed_docs(&self) -> Vec<DocumentListItem> {
        self.indexed_docs
            .iter()
            .filter(|d| self.file_filter.matches_path(&d.path))
            .cloned()
            .collect()
    }

    fn preview_terms(&self) -> Vec<String> {
        let find = self.preview_find_query.trim();
        if !find.is_empty() {
            vec![find.to_string()]
        } else {
            self.active_search_terms.clone()
        }
    }

    fn active_search_snippet_for(&self, api_path: &str) -> &str {
        self.search_result
            .as_ref()
            .and_then(|res| res.hits.iter().find(|h| h.path == api_path))
            .map(|h| h.snippet.as_str())
            .unwrap_or("")
    }

    fn copy_to_clipboard(&mut self, text: &str, ok_msg: &str) {
        match arboard::Clipboard::new() {
            Ok(mut clip) => match clip.set_text(text.to_string()) {
                Ok(()) => self.show_toast(ok_msg, ToastKind::Success),
                Err(_) => self.show_toast(
                    "Não foi possível copiar para a área de transferência.",
                    ToastKind::Error,
                ),
            },
            Err(_) => self.show_toast(
                "Área de transferência indisponível neste ambiente.",
                ToastKind::Error,
            ),
        }
    }

    fn open_with_system(&mut self, target: &Path, is_folder: bool) {
        let result = if cfg!(target_os = "macos") {
            Command::new("open").arg(target).spawn()
        } else if cfg!(target_os = "windows") {
            Command::new("explorer").arg(target).spawn()
        } else {
            Command::new("xdg-open").arg(target).spawn()
        };

        let label = friendly_folder_name(&target.display().to_string());
        match result {
            Ok(_) => {
                let msg = if is_folder {
                    format!("Pasta aberta: {label}")
                } else {
                    format!("Arquivo aberto: {label}")
                };
                self.show_toast(msg, ToastKind::Success);
            }
            Err(_) => {
                let msg = if is_folder {
                    "Não foi possível abrir a pasta no gerenciador de arquivos."
                } else {
                    "Não foi possível abrir o arquivo com o aplicativo padrão (xdg-open)."
                };
                self.show_toast(msg, ToastKind::Error);
            }
        }
    }

    fn open_api_document(&mut self, api_path: &str) {
        let resolved = resolve_local_full_path(
            api_path,
            &self.stats.watcher.watched_folders,
            &self.stats.root_path,
            self.preview.as_ref(),
        );
        if let Some(full) = resolved {
            if full.exists() {
                self.open_with_system(&full, false);
                return;
            }
        }
        self.show_toast(
            "Caminho local do arquivo não encontrado para abrir.",
            ToastKind::Error,
        );
    }

    fn open_parent_directory(&mut self, full_path: &str) {
        let path = Path::new(full_path);
        let target = if path.is_dir() {
            path
        } else {
            path.parent().unwrap_or(path)
        };
        self.open_with_system(target, true);
    }

    fn try_add_folder(&mut self, raw: &str) {
        let home = dirs::home_dir();
        match validate_folder_candidate(raw, home.as_deref()) {
            Ok(valid) => {
                if !self.editable_folders.contains(&valid) {
                    self.editable_folders.push(valid.clone());
                    self.folders_dirty = true;
                    self.show_toast(
                        format!(
                            "Pasta \"{}\" adicionada. Clique em Aplicar alterações.",
                            friendly_folder_name(&valid)
                        ),
                        ToastKind::Success,
                    );
                } else {
                    self.show_toast("Esta pasta já está na lista.", ToastKind::Success);
                }
                self.new_folder_input.clear();
                self.folder_validation_error = None;
                self.adding_folder = false;
            }
            Err(err) => {
                self.folder_validation_error = Some(err);
            }
        }
    }

    fn set_theme(&mut self, ctx: &egui::Context, mode: ThemeMode) {
        if self.config.theme != mode {
            self.config.theme = mode;
            self.config.save();
            apply_theme(ctx, mode);
        }
    }

    fn render_top_bar(&mut self, ctx: &egui::Context, p: Palette) {
        egui::TopBottomPanel::top("top_bar")
            .frame(
                egui::Frame::default()
                    .fill(p.bg_panel)
                    .inner_margin(Margin::symmetric(20, 14))
                    .stroke(Stroke::new(1.0_f32, p.border_subtle)),
            )
            .show(ctx, |ui| {
                // Row 1: Brand + centered Spotlight search bar + status badge & Settings button
                ui.horizontal(|ui| {
                    // Sidebar toggle
                    let (toggle_rect, toggle_resp) =
                        ui.allocate_exact_size(vec2(36.0, 36.0), Sense::click());
                    let toggle_fill = if toggle_resp.hovered() {
                        p.bg_card_hover
                    } else {
                        Color32::TRANSPARENT
                    };
                    ui.painter()
                        .rect_filled(toggle_rect, CornerRadius::same(8), toggle_fill);
                    paint_sidebar_icon(
                        ui.painter(),
                        toggle_rect.shrink(7.0),
                        if self.show_sidebar {
                            p.accent
                        } else {
                            p.text_muted
                        },
                    );
                    if toggle_resp
                        .on_hover_text(if self.show_sidebar {
                            "Ocultar painel lateral"
                        } else {
                            "Mostrar painel lateral"
                        })
                        .clicked()
                    {
                        self.show_sidebar = !self.show_sidebar;
                    }

                    ui.add_space(4.0);
                    ui.label(
                        RichText::new("Lexicon")
                            .size(20.0)
                            .strong()
                            .color(p.text_primary),
                    );

                    // Compute centered search box width leaving room for right controls.
                    let right_controls_w = 248.0;
                    let avail = ui.available_width();
                    let search_w = (avail - right_controls_w).clamp(240.0, 620.0);
                    let side_pad = ((avail - right_controls_w - search_w) * 0.5).max(8.0);
                    ui.add_space(side_pad);

                    // Rounded Spotlight-style search container
                    egui::Frame::default()
                        .fill(p.bg_input)
                        .stroke(Stroke::new(1.5_f32, p.border_strong))
                        .corner_radius(CornerRadius::same(12))
                        .inner_margin(Margin::symmetric(12, 8))
                        .show(ui, |ui| {
                            ui.set_width(search_w - 24.0);
                            ui.horizontal(|ui| {
                                let (icon_rect, _) =
                                    ui.allocate_exact_size(vec2(18.0, 22.0), Sense::hover());
                                paint_search_icon(
                                    ui.painter(),
                                    icon_rect.center(),
                                    7.5,
                                    p.text_muted,
                                );

                                let input_w =
                                    (ui.available_width() - if self.query.is_empty() { 4.0 } else { 28.0 })
                                        .max(100.0);
                                let edit = egui::TextEdit::singleline(&mut self.query)
                                    .frame(false)
                                    .font(FontId::proportional(16.0))
                                    .text_color(p.text_primary)
                                    .hint_text(
                                        RichText::new("Buscar nos seus arquivos e notas...")
                                            .size(15.5)
                                            .color(p.text_muted),
                                    )
                                    .desired_width(input_w);
                                let response = ui.add(edit);

                                if self.focus_search_next {
                                    response.request_focus();
                                    self.focus_search_next = false;
                                }
                                if response.changed() {
                                    self.schedule_search();
                                }
                                if response.lost_focus() && ui.input(|i| i.key_pressed(Key::Enter))
                                {
                                    self.trigger_search_now(ctx, true);
                                }

                                if !self.query.is_empty() {
                                    let (clr_rect, clr_resp) =
                                        ui.allocate_exact_size(vec2(22.0, 22.0), Sense::click());
                                    if clr_resp.hovered() {
                                        ui.painter().circle_filled(
                                            clr_rect.center(),
                                            10.0,
                                            p.bg_subtle,
                                        );
                                    }
                                    paint_close_icon(
                                        ui.painter(),
                                        clr_rect.center(),
                                        4.8,
                                        p.text_muted,
                                    );
                                    if clr_resp.on_hover_text("Limpar busca").clicked() {
                                        self.clear_search();
                                    }
                                }
                            });
                        });

                    // Right-aligned status badge + Settings button
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        let gear_btn_resp = {
                            let fill = if self.show_settings {
                                p.accent_soft
                            } else {
                                p.bg_card
                            };
                            let stroke_col = if self.show_settings {
                                p.accent
                            } else {
                                p.border_subtle
                            };
                            let btn = egui::Frame::default()
                                .fill(fill)
                                .stroke(Stroke::new(1.0_f32, stroke_col))
                                .corner_radius(CornerRadius::same(10))
                                .inner_margin(Margin::symmetric(11, 7))
                                .show(ui, |ui| {
                                    ui.horizontal(|ui| {
                                        let (r, _) = ui.allocate_exact_size(
                                            vec2(16.0, 16.0),
                                            Sense::hover(),
                                        );
                                        paint_gear_icon(
                                            ui.painter(),
                                            r.center(),
                                            7.2,
                                            if self.show_settings {
                                                p.accent
                                            } else {
                                                p.text_secondary
                                            },
                                        );
                                        ui.label(
                                            RichText::new("Ajustes")
                                                .size(13.0)
                                                .strong()
                                                .color(p.text_primary),
                                        );
                                    });
                                })
                                .response
                                .interact(Sense::click());
                            btn
                        };
                        if gear_btn_resp
                            .on_hover_text("Abrir configurações, tema e detalhes técnicos")
                            .clicked()
                        {
                            self.show_settings = !self.show_settings;
                        }

                        ui.add_space(6.0);

                        let (dot_fg, badge_bg, status_label) = if self.api_online {
                            (p.status_ok_fg, p.status_ok_bg, "Conectado")
                        } else {
                            (p.status_err_fg, p.status_err_bg, "Desconectado")
                        };
                        egui::Frame::default()
                            .fill(badge_bg)
                            .corner_radius(CornerRadius::same(16))
                            .inner_margin(Margin::symmetric(10, 5))
                            .show(ui, |ui| {
                                ui.horizontal(|ui| {
                                    let (dot_rect, _) =
                                        ui.allocate_exact_size(vec2(8.0, 8.0), Sense::hover());
                                    ui.painter().circle_filled(dot_rect.center(), 4.0, dot_fg);
                                    ui.label(
                                        RichText::new(status_label)
                                            .size(12.5)
                                            .strong()
                                            .color(dot_fg),
                                    );
                                });
                            });
                    });
                });

                ui.add_space(10.0);

                // Row 2: Generous centered search mode pills + tooltips (Inteligente default)
                ui.horizontal(|ui| {
                    let pills_w = 468.0;
                    let pad = ((ui.available_width() - pills_w) * 0.5).max(0.0);
                    ui.add_space(pad);

                    for mode in SearchMode::ALL {
                        let selected = self.config.mode == mode;
                        let fill = if selected {
                            p.accent_solid
                        } else {
                            p.bg_subtle
                        };
                        let fg = if selected {
                            p.accent_text
                        } else {
                            p.text_secondary
                        };
                        let stroke = Stroke::new(
                            1.0_f32,
                            if selected {
                                p.accent_solid
                            } else {
                                p.border_subtle
                            },
                        );

                        let min_w = if mode == SearchMode::Smart {
                            116.0
                        } else {
                            104.0
                        };
                        let btn = egui::Button::new(
                            RichText::new(mode.label())
                                .size(13.0)
                                .strong()
                                .color(fg),
                        )
                        .fill(fill)
                        .stroke(stroke)
                        .corner_radius(CornerRadius::same(18))
                        .min_size(vec2(min_w, 31.0));

                        if ui
                            .add(btn)
                            .on_hover_text(mode.tooltip())
                            .clicked()
                            && self.config.mode != mode
                        {
                            self.config.mode = mode;
                            self.config.save();
                            if !self.query.trim().is_empty() {
                                self.trigger_search_now(ctx, false);
                            }
                        }
                    }

                    if self.searching {
                        ui.add_space(8.0);
                        ui.label(
                            RichText::new("Buscando...")
                                .size(12.5)
                                .color(p.accent),
                        );
                    }
                });

                if self.config.mode == SearchMode::Smart {
                    ui.add_space(4.0);
                    ui.vertical_centered(|ui| {
                        ui.label(
                            RichText::new(
                                "Modo Inteligente: busca por nome do arquivo, parte da palavra, sem acento e corrige erros automaticamente.",
                            )
                            .size(12.0)
                            .color(p.text_muted),
                        );
                    });
                }

                // Row 3: Quick file-type filter chips
                ui.add_space(8.0);
                ui.horizontal_wrapped(|ui| {
                    let chips_est_w = 576.0;
                    let pad = ((ui.available_width() - chips_est_w) * 0.5).max(0.0);
                    ui.add_space(pad);

                    for filter in FileTypeFilter::ALL {
                        let active = self.file_filter == filter;
                        let fill = if active { p.accent_soft } else { p.bg_card };
                        let fg = if active { p.accent } else { p.text_secondary };
                        let stroke = Stroke::new(
                            1.0_f32,
                            if active { p.accent } else { p.border_subtle },
                        );
                        let chip = egui::Button::new(
                            RichText::new(filter.label())
                                .size(12.0)
                                .strong()
                                .color(fg),
                        )
                        .fill(fill)
                        .stroke(stroke)
                        .corner_radius(CornerRadius::same(14))
                        .min_size(vec2(0.0, 26.0));
                        if ui.add(chip).clicked() && self.file_filter != filter {
                            self.file_filter = filter;
                            if !self.query.trim().is_empty() {
                                self.trigger_search_now(ctx, false);
                            } else {
                                self.selected_doc = None;
                            }
                        }
                    }
                });

                // Row 3: Live autocomplete suggestion chips
                if self.show_suggestions && !self.suggestions.is_empty() {
                    ui.add_space(8.0);
                    ui.horizontal_wrapped(|ui| {
                        ui.label(
                            RichText::new("Sugestões:")
                                .size(12.5)
                                .color(p.text_muted),
                        );
                        let list = self.suggestions.clone();
                        for (idx, item) in list.iter().enumerate() {
                            let is_sel = self.selected_suggestion == Some(idx);
                            let chip = egui::Button::new(
                                RichText::new(&item.term)
                                    .size(12.5)
                                    .color(if is_sel {
                                        p.accent_text
                                    } else {
                                        p.text_primary
                                    }),
                            )
                            .fill(if is_sel { p.accent_solid } else { p.bg_card })
                            .stroke(Stroke::new(
                                1.0_f32,
                                if is_sel {
                                    p.accent_solid
                                } else {
                                    p.border_subtle
                                },
                            ))
                            .corner_radius(CornerRadius::same(14));
                            if ui.add(chip).clicked() {
                                self.apply_suggestion(ctx, &item.term);
                                break;
                            }
                        }
                    });
                }
            });
    }

    fn render_footer(&self, ctx: &egui::Context, p: Palette) {
        egui::TopBottomPanel::bottom("footer_bar")
            .frame(
                egui::Frame::default()
                    .fill(p.bg_panel)
                    .inner_margin(Margin::symmetric(20, 8))
                    .stroke(Stroke::new(1.0_f32, p.border_subtle)),
            )
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    let count_text = if !self.api_online {
                        "Aguardando conexão com o servidor".to_string()
                    } else if self.stats.total_documents == 1 {
                        "1 arquivo pronto para busca".to_string()
                    } else {
                        format!(
                            "{} arquivos prontos para busca",
                            self.stats.total_documents
                        )
                    };
                    ui.label(RichText::new(count_text).size(12.5).color(p.text_muted));

                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if let Some((msg, kind, _)) = &self.toast {
                            let color = match kind {
                                ToastKind::Success => p.status_ok_fg,
                                ToastKind::Error => p.status_err_fg,
                            };
                            ui.label(RichText::new(msg).size(12.5).strong().color(color));
                        } else {
                            ui.label(
                                RichText::new("Ctrl+K ou / para buscar  •  ↑↓ para navegar  •  Enter ou 2x clique para abrir  •  Esc para limpar")
                                    .size(12.0)
                                    .color(p.text_muted),
                            );
                        }
                    });
                });
            });
    }

    fn render_sidebar(&mut self, ctx: &egui::Context, p: Palette) {
        if !self.show_sidebar {
            return;
        }

        egui::SidePanel::left("sidebar")
            .resizable(true)
            .default_width(256.0)
            .min_width(220.0)
            .max_width(340.0)
            .frame(
                egui::Frame::default()
                    .fill(p.bg_panel)
                    .inner_margin(Margin::same(16))
                    .stroke(Stroke::new(1.0_f32, p.border_subtle)),
            )
            .show(ctx, |ui| {
                ScrollArea::vertical().show(ui, |ui| {
                    // Section 1: Pastas monitoradas
                    ui.label(
                        RichText::new("Pastas monitoradas")
                            .size(13.5)
                            .strong()
                            .color(p.text_primary),
                    );
                    ui.add_space(6.0);

                    if self.editable_folders.is_empty() {
                        ui.label(
                            RichText::new("Nenhuma pasta configurada ainda.")
                                .size(13.0)
                                .color(p.text_muted),
                        );
                    } else {
                        let mut remove_idx: Option<usize> = None;
                        for (idx, folder) in self.editable_folders.iter().enumerate() {
                            let friendly = friendly_folder_name(folder);
                            egui::Frame::default()
                                .fill(p.bg_card)
                                .stroke(Stroke::new(1.0_f32, p.border_subtle))
                                .corner_radius(CornerRadius::same(8))
                                .inner_margin(Margin::symmetric(10, 8))
                                .show(ui, |ui| {
                                    ui.set_width(ui.available_width());
                                    ui.horizontal(|ui| {
                                        let (r, _) = ui.allocate_exact_size(
                                            vec2(16.0, 16.0),
                                            Sense::hover(),
                                        );
                                        paint_folder_icon(ui.painter(), r, p.accent);
                                        ui.label(
                                            RichText::new(&friendly)
                                                .size(13.0)
                                                .strong()
                                                .color(p.text_primary),
                                        )
                                        .on_hover_text(folder);

                                        ui.with_layout(
                                            Layout::right_to_left(Align::Center),
                                            |ui| {
                                                let (xr, xresp) = ui.allocate_exact_size(
                                                    vec2(20.0, 20.0),
                                                    Sense::click(),
                                                );
                                                if xresp.hovered() {
                                                    ui.painter().circle_filled(
                                                        xr.center(),
                                                        9.0,
                                                        p.status_err_bg,
                                                    );
                                                }
                                                paint_close_icon(
                                                    ui.painter(),
                                                    xr.center(),
                                                    4.0,
                                                    if xresp.hovered() {
                                                        p.status_err_fg
                                                    } else {
                                                        p.text_muted
                                                    },
                                                );
                                                if xresp.on_hover_text("Remover pasta").clicked() {
                                                    remove_idx = Some(idx);
                                                }
                                            },
                                        );
                                    });
                                });
                        }
                        if let Some(idx) = remove_idx {
                            self.editable_folders.remove(idx);
                            self.folders_dirty = true;
                        }
                    }

                    ui.add_space(6.0);

                    if !self.common_folders.is_empty() {
                        ui.add_space(6.0);
                        ui.label(
                            RichText::new("Atalhos rápidos:")
                                .size(12.0)
                                .color(p.text_muted),
                        );
                        ui.add_space(3.0);
                        let shortcuts = self.common_folders.clone();
                        ui.horizontal_wrapped(|ui| {
                            for sc in shortcuts {
                                let path_str = sc.path.to_string_lossy().to_string();
                                let already_added = self.editable_folders.iter().any(|f| {
                                    f.trim_end_matches('/') == path_str.trim_end_matches('/')
                                });
                                let chip_label = if already_added {
                                    format!("✓ {}", sc.label)
                                } else if sc.is_empty {
                                    format!("{} (vazia)", sc.label)
                                } else {
                                    format!("+ {}", sc.label)
                                };
                                let fill = if already_added {
                                    p.status_ok_bg
                                } else if sc.is_empty {
                                    p.status_warn_bg
                                } else {
                                    p.bg_subtle
                                };
                                let fg = if already_added {
                                    p.status_ok_fg
                                } else if sc.is_empty {
                                    p.status_warn_fg
                                } else {
                                    p.text_primary
                                };
                                let tooltip = if already_added {
                                    "Esta pasta já está sendo monitorada."
                                } else if sc.is_empty {
                                    "Pasta vazia ou sem arquivos compatíveis."
                                } else {
                                    "Clique para adicionar esta pasta em 1 clique."
                                };
                                if ui
                                    .add(
                                        egui::Button::new(
                                            RichText::new(chip_label).size(11.5).color(fg),
                                        )
                                        .fill(fill)
                                        .stroke(Stroke::new(1.0_f32, p.border_subtle))
                                        .corner_radius(CornerRadius::same(12)),
                                    )
                                    .on_hover_text(tooltip)
                                    .clicked()
                                    && !already_added
                                {
                                    self.adding_folder = true;
                                    self.new_folder_input = path_str.clone();
                                    self.try_add_folder(&path_str);
                                }
                            }
                        });
                    }

                    if self.adding_folder {
                        ui.add_space(6.0);
                        egui::Frame::default()
                            .fill(p.bg_subtle)
                            .corner_radius(CornerRadius::same(8))
                            .inner_margin(Margin::same(10))
                            .show(ui, |ui| {
                                ui.set_width(ui.available_width());
                                let edit = egui::TextEdit::singleline(&mut self.new_folder_input)
                                    .hint_text("Ex.: ~/Documentos ou /home/linux/notas")
                                    .desired_width(ui.available_width());
                                let resp = ui.add(edit);
                                if self.focus_folder_next {
                                    resp.request_focus();
                                    self.focus_folder_next = false;
                                }
                                if resp.changed() {
                                    self.folder_validation_error = None;
                                }
                                let submitted = resp.lost_focus()
                                    && ui.input(|i| i.key_pressed(Key::Enter));
                                if let Some(err) = &self.folder_validation_error {
                                    ui.add_space(4.0);
                                    ui.label(
                                        RichText::new(err)
                                            .size(12.0)
                                            .color(p.status_err_fg),
                                    );
                                }
                                ui.add_space(4.0);
                                ui.horizontal(|ui| {
                                    if ui
                                        .add(
                                            egui::Button::new(
                                                RichText::new("Adicionar")
                                                    .size(13.0)
                                                    .strong()
                                                    .color(p.accent_text),
                                            )
                                            .fill(p.accent_solid)
                                            .stroke(Stroke::NONE)
                                            .corner_radius(CornerRadius::same(7)),
                                        )
                                        .clicked()
                                        || submitted
                                    {
                                        let candidate = self.new_folder_input.clone();
                                        self.try_add_folder(&candidate);
                                    }
                                    if ui
                                        .add(
                                            egui::Button::new(
                                                RichText::new("Cancelar")
                                                    .size(13.0)
                                                    .color(p.text_secondary),
                                            )
                                            .fill(p.bg_card)
                                            .corner_radius(CornerRadius::same(7)),
                                        )
                                        .clicked()
                                    {
                                        self.adding_folder = false;
                                        self.new_folder_input.clear();
                                        self.folder_validation_error = None;
                                    }
                                });
                            });
                    } else {
                        if let Some(err) = &self.folder_validation_error {
                            ui.add_space(4.0);
                            ui.label(RichText::new(err).size(12.0).color(p.status_err_fg));
                        }
                        if ui
                            .add(
                                egui::Button::new(
                                    RichText::new("+ Digitar caminho de pasta")
                                        .size(13.0)
                                        .strong()
                                        .color(p.text_primary),
                                )
                                .fill(p.bg_card)
                                .stroke(Stroke::new(1.0_f32, p.border_subtle))
                                .corner_radius(CornerRadius::same(8))
                                .min_size(vec2(ui.available_width(), 34.0)),
                            )
                            .clicked()
                        {
                            self.adding_folder = true;
                            self.folder_validation_error = None;
                            self.focus_folder_next = true;
                        }
                    }

                    if self.folders_dirty {
                        ui.add_space(6.0);
                        if ui
                            .add(
                                egui::Button::new(
                                    RichText::new("Aplicar alterações")
                                        .size(13.0)
                                        .strong()
                                        .color(p.accent_text),
                                )
                                .fill(p.accent_solid)
                                .stroke(Stroke::NONE)
                                .corner_radius(CornerRadius::same(8))
                                .min_size(vec2(ui.available_width(), 34.0)),
                            )
                            .clicked()
                        {
                            self.spawn_update_folders(ctx);
                        }
                    }

                    ui.add_space(6.0);
                    let reindex_label = if self.reindexing {
                        "Atualizando índice..."
                    } else {
                        "Atualizar índice"
                    };
                    if ui
                        .add_enabled(
                            !self.reindexing,
                            egui::Button::new(
                                RichText::new(reindex_label)
                                    .size(13.0)
                                    .strong()
                                    .color(p.accent),
                            )
                            .fill(p.accent_soft)
                            .stroke(Stroke::new(1.0_f32, p.accent))
                            .corner_radius(CornerRadius::same(8))
                            .min_size(vec2(ui.available_width(), 36.0)),
                        )
                        .on_hover_text("Procurar arquivos novos ou alterados nas pastas monitoradas")
                        .clicked()
                    {
                        self.spawn_reindex(ctx);
                    }

                    ui.add_space(20.0);
                    ui.separator();
                    ui.add_space(12.0);

                    // Section 2: Favoritos / Fixados
                    ui.horizontal(|ui| {
                        let (sr, _) = ui.allocate_exact_size(vec2(14.0, 14.0), Sense::hover());
                        paint_star_icon(ui.painter(), sr.center(), 6.5, true, p.status_warn_fg);
                        ui.label(
                            RichText::new("Favoritos")
                                .size(13.5)
                                .strong()
                                .color(p.text_primary),
                        );
                    });
                    ui.add_space(6.0);

                    if self.config.favorites.is_empty() {
                        ui.label(
                            RichText::new("Fixe arquivos pela leitura rápida para abrir em 1 clique.")
                                .size(12.5)
                                .color(p.text_muted),
                        );
                    } else {
                        let favs = self.config.favorites.clone();
                        let mut remove_fav: Option<String> = None;
                        for fav in favs {
                            egui::Frame::default()
                                .fill(p.bg_card)
                                .stroke(Stroke::new(1.0_f32, p.border_subtle))
                                .corner_radius(CornerRadius::same(8))
                                .inner_margin(Margin::symmetric(10, 7))
                                .show(ui, |ui| {
                                    ui.set_width(ui.available_width());
                                    ui.horizontal(|ui| {
                                        let label = ui
                                            .add(
                                                egui::Button::new(
                                                    RichText::new(&fav.title)
                                                        .size(12.5)
                                                        .strong()
                                                        .color(p.text_primary),
                                                )
                                                .frame(false),
                                            )
                                            .on_hover_text(strip_multi_root_prefix(&fav.path));
                                        if label.clicked() {
                                            self.spawn_preview(ctx, fav.path.clone());
                                        } else if label.double_clicked() {
                                            self.open_api_document(&fav.path);
                                        }
                                        ui.with_layout(
                                            Layout::right_to_left(Align::Center),
                                            |ui| {
                                                let (xr, xresp) = ui.allocate_exact_size(
                                                    vec2(18.0, 18.0),
                                                    Sense::click(),
                                                );
                                                paint_close_icon(
                                                    ui.painter(),
                                                    xr.center(),
                                                    3.8,
                                                    if xresp.hovered() {
                                                        p.status_err_fg
                                                    } else {
                                                        p.text_muted
                                                    },
                                                );
                                                if xresp
                                                    .on_hover_text("Remover dos favoritos")
                                                    .clicked()
                                                {
                                                    remove_fav = Some(fav.path.clone());
                                                }
                                            },
                                        );
                                    });
                                });
                        }
                        if let Some(p_rem) = remove_fav {
                            self.config.toggle_favorite(&p_rem, "");
                            self.config.save();
                        }
                    }

                    ui.add_space(20.0);
                    ui.separator();
                    ui.add_space(12.0);

                    // Section 3: Buscas recentes
                    ui.horizontal(|ui| {
                        ui.label(
                            RichText::new("Buscas recentes")
                                .size(13.5)
                                .strong()
                                .color(p.text_primary),
                        );
                        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                            if !self.config.history.is_empty()
                                && ui
                                    .add(
                                        egui::Button::new(
                                            RichText::new("Limpar")
                                                .size(12.0)
                                                .color(p.text_muted),
                                        )
                                        .frame(false),
                                    )
                                    .clicked()
                            {
                                self.config.history.clear();
                                self.config.save();
                            }
                        });
                    });
                    ui.add_space(6.0);

                    if self.config.history.is_empty() {
                        ui.label(
                            RichText::new("Suas últimas buscas aparecerão aqui.")
                                .size(12.5)
                                .color(p.text_muted),
                        );
                    } else {
                        let hist = self.config.history.clone();
                        for item in hist {
                            let btn = egui::Button::new(
                                RichText::new(&item).size(13.0).color(p.text_primary),
                            )
                            .fill(p.bg_card)
                            .stroke(Stroke::new(1.0_f32, p.border_subtle))
                            .corner_radius(CornerRadius::same(8))
                            .min_size(vec2(ui.available_width(), 32.0));
                            let resp = ui.add(btn);
                            if resp.clicked() {
                                self.query = item;
                                self.trigger_search_now(ctx, false);
                            }
                        }
                    }
                });
            });
    }

    fn render_preview_panel(&mut self, ctx: &egui::Context, p: Palette) {
        egui::SidePanel::right("preview_panel")
            .resizable(true)
            .default_width(470.0)
            .min_width(300.0)
            .frame(
                egui::Frame::default()
                    .fill(p.bg_panel)
                    .inner_margin(Margin::same(18))
                    .stroke(Stroke::new(1.0_f32, p.border_subtle)),
            )
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    ui.label(
                        RichText::new("Leitura rápida")
                            .size(13.0)
                            .strong()
                            .color(p.text_muted),
                    );
                    if self.loading_preview {
                        ui.label(
                            RichText::new("Carregando...")
                                .size(12.5)
                                .color(p.accent),
                        );
                    }
                });
                ui.add_space(10.0);

                if let Some(prev) = self.preview.clone() {
                    let display_path = if prev.full_path.is_empty() {
                        strip_multi_root_prefix(&prev.path).to_string()
                    } else {
                        prev.full_path.clone()
                    };
                    let badge = file_extension_badge(&prev.path);
                    let code_mode = is_code_file(&prev.path);
                    let active_terms = self.preview_terms();
                    let highlight_ranges = if active_terms.is_empty() {
                        Vec::new()
                    } else {
                        find_highlight_ranges(&prev.content, &active_terms, MAX_PREVIEW_HIGHLIGHTS)
                    };
                    if highlight_ranges.is_empty() {
                        self.preview_active_occ = None;
                    } else if self
                        .preview_active_occ
                        .is_none_or(|idx| idx >= highlight_ranges.len())
                    {
                        self.preview_active_occ = Some(0);
                    }
                    let active_occ_idx = self.preview_active_occ;
                    let active_range = active_occ_idx.and_then(|i| highlight_ranges.get(i).copied());
                    let is_fav = self.config.is_favorite(&prev.path);

                    // Header card
                    egui::Frame::default()
                        .fill(p.bg_card)
                        .stroke(Stroke::new(1.0_f32, p.border_subtle))
                        .corner_radius(CornerRadius::same(10))
                        .inner_margin(Margin::same(14))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            ui.horizontal(|ui| {
                                render_ext_badge(ui, &badge, p);
                                ui.add(
                                    egui::Label::new(
                                        RichText::new(&prev.title)
                                            .size(17.5)
                                            .strong()
                                            .color(p.text_primary),
                                    )
                                    .wrap(),
                                );
                                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                                    let (sr, sresp) = ui.allocate_exact_size(
                                        vec2(28.0, 28.0),
                                        Sense::click(),
                                    );
                                    if sresp.hovered() {
                                        ui.painter().circle_filled(
                                            sr.center(),
                                            13.0,
                                            p.bg_subtle,
                                        );
                                    }
                                    paint_star_icon(
                                        ui.painter(),
                                        sr.center(),
                                        7.5,
                                        is_fav,
                                        if is_fav {
                                            p.status_warn_fg
                                        } else {
                                            p.text_muted
                                        },
                                    );
                                    if sresp
                                        .on_hover_text(if is_fav {
                                            "Remover dos favoritos"
                                        } else {
                                            "Fixar nos favoritos"
                                        })
                                        .clicked()
                                    {
                                        let added =
                                            self.config.toggle_favorite(&prev.path, &prev.title);
                                        self.config.save();
                                        self.show_toast(
                                            if added {
                                                "Arquivo fixado nos favoritos!"
                                            } else {
                                                "Removido dos favoritos."
                                            },
                                            ToastKind::Success,
                                        );
                                    }
                                });
                            });
                            ui.add_space(4.0);
                            ui.add(
                                egui::Label::new(
                                    RichText::new(&display_path)
                                        .size(12.5)
                                        .color(p.text_muted),
                                )
                                .wrap()
                                .selectable(true),
                            );
                            ui.add_space(6.0);

                            let mut meta = format!(
                                "{} linhas  •  {}",
                                prev.total_lines,
                                format_file_size_pt(prev.size_bytes)
                            );
                            if prev.truncated {
                                meta.push_str("  •  visualização parcial");
                            }
                            ui.label(RichText::new(meta).size(12.5).color(p.text_secondary));

                            ui.add_space(10.0);
                            ui.horizontal_wrapped(|ui| {
                                let local_file = resolve_local_full_path(
                                    &prev.path,
                                    &self.stats.watcher.watched_folders,
                                    &self.stats.root_path,
                                    Some(&prev),
                                );
                                if let Some(full) = local_file {
                                    if ui
                                        .add(
                                            egui::Button::new(
                                                RichText::new("Abrir arquivo")
                                                    .size(12.5)
                                                    .strong()
                                                    .color(p.accent_text),
                                            )
                                            .fill(p.accent_solid)
                                            .stroke(Stroke::NONE)
                                            .corner_radius(CornerRadius::same(8))
                                            .min_size(vec2(106.0, 30.0)),
                                        )
                                        .clicked()
                                    {
                                        self.open_with_system(&full, false);
                                    }
                                }
                                if !prev.full_path.is_empty()
                                    && ui
                                        .add(
                                            egui::Button::new(
                                                RichText::new("Abrir pasta")
                                                    .size(12.5)
                                                    .strong()
                                                    .color(p.accent),
                                            )
                                            .fill(p.accent_soft)
                                            .stroke(Stroke::new(1.0_f32, p.accent))
                                            .corner_radius(CornerRadius::same(8))
                                            .min_size(vec2(96.0, 30.0)),
                                        )
                                        .clicked()
                                {
                                    self.open_parent_directory(&prev.full_path);
                                }
                                if ui
                                    .add(
                                        egui::Button::new(
                                            RichText::new("Copiar caminho")
                                                .size(12.5)
                                                .strong()
                                                .color(p.text_primary),
                                        )
                                        .fill(p.bg_subtle)
                                        .stroke(Stroke::new(1.0_f32, p.border_subtle))
                                        .corner_radius(CornerRadius::same(8))
                                        .min_size(vec2(114.0, 30.0)),
                                    )
                                    .clicked()
                                {
                                    self.copy_to_clipboard(&display_path, "Caminho copiado!");
                                }
                                if ui
                                    .add(
                                        egui::Button::new(
                                            RichText::new("Copiar trecho")
                                                .size(12.5)
                                                .strong()
                                                .color(p.text_primary),
                                        )
                                        .fill(p.bg_subtle)
                                        .stroke(Stroke::new(1.0_f32, p.border_subtle))
                                        .corner_radius(CornerRadius::same(8))
                                        .min_size(vec2(106.0, 30.0)),
                                    )
                                    .clicked()
                                {
                                    let fallback = self.active_search_snippet_for(&prev.path);
                                    let excerpt =
                                        extract_copy_excerpt(&prev.content, active_range, fallback);
                                    self.copy_to_clipboard(&excerpt, "Trecho copiado!");
                                }
                            });
                        });

                    ui.add_space(10.0);

                    // Find inside preview + occurrence navigation bar
                    egui::Frame::default()
                        .fill(p.bg_card)
                        .stroke(Stroke::new(1.0_f32, p.border_subtle))
                        .corner_radius(CornerRadius::same(9))
                        .inner_margin(Margin::symmetric(10, 7))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            ui.horizontal(|ui| {
                                let find_edit =
                                    egui::TextEdit::singleline(&mut self.preview_find_query)
                                        .hint_text("Buscar neste arquivo...")
                                        .desired_width(148.0);
                                let resp = ui.add(find_edit);
                                if resp.changed() {
                                    self.preview_active_occ = None;
                                    self.preview_scroll_to_active = true;
                                }
                                if !self.preview_find_query.is_empty()
                                    && ui
                                        .add(
                                            egui::Button::new(
                                                RichText::new("×").size(13.0).color(p.text_muted),
                                            )
                                            .frame(false),
                                        )
                                        .on_hover_text("Limpar busca no arquivo")
                                        .clicked()
                                {
                                    self.preview_find_query.clear();
                                    self.preview_active_occ = None;
                                }

                                let count_label = if active_terms.is_empty() {
                                    String::new()
                                } else if highlight_ranges.is_empty() {
                                    "0 ocorrências".to_string()
                                } else if highlight_ranges.len() == 1 {
                                    "1 de 1 ocorrência".to_string()
                                } else {
                                    let cur = active_occ_idx.unwrap_or(0) + 1;
                                    format!("{cur} de {} ocorrências", highlight_ranges.len())
                                };
                                if !count_label.is_empty() {
                                    ui.label(
                                        RichText::new(count_label)
                                            .size(12.0)
                                            .strong()
                                            .color(if highlight_ranges.is_empty() {
                                                p.text_muted
                                            } else {
                                                p.accent
                                            }),
                                    );
                                }

                                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                                    let has_hits = !highlight_ranges.is_empty();
                                    if ui
                                        .add_enabled(
                                            has_hits,
                                            egui::Button::new(
                                                RichText::new("Próxima").size(12.0),
                                            )
                                            .corner_radius(CornerRadius::same(6)),
                                        )
                                        .clicked()
                                    {
                                        self.preview_active_occ = step_occurrence_index(
                                            self.preview_active_occ,
                                            highlight_ranges.len(),
                                            1,
                                        );
                                        self.preview_scroll_to_active = true;
                                    }
                                    if ui
                                        .add_enabled(
                                            has_hits,
                                            egui::Button::new(
                                                RichText::new("Anterior").size(12.0),
                                            )
                                            .corner_radius(CornerRadius::same(6)),
                                        )
                                        .clicked()
                                    {
                                        self.preview_active_occ = step_occurrence_index(
                                            self.preview_active_occ,
                                            highlight_ranges.len(),
                                            -1,
                                        );
                                        self.preview_scroll_to_active = true;
                                    }
                                });
                            });
                        });

                    ui.add_space(10.0);

                    // Comfortable reading pane with smooth vertical scroll & active occurrence jump
                    let scroll_now = self.preview_scroll_to_active;
                    self.preview_scroll_to_active = false;
                    egui::Frame::default()
                        .fill(p.bg_input)
                        .stroke(Stroke::new(1.0_f32, p.border_subtle))
                        .corner_radius(CornerRadius::same(10))
                        .inner_margin(Margin::same(16))
                        .show(ui, |ui| {
                            ScrollArea::vertical()
                                .id_salt(("preview_scroll", prev.path.as_str()))
                                .auto_shrink([false, false])
                                .show(ui, |ui| {
                                    let font = if code_mode {
                                        FontId::monospace(13.5)
                                    } else {
                                        FontId::proportional(14.5)
                                    };
                                    let line_height = if code_mode { 20.5 } else { 22.5 };
                                    render_preview_content(
                                        ui,
                                        &prev.content,
                                        &highlight_ranges,
                                        active_occ_idx,
                                        scroll_now,
                                        font,
                                        line_height,
                                        p,
                                    );
                                });
                        });
                } else if let Some(err) = &self.preview_error {
                    egui::Frame::default()
                        .fill(p.status_err_bg)
                        .stroke(Stroke::new(1.0_f32, p.status_err_fg))
                        .corner_radius(CornerRadius::same(10))
                        .inner_margin(Margin::same(14))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            ui.label(
                                RichText::new(err)
                                    .size(13.5)
                                    .color(p.status_err_fg),
                            );
                        });
                } else {
                    ui.vertical_centered(|ui| {
                        ui.add_space(110.0);
                        let (r, _) = ui.allocate_exact_size(vec2(40.0, 46.0), Sense::hover());
                        paint_file_icon(ui.painter(), r, p.text_muted);
                        ui.add_space(12.0);
                        ui.label(
                            RichText::new("Selecione um arquivo")
                                .size(16.0)
                                .strong()
                                .color(p.text_primary),
                        );
                        ui.add_space(4.0);
                        ui.label(
                            RichText::new("Clique em qualquer item da lista para ler o conteúdo aqui com conforto.")
                                .size(13.5)
                                .color(p.text_muted),
                        );
                    });
                }
            });
    }

    fn render_central_panel(&mut self, ctx: &egui::Context, p: Palette) {
        egui::CentralPanel::default()
            .frame(egui::Frame::default().fill(p.bg_app).inner_margin(Margin::same(20)))
            .show(ctx, |ui| {
                // Friendly connection / request error banner when online actions fail
                if let Some(err) = self.last_error.clone() {
                    let mut retry_clicked = false;
                    egui::Frame::default()
                        .fill(p.status_err_bg)
                        .stroke(Stroke::new(1.0_f32, p.status_err_fg))
                        .corner_radius(CornerRadius::same(10))
                        .inner_margin(Margin::symmetric(14, 10))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            ui.horizontal(|ui| {
                                ui.label(
                                    RichText::new(&err)
                                        .size(13.5)
                                        .color(p.status_err_fg),
                                );
                                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                                    if ui
                                        .add(
                                            egui::Button::new(
                                                RichText::new("Tentar novamente")
                                                    .size(12.5)
                                                    .strong()
                                                    .color(p.status_err_fg),
                                            )
                                            .fill(Color32::TRANSPARENT)
                                            .stroke(Stroke::new(1.0_f32, p.status_err_fg))
                                            .corner_radius(CornerRadius::same(7)),
                                        )
                                        .clicked()
                                    {
                                        retry_clicked = true;
                                    }
                                });
                            });
                        });
                    if retry_clicked {
                        self.last_error = None;
                        self.spawn_stats(ctx);
                        self.spawn_documents(ctx);
                        if !self.query.trim().is_empty() {
                            self.trigger_search_now(ctx, false);
                        }
                    }
                    ui.add_space(12.0);
                }

                if let Some(res) = self.search_result.clone() {
                    self.render_search_results(ctx, ui, p, &res);
                } else {
                    self.render_indexed_documents(ctx, ui, p);
                }
            });
    }

    fn render_search_results(
        &mut self,
        ctx: &egui::Context,
        ui: &mut egui::Ui,
        p: Palette,
        res: &SearchResponse,
    ) {
        ui.horizontal_wrapped(|ui| {
            let count_label = match res.total_hits {
                0 => "Nenhum resultado".to_string(),
                1 => "1 resultado encontrado".to_string(),
                n => format!("{n} resultados encontrados"),
            };
            ui.label(
                RichText::new(count_label)
                    .size(14.5)
                    .strong()
                    .color(p.text_primary),
            );

            if let Some(dym) = &res.did_you_mean {
                ui.add_space(6.0);
                ui.label(RichText::new("•").size(13.0).color(p.text_muted));
                ui.label(
                    RichText::new("Você quis dizer:")
                        .size(13.0)
                        .color(p.text_muted),
                );
                if ui
                    .link(RichText::new(dym).size(13.0).strong().color(p.accent))
                    .clicked()
                {
                    self.query = dym.clone();
                    self.trigger_search_now(ctx, true);
                }
            }
        });
        ui.add_space(12.0);

        if res.hits.is_empty() {
            let location = empty_search_location_label(
                &self.stats.watcher.watched_folders,
                &self.stats.root_path,
            );
            ui.add_space(28.0);
            egui::Frame::default()
                .fill(p.bg_card)
                .stroke(Stroke::new(1.0_f32, p.border_subtle))
                .corner_radius(CornerRadius::same(14))
                .inner_margin(Margin::same(28))
                .show(ui, |ui| {
                    ui.set_width(ui.available_width());
                    ui.vertical_centered(|ui| {
                        let (r, _) = ui.allocate_exact_size(vec2(38.0, 38.0), Sense::hover());
                        paint_search_icon(ui.painter(), r.center(), 14.0, p.text_muted);
                        ui.add_space(12.0);
                        ui.label(
                            RichText::new(format!(
                                "Nada encontrado para '{}' em {}",
                                res.query.trim(),
                                location
                            ))
                            .size(17.5)
                            .strong()
                            .color(p.text_primary),
                        );
                        ui.add_space(6.0);
                        ui.label(
                            RichText::new(
                                "Tente verificar a ortografia, usar palavras mais curtas ou mudar o modo de busca.",
                            )
                            .size(14.0)
                            .color(p.text_secondary),
                        );
                        ui.add_space(18.0);
                        ui.horizontal(|ui| {
                            let btn_pair_w = 340.0;
                            let pad = ((ui.available_width() - btn_pair_w) * 0.5).max(0.0);
                            ui.add_space(pad);

                            if ui
                                .add(
                                    egui::Button::new(
                                        RichText::new("Tentar modo Inteligente")
                                            .size(13.5)
                                            .strong()
                                            .color(p.accent_text),
                                    )
                                    .fill(p.accent_solid)
                                    .stroke(Stroke::NONE)
                                    .corner_radius(CornerRadius::same(9))
                                    .min_size(vec2(196.0, 38.0)),
                                )
                                .clicked()
                            {
                                self.config.mode = SearchMode::Smart;
                                self.file_filter = FileTypeFilter::All;
                                self.config.save();
                                self.trigger_search_now(ctx, false);
                            }
                            if ui
                                .add(
                                    egui::Button::new(
                                        RichText::new("Limpar busca")
                                            .size(13.5)
                                            .strong()
                                            .color(p.text_primary),
                                    )
                                    .fill(p.bg_subtle)
                                    .stroke(Stroke::new(1.0_f32, p.border_subtle))
                                    .corner_radius(CornerRadius::same(9))
                                    .min_size(vec2(126.0, 38.0)),
                                )
                                .clicked()
                            {
                                self.clear_search();
                            }
                        });
                    });
                });
            return;
        }

        ScrollArea::vertical()
            .id_salt("search_results_scroll")
            .auto_shrink([false, false])
            .show(ui, |ui| {
                for (idx, hit) in res.hits.iter().enumerate() {
                    let selected = self.selected_hit == Some(idx);
                    let badge = file_extension_badge(&hit.path);
                    let display_path = strip_multi_root_prefix(&hit.path);

                    let fill = if selected {
                        p.bg_card_selected
                    } else {
                        p.bg_card
                    };
                    let stroke = Stroke::new(
                        if selected { 1.5_f32 } else { 1.0_f32 },
                        if selected { p.accent } else { p.border_subtle },
                    );

                    let is_fav = self.config.is_favorite(&hit.path);
                    let resp = egui::Frame::default()
                        .fill(fill)
                        .stroke(stroke)
                        .corner_radius(CornerRadius::same(11))
                        .inner_margin(Margin::same(15))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            ui.horizontal(|ui| {
                                render_ext_badge(ui, &badge, p);
                                ui.add(
                                    egui::Label::new(
                                        RichText::new(&hit.title)
                                            .size(16.0)
                                            .strong()
                                            .color(p.text_primary),
                                    )
                                    .wrap(),
                                );
                                if is_fav {
                                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                                        let (sr, _) = ui.allocate_exact_size(
                                            vec2(14.0, 14.0),
                                            Sense::hover(),
                                        );
                                        paint_star_icon(
                                            ui.painter(),
                                            sr.center(),
                                            6.0,
                                            true,
                                            p.status_warn_fg,
                                        );
                                    });
                                }
                            });
                            ui.add_space(3.0);
                            ui.label(
                                RichText::new(display_path)
                                    .size(13.0)
                                    .color(p.text_muted),
                            );
                            if !hit.snippet.trim().is_empty() {
                                ui.add_space(7.0);
                                render_highlighted_snippet(ui, &hit.snippet, p);
                            }
                        })
                        .response
                        .interact(Sense::click());

                    if resp.double_clicked() {
                        self.selected_hit = Some(idx);
                        self.open_api_document(&hit.path);
                    } else if resp.clicked() {
                        self.selected_hit = Some(idx);
                        self.active_search_terms =
                            extract_highlight_terms(&res.query, &hit.matched_terms);
                        self.config.push_history(&res.query);
                        self.config.save();
                        self.spawn_preview(ctx, hit.path.clone());
                    }
                    ui.add_space(10.0);
                }
            });
    }

    fn render_indexed_documents(&mut self, ctx: &egui::Context, ui: &mut egui::Ui, p: Palette) {
        ui.horizontal(|ui| {
            ui.label(
                RichText::new("Arquivos indexados")
                    .size(15.5)
                    .strong()
                    .color(p.text_primary),
            );
            if self.api_online && self.stats.total_documents > 0 {
                egui::Frame::default()
                    .fill(p.bg_subtle)
                    .corner_radius(CornerRadius::same(12))
                    .inner_margin(Margin::symmetric(9, 2))
                    .show(ui, |ui| {
                        ui.label(
                            RichText::new(format!("{}", self.stats.total_documents))
                                .size(12.5)
                                .strong()
                                .color(p.text_secondary),
                        );
                    });
            }
            if self.loading_docs {
                ui.label(RichText::new("Carregando...").size(13.0).color(p.accent));
            }
            ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                ui.label(
                    RichText::new("Mais recentes primeiro")
                        .size(12.5)
                        .color(p.text_muted),
                );
            });
        });
        ui.add_space(12.0);

        if !self.api_online && self.indexed_docs.is_empty() {
            ui.add_space(28.0);
            egui::Frame::default()
                .fill(p.bg_card)
                .stroke(Stroke::new(1.0_f32, p.border_subtle))
                .corner_radius(CornerRadius::same(14))
                .inner_margin(Margin::same(28))
                .show(ui, |ui| {
                    ui.set_width(ui.available_width());
                    ui.vertical_centered(|ui| {
                        ui.label(
                            RichText::new("Não foi possível conectar ao servidor")
                                .size(18.0)
                                .strong()
                                .color(p.text_primary),
                        );
                        ui.add_space(6.0);
                        ui.label(
                            RichText::new(
                                "Inicie o serviço local do Lexicon ou confira o endereço em Ajustes.",
                            )
                            .size(14.0)
                            .color(p.text_secondary),
                        );
                        ui.add_space(16.0);
                        ui.horizontal(|ui| {
                            let pad = ((ui.available_width() - 280.0) * 0.5).max(0.0);
                            ui.add_space(pad);
                            if ui
                                .add(
                                    egui::Button::new(
                                        RichText::new("Tentar novamente")
                                            .size(13.5)
                                            .strong()
                                            .color(p.accent_text),
                                    )
                                    .fill(p.accent_solid)
                                    .stroke(Stroke::NONE)
                                    .corner_radius(CornerRadius::same(9))
                                    .min_size(vec2(146.0, 36.0)),
                                )
                                .clicked()
                            {
                                self.last_error = None;
                                self.spawn_stats(ctx);
                                self.spawn_documents(ctx);
                            }
                            if ui
                                .add(
                                    egui::Button::new(
                                        RichText::new("Abrir Ajustes")
                                            .size(13.5)
                                            .strong()
                                            .color(p.text_primary),
                                    )
                                    .fill(p.bg_subtle)
                                    .stroke(Stroke::new(1.0_f32, p.border_subtle))
                                    .corner_radius(CornerRadius::same(9))
                                    .min_size(vec2(124.0, 36.0)),
                                )
                                .clicked()
                            {
                                self.show_settings = true;
                            }
                        });
                    });
                });
            return;
        }

        if self.indexed_docs.is_empty() && self.docs_loaded_once {
            ui.add_space(28.0);
            egui::Frame::default()
                .fill(p.bg_card)
                .stroke(Stroke::new(1.0_f32, p.border_subtle))
                .corner_radius(CornerRadius::same(14))
                .inner_margin(Margin::same(28))
                .show(ui, |ui| {
                    ui.set_width(ui.available_width());
                    ui.vertical_centered(|ui| {
                        let (title, body) = if self.docs_endpoint_missing {
                            (
                                "Busca pronta para uso",
                                "Digite no campo acima para encontrar seus arquivos. Reinicie o servidor local para exibir a lista de arquivos recentes aqui.",
                            )
                        } else {
                            (
                                "Nenhum arquivo indexado ainda",
                                "Adicione uma pasta no painel esquerdo e clique em Atualizar índice.",
                            )
                        };
                        ui.label(
                            RichText::new(title)
                                .size(17.5)
                                .strong()
                                .color(p.text_primary),
                        );
                        ui.add_space(6.0);
                        ui.label(
                            RichText::new(body)
                                .size(14.0)
                                .color(p.text_secondary),
                        );
                        if !self.docs_endpoint_missing {
                            ui.add_space(14.0);
                            if ui
                                .add(
                                    egui::Button::new(
                                        RichText::new("Atualizar índice")
                                            .size(13.5)
                                            .strong()
                                            .color(p.accent_text),
                                    )
                                    .fill(p.accent_solid)
                                    .stroke(Stroke::NONE)
                                    .corner_radius(CornerRadius::same(9))
                                    .min_size(vec2(150.0, 36.0)),
                                )
                                .clicked()
                            {
                                self.spawn_reindex(ctx);
                            }
                        }
                    });
                });
            return;
        }

        let docs = self.filtered_indexed_docs();
        if docs.is_empty() && !self.indexed_docs.is_empty() {
            ui.add_space(20.0);
            egui::Frame::default()
                .fill(p.bg_card)
                .stroke(Stroke::new(1.0_f32, p.border_subtle))
                .corner_radius(CornerRadius::same(12))
                .inner_margin(Margin::same(22))
                .show(ui, |ui| {
                    ui.set_width(ui.available_width());
                    ui.vertical_centered(|ui| {
                        ui.label(
                            RichText::new(format!(
                                "Nenhum arquivo do tipo \"{}\" na lista recente.",
                                self.file_filter.label()
                            ))
                            .size(15.0)
                            .strong()
                            .color(p.text_primary),
                        );
                        ui.add_space(8.0);
                        if ui
                            .add(
                                egui::Button::new(
                                    RichText::new("Mostrar todos os tipos")
                                        .size(13.0)
                                        .strong()
                                        .color(p.accent_text),
                                )
                                .fill(p.accent_solid)
                                .stroke(Stroke::NONE)
                                .corner_radius(CornerRadius::same(8)),
                            )
                            .clicked()
                        {
                            self.file_filter = FileTypeFilter::All;
                        }
                    });
                });
            return;
        }
        ScrollArea::vertical()
            .id_salt("indexed_docs_scroll")
            .auto_shrink([false, false])
            .show(ui, |ui| {
                for (idx, doc) in docs.iter().enumerate() {
                    let selected = self.selected_doc == Some(idx);
                    let badge = file_extension_badge(&doc.path);
                    let display_path = strip_multi_root_prefix(&doc.path);
                    let is_fav = self.config.is_favorite(&doc.path);

                    let fill = if selected {
                        p.bg_card_selected
                    } else {
                        p.bg_card
                    };
                    let stroke = Stroke::new(
                        if selected { 1.5_f32 } else { 1.0_f32 },
                        if selected { p.accent } else { p.border_subtle },
                    );

                    let resp = egui::Frame::default()
                        .fill(fill)
                        .stroke(stroke)
                        .corner_radius(CornerRadius::same(11))
                        .inner_margin(Margin::same(15))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            ui.horizontal(|ui| {
                                render_ext_badge(ui, &badge, p);
                                ui.add(
                                    egui::Label::new(
                                        RichText::new(&doc.title)
                                            .size(16.0)
                                            .strong()
                                            .color(p.text_primary),
                                    )
                                    .wrap(),
                                );
                                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                                    ui.label(
                                        RichText::new(format_file_size_pt(doc.size_bytes))
                                            .size(12.5)
                                            .color(p.text_muted),
                                    );
                                    if is_fav {
                                        let (sr, _) = ui.allocate_exact_size(
                                            vec2(14.0, 14.0),
                                            Sense::hover(),
                                        );
                                        paint_star_icon(
                                            ui.painter(),
                                            sr.center(),
                                            6.0,
                                            true,
                                            p.status_warn_fg,
                                        );
                                    }
                                });
                            });
                            ui.add_space(3.0);
                            ui.label(
                                RichText::new(display_path)
                                    .size(13.0)
                                    .color(p.text_muted),
                            );
                            if !doc.snippet.trim().is_empty() {
                                ui.add_space(6.0);
                                ui.add(
                                    egui::Label::new(
                                        RichText::new(&doc.snippet)
                                            .size(14.0)
                                            .color(p.text_secondary),
                                    )
                                    .wrap(),
                                );
                            }
                        })
                        .response
                        .interact(Sense::click());

                    if resp.double_clicked() {
                        self.selected_doc = Some(idx);
                        self.open_api_document(&doc.path);
                    } else if resp.clicked() {
                        self.selected_doc = Some(idx);
                        self.active_search_terms.clear();
                        self.spawn_preview(ctx, doc.path.clone());
                    }
                    ui.add_space(10.0);
                }
            });
    }

    fn render_settings_modal(&mut self, ctx: &egui::Context, p: Palette) {
        if !self.show_settings {
            return;
        }

        let mut open = self.show_settings;
        egui::Window::new("Ajustes")
            .open(&mut open)
            .collapsible(false)
            .resizable(false)
            .anchor(Align2::CENTER_CENTER, vec2(0.0, 0.0))
            .fixed_size(vec2(460.0, 0.0))
            .frame(
                egui::Frame::default()
                    .fill(p.bg_panel)
                    .stroke(Stroke::new(1.0_f32, p.border_strong))
                    .corner_radius(CornerRadius::same(14))
                    .inner_margin(Margin::same(20)),
            )
            .show(ctx, |ui| {
                // Theme toggle
                ui.label(
                    RichText::new("Aparência")
                        .size(14.0)
                        .strong()
                        .color(p.text_primary),
                );
                ui.add_space(4.0);
                ui.horizontal(|ui| {
                    for mode in [ThemeMode::Dark, ThemeMode::Light] {
                        let active = self.config.theme == mode;
                        let btn = egui::Button::new(
                            RichText::new(mode.label())
                                .size(13.5)
                                .strong()
                                .color(if active {
                                    p.accent_text
                                } else {
                                    p.text_primary
                                }),
                        )
                        .fill(if active { p.accent_solid } else { p.bg_subtle })
                        .stroke(Stroke::new(
                            1.0_f32,
                            if active {
                                p.accent_solid
                            } else {
                                p.border_subtle
                            },
                        ))
                        .corner_radius(CornerRadius::same(9))
                        .min_size(vec2(150.0, 36.0));
                        if ui.add(btn).clicked() {
                            self.set_theme(ctx, mode);
                        }
                    }
                });

                ui.add_space(16.0);
                ui.separator();
                ui.add_space(14.0);

                // API URL configuration
                ui.label(
                    RichText::new("Conexão com o servidor local")
                        .size(14.0)
                        .strong()
                        .color(p.text_primary),
                );
                ui.add_space(4.0);
                ui.label(
                    RichText::new("Endereço da API:")
                        .size(13.0)
                        .color(p.text_secondary),
                );
                ui.add(
                    egui::TextEdit::singleline(&mut self.api_url_input)
                        .hint_text("http://127.0.0.1:5000")
                        .desired_width(ui.available_width())
                        .margin(Margin::symmetric(10, 8)),
                );
                ui.add_space(6.0);
                ui.horizontal(|ui| {
                    if ui
                        .add(
                            egui::Button::new(
                                RichText::new("Salvar e conectar")
                                    .size(13.0)
                                    .strong()
                                    .color(p.accent_text),
                            )
                            .fill(p.accent_solid)
                            .stroke(Stroke::NONE)
                            .corner_radius(CornerRadius::same(8))
                            .min_size(vec2(156.0, 34.0)),
                        )
                        .clicked()
                    {
                        let normalized = normalize_api_url(&self.api_url_input);
                        self.api_url_input = normalized.clone();
                        self.config.api_url = normalized;
                        self.config.save();
                        self.last_error = None;
                        self.spawn_stats(ctx);
                        self.spawn_documents(ctx);
                        self.show_toast("Endereço do servidor atualizado.", ToastKind::Success);
                    }
                    let reindex_lbl = if self.reindexing {
                        "Reindexando..."
                    } else {
                        "Reindexar agora"
                    };
                    if ui
                        .add_enabled(
                            !self.reindexing,
                            egui::Button::new(
                                RichText::new(reindex_lbl)
                                    .size(13.0)
                                    .strong()
                                    .color(p.accent),
                            )
                            .fill(p.accent_soft)
                            .stroke(Stroke::new(1.0_f32, p.accent))
                            .corner_radius(CornerRadius::same(8))
                            .min_size(vec2(138.0, 34.0)),
                        )
                        .clicked()
                    {
                        self.spawn_reindex(ctx);
                    }
                });

                ui.add_space(16.0);
                ui.separator();
                ui.add_space(14.0);

                // Technical diagnostics (hidden from main screen)
                ui.label(
                    RichText::new("Detalhes técnicos")
                        .size(14.0)
                        .strong()
                        .color(p.text_primary),
                );
                ui.add_space(6.0);
                egui::Frame::default()
                    .fill(p.bg_subtle)
                    .corner_radius(CornerRadius::same(10))
                    .inner_margin(Margin::same(12))
                    .show(ui, |ui| {
                        ui.set_width(ui.available_width());
                        render_stat_row(
                            ui,
                            "Status",
                            if self.api_online {
                                "Conectado"
                            } else {
                                "Desconectado"
                            },
                            if self.api_online {
                                p.status_ok_fg
                            } else {
                                p.status_err_fg
                            },
                            p,
                        );
                        render_stat_row(
                            ui,
                            "Arquivos indexados",
                            &self.stats.total_documents.to_string(),
                            p.text_primary,
                            p,
                        );
                        render_stat_row(
                            ui,
                            "Termos únicos",
                            &self.stats.unique_terms.to_string(),
                            p.text_primary,
                            p,
                        );
                        render_stat_row(
                            ui,
                            "Tamanho indexado",
                            &format_file_size_pt(self.stats.total_bytes_indexed),
                            p.text_primary,
                            p,
                        );
                        render_stat_row(
                            ui,
                            "Latência da busca",
                            &format!(
                                "{:.2} ms (p50 {:.2} ms)",
                                self.latency.last(),
                                self.latency.p50()
                            ),
                            p.text_primary,
                            p,
                        );
                        render_stat_row(
                            ui,
                            "Memória do servidor (RSS)",
                            &format!("{:.1} MB", self.stats.rss_mb),
                            p.text_primary,
                            p,
                        );
                        let watcher_text = if self.stats.watcher.running {
                            format!(
                                "Ativo ({} execuções)",
                                self.stats.watcher.reindex_runs
                            )
                        } else {
                            "Inativo".to_string()
                        };
                        render_stat_row(
                            ui,
                            "Monitoramento automático",
                            &watcher_text,
                            if self.stats.watcher.running {
                                p.status_ok_fg
                            } else {
                                p.text_muted
                            },
                            p,
                        );
                    });
            });

        self.show_settings = open;
    }
}

impl eframe::App for LexiconDesktopApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        self.drain_events(ctx);

        if let Some((_, _, expires)) = self.toast {
            if Instant::now() >= expires {
                self.toast = None;
            }
        }

        if let Some(deadline) = self.debounce_deadline {
            let now = Instant::now();
            if now >= deadline {
                self.trigger_search_now(ctx, false);
            } else {
                ctx.request_repaint_after(deadline.saturating_duration_since(now));
            }
        }

        if self.last_stats_poll.elapsed() >= Duration::from_secs(STATS_REFRESH_SECS) {
            self.spawn_stats(ctx);
        }

        self.handle_keyboard(ctx);

        let p = self.palette();
        self.render_top_bar(ctx, p);
        self.render_footer(ctx, p);
        self.render_sidebar(ctx, p);
        self.render_preview_panel(ctx, p);
        self.render_central_panel(ctx, p);
        self.render_settings_modal(ctx, p);
    }
}

fn render_ext_badge(ui: &mut egui::Ui, badge: &str, p: Palette) {
    egui::Frame::default()
        .fill(p.accent_soft)
        .corner_radius(CornerRadius::same(5))
        .inner_margin(Margin::symmetric(6, 2))
        .show(ui, |ui| {
            ui.label(
                RichText::new(badge)
                    .size(10.5)
                    .strong()
                    .color(p.accent),
            );
        });
}

fn render_stat_row(ui: &mut egui::Ui, label: &str, value: &str, value_color: Color32, p: Palette) {
    ui.horizontal(|ui| {
        ui.label(RichText::new(label).size(13.0).color(p.text_secondary));
        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
            ui.label(RichText::new(value).size(13.0).strong().color(value_color));
        });
    });
}

fn render_highlighted_snippet(ui: &mut egui::Ui, snippet: &str, p: Palette) {
    let mut job = egui::text::LayoutJob::default();
    let normal_fmt = TextFormat {
        font_id: FontId::proportional(14.0),
        color: p.text_secondary,
        line_height: Some(20.0),
        ..Default::default()
    };
    let highlight_fmt = TextFormat {
        font_id: FontId::proportional(14.0),
        color: p.highlight_fg,
        background: p.highlight_bg,
        line_height: Some(20.0),
        ..Default::default()
    };

    for span in parse_snippet_spans(snippet) {
        job.append(
            &span.text,
            0.0,
            if span.highlighted {
                highlight_fmt.clone()
            } else {
                normal_fmt.clone()
            },
        );
    }
    ui.label(job);
}

fn render_segment_job(
    ui: &mut egui::Ui,
    text: &str,
    base_offset: usize,
    ranges: &[(usize, usize)],
    active_occ_idx: Option<usize>,
    normal_fmt: &TextFormat,
    highlight_fmt: &TextFormat,
    active_fmt: &TextFormat,
) -> egui::Response {
    let seg_end = base_offset + text.len();
    let mut job = egui::text::LayoutJob::default();
    let mut cursor = base_offset;

    for (idx, &(start, end)) in ranges.iter().enumerate() {
        if end <= base_offset {
            continue;
        }
        if start >= seg_end {
            break;
        }
        let s = start.max(base_offset);
        let e = end.min(seg_end);
        if s > cursor {
            job.append(
                &text[(cursor - base_offset)..(s - base_offset)],
                0.0,
                normal_fmt.clone(),
            );
        }
        if e > s {
            let fmt = if active_occ_idx == Some(idx) {
                active_fmt
            } else {
                highlight_fmt
            };
            job.append(&text[(s - base_offset)..(e - base_offset)], 0.0, fmt.clone());
            cursor = e;
        }
    }

    if cursor < seg_end {
        job.append(&text[(cursor - base_offset)..], 0.0, normal_fmt.clone());
    }

    ui.add(egui::Label::new(job).wrap().selectable(true))
}

fn render_preview_content(
    ui: &mut egui::Ui,
    content: &str,
    ranges: &[(usize, usize)],
    active_occ_idx: Option<usize>,
    scroll_to_active: bool,
    font: FontId,
    line_height: f32,
    p: Palette,
) {
    let normal_fmt = TextFormat {
        font_id: font.clone(),
        color: p.text_primary,
        line_height: Some(line_height),
        ..Default::default()
    };
    if ranges.is_empty() {
        let mut job = egui::text::LayoutJob::default();
        job.append(content, 0.0, normal_fmt);
        ui.add(egui::Label::new(job).wrap().selectable(true));
        return;
    }

    let highlight_fmt = TextFormat {
        font_id: font.clone(),
        color: p.highlight_fg,
        background: p.highlight_bg,
        line_height: Some(line_height),
        ..Default::default()
    };
    let active_fmt = TextFormat {
        font_id: font,
        color: p.active_highlight_fg,
        background: p.active_highlight_bg,
        line_height: Some(line_height),
        ..Default::default()
    };

    if let Some(active_range) = active_occ_idx.and_then(|i| ranges.get(i).copied()) {
        let split = split_content_around_active_line(content, active_range);
        ui.vertical(|ui| {
            ui.spacing_mut().item_spacing.y = 0.0;
            if !split.before.is_empty() {
                render_segment_job(
                    ui,
                    split.before.trim_end_matches('\n'),
                    0,
                    ranges,
                    active_occ_idx,
                    &normal_fmt,
                    &highlight_fmt,
                    &active_fmt,
                );
            }
            let active_resp = render_segment_job(
                ui,
                split.active_line,
                split.active_start,
                ranges,
                active_occ_idx,
                &normal_fmt,
                &highlight_fmt,
                &active_fmt,
            );
            if scroll_to_active {
                active_resp.scroll_to_me(Some(Align::Center));
            }
            if !split.after.is_empty() {
                let after_text = split.after.strip_prefix('\n').unwrap_or(split.after);
                let after_base = split.active_end + (split.after.len() - after_text.len());
                if !after_text.is_empty() {
                    render_segment_job(
                        ui,
                        after_text,
                        after_base,
                        ranges,
                        active_occ_idx,
                        &normal_fmt,
                        &highlight_fmt,
                        &active_fmt,
                    );
                }
            }
        });
        return;
    }

    render_segment_job(
        ui,
        content,
        0,
        ranges,
        active_occ_idx,
        &normal_fmt,
        &highlight_fmt,
        &active_fmt,
    );
}
