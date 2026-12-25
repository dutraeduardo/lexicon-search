#![forbid(unsafe_code)]

use eframe::egui;
use lexicon_desktop::app::LexiconDesktopApp;

fn main() -> eframe::Result<()> {
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_title("Lexicon Search")
            .with_inner_size([1240.0, 780.0])
            .with_min_inner_size([860.0, 560.0]),
        ..Default::default()
    };

    eframe::run_native(
        "Lexicon Search",
        options,
        Box::new(|cc| Ok(Box::new(LexiconDesktopApp::new(cc)))),
    )
}
