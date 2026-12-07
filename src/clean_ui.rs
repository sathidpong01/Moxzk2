use super::{Editor, ObjectChange, PageChange, SourceRegion, background, take_result, texture};
use crate::{
    clean::{self, Area, Draft},
    clean_patch::{CleanPatch, MAX_PATCHES_PER_PAGE},
    document::{self, PixelRect},
    project::{self, ProjectPage},
};
use eframe::egui::{self, Color32, Key, Pos2, Rect, Vec2};
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
    mpsc::Receiver,
};

pub(super) struct Session {
    page: ProjectPage,
    region: SourceRegion,
    mask: Option<MaskEditor>,
    job: Option<Job>,
    status: String,
}

struct Job {
    result: Receiver<Result<Option<CleanOutput>, String>>,
    cancel: Arc<AtomicBool>,
}

impl Job {
    fn start(
        ctx: &egui::Context,
        work: impl FnOnce(&AtomicBool) -> document::Result<Option<CleanOutput>> + Send + 'static,
    ) -> Self {
        let cancel = Arc::new(AtomicBool::new(false));
        let stop = Arc::clone(&cancel);
        Self {
            result: background(ctx, move || work(&stop)),
            cancel,
        }
    }

    fn stop(&self) {
        self.cancel.store(true, Ordering::Relaxed);
    }
}

impl Drop for Job {
    fn drop(&mut self) {
        self.stop();
    }
}

enum CleanOutput {
    Prepared(Area),
    Suggested(Vec<u8>),
    Generated(Draft),
}

struct MaskEditor {
    area: Arc<Area>,
    base: egui::TextureHandle,
    overlay: Option<egui::TextureHandle>,
    preview: Option<(CleanPatch, egui::TextureHandle)>,
    mask: Vec<u8>,
    brush: u32,
    erase: bool,
    before: bool,
    cursor: Pos2,
    previous: Option<Pos2>,
    has_mask: bool,
    focus: bool,
}

impl MaskEditor {
    fn new(ctx: &egui::Context, area: Area) -> Self {
        let base = texture(ctx, "clean-original", &area.pixels);
        let PixelRect { width, height, .. } = area.bounds;
        Self {
            area: Arc::new(area),
            base,
            overlay: None,
            preview: None,
            mask: vec![0; (width * height) as usize],
            brush: 24,
            erase: false,
            before: false,
            cursor: Pos2::new(width as f32 / 2.0, height as f32 / 2.0),
            previous: None,
            has_mask: false,
            focus: true,
        }
    }

    fn mask_changed(&mut self, ctx: &egui::Context) {
        self.preview = None;
        self.before = false;
        self.has_mask = self.mask.contains(&255);
        if !self.has_mask {
            self.overlay = None;
            return;
        }
        let bounds = self.area.bounds;
        let tint = Color32::from_rgba_unmultiplied(255, 60, 80, 110);
        let pixels = self
            .mask
            .iter()
            .map(|&mask| {
                if mask == 0 {
                    Color32::TRANSPARENT
                } else {
                    tint
                }
            })
            .collect();
        let image = egui::ColorImage::new([bounds.width as usize, bounds.height as usize], pixels);
        if let Some(overlay) = &mut self.overlay {
            overlay.set(image, egui::TextureOptions::LINEAR);
        } else {
            self.overlay =
                Some(ctx.load_texture("clean-mask", image, egui::TextureOptions::LINEAR));
        }
    }

    fn merge_suggestion(&mut self, suggested: Vec<u8>) -> bool {
        let mut changed = false;
        for (mask, proposal) in self.mask.iter_mut().zip(suggested) {
            if *mask == 0 && proposal == 255 {
                *mask = 255;
                changed = true;
            }
        }
        changed
    }

    fn clamp_cursor(&self, to: Pos2) -> Pos2 {
        Pos2::new(
            to.x.clamp(0.5, self.area.bounds.width as f32 - 0.5),
            to.y.clamp(0.5, self.area.bounds.height as f32 - 0.5),
        )
    }

