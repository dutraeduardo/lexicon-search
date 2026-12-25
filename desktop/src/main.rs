#![forbid(unsafe_code)]

use eframe::egui;
use lexicon_desktop::app::LexiconDesktopApp;

fn main() -> eframe::Result<()> {
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_title("Lexicon")
            .with_inner_size([1320.0, 820.0])
            .with_min_inner_size([900.0, 600.0]),
        ..Default::default()
    };

    eframe::run_native(
        "Lexicon",
        options,
        Box::new(|cc| Ok(Box::new(LexiconDesktopApp::new(cc)))),
    )
}
