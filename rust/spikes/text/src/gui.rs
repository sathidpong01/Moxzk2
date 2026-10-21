use super::*;
use eframe::egui;
use serde::Deserialize;
use std::{io::Write, path::PathBuf};

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
struct Document {
    text: String,
    family: String,
    width: f32,
    rotation: f32,
    rich: bool,
}

impl Default for Document {
    fn default() -> Self {
        Self {
            text: "กิ กี กุ กู้ น้ำ เกื้อ เดี๋ยว ภาษาไทย English 👩‍👩‍👧‍👦 😀\n日本語 한국어".into(),
            family: "MN Kha Ki".into(),
            width: 540.0,
            rotation: 0.0,
            rich: true,
        }
    }
}

impl Document {
    fn validate(&self) -> Result<()> {
        ensure!(
            self.width.is_finite() && (80.0..=600.0).contains(&self.width),
            "invalid text width"
        );
        ensure!(
            self.rotation.is_finite() && (-30.0..=30.0).contains(&self.rotation),
            "invalid rotation"
        );
        ensure!(
            self.text.len() <= 100_000 && !self.family.is_empty(),
            "invalid text or font family"
        );
        Ok(())
    }
}

struct Editor {
    document: Document,
    undo: Vec<Document>,
    redo: Vec<Document>,
    path: PathBuf,
    fonts: FontContext,
    context: LayoutContext<Brush>,
    scaler: ScaleContext,
    texture: Option<egui::TextureHandle>,
    dirty: bool,
    status: String,
    render_status: String,
}

impl Editor {
    fn new(path: &Path) -> Self {
        Self {
            document: Document::default(),
            undo: Vec::new(),
            redo: Vec::new(),
            path: path.into(),
            fonts: FontContext::new(),
            context: LayoutContext::new(),
            scaler: ScaleContext::new(),
            texture: None,
            dirty: true,
            status: String::new(),
            render_status: String::new(),
        }
    }

    fn record_change(&mut self, previous: Document) {
        if previous != self.document {
            self.undo.push(previous);
            self.redo.clear();
            self.dirty = true;
        }
    }

    fn undo(&mut self) {
        if let Some(previous) = self.undo.pop() {
            self.redo
                .push(std::mem::replace(&mut self.document, previous));
            self.dirty = true;
        }
    }

    fn redo(&mut self) {
        if let Some(next) = self.redo.pop() {
            self.undo.push(std::mem::replace(&mut self.document, next));
            self.dirty = true;
        }
    }

    fn save_copy(&self) -> Result<()> {
        self.document.validate()?;
        let data = serde_json::to_vec_pretty(&self.document)?;
        let mut file = fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&self.path)?;
        file.write_all(&data)?;
        file.sync_all()?;
        Ok(())
    }

    fn reopen(&mut self) -> Result<()> {
        let metadata = fs::metadata(&self.path)?;
        ensure!(metadata.len() <= 1_000_000, "snapshot too large");
        let document: Document = serde_json::from_slice(&fs::read(&self.path)?)?;
        document.validate()?;
        self.undo
            .push(std::mem::replace(&mut self.document, document));
        self.redo.clear();
        self.dirty = true;
        Ok(())
    }

    fn raster(&mut self) -> Result<(RgbaImage, Metrics)> {
        self.document.validate()?;
        ensure!(
            self.fonts
                .collection
                .family_by_name(&self.document.family)
                .is_some(),
            "requested font is not installed"
        );
        let shaped = layout(
            &self.document.text,
            &mut self.fonts,
            &mut self.context,
            self.document.width,
            self.document.rich,
            &self.document.family,
        );
        let mut metrics = Metrics {
            case: "interactive".into(),
            text: self.document.text.clone(),
            family: self.document.family.clone(),
            resolved_families: Vec::new(),
            width: shaped.width(),
            height: shaped.height(),
            lines: shaped.lines().count(),
            line_geometry: line_geometry(&self.document.text, &shaped),
            vertical_geometry: Vec::new(),
            glyphs: 0,
            missing_glyphs: 0,
            clipped_pixels: 0,
            painted_pixels: 0,
        };
        let mut image = RgbaImage::from_pixel(800, 400, Rgba([255, 255, 255, 255]));
        render(
            &shaped,
            &mut image,
            &mut self.scaler,
            (160.0, 100.0),
            self.document.rotation,
            &mut metrics,
        )?;
        Ok((image, metrics))
    }
}

