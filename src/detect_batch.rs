use super::{
    DetectionChoice, DetectionPreview, Editor, SourceRegion, background,
    batch::{Active, choose_pages},
    detect, detection_choices, document, included_candidates, launch_detection, project,
    take_result, texture,
};
use eframe::egui::{self, TextureHandle};
use image::RgbaImage;
use std::{
    collections::{HashMap, HashSet},
    sync::{atomic::Ordering, mpsc::Receiver},
};
use uuid::Uuid;

#[derive(Default)]
pub(super) struct BatchDetect {
    chosen: Option<HashSet<Uuid>>,
    report_open: bool,
    queue: Option<Queue>,
}

struct Queue {
    items: Vec<Item>,
    advancing: bool,
    automatic: bool,
    active: Option<Active<Vec<detect::Candidate>>>,
    review: usize,
    report_pending: bool,
    preview: Option<(Uuid, Result<TextureHandle, String>)>,
    loading_preview: Option<PreviewJob>,
}

type PreviewJob = (Uuid, Receiver<Result<RgbaImage, String>>);

struct Item {
    page: Uuid,
    label: String,
    request: detect::Request,
    state: ItemState,
}

enum ItemState {
    Waiting,
    Review {
        choices: Vec<DetectionChoice>,
        selected: Option<usize>,
    },
    Applied,
    Failed(String),
    Stale,
}

impl BatchDetect {
    pub(super) fn running(&self) -> bool {
        self.queue
            .as_ref()
            .is_some_and(|queue| queue.advancing || queue.active.is_some())
    }

    pub(super) fn can_stop(&self) -> bool {
        self.queue.as_ref().is_some_and(|queue| queue.advancing)
    }

    pub(super) fn modal_open(&self) -> bool {
        self.chosen.is_some() || self.report_open
    }

    pub(super) fn stop(&mut self) {
        if let Some(queue) = &mut self.queue {
            queue.advancing = false;
            if let Some(active) = &queue.active {
                active.cancel.store(true, Ordering::Relaxed);
            }
        }
    }
}

impl BatchDetect {
    pub(super) fn close_workflow_report(&mut self) {
        self.report_open = false;
    }

    pub(super) fn workflow_state(&self) -> crate::workflow::ResultState {
        use crate::workflow::ResultState as Outcome;
        if self.running() {
            return Outcome::Working;
        }
        let Some(item) = self.queue.as_ref().and_then(|queue| queue.items.first()) else {
            return Outcome::NoInput;
        };
        match &item.state {
            ItemState::Waiting => Outcome::Waiting,
            ItemState::Review { choices, .. } if choices.iter().any(|choice| choice.included) => {
                Outcome::Review
            }
            ItemState::Review { .. } => Outcome::NoInput,
            ItemState::Applied => Outcome::Applied,
            ItemState::Stale => Outcome::Stale,
            ItemState::Failed(error) => Outcome::Failed(error.clone()),
        }
    }

    pub(super) fn open_workflow_review(&mut self) {
        self.report_open = self.queue.is_some();
    }

    pub(super) fn resume_workflow(&mut self) {
        if let Some(queue) = &mut self.queue {
            queue.retry();
            self.report_open = false;
        }
    }

    pub(super) fn workflow_snapshot(&self) -> Option<crate::workflow_cache::DetectDraft> {
        let item = self.queue.as_ref()?.items.first()?;
        let ItemState::Review { choices, selected } = &item.state else {
            return None;
        };
        Some(crate::workflow_cache::DetectDraft {
            page: item.page,
            label: item.label.clone(),
            request: item.request.clone(),
            choices: choices
                .iter()
                .map(|choice| crate::workflow_cache::DetectChoiceDraft {
                    candidate: choice.candidate,
                    included: choice.included,
                })
                .collect(),
            selected: *selected,
        })
    }

