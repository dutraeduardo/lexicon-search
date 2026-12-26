use crate::models::ThemeMode;
use eframe::egui::{
    self, pos2, vec2, Color32, CornerRadius, FontId, Margin, Painter, Pos2, Rect, Stroke,
    TextStyle,
};
use std::f32::consts::TAU;

/// High-contrast color palette (WCAG AA/AAA) supporting dark and light themes.
#[derive(Debug, Clone, Copy)]
pub struct Palette {
    pub bg_app: Color32,
    pub bg_panel: Color32,
    pub bg_card: Color32,
    pub bg_card_hover: Color32,
    pub bg_card_selected: Color32,
    pub bg_input: Color32,
    pub bg_subtle: Color32,
    pub border_subtle: Color32,
    pub border_strong: Color32,
    pub accent: Color32,
    pub accent_solid: Color32,
    pub accent_soft: Color32,
    pub accent_text: Color32,
    pub text_primary: Color32,
    pub text_secondary: Color32,
    pub text_muted: Color32,
    pub status_ok_fg: Color32,
    pub status_ok_bg: Color32,
    pub status_err_fg: Color32,
    pub status_err_bg: Color32,
    pub status_warn_fg: Color32,
    pub status_warn_bg: Color32,
    pub highlight_bg: Color32,
    pub highlight_fg: Color32,
    pub active_highlight_bg: Color32,
    pub active_highlight_fg: Color32,
}

impl Palette {
    pub fn for_mode(mode: ThemeMode) -> Self {
        match mode {
            ThemeMode::Dark => Self::dark(),
            ThemeMode::Light => Self::light(),
        }
    }

    pub fn dark() -> Self {
        Self {
            bg_app: Color32::from_rgb(15, 18, 25),
            bg_panel: Color32::from_rgb(21, 26, 36),
            bg_card: Color32::from_rgb(28, 35, 49),
            bg_card_hover: Color32::from_rgb(35, 44, 62),
            bg_card_selected: Color32::from_rgb(33, 50, 82),
            bg_input: Color32::from_rgb(18, 23, 33),
            bg_subtle: Color32::from_rgb(36, 44, 60),
            border_subtle: Color32::from_rgb(49, 59, 79),
            border_strong: Color32::from_rgb(77, 94, 126),
            accent: Color32::from_rgb(130, 165, 255),
            accent_solid: Color32::from_rgb(66, 108, 235),
            accent_soft: Color32::from_rgb(36, 54, 96),
            accent_text: Color32::from_rgb(255, 255, 255),
            text_primary: Color32::from_rgb(241, 245, 249),
            text_secondary: Color32::from_rgb(203, 213, 225),
            text_muted: Color32::from_rgb(156, 170, 191),
            status_ok_fg: Color32::from_rgb(74, 222, 128),
            status_ok_bg: Color32::from_rgb(20, 52, 36),
            status_err_fg: Color32::from_rgb(252, 165, 165),
            status_err_bg: Color32::from_rgb(68, 26, 30),
            status_warn_fg: Color32::from_rgb(253, 224, 71),
            status_warn_bg: Color32::from_rgb(66, 48, 16),
            highlight_bg: Color32::from_rgb(92, 67, 10),
            highlight_fg: Color32::from_rgb(254, 240, 138),
            active_highlight_bg: Color32::from_rgb(234, 88, 12),
            active_highlight_fg: Color32::from_rgb(255, 255, 255),
        }
    }

    pub fn light() -> Self {
        Self {
            bg_app: Color32::from_rgb(243, 246, 251),
            bg_panel: Color32::from_rgb(255, 255, 255),
            bg_card: Color32::from_rgb(255, 255, 255),
            bg_card_hover: Color32::from_rgb(241, 245, 252),
            bg_card_selected: Color32::from_rgb(228, 238, 255),
            bg_input: Color32::from_rgb(248, 250, 253),
            bg_subtle: Color32::from_rgb(235, 240, 248),
            border_subtle: Color32::from_rgb(212, 220, 233),
            border_strong: Color32::from_rgb(162, 176, 199),
            accent: Color32::from_rgb(29, 78, 216),
            accent_solid: Color32::from_rgb(29, 78, 216),
            accent_soft: Color32::from_rgb(224, 234, 255),
            accent_text: Color32::from_rgb(255, 255, 255),
            text_primary: Color32::from_rgb(15, 23, 42),
            text_secondary: Color32::from_rgb(51, 65, 85),
            text_muted: Color32::from_rgb(71, 85, 105),
            status_ok_fg: Color32::from_rgb(21, 128, 61),
            status_ok_bg: Color32::from_rgb(220, 252, 231),
            status_err_fg: Color32::from_rgb(185, 28, 28),
            status_err_bg: Color32::from_rgb(254, 226, 226),
            status_warn_fg: Color32::from_rgb(146, 64, 14),
            status_warn_bg: Color32::from_rgb(254, 243, 199),
            highlight_bg: Color32::from_rgb(254, 240, 138),
            highlight_fg: Color32::from_rgb(66, 32, 6),
            active_highlight_bg: Color32::from_rgb(217, 119, 6),
            active_highlight_fg: Color32::from_rgb(255, 255, 255),
        }
    }
}

