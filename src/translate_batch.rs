use super::{
    Editor,
    batch::choose_pages,
    google::Google,
    google_preferences::{self as prefs, Preferences},
    translate::{CaptureError, Job, PreparedTranslation, Scope, Staged, Target},
};
use eframe::egui;
use std::{collections::HashSet, sync::Arc};
use uuid::Uuid;

#[derive(Default)]
pub(super) struct Batch {
    picker: Option<Picker>,
    queue: Option<Queue>,
    report_open: bool,
    report_pending: bool,
}

struct Picker {
    scope: Scope,
    pages: Option<HashSet<Uuid>>,
}

struct Queue {
    prefs: Preferences,
    scope: Scope,
    guided: bool,
    items: Vec<Item>,
    client: Option<Google>,
    active: Option<(usize, Job)>,
    story_mode_changed: bool,
    review: bool,
    workflow: bool,
}

struct Item {
    page: Uuid,
    label: String,
    target: Option<Arc<Target>>,
    staged: Staged,
    state: State,
}

enum State {
    Waiting,
    Applied { overflow: bool },
    Review(PreparedTranslation),
    Failed(String),
    Stale,
    Skipped(String),
}

impl Item {
    fn retryable(&self) -> bool {
        matches!(self.state, State::Waiting | State::Failed(_))
    }
}

impl Batch {
    pub fn running(&self) -> bool {
        self.queue
            .as_ref()
            .is_some_and(|queue| queue.client.is_some() || queue.active.is_some())
    }

    pub fn can_stop(&self) -> bool {
        self.queue
            .as_ref()
            .is_some_and(|queue| queue.client.is_some())
    }

    pub fn modal_open(&self) -> bool {
        self.picker.is_some() || self.report_open
    }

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
            State::Waiting => Outcome::Waiting,
            State::Review(_) => Outcome::Review,
            State::Applied { .. } => Outcome::Applied,
            State::Failed(error) => Outcome::Failed(error.clone()),
            State::Stale => Outcome::Stale,
            State::Skipped(_) => Outcome::NoInput,
        }
    }

    pub(super) fn open_workflow_review(&mut self) {
        self.report_open = self.queue.is_some();
    }

    pub(super) fn resume_workflow(&mut self, client: Google, retry: bool) {
        if let Some(queue) = &mut self.queue {
            queue.resume(client, retry);
            self.report_open = false;
        }
    }

    pub(super) fn workflow_snapshot(&self) -> Option<crate::workflow_cache::TranslateDraft> {
        use crate::workflow_cache::{TranslateDraft, TranslateItemState};
        let queue = self.queue.as_ref()?;
        let item = queue.items.first()?;
        let target = item.target.as_ref()?;
        let state = match &item.state {
            State::Waiting => TranslateItemState::Waiting,
            State::Applied { overflow } => TranslateItemState::Applied {
                overflow: *overflow,
            },
            State::Review(prepared) => TranslateItemState::Review(Box::new(prepared.to_draft())),
            State::Failed(error) => TranslateItemState::Failed(error.clone()),
            State::Stale => TranslateItemState::Stale,
            State::Skipped(reason) => TranslateItemState::Skipped(reason.clone()),
        };
        Some(TranslateDraft {
            label: item.label.clone(),
            review: queue.review,
            target: target.to_draft(),
            state,
            staged: item.staged.to_draft(),
        })
    }

    pub(super) fn restore_workflow(
        &mut self,
        draft: crate::workflow_cache::TranslateDraft,
        editor: &Editor,
        prefs: Preferences,
    ) -> crate::document::Result<crate::workflow::ResultState> {
        use crate::workflow_cache::TranslateItemState;
        let target = Arc::new(Target::from_draft(draft.target, Arc::clone(&editor.story))?);
        let mut staged = Staged::from_draft(draft.staged)?;
        let owner_matches = editor.workflow_owner_current();
        let target_current = owner_matches && target.is_current(editor);
        let state = match draft.state {
            TranslateItemState::Waiting => {
                if target_current && staged.context_is_current(editor, target.page) {
                    State::Waiting
                } else {
                    staged = Staged::default();
                    State::Stale
                }
            }
            TranslateItemState::Applied { overflow } => State::Applied { overflow },
            TranslateItemState::Review(prepared) => {
                let prepared = PreparedTranslation::from_draft(*prepared)?;
                if owner_matches && prepared.is_current(&target, editor) {
                    State::Review(prepared)
                } else {
                    staged = Staged::default();
                    State::Stale
                }
            }
            TranslateItemState::Failed(error) => {
                if target_current && staged.context_is_current(editor, target.page) {
                    State::Failed(error)
                } else {
                    staged = Staged::default();
                    State::Stale
                }
            }
            TranslateItemState::Stale => State::Stale,
            TranslateItemState::Skipped(reason) => State::Skipped(reason),
        };
        self.queue = Some(Queue {
            prefs,
            scope: Scope::Page,
            guided: target.guided,
            items: vec![Item {
                page: target.page,
                label: draft.label,
                target: Some(target),
                staged,
                state,
            }],
            client: None,
            active: None,
            story_mode_changed: false,
            review: draft.review,
            workflow: true,
        });
        self.report_open = false;
        self.report_pending = false;
        Ok(self.workflow_state())
    }

    pub fn invalidate_story_mode(&mut self) {
        self.stop();
        if let Some(queue) = &mut self.queue {
            queue.story_mode_changed = true;
            for item in &mut queue.items {
                if item.retryable() {
                    item.state = State::Stale;
                    item.staged = Staged::default();
                }
            }
        }
    }

    pub fn stop(&mut self) {
        if !self.running() {
            return;
        }
        if let Some(queue) = &mut self.queue {
            queue.client = None;
            if let Some((_, job)) = &queue.active {
                job.stop();
            } else {
                self.report_pending = !self.report_open;
            }
        }
    }
}

