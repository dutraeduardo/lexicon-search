use crate::client::LexiconClient;
use crate::models::{
    file_extension_badge, normalize_api_url, parse_snippet_spans, step_selection, AppConfig,
    FoldersResponse, LatencyTracker, PreviewResponse, ReindexResponse, SearchMode, SearchResponse,
    StatsResponse, SuggestResponse,
};
use eframe::egui::{
    self, Color32, FontId, Key, Margin, RichText, CornerRadius, ScrollArea, Stroke, TextFormat,
    TextStyle,
};
use std::path::Path;
use std::process::Command;
use std::sync::mpsc::{self, Receiver, Sender};
use std::thread;
use std::time::{Duration, Instant};

const DEBOUNCE_MS: u64 = 120;
const STATS_REFRESH_SECS: u64 = 5;

// Palette: refined dark slate + crisp indigo/emerald accents
const BG_APP: Color32 = Color32::from_rgb(15, 18, 25);
const BG_PANEL: Color32 = Color32::from_rgb(20, 24, 34);
const BG_CARD: Color32 = Color32::from_rgb(26, 31, 44);
const BG_CARD_SELECTED: Color32 = Color32::from_rgb(33, 44, 68);
const BORDER_SUBTLE: Color32 = Color32::from_rgb(45, 53, 72);
const ACCENT: Color32 = Color32::from_rgb(99, 132, 255);
const ACCENT_SOFT: Color32 = Color32::from_rgb(43, 58, 102);
const TEXT_PRIMARY: Color32 = Color32::from_rgb(232, 237, 247);
const TEXT_MUTED: Color32 = Color32::from_rgb(142, 154, 178);
const STATUS_OK: Color32 = Color32::from_rgb(52, 211, 153);
const STATUS_WARN: Color32 = Color32::from_rgb(251, 191, 36);
const STATUS_ERR: Color32 = Color32::from_rgb(248, 113, 113);
const HIGHLIGHT_BG: Color32 = Color32::from_rgb(76, 61, 20);
const HIGHLIGHT_FG: Color32 = Color32::from_rgb(253, 224, 71);

enum WorkerEvent {
    Search {
        req_id: u64,
        result: Result<SearchResponse, String>,
    },
    Suggest {
        req_id: u64,
        result: Result<SuggestResponse, String>,
    },
    Stats(Result<StatsResponse, String>),
    Preview {
        path: String,
        result: Result<PreviewResponse, String>,
    },
    Reindex(Result<ReindexResponse, String>),
    FoldersUpdated(Result<FoldersResponse, String>),
}

pub struct LexiconDesktopApp {
    client: LexiconClient,
    tx: Sender<WorkerEvent>,
    rx: Receiver<WorkerEvent>,
    config: AppConfig,

    api_url_input: String,
    api_online: bool,
    last_stats_poll: Instant,

    query: String,
    focus_search_next: bool,
    debounce_deadline: Option<Instant>,
    search_req_id: u64,
    suggest_req_id: u64,
    searching: bool,
    reindexing: bool,
    loading_preview: bool,

    search_result: Option<SearchResponse>,
    suggestions: Vec<crate::models::SuggestionItem>,
    show_suggestions: bool,
    selected_suggestion: Option<usize>,
    selected_hit: Option<usize>,

    stats: StatsResponse,
    latency: LatencyTracker,

    preview: Option<PreviewResponse>,
    preview_error: Option<String>,
    last_error: Option<String>,

    toast: Option<(String, Instant)>,

    new_folder_input: String,
    editable_folders: Vec<String>,
    folders_dirty: bool,
    show_sidebar: bool,
}