/// Applies the selected accessible theme, typography scale, and comfortable spacing.
pub fn apply_theme(ctx: &egui::Context, mode: ThemeMode) {
    let p = Palette::for_mode(mode);
    let mut visuals = match mode {
        ThemeMode::Dark => egui::Visuals::dark(),
        ThemeMode::Light => egui::Visuals::light(),
    };

    visuals.panel_fill = p.bg_panel;
    visuals.window_fill = p.bg_panel;
    visuals.window_stroke = Stroke::new(1.0_f32, p.border_subtle);
    visuals.window_corner_radius = CornerRadius::same(12);
    visuals.faint_bg_color = p.bg_subtle;
    visuals.extreme_bg_color = p.bg_input;
    visuals.selection.bg_fill = p.accent_soft;
    visuals.selection.stroke = Stroke::new(1.5_f32, p.accent);
    visuals.override_text_color = Some(p.text_primary);
    visuals.hyperlink_color = p.accent;

    visuals.widgets.noninteractive.bg_fill = p.bg_panel;
    visuals.widgets.noninteractive.bg_stroke = Stroke::new(1.0_f32, p.border_subtle);
    visuals.widgets.noninteractive.fg_stroke = Stroke::new(1.0_f32, p.text_secondary);
    visuals.widgets.noninteractive.corner_radius = CornerRadius::same(8);

    visuals.widgets.inactive.bg_fill = p.bg_card;
    visuals.widgets.inactive.weak_bg_fill = p.bg_subtle;
    visuals.widgets.inactive.bg_stroke = Stroke::new(1.0_f32, p.border_subtle);
    visuals.widgets.inactive.fg_stroke = Stroke::new(1.0_f32, p.text_primary);
    visuals.widgets.inactive.corner_radius = CornerRadius::same(8);

    visuals.widgets.hovered.bg_fill = p.bg_card_hover;
    visuals.widgets.hovered.weak_bg_fill = p.bg_card_hover;
    visuals.widgets.hovered.bg_stroke = Stroke::new(1.0_f32, p.border_strong);
    visuals.widgets.hovered.fg_stroke = Stroke::new(1.0_f32, p.text_primary);
    visuals.widgets.hovered.corner_radius = CornerRadius::same(8);

    visuals.widgets.active.bg_fill = p.bg_card_selected;
    visuals.widgets.active.weak_bg_fill = p.bg_card_selected;
    visuals.widgets.active.bg_stroke = Stroke::new(1.5_f32, p.accent);
    visuals.widgets.active.fg_stroke = Stroke::new(1.0_f32, p.text_primary);
    visuals.widgets.active.corner_radius = CornerRadius::same(8);

    visuals.widgets.open.bg_fill = p.bg_card_selected;
    visuals.widgets.open.bg_stroke = Stroke::new(1.0_f32, p.accent);
    visuals.widgets.open.corner_radius = CornerRadius::same(8);

    ctx.set_visuals(visuals);

    let mut style = (*ctx.style()).clone();
    style.text_styles.insert(TextStyle::Small, FontId::proportional(12.5));
    style.text_styles.insert(TextStyle::Body, FontId::proportional(14.0));
    style.text_styles.insert(TextStyle::Button, FontId::proportional(13.5));
    style.text_styles.insert(TextStyle::Heading, FontId::proportional(18.0));
    style.text_styles.insert(TextStyle::Monospace, FontId::monospace(13.5));

    style.spacing.item_spacing = vec2(8.0, 8.0);
    style.spacing.button_padding = vec2(12.0, 7.0);
    style.spacing.window_margin = Margin::same(18);
    style.spacing.interact_size = vec2(36.0, 32.0);
    style.spacing.scroll.floating = true;
    style.spacing.scroll.bar_width = 7.0;
    style.spacing.tooltip_width = 320.0;

    ctx.set_style(style);
}

/// Draws a crisp magnifying glass icon without relying on system emoji fonts.
pub fn paint_search_icon(painter: &Painter, center: Pos2, radius: f32, color: Color32) {
    let stroke = Stroke::new(1.8_f32, color);
    let ring_center = pos2(center.x - radius * 0.16, center.y - radius * 0.16);
    let ring_radius = radius * 0.68;
    painter.circle_stroke(ring_center, ring_radius, stroke);
    let handle_start = pos2(
        ring_center.x + ring_radius * 0.72,
        ring_center.y + ring_radius * 0.72,
    );
    let handle_end = pos2(center.x + radius * 0.92, center.y + radius * 0.92);
    painter.line_segment([handle_start, handle_end], stroke);
}