    pub(super) fn restore_workflow(
        &mut self,
        draft: crate::workflow_cache::DetectDraft,
        editor: &Editor,
    ) -> crate::workflow::ResultState {
        use crate::workflow::ResultState as Outcome;
        let Some(page) = editor.pages.iter().find(|page| page.id == draft.page) else {
            *self = Self::default();
            return Outcome::Stale;
        };
        let (width, height) = page.dimensions();
        if draft.request.version != crate::worker::VERSION
            || (draft.request.width, draft.request.height) != (width, height)
            || draft.choices.len() > detect::MAX_CANDIDATES
            || !draft.choices.iter().all(|choice| {
                choice.candidate.bounds.within(width, height)
                    && choice
                        .candidate
                        .detection
                        .valid(choice.candidate.bounds, width, height)
            })
        {
            *self = Self::default();
            return Outcome::Stale;
        }
        let regions = editor.page_regions(draft.page).unwrap_or(&[]);
        if !regions
            .iter()
            .map(SourceRegion::bounds)
            .eq(draft.request.regions.iter().copied())
        {
            *self = Self::default();
            return Outcome::Stale;
        }
        let choices: Vec<_> = draft
            .choices
            .into_iter()
            .map(|choice| DetectionChoice {
                candidate: choice.candidate,
                included: choice.included,
            })
            .collect();
        let selected = draft.selected.filter(|&index| index < choices.len());
        self.queue = Some(Queue {
            items: vec![Item {
                page: draft.page,
                label: draft.label,
                request: draft.request,
                state: ItemState::Review { choices, selected },
            }],
            advancing: false,
            automatic: false,
            active: None,
            review: 0,
            report_pending: false,
            preview: None,
            loading_preview: None,
        });
        self.report_open = false;
        self.workflow_state()
    }
}

impl Queue {
    fn next(&self) -> Option<usize> {
        self.items
            .iter()
            .position(|item| matches!(item.state, ItemState::Waiting))
    }

    fn retryable(&self) -> bool {
        self.items
            .iter()
            .any(|item| matches!(item.state, ItemState::Waiting | ItemState::Failed(_)))
    }

    fn status(&self, index: usize) -> String {
        if self
            .active
            .as_ref()
            .is_some_and(|active| active.index == index)
            && !matches!(self.items[index].state, ItemState::Stale)
        {
            return "กำลังตรวจจับ".into();
        }
        match &self.items[index].state {
            ItemState::Waiting => "ยังไม่ทำ".into(),
            ItemState::Review { choices, .. } => format!("รอตรวจ {} กรอบ", choices.len()),
            ItemState::Applied => "เพิ่มกรอบแล้ว".into(),
            ItemState::Failed(_) => "ไม่สำเร็จ".into(),
            ItemState::Stale => "ข้าม · ข้อมูลเปลี่ยน".into(),
        }
    }

    fn retry(&mut self) {
        for item in &mut self.items {
            if matches!(item.state, ItemState::Failed(_)) {
                item.state = ItemState::Waiting;
            }
        }
        self.advancing = true;
        self.report_pending = true;
    }
}

impl Editor {
    fn batch_can_start(&self) -> bool {
        !self.guided_run_locked()
            && self.batch_detection_slot_free()
            && !self.batch_detect.running()
            && !self.ocr_batch.running()
    }

    fn batch_detection_slot_free(&self) -> bool {
        !self.translation_batch.running()
            && !self.file_operation_running()
            && !self.clean_batch.running()
            && self.detection.is_none()
            && self.ocr.is_none()
            && self.drag.is_none()
    }

    pub(super) fn start_batch_detection(&mut self, chosen: &HashSet<Uuid>) {
        if self.guided_run_locked() {
            return;
        }
        self.start_batch_detection_mode(chosen, false);
    }

    pub(super) fn start_batch_detection_mode(&mut self, chosen: &HashSet<Uuid>, automatic: bool) {
        if !self.batch_can_start() || chosen.is_empty() {
            return;
        }
        self.end_edit();
        self.remember_edits();
        let items: Vec<_> = self
            .pages
            .iter()
            .enumerate()
            .filter(|(_, page)| chosen.contains(&page.id))
            .map(|(index, page)| {
                let (width, height) = page.dimensions();
                Item {
                    page: page.id,
                    label: format!("หน้า {} ตอนเริ่มคิว · {}", index + 1, page.name),
                    request: detect::Request::new(
                        width,
                        height,
                        page.regions.iter().map(SourceRegion::bounds).collect(),
                    ),
                    state: ItemState::Waiting,
                }
            })
            .collect();
        if items.is_empty() {
            return;
        }
        self.batch_detect.queue = Some(Queue {
            items,
            advancing: true,
            automatic,
            active: None,
            review: 0,
            report_pending: true,
            preview: None,
            loading_preview: None,
        });
        self.batch_detect.report_open = false;
        self.message("เริ่มคิวตรวจจับหลายหน้า", false);
    }

