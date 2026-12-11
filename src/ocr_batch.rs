use super::{
    Editor, SourceRegion, background,
    batch::{Active, choose_pages},
    document,
    google::Google,
    google_ocr::{self, GroupRead},
    google_preferences::{self as prefs, Preferences},
    launch_ocr, ocr, project, same_ocr_target, take_result, texture,
};
use eframe::egui;
use std::{
    collections::{HashMap, HashSet},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Receiver,
    },
};
use uuid::Uuid;

const MAX_BATCH: usize = 256;

fn workflow_preview(mut draft: ocr::Draft, workflow: bool) -> ocr::Draft {
    const EDGE: u32 = 384;
    let (width, height) = draft.preview.dimensions();
    let longest = width.max(height);
    if workflow && longest > EDGE {
        draft.preview = image::imageops::resize(
            &draft.preview,
            (width * EDGE / longest).max(1),
            (height * EDGE / longest).max(1),
            image::imageops::FilterType::Triangle,
        );
    }
    draft
}

#[derive(Default)]
pub(super) struct OcrBatch {
    chosen: Option<HashSet<Uuid>>,
    items: Vec<Item>,
    reader: ocr::Reader,
    advancing: bool,
    automatic: bool,
    workflow: bool,
    automatic_pending: bool,
    active: Option<Active<Option<ocr::Outcome>>>,
    cloud: Option<CloudRun>,
    cloud_active: Option<CloudActive>,
    switch_confirm: bool,
    report_open: bool,
    report_pending: bool,
    review: usize,
    preview: Option<(usize, egui::TextureHandle)>,
}

struct CloudRun {
    prefs: Preferences,
    client: Option<Google>,
}

struct CloudActive {
    indices: Vec<usize>,
    result: Receiver<std::result::Result<GroupRead, String>>,
    cancel: Arc<AtomicBool>,
}

impl Drop for CloudActive {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Relaxed);
    }
}

struct Item {
    page: Uuid,
    region: SourceRegion,
    label: String,
    state: State,
    draft_edited: bool,
}

enum State {
    Waiting,
    Review(ocr::Draft),
    Applied(ocr::Draft),
    Automatic(String),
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
            State::Automatic(ref text) if text.is_empty() => "อ่านไม่ได้ · เก็บต้นฉบับเดิม",
            State::Automatic(_) => "ใช้ต้นฉบับแล้ว",
            State::Failed(_) => "ไม่สำเร็จ",
            State::Stale(_) => "ข้าม · ข้อมูลเปลี่ยน",
        }
    }

    fn unread_draft(&self) -> bool {
        !self.draft_edited
            && matches!(&self.state, State::Review(draft) if draft.text.trim().is_empty())
    }

    fn retryable(&self) -> bool {
        matches!(self.state, State::Waiting | State::Failed(_))
    }

    fn acceptable(&self) -> bool {
        matches!(&self.state, State::Review(draft)
            if !draft.text.trim().is_empty() && document::valid_source_text(draft.text.trim()))
    }
}

impl OcrBatch {
    pub(super) fn running(&self) -> bool {
        self.advancing || self.active.is_some() || self.cloud_active.is_some()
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
        self.automatic_pending = false;
        if let Some(active) = &self.active {
            active.cancel.store(true, Ordering::Relaxed);
        }
        if let Some(active) = &self.cloud_active {
            active.cancel.store(true, Ordering::Relaxed);
        }
        if let Some(cloud) = &mut self.cloud {
            cloud.client = None;
        }
    }

    pub(super) fn close_workflow_report(&mut self) {
        self.report_open = false;
    }

    pub(super) fn workflow_state(&self) -> crate::workflow::ResultState {
        use crate::workflow::ResultState as Outcome;
        if self.running() || self.automatic_pending {
            return Outcome::Working;
        }
        if self.items.iter().any(Item::acceptable) {
            return Outcome::Review;
        }
        if let Some(error) = self.items.iter().find_map(|item| match &item.state {
            State::Failed(error) => Some(error.clone()),
            _ => None,
        }) {
            return Outcome::Failed(error);
        }
        if self
            .items
            .iter()
            .any(|item| matches!(item.state, State::Waiting))
        {
            return Outcome::Waiting;
        }
        if self.items.iter().any(|item| {
            matches!(item.state, State::Applied(_))
                || matches!(&item.state, State::Automatic(text) if !text.is_empty())
        }) {
            Outcome::Applied
        } else if self
            .items
            .iter()
            .any(|item| matches!(item.state, State::Stale(_)))
        {
            Outcome::Stale
        } else {
            Outcome::NoInput
        }
    }