impl LexiconDesktopApp {
    pub fn new(cc: &eframe::CreationContext<'_>) -> Self {
        configure_theme(&cc.egui_ctx);

        let (tx, rx) = mpsc::channel();
        let config = AppConfig::load();
        let api_url_input = config.api_url.clone();
        let client = LexiconClient::new();

        let mut app = Self {
            client,
            tx,
            rx,
            config,
            api_url_input,
            api_online: false,
            last_stats_poll: Instant::now() - Duration::from_secs(STATS_REFRESH_SECS),
            query: String::new(),
            focus_search_next: true,
            debounce_deadline: None,
            search_req_id: 0,
            suggest_req_id: 0,
            searching: false,
            reindexing: false,
            loading_preview: false,
            search_result: None,
            suggestions: Vec::new(),
            show_suggestions: false,
            selected_suggestion: None,
            selected_hit: None,
            stats: StatsResponse::default(),
            latency: LatencyTracker::default(),
            preview: None,
            preview_error: None,
            last_error: None,
            toast: None,
            new_folder_input: String::new(),
            editable_folders: Vec::new(),
            folders_dirty: false,
            show_sidebar: true,
        };

        app.spawn_stats(&cc.egui_ctx);
        app
    }

    fn base_url(&self) -> String {
        normalize_api_url(&self.config.api_url)
    }

    fn show_toast(&mut self, msg: impl Into<String>) {
        self.toast = Some((msg.into(), Instant::now() + Duration::from_secs(3)));
    }

