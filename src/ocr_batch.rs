use super::{
    Editor, SourceRegion,
    batch::{Active, choose_pages},
    document, launch_ocr, ocr, same_ocr_target, take_result, texture,
};
use eframe::egui;
use std::{
    collections::{HashMap, HashSet},
    sync::atomic::Ordering,
};
use uuid::Uuid;

const MAX_BATCH: usize = 256;

#[derive(Default)]
pub(super) struct OcrBatch {
    chosen: Option<HashSet<Uuid>>,
    items: Vec<Item>,
    reader: ocr::Reader,
    advancing: bool,
    active: Option<Active<Option<ocr::Outcome>>>,
    report_open: bool,
    report_pending: bool,
    review: usize,
    preview: Option<(usize, egui::TextureHandle)>,
}

struct Item {
    page: Uuid,
    region: SourceRegion,
    label: String,
    state: State,
}

enum State {
    Waiting,
    Review(ocr::Draft),
    Applied(ocr::Draft),
    Failed(String),
    Stale(Option<ocr::Draft>),
}

impl Item {
    fn status(&self, active: bool) -> &'static str {
        if active && !matches!(self.state, State::Stale(_)) {
            return "กำลังอ่าน";
        }
        match self.state {
            State::Waiting => "ยังไม่ทำ",
            State::Review(_) => "รอตรวจ",
            State::Applied(_) => "ใช้ต้นฉบับแล้ว",
            State::Failed(_) => "ไม่สำเร็จ",
            State::Stale(_) => "ข้าม · ข้อมูลเปลี่ยน",
        }
    }

    fn acceptable(&self) -> bool {
        matches!(&self.state, State::Review(draft)
            if !draft.text.trim().is_empty() && document::valid_source_text(draft.text.trim()))
    }
}

impl OcrBatch {
    pub(super) fn running(&self) -> bool {
        self.advancing || self.active.is_some()
    }

    pub(super) fn modal_open(&self) -> bool {
        self.chosen.is_some() || self.report_open
    }

    pub(super) fn has_report(&self) -> bool {
        !self.items.is_empty()
    }

    pub(super) fn open_report(&mut self) {
        self.report_open = self.has_report();
    }

    pub(super) fn choose(&mut self, current: Option<Uuid>) {
        self.chosen = Some(current.into_iter().collect());
    }

    pub(super) fn can_stop(&self) -> bool {
        self.advancing
    }

    pub(super) fn stop(&mut self) {
        self.advancing = false;
        if let Some(active) = &self.active {
            active.cancel.store(true, Ordering::Relaxed);
        }
    }

    fn retry(&mut self) {
        for item in &mut self.items {
            if matches!(item.state, State::Failed(_)) {
                item.state = State::Waiting;
            }
        }
        self.advancing = true;
        self.report_pending = true;
        self.report_open = false;
    }
}

impl Editor {
    fn ocr_batch_slot_free(&self) -> bool {
        !self.translation_batch.running()
            && !self.file_operation_running()
            && !self.batch_detect.running()
            && !self.clean_batch.running()
            && self.detection.is_none()
            && self.ocr.is_none()
            && self.drag.is_none()
    }

    fn start_ocr_batch(&mut self, chosen: &HashSet<Uuid>) {
        if chosen.is_empty() || !self.ocr_batch_slot_free() || self.ocr_batch.running() {
            return;
        }
        self.end_edit();
        self.remember_edits();
        let items: Vec<_> = self
            .pages
            .iter()
            .enumerate()
            .filter(|(_, page)| chosen.contains(&page.id))
            .flat_map(|(page_index, page)| {
                page.regions
                    .iter()
                    .enumerate()
                    .filter(|(_, region)| region.source.trim().is_empty())
                    .map(move |(region_index, region)| Item {
                        page: page.id,
                        region: region.clone(),
                        label: format!(
                            "หน้า {} ตอนเริ่มคิว · {} · ต้นฉบับ {}",
                            page_index + 1,
                            page.name,
                            region_index + 1
                        ),
                        state: State::Waiting,
                    })
            })
            .take(MAX_BATCH)
            .collect();
        if items.is_empty() {
            self.message("ไม่มีกรอบต้นฉบับว่างในหน้าที่เลือก", false);
            return;
        }
        self.ocr_batch = OcrBatch {
            items,
            reader: self.reader,
            advancing: true,
            report_pending: true,
            ..OcrBatch::default()
        };
        self.message(format!("เริ่มคิวอ่านต้นฉบับ · {}", self.reader.label()), false);
    }