    fn stamp(&mut self, point: Pos2, erase: bool) -> bool {
        let radius = self.brush as f32 / 2.0;
        let width = self.area.bounds.width as i32;
        let height = self.area.bounds.height as i32;
        let mut changed = false;
        let fill = if erase { 0 } else { 255 };
        for y in ((point.y - radius).floor() as i32).max(0)
            ..((point.y + radius).ceil() as i32).min(height)
        {
            for x in ((point.x - radius).floor() as i32).max(0)
                ..((point.x + radius).ceil() as i32).min(width)
            {
                if Pos2::new(x as f32 + 0.5, y as f32 + 0.5).distance_sq(point) <= radius * radius {
                    let byte = &mut self.mask[(y * width + x) as usize];
                    changed |= *byte != fill;
                    *byte = fill;
                }
            }
        }
        changed
    }

    fn stroke(&mut self, cursor: Pos2, erase: bool) -> bool {
        let from = self.previous.replace(cursor).unwrap_or(cursor);
        let distance = from.distance(cursor);
        let steps = (distance / (self.brush as f32 / 4.0).max(1.0))
            .ceil()
            .max(1.0) as u32;
        let mut changed = false;
        for step in 1..=steps {
            changed |= self.stamp(from.lerp(cursor, step as f32 / steps as f32), erase);
        }
        changed
    }

    fn interact(
        &mut self,
        ui: &mut egui::Ui,
        rect: Rect,
        scale: f32,
        response: &egui::Response,
    ) -> bool {
        use egui::PointerButton::{Primary, Secondary};
        let pointer = response
            .interact_pointer_pos()
            .or_else(|| response.hover_pos());
        if let Some(pointer) = pointer {
            self.cursor = self.clamp_cursor(((pointer - rect.min) / scale).to_pos2());
        }
        if response.is_pointer_button_down_on()
            || response.clicked()
            || response.secondary_clicked()
        {
            response.request_focus();
            let erase = self.erase
                || response.secondary_clicked()
                || ui.input(|input| input.pointer.button_down(Secondary));
            return self.stroke(self.cursor, erase);
        }
        if !response.dragged_by(Primary) && !response.dragged_by(Secondary) {
            self.previous = None;
        }
        if response.has_focus() {
            let (offset, stamp, delete) = ui.input_mut(|input| {
                let step = if input.modifiers.shift { 10.0 } else { 1.0 };
                let modifiers = if input.modifiers.shift {
                    egui::Modifiers::SHIFT
                } else {
                    egui::Modifiers::NONE
                };
                let mut offset = Vec2::ZERO;
                for (key, delta) in [
                    (Key::ArrowLeft, -Vec2::X),
                    (Key::ArrowRight, Vec2::X),
                    (Key::ArrowUp, -Vec2::Y),
                    (Key::ArrowDown, Vec2::Y),
                ] {
                    if input.consume_key(modifiers, key) {
                        offset += delta * step;
                    }
                }
                (
                    offset,
                    input.consume_key(egui::Modifiers::NONE, Key::Space),
                    input.consume_key(egui::Modifiers::NONE, Key::Delete),
                )
            });
            self.cursor = self.clamp_cursor(self.cursor + offset);
            if stamp || delete {
                return self.stamp(self.cursor, self.erase || delete);
            }
        }
        false
    }

    fn canvas(&mut self, ui: &mut egui::Ui, max_size: Vec2) -> bool {
        let bounds = self.area.bounds;
        let dimensions = egui::vec2(bounds.width as f32, bounds.height as f32);
        let scale = (max_size.x / dimensions.x)
            .min(max_size.y / dimensions.y)
            .min(2.0);
        let (rect, response) =
            ui.allocate_exact_size(dimensions * scale, egui::Sense::click_and_drag());
        let response = response.accessible_name(
            "มาสก์ลบข้อความ · ลากเพื่อระบาย · คลิกขวาเพื่อลบ · ลูกศรเลื่อนแปรง · Space ระบาย · Delete ลบ",
        );
        if std::mem::take(&mut self.focus) {
            response.request_focus();
        }
        let changed = self.interact(ui, rect, scale, &response);
        if changed {
            self.mask_changed(ui.ctx());
        }
        let painter = ui.painter_at(rect);
        let after = self
            .preview
            .as_ref()
            .filter(|_| !self.before)
            .map(|(_, image)| image);
        painter.image(
            after.unwrap_or(&self.base).id(),
            rect,
            super::UV,
            Color32::WHITE,
        );
        if self.preview.is_none()
            && let Some(overlay) = &self.overlay
        {
            painter.image(overlay.id(), rect, super::UV, Color32::WHITE);
        }
        if response.hovered() || response.has_focus() {
            painter.circle_stroke(
                rect.min + self.cursor.to_vec2() * scale,
                self.brush as f32 * scale / 2.0,
                egui::Stroke::new(1.5, super::BLUE),
            );
        }
        changed
    }
}