    pub(super) fn invalidate_batch_detection(&mut self) {
        let current = self.current_page();
        let Some(queue) = &mut self.batch_detect.queue else {
            return;
        };
        let pages: HashMap<_, _> = self.pages.iter().map(|page| (page.id, page)).collect();
        for item in &mut queue.items {
            if matches!(item.state, ItemState::Applied | ItemState::Stale) {
                continue;
            }
            let regions = pages.get(&item.page).map(|page| {
                if current == Some(item.page) {
                    &self.regions
                } else {
                    &page.regions
                }
            });
            if regions.is_none_or(|regions| {
                !regions
                    .iter()
                    .map(SourceRegion::bounds)
                    .eq(item.request.regions.iter().copied())
            }) {
                item.state = ItemState::Stale;
            }
        }
        if let Some(active) = &queue.active
            && matches!(queue.items[active.index].state, ItemState::Stale)
        {
            active.cancel.store(true, Ordering::Relaxed);
        }
    }
    pub(super) fn poll_batch_detection(&mut self, ctx: &egui::Context) {
        self.invalidate_batch_detection();
        let can_start = self.batch_detection_slot_free() && !self.ocr_batch.running();
        let can_show_report = can_start
            && self.recovery.entries.is_none()
            && !self.ocr_batch.modal_open()
            && self.batch_detect.chosen.is_none();
        let saved = self.artwork_source().cloned();
        let guided = self.guided_run_locked();
        let Some(queue) = &mut self.batch_detect.queue else {
            return;
        };
        if let Some(active) = &queue.active {
            let Some(result) = take_result(&active.result) else {
                return;
            };
            let item = &mut queue.items[active.index];
            if !matches!(item.state, ItemState::Stale) && !active.cancel.load(Ordering::Relaxed) {
                item.state = match result {
                    Ok(candidates) => ItemState::Review {
                        choices: included_candidates(candidates),
                        selected: None,
                    },
                    Err(error) => ItemState::Failed(error),
                };
            }
            queue.active = None;
        }
        if queue.advancing {
            if let Some(index) = queue.next() {
                if can_start {
                    let item = &queue.items[index];
                    let page = self
                        .pages
                        .iter()
                        .find(|page| page.id == item.page)
                        .expect("missing pages are stale")
                        .clone();
                    let (result, cancel) = launch_detection(ctx, page, saved, item.request.clone());
                    queue.active = Some(Active {
                        index,
                        result,
                        cancel,
                    });
                    let status = format!(
                        "กำลังตรวจจับ {}/{} · {}",
                        index + 1,
                        queue.items.len(),
                        item.label
                    );
                    self.message(status, false);
                }
                return;
            }
            queue.advancing = false;
            if queue.automatic {
                queue.report_pending = false;
                let total = queue.items.len();
                let accepted = (0..total)
                    .filter(|index| self.accept_batch_detection(*index))
                    .count();
                self.message(format!("ตรวจกรอบเสร็จ · ใช้ผล {accepted}/{total} หน้า"), false);
                return;
            }
        }
        if queue.report_pending && can_show_report {
            queue.report_pending = false;
            if guided {
                return;
            }
            queue.review = queue
                .items
                .iter()
                .position(|item| matches!(item.state, ItemState::Review { .. }))
                .unwrap_or(0);
            self.batch_detect.report_open = true;
            self.message("ตรวจผลคิวทีละหน้า", false);
        }
        if self.batch_detect.report_open {
            self.poll_batch_preview(ctx);
        }
    }