    pub(super) fn workflow_review_bytes(&self) -> usize {
        self.items
            .iter()
            .filter_map(|item| match &item.state {
                State::Review(draft) | State::Applied(draft) | State::Stale(Some(draft)) => {
                    Some(draft.preview.as_raw().len() + draft.text.len())
                }
                _ => None,
            })
            .sum()
    }

    pub(super) fn resume_workflow(&mut self, client: Option<Google>, retry: bool) {
        if let Some(cloud) = &mut self.cloud {
            cloud.client = client;
        }
        if retry {
            self.retry();
        } else {
            self.advancing = true;
            self.report_open = false;
        }
    }

    pub(super) fn workflow_snapshot(
        &self,
        cache: &crate::workflow_cache::Cache,
    ) -> document::Result<Option<crate::workflow_cache::ReadDraft>> {
        use crate::workflow_cache::{ReadDraft, ReadItemDraft, ReadItemState};
        if self.items.is_empty() {
            return Ok(None);
        }
        let mut items = Vec::with_capacity(self.items.len());
        for item in &self.items {
            let state = match &item.state {
                State::Waiting => ReadItemState::Waiting,
                State::Review(draft) => ReadItemState::Review {
                    text: draft.text.clone(),
                    language: draft.language.clone(),
                    preview_blob: cache.put_rgba_png(&draft.preview)?,
                },
                State::Applied(draft) => ReadItemState::Applied {
                    text: draft.text.clone(),
                    language: draft.language.clone(),
                    preview_blob: cache.put_rgba_png(&draft.preview)?,
                },
                State::Automatic(text) => ReadItemState::Automatic(text.clone()),
                State::Failed(error) => ReadItemState::Failed(error.clone()),
                State::Stale(_) => ReadItemState::Stale,
            };
            items.push(ReadItemDraft {
                page: item.page,
                region: item.region.clone(),
                label: item.label.clone(),
                draft_edited: item.draft_edited,
                state,
            });
        }
        Ok(Some(ReadDraft {
            reader: self.reader,
            automatic: self.automatic,
            items,
            review: self.review,
        }))
    }

    pub(super) fn restore_workflow(
        &mut self,
        draft: crate::workflow_cache::ReadDraft,
        cache: &crate::workflow_cache::Cache,
        editor: &Editor,
        prefs: Option<Preferences>,
    ) -> document::Result<crate::workflow::ResultState> {
        use crate::workflow_cache::ReadItemState;
        if draft.items.len() > MAX_BATCH {
            return Err("จำนวนรายการอ่านต้นฉบับในแคชเกินกำหนด".into());
        }
        let mut items = Vec::with_capacity(draft.items.len());
        for entry in draft.items {
            let current = editor.page_regions(entry.page).is_some_and(|regions| {
                regions
                    .iter()
                    .find(|region| region.id == entry.region.id)
                    .is_some_and(|live| same_ocr_target(live, &entry.region))
            });
            let state = match entry.state {
                ReadItemState::Waiting => {
                    if current {
                        State::Waiting
                    } else {
                        State::Stale(None)
                    }
                }
                ReadItemState::Review {
                    text,
                    language,
                    preview_blob,
                } => {
                    if !document::valid_source_text(&text) {
                        return Err("ข้อความต้นฉบับในแคชเกินขอบเขต".into());
                    }
                    let preview = cache.read_rgba_png(&preview_blob)?;
                    let restored = ocr::Draft {
                        text,
                        language,
                        preview,
                    };
                    if current {
                        State::Review(restored)
                    } else {
                        State::Stale(Some(restored))
                    }
                }
                ReadItemState::Applied {
                    text,
                    language,
                    preview_blob,
                } => {
                    let preview = cache.read_rgba_png(&preview_blob)?;
                    State::Applied(ocr::Draft {
                        text,
                        language,
                        preview,
                    })
                }
                ReadItemState::Automatic(text) => State::Automatic(text),
                ReadItemState::Failed(error) => {
                    if current {
                        State::Failed(error)
                    } else {
                        State::Stale(None)
                    }
                }
                ReadItemState::Stale => State::Stale(None),
            };
            items.push(Item {
                page: entry.page,
                region: entry.region,
                label: entry.label,
                state,
                draft_edited: entry.draft_edited,
            });
        }
        let review = draft.review.min(items.len().saturating_sub(1));
        *self = Self {
            chosen: None,
            items,
            reader: draft.reader,
            advancing: false,
            automatic: draft.automatic,
            workflow: true,
            automatic_pending: false,
            active: None,
            cloud: (draft.reader == ocr::Reader::Google)
                .then(|| {
                    prefs.map(|prefs| CloudRun {
                        prefs,
                        client: None,
                    })
                })
                .flatten(),
            cloud_active: None,
            switch_confirm: false,
            report_open: false,
            report_pending: false,
            review,
            preview: None,
        };
        Ok(self.workflow_state())
    }