impl Queue {
    fn new(
        editor: &Editor,
        pages: &HashSet<Uuid>,
        scope: Scope,
        prefs: Preferences,
        client: Google,
        guided: bool,
    ) -> Self {
        let items: Vec<_> = editor
            .pages
            .iter()
            .enumerate()
            .filter(|(_, page)| pages.contains(&page.id))
            .map(|(index, page)| {
                let label = format!("หน้า {} · {}", index + 1, page.name);
                let (target, state) = match Target::capture_classified(
                    editor,
                    page.id,
                    scope,
                    prefs.translate_page_image,
                ) {
                    Ok(mut target) => {
                        target.guided = guided;
                        match target.chunks() {
                            Ok(_) => (Some(Arc::new(target)), State::Waiting),
                            Err(error) => (None, State::Failed(error.to_string())),
                        }
                    }
                    Err(CaptureError::NoInput(reason)) => (None, State::Skipped(reason.to_owned())),
                    Err(CaptureError::Failed(error)) => (None, State::Failed(error)),
                };
                Item {
                    page: page.id,
                    label,
                    target,
                    staged: Staged::default(),
                    state,
                }
            })
            .collect();
        let has_waiting = items
            .iter()
            .any(|item| matches!(item.state, State::Waiting));
        Self {
            prefs,
            scope,
            guided,
            items,
            client: has_waiting.then_some(client),
            active: None,
            story_mode_changed: false,
            review: false,
            workflow: false,
        }
    }

    fn resume(&mut self, client: Google, retry: bool) {
        if retry {
            for item in &mut self.items {
                if matches!(item.state, State::Failed(_)) {
                    item.state = State::Waiting;
                }
            }
        }
        self.client = Some(client);
    }

    fn next(&self) -> Option<usize> {
        self.items
            .iter()
            .position(|item| matches!(item.state, State::Waiting))
    }

    fn advance(&mut self, editor: &mut Editor, ctx: &egui::Context) {
        if self.workflow && !editor.workflow_owner_current() {
            if let Some((index, _)) = self.active.take() {
                self.items[index].state = State::Stale;
            }
            for item in &mut self.items {
                if item.retryable() {
                    item.state = State::Stale;
                }
            }
            self.client = None;
            return;
        }
        let edit_in_progress = editor.drag.is_some() || editor.file_operation_running();
        if let Some((index, job)) = &self.active {
            if !editor.pages.iter().any(|page| page.id == job.target.page) {
                self.items[*index].state = State::Stale;
                self.active = None;
                self.client = None;
                return;
            }
            if job.can_stop() && edit_in_progress {
                return;
            }
            let Some(result) = job.poll() else { return };
            let (index, job) = self.active.take().unwrap();
            let item = &mut self.items[index];
            if self.story_mode_changed || !job.is_current(editor) {
                item.state = State::Stale;
                item.staged = Staged::default();
                self.client = None;
                return;
            }
            match result {
                Ok(attempt) if !job.can_stop() => {
                    item.staged = attempt.staged;
                    item.state = State::Waiting;
                }
                Ok(attempt) if attempt.error.is_some() => {
                    item.state = State::Failed(attempt.error.unwrap());
                    item.staged = attempt.staged;
                    self.client = None;
                }
                Ok(attempt) if self.review => {
                    match attempt.finish() {
                        Ok(prepared) => item.state = State::Review(prepared),
                        Err(error) => item.state = State::Failed(error),
                    }
                    self.client = None;
                    return;
                }
                Ok(attempt) => {
                    match attempt.finish().and_then(|outputs| {
                        editor
                            .accept_translation(&job.target, outputs)
                            .map_err(|error| error.to_string())
                    }) {
                        Ok(overflow) => item.state = State::Applied { overflow },
                        Err(error) => {
                            item.state = State::Failed(error);
                            self.client = None;
                        }
                    }
                }
                Err(error) => {
                    item.state = State::Failed(error);
                    self.client = None;
                }
            }
        }
        if edit_in_progress {
            return;
        }
        let Some(client) = &self.client else { return };
        let Some(index) = self.next() else {
            self.client = None;
            return;
        };
        let item = &mut self.items[index];
        if item.target.is_none() {
            match Target::capture_classified(
                editor,
                item.page,
                self.scope,
                self.prefs.translate_page_image,
            ) {
                Ok(mut captured) => {
                    captured.guided = self.guided;
                    item.target = Some(Arc::new(captured));
                }
                Err(CaptureError::NoInput(reason)) => {
                    item.state = State::Skipped(reason.to_owned());
                    return;
                }
                Err(CaptureError::Failed(error)) => {
                    item.state = State::Failed(error);
                    self.client = None;
                    return;
                }
            }
        }
        let target = item
            .target
            .as_ref()
            .expect("retryable items have a captured page");
        if !target.is_current(editor) || !item.staged.context_is_current(editor, target.page) {
            item.state = State::Stale;
            item.staged = Staged::default();
            self.client = None;
            return;
        }
        match target.chunks() {
            Ok(chunks) => {
                self.active = Some((
                    index,
                    Job::launch(
                        editor,
                        ctx,
                        Arc::clone(target),
                        chunks,
                        self.prefs.clone(),
                        client.clone(),
                        std::mem::take(&mut item.staged),
                    ),
                ));
                editor.message(
                    format!(
                        "กำลังแปลคิว {}/{} · {}",
                        index + 1,
                        self.items.len(),
                        self.items[index].label
                    ),
                    false,
                );
            }
            Err(error) => {
                item.state = State::Failed(error.to_string());
                self.client = None;
            }
        }
    }
}