    fn poll_batch_preview(&mut self, ctx: &egui::Context) {
        let saved = self.artwork_source().cloned();
        let Some(queue) = &mut self.batch_detect.queue else {
            return;
        };
        let page_id = queue.items[queue.review].page;
        if let Some((requested, receiver)) = &queue.loading_preview {
            let Some(result) = take_result(receiver) else {
                return;
            };
            if *requested == page_id {
                queue.preview = Some((
                    page_id,
                    result.map(|pixels| texture(ctx, "batch-detect", &pixels)),
                ));
            }
            queue.loading_preview = None;
        }
        if !matches!(queue.items[queue.review].state, ItemState::Review { .. })
            || queue.preview.as_ref().is_some_and(|(id, _)| *id == page_id)
        {
            return;
        }
        if let Some(page) = self.pages.iter().find(|page| page.id == page_id).cloned() {
            queue.loading_preview = Some((
                page_id,
                background(ctx, move || {
                    Ok(project::load_artwork(&page, saved.as_ref())?.preview(1024))
                }),
            ));
        }
    }

    fn accept_batch_detection(&mut self, index: usize) -> bool {
        self.invalidate_batch_detection();
        let Some(mut queue) = self.batch_detect.queue.take() else {
            return false;
        };
        let accepted = if let Some(item) = queue.items.get_mut(index)
            && let ItemState::Review { choices, .. } = &item.state
            && self.accept_detection_choices(item.page, choices)
        {
            item.state = ItemState::Applied;
            true
        } else {
            false
        };
        self.batch_detect.queue = Some(queue);
        accepted
    }

    pub(super) fn batch_detect_menu(&mut self, ui: &mut egui::Ui) {
        let icon = egui::Image::new(egui::include_image!("../assets/detect-batch.svg"))
            .fit_to_exact_size(egui::Vec2::splat(16.0));
        let launcher = ui
            .add_enabled(
                self.batch_can_start() && !self.pages.is_empty(),
                egui::Button::image(icon),
            )
            .on_hover_text("ประมวลผลหลายหน้า")
            .accessible_name("ประมวลผลหลายหน้า");
        egui::Popup::menu(&launcher).show(|ui| {
            if ui.button("เลือกหน้าที่จะตรวจจับ").clicked()
            {
                self.batch_detect.chosen = Some(self.current_page().into_iter().collect());
                ui.close();
            }
            if ui.button("เลือกหน้าที่จะอ่านต้นฉบับ").clicked()
            {
                self.ocr_batch.choose(self.current_page());
                ui.close();
            }
            if ui
                .add_enabled(
                    self.batch_detect.queue.is_some(),
                    egui::Button::new("เปิดผลคิวตรวจจับ"),
                )
                .clicked()
            {
                self.batch_detect.report_open = true;
                ui.close();
            }
            if ui
                .add_enabled(
                    self.ocr_batch.has_report(),
                    egui::Button::new("เปิดผลคิวอ่านต้นฉบับ"),
                )
                .clicked()
            {
                self.ocr_batch.open_report();
                ui.close();
            }
            if ui.button("เลือกหน้าที่จะลบข้อความ").clicked()
            {
                self.clean_batch.choose(self.current_page());
                ui.close();
            }
            if ui
                .add_enabled(
                    self.clean_batch.has_report(),
                    egui::Button::new("เปิดผลคิวลบข้อความ"),
                )
                .clicked()
            {
                self.clean_batch.open_report();
                ui.close();
            }
            ui.separator();
            ui.label("วิธีอ่านต้นฉบับ");
            for reader in super::ocr::Reader::ALL {
                if ui
                    .selectable_label(self.reader == reader, reader.label())
                    .clicked()
                {
                    self.reader = reader;
                    ui.close();
                }
            }
        });
    }

    pub(super) fn batch_detect_dialogs(&mut self, ctx: &egui::Context) {
        if let Some(chosen) = choose_pages(
            ctx,
            "เลือกหน้าที่จะตรวจจับ",
            "ตรวจจับ",
            &self.pages,
            &mut self.batch_detect.chosen,
        ) {
            self.start_batch_detection(&chosen);
        }
        if self.batch_detect.report_open {
            self.batch_detection_report(ctx);
        }
    }