    pub(super) fn invalidate_ocr_batch(&mut self) {
        if !self.ocr_batch.has_report() {
            return;
        }
        let current = self.current_page();
        let pages: HashMap<_, _> = self
            .pages
            .iter()
            .map(|page| {
                (
                    page.id,
                    if current == Some(page.id) {
                        &self.regions
                    } else {
                        &page.regions
                    },
                )
            })
            .collect();
        for item in &mut self.ocr_batch.items {
            if matches!(item.state, State::Applied(_) | State::Stale(_)) {
                continue;
            }
            if pages.get(&item.page).is_none_or(|regions| {
                !regions
                    .iter()
                    .any(|region| same_ocr_target(region, &item.region))
            }) {
                let earlier = std::mem::replace(&mut item.state, State::Stale(None));
                if let State::Review(draft) = earlier {
                    item.state = State::Stale(Some(draft));
                }
            }
        }
        if let Some(active) = &self.ocr_batch.active
            && matches!(self.ocr_batch.items[active.index].state, State::Stale(_))
        {
            active.cancel.store(true, Ordering::Relaxed);
        }
    }

    pub(super) fn poll_ocr_batch(&mut self, ctx: &egui::Context) {
        self.invalidate_ocr_batch();
        let available = self.ocr_batch_slot_free();
        let can_show = available
            && self.recovery.entries.is_none()
            && !self.batch_detect.modal_open()
            && self.ocr_batch.chosen.is_none();
        if let Some(active) = &self.ocr_batch.active {
            let Some(result) = take_result(&active.result) else {
                return;
            };
            let item = &mut self.ocr_batch.items[active.index];
            if !matches!(item.state, State::Stale(_)) && !active.cancel.load(Ordering::Relaxed) {
                item.state = match result {
                    Ok(Some(ocr::Outcome::Draft(draft))) => State::Review(draft),
                    Ok(Some(ocr::Outcome::OneOcrSetupRequired(error))) => {
                        self.ocr_batch.advancing = false;
                        State::Failed(error)
                    }
                    Ok(None) => State::Failed("ตัวอ่านไม่ส่งผลกลับ".into()),
                    Err(error) => State::Failed(error),
                };
            }
            self.ocr_batch.active = None;
        }
        if self.ocr_batch.advancing {
            if let Some(index) = self
                .ocr_batch
                .items
                .iter()
                .position(|item| matches!(item.state, State::Waiting))
            {
                if available {
                    let item = &self.ocr_batch.items[index];
                    let page = self
                        .pages
                        .iter()
                        .find(|page| page.id == item.page)
                        .expect("missing pages are stale")
                        .clone();
                    let saved = self.artwork_source().cloned();
                    let (result, cancel) =
                        launch_ocr(ctx, page, saved, item.region.clone(), self.ocr_batch.reader);
                    self.ocr_batch.active = Some(Active {
                        index,
                        result,
                        cancel,
                    });
                    self.message(
                        format!(
                            "กำลังอ่าน {}/{} กรอบ · {}",
                            index + 1,
                            self.ocr_batch.items.len(),
                            item.label
                        ),
                        false,
                    );
                }
                return;
            }
            self.ocr_batch.advancing = false;
        }
        if self.ocr_batch.report_pending && can_show {
            self.ocr_batch.report_pending = false;
            self.ocr_batch.review = self
                .ocr_batch
                .items
                .iter()
                .position(|item| matches!(item.state, State::Review(_)))
                .or_else(|| {
                    self.ocr_batch
                        .items
                        .iter()
                        .position(|item| matches!(item.state, State::Failed(_)))
                })
                .unwrap_or(0);
            self.ocr_batch.report_open = true;
            self.message("ตรวจข้อความก่อนยืนยันต้นฉบับ", false);
        }
    }