impl Editor {
    pub(super) fn start_guided_translation(
        &mut self,
        ctx: &egui::Context,
        chosen: &HashSet<Uuid>,
        visual: bool,
    ) {
        match prefs::saved_translation() {
            Ok(Some((mut prefs, client))) => {
                prefs.translate_page_image = visual;
                self.translation_batch = Batch {
                    queue: Some(Queue::new(self, chosen, Scope::Page, prefs, client, true)),
                    ..Batch::default()
                };
                ctx.request_repaint();
            }
            Ok(None) => self.open_google_settings(),
            Err(error) => self.message(format!("เริ่มคิวแปลไม่ได้ · {error}"), true),
        }
    }

    pub(super) fn start_workflow_translation(
        &mut self,
        chosen: &HashSet<Uuid>,
        connection: (Preferences, Google),
        review: bool,
    ) {
        let (prefs, client) = connection;
        let mut queue = Queue::new(self, chosen, Scope::Page, prefs, client, true);
        queue.review = review;
        queue.workflow = true;
        self.translation_batch = Batch {
            queue: Some(queue),
            ..Batch::default()
        };
    }

    pub(super) fn accept_workflow_translation(&mut self) {
        let Some(mut queue) = self.translation_batch.queue.take() else {
            return;
        };
        if let Some(item) = queue.items.first_mut()
            && matches!(item.state, State::Review(_))
        {
            let State::Review(prepared) = std::mem::replace(&mut item.state, State::Stale) else {
                unreachable!()
            };
            if let Some(target) = &item.target
                && self.workflow_owner_current()
                && prepared.is_current(target, self)
            {
                item.state = match self.accept_translation(target, prepared) {
                    Ok(overflow) => State::Applied { overflow },
                    Err(error) => State::Failed(error.to_string()),
                };
            }
            self.translation_batch.report_open = false;
        }
        self.translation_batch.queue = Some(queue);
    }

    pub(super) fn translation_batch_menu(&mut self, ui: &mut egui::Ui) {
        ui.menu_button("คิวแปล ▾", |ui| {
            let can_start =
                !self.guided_run_locked() && self.translation_available() && !self.pages.is_empty();
            for (scope, label) in [
                (Scope::Page, "แปลหลายหน้า…"),
                (Scope::Retranslate, "แปลใหม่หลายหน้า…"),
            ] {
                if ui
                    .add_enabled(can_start, egui::Button::new(label))
                    .clicked()
                {
                    self.translation_batch.report_open = false;
                    self.translation_batch.picker = Some(Picker {
                        scope,
                        pages: Some(self.current_page().into_iter().collect()),
                    });
                    ui.close();
                }
            }
            if ui
                .add_enabled(
                    !self.guided_run_locked() && self.translation_batch.queue.is_some(),
                    egui::Button::new("รายงานคิวแปล"),
                )
                .clicked()
            {
                self.translation_batch.report_open = true;
                self.translation_batch.report_pending = false;
                ui.close();
            }
        });
    }