impl Editor {
    pub(super) fn begin_clean(&mut self, ctx: &egui::Context, index: usize) {
        if self.file_operation_running()
            || self.batch_running()
            || self.ocr.is_some()
            || self.detection.is_some()
        {
            return;
        }
        self.finish_drag();
        self.end_edit();
        let Some(page) = self
            .current_page()
            .and_then(|id| self.pages.iter().find(|p| p.id == id))
        else {
            return;
        };
        if page.clean_patches.len() >= MAX_PATCHES_PER_PAGE {
            self.message("หน้านี้มีชั้นแก้ภาพครบ 128 ชั้นแล้ว", true);
            return;
        }
        let page = page.clone();
        let region = self.regions[index].clone();
        let work_page = page.clone();
        let work_region = region.clone();
        let saved = self.artwork_source().cloned();
        let job = Job::start(ctx, move |cancel| {
            Ok(
                clean::prepare(&work_page, saved.as_ref(), &work_region, cancel)?
                    .map(CleanOutput::Prepared),
            )
        });
        self.clean = Some(Session {
            page,
            region,
            mask: None,
            job: Some(job),
            status: "กำลังเปิดพื้นที่ลบข้อความ…".into(),
        });
    }

    fn clean_target_current(&self, session: &Session) -> bool {
        let id = session.page.id;
        self.current_page() == Some(id)
            && self
                .pages
                .iter()
                .find(|page| page.id == id)
                .is_some_and(|page| page.same_clean_base(&session.page))
            && self.regions.iter().any(|region| {
                region.id == session.region.id
                    && region.bounds() == session.region.bounds()
                    && region.detection == session.region.detection
            })
    }

    pub(super) fn close_clean(&mut self) {
        if let Some(session) = &mut self.clean
            && let Some(job) = &session.job
        {
            job.stop();
            session.status = "กำลังหยุดลบข้อความ…".into();
        } else {
            self.clean = None;
        }
    }

    pub(super) fn poll_clean(&mut self, ctx: &egui::Context) {
        let Some(mut session) = self.clean.take() else {
            return;
        };
        if !self.clean_target_current(&session) {
            self.message("ภาพหรือกรอบเปลี่ยนไปแล้ว · เปิดเครื่องมือลบข้อความใหม่", true);
            return;
        }
        if let Some(job) = &session.job
            && let Some(result) = take_result(&job.result)
        {
            let cancelled = job.cancel.load(Ordering::Relaxed);
            session.job = None;
            if cancelled || matches!(result, Ok(None)) {
                if session.mask.is_none() {
                    self.message("หยุดเตรียมพื้นที่ลบข้อความแล้ว", false);
                    return;
                }
                session.status = "หยุดแล้ว · มาสก์ยังอยู่".into();
            } else {
                match result {
                    Ok(Some(CleanOutput::Prepared(area))) => {
                        session.mask = Some(MaskEditor::new(ctx, area));
                        session.status = "เตรียมมาสก์ข้อความหรือระบายเอง แล้วสร้างตัวอย่าง".into();
                    }
                    Ok(Some(CleanOutput::Suggested(mask))) => {
                        let editor = session.mask.as_mut().unwrap();
                        if editor.merge_suggestion(mask) {
                            editor.mask_changed(ctx);
                            session.status = "เพิ่มมาสก์ที่แนะนำแล้ว · ตรวจขอบและปรับได้".into();
                        } else {
                            session.status = "ไม่มีพื้นที่มาสก์ให้เพิ่ม · ระบายเองได้".into();
                        }
                    }
                    Ok(Some(CleanOutput::Generated(draft))) => {
                        let editor = session.mask.as_mut().unwrap();
                        editor.preview =
                            Some((draft.patch, texture(ctx, "clean-preview", &draft.preview)));
                        editor.before = false;
                        session.status = "ตัวอย่างพร้อมแล้ว · ตรวจขอบภาพก่อนใช้ผล".into();
                    }
                    Err(error) => {
                        if session.mask.is_none() {
                            self.message(format!("เปิดเครื่องมือลบข้อความไม่สำเร็จ · {error}"), true);
                            return;
                        }
                        session.status = error;
                    }
                    Ok(None) => unreachable!(),
                }
            }
        }
        self.clean = Some(session);
    }