    fn accept_ocr_batch(&mut self, only: Option<usize>) -> usize {
        if self.ocr_batch.running() {
            return 0;
        }
        self.invalidate_ocr_batch();
        let mut batch = std::mem::take(&mut self.ocr_batch);
        let mut count = 0;
        for (index, item) in batch.items.iter_mut().enumerate() {
            if only.is_some_and(|only| only != index) || !item.acceptable() {
                continue;
            }
            let State::Review(draft) = std::mem::replace(&mut item.state, State::Stale(None))
            else {
                unreachable!()
            };
            item.state = if self.accept_ocr_text(item.page, &item.region, &draft.text) {
                count += 1;
                State::Applied(draft)
            } else {
                State::Stale(Some(draft))
            };
        }
        self.ocr_batch = batch;
        if count > 0 {
            self.message(format!("ใช้ผลอ่านเป็นต้นฉบับแล้ว {count} กรอบ"), false);
        }
        count
    }
    pub(super) fn ocr_batch_dialogs(&mut self, ctx: &egui::Context) {
        if let Some(chosen) = choose_pages(
            ctx,
            "เลือกหน้าที่จะอ่านต้นฉบับ",
            "อ่านต้นฉบับ",
            &self.pages,
            &mut self.ocr_batch.chosen,
        ) {
            self.start_ocr_batch(&chosen);
        }
        if !self.ocr_batch.report_open || !self.ocr_batch.has_report() {
            return;
        }

        let available = self.ocr_batch_slot_free();
        let mut batch = std::mem::take(&mut self.ocr_batch);
        let mut accept_one = false;
        let mut accept_all = false;
        let mut retry = false;
        let mut close = false;
        let modal = egui::Modal::new(egui::Id::unique("ocr-batch-review")).show(ctx, |ui| {
            ui.heading("ผลคิวอ่านต้นฉบับ");
            ui.label(batch.reader.label());
            ui.horizontal_top(|ui| {
                ui.vertical(|ui| {
                    ui.set_width(245.0);
                    let available_height = (ctx.content_rect().height() * 0.55).min(510.0);
                    egui::ScrollArea::vertical()
                        .max_height(available_height)
                        .show_rows(
                            ui,
                            ui.spacing().interact_size.y,
                            batch.items.len(),
                            |ui, rows| {
                                for index in rows {
                                    let item = &batch.items[index];
                                    let active = batch
                                        .active
                                        .as_ref()
                                        .is_some_and(|work| work.index == index);
                                    let caption =
                                        format!("{} · {}", item.label, item.status(active));
                                    let row = egui::Button::new(&caption)
                                        .selected(batch.review == index)
                                        .truncate();
                                    if ui
                                        .add_sized(
                                            [ui.available_width(), ui.spacing().interact_size.y],
                                            row,
                                        )
                                        .on_hover_text(caption)
                                        .clicked()
                                    {
                                        batch.review = index;
                                    }
                                }
                            },
                        );
                });
                ui.vertical(|ui| {
                    ui.set_width((ctx.content_rect().width() - 320.0).clamp(300.0, 620.0));
                    let index = batch.review;
                    let item = &mut batch.items[index];
                    ui.label(&item.label);
                    let editable = matches!(item.state, State::Review(_));
                    match &mut item.state {
                        State::Review(draft)
                        | State::Applied(draft)
                        | State::Stale(Some(draft)) => {
                            if batch
                                .preview
                                .as_ref()
                                .is_none_or(|(preview_index, _)| *preview_index != index)
                            {
                                batch.preview =
                                    Some((index, texture(ctx, "ocr-batch-crop", &draft.preview)));
                            }
                            let image = &batch.preview.as_ref().unwrap().1;
                            ui.add(egui::Image::new((image.id(), image.resolution_vec2())));
                            let label = ui.label("ข้อความที่อ่านได้");
                            ui.add(
                                egui::TextEdit::multiline(&mut draft.text)
                                    .id_salt(("batch-ocr-draft", item.page, item.region.id))
                                    .desired_width(f32::INFINITY)
                                    .desired_rows(4)
                                    .char_limit(document::MAX_SOURCE_TEXT)
                                    .interactive(editable),
                            )
                            .labelled_by(label.id);
                            if editable && draft.text.trim().is_empty() {
                                ui.label("พิมพ์ต้นฉบับตามภาพก่อนยืนยัน");
                            } else if !draft.language.is_empty() && draft.language != "und" {
                                ui.label(&draft.language);
                            }
                            if !editable {
                                ui.label(item.status(false));
                            }
                        }
                        State::Failed(error) => {
                            ui.label(error.as_str());
                        }
                        State::Waiting | State::Stale(None) => {
                            ui.label(item.status(false));
                        }
                    }
                });
            });
            ui.horizontal_wrapped(|ui| {
                accept_one = ui
                    .add_enabled(
                        batch.items[batch.review].acceptable(),
                        egui::Button::new("ใช้เป็นต้นฉบับ"),
                    )
                    .clicked();
                let count = batch.items.iter().filter(|item| item.acceptable()).count();
                accept_all = ui
                    .add_enabled(
                        count > 0,
                        egui::Button::new(format!("ใช้ทุกผลที่พร้อม ({count})")),
                    )
                    .clicked();
                retry = ui
                    .add_enabled(
                        available
                            && batch.items.iter().any(|item| {
                                matches!(item.state, State::Waiting | State::Failed(_))
                            }),
                        egui::Button::new("อ่านงานที่เหลืออีกครั้ง"),
                    )
                    .clicked();
                close = ui.button("กลับไปแก้งาน").clicked();
            });
        });
        let index = batch.review;
        if retry {
            batch.retry();
        }
        if close || modal.should_close() {
            batch.report_open = false;
            batch.preview = None;
        }
        self.ocr_batch = batch;
        if accept_all {
            self.accept_ocr_batch(None);
        } else if accept_one {
            self.accept_ocr_batch(Some(index));
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::{ProjectPage, project};
    use image::RgbaImage;
    use std::{
        path::Path,
        sync::{Arc, atomic::AtomicBool},
        time::{Duration, Instant},
    };

    fn import(editor: &mut Editor, path: &Path) -> document::Result<Uuid> {
        let page = ProjectPage::import(path)?;
        let id = page.id;
        editor.pages.push(page);
        Ok(id)
    }

    fn show(ctx: &egui::Context, editor: &mut Editor, id: Uuid) -> document::Result<()> {
        let page = editor.pages.iter().find(|page| page.id == id).unwrap();
        let artwork = project::load_page(page, None)?;
        editor.show_page(ctx, id, artwork);
        Ok(())
    }

    fn draft(text: &str) -> ocr::Draft {
        ocr::Draft {
            text: text.into(),
            language: String::new(),
            preview: RgbaImage::new(80, 30),
        }
    }

    #[test]
    fn stop_retry_and_changes_never_reactivate_applied_or_stale_sources() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let temp = tempfile::tempdir()?;
        let input = temp.path().join("page.png");
        RgbaImage::new(100, 90).save(&input)?;
        let page = import(&mut editor, &input)?;
        let removed = import(&mut editor, &input)?;
        show(&ctx, &mut editor, removed)?;
        editor.add_region([1, 1, 50, 35]);
        show(&ctx, &mut editor, page)?;
        for x in [1, 4, 7, 10] {
            editor.add_region([x, 1, 50, 35]);
        }
        editor.start_ocr_batch(&HashSet::from([page, removed]));
        editor.ocr_batch.items[0].state = State::Review(draft("keep edited draft"));
        editor.ocr_batch.items[1].state = State::Failed("temporary failure".into());
        editor.ocr_batch.items[2].state = State::Applied(draft("accepted"));
        let (sender, result) = std::sync::mpsc::channel();
        let cancel = Arc::new(AtomicBool::new(false));
        editor.ocr_batch.active = Some(Active {
            index: 3,
            result,
            cancel: cancel.clone(),
        });
        editor.ocr_batch.stop();
        assert!(cancel.load(Ordering::Relaxed));
        sender.send(Ok(Some(ocr::Outcome::Draft(draft("stopped")))))?;
        editor.poll_ocr_batch(&ctx);
        assert!(!editor.ocr_batch.running() && editor.ocr_batch.report_open);
        assert!(matches!(editor.ocr_batch.items[3].state, State::Waiting));
        assert!(
            matches!(&editor.ocr_batch.items[0].state, State::Review(d) if d.text == "keep edited draft")
        );

        editor.regions[3].source = "manual author edit".into();
        editor.invalidate_ocr_batch();
        editor.regions[3].source.clear();
        let detached = editor.pages.remove(1);
        editor.invalidate_ocr_batch();
        editor.pages.push(detached);
        editor.ocr_batch.retry();
        assert!(matches!(editor.ocr_batch.items[1].state, State::Waiting));
        assert!(matches!(editor.ocr_batch.items[2].state, State::Applied(_)));
        assert!(matches!(editor.ocr_batch.items[3].state, State::Stale(_)));
        assert!(matches!(editor.ocr_batch.items[4].state, State::Stale(_)));
        editor.ocr_batch.stop();
        editor.clear_document();
        assert!(!editor.ocr_batch.has_report());
        Ok(())
    }

    #[test]
    fn one_ocr_setup_failure_stops_the_queue_and_preserves_drafts() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("test.png");
        RgbaImage::new(100, 90).save(&input)?;
        let page = import(&mut editor, &input)?;
        show(&ctx, &mut editor, page)?;
        for x in [1, 4, 7] {
            editor.add_region([x, 1, 50, 35]);
        }
        editor.reader = ocr::Reader::OneOcr;
        editor.start_ocr_batch(&HashSet::from([page]));
        editor.ocr_batch.items[0].state = State::Review(draft("Keep draft"));
        let (sender, result) = std::sync::mpsc::channel();
        editor.ocr_batch.active = Some(Active {
            index: 1,
            result,
            cancel: Arc::new(AtomicBool::new(false)),
        });
        sender.send(Ok(Some(ocr::Outcome::OneOcrSetupRequired(
            "Install Snipping Tool".into(),
        ))))?;
        editor.poll_ocr_batch(&ctx);
        assert!(!editor.ocr_batch.running() && editor.ocr_batch.report_open);
        assert!(
            matches!(&editor.ocr_batch.items[0].state, State::Review(draft) if draft.text == "Keep draft")
        );
        assert!(
            matches!(&editor.ocr_batch.items[1].state, State::Failed(message) if message == "Install Snipping Tool")
        );
        assert!(matches!(&editor.ocr_batch.items[2].state, State::Waiting));
        editor.ocr_batch.retry();
        assert!(matches!(&editor.ocr_batch.items[1].state, State::Waiting));
        assert_eq!(editor.ocr_batch.reader, ocr::Reader::OneOcr);
        Ok(())
    }