/// Draws a crisp vector gear icon for the settings button.
pub fn paint_gear_icon(painter: &Painter, center: Pos2, radius: f32, color: Color32) {
    let stroke = Stroke::new(1.6_f32, color);
    painter.circle_stroke(center, radius * 0.52, stroke);
    painter.circle_stroke(center, radius * 0.2, stroke);
    for i in 0..8 {
        let angle = (i as f32 / 8.0) * TAU;
        let dir = vec2(angle.cos(), angle.sin());
        let p0 = center + dir * (radius * 0.56);
        let p1 = center + dir * (radius * 0.88);
        painter.line_segment([p0, p1], Stroke::new(2.0_f32, color));
    }
}

/// Draws a crisp vector folder icon.
pub fn paint_folder_icon(painter: &Painter, rect: Rect, color: Color32) {
    let stroke = Stroke::new(1.5_f32, color);
    let top = rect.top() + rect.height() * 0.16;
    let bottom = rect.bottom() - rect.height() * 0.14;
    let left = rect.left() + rect.width() * 0.08;
    let right = rect.right() - rect.width() * 0.08;
    let tab_mid = left + (right - left) * 0.42;
    let shoulder = top + (bottom - top) * 0.24;

    let points = vec![
        pos2(left, shoulder),
        pos2(left, top),
        pos2(tab_mid - 2.0, top),
        pos2(tab_mid + 2.0, shoulder),
        pos2(right, shoulder),
        pos2(right, bottom),
        pos2(left, bottom),
        pos2(left, shoulder),
    ];
    painter.add(egui::Shape::line(points, stroke));
}

/// Draws a crisp vector document icon.
pub fn paint_file_icon(painter: &Painter, rect: Rect, color: Color32) {
    let stroke = Stroke::new(1.4_f32, color);
    let left = rect.left() + rect.width() * 0.18;
    let right = rect.right() - rect.width() * 0.18;
    let top = rect.top() + rect.height() * 0.1;
    let bottom = rect.bottom() - rect.height() * 0.1;
    let fold = (right - left) * 0.34;

    let points = vec![
        pos2(left, top),
        pos2(right - fold, top),
        pos2(right, top + fold),
        pos2(right, bottom),
        pos2(left, bottom),
        pos2(left, top),
    ];
    painter.add(egui::Shape::line(points, stroke));
    painter.line_segment(
        [pos2(right - fold, top), pos2(right - fold, top + fold)],
        stroke,
    );
    painter.line_segment(
        [pos2(right - fold, top + fold), pos2(right, top + fold)],
        stroke,
    );
}

/// Draws a crisp vector sidebar toggle icon.
pub fn paint_sidebar_icon(painter: &Painter, rect: Rect, color: Color32) {
    let stroke = Stroke::new(1.5_f32, color);
    let inner = rect.shrink2(vec2(rect.width() * 0.12, rect.height() * 0.18));
    painter.rect_stroke(inner, CornerRadius::same(3), stroke, egui::StrokeKind::Inside);
    let split_x = inner.left() + inner.width() * 0.36;
    painter.line_segment(
        [pos2(split_x, inner.top()), pos2(split_x, inner.bottom())],
        stroke,
    );
}

/// Draws a crisp vector close/clear (`×`) icon.
pub fn paint_close_icon(painter: &Painter, center: Pos2, radius: f32, color: Color32) {
    let stroke = Stroke::new(1.6_f32, color);
    painter.line_segment(
        [
            pos2(center.x - radius, center.y - radius),
            pos2(center.x + radius, center.y + radius),
        ],
        stroke,
    );
    painter.line_segment(
        [
            pos2(center.x + radius, center.y - radius),
            pos2(center.x - radius, center.y + radius),
        ],
        stroke,
    );
}

/// Draws a crisp 5-point vector star icon for Favorites / Pinned files.
pub fn paint_star_icon(
    painter: &Painter,
    center: Pos2,
    radius: f32,
    filled: bool,
    color: Color32,
) {
    let mut pts = Vec::with_capacity(11);
    let inner = radius * 0.44;
    for i in 0..10 {
        let angle = (i as f32 / 10.0) * TAU - std::f32::consts::FRAC_PI_2;
        let r = if i % 2 == 0 { radius } else { inner };
        pts.push(pos2(center.x + angle.cos() * r, center.y + angle.sin() * r));
    }
    if filled {
        for i in 0..10 {
            let p1 = pts[i];
            let p2 = pts[(i + 1) % 10];
            painter.add(egui::Shape::convex_polygon(
                vec![center, p1, p2],
                color,
                Stroke::NONE,
            ));
        }
    }
    pts.push(pts[0]);
    painter.add(egui::Shape::line(pts, Stroke::new(1.4_f32, color)));
}