    fn use_google_for_remaining(&mut self, prefs: Preferences, client: Google) {
        for item in &mut self.items {
            if item.unread_draft() {
                item.state = State::Waiting;
            }
        }
        self.cloud = Some(CloudRun {
            prefs,
            client: Some(client),
        });
        self.reader = ocr::Reader::Google;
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
            && !self.google_settings.open
            && !self.batch_detect.running()
            && !self.clean_batch.running()
            && self.detection.is_none()
            && self.ocr.is_none()
            && self.drag.is_none()
    }

    fn start_ocr_batch(&mut self, chosen: &HashSet<Uuid>) {
        if self.guided_run_locked() {
            return;
        }
        self.start_ocr_batch_mode(chosen, self.reader, None);
    }

    pub(super) fn start_guided_ocr(
        &mut self,
        chosen: &HashSet<Uuid>,
        reader: ocr::Reader,
        overview: bool,
    ) {
        self.start_ocr_batch_mode(chosen, reader, Some(overview));
    }

    fn start_ocr_batch_mode(
        &mut self,
        chosen: &HashSet<Uuid>,
        reader: ocr::Reader,
        automatic_overview: Option<bool>,
    ) {
        if chosen.is_empty() || !self.ocr_batch_slot_free() || self.ocr_batch.running() {
            return;
        }
        let cloud = if reader == ocr::Reader::Google {
            match prefs::saved_reading() {
                Ok(Some((mut prefs, client))) => {
                    if let Some(overview) = automatic_overview {
                        prefs.read_overview = overview;
                    }
                    Some((prefs, client))
                }
                Ok(None) => {
                    if automatic_overview.is_none() {
                        self.ocr_batch.chosen = Some(chosen.clone());
                    }
                    self.open_google_settings();
                    return;
                }
                Err(error) => {
                    if automatic_overview.is_none() {
                        self.ocr_batch.chosen = Some(chosen.clone());
                    }
                    self.message(format!("เริ่มคิวอ่านด้วย Google ไม่ได้ · {error}"), true);
                    return;
                }
            }
        } else {
            None
        };
        self.start_ocr_batch_using(chosen, reader, cloud, automatic_overview.is_some());
    }

    fn start_ocr_batch_using(
        &mut self,
        chosen: &HashSet<Uuid>,
        reader: ocr::Reader,
        cloud: Option<(Preferences, Google)>,
        automatic: bool,
    ) {
        self.start_ocr_batch_configured(chosen, reader, cloud, automatic, false);
    }