    fn apply_clean(&mut self, session: &Session, patch: CleanPatch) -> document::Result<()> {
        if session.job.is_some() || !self.clean_target_current(session) {
            return Err("ภาพหรือกรอบเปลี่ยนไปแล้ว · เปิดเครื่องมือลบข้อความใหม่".into());
        }
        let page = self
            .pages
            .iter()
            .find(|page| page.id == session.page.id)
            .unwrap();
        let (width, height) = page.dimensions();
        let index = page.clean_patches.len();
        if index >= MAX_PATCHES_PER_PAGE || !patch.valid(width, height) {
            return Err("จำนวนชั้นแก้ภาพเต็มแล้วหรือขนาดผลลบข้อความไม่ตรงกับหน้า".into());
        }
        project::check_clean_budget(&self.pages, Some((page.id, patch.png_bytes)))?;
        self.commit_change(
            PageChange::Clean(ObjectChange::Insert(vec![(index, patch)])),
            self.selection(),
        );
        self.message("ใช้ผลลบข้อความแล้ว · เลิกทำได้", false);
        Ok(())
    }

    pub(super) fn clean_dialog(&mut self, ctx: &egui::Context) {
        let Some(mut session) = self.clean.take() else {
            return;
        };
        let mut apply = None;
        let mut close = false;
        let mut suggest = false;
        let mut generate = false;
        let modal = egui::Modal::new(egui::Id::unique("clean-review")).show(ctx, |ui| {
            ui.heading("ลบข้อความบนภาพ");
            ui.label(&session.page.name);
            if let Some(editor) = &mut session.mask {
                let mut cleared = false;
                ui.horizontal(|ui| {
                    ui.add(egui::Slider::new(&mut editor.brush, 1..=150).text("ขนาดแปรง"));
                    ui.checkbox(&mut editor.erase, "ยางลบ");
                    if ui
                        .add_enabled(editor.has_mask, egui::Button::new("ล้างมาสก์"))
                        .clicked()
                    {
                        editor.mask.fill(0);
                        editor.mask_changed(ctx);
                        cleared = true;
                    }
                });
                let screen = ctx.content_rect();
                let max_size = egui::vec2(
                    (screen.width() - 40.0).clamp(100.0, 850.0),
                    (screen.height() * 0.62).max(100.0),
                );
                if editor.canvas(ui, max_size) || cleared {
                    session.status = "มาสก์เปลี่ยนแล้ว · สร้างตัวอย่างใหม่ก่อนใช้ผล".into();
                    if let Some(job) = &session.job {
                        job.stop();
                    }
                }
                ui.horizontal(|ui| {
                    suggest = ui
                        .add_enabled(session.job.is_none(), egui::Button::new("เตรียมมาสก์ข้อความ"))
                        .clicked();
                    generate = ui
                        .add_enabled(
                            session.job.is_none() && editor.has_mask,
                            egui::Button::new("สร้างตัวอย่าง"),
                        )
                        .clicked();
                });
                ui.horizontal(|ui| {
                    ui.add_enabled(
                        editor.preview.is_some(),
                        egui::Checkbox::new(&mut editor.before, "เทียบก่อนลบ"),
                    );
                    if ui
                        .add_enabled(
                            session.job.is_none() && editor.preview.is_some(),
                            egui::Button::new("ใช้ผลลบข้อความ"),
                        )
                        .clicked()
                    {
                        apply = editor.preview.as_ref().map(|(patch, _)| patch.clone());
                    }
                });
            }
            if session.job.is_some() {
                ui.spinner();
            }
            ui.label(&session.status);
            if let Some(job) = &session.job {
                if ui
                    .add_enabled(
                        !job.cancel.load(Ordering::Relaxed),
                        egui::Button::new("หยุด"),
                    )
                    .clicked()
                {
                    job.stop();
                    session.status = "กำลังหยุดลบข้อความ…".into();
                }
            } else {
                close = ui.button("ยกเลิก").clicked();
            }
        });
        if suggest {
            session.request_suggestion(ctx);
        } else if generate {
            session.request_preview(ctx);
        }
        if let Some(patch) = apply {
            match self.apply_clean(&session, patch) {
                Ok(()) => {
                    ctx.request_repaint();
                    return;
                }
                Err(error) => session.status = error.to_string(),
            }
        }
        if !close && !(session.job.is_none() && modal.should_close()) {
            self.clean = Some(session);
        }
    }