    fn schedule_search(&mut self) {
        let trimmed = self.query.trim();
        if trimmed.is_empty() {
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
            return;
        }

        if save_history {
            self.config.push_history(&trimmed);
            self.config.save();
        }

        self.debounce_deadline = None;
        self.searching = true;
        self.last_error = None;
        self.search_req_id = self.search_req_id.wrapping_add(1);
        self.suggest_req_id = self.suggest_req_id.wrapping_add(1);

        let search_id = self.search_req_id;
        let suggest_id = self.suggest_req_id;
        let mode = self.config.mode;
        let base_url = self.base_url();

        let client_s = self.client.clone();
        let tx_s = self.tx.clone();
        let ctx_s = ctx.clone();
        let q_s = trimmed.clone();
        thread::spawn(move || {
            let result = client_s.search(&base_url, &q_s, mode, 25);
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
                                let p = first.path.clone();
                                self.spawn_preview(ctx, p);
                            } else {
                                self.preview = None;
                                self.preview_error = None;
                            }
                            self.search_result = Some(res);
                            self.last_error = None;
                        }
                        Err(err) => {
                            self.api_online = false;
                            self.last_error = Some(err);
                        }
                    }
                }
                WorkerEvent::Suggest { req_id, result } => {
                    if req_id != self.suggest_req_id {
                        continue;
                    }
                    if let Ok(res) = result {
                        self.suggestions = res.suggestions;
                        self.show_suggestions = !self.suggestions.is_empty() && !self.query.trim().is_empty();
                        self.selected_suggestion = None;
                    }
                }
                WorkerEvent::Stats(result) => match result {
                    Ok(stats) => {
                        self.api_online = true;
                        if !self.folders_dirty {
                            if !stats.watcher.watched_folders.is_empty() {
                                self.editable_folders = stats.watcher.watched_folders.clone();
                            } else if !stats.root_path.is_empty() {
                                self.editable_folders = vec![stats.root_path.clone()];
                            }
                        }
                        self.stats = stats;
                    }
                    Err(err) => {
                        self.api_online = false;
                        if self.last_error.is_none() {
                            self.last_error = Some(err);
                        }
                    }
                },
                WorkerEvent::Preview { path, result } => {
                    self.loading_preview = false;
                    match result {
                        Ok(prev) => {
                            self.preview = Some(prev);
                            self.preview_error = None;
                        }
                        Err(err) => {
                            self.preview = None;
                            self.preview_error = Some(format!("Preview unavailable for '{path}': {err}"));
                        }
                    }
                }
                WorkerEvent::Reindex(result) => {
                    self.reindexing = false;
                    match result {
                        Ok(rep) => {
                            self.api_online = true;
                            self.show_toast(format!(
                                "Reindexed: +{} ~{} -{} ({} docs, {:.1} ms)",
                                rep.added, rep.updated, rep.removed, rep.total_documents, rep.elapsed_ms
                            ));
                            self.spawn_stats(ctx);
                            if !self.query.trim().is_empty() {
                                self.trigger_search_now(ctx, false);
                            }
                        }
                        Err(err) => {
                            self.last_error = Some(err.clone());
                            self.show_toast(format!("Reindex failed: {err}"));
                        }
                    }
                }
                WorkerEvent::FoldersUpdated(result) => match result {
                    Ok(res) => {
                        self.folders_dirty = false;
                        self.editable_folders = res.watched_folders;
                        self.show_toast("Watched folders updated and reindexed.");
                        self.spawn_stats(ctx);
                        if !self.query.trim().is_empty() {
                            self.trigger_search_now(ctx, false);
                        }
                    }
                    Err(err) => {
                        self.last_error = Some(err.clone());
                        self.show_toast(format!("Folder update rejected: {err}"));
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
            if self.show_suggestions {
                self.show_suggestions = false;
                self.selected_suggestion = None;
            } else {
                self.selected_hit = None;
            }
        }

        let down = ctx.input(|i| i.key_pressed(Key::ArrowDown));
        let up = ctx.input(|i| i.key_pressed(Key::ArrowUp));
        let enter = ctx.input(|i| i.key_pressed(Key::Enter));

        if self.show_suggestions && !self.suggestions.is_empty() {
            if down {
                self.selected_suggestion =
                    step_selection(self.selected_suggestion, self.suggestions.len(), 1);
            } else if up {
                self.selected_suggestion =
                    step_selection(self.selected_suggestion, self.suggestions.len(), -1);
            } else if enter {
                if let Some(idx) = self.selected_suggestion {
                    if let Some(item) = self.suggestions.get(idx) {
                        let term = item.term.clone();
                        self.apply_suggestion(ctx, &term);
                        return;
                    }
                }
            }
        } else if let Some(res) = self.search_result.as_ref() {
            if !res.hits.is_empty() {
                let len = res.hits.len();
                let mut preview_to_load: Option<String> = None;
                if down {
                    self.selected_hit = step_selection(self.selected_hit, len, 1);
                    if let Some(idx) = self.selected_hit {
                        preview_to_load = res.hits.get(idx).map(|h| h.path.clone());
                    }
                } else if up {
                    self.selected_hit = step_selection(self.selected_hit, len, -1);
                    if let Some(idx) = self.selected_hit {
                        preview_to_load = res.hits.get(idx).map(|h| h.path.clone());
                    }
                } else if enter {
                    if let Some(idx) = self.selected_hit {
                        preview_to_load = res.hits.get(idx).map(|h| h.path.clone());
                    }
                }
                if let Some(path) = preview_to_load {
                    self.spawn_preview(ctx, path);
                }
            }
        }
    }

    fn copy_to_clipboard(&mut self, text: &str) {
        match arboard::Clipboard::new() {
            Ok(mut clip) => match clip.set_text(text.to_string()) {
                Ok(()) => self.show_toast("Path copied to clipboard."),
                Err(e) => self.show_toast(format!("Clipboard error: {e}")),
            },
            Err(e) => self.show_toast(format!("Clipboard unavailable: {e}")),
        }
    }

    fn open_parent_directory(&mut self, full_path: &str) {
        let path = Path::new(full_path);
        let target = if path.is_dir() {
            path
        } else {
            path.parent().unwrap_or(path)
        };

        let result = if cfg!(target_os = "macos") {
            Command::new("open").arg(target).spawn()
        } else if cfg!(target_os = "windows") {
            Command::new("explorer").arg(target).spawn()
        } else {
            Command::new("xdg-open").arg(target).spawn()
        };

        match result {
            Ok(_) => self.show_toast(format!("Opened {}", target.display())),
            Err(e) => self.show_toast(format!("Could not open directory: {e}")),
        }
    }
}