    pub(super) fn poll_translation_batch(&mut self, ctx: &egui::Context) {
        if self.translation_batch.running() {
            let mut queue = self.translation_batch.queue.take().unwrap();
            queue.advance(self, ctx);
            let finished = queue
                .items
                .iter()
                .all(|item| matches!(item.state, State::Applied { .. } | State::Skipped(_)));
            let first_error = queue.items.iter().find_map(|item| match &item.state {
                State::Failed(error) => Some(error.clone()),
                _ => None,
            });
            self.translation_batch.queue = Some(queue);
            if !self.translation_batch.running() {
                self.translation_batch.report_pending =
                    !self.guided_run_locked() && !self.translation_batch.report_open;
                if finished {
                    self.message("คิวแปลสิ้นสุดแล้ว · ตรวจผลแยกหน้าในรายงาน", false);
                } else if let Some(error) = first_error {
                    self.message(format!("คิวแปลหยุดแล้ว · {error}"), true);
                } else {
                    self.message("คิวแปลหยุดแล้ว · ตรวจผลหรือลองใหม่ในรายงาน", false);
                }
            }
        }
        if self.translation_batch.report_pending
            && !self.file_operation_running()
            && !self.translation_batch.modal_open()
            && !self.google_settings.open
            && !self.model_settings.open
            && !self.batch_detect.modal_open()
            && !self.ocr_batch.modal_open()
            && !self.clean_batch.modal_open()
            && self.detection.is_none()
            && self.ocr.is_none()
            && self.recovery.entries.is_none()
        {
            self.translation_batch.report_pending = false;
            self.translation_batch.report_open = true;
        }
    }