    pub(super) fn refresh_clean_canvas(&mut self, ctx: &egui::Context) {
        let saved = self.artwork_source().cloned();
        let Some(view) = &mut self.page else { return };
        let page = self.pages.iter().find(|page| page.id == view.id).unwrap();
        if view.requested_clean_patches != page.clean_patches {
            view.requested_clean_patches.clone_from(&page.clean_patches);
            let snapshot = page.clone();
            let original = Arc::clone(&view.artwork);
            view.refreshing_canvas = Some(background(ctx, move || {
                project::render_canvas(&snapshot, &original, saved.as_ref())
            }));
        }
        if let Some(result) = view.refreshing_canvas.as_ref().and_then(take_result) {
            view.refreshing_canvas = None;
            match result {
                Ok(pixels) => view.canvas = texture(ctx, "page-artwork", &pixels),
                Err(error) => self.message(format!("แสดงชั้นแก้ภาพไม่สำเร็จ · {error}"), true),
            }
        }
    }
}

impl Session {
    fn request_suggestion(&mut self, ctx: &egui::Context) {
        let Some(editor) = &self.mask else { return };
        if self.job.is_some() {
            return;
        }
        let area = Arc::clone(&editor.area);
        let page = self.page.clone();
        let region = self.region.clone();
        self.job = Some(Job::start(ctx, move |cancel| {
            Ok(clean::suggest(&page, &region, &area, cancel)?.map(CleanOutput::Suggested))
        }));
        self.status = "กำลังเตรียมมาสก์ข้อความในเครื่อง…".into();
    }