    fn batch_detection_report(&mut self, ctx: &egui::Context) {
        let Some(mut queue) = self.batch_detect.queue.take() else {
            self.batch_detect.report_open = false;
            return;
        };
        let mut accept = false;
        let mut retry = false;
        let mut close = false;
        let current = self.current_page();
        let modal = egui::Modal::new(egui::Id::unique("detection-queue-review")).show(ctx, |ui| {
            ui.heading("ผลคิวตรวจจับ");
            let row_height = ui.spacing().interact_size.y;
            egui::ScrollArea::vertical().max_height(106.0).show_rows(
                ui,
                row_height,
                queue.items.len(),
                |ui, rows| {
                    for index in rows {
                        let label =
                            format!("{} · {}", queue.items[index].label, queue.status(index));
                        if ui.selectable_label(queue.review == index, label).clicked() {
                            queue.review = index;
                            ctx.request_repaint();
                        }
                    }
                },
            );
            let item = &mut queue.items[queue.review];
            if let Some(page) = self.pages.iter().find(|page| page.id == item.page) {
                let regions = if current == Some(item.page) {
                    &self.regions
                } else {
                    &page.regions
                };
                let space = document::MAX_SOURCE_REGIONS_PER_PAGE - regions.len();
                match &mut item.state {
                    ItemState::Review { choices, selected } => {
                        if let Some((_, image)) =
                            queue.preview.as_ref().filter(|(id, _)| *id == item.page)
                        {
                            match image {
                                Ok(image) => {
                                    let window = ctx.content_rect();
                                    let size = egui::vec2(
                                        (window.width() * 0.40).min(490.0),
                                        (window.height() * 0.48).min(450.0),
                                    );
                                    ui.horizontal_top(|ui| {
                                        let preview = DetectionPreview::new(
                                            ui,
                                            size,
                                            [item.request.width, item.request.height],
                                            image.id(),
                                            regions,
                                        );
                                        accept = ui
                                            .push_id(item.page, |ui| {
                                                detection_choices(
                                                    ui, choices, selected, space, size.y,
                                                )
                                            })
                                            .inner;
                                        preview.choices(choices, *selected);
                                    });
                                }
                                Err(error) => {
                                    ui.label(format!("โหลดภาพตัวอย่างไม่สำเร็จ · {error}"));
                                }
                            }
                        } else {
                            ui.label("กำลังโหลดภาพตัวอย่าง…");
                        }
                    }
                    ItemState::Applied => {
                        ui.label("เพิ่มกรอบหน้านี้แล้ว · ย้อนงานได้จากหน้าในโปรเจกต์");
                    }
                    ItemState::Stale => {
                        ui.label("กรอบของหน้านี้เปลี่ยน · เริ่มคิวใหม่เพื่อตรวจอีกครั้ง");
                    }
                    ItemState::Failed(error) => {
                        ui.label(error.as_str());
                    }
                    ItemState::Waiting => {
                        ui.label("หน้านี้ยังรอตรวจจับ");
                    }
                };
            } else {
                ui.label("หน้านี้ถูกนำออกจากโปรเจกต์แล้ว");
            }
            ui.horizontal(|ui| {
                retry = ui
                    .add_enabled(
                        queue.retryable() && self.batch_detection_slot_free(),
                        egui::Button::new("ตรวจงานที่เหลืออีกครั้ง"),
                    )
                    .clicked();
                close = ui.button("กลับไปแก้งาน").clicked();
            });
        });
        let index = queue.review;
        if retry {
            queue.retry();
        }
        self.batch_detect.queue = Some(queue);
        if accept {
            self.accept_batch_detection(index);
        }
        if close || retry || modal.should_close() {
            self.batch_detect.report_open = false;
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::{ProjectPage, ViewTool};
    use std::sync::{Arc, atomic::AtomicBool};
    use std::{
        path::Path,
        time::{Duration, Instant},
    };

    fn editor_with_pages(ctx: &egui::Context, paths: &[&Path]) -> document::Result<Editor> {
        let mut editor = Editor::new(ctx);
        for path in paths {
            editor.pages.push(ProjectPage::import(path)?);
        }
        let first = &editor.pages[0];
        let artwork = project::load_page(first, None)?;
        editor.show_page(ctx, first.id, artwork);
        Ok(editor)
    }

    fn item(editor: &mut Editor, index: usize) -> &mut Item {
        &mut editor.batch_detect.queue.as_mut().unwrap().items[index]
    }

    #[test]
    fn batch_stop_retry_and_geometry_invalidation_keep_existing_drafts() -> document::Result<()> {
        let dir = tempfile::tempdir()?;
        let input = dir.path().join("shared.png");
        RgbaImage::new(80, 90).save(&input)?;
        let ctx = egui::Context::default();
        let mut editor = editor_with_pages(&ctx, &[&input, &input, &input, &input, &input])?;
        editor.add_region([20, 20, 25, 25]);
        let captured: Vec<_> = editor.pages.iter().map(|page| page.id).collect();
        editor.start_batch_detection(&captured.iter().copied().collect());
        editor.regions[0].source = "แก้ต้นฉบับระหว่างตรวจ".into();
        editor.invalidate_batch_detection();
        assert!(matches!(item(&mut editor, 0).state, ItemState::Waiting));
        editor.regions[0].x += 1;
        editor.invalidate_batch_detection();
        editor.regions[0].x -= 1;
        editor.invalidate_batch_detection();
        assert!(matches!(item(&mut editor, 0).state, ItemState::Stale));

        item(&mut editor, 1).state = ItemState::Review {
            choices: vec![],
            selected: Some(0),
        };
        item(&mut editor, 2).state = ItemState::Failed("test error".into());
        item(&mut editor, 3).state = ItemState::Applied;
        let (tx, result) = std::sync::mpsc::channel();
        let cancel = Arc::new(AtomicBool::new(false));
        let queue = editor.batch_detect.queue.as_mut().unwrap();
        queue.active = Some(Active {
            index: 4,
            result,
            cancel: cancel.clone(),
        });
        editor.batch_detect.stop();
        assert!(cancel.load(Ordering::Relaxed));
        tx.send(Ok(vec![]))?;
        editor.poll_batch_detection(&ctx);
        assert!(!editor.batch_detect.running());
        assert!(editor.batch_detect.report_open);
        assert!(matches!(
            item(&mut editor, 1).state,
            ItemState::Review {
                selected: Some(0),
                ..
            }
        ));
        assert!(matches!(item(&mut editor, 4).state, ItemState::Waiting));
        editor.batch_detect.queue.as_mut().unwrap().retry();
        assert!(matches!(item(&mut editor, 0).state, ItemState::Stale));
        assert!(matches!(item(&mut editor, 2).state, ItemState::Waiting));
        assert!(matches!(item(&mut editor, 3).state, ItemState::Applied));
        let removed = editor.pages.remove(4);
        editor.invalidate_batch_detection();
        editor.pages.push(removed);
        assert!(matches!(item(&mut editor, 4).state, ItemState::Stale));

        editor.clear_document();
        assert!(!editor.batch_detect.running());
        assert!(editor.batch_detect.queue.is_none());
        Ok(())
    }

    #[test]
    #[ignore = "requires MOXZK_RUST_DETECT_WORKER, MOXZK_TEST_DETECT_IMAGE, and the installed detector"]
    fn installed_detector_batch_preserves_order_and_page_local_undo_headlessly()
    -> document::Result<()> {
        let context = egui::Context::default();
        let dir = tempfile::tempdir()?;
        let input = std::path::PathBuf::from(
            std::env::var_os("MOXZK_TEST_DETECT_IMAGE").ok_or("missing Detect fixture")?,
        );
        let tall = dir.path().join("tall.png");
        RgbaImage::new(48, 260).save(&tall)?;
        let blank = dir.path().join("blank.png");
        RgbaImage::from_pixel(128, 160, image::Rgba([255; 4])).save(&blank)?;
        let mut editor = editor_with_pages(&context, &[&input, &tall, &input, &blank])?;
        let captured: Vec<_> = editor.pages.iter().map(|page| page.id).collect();
        editor.add_region([0, 0, 10, 10]);
        editor.regions[0].source = "กรอบที่มีอยู่ก่อน".into();
        editor.start_batch_detection(&captured.iter().copied().collect());
        assert_eq!(
            editor
                .batch_detect
                .queue
                .as_ref()
                .unwrap()
                .items
                .iter()
                .map(|item| item.page)
                .collect::<Vec<_>>(),
            captured
        );
        editor.poll_batch_detection(&context);
        editor.move_page(1);
        editor.pages.push(ProjectPage::import(&blank)?);
        let incoming = editor.pages.last().unwrap().id;
        let second_real = editor
            .pages
            .iter()
            .find(|page| page.id == captured[2])
            .unwrap();
        let artwork = project::load_page(second_real, None)?;
        editor.show_page(&context, captured[2], artwork);

        let deadline = Instant::now() + Duration::from_secs(90);
        while editor.batch_detect.running() {
            assert!(Instant::now() < deadline, "batch worker timed out");
            editor.poll_batch_detection(&context);
            std::thread::sleep(Duration::from_millis(30));
        }
        assert!(
            matches!(&item(&mut editor, 1).state, ItemState::Failed(error) if error.contains("3.5:1"))
        );
        assert!(
            matches!(&item(&mut editor, 3).state, ItemState::Review { choices, .. } if choices.is_empty())
        );
        assert_eq!(editor.regions.len(), 0);
        assert_eq!(
            editor
                .pages
                .iter()
                .find(|page| page.id == captured[0])
                .unwrap()
                .regions
                .len(),
            1
        );

        let original_shape = match &mut item(&mut editor, 0).state {
            ItemState::Review { choices, .. } => {
                assert_eq!(choices.len(), 4);
                choices[3].included = false;
                choices.swap(0, 1);
                choices[0].candidate.bounds
            }
            _ => panic!("missing detector output"),
        };
        assert!(editor.batch_detect.report_open);
        while editor
            .batch_detect
            .queue
            .as_ref()
            .unwrap()
            .loading_preview
            .is_some()
        {
            assert!(Instant::now() < deadline);
            editor.poll_batch_detection(&context);
            std::thread::sleep(Duration::from_millis(20));
        }
        context
            .run_ui(egui::RawInput::default(), |ui| {
                editor.batch_detect_dialogs(ui.ctx())
            })
            .textures_delta
            .clear();
        editor.batch_detect.report_open = false;
        assert!(editor.accept_batch_detection(0));
        assert_eq!(editor.current_page(), Some(captured[2]));
        assert!(editor.regions.is_empty());
        assert!(!editor.accept_batch_detection(0));
        assert!(editor.accept_batch_detection(2));
        assert_eq!(editor.regions.len(), 4);
        editor.undo();
        assert!(editor.regions.is_empty());
        editor.redo();
        assert_eq!(editor.regions.len(), 4);

        let first = editor
            .pages
            .iter()
            .find(|page| page.id == captured[0])
            .unwrap();
        assert_eq!(first.regions.len(), 4);
        assert_eq!(first.regions[0].source, "กรอบที่มีอยู่ก่อน");
        assert_eq!(first.regions[1].bounds(), original_shape);
        assert!(
            editor
                .pages
                .iter()
                .find(|page| page.id == incoming)
                .unwrap()
                .regions
                .is_empty()
        );
        let art = project::load_page(first, None)?;
        editor.show_page(&context, captured[0], art);
        assert!(matches!(editor.tool, ViewTool::Region));
        editor.undo();
        assert_eq!(editor.regions.len(), 1);
        assert!(!editor.accept_batch_detection(0));
        editor.redo();
        editor.remember_edits();
        let saved = dir.path().join("detected.mzk");
        project::save_new(&saved, &editor.pages, crate::ocr::Reader::default(), None)?;
        let (reopened, _) = project::open(&saved)?;
        assert_eq!(
            reopened
                .iter()
                .find(|p| p.id == captured[0])
                .unwrap()
                .regions[1]
                .bounds(),
            original_shape
        );
        assert_eq!(
            reopened
                .iter()
                .find(|p| p.id == captured[2])
                .unwrap()
                .regions
                .len(),
            4
        );
        let auto = ProjectPage::import(&input)?;
        let auto_id = auto.id;
        editor.pages.push(auto);
        editor.start_batch_detection_mode(&HashSet::from([auto_id]), true);
        let deadline = Instant::now() + Duration::from_secs(90);
        while editor.batch_detect.running() {
            assert!(Instant::now() < deadline, "guided Detect timed out");
            editor.poll_batch_detection(&context);
            std::thread::sleep(Duration::from_millis(30));
        }
        assert!(matches!(item(&mut editor, 0).state, ItemState::Applied));
        assert_eq!(editor.pages.last().unwrap().regions.len(), 4);
        assert!(!editor.batch_detect.report_open);
        Ok(())
    }
}