    #[test]
    fn batch_limits_unread_work_to_256_and_keeps_prior_report() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let temp = tempfile::tempdir()?;
        let input = temp.path().join("page.png");
        RgbaImage::new(20, 20).save(&input)?;
        let page = import(&mut editor, &input)?;
        show(&ctx, &mut editor, page)?;
        editor.add_region([0, 0, 10, 10]);
        let first = editor.regions[0].clone();
        for _ in 0..256 {
            editor.regions.push(SourceRegion {
                id: Uuid::new_v4(),
                ..first.clone()
            });
        }
        editor.start_ocr_batch(&HashSet::from([page]));
        assert_eq!(editor.ocr_batch.items.len(), MAX_BATCH);
        editor.ocr_batch.stop();
        editor.start_ocr_batch(&HashSet::new());
        assert_eq!(editor.ocr_batch.items[0].region.id, first.id);
        Ok(())
    }

    #[test]
    #[ignore = "requires MOXZK_RUST_DETECT_WORKER, MOXZK_TEST_OCR_IMAGE, and installed OCR models"]
    fn installed_ocr_batch_preserves_drafts_sources_and_page_local_history() -> document::Result<()>
    {
        let fixture = std::path::PathBuf::from(
            std::env::var_os("MOXZK_TEST_OCR_IMAGE").ok_or("missing OCR fixture")?,
        );
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let a = import(&mut editor, &fixture)?;
        let b = import(&mut editor, &fixture)?;
        let unrelated = import(&mut editor, &fixture)?;
        show(&ctx, &mut editor, unrelated)?;
        editor.add_region([20, 40, 550, 100]);
        show(&ctx, &mut editor, b)?;
        editor.add_region([20, 40, 550, 100]);
        show(&ctx, &mut editor, a)?;
        editor.add_region([20, 40, 550, 100]);
        editor.add_linked_lettering();
        editor.lettering[0].text = "คำแปลของเจ้าของ".into();
        let title = editor.lettering[0].clone();
        editor.add_region([20, 154, 550, 80]);
        editor.add_region([20, 270, 550, 75]);
        editor.regions[2].source = "ต้นฉบับที่รับแล้ว".into();
        editor.reader = ocr::Reader::English;
        editor.start_ocr_batch(&HashSet::from([a, b]));
        editor.reader = ocr::Reader::Japanese;
        assert_eq!(
            editor
                .ocr_batch
                .items
                .iter()
                .map(|item| item.page)
                .collect::<Vec<_>>(),
            [a, a, b]
        );
        editor.poll_ocr_batch(&ctx);
        editor.move_page(1);
        let inserted = import(&mut editor, &fixture)?;
        show(&ctx, &mut editor, unrelated)?;
        let deadline = Instant::now() + Duration::from_secs(45);
        while editor.ocr_batch.running() {
            assert!(Instant::now() < deadline, "OCR batch worker timed out");
            editor.poll_ocr_batch(&ctx);
            std::thread::sleep(Duration::from_millis(20));
        }
        assert!(editor.ocr_batch.report_open);
        let State::Review(edited) = &mut editor.ocr_batch.items[0].state else {
            panic!("expected OCR text");
        };
        assert_eq!(edited.text, "ARE YOU AWAKE?");
        assert_eq!(edited.language, "Latin");
        assert_eq!(edited.preview.dimensions(), (320, 58));
        edited.text = "Edited and reviewed".into();
        assert!(
            matches!(&editor.ocr_batch.items[1].state, State::Review(draft) if draft.text.is_empty())
        );
        assert!(
            matches!(&editor.ocr_batch.items[2].state, State::Review(draft) if draft.text == "ARE YOU AWAKE?" && draft.language == "Latin")
        );
        assert!(
            editor.pages.iter().find(|p| p.id == a).unwrap().regions[0]
                .source
                .is_empty()
        );

        let draw = |editor: &mut Editor| {
            ctx.run_ui(
                egui::RawInput {
                    screen_rect: Some(egui::Rect::from_min_size(
                        egui::Pos2::ZERO,
                        egui::vec2(1000.0, 560.0),
                    )),
                    ..egui::RawInput::default()
                },
                |ui| editor.ocr_batch_dialogs(ui.ctx()),
            )
            .textures_delta
            .clear();
        };
        draw(&mut editor);
        editor.ocr_batch.report_open = false;
        editor.ocr_batch.open_report();
        editor.ocr_batch.review = 1;
        draw(&mut editor);
        editor.ocr_batch.review = 0;
        draw(&mut editor);
        assert!(
            matches!(&editor.ocr_batch.items[0].state, State::Review(draft) if draft.text == "Edited and reviewed")
        );

        assert_eq!(editor.accept_ocr_batch(Some(2)), 1);
        assert_eq!(editor.current_page(), Some(unrelated));
        assert_eq!(editor.accept_ocr_batch(None), 1);
        assert_eq!(editor.accept_ocr_batch(None), 0);
        assert_eq!(
            editor.pages.iter().find(|p| p.id == b).unwrap().regions[0].source,
            "ARE YOU AWAKE?"
        );
        assert!(
            editor
                .pages
                .iter()
                .find(|p| p.id == inserted)
                .unwrap()
                .regions
                .is_empty()
        );
        assert!(editor.regions[0].source.is_empty());
        show(&ctx, &mut editor, a)?;
        assert_eq!(editor.regions[0].source, "Edited and reviewed");
        assert!(editor.regions[1].source.is_empty());
        assert_eq!(editor.regions[2].source, "ต้นฉบับที่รับแล้ว");
        assert_eq!(editor.lettering[0], title);
        editor.undo();
        assert!(editor.regions[0].source.is_empty());
        assert_eq!(editor.accept_ocr_batch(Some(0)), 0);
        editor.redo();
        editor.remember_edits();
        let dir = tempfile::tempdir()?;
        let output = dir.path().join("reviewed.mzk");
        project::save_new(&output, &editor.pages, ocr::Reader::default(), None)?;
        let (reopened, _) = project::open(&output)?;
        let accepted = reopened.iter().find(|p| p.id == a).unwrap();
        assert_eq!(accepted.regions[0].source, "Edited and reviewed");
        assert_eq!(accepted.lettering[0], title);
        Ok(())
    }
}