impl eframe::App for LexiconDesktopApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        self.drain_events(ctx);

        // Expire toast message.
        if let Some((_, expires)) = self.toast {
            if Instant::now() >= expires {
                self.toast = None;
            }
        }

        // Fire debounced as-you-type search.
        if let Some(deadline) = self.debounce_deadline {
            let now = Instant::now();
            if now >= deadline {
                self.trigger_search_now(ctx, false);
            } else {
                ctx.request_repaint_after(deadline.saturating_duration_since(now));
            }
        }

        // Periodic stats polling for live watcher status.
        if self.last_stats_poll.elapsed() >= Duration::from_secs(STATS_REFRESH_SECS) {
            self.spawn_stats(ctx);
        }

        self.handle_keyboard(ctx);

        // Top search header bar.
        egui::TopBottomPanel::top("top_bar")
            .frame(
                egui::Frame::default()
                    .fill(BG_PANEL)
                    .inner_margin(Margin::symmetric(16, 12))
                    .stroke(Stroke::new(1.0_f32, BORDER_SUBTLE)),
            )
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    let toggle_label = if self.show_sidebar { "◧" } else { "☰" };
                    if ui
                        .add(egui::Button::new(toggle_label).min_size(egui::vec2(30.0, 30.0)))
                        .on_hover_text("Toggle index management sidebar")
                        .clicked()
                    {
                        self.show_sidebar = !self.show_sidebar;
                    }

                    ui.label(
                        RichText::new("lexicon")
                            .size(19.0)
                            .strong()
                            .color(ACCENT),
                    );
                    ui.label(
                        RichText::new("v1.0.0")
                            .size(11.0)
                            .color(TEXT_MUTED),
                    );
                    ui.add_space(10.0);

                    let available = (ui.available_width() - 320.0).max(200.0);
                    let search_edit = egui::TextEdit::singleline(&mut self.query)
                        .hint_text("Search files, symbols, \"exact phrase\", ext:md  (/ or Ctrl+K)")
                        .desired_width(available)
                        .margin(Margin::symmetric(10, 7));
                    let response = ui.add(search_edit);

                    if self.focus_search_next {
                        response.request_focus();
                        self.focus_search_next = false;
                    }

                    if response.changed() {
                        self.schedule_search();
                    }

                    if response.lost_focus() && ui.input(|i| i.key_pressed(Key::Enter)) {
                        self.trigger_search_now(ctx, true);
                    }

                    ui.add_space(6.0);
                    for mode in [SearchMode::Exact, SearchMode::Fuzzy, SearchMode::Prefix] {
                        let selected = self.config.mode == mode;
                        let btn = egui::Button::new(
                            RichText::new(mode.label())
                                .size(12.5)
                                .color(if selected { Color32::WHITE } else { TEXT_MUTED }),
                        )
                        .fill(if selected { ACCENT_SOFT } else { BG_CARD })
                        .stroke(Stroke::new(
                            1.0_f32,
                            if selected { ACCENT } else { BORDER_SUBTLE },
                        ))
                        .corner_radius(CornerRadius::same(6));
                        if ui.add(btn).clicked() && self.config.mode != mode {
                            self.config.mode = mode;
                            self.config.save();
                            if !self.query.trim().is_empty() {
                                self.trigger_search_now(ctx, false);
                            }
                        }
                    }

                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        let (dot_color, label) = if self.api_online {
                            (STATUS_OK, "ONLINE")
                        } else {
                            (STATUS_ERR, "OFFLINE")
                        };
                        ui.label(RichText::new(label).size(11.0).strong().color(dot_color));
                        ui.label(RichText::new("●").size(10.0).color(dot_color));
                    });
                });

                // Real-time autocomplete suggestion pills.
                if self.show_suggestions && !self.suggestions.is_empty() {
                    ui.add_space(6.0);
                    ui.horizontal_wrapped(|ui| {
                        ui.label(RichText::new("Suggestions:").size(11.5).color(TEXT_MUTED));
                        let list = self.suggestions.clone();
                        for (idx, item) in list.iter().enumerate() {
                            let is_sel = self.selected_suggestion == Some(idx);
                            let chip = egui::Button::new(
                                RichText::new(format!("{} ({})", item.term, item.frequency))
                                    .size(11.5)
                                    .color(if is_sel { Color32::WHITE } else { TEXT_PRIMARY }),
                            )
                            .fill(if is_sel { ACCENT } else { BG_CARD })
                            .stroke(Stroke::new(1.0_f32, if is_sel { ACCENT } else { BORDER_SUBTLE }))
                            .corner_radius(CornerRadius::same(12));
                            if ui.add(chip).clicked() {
                                self.apply_suggestion(ctx, &item.term);
                                break;
                            }
                        }
                    });
                }
            });

        // Bottom status bar with metrics & transient toast.
        egui::TopBottomPanel::bottom("status_bar")
            .frame(
                egui::Frame::default()
                    .fill(BG_PANEL)
                    .inner_margin(Margin::symmetric(16, 6))
                    .stroke(Stroke::new(1.0_f32, BORDER_SUBTLE)),
            )
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    ui.label(
                        RichText::new(format!(
                            "Docs: {}  |  Terms: {}  |  Latency: {:.2} ms (p50 {:.2} ms)  |  RSS: {:.1} MB",
                            self.stats.total_documents,
                            self.stats.unique_terms,
                            self.latency.last(),
                            self.latency.p50(),
                            self.stats.rss_mb
                        ))
                        .size(11.5)
                        .color(TEXT_MUTED),
                    );

                    ui.separator();
                    let w_color = if self.stats.watcher.running {
                        STATUS_OK
                    } else {
                        STATUS_WARN
                    };
                    let w_text = if self.stats.watcher.running {
                        format!("Watcher: active ({} runs)", self.stats.watcher.reindex_runs)
                    } else {
                        "Watcher: idle".to_string()
                    };
                    ui.label(RichText::new(w_text).size(11.5).color(w_color));

                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        if let Some((msg, _)) = &self.toast {
                            ui.label(RichText::new(msg).size(11.5).color(STATUS_OK));
                        } else if self.searching {
                            ui.label(RichText::new("Searching...").size(11.5).color(ACCENT));
                        } else if self.reindexing {
                            ui.label(RichText::new("Reindexing...").size(11.5).color(STATUS_WARN));
                        }
                    });
                });
            });

        // Left sidebar: Index Management, Watched Folders, History, API URL.
        if self.show_sidebar {
            egui::SidePanel::left("sidebar")
                .resizable(true)
                .default_width(250.0)
                .min_width(210.0)
                .max_width(360.0)
                .frame(
                    egui::Frame::default()
                        .fill(BG_PANEL)
                        .inner_margin(Margin::same(12))
                        .stroke(Stroke::new(1.0_f32, BORDER_SUBTLE)),
                )
                .show(ctx, |ui| {
                    ScrollArea::vertical().show(ui, |ui| {
                        ui.label(RichText::new("INDEX STATUS").size(11.0).strong().color(TEXT_MUTED));
                        ui.add_space(4.0);
                        egui::Frame::default()
                            .fill(BG_CARD)
                            .corner_radius(CornerRadius::same(8))
                            .inner_margin(Margin::same(10))
                            .stroke(Stroke::new(1.0_f32, BORDER_SUBTLE))
                            .show(ui, |ui| {
                                ui.set_width(ui.available_width());
                                ui.label(RichText::new(format!("{} documents", self.stats.total_documents)).strong().color(TEXT_PRIMARY));
                                ui.label(RichText::new(format!("{} unique terms", self.stats.unique_terms)).size(12.0).color(TEXT_MUTED));
                                ui.label(RichText::new(format!("p50 latency: {:.2} ms", self.latency.p50())).size(12.0).color(TEXT_MUTED));
                                ui.add_space(6.0);
                                let reindex_label = if self.reindexing { "Reindexing..." } else { "↻  Reindexar agora" };
                                if ui
                                    .add_enabled(
                                        !self.reindexing,
                                        egui::Button::new(RichText::new(reindex_label).strong().color(Color32::WHITE))
                                            .fill(ACCENT_SOFT)
                                            .stroke(Stroke::new(1.0_f32, ACCENT))
                                            .min_size(egui::vec2(ui.available_width(), 28.0)),
                                    )
                                    .clicked()
                                {
                                    self.spawn_reindex(ctx);
                                }
                            });

                        ui.add_space(14.0);
                        ui.label(RichText::new("WATCHED FOLDERS").size(11.0).strong().color(TEXT_MUTED));
                        ui.add_space(4.0);
                        let mut remove_idx: Option<usize> = None;
                        for (idx, folder) in self.editable_folders.iter().enumerate() {
                            ui.horizontal(|ui| {
                                ui.label(RichText::new(folder).size(11.5).color(TEXT_PRIMARY))
                                    .on_hover_text(folder);
                                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                    if ui.small_button("×").on_hover_text("Remove folder").clicked() {
                                        remove_idx = Some(idx);
                                    }
                                });
                            });
                        }
                        if let Some(idx) = remove_idx {
                            self.editable_folders.remove(idx);
                            self.folders_dirty = true;
                        }
                        ui.add_space(4.0);
                        ui.horizontal(|ui| {
                            let w = (ui.available_width() - 44.0).max(80.0);
                            ui.add(
                                egui::TextEdit::singleline(&mut self.new_folder_input)
                                    .hint_text("/abs/path/to/dir")
                                    .desired_width(w),
                            );
                            if ui.small_button("Add").clicked() {
                                let candidate = self.new_folder_input.trim().to_string();
                                if !candidate.is_empty() && !self.editable_folders.contains(&candidate) {
                                    self.editable_folders.push(candidate);
                                    self.new_folder_input.clear();
                                    self.folders_dirty = true;
                                }
                            }
                        });
                        if self.folders_dirty {
                            ui.add_space(4.0);
                            if ui
                                .button(RichText::new("Apply watched folders").size(11.5).color(STATUS_OK))
                                .clicked()
                            {
                                self.spawn_update_folders(ctx);
                            }
                        }

                        ui.add_space(14.0);
                        ui.horizontal(|ui| {
                            ui.label(RichText::new("RECENT SEARCHES").size(11.0).strong().color(TEXT_MUTED));
                            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                if !self.config.history.is_empty() && ui.small_button("Clear").clicked() {
                                    self.config.history.clear();
                                    self.config.save();
                                }
                            });
                        });
                        ui.add_space(4.0);
                        if self.config.history.is_empty() {
                            ui.label(RichText::new("No searches yet.").size(11.5).color(TEXT_MUTED));
                        } else {
                            let hist = self.config.history.clone();
                            for item in hist {
                                if ui
                                    .add(
                                        egui::Button::new(RichText::new(&item).size(12.0).color(TEXT_PRIMARY))
                                            .fill(BG_CARD)
                                            .min_size(egui::vec2(ui.available_width(), 22.0)),
                                    )
                                    .clicked()
                                {
                                    self.query = item;
                                    self.trigger_search_now(ctx, false);
                                }
                            }
                        }

                        ui.add_space(14.0);
                        ui.label(RichText::new("API CONNECTION").size(11.0).strong().color(TEXT_MUTED));
                        ui.add_space(4.0);
                        ui.add(
                            egui::TextEdit::singleline(&mut self.api_url_input)
                                .hint_text("http://127.0.0.1:5000")
                                .desired_width(ui.available_width()),
                        );
                        ui.add_space(4.0);
                        if ui
                            .add(egui::Button::new("Save & Connect").min_size(egui::vec2(ui.available_width(), 24.0)))
                            .clicked()
                        {
                            let normalized = normalize_api_url(&self.api_url_input);
                            self.api_url_input = normalized.clone();
                            self.config.api_url = normalized;
                            self.config.save();
                            self.last_error = None;
                            self.spawn_stats(ctx);
                            self.show_toast("API URL updated.");
                        }
                    });
                });
        }

        // Right side panel: Document preview.
        egui::SidePanel::right("preview_panel")
            .resizable(true)
            .default_width(440.0)
            .min_width(280.0)
            .frame(
                egui::Frame::default()
                    .fill(BG_PANEL)
                    .inner_margin(Margin::same(14))
                    .stroke(Stroke::new(1.0_f32, BORDER_SUBTLE)),
            )
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    ui.label(RichText::new("PREVIEW").size(11.0).strong().color(TEXT_MUTED));
                    if self.loading_preview {
                        ui.label(RichText::new("Loading...").size(11.0).color(ACCENT));
                    }
                });
                ui.add_space(6.0);

                if let Some(prev) = self.preview.clone() {
                    ui.label(RichText::new(&prev.title).size(15.5).strong().color(TEXT_PRIMARY));
                    ui.label(RichText::new(&prev.path).size(11.5).color(ACCENT));
                    ui.add_space(4.0);
                    ui.horizontal(|ui| {
                        ui.label(
                            RichText::new(format!(
                                "{} lines  •  {} bytes{}",
                                prev.total_lines,
                                prev.size_bytes,
                                if prev.truncated { " (truncated)" } else { "" }
                            ))
                            .size(11.0)
                            .color(TEXT_MUTED),
                        );
                    });
                    ui.add_space(6.0);
                    ui.horizontal(|ui| {
                        let copy_target = if prev.full_path.is_empty() {
                            prev.path.clone()
                        } else {
                            prev.full_path.clone()
                        };
                        if ui.button("Copy path").clicked() {
                            self.copy_to_clipboard(&copy_target);
                        }
                        if !prev.full_path.is_empty() && ui.button("Open directory").clicked() {
                            self.open_parent_directory(&prev.full_path);
                        }
                    });
                    ui.add_space(8.0);
                    ui.separator();
                    ScrollArea::both().auto_shrink([false, false]).show(ui, |ui| {
                        ui.add(
                            egui::Label::new(
                                RichText::new(&prev.content)
                                    .font(FontId::monospace(12.0))
                                    .color(TEXT_PRIMARY),
                            )
                            .selectable(true),
                        );
                    });
                } else if let Some(err) = &self.preview_error {
                    ui.label(RichText::new(err).color(STATUS_ERR).size(12.5));
                } else {
                    ui.centered_and_justified(|ui| {
                        ui.label(
                            RichText::new("Select a search result to inspect its content.")
                                .color(TEXT_MUTED)
                                .size(13.0),
                        );
                    });
                }
            });

        // Central panel: Search results list.
        egui::CentralPanel::default()
            .frame(egui::Frame::default().fill(BG_APP).inner_margin(Margin::same(16)))
            .show(ctx, |ui| {
                if let Some(err) = &self.last_error {
                    egui::Frame::default()
                        .fill(Color32::from_rgb(56, 24, 28))
                        .stroke(Stroke::new(1.0_f32, STATUS_ERR))
                        .corner_radius(CornerRadius::same(6))
                        .inner_margin(Margin::same(8))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            ui.label(RichText::new(err).size(12.0).color(STATUS_ERR));
                        });
                    ui.add_space(8.0);
                }

                if let Some(res) = self.search_result.clone() {
                    ui.horizontal(|ui| {
                        ui.label(
                            RichText::new(format!(
                                "{} hit(s) in {:.2} ms",
                                res.total_hits, res.latency_ms
                            ))
                            .size(12.5)
                            .color(TEXT_MUTED),
                        );
                        if let Some(dym) = &res.did_you_mean {
                            ui.separator();
                            ui.label(RichText::new("Did you mean:").size(12.0).color(TEXT_MUTED));
                            if ui.link(RichText::new(dym).size(12.0).color(ACCENT)).clicked() {
                                self.query = dym.clone();
                                self.trigger_search_now(ctx, true);
                            }
                        }
                    });
                    ui.add_space(8.0);

                    if res.hits.is_empty() {
                        ui.label(
                            RichText::new("No matching documents found. Try Fuzzy or Prefix/Trie mode.")
                                .color(TEXT_MUTED)
                                .size(13.5),
                        );
                    } else {
                        ScrollArea::vertical().show(ui, |ui| {
                            for (idx, hit) in res.hits.iter().enumerate() {
                                let selected = self.selected_hit == Some(idx);
                                let card_frame = egui::Frame::default()
                                    .fill(if selected { BG_CARD_SELECTED } else { BG_CARD })
                                    .stroke(Stroke::new(
                                        1.0_f32,
                                        if selected { ACCENT } else { BORDER_SUBTLE },
                                    ))
                                    .corner_radius(CornerRadius::same(8))
                                    .inner_margin(Margin::same(12));

                                let resp = card_frame
                                    .show(ui, |ui| {
                                        ui.set_width(ui.available_width());
                                        ui.horizontal(|ui| {
                                            let badge = file_extension_badge(&hit.path);
                                            egui::Frame::default()
                                                .fill(ACCENT_SOFT)
                                                .corner_radius(CornerRadius::same(4))
                                                .inner_margin(Margin::symmetric(5, 2))
                                                .show(ui, |ui| {
                                                    ui.label(RichText::new(badge).size(10.0).strong().color(ACCENT));
                                                });
                                            ui.label(RichText::new(&hit.title).size(14.0).strong().color(TEXT_PRIMARY));
                                            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                                ui.label(
                                                    RichText::new(format!("{:.2}", hit.score))
                                                        .size(11.5)
                                                        .color(STATUS_OK),
                                                );
                                            });
                                        });
                                        ui.label(RichText::new(&hit.path).size(11.5).color(TEXT_MUTED));
                                        ui.add_space(4.0);
                                        render_highlighted_snippet(ui, &hit.snippet);
                                    })
                                    .response;

                                if resp.interact(egui::Sense::click()).clicked() {
                                    self.selected_hit = Some(idx);
                                    self.config.push_history(&res.query);
                                    self.config.save();
                                    self.spawn_preview(ctx, hit.path.clone());
                                }
                                ui.add_space(6.0);
                            }
                        });
                    }
                } else {
                    ui.vertical_centered(|ui| {
                        ui.add_space(120.0);
                        ui.label(RichText::new("Lexicon Search").size(26.0).strong().color(TEXT_PRIMARY));
                        ui.add_space(6.0);
                        ui.label(
                            RichText::new("100% native Rust desktop client • BM25F • Trie • Fuzzy")
                                .size(13.0)
                                .color(TEXT_MUTED),
                        );
                        ui.add_space(16.0);
                        ui.label(
                            RichText::new("Type above to search as-you-type, or use Up/Down/Enter/Esc.")
                                .size(12.5)
                                .color(TEXT_MUTED),
                        );
                    });
                }
            });
    }
}