    fn request_preview(&mut self, ctx: &egui::Context) {
        let Some(editor) = &mut self.mask else { return };
        if self.job.is_some() || !editor.has_mask {
            return;
        }
        editor.preview = None;
        let area = Arc::clone(&editor.area);
        let mask = editor.mask.clone();
        let page = self.page.clone();
        let region = self.region.clone();
        self.job = Some(Job::start(ctx, move |cancel| {
            Ok(clean::generate(&page, &region, &area, &mask, cancel)?.map(CleanOutput::Generated))
        }));
        self.status = "กำลังสร้างตัวอย่างในเครื่อง · ครั้งแรกอาจดาวน์โหลด LaMa".into();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{Opened, export, ocr::Reader, recovery};
    use image::{ImageFormat, Rgba, RgbaImage};
    use std::{
        io::{Cursor, Read},
        path::PathBuf,
        time::{Duration, Instant},
    };

    fn staged_fill(bounds: PixelRect, color: Rgba<u8>) -> document::Result<CleanPatch> {
        let image = RgbaImage::from_pixel(bounds.width, bounds.height, color);
        let mut png = Cursor::new(Vec::new());
        image.write_to(&mut png, ImageFormat::Png)?;
        let mask = vec![color[3]; (bounds.width * bounds.height) as usize];
        CleanPatch::stage(bounds, png.get_ref(), &mask)
    }

    fn wait_for_review(ctx: &egui::Context, editor: &mut Editor) {
        let deadline = Instant::now() + Duration::from_secs(60);
        while editor
            .clean
            .as_ref()
            .is_some_and(|session| session.job.is_some())
        {
            editor.poll_clean(ctx);
            assert!(Instant::now() < deadline, "Clean worker timed out");
            std::thread::sleep(Duration::from_millis(20));
        }
        assert!(
            editor
                .clean
                .as_ref()
                .is_some_and(|session| session.mask.is_some()),
            "{}",
            editor.status
        );
    }

    #[test]
    fn mask_edits_preserve_manual_paint_and_discard_the_previous_preview() -> document::Result<()> {
        let ctx = egui::Context::default();
        let bounds = PixelRect {
            x: 12,
            y: 12,
            width: 40,
            height: 40,
        };
        let mut editor = MaskEditor::new(
            &ctx,
            Area {
                bounds,
                png: Vec::new(),
                pixels: RgbaImage::new(bounds.width, bounds.height),
            },
        );
        editor.brush = 2;
        assert!(editor.stamp(Pos2::new(2.5, 2.5), false));
        let painted = (bounds.width * 2 + 2) as usize;
        assert_eq!(editor.mask[painted], 255);
        let mut proposal = vec![0; editor.mask.len()];
        proposal[0] = 255;
        assert!(editor.merge_suggestion(proposal.clone()));
        assert!(!editor.merge_suggestion(proposal));
        assert_eq!(editor.mask[painted], 255);
        editor.preview = Some((
            staged_fill(bounds, Rgba([255, 0, 0, 255]))?,
            editor.base.clone(),
        ));
        assert!(editor.stamp(Pos2::new(2.5, 2.5), true));
        editor.mask_changed(&ctx);
        assert_eq!(editor.mask[painted], 0);
        assert_eq!(editor.mask[0], 255);
        assert!(editor.preview.is_none());
        let mut output = ctx.run_ui(egui::RawInput::default(), |ui| {
            editor.canvas(ui, egui::vec2(100.0, 100.0));
        });
        assert!(!output.shapes.is_empty());
        output.textures_delta.clear();
        Ok(())
    }

    #[test]
    #[ignore = "requires MOXZK_RUST_DETECT_WORKER, MOXZK_TEST_OCR_IMAGE and the installed LaMa model"]
    fn installed_clean_reopens_exports_recovers_and_redoes_the_reviewed_patch()
    -> document::Result<()> {
        let directory = tempfile::tempdir()?;
        let input =
            PathBuf::from(std::env::var_os("MOXZK_TEST_OCR_IMAGE").ok_or("missing Clean fixture")?);
        let input_bytes = std::fs::read(&input)?;
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let mut page = ProjectPage::import(&input)?;
        let id = page.id;
        let initial = staged_fill(
            PixelRect {
                x: 1,
                y: 1,
                width: 8,
                height: 8,
            },
            Rgba([255, 7, 23, 255]),
        )?;
        page.clean_patches.push(initial.clone());
        let path = directory.path().join("clean.mzk");
        project::save_new(&path, &[page], Reader::Local, None)?;
        let (pages, saved) = project::open(&path)?;
        let first = project::load_page(&pages[0], Some(&saved))?;
        assert_eq!(*first.canvas.get_pixel(2, 2), Rgba([255, 7, 23, 255]));
        editor.accept_opened(
            &ctx,
            Opened::Project {
                pages,
                saved,
                first: Some(first),
                recovery_slot: None,
            },
        );
        editor.add_region([20, 40, 550, 100]);
        editor.regions[0].source = "ข้อความต้นฉบับที่รับไว้".into();
        editor.add_linked_lettering();
        editor.lettering[0].text = String::new();
        editor.remember_edits();
        let clean_undo_before = editor.undo.len();

        editor.begin_clean(&ctx, 0);
        wait_for_review(&ctx, &mut editor);
        let session = editor.clean.as_mut().unwrap();
        let mask_editor = session.mask.as_mut().unwrap();
        assert_eq!(
            *mask_editor.area.pixels.get_pixel(2, 2),
            Rgba([255, 7, 23, 255])
        );
        assert!(mask_editor.stamp(Pos2::new(590.5, 200.5), false));
        mask_editor.mask_changed(&ctx);
        let hand_painted = (mask_editor.area.bounds.width * 200 + 590) as usize;
        session.request_suggestion(&ctx);
        wait_for_review(&ctx, &mut editor);
        let session = editor.clean.as_mut().unwrap();
        assert!(
            session
                .mask
                .as_ref()
                .unwrap()
                .mask
                .iter()
                .filter(|&&byte| byte == 255)
                .count()
                > 1_000
        );
        assert_eq!(session.mask.as_ref().unwrap().mask[hand_painted], 255);
        session.request_preview(&ctx);
        wait_for_review(&ctx, &mut editor);
        assert_eq!(
            editor.pages[0].clean_patches.as_slice(),
            std::slice::from_ref(&initial)
        );
        let mut output = ctx.run_ui(
            egui::RawInput {
                screen_rect: Some(Rect::from_min_size(Pos2::ZERO, egui::vec2(1000., 670.))),
                ..Default::default()
            },
            |ui| editor.clean_dialog(ui.ctx()),
        );
        assert!(!output.shapes.is_empty());
        output.textures_delta.clear();

        let session = editor.clean.take().unwrap();
        let patch = session
            .mask
            .as_ref()
            .unwrap()
            .preview
            .as_ref()
            .unwrap()
            .0
            .clone();
        editor.regions[0].x += 1;
        assert!(editor.apply_clean(&session, patch.clone()).is_err());
        editor.regions[0].x -= 1;
        editor.apply_clean(&session, patch.clone())?;
        assert_eq!(editor.undo.len(), clean_undo_before + 1);
        assert_eq!(
            editor.pages[0].clean_patches,
            [initial.clone(), patch.clone()]
        );
        assert_eq!(editor.regions[0].source, "ข้อความต้นฉบับที่รับไว้");
        assert_eq!(editor.lettering[0].text, "");
        assert_eq!(editor.current_page(), Some(id));

        let start_texture = editor.page.as_ref().unwrap().canvas.id();
        editor.refresh_clean_canvas(&ctx);
        let deadline = Instant::now() + Duration::from_secs(10);
        while editor.page.as_ref().unwrap().refreshing_canvas.is_some() {
            editor.refresh_clean_canvas(&ctx);
            assert!(Instant::now() < deadline);
            std::thread::sleep(Duration::from_millis(10));
        }
        assert_ne!(editor.page.as_ref().unwrap().canvas.id(), start_texture);
        editor.remember_edits();
        let saved = project::save(editor.project.take().unwrap(), &editor.pages, Reader::Local)?;
        editor.project = Some(saved);
        let (reopened, backing) = project::open(&path)?;
        assert_eq!(reopened[0].clean_patches, [initial.clone(), patch.clone()]);
        assert_eq!(
            project::original_bytes(&reopened[0], Some(&backing))?,
            input_bytes
        );

        editor.undo();
        assert_eq!(
            editor.pages[0].clean_patches.as_slice(),
            std::slice::from_ref(&initial)
        );
        let saved_after_undo =
            project::save(editor.project.take().unwrap(), &editor.pages, Reader::Local)?;
        assert_eq!(
            project::open(&path)?.0[0].clean_patches.as_slice(),
            std::slice::from_ref(&initial)
        );
        editor.redo();
        let saved_again = project::save(saved_after_undo, &editor.pages, Reader::Local)?;
        assert_eq!(editor.pages[0].clean_patches, [initial, patch]);
        let composite = project::load_composited_artwork(&editor.pages[0], Some(&saved_again))?;
        let original = project::load_artwork(&editor.pages[0], Some(&saved_again))?;
        assert_eq!(*composite.pixels.get_pixel(2, 2), Rgba([255, 7, 23, 255]));
        assert_ne!(composite.pixels, original.pixels);

        assert!((40..140).any(|y| {
            (20..570).any(|x| composite.pixels.get_pixel(x, y) != original.pixels.get_pixel(x, y))
        }));

        editor.project = Some(saved_again.clone());
        editor.read_source(&ctx, 0);
        let deadline = Instant::now() + Duration::from_secs(30);
        while editor
            .ocr
            .as_ref()
            .is_some_and(|reading| matches!(reading.stage, crate::OcrStage::Running { .. }))
        {
            editor.poll_ocr(&ctx);
            assert!(Instant::now() < deadline, "OCR after Clean timed out");
            std::thread::sleep(Duration::from_millis(20));
        }
        assert!(matches!(editor.ocr.take().map(|reading| reading.stage),
            Some(crate::OcrStage::Review { text, .. }) if text == "ARE YOU AWAKE?"));

        let output_png = directory.path().join("page.png");
        let output_zip = directory.path().join("pages.zip");
        let cancel = AtomicBool::new(false);
        let mut renderer = document::TextRenderer::new();
        export::export_png(
            &composite,
            &editor.lettering,
            &mut renderer,
            &output_png,
            &cancel,
        )?;
        export::export_zip(
            &editor.pages,
            Some(&saved_again),
            &mut renderer,
            &output_zip,
            &cancel,
            |_, _| {},
        )?;
        let mut zip = zip::ZipArchive::new(std::fs::File::open(output_zip)?)?;
        let mut bytes = Vec::new();
        zip.by_index(0)?.read_to_end(&mut bytes)?;
        assert_eq!(std::fs::read(output_png)?, bytes);

        let slot = recovery::Slot::create(&directory.path().join("recovery"), "clean")?;
        slot.checkpoint(&editor.pages, Reader::Local, Some(&saved_again), None)?;
        let (restored, recovery_source) = project::open(&slot.path())?;
        assert_eq!(restored[0].clean_patches, editor.pages[0].clean_patches);
        assert_eq!(
            project::load_page(&restored[0], Some(&recovery_source))?.canvas,
            composite.preview(2_048)
        );
        Ok(())
    }
}