impl eframe::App for Editor {
    fn ui(&mut self, ui: &mut egui::Ui, _frame: &mut eframe::Frame) {
        egui::CentralPanel::default().show(ui, |ui| {
            ui.heading("Moxzk native text experiment");
            ui.label("Type or use Windows IME in the input field. The canvas uses Parley + Swash.");
            ui.label("Synthetic snapshot only. Vertical text and real project styles still require parity work.");
            let before = self.document.clone();
            ui.add(egui::TextEdit::multiline(&mut self.document.text).desired_rows(3));
            ui.horizontal(|ui| {
                ui.label("Font"); ui.text_edit_singleline(&mut self.document.family);
                ui.checkbox(&mut self.document.rich, "English bold, red, underline");
            });
            ui.add(egui::Slider::new(&mut self.document.width, 80.0..=600.0).text("Text width"));
            ui.add(egui::Slider::new(&mut self.document.rotation, -30.0..=30.0).text("Rotation"));
            self.record_change(before);
            ui.horizontal(|ui| {
                if ui.add_enabled(!self.undo.is_empty(), egui::Button::new("Undo")).clicked() {
                    self.undo();
                }
                if ui.add_enabled(!self.redo.is_empty(), egui::Button::new("Redo")).clicked() {
                    self.redo();
                }
                if ui.button("Save new snapshot").clicked() {
                    self.status = match self.save_copy() { Ok(()) => "Saved new snapshot".into(), Err(error) => format!("Save failed: {error:#}") };
                }
                if ui.button("Reopen snapshot").clicked() {
                    self.status = match self.reopen() { Ok(()) => "Reopened snapshot".into(), Err(error) => format!("Reopen failed: {error:#}") };
                }
            });
            if self.dirty {
                match self.raster() {
                    Ok((image, metrics)) => {
                        self.render_status = format!("{} glyphs; missing {}; clipped {}; fonts {:?}", metrics.glyphs, metrics.missing_glyphs, metrics.clipped_pixels, metrics.resolved_families);
                        self.texture = Some(ui.ctx().load_texture("Parley canvas", egui::ColorImage::from_rgba_unmultiplied([800, 400], image.as_raw()), egui::TextureOptions::LINEAR));
                    }
                    Err(error) => { self.texture = None; self.render_status = format!("Render failed: {error:#}"); }
                }
                self.dirty = false;
            }
            ui.label(&self.status);
            ui.label(&self.render_status);
            if let Some(texture) = &self.texture { ui.image(texture); }
        });
    }
}

pub(super) fn launch(path: &Path) -> Result<()> {
    let editor = Editor::new(path);
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default().with_inner_size([900.0, 720.0]),
        persist_window: false,
        ..Default::default()
    };
    eframe::run_native(
        "Moxzk native text experiment",
        options,
        Box::new(move |_| Ok(Box::new(editor))),
    )
    .map_err(|error| anyhow::anyhow!("native shell failed: {error}"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn editor_undo_redo_and_save_reopen_preserve_document() -> Result<()> {
        let suffix = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)?
            .as_nanos();
        let path = env::temp_dir().join(format!("moxzk-text-{}-{suffix}.json", std::process::id()));
        let mut editor = Editor::new(&path);
        let original = editor.document.clone();
        editor.document.text = "น้ำ English 👩‍👩‍👧‍👦".into();
        editor.document.family = "Tahoma".into();
        editor.document.rotation = 25.0;
        editor.document.width = 300.0;
        editor.record_change(original.clone());
        let edited = editor.document.clone();
        editor.undo();
        assert_eq!(editor.document, original);
        editor.redo();
        assert_eq!(editor.document, edited);
        editor.save_copy()?;
        assert!(editor.save_copy().is_err(), "save-copy must not overwrite");
        editor.document.text = "changed after save".into();
        editor.record_change(edited.clone());
        editor.reopen()?;
        assert_eq!(editor.document, edited);
        editor.undo();
        assert_eq!(editor.document.text, "changed after save");
        let before_corrupt_reopen = editor.document.clone();
        fs::write(&path, b"not a JSON snapshot")?;
        assert!(editor.reopen().is_err());
        assert_eq!(editor.document, before_corrupt_reopen);
        fs::remove_file(path)?;
        Ok(())
    }

    #[test]
    fn a_new_edit_after_undo_discards_redo() {
        let mut editor = Editor::new(Path::new("unused-synthetic-snapshot.json"));
        let initial = editor.document.clone();
        editor.document.text = "first".into();
        editor.record_change(initial);
        editor.undo();
        let previous = editor.document.clone();
        editor.document.text = "second".into();
        editor.record_change(previous);
        editor.redo();
        assert_eq!(editor.document.text, "second");
        assert!(editor.redo.is_empty());
    }

    #[test]
    fn snapshot_reopens_unicode_styles_and_geometry() -> Result<()> {
        let document = Document::default();
        let decoded: Document = serde_json::from_slice(&serde_json::to_vec(&document)?)?;
        decoded.validate()?;
        assert_eq!(decoded, document);
        Ok(())
    }

    #[test]
    fn snapshot_rejects_unbounded_geometry() {
        let document = Document {
            width: f32::INFINITY,
            ..Default::default()
        };
        assert!(document.validate().is_err());
    }
}