    pub(super) fn translation_batch_dialogs(&mut self, ctx: &egui::Context) {
        if self.google_settings.open {
            return;
        }
        if let Some(mut picker) = self.translation_batch.picker.take() {
            let (title, action) = match picker.scope {
                Scope::Retranslate => ("เลือกหน้าที่จะแปลใหม่ · ทับคำแปลเดิม", "ยืนยันและทับคำแปลเดิม"),
                _ => ("เลือกหน้าที่จะแปล · เก็บคำแปลเดิม", "เริ่มแปล"),
            };
            if let Some(chosen) = choose_pages(ctx, title, action, &self.pages, &mut picker.pages) {
                self.cancel_drag();
                self.end_edit();
                match prefs::saved_translation() {
                    Ok(Some((prefs, client))) => {
                        self.translation_batch.queue = Some(Queue::new(
                            self,
                            &chosen,
                            picker.scope,
                            prefs,
                            client,
                            false,
                        ));
                        ctx.request_repaint();
                    }
                    Ok(None) => {
                        picker.pages = Some(chosen);
                        self.translation_batch.picker = Some(picker);
                        self.open_google_settings();
                    }
                    Err(error) => {
                        self.message(format!("เริ่มคิวแปลไม่ได้ · {error}"), true);
                        picker.pages = Some(chosen);
                        self.translation_batch.picker = Some(picker);
                    }
                }
            } else if picker.pages.is_some() {
                self.translation_batch.picker = Some(picker);
            }
        }

        if !self.translation_batch.report_open {
            return;
        }
        let Some(queue) = &self.translation_batch.queue else {
            return;
        };
        let mut close = false;
        let mut retry = false;
        let mut stop = false;
        let mut accept = false;
        let can_accept = queue.client.is_none()
            && queue
                .items
                .iter()
                .any(|item| matches!(item.state, State::Review(_)));
        let retry_available = !self.guided_run_locked()
            && self.translation_available()
            && queue.items.iter().any(Item::retryable);
        let profile_id = queue.prefs.active_profile;
        let profile_name = queue
            .prefs
            .profiles
            .iter()
            .find(|profile| profile.id == profile_id)
            .map(|profile| profile.name.as_str())
            .unwrap_or_default();
        let report =
            egui::Modal::new(egui::Id::unique("translation-batch-report")).show(ctx, |ui| {
                ui.set_width(450.0);
                ui.heading(if queue.scope == Scope::Retranslate {
                    "ผลคิวแปลใหม่"
                } else {
                    "ผลคิวแปลหลายหน้า"
                });
                ui.label(format!("โปรไฟล์ API · {profile_name}"));
                egui::ScrollArea::vertical()
                    .max_height(320.0)
                    .show(ui, |ui| {
                        for (index, item) in queue.items.iter().enumerate() {
                            ui.strong(&item.label);
                            let status = if queue
                                .active
                                .as_ref()
                                .is_some_and(|(active, _)| *active == index)
                            {
                                "กำลังแปล"
                            } else {
                                match &item.state {
                                    State::Waiting => "ยังไม่เสร็จ",
                                    State::Review(_) => "รอตรวจคำแปล",
                                    State::Applied { overflow: false } => "แปลและใช้ผลแล้ว",
                                    State::Applied { overflow: true } => {
                                        "แปลและใช้ผลแล้ว · มีข้อความล้นกรอบ"
                                    }
                                    State::Failed(_) => "ไม่สำเร็จ · ลองใหม่ได้",
                                    State::Skipped(_) => "ข้ามหน้านี้",
                                    State::Stale => "ข้าม · ข้อมูลเปลี่ยนระหว่างคิว",
                                }
                            };
                            ui.label(status);
                            if let State::Review(draft) = &item.state {
                                for line in draft.review_text() {
                                    ui.label(line);
                                }
                            }
                            if let State::Failed(reason) | State::Skipped(reason) = &item.state {
                                ui.label(reason);
                            }
                            ui.separator();
                        }
                    });
                ui.horizontal(|ui| {
                    if can_accept {
                        accept = ui.button("รับผลแปลหน้านี้").clicked();
                    }
                    retry = ui
                        .add_enabled(retry_available, egui::Button::new("ลองเฉพาะหน้าที่ยังไม่สำเร็จ"))
                        .clicked();
                    stop = ui
                        .add_enabled(
                            self.translation_batch.can_stop(),
                            egui::Button::new("หยุดคิวแปล"),
                        )
                        .clicked();
                    close = ui.button("ปิดรายงาน").clicked();
                });
            });
        if stop {
            self.translation_batch.stop();
            ctx.request_repaint();
        }
        if close || report.should_close() {
            self.translation_batch.report_open = false;
        }
        if accept {
            self.accept_workflow_translation();
        }
        if retry {
            let result = prefs::saved_client(profile_id);
            match result {
                Ok(Some(client)) => {
                    self.translation_batch
                        .queue
                        .as_mut()
                        .unwrap()
                        .resume(client, true);
                    self.translation_batch.report_open = false;
                    ctx.request_repaint();
                }
                Ok(None) => {
                    self.message(
                        "โปรไฟล์ Google ของคิวเดิมไม่มีคีย์ · ตั้งค่าโปรไฟล์นั้นแล้วลองอีกครั้ง",
                        true,
                    );
                    self.open_google_settings();
                }
                Err(error) => self.message(format!("ลองคิวแปลใหม่ไม่ได้ · {error}"), true),
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{
        ProjectPage, document,
        google::tests::{mock_key, replay_client, server},
        ocr, project,
    };
    use image::{Rgba, RgbaImage};
    use serde_json::{Value, json};
    use std::{
        thread,
        time::{Duration, Instant},
    };

    fn show(ctx: &egui::Context, editor: &mut Editor, index: usize) -> document::Result<Uuid> {
        let page = &editor.pages[index];
        let id = page.id;
        let artwork = project::load_page(page, None)?;
        editor.show_page(ctx, id, artwork);
        Ok(id)
    }

    fn finish(ctx: &egui::Context, editor: &mut Editor) {
        let deadline = Instant::now() + Duration::from_secs(10);
        while editor.translation_batch.running() {
            assert!(Instant::now() < deadline, "batch did not finish");
            editor.poll_translation_batch(ctx);
            thread::sleep(Duration::from_millis(5));
        }
    }

    #[test]
    fn cancelling_retranslation_picker_creates_no_batch() {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        editor.translation_batch.picker = Some(Picker {
            scope: Scope::Retranslate,
            pages: Some(HashSet::new()),
        });
        ctx.run_ui(egui::RawInput::default(), |_| {
            editor.translation_batch_dialogs(&ctx)
        })
        .textures_delta
        .clear();
        assert!(editor.translation_batch.modal_open());
        ctx.run_ui(
            egui::RawInput {
                events: vec![egui::Event::Key {
                    key: egui::Key::Escape,
                    physical_key: None,
                    pressed: true,
                    repeat: false,
                    modifiers: egui::Modifiers::NONE,
                }],
                ..Default::default()
            },
            |_| editor.translation_batch_dialogs(&ctx),
        )
        .textures_delta
        .clear();
        assert!(!editor.translation_batch.modal_open());
        assert!(editor.translation_batch.queue.is_none());
        assert!(!editor.translation_batch.running());
    }

    #[test]
    fn retranslation_resumes_failed_chunk_and_never_sends_unselected_or_obsolete_pages()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        prefs.translate_page_image = true;
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("queue.png");
        RgbaImage::from_pixel(240, 180, Rgba([240, 240, 240, 255])).save(&input)?;
        for _ in 0..4 {
            editor.pages.push(ProjectPage::import(&input)?);
        }
        for (index, name) in ["first", "retry", "excluded", "stale"]
            .into_iter()
            .enumerate()
        {
            show(&ctx, &mut editor, index)?;
            let count = if index == 1 { 65 } else { 1 };
            for frame in 0..count {
                editor.add_region([15, 20, 190, 95]);
                editor.regions[frame].source = format!("{name} {frame}");
            }
            editor.select_region(editor.regions[0].id, false);
            editor.add_linked_lettering();
            editor.lettering[0].text = format!("Old {name}");
            editor.lettering[0].fill_color = [22, 60, 88, 255];
            editor.lettering[0].outline = 1.0;
            editor.remember_edits();
        }
        let first = editor.pages[0].id;
        let retry = editor.pages[1].id;
        let stale = editor.pages[3].id;
        let excluded = editor.pages[2].lettering.clone();
        let old_first = editor.pages[0].lettering[0].clone();
        let old_retry = editor.pages[1].lettering.clone();
        let owner = crate::story::Story {
            notes: "ใช้ชื่อที่กำหนดในคลังคำศัพท์".into(),
            glossary: "Robin → โรบิน".into(),
            ..Default::default()
        };
        editor.edit_story(owner.clone());
        editor.end_edit();
        let make_response = |headers: &str,
                             body: &[u8],
                             first: &str,
                             writable: usize,
                             fail|
         -> (u16, String) {
            mock_key(headers);
            let request: Value = serde_json::from_slice(body).unwrap();
            assert_eq!(request["model"], "gemini-3.8-flash");
            assert_eq!(
                crate::google::tests::owner_reference(&request),
                json!({"notes":"ใช้ชื่อที่กำหนดในคลังคำศัพท์","glossary":"Robin → โรบิน"}),
            );
            let automatic = crate::google::tests::automatic_reference(&request).unwrap();
            let summary = automatic["summary"].as_str().unwrap();
            let neighboring = automatic["neighboringDialogue"].as_str().unwrap();
            assert_eq!(
                request["response_format"]["schema"]["required"],
                json!(["translations", "memory"])
            );
            if first == "first 0" {
                assert!(summary.is_empty() && neighboring.is_empty());
            } else {
                assert!(summary.contains("เหตุการณ์หน้าแรก"));
                assert!(neighboring.contains("first 0 → แปล first 0"));
                assert_eq!(summary.contains("เหตุการณ์ต้นหน้าสอง"), first == "retry 64");
            }
            let parts = request["input"].as_array().unwrap();
            assert_eq!(parts[3]["mime_type"], "image/png");
            let input: Value = serde_json::from_str(parts[0]["text"].as_str().unwrap()).unwrap();
            let layout = parts[1]["text"]
                .as_str()
                .unwrap()
                .split_once(": ")
                .unwrap()
                .1;
            let locations: Value = serde_json::from_str(layout).unwrap();
            assert_eq!(
                locations.as_array().unwrap().len(),
                if first == "first 0" { 1 } else { 65 }
            );
            let frames = input["frames"].as_array().unwrap();
            let writing: Vec<_> = frames
                .iter()
                .filter(|frame| frame["translate"] == true)
                .collect();
            assert_eq!(writing.len(), writable);
            assert_eq!(writing[0]["source"], first);
            if let Some(name) = first.strip_suffix(" 0") {
                assert_eq!(writing[0]["existingTranslation"], format!("Old {name}"));
            }
            if fail {
                return (403, r#"{"error":"simulated second chunk failure"}"#.into());
            }
            let translations: Vec<_> = writing.into_iter().map(|frame| {
                json!({"id": frame["id"], "text": format!("แปล {}", frame["source"].as_str().unwrap())})
            }).collect();
            let memory = match first {
                "first 0" => json!({"summary":"เหตุการณ์หน้าแรก","terms":[]}),
                "retry 0" => {
                    json!({"summary":"เหตุการณ์ต้นหน้าสอง","terms":[{"source":"retry","translation":"ลองใหม่"}]})
                }
                _ => {
                    assert_eq!(
                        automatic["terms"],
                        json!([{"source":"retry","translation":"ลองใหม่"}])
                    );
                    json!({"summary":"เหตุการณ์ท้ายหน้าสอง","terms":[{"source":"RETRY","translation":"คำใหม่"}]})
                }
            };
            let text = json!({"translations":translations,"memory":memory}).to_string();
            (
                200,
                json!({"status":"completed","steps":[{"type":"model_output",
                "content":[{"type":"text","text":text}]}]})
                .to_string(),
            )
        };
        let (base, handle) = server(vec![
            Box::new(move |headers, body| make_response(headers, body, "first 0", 1, false)),
            Box::new(move |headers, body| make_response(headers, body, "retry 0", 64, false)),
            Box::new(move |headers, body| make_response(headers, body, "retry 64", 1, true)),
            Box::new(move |headers, body| make_response(headers, body, "retry 64", 1, false)),
        ])?;

        editor.translation_batch.queue = Some(Queue::new(
            &editor,
            &HashSet::from([stale, retry, first]),
            Scope::Retranslate,
            prefs,
            replay_client(&base)?,
            false,
        ));
        finish(&ctx, &mut editor);
        let queue = editor.translation_batch.queue.as_ref().unwrap();
        assert!(matches!(queue.items[0].state, State::Applied { .. }));
        assert!(
            matches!(&queue.items[1].state, State::Failed(reason) if reason.contains("ชุด 2/2"))
        );
        assert!(matches!(queue.items[2].state, State::Waiting));
        let mut expected_first = old_first.clone();
        expected_first.text = "แปล first 0".into();
        assert_eq!(
            editor.pages[0].lettering.as_slice(),
            std::slice::from_ref(&expected_first)
        );
        assert_eq!(editor.pages[1].lettering, old_retry);
        assert!(!editor.story.memories.contains_key(&retry));
        assert_eq!(editor.pages[2].lettering, excluded);
        editor.regions[0].source = "Edited while queued".into();
        editor.edit_story(crate::story::Story {
            notes: "ใช้กับงานแปลรอบถัดไป".into(),
            glossary: "Robin → โรบิ้น".into(),
            ..Default::default()
        });

        editor
            .translation_batch
            .queue
            .as_mut()
            .unwrap()
            .resume(replay_client(&base)?, true);
        finish(&ctx, &mut editor);
        handle.join().unwrap();
        let queue = editor.translation_batch.queue.as_ref().unwrap();
        assert!(matches!(queue.items[1].state, State::Applied { .. }));
        assert!(matches!(queue.items[2].state, State::Stale));
        assert!(queue.next().is_none());
        assert_eq!(editor.lettering[0].text, "Old stale");
        assert_eq!(editor.story.glossary, "Robin → โรบิ้น");
        assert_eq!(editor.pages[2].lettering, excluded);
        assert_eq!(
            editor.pages[0].lettering.as_slice(),
            std::slice::from_ref(&expected_first)
        );
        assert_eq!(editor.pages[1].lettering.len(), 65);
        assert_eq!(editor.pages[1].lettering[0].text, "แปล retry 0");
        assert_eq!(editor.pages[1].lettering[64].text, "แปล retry 64");
        assert_eq!(editor.pages[1].lettering[0].id, old_retry[0].id);
        assert_eq!(
            editor.pages[1].lettering[0].fill_color,
            old_retry[0].fill_color
        );
        let first_record = editor.story.memories[&first].clone();
        let record = editor.story.memories[&retry].clone();
        assert_eq!(record.memory.summary, "เหตุการณ์ต้นหน้าสอง\n\nเหตุการณ์ท้ายหน้าสอง");
        assert_eq!(record.memory.terms[0].translation, "ลองใหม่");
        assert_eq!(record.memory.terms.len(), 1);
        assert_eq!(
            record.source_stamp,
            crate::story::source_stamp(&editor, retry)
        );

        let language = crate::google::Language::Thai;
        let pinned = crate::story::Reference::capture(&editor, retry, &owner, language);
        assert!(pinned.automatic.summary.contains("เหตุการณ์หน้าแรก"));
        let fresh = crate::story::Reference::capture(&editor, retry, &editor.story, language);
        assert!(fresh.automatic.summary.is_empty());
        assert!(fresh.automatic.neighboring_dialogue.contains("first 0"));
        let old = std::mem::replace(
            &mut editor.pages[0].regions[0].source,
            "Edited first source".into(),
        );
        assert!(!pinned.is_current(&editor, retry));
        let changed = crate::story::Reference::capture(&editor, retry, &owner, language);
        assert!(changed.automatic.summary.is_empty());
        assert!(
            changed
                .automatic
                .neighboring_dialogue
                .contains("Edited first source")
        );
        editor.pages[0].regions[0].source = old;
        assert!(pinned.is_current(&editor, retry));
        let target = Target::capture(&editor, retry, Scope::Retranslate, false)?;
        assert!(target.is_current(&editor));
        assert!(pinned.is_current(&editor, retry));
        let previous = std::mem::replace(
            &mut editor.pages[0].lettering[0].text,
            "Edited first translation".into(),
        );
        assert!(target.is_current(&editor));
        assert!(!pinned.is_current(&editor, retry));
        editor.pages[0].lettering[0].text = previous;
        editor.pages.swap(0, 1);
        assert!(!target.is_current(&editor));
        assert!(!pinned.is_current(&editor, retry));
        editor.pages.swap(0, 1);
        assert!(pinned.is_current(&editor, retry));

        show(&ctx, &mut editor, 1)?;
        editor.undo();
        assert_eq!(editor.lettering, old_retry);
        assert!(!editor.story.memories.contains_key(&retry));
        assert_eq!(editor.story.memories[&first], first_record);
        assert_eq!(editor.story.glossary, "Robin → โรบิ้น");
        assert_eq!(editor.pages[0].lettering, [expected_first]);
        editor.redo();
        assert_eq!(editor.lettering.len(), 65);
        editor.remember_edits();
        let output = directory.path().join("queue.mzk");
        editor.edit_story(crate::story::Story {
            accumulate: false,
            ..editor.story.as_ref().clone()
        });
        editor.end_edit();
        assert!(!editor.story.accumulate);
        assert_eq!(editor.story.memories[&retry], record);
        editor.undo();
        assert!(editor.story.accumulate);
        editor.redo();
        assert!(!editor.story.accumulate);
        editor.remove_story_memory(first);
        assert!(!editor.story.memories.contains_key(&first));
        assert_eq!(editor.story.memories[&retry], record);
        editor.undo();
        assert_eq!(editor.story.memories[&first], first_record);
        project::save_new(
            &output,
            &editor.pages,
            (ocr::Reader::default(), &editor.story),
            None,
        )?;
        let (pages, metadata) = project::open(&output)?;
        assert!(!metadata.story.accumulate);
        assert_eq!(metadata.story.memories[&first], first_record);
        assert_eq!(metadata.story.memories[&retry], record);
        assert_eq!(pages[1].lettering[64].text, "แปล retry 64");
        assert_eq!(pages[2].lettering, excluded);
        assert_eq!(pages[3].regions[0].source, "Edited while queued");
        Ok(())
    }

    #[test]
    #[ignore = "requires .env GOOGLE_API_KEY, MOXZK_LIVE_TEST_IMAGE, and MOXZK_RUST_DETECT_WORKER"]
    fn live_google_translation_flow_from_env() -> crate::document::Result<()> {
        let env_text = std::fs::read_to_string(".env")?;
        let mut env_map = std::collections::HashMap::new();
        for line in env_text.lines() {
            let line = line.trim();
            if line.is_empty() || line.starts_with('#') {
                continue;
            }
            if let Some((k, v)) = line.split_once('=') {
                env_map.insert(
                    k.trim().to_owned(),
                    v.trim().trim_matches('"').trim_matches('\'').to_owned(),
                );
            }
        }
        let key = env_map
            .get("GOOGLE_API_KEY")
            .filter(|k| !k.is_empty())
            .ok_or("GOOGLE_API_KEY missing in .env")?
            .clone();
        let image_path = std::path::PathBuf::from(
            std::env::var("MOXZK_LIVE_TEST_IMAGE").map_err(|_| "MOXZK_LIVE_TEST_IMAGE not set")?,
        );
        let model = env_map
            .get("GOOGLE_MODEL")
            .filter(|m| !m.is_empty())
            .cloned()
            .unwrap_or_else(|| "gemini-3.5-flash-lite".to_owned());
        let thinking = env_map
            .get("GOOGLE_THINKING")
            .filter(|t| !t.is_empty())
            .cloned()
            .unwrap_or_else(|| "low".to_owned());

        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let mut page = ProjectPage::import(&image_path)?;
        let prepared = project::load_page(&page, None)?;
        let (width, height) = prepared.artwork.pixels.dimensions();
        let original = project::original_bytes(&page, None)?;
        let cancel = std::sync::atomic::AtomicBool::new(false);

        // 1. Real Detect on the uploaded image
        let req = crate::detect::Request::new(width, height, Vec::new());
        let candidates = crate::detect::run(&req, &original, &cancel)?;
        println!("LIVE FLOW: Detect returned {} regions", candidates.len());
        assert!(!candidates.is_empty(), "Detect returned 0 regions");
        for cand in candidates {
            page.regions.push(crate::document::SourceRegion {
                id: Uuid::new_v4(),
                x: cand.bounds.x,
                y: cand.bounds.y,
                width: cand.bounds.width,
                height: cand.bounds.height,
                source: String::new(),
                lettering_id: None,
                detection: Some(cand.detection),
            });
        }

        // 2. Real Local Japanese OCR on detected regions
        let mut readable = 0usize;
        for region in &mut page.regions {
            if let Ok(Some(crate::ocr::Outcome::Draft(draft))) = crate::ocr::run(
                width,
                height,
                region,
                crate::ocr::Reader::Japanese,
                &original,
                &cancel,
            ) {
                region.source = draft.text.trim().to_owned();
                if !region.source.is_empty() {
                    readable += 1;
                }
            }
        }
        println!(
            "LIVE FLOW: Japanese OCR read {}/{} non-empty regions",
            readable,
            page.regions.len()
        );
        for (i, r) in page.regions.iter().enumerate() {
            println!("  region[{}]: {:?}", i, r.source);
        }
        assert!(readable > 0, "OCR produced no readable text");

        let page_id = page.id;
        editor.pages.push(page);
        editor.show_page(&ctx, page_id, prepared);

        // 3. Real Google Translate Queue through Editor::poll_translation_batch
        let mut prefs = Preferences::default();
        prefs.model = model.clone();
        prefs.thinking = thinking.clone();
        prefs.language = crate::google::Language::Thai;
        prefs.translate_page_image = false;
        let client = crate::google::Google::new(&key)?;
        let chosen = HashSet::from([page_id]);
        editor.translation_batch.queue = Some(Queue::new(
            &editor,
            &chosen,
            Scope::Page,
            prefs,
            client,
            false,
        ));
        let deadline = Instant::now() + Duration::from_secs(90);
        while editor.translation_batch.running() {
            assert!(
                Instant::now() < deadline,
                "Live translation queue timed out"
            );
            editor.poll_translation_batch(&ctx);
            std::thread::sleep(Duration::from_millis(50));
        }
        let queue = editor.translation_batch.queue.as_ref().unwrap();
        let state = &queue.items[0].state;
        println!(
            "LIVE FLOW ({model} / {thinking}) status: {:?}",
            editor.status
        );
        match state {
            State::Applied { overflow } => {
                println!(
                    "LIVE FLOW SUCCESS: {} lettering frames created (overflow={})",
                    editor.lettering.len(),
                    overflow
                );
                for (i, frame) in editor.lettering.iter().enumerate() {
                    println!("  lettering[{}]: {:?}", i, frame.text);
                }
                assert!(!editor.lettering.is_empty());
            }
            State::Failed(err) => {
                panic!("LIVE FLOW FAILED with error: {err}");
            }
            State::Skipped(reason) => {
                panic!("LIVE FLOW SKIPPED: {reason}");
            }
            _ => {
                panic!("LIVE FLOW ended in non-terminal state");
            }
        }
        Ok(())
    }
}