fn render_highlighted_snippet(ui: &mut egui::Ui, snippet: &str) {
    let mut job = egui::text::LayoutJob::default();
    let normal_fmt = TextFormat {
        font_id: FontId::proportional(12.5),
        color: TEXT_PRIMARY,
        ..Default::default()
    };
    let highlight_fmt = TextFormat {
        font_id: FontId::proportional(12.5),
        color: HIGHLIGHT_FG,
        background: HIGHLIGHT_BG,
        ..Default::default()
    };

    for span in parse_snippet_spans(snippet) {
        job.append(&span.text, 0.0, if span.highlighted { highlight_fmt.clone() } else { normal_fmt.clone() });
    }
    ui.label(job);
}

fn configure_theme(ctx: &egui::Context) {
    let mut visuals = egui::Visuals::dark();
    visuals.panel_fill = BG_PANEL;
    visuals.window_fill = BG_CARD;
    visuals.faint_bg_color = BG_CARD;
    visuals.extreme_bg_color = BG_APP;
    visuals.selection.bg_fill = ACCENT_SOFT;
    visuals.selection.stroke = Stroke::new(1.0_f32, ACCENT);
    ctx.set_visuals(visuals);

    let mut style = (*ctx.style()).clone();
    style.text_styles.insert(TextStyle::Body, FontId::proportional(13.0));
    style.text_styles.insert(TextStyle::Button, FontId::proportional(12.5));
    ctx.set_style(style);
}