    pub(super) fn start_ocr_batch_configured(
        &mut self,
        chosen: &HashSet<Uuid>,
        reader: ocr::Reader,
        cloud: Option<(Preferences, Google)>,
        automatic: bool,
        workflow: bool,
    ) {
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
                    .filter(|(_, region)| {
                        region.source.trim().is_empty()
                            && (!(automatic || workflow)
                                || region.detection.as_ref().is_none_or(|info| {
                                    info.kind != document::RegionKind::BackgroundText
                                }))
                    })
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
                        draft_edited: false,
                    })
            })
            .take(if automatic || workflow {
                usize::MAX
            } else {
                MAX_BATCH
            })
            .collect();
        if items.is_empty() {
            if workflow {
                self.ocr_batch = OcrBatch::default();
            }
            self.message("ไม่มีกรอบต้นฉบับว่างในหน้าที่เลือก", false);
            return;
        }
        self.ocr_batch = OcrBatch {
            items,
            reader,
            automatic,
            workflow,
            cloud: cloud.map(|(prefs, client)| CloudRun {
                prefs,
                client: Some(client),
            }),
            advancing: true,
            report_pending: true,
            ..OcrBatch::default()
        };
        self.message(format!("เริ่มคิวอ่านต้นฉบับ · {}", reader.label()), false);
    }

    fn retry_ocr_batch(&mut self, switch_to_google: bool) {
        if self.guided_run_locked() {
            return;
        }
        if self.ocr_batch.running() || !self.ocr_batch_slot_free() {
            return;
        }
        if switch_to_google {
            match prefs::saved_reading() {
                Ok(Some((prefs, client))) => {
                    self.ocr_batch.use_google_for_remaining(prefs, client);
                }
                Ok(None) => {
                    self.open_google_settings();
                    return;
                }
                Err(error) => {
                    self.message(format!("เริ่มอ่านงานที่เหลือด้วย Google ไม่ได้ · {error}"), true);
                    return;
                }
            }
        } else if let Some(cloud) = &mut self.ocr_batch.cloud {
            match prefs::saved_client(cloud.prefs.active_profile) {
                Ok(Some(client)) => cloud.client = Some(client),
                Ok(None) => {
                    self.message("ใส่คีย์ให้โปรไฟล์ Google ของคิวเดิมก่อนลองใหม่", true);
                    self.open_google_settings();
                    return;
                }
                Err(error) => {
                    self.message(format!("ลองคิวอ่านด้วย Google ใหม่ไม่ได้ · {error}"), true);
                    return;
                }
            }
        }
        self.ocr_batch.switch_confirm = false;
        self.ocr_batch.retry();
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
            if matches!(
                item.state,
                State::Applied(_) | State::Automatic(_) | State::Stale(_)
            ) {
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
        if let Some(active) = &self.ocr_batch.cloud_active
            && active
                .indices
                .iter()
                .any(|&index| matches!(self.ocr_batch.items[index].state, State::Stale(_)))
        {
            active.cancel.store(true, Ordering::Relaxed);
        }
    }

    pub(super) fn poll_ocr_batch(&mut self, ctx: &egui::Context) {
        if !self.ocr_batch.running()
            && !self.ocr_batch.report_pending
            && !self.ocr_batch.report_open
        {
            return;
        }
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
            let received =
                !matches!(item.state, State::Stale(_)) && !active.cancel.load(Ordering::Relaxed);
            if received {
                item.state = match result {
                    Ok(Some(ocr::Outcome::Draft(draft))) => {
                        State::Review(workflow_preview(draft, self.ocr_batch.workflow))
                    }
                    Ok(Some(ocr::Outcome::OneOcrSetupRequired(error))) => {
                        self.ocr_batch.advancing = false;
                        State::Failed(error)
                    }
                    Ok(None) => State::Failed("ตัวอ่านไม่ส่งผลกลับ".into()),
                    Err(error) => State::Failed(error),
                };
            }
            self.ocr_batch.active = None;
            self.ocr_batch.automatic_pending |= received && self.ocr_batch.automatic;
        }
        let cloud_received = self
            .ocr_batch
            .cloud_active
            .as_ref()
            .is_some_and(|active| !active.cancel.load(Ordering::Relaxed));
        if !self.finish_cloud_group() {
            return;
        }
        self.ocr_batch.automatic_pending |= cloud_received && self.ocr_batch.automatic;
        if self.ocr_batch.automatic_pending {
            if !available {
                return;
            }
            self.ocr_batch.automatic_pending = false;
            self.apply_automatic_reads();
        }
        if self.ocr_batch.advancing {
            if let Some(index) = self
                .ocr_batch
                .items
                .iter()
                .position(|item| matches!(item.state, State::Waiting))
            {
                if available {
                    if self.ocr_batch.cloud.is_some() {
                        self.start_cloud_group(ctx, index);
                        return;
                    }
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
            if let Some(cloud) = &mut self.ocr_batch.cloud {
                cloud.client = None;
            }
        }
        if self.ocr_batch.report_pending && can_show {
            self.ocr_batch.report_pending = false;
            if self.guided_run_locked() {
                return;
            }
            if self.ocr_batch.automatic {
                let accepted = self
                    .ocr_batch
                    .items
                    .iter()
                    .filter(
                        |item| matches!(&item.state, State::Automatic(text) if !text.is_empty()),
                    )
                    .count();
                let total = self.ocr_batch.items.len();
                self.message(
                    format!("อ่านต้นฉบับเสร็จ · ใช้ผล {accepted}/{total} กรอบ"),
                    false,
                );
                return;
            }
            if !self.ocr_batch.report_open {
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
            }
            self.ocr_batch.report_open = true;
            self.message("ตรวจข้อความก่อนยืนยันต้นฉบับ", false);
        }
    }

    fn start_cloud_group(&mut self, ctx: &egui::Context, first: usize) {
        let cloud = self
            .ocr_batch
            .cloud
            .as_ref()
            .expect("Google queue configured");
        let Some(client) = cloud.client.clone() else {
            self.ocr_batch.advancing = false;
            return;
        };
        let prefs = cloud.prefs.clone();
        let page_id = self.ocr_batch.items[first].page;
        let indices: Vec<_> = self
            .ocr_batch
            .items
            .iter()
            .enumerate()
            .skip(first)
            .take_while(|(_, item)| item.page == page_id)
            .filter_map(|(index, item)| matches!(item.state, State::Waiting).then_some(index))
            .take(usize::from(prefs.crops_per_request))
            .collect();
        let regions: Vec<_> = indices
            .iter()
            .map(|&index| self.ocr_batch.items[index].region.clone())
            .collect();
        let page = self
            .pages
            .iter()
            .find(|page| page.id == page_id)
            .expect("checked page")
            .clone();
        let cached = self
            .page
            .as_ref()
            .filter(|view| view.id == page_id)
            .map(|view| Arc::clone(&view.artwork));
        let saved = self.artwork_source().cloned();
        let cancel = Arc::new(AtomicBool::new(false));
        let token = Arc::clone(&cancel);
        let result = background(ctx, move || {
            let artwork = match cached {
                Some(artwork) => artwork,
                None => Arc::new(project::load_artwork(&page, saved.as_ref())?),
            };
            let runtime = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .build()?;
            runtime.block_on(google_ocr::read_group(
                &artwork, &regions, &prefs, &client, &token,
            ))
        });
        self.message(
            format!(
                "กำลังอ่านด้วย Google · {} กรอบ · {}",
                indices.len(),
                self.ocr_batch.items[first].label
            ),
            false,
        );
        self.ocr_batch.cloud_active = Some(CloudActive {
            indices,
            result,
            cancel,
        });
    }

    fn finish_cloud_group(&mut self) -> bool {
        let Some(active) = &self.ocr_batch.cloud_active else {
            return true;
        };
        let Some(result) = take_result(&active.result) else {
            return false;
        };
        let active = self.ocr_batch.cloud_active.take().unwrap();
        let mut pause = false;
        match result {
            Ok(group) => {
                for (id, draft) in group.items {
                    if let Some(index) = active
                        .indices
                        .iter()
                        .copied()
                        .find(|&index| self.ocr_batch.items[index].region.id == id)
                        && matches!(self.ocr_batch.items[index].state, State::Waiting)
                    {
                        self.ocr_batch.items[index].state = match draft {
                            Ok(draft) => {
                                State::Review(workflow_preview(draft, self.ocr_batch.workflow))
                            }
                            Err(error) => State::Failed(error),
                        };
                    }
                }
                pause = group.pause;
            }
            Err(error) if !active.cancel.load(Ordering::Relaxed) => {
                for &index in &active.indices {
                    if matches!(self.ocr_batch.items[index].state, State::Waiting) {
                        self.ocr_batch.items[index].state = State::Failed(error.clone());
                    }
                }
                pause = true;
            }
            Err(_) => {}
        }
        if pause {
            self.ocr_batch.stop();
        }
        true
    }

    fn apply_automatic_reads(&mut self) {
        let mut batch = std::mem::take(&mut self.ocr_batch);
        for item in &mut batch.items {
            if !matches!(item.state, State::Review(_)) {
                continue;
            }
            let State::Review(draft) = std::mem::replace(&mut item.state, State::Stale(None))
            else {
                unreachable!()
            };
            let text = draft.text;
            if text.trim().is_empty() || self.accept_ocr_text(item.page, &item.region, &text) {
                item.state = State::Automatic(text);
            }
        }
        self.ocr_batch = batch;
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
        if self.google_settings.open {
            return;
        }
        let (title, action) = if self.reader == ocr::Reader::Google {
            ("เลือกหน้าที่จะอ่านต้นฉบับด้วย Google", "ส่งกรอบที่ยังว่างไปอ่าน")
        } else {
            ("เลือกหน้าที่จะอ่านต้นฉบับ", "อ่านต้นฉบับ")
        };
        if let Some(chosen) =
            choose_pages(ctx, title, action, &self.pages, &mut self.ocr_batch.chosen)
        {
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
        let mut switch = false;
        let mut stop = false;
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
                                        .is_some_and(|work| work.index == index)
                                        || batch
                                            .cloud_active
                                            .as_ref()
                                            .is_some_and(|work| work.indices.contains(&index));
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
                            if ui.add(
                                egui::TextEdit::multiline(&mut draft.text)
                                    .id_salt(("batch-ocr-draft", item.page, item.region.id))
                                    .desired_width(f32::INFINITY)
                                    .desired_rows(4)
                                    .char_limit(document::MAX_SOURCE_TEXT)
                                    .interactive(editable),
                            )
                            .labelled_by(label.id).changed() {
                                item.draft_edited = true;
                            }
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
                        State::Automatic(text) => {
                            ui.label(if text.is_empty() { item.status(false) } else { text.as_str() });
                        }
                        State::Waiting | State::Stale(None) => {
                            ui.label(item.status(false));
                        }
                    }
                });
            });
            let remaining = batch.items.iter().filter(|item| item.retryable()).count();
            let cloud_remaining = remaining + batch.items.iter().filter(|item| item.unread_draft()).count();
            if batch.switch_confirm {
                ui.label(format!(
                    "ส่งภาพครอปต้นฉบับของ {cloud_remaining} กรอบที่ยังค้างไป Google หรือไม่? ภาพรวมจะส่งตามการตั้งค่า"
                ));
                ui.horizontal_wrapped(|ui| {
                    switch = ui
                        .add_enabled(
                            available && cloud_remaining > 0,
                            egui::Button::new("ยืนยันอ่านงานที่เหลือด้วย Google"),
                        )
                        .clicked();
                    if ui.button("ยกเลิก").clicked() {
                        batch.switch_confirm = false;
                    }
                });
            } else {
                ui.horizontal_wrapped(|ui| {
                    accept_one = ui
                        .add_enabled(
                            !batch.running() && batch.items[batch.review].acceptable(),
                            egui::Button::new("ใช้เป็นต้นฉบับ"),
                        )
                        .clicked();
                    let count = batch.items.iter().filter(|item| item.acceptable()).count();
                    accept_all = ui
                        .add_enabled(
                            !batch.running() && count > 0,
                            egui::Button::new(format!("ใช้ทุกผลที่พร้อม ({count})")),
                        )
                        .clicked();
                    let can_retry = available && !batch.running() && remaining > 0;
                    retry = ui
                        .add_enabled(can_retry, egui::Button::new("อ่านงานที่เหลืออีกครั้ง"))
                        .clicked();
                    if batch.reader != ocr::Reader::Google
                        && ui
                            .add_enabled(available && !batch.running() && cloud_remaining > 0, egui::Button::new("อ่านงานที่เหลือด้วย Google…"))
                            .clicked()
                    {
                        batch.switch_confirm = true;
                    }
                    if batch.can_stop() {
                        stop = ui.button("หยุดคิวอ่าน").clicked();
                    }
                    close = ui.button("กลับไปแก้งาน").clicked();
                });
            }
        });
        let index = batch.review;
        if close || modal.should_close() {
            batch.report_open = false;
            batch.preview = None;
            batch.switch_confirm = false;
        }
        self.ocr_batch = batch;
        if stop {
            self.ocr_batch.stop();
            ctx.request_repaint();
        }
        if retry || switch {
            self.retry_ocr_batch(switch);
        }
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
    fn google_queue_keeps_drafts_on_failure_retries_only_missing_and_maps_out_of_order_ids()
    -> document::Result<()> {
        use crate::google::tests::{mock_key, replay_client, server};
        use serde_json::{Value, json};

        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        assert_eq!(prefs.crops_per_request, 4);
        let folder = tempfile::tempdir()?;
        let path = folder.path().join("fixture.png");
        RgbaImage::new(180, 130).save(&path)?;
        let page = import(&mut editor, &path)?;
        let later = import(&mut editor, &path)?;
        let excluded = import(&mut editor, &path)?;
        show(&ctx, &mut editor, excluded)?;
        editor.add_region([2, 3, 45, 30]);
        let excluded_id = editor.regions[0].id;
        show(&ctx, &mut editor, later)?;
        editor.add_region([2, 3, 45, 30]);
        let later_id = editor.regions[0].id;
        show(&ctx, &mut editor, page)?;
        for x in [2, 12, 25, 31, 39, 44] {
            editor.add_region([x, 3, 45, 30]);
        }
        editor.regions[5].source = "ข้อความเดิม".into();
        let ids: Vec<_> = editor.regions[..5].iter().map(|region| region.id).collect();
        let first_four = ids[..4].to_vec();
        let failed = ids[4];
        let response = move |headers: &str, body: &[u8], expected: &[Uuid], fail: bool| {
            mock_key(headers);
            let request: Value = serde_json::from_slice(body).unwrap();
            assert_eq!(request["model"], "gemini-3.8-flash");
            let input = request["input"].as_array().unwrap();
            assert_eq!(input.len(), 1 + 2 * expected.len());
            let scope: Value = serde_json::from_str(input[0]["text"].as_str().unwrap()).unwrap();
            let request_ids: Vec<Uuid> = scope["regions"]
                .as_array()
                .unwrap()
                .iter()
                .map(|row| row["id"].as_str().unwrap().parse().unwrap())
                .collect();
            assert_eq!(request_ids, expected);
            assert!(!request_ids.contains(&excluded_id));
            if fail {
                return (403, r#"{"error":"simulated quota"}"#.into());
            }
            let rows: Vec<_> = request_ids
                .iter()
                .rev()
                .map(|id| {
                    json!({
                        "id":id,"text":format!("อ่าน {id}"),"status":"readable","language":"th"
                    })
                })
                .collect();
            let text = json!({"readings":rows}).to_string();
            (
                200,
                json!({"status":"completed","steps":[{"type":"model_output",
                "content":[{"type":"text","text":text}]}]})
                .to_string(),
            )
        };
        let (base, handle) = server(vec![
            Box::new(move |headers, body| response(headers, body, &first_four, false)),
            Box::new(move |headers, body| response(headers, body, &[failed], true)),
            Box::new(move |headers, body| response(headers, body, &[failed], false)),
            Box::new(move |headers, body| response(headers, body, &[later_id], false)),
        ])?;
        let drive = |editor: &mut Editor| {
            let deadline = Instant::now() + Duration::from_secs(9);
            while editor.ocr_batch.running() {
                assert!(Instant::now() < deadline, "Google OCR batch stalled");
                editor.poll_ocr_batch(&ctx);
                std::thread::sleep(Duration::from_millis(5));
            }
        };
        editor.reader = ocr::Reader::Google;
        editor.start_ocr_batch_using(
            &HashSet::from([later, page]),
            ocr::Reader::Google,
            Some((prefs, replay_client(&base)?)),
            false,
        );
        drive(&mut editor);
        for (index, id) in ids[..4].iter().enumerate() {
            assert!(
                matches!(&editor.ocr_batch.items[index].state, State::Review(draft) if draft.text == format!("อ่าน {id}"))
            );
        }
        assert!(matches!(editor.ocr_batch.items[4].state, State::Failed(_)));
        assert!(matches!(editor.ocr_batch.items[5].state, State::Waiting));
        assert!(editor.regions[0].source.is_empty());
        assert_eq!(editor.regions[5].source, "ข้อความเดิม");
        let State::Review(draft) = &mut editor.ocr_batch.items[0].state else {
            unreachable!()
        };
        draft.text = "ร่างที่แก้เอง".into();
        assert_eq!(editor.accept_ocr_batch(Some(1)), 1);
        editor.reader = ocr::Reader::Japanese;
        editor.ocr_batch.cloud.as_mut().unwrap().client = Some(replay_client(&base)?);
        editor.ocr_batch.retry();
        drive(&mut editor);
        handle.join().unwrap();
        assert!(
            matches!(&editor.ocr_batch.items[0].state, State::Review(draft) if draft.text == "ร่างที่แก้เอง")
        );
        assert!(matches!(editor.ocr_batch.items[1].state, State::Applied(_)));
        assert_eq!(editor.accept_ocr_batch(None), 5);
        assert_eq!(editor.regions[0].source, "ร่างที่แก้เอง");
        assert_eq!(editor.regions[4].source, format!("อ่าน {failed}"));
        assert_eq!(editor.regions[5].source, "ข้อความเดิม");
        assert_eq!(editor.pages[1].regions[0].source, format!("อ่าน {later_id}"));
        assert!(editor.pages[2].regions[0].source.is_empty());
        show(&ctx, &mut editor, later)?;
        editor.undo();
        assert!(editor.regions[0].source.is_empty());
        editor.redo();
        editor.remember_edits();
        let output = folder.path().join("google-ocr-queue.mzk");
        project::save_new(&output, &editor.pages, ocr::Reader::Google, None)?;
        let (pages, saved) = project::open(&output)?;
        assert_eq!(saved.reader, ocr::Reader::Google);
        assert_eq!(pages[0].regions[0].source, "ร่างที่แก้เอง");
        assert_eq!(pages[1].regions[0].source, format!("อ่าน {later_id}"));
        assert!(pages[2].regions[0].source.is_empty());
        Ok(())
    }

    #[test]
    fn guided_ocr_applies_only_current_results_for_the_requested_reader_and_pages()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("guided.png");
        RgbaImage::new(150, 100).save(&path)?;
        let selected = import(&mut editor, &path)?;
        let excluded = import(&mut editor, &path)?;
        show(&ctx, &mut editor, excluded)?;
        editor.add_region([5, 5, 35, 30]);
        show(&ctx, &mut editor, selected)?;
        editor.add_region([5, 5, 35, 30]);
        editor.add_region([55, 5, 35, 30]);
        editor.reader = ocr::Reader::English;
        editor.start_ocr_batch_using(
            &HashSet::from([selected]),
            ocr::Reader::Japanese,
            None,
            true,
        );
        assert_eq!(editor.ocr_batch.reader, ocr::Reader::Japanese);
        assert_eq!(editor.ocr_batch.items.len(), 2);
        assert!(
            editor
                .ocr_batch
                .items
                .iter()
                .all(|item| item.page == selected)
        );
        editor.regions[1].source = "ต้นฉบับที่แก้เองระหว่างรอ".into();
        let (sender, result) = std::sync::mpsc::channel();
        sender.send(Ok(Some(ocr::Outcome::Draft(ocr::Draft {
            text: "読み取り".into(),
            language: "ja".into(),
            preview: RgbaImage::new(20, 20),
        }))))?;
        editor.ocr_batch.active = Some(Active {
            index: 0,
            result,
            cancel: Arc::new(AtomicBool::new(false)),
        });
        editor.poll_ocr_batch(&ctx);
        assert!(!editor.ocr_batch.running());
        assert!(
            matches!(&editor.ocr_batch.items[0].state, State::Automatic(text) if text == "読み取り")
        );
        assert!(matches!(&editor.ocr_batch.items[1].state, State::Stale(_)));
        assert_eq!(editor.regions[0].source, "読み取り");
        assert_eq!(editor.regions[1].source, "ต้นฉบับที่แก้เองระหว่างรอ");
        assert_eq!(editor.reader, ocr::Reader::English);
        assert!(editor.pages[1].regions[0].source.is_empty());
        editor.undo();
        assert!(editor.regions[0].source.is_empty());
        assert_eq!(editor.regions[1].source, "ต้นฉบับที่แก้เองระหว่างรอ");
        Ok(())
    }

    #[test]
    fn switching_to_google_keeps_reviewed_and_edited_empty_drafts() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let folder = tempfile::tempdir()?;
        let path = folder.path().join("fixture.png");
        RgbaImage::new(100, 90).save(&path)?;
        let id = import(&mut editor, &path)?;
        show(&ctx, &mut editor, id)?;
        for x in 1..=5 {
            editor.add_region([x, 1, 50, 35]);
        }
        editor.start_ocr_batch(&HashSet::from([id]));
        editor.ocr_batch.stop();
        editor.ocr_batch.items[0].state = State::Review(draft("keep draft"));
        editor.ocr_batch.items[1].state = State::Review(draft(""));
        editor.ocr_batch.items[2].state = State::Review(draft(""));
        editor.ocr_batch.items[2].draft_edited = true;
        editor.ocr_batch.items[3].state = State::Applied(draft("already applied"));
        editor.ocr_batch.items[4].state = State::Failed("local OCR failed".into());
        editor.ocr_batch.use_google_for_remaining(
            Preferences::default(),
            crate::google::tests::replay_client("http://127.0.0.1:1/v1beta/")?,
        );
        editor.ocr_batch.retry();
        assert_eq!(editor.ocr_batch.reader, ocr::Reader::Google);
        assert_eq!(editor.reader, ocr::Reader::Local);
        assert!(
            matches!(&editor.ocr_batch.items[0].state, State::Review(draft) if draft.text == "keep draft")
        );
        assert!(matches!(editor.ocr_batch.items[1].state, State::Waiting));
        assert!(
            matches!(&editor.ocr_batch.items[2].state, State::Review(draft) if draft.text.is_empty())
        );
        assert!(matches!(editor.ocr_batch.items[3].state, State::Applied(_)));
        assert!(matches!(editor.ocr_batch.items[4].state, State::Waiting));
        Ok(())
    }

    #[test]
    fn stopping_cloud_group_keeps_finished_drafts_and_leaves_other_frames_waiting()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let folder = tempfile::tempdir()?;
        let path = folder.path().join("fixture.png");
        RgbaImage::new(100, 90).save(&path)?;
        let page = import(&mut editor, &path)?;
        show(&ctx, &mut editor, page)?;
        editor.add_region([1, 1, 30, 30]);
        editor.add_region([35, 1, 30, 30]);
        let first = editor.regions[0].id;
        editor.reader = ocr::Reader::Google;
        editor.start_ocr_batch_using(
            &HashSet::from([page]),
            ocr::Reader::Google,
            Some((
                Preferences::default(),
                crate::google::tests::replay_client("http://127.0.0.1:1/v1beta/")?,
            )),
            false,
        );
        let (sender, result) = std::sync::mpsc::channel();
        let cancel = Arc::new(AtomicBool::new(false));
        editor.ocr_batch.cloud_active = Some(CloudActive {
            indices: vec![0, 1],
            result,
            cancel: Arc::clone(&cancel),
        });

        editor.ocr_batch.stop();
        assert!(cancel.load(Ordering::Relaxed));
        assert!(editor.ocr_batch.cloud.as_ref().unwrap().client.is_none());
        sender.send(Ok(GroupRead {
            items: vec![(first, Ok(draft("Completed before Stop")))],
            pause: false,
        }))?;
        editor.poll_ocr_batch(&ctx);
        assert!(!editor.ocr_batch.running());
        assert!(
            matches!(&editor.ocr_batch.items[0].state, State::Review(draft) if draft.text == "Completed before Stop")
        );
        assert!(matches!(editor.ocr_batch.items[1].state, State::Waiting));
        assert!(editor.regions.iter().all(|region| region.source.is_empty()));
        Ok(())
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
