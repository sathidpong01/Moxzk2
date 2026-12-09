use super::{
    Editor, HistoryEdit, ObjectChange, PageChange, SourceRegion, background,
    batch::{Active, choose_pages},
    clean::{self, Area, Draft},
    clean_patch::{CleanPatch, MAX_PATCHES_PER_PAGE},
    clean_ui::MaskEditor,
    document, project, take_result,
};
use eframe::egui;
use project::ProjectPage;
use std::{
    collections::{HashMap, HashSet},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
};
use uuid::Uuid;

const MAX_ITEMS: usize = 32;
const MAX_DRAFT_BYTES: usize = 64 * 1024 * 1024;

#[derive(Default)]
pub(super) struct CleanBatch {
    chosen: Option<HashSet<Uuid>>,
    items: Vec<Item>,
    phase: Option<Phase>,
    active: Option<Active<Option<Output>>>,
    report_open: bool,
    report_pending: bool,
    selected: usize,
    editor: Option<(usize, MaskEditor)>,
    finished: bool,
    automatic: bool,
    status: String,
}

#[derive(Clone, Copy)]
enum Phase {
    Mask,
    Preview,
    Automatic,
}

struct Item {
    page: Arc<ProjectPage>,
    region: SourceRegion,
    label: String,
    state: State,
    included: bool,
    error: String,
}

enum State {
    Waiting,
    Prepared(Prepared),
    Failed,
    Stale,
    Applied,
    Dismissed,
}

struct Prepared {
    area: Arc<Area>,
    mask: Vec<u8>,
    draft: Option<Draft>,
}

enum Output {
    Mask(Prepared),
    Preview(Draft),
    SetupRequired(String),
}

impl Prepared {
    fn bytes(&self) -> usize {
        self.area.png.len()
            + self.area.pixels.as_raw().len()
            + self.mask.len()
            + self.draft.as_ref().map_or(0, preview_bytes)
    }
}

fn preview_bytes(draft: &Draft) -> usize {
    draft.preview.as_raw().len() + draft.patch.png_bytes as usize
}

impl Item {
    fn pending(&self, phase: Phase) -> bool {
        match phase {
            Phase::Mask | Phase::Automatic => matches!(self.state, State::Waiting | State::Failed),
            Phase::Preview => {
                self.included
                    && matches!(&self.state, State::Prepared(draft) if draft.draft.is_none() && draft.mask.contains(&255))
            }
        }
    }

    fn status(&self) -> &str {
        match &self.state {
            State::Waiting => "ยังไม่เตรียม",
            State::Prepared(draft) if draft.draft.is_none() => "ตรวจมาสก์",
            State::Prepared(_) => "ตัวอย่างพร้อม",
            State::Failed => "เตรียมไม่สำเร็จ",
            State::Stale => "ข้าม · ข้อมูลเปลี่ยน",
            State::Applied => "ใช้ผลแล้ว",
            State::Dismissed => "ไม่ได้ใช้ในคิวนี้",
        }
    }

    fn prepared(&self) -> Option<&Prepared> {
        match &self.state {
            State::Prepared(draft) => Some(draft),
            _ => None,
        }
    }
}

impl CleanBatch {
    pub(super) fn running(&self) -> bool {
        self.phase.is_some() || self.active.is_some()
    }

    pub(super) fn stop(&mut self) {
        self.phase = None;
        if let Some(active) = &self.active {
            active.cancel.store(true, Ordering::Relaxed);
        }
    }

    pub(super) fn can_stop(&self) -> bool {
        self.phase.is_some()
            || self
                .active
                .as_ref()
                .is_some_and(|active| !active.cancel.load(Ordering::Relaxed))
    }

    pub(super) fn modal_open(&self) -> bool {
        self.chosen.is_some() || self.report_open
    }

    pub(super) fn choose(&mut self, current: Option<Uuid>) {
        self.chosen = Some(current.into_iter().collect());
    }

    pub(super) fn has_report(&self) -> bool {
        !self.items.is_empty()
    }

    pub(super) fn open_report(&mut self) {
        self.report_open = self.has_report();
    }

    pub(super) fn close_workflow_report(&mut self) {
        self.report_open = false;
    }

    pub(super) fn workflow_state(&self) -> crate::workflow::ResultState {
        use crate::workflow::ResultState as Outcome;
        if self.running() {
            return Outcome::Working;
        }
        if !self.finished
            && !self.automatic
            && self
                .items
                .iter()
                .any(|item| item.included && item.prepared().is_some())
        {
            return Outcome::Review;
        }
        if let Some(problem) = self.items.iter().find(|item| {
            matches!(item.state, State::Failed)
                || !item.error.is_empty()
                    && !matches!(item.state, State::Stale | State::Applied | State::Dismissed)
        }) {
            return Outcome::Failed(problem.error.clone());
        }
        if self
            .items
            .iter()
            .any(|item| matches!(item.state, State::Waiting))
        {
            return Outcome::Waiting;
        }
        if self
            .items
            .iter()
            .any(|item| matches!(item.state, State::Applied))
        {
            Outcome::Applied
        } else if self
            .items
            .iter()
            .any(|item| matches!(item.state, State::Stale))
        {
            Outcome::Stale
        } else {
            Outcome::NoInput
        }
    }

    pub(super) fn resume_workflow(&mut self, retry: bool) {
        for item in &mut self.items {
            if retry && matches!(item.state, State::Waiting | State::Failed) {
                item.error.clear();
            }
        }
        if self.automatic {
            self.phase = Some(Phase::Automatic);
            self.report_open = false;
        } else {
            self.start(Phase::Mask);
        }
    }

    pub(super) fn workflow_snapshot(
        &self,
        cache: &crate::workflow_cache::Cache,
    ) -> document::Result<Option<crate::workflow_cache::CleanDraft>> {
        use crate::workflow_cache::{
            CleanDraft, CleanItemDraft, CleanItemState, CleanPreviewDraft,
        };
        if self.items.is_empty() {
            return Ok(None);
        }
        let mut items = Vec::with_capacity(self.items.len());
        for item in &self.items {
            let state = match &item.state {
                State::Waiting => CleanItemState::Waiting,
                State::Prepared(prepared) => {
                    let area_png_blob = cache.put_blob(&prepared.area.png)?;
                    let mask_blob = cache.put_blob(&prepared.mask)?;
                    let preview = match &prepared.draft {
                        Some(draft) => {
                            let patch_png = draft
                                .patch
                                .staged_png()?
                                .ok_or("ไม่พบไฟล์ร่างชั้นแก้ภาพสำหรับเก็บแคช")?;
                            Some(CleanPreviewDraft {
                                patch: draft.patch.clone(),
                                patch_png_blob: cache.put_blob(&patch_png)?,
                                preview_png_blob: cache.put_rgba_png(&draft.preview)?,
                            })
                        }
                        None => None,
                    };
                    CleanItemState::Prepared {
                        bounds: prepared.area.bounds,
                        area_png_blob,
                        mask_blob,
                        preview,
                    }
                }
                State::Failed => CleanItemState::Failed,
                State::Stale => CleanItemState::Stale,
                State::Applied => CleanItemState::Applied,
                State::Dismissed => CleanItemState::Dismissed,
            };
            items.push(CleanItemDraft {
                page: item.page.id,
                region: item.region.clone(),
                base_patches: item.page.clean_patches.clone(),
                label: item.label.clone(),
                included: item.included,
                error: item.error.clone(),
                state,
            });
        }
        Ok(Some(CleanDraft {
            automatic: self.automatic,
            items,
            selected: self.selected,
        }))
    }

    pub(super) fn restore_workflow(
        &mut self,
        draft: crate::workflow_cache::CleanDraft,
        cache: &crate::workflow_cache::Cache,
        editor: &Editor,
    ) -> document::Result<crate::workflow::ResultState> {
        use crate::workflow_cache::CleanItemState;
        if draft.items.len() > MAX_ITEMS {
            return Err("จำนวนรายการลบข้อความในแคชเกินกำหนด".into());
        }
        let mut items = Vec::with_capacity(draft.items.len());
        let mut total_bytes = 0usize;
        for entry in draft.items {
            let Some(live_page) = editor.pages.iter().find(|page| page.id == entry.page) else {
                continue;
            };
            let (width, height) = live_page.dimensions();
            let current = live_page.clean_patches == entry.base_patches
                && editor.page_regions(entry.page).is_some_and(|regions| {
                    regions.iter().any(|live| {
                        live.id == entry.region.id
                            && live.bounds() == entry.region.bounds()
                            && live.detection == entry.region.detection
                    })
                });
            let mut error = entry.error;
            let state = match entry.state {
                CleanItemState::Waiting => {
                    if current {
                        State::Waiting
                    } else {
                        error.clear();
                        State::Stale
                    }
                }
                CleanItemState::Prepared {
                    bounds,
                    area_png_blob,
                    mask_blob,
                    preview,
                } => {
                    if !bounds.within(width, height)
                        || bounds.width > crate::clean_patch::MAX_EDGE
                        || bounds.height > crate::clean_patch::MAX_EDGE
                    {
                        return Err("ขอบเขตร่างลบข้อความในแคชไม่ถูกต้อง".into());
                    }
                    let area_png = cache.read_blob(&area_png_blob)?;
                    let pixels =
                        image::load_from_memory_with_format(&area_png, image::ImageFormat::Png)?
                            .into_rgba8();
                    if pixels.dimensions() != (bounds.width, bounds.height) {
                        return Err("ขนาดภาพร่างลบข้อความในแคชไม่ตรงกัน".into());
                    }
                    let mask = cache.read_blob(&mask_blob)?;
                    let expected_mask = (bounds.width as usize) * (bounds.height as usize);
                    if mask.len() != expected_mask
                        || !mask.iter().all(|&byte| byte == 0 || byte == 255)
                    {
                        return Err("มาสก์ร่างลบข้อความในแคชไม่ถูกต้อง".into());
                    }
                    let restored_draft = match preview {
                        Some(preview_draft) => {
                            if !preview_draft.patch.valid(width, height)
                                || preview_draft.patch.bounds != bounds
                            {
                                return Err("ข้อมูลชั้นแก้ภาพในแคชไม่ถูกต้อง".into());
                            }
                            let patch_png = cache.read_blob(&preview_draft.patch_png_blob)?;
                            let patch = preview_draft.patch.restage(&patch_png, &mask)?;
                            let preview_image =
                                cache.read_rgba_png(&preview_draft.preview_png_blob)?;
                            if preview_image.dimensions() != (bounds.width, bounds.height) {
                                return Err("ขนาดภาพตัวอย่างลบข้อความในแคชไม่ตรงกัน".into());
                            }
                            Some(Draft {
                                patch,
                                preview: preview_image,
                            })
                        }
                        None => None,
                    };
                    let prepared = Prepared {
                        area: Arc::new(Area {
                            bounds,
                            png: area_png,
                            pixels,
                        }),
                        mask,
                        draft: restored_draft,
                    };
                    total_bytes = total_bytes.saturating_add(prepared.bytes());
                    if total_bytes > MAX_DRAFT_BYTES {
                        return Err("ขนาดร่างลบข้อความรวมเกิน 64 MiB".into());
                    }
                    if current {
                        State::Prepared(prepared)
                    } else {
                        error.clear();
                        State::Stale
                    }
                }
                CleanItemState::Failed => {
                    if current {
                        State::Failed
                    } else {
                        error.clear();
                        State::Stale
                    }
                }
                CleanItemState::Stale => State::Stale,
                CleanItemState::Applied => State::Applied,
                CleanItemState::Dismissed => State::Dismissed,
            };
            items.push(Item {
                page: Arc::new(live_page.clone()),
                region: entry.region,
                label: entry.label,
                state,
                included: entry.included,
                error,
            });
        }
        let selected = draft.selected.min(items.len().saturating_sub(1));
        *self = Self {
            chosen: None,
            items,
            phase: None,
            active: None,
            report_open: false,
            report_pending: false,
            selected,
            editor: None,
            finished: false,
            automatic: draft.automatic,
            status: String::new(),
        };
        Ok(self.workflow_state())
    }

    fn start(&mut self, phase: Phase) {
        if !self.finished && self.items.iter().any(|item| item.pending(phase)) {
            for item in self.items.iter_mut().filter(|item| item.pending(phase)) {
                item.error.clear();
            }
            self.phase = Some(phase);
            self.report_open = false;
            self.report_pending = true;
            self.editor = None;
            self.status.clear();
        }
    }

    pub(super) fn draft_bytes(&self) -> usize {
        self.items
            .iter()
            .filter_map(Item::prepared)
            .map(Prepared::bytes)
            .sum()
    }

    fn save_result(&mut self, index: usize, output: Output) {
        let added = match &output {
            Output::Mask(prepared) => prepared.bytes(),
            Output::Preview(draft) => preview_bytes(draft),
            Output::SetupRequired(_) => 0,
        };
        let fits = self.draft_bytes() + added <= MAX_DRAFT_BYTES;
        let item = &mut self.items[index];
        if !fits {
            if matches!(output, Output::Mask(_)) {
                item.state = State::Failed;
            }
            item.error = "พื้นที่ร่างครบ 64 MiB · เลือกหน้าน้อยลงในคิวใหม่ได้".into();
            return;
        }
        item.error.clear();
        match output {
            Output::Mask(prepared) => {
                if !prepared.mask.contains(&255) {
                    item.error = "ไม่พบมาสก์ข้อความ · ระบายเองได้".into();
                }
                item.state = State::Prepared(prepared);
            }
            Output::Preview(draft) => {
                if let State::Prepared(prepared) = &mut item.state {
                    prepared.draft = Some(draft);
                }
            }
            Output::SetupRequired(error) => {
                self.selected = index;
                item.error = error;
                self.phase = None;
            }
        }
    }
}

impl Editor {
    pub(super) fn is_clean_target_current(
        &self,
        original: &ProjectPage,
        region: &SourceRegion,
    ) -> bool {
        self.pages
            .iter()
            .find(|page| page.id == original.id)
            .is_some_and(|page| page.same_clean_base(original))
            && self.page_regions(original.id).is_some_and(|regions| {
                regions.iter().any(|live| {
                    live.id == region.id
                        && live.bounds() == region.bounds()
                        && live.detection == region.detection
                })
            })
    }

    pub(super) fn invalidate_clean_batch(&mut self) {
        let mut batch = std::mem::take(&mut self.clean_batch);
        for (index, item) in batch.items.iter_mut().enumerate() {
            if matches!(item.state, State::Applied | State::Stale | State::Dismissed)
                || self.is_clean_target_current(&item.page, &item.region)
            {
                continue;
            }
            item.state = State::Stale;
            item.error.clear();
            if let Some(active) = &batch.active
                && active.index == index
            {
                active.cancel.store(true, Ordering::Relaxed);
            }
            if batch
                .editor
                .as_ref()
                .is_some_and(|(editing, _)| *editing == index)
            {
                batch.editor = None;
            }
        }
        self.clean_batch = batch;
    }

    fn clean_batch_available(&self) -> bool {
        !self.translation_batch.running()
            && !self.file_operation_running()
            && !self.batch_detect.running()
            && !self.ocr_batch.running()
            && self.detection.is_none()
            && self.ocr.is_none()
            && self.drag.is_none()
    }

    fn start_clean_batch(&mut self, chosen: &HashSet<Uuid>) {
        if self.guided_run_locked() {
            return;
        }
        self.start_clean_batch_mode(chosen, false, false, false);
    }

    pub(super) fn start_guided_clean(&mut self, chosen: &HashSet<Uuid>) {
        self.start_clean_batch_mode(chosen, true, true, false);
    }

    pub(super) fn start_clean_batch_mode(
        &mut self,
        chosen: &HashSet<Uuid>,
        automatic: bool,
        workflow: bool,
        translated_only: bool,
    ) {
        if !self.clean_batch_available() || self.clean_batch.running() {
            return;
        }
        self.end_edit();
        self.remember_edits();
        let mut items = Vec::new();
        for (page_index, page) in self
            .pages
            .iter()
            .enumerate()
            .filter(|(_, p)| chosen.contains(&p.id))
        {
            if page.regions.is_empty() {
                continue;
            }
            let snapshot = Arc::new(page.clone());
            for (region_index, region) in page.regions.iter().enumerate() {
                if (workflow || automatic)
                    && region
                        .detection
                        .as_ref()
                        .is_some_and(|info| info.kind == document::RegionKind::BackgroundText)
                {
                    continue;
                }
                if translated_only
                    && (!page.lettering.iter().any(|frame| {
                        Some(frame.id) == region.lettering_id && !frame.text.trim().is_empty()
                    }) || region.source.trim().is_empty())
                {
                    continue;
                }
                items.push(Item {
                    page: Arc::clone(&snapshot),
                    region: region.clone(),
                    label: format!(
                        "หน้า {} · {} · กรอบ {}",
                        page_index + 1,
                        page.name,
                        region_index + 1
                    ),
                    state: State::Waiting,
                    included: true,
                    error: String::new(),
                });
                if !workflow && !automatic && items.len() == MAX_ITEMS {
                    break;
                }
            }
            if !workflow && !automatic && items.len() == MAX_ITEMS {
                break;
            }
        }
        if items.is_empty() {
            if workflow {
                self.clean_batch = CleanBatch::default();
            }
            self.message("ไม่มีกรอบสำหรับลบข้อความในหน้าที่เลือก", false);
            return;
        }
        self.clean_batch = CleanBatch {
            items,
            automatic,
            ..Default::default()
        };
        self.clean_batch.start(if automatic {
            Phase::Automatic
        } else {
            Phase::Mask
        });
    }

    pub(super) fn poll_clean_batch(&mut self, ctx: &egui::Context) {
        if !self.clean_batch.running() && !self.clean_batch.report_pending {
            return;
        }
        self.invalidate_clean_batch();
        if let Some(active) = &self.clean_batch.active {
            let Some(result) = take_result(&active.result) else {
                return;
            };
            let index = active.index;
            let cancelled = active.cancel.load(Ordering::Relaxed);
            self.clean_batch.active = None;
            if !cancelled {
                match result {
                    Ok(Some(output)) => self.clean_batch.save_result(index, output),
                    outcome => {
                        let error = outcome
                            .err()
                            .unwrap_or_else(|| "ตัวประมวลผลไม่ส่งผลกลับ".into());
                        let item = &mut self.clean_batch.items[index];
                        if !matches!(item.state, State::Prepared(_)) {
                            item.state = State::Failed;
                        }
                        item.error = error;
                    }
                }
            }
        }
        if let Some(phase) = self.clean_batch.phase {
            if !self.clean_batch_available() {
                return;
            }
            // A failed region stays in the report instead of re-entering the same pass.
            let next = self
                .clean_batch
                .items
                .iter()
                .position(|item| item.error.is_empty() && item.pending(phase));
            if matches!(phase, Phase::Automatic) {
                self.apply_completed_clean_pages(
                    next.map(|index| self.clean_batch.items[index].page.id),
                );
            }
            if let Some(index) = next {
                self.launch_clean_item(ctx, index, phase);
                return;
            }
            self.clean_batch.phase = None;
        }
        if self.clean_batch.report_pending
            && self.clean_batch_available()
            && !self.batch_detect.modal_open()
            && !self.ocr_batch.modal_open()
            && self.recovery.entries.is_none()
            && self.clean_batch.chosen.is_none()
        {
            self.clean_batch.report_pending = false;
            if self.guided_run_locked() {
                return;
            }
            if self.clean_batch.automatic {
                let count = self
                    .clean_batch
                    .items
                    .iter()
                    .filter(|item| matches!(item.state, State::Applied))
                    .count();
                let total = self.clean_batch.items.len();
                self.message(
                    format!("คิวลบข้อความ · ใช้ผล {count}/{total} กรอบ"),
                    count < total,
                );
            } else {
                self.clean_batch.open_report();
                self.message("ตรวจมาสก์และตัวอย่างก่อนใช้ผลลบข้อความ", false);
            }
        }
    }

    fn apply_completed_clean_pages(&mut self, next: Option<Uuid>) {
        let mut batch = std::mem::take(&mut self.clean_batch);
        let end = next
            .and_then(|page| batch.items.iter().position(|item| item.page.id == page))
            .unwrap_or(batch.items.len());
        for page in batch.items[..end].chunk_by_mut(|first, second| first.page.id == second.page.id)
        {
            let patches: Vec<_> = page
                .iter()
                .filter(|item| item.error.is_empty())
                .filter_map(|item| {
                    item.prepared()?
                        .draft
                        .as_ref()
                        .map(|draft| draft.patch.clone())
                })
                .collect();
            if patches.is_empty() {
                continue;
            }
            let result = if masks_overlap(page, true) {
                Err("มาสก์ซ้อนกัน · ตรวจและแก้มาสก์จากรายงานก่อนใช้ผล".into())
            } else {
                self.commit_clean_patches(vec![(page[0].page.id, patches)])
            };
            for item in page.iter_mut().filter(|item| {
                item.error.is_empty() && item.prepared().is_some_and(|draft| draft.draft.is_some())
            }) {
                match &result {
                    Ok(()) => item.state = State::Applied,
                    Err(error) => item.error = error.to_string(),
                }
            }
        }
        self.clean_batch = batch;
    }

    fn preview_clean_item(&mut self, ctx: &egui::Context, index: usize) {
        if !self.clean_batch_available() || self.clean_batch.running() {
            return;
        }
        self.invalidate_clean_batch();
        let item = &mut self.clean_batch.items[index];
        if let State::Prepared(prepared) = &mut item.state
            && prepared.mask.contains(&255)
        {
            prepared.draft = None;
            item.error.clear();
            self.clean_batch.report_open = false;
            self.clean_batch.report_pending = true;
            self.clean_batch.editor = None;
            self.launch_clean_item(ctx, index, Phase::Preview);
        }
    }

    fn launch_clean_item(&mut self, ctx: &egui::Context, index: usize, phase: Phase) {
        let item = &self.clean_batch.items[index];
        let page = Arc::clone(&item.page);
        let region = item.region.clone();
        let cancel = Arc::new(AtomicBool::new(false));
        let worker_cancel = Arc::clone(&cancel);
        let worker = self.clean_worker.clone();
        let result = match phase {
            Phase::Mask | Phase::Automatic => {
                let saved = self.artwork_source().cloned();
                background(ctx, move || {
                    let Some(area) =
                        clean::prepare(&worker, &page, saved.as_ref(), &region, &worker_cancel)?
                    else {
                        return Ok(None);
                    };
                    let Some(mask) =
                        clean::suggest(&worker, &page, &region, &area, &worker_cancel)?
                    else {
                        return Ok(None);
                    };
                    let draft = if matches!(phase, Phase::Automatic) && mask.contains(&255) {
                        match clean::generate_detected(
                            &worker,
                            &page,
                            &region,
                            &area,
                            &mask,
                            &worker_cancel,
                        ) {
                            Ok(draft) => draft,
                            Err(error) if error.is::<clean::SetupRequired>() => {
                                return Ok(Some(Output::SetupRequired(error.to_string())));
                            }
                            Err(error) => return Err(error),
                        }
                    } else {
                        None
                    };
                    Ok(Some(Output::Mask(Prepared {
                        area: Arc::new(area),
                        mask,
                        draft,
                    })))
                })
            }
            Phase::Preview => {
                let prepared = item.prepared().expect("preview requires prepared mask");
                let area = Arc::clone(&prepared.area);
                let mask = prepared.mask.clone();
                background(ctx, move || {
                    match clean::generate(&worker, &page, &region, &area, &mask, &worker_cancel) {
                        Ok(draft) => Ok(draft.map(Output::Preview)),
                        Err(error) if error.is::<clean::SetupRequired>() => {
                            Ok(Some(Output::SetupRequired(error.to_string())))
                        }
                        Err(error) => Err(error),
                    }
                })
            }
        };
        self.clean_batch.active = Some(Active {
            index,
            result,
            cancel,
        });
        let stage = match phase {
            Phase::Mask => "เตรียมมาสก์",
            Phase::Preview => "สร้างตัวอย่าง Clean",
            Phase::Automatic => "เตรียมมาสก์และลบข้อความ",
        };
        self.message(
            format!(
                "{stage} {}/{} · {}",
                index + 1,
                self.clean_batch.items.len(),
                item.label
            ),
            false,
        );
    }

    pub(super) fn commit_clean_patches(
        &mut self,
        groups: Vec<(Uuid, Vec<CleanPatch>)>,
    ) -> document::Result<()> {
        self.end_edit();
        for (page_id, patches) in &groups {
            let page = self
                .pages
                .iter()
                .find(|page| page.id == *page_id)
                .ok_or("ไม่พบหน้าสำหรับใช้ผลลบข้อความ")?;
            let (width, height) = page.dimensions();
            if patches.len() + page.clean_patches.len() > MAX_PATCHES_PER_PAGE
                || patches.iter().any(|patch| !patch.valid(width, height))
            {
                return Err("ชั้นแก้ภาพเต็มแล้วหรือขนาดผลลบข้อความไม่ตรงกับหน้า".into());
            }
        }
        project::check_clean_budget(&self.pages, |id| {
            groups
                .iter()
                .filter(|(page, _)| *page == id)
                .flat_map(|(_, patches)| patches)
                .map(|patch| u64::from(patch.png_bytes))
                .sum()
        })?;
        for (id, patches) in groups {
            let page = self.pages.iter_mut().find(|page| page.id == id).unwrap();
            let offset = page.clean_patches.len();
            let insert = ObjectChange::Insert(
                patches
                    .into_iter()
                    .enumerate()
                    .map(|(index, patch)| (offset + index, patch))
                    .collect(),
            );
            if self.current_page() == Some(id) {
                self.commit_change(PageChange::Clean(insert), self.selection());
            } else {
                let order = self.next_history_order();
                let page = self.pages.iter_mut().find(|page| page.id == id).unwrap();
                let inverse = insert.apply(&mut page.clean_patches);
                let history = self.histories.entry(id).or_default();
                let selection = history.selection.clone();
                history.undo.push(HistoryEdit {
                    order,
                    change: PageChange::Clean(inverse),
                    memory: None,
                    restore: selection.clone(),
                    replay: selection,
                });
                history.redo.clear();
                self.project_redo.clear();
            }
        }
        self.invalidate_clean_batch();
        Ok(())
    }

    fn accept_clean_batch(&mut self) -> document::Result<usize> {
        if self.clean_batch.running() || self.clean_batch.finished || !self.clean_batch_available()
        {
            return Ok(0);
        }
        self.invalidate_clean_batch();
        let mut batch = std::mem::take(&mut self.clean_batch);
        let result = (|| {
            if masks_overlap(&batch.items, true) {
                return Err("มาสก์ที่เลือกซ้อนกัน · แก้มาสก์หรือเอากรอบที่ซ้ำออกก่อนใช้ผล".into());
            }
            let mut groups: Vec<(Uuid, Vec<CleanPatch>)> = Vec::new();
            let mut indices = Vec::new();
            for (index, item) in batch.items.iter().enumerate() {
                if !item.included {
                    continue;
                }
                let Some(draft) = item.prepared().and_then(|prepared| prepared.draft.as_ref())
                else {
                    continue;
                };
                if let Some((_, patches)) = groups.iter_mut().find(|(id, _)| *id == item.page.id) {
                    patches.push(draft.patch.clone());
                } else {
                    groups.push((item.page.id, vec![draft.patch.clone()]));
                }
                indices.push(index);
            }
            if indices.is_empty() {
                return Ok(0);
            }
            self.commit_clean_patches(groups)?;
            batch.finished = true;
            batch.editor = None;
            for (index, item) in batch.items.iter_mut().enumerate() {
                if indices.contains(&index) {
                    item.state = State::Applied;
                } else if !matches!(item.state, State::Stale) {
                    item.state = State::Dismissed;
                }
            }
            Ok(indices.len())
        })();
        self.clean_batch = batch;
        result
    }

    pub(super) fn clean_batch_dialogs(&mut self, ctx: &egui::Context) {
        if let Some(chosen) = choose_pages(
            ctx,
            "เลือกหน้าที่จะลบข้อความ",
            "เตรียมมาสก์",
            &self.pages,
            &mut self.clean_batch.chosen,
        ) {
            self.start_clean_batch(&chosen);
        }
        if !self.clean_batch.report_open || !self.clean_batch.has_report() {
            return;
        }
        let mut batch = std::mem::take(&mut self.clean_batch);
        let mut accept = false;
        let mut close = false;
        let mut one_preview = None;
        let modal = egui::Modal::new(egui::Id::unique("clean-batch-report")).show(ctx, |ui| {
            ui.heading("ผลคิวลบข้อความ");
            ui.horizontal_top(|ui| {
                egui::ScrollArea::vertical()
                    .max_height((ctx.content_rect().height() * 0.65).max(120.0))
                    .show(ui, |ui| {
                        ui.set_width(230.0);
                        for (index, item) in batch.items.iter_mut().enumerate() {
                            ui.horizontal(|ui| {
                                ui.add_enabled(
                                    !batch.finished && !matches!(item.state, State::Stale),
                                    egui::Checkbox::without_text(&mut item.included),
                                )
                                .accessible_name(format!("รวม {}", item.label));
                                let label = format!("{} · {}", item.label, item.status());
                                if ui
                                    .add(
                                        egui::Button::new(&label)
                                            .selected(batch.selected == index)
                                            .truncate(),
                                    )
                                    .on_hover_text(label)
                                    .clicked()
                                {
                                    batch.selected = index;
                                    batch.editor = None;
                                }
                            });
                        }
                    });
                let item = &mut batch.items[batch.selected];
                ui.vertical(|ui| {
                    ui.label(&item.label);
                    if !item.error.is_empty() {
                        ui.label(&item.error);
                    }
                    if let State::Prepared(prepared) = &mut item.state {
                        let (_, editor) = batch.editor.get_or_insert_with(|| {
                            let mut editor = MaskEditor::from_area(ctx, Arc::clone(&prepared.area));
                            editor.mask.clone_from(&prepared.mask);
                            editor.mask_changed(ctx);
                            if let Some(draft) = &prepared.draft {
                                editor.show_preview(ctx, draft);
                            }
                            (batch.selected, editor)
                        });
                        let cleared = editor.brush_controls(ui);
                        let screen = ctx.content_rect();
                        let available = egui::vec2(
                            (screen.width() - 292.0).clamp(105.0, 850.0),
                            (screen.height() * 0.52).max(100.0),
                        );
                        if editor.canvas(ui, available) || cleared {
                            prepared.mask.clone_from(&editor.mask);
                            prepared.draft = None;
                            item.error.clear();
                            batch.status.clear();
                        }
                        ui.horizontal(|ui| {
                            if ui
                                .add_enabled(
                                    prepared.mask.contains(&255),
                                    egui::Button::new("สร้างตัวอย่างกรอบนี้"),
                                )
                                .clicked()
                            {
                                one_preview = Some(batch.selected);
                            }
                            ui.add_enabled(
                                editor.preview.is_some(),
                                egui::Checkbox::new(&mut editor.before, "เทียบก่อนลบ"),
                            );
                        });
                    } else {
                        ui.label(item.status());
                    }
                });
            });
            if !batch.status.is_empty() {
                ui.label(&batch.status);
            }
            ui.horizontal_wrapped(|ui| {
                if ui
                    .add_enabled(
                        !batch.finished && batch.items.iter().any(|item| item.pending(Phase::Mask)),
                        egui::Button::new("เตรียมรายการค้างอีกครั้ง"),
                    )
                    .clicked()
                {
                    batch.start(Phase::Mask);
                }
                if ui
                    .add_enabled(
                        !batch.finished
                            && batch.items.iter().any(|item| item.pending(Phase::Preview)),
                        egui::Button::new("สร้างตัวอย่างที่เลือกทั้งคิว"),
                    )
                    .clicked()
                {
                    if masks_overlap(&batch.items, false) {
                        batch.status = "มาสก์ที่เลือกซ้อนกัน · แก้มาสก์หรือเอากรอบที่ซ้ำออก".into();
                    } else {
                        batch.start(Phase::Preview);
                    }
                }
                accept = ui
                    .add_enabled(
                        !batch.finished
                            && batch.items.iter().any(|item| {
                                item.included
                                    && item.prepared().is_some_and(|draft| draft.draft.is_some())
                            }),
                        egui::Button::new("ใช้ผลที่เลือก"),
                    )
                    .clicked();
                close = ui.button("กลับไปแก้งาน").clicked();
            });
        });
        if close || modal.should_close() {
            batch.report_open = false;
            batch.editor = None;
        }
        self.clean_batch = batch;
        if let Some(index) = one_preview {
            self.preview_clean_item(ctx, index);
        }
        if accept {
            match self.accept_clean_batch() {
                Ok(count) if count > 0 => {
                    self.clean_batch.report_open = false;
                    self.message(format!("ใช้ผลลบข้อความ {count} กรอบ · เลิกทำได้ทีละหน้า"), false);
                    ctx.request_repaint();
                }
                Ok(_) => {}
                Err(error) => self.clean_batch.status = error.to_string(),
            }
        }
    }
}

fn masks_overlap(items: &[Item], ready_only: bool) -> bool {
    let mut groups: HashMap<Uuid, Vec<(&ProjectPage, &Prepared)>> = HashMap::new();
    for item in items.iter().filter(|item| item.included) {
        if let Some(prepared) = item.prepared()
            && (!ready_only || prepared.draft.is_some())
        {
            groups
                .entry(item.page.id)
                .or_default()
                .push((&item.page, prepared));
        }
    }
    for masks in groups.values().filter(|masks| masks.len() > 1) {
        let (width, height) = masks[0].0.dimensions();
        let width = width as usize;
        let mut occupied = vec![0u64; (width * height as usize).div_ceil(64)];
        for (_, prepared) in masks {
            let area = prepared.area.bounds;
            for (row, mask) in prepared.mask.chunks_exact(area.width as usize).enumerate() {
                let begin = (area.y as usize + row) * width + area.x as usize;
                for (x, byte) in mask.iter().enumerate() {
                    if *byte == 0 {
                        continue;
                    }
                    let pixel = begin + x;
                    let bit = 1 << (pixel % 64);
                    if occupied[pixel / 64] & bit != 0 {
                        return true;
                    }
                    occupied[pixel / 64] |= bit;
                }
            }
        }
    }
    false
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{clean_patch::CleanPatch, document::PixelRect, ocr::Reader};
    use image::{ImageFormat, Rgba, RgbaImage};
    use std::{
        io::Cursor,
        path::{Path, PathBuf},
        time::{Duration, Instant},
    };

    fn add_page(editor: &mut Editor, path: &Path) -> document::Result<Uuid> {
        let page = ProjectPage::import(path)?;
        let id = page.id;
        editor.pages.push(page);
        Ok(id)
    }

    fn show_page(ctx: &egui::Context, editor: &mut Editor, id: Uuid) -> document::Result<()> {
        let page = editor.pages.iter().find(|page| page.id == id).unwrap();
        let prepared = project::load_page(page, editor.artwork_source())?;
        editor.show_page(ctx, id, prepared);
        Ok(())
    }

    fn area(x: u32, y: u32) -> Area {
        Area {
            bounds: PixelRect {
                x,
                y,
                width: 2,
                height: 2,
            },
            png: Vec::new(),
            pixels: RgbaImage::new(2, 2),
        }
    }

    fn completed(x: u32, y: u32, mask: Vec<u8>) -> document::Result<Prepared> {
        let area = Arc::new(area(x, y));
        let mut pixels = RgbaImage::new(2, 2);
        for (pixel, &alpha) in pixels.pixels_mut().zip(&mask) {
            *pixel = Rgba([255, 255, 255, alpha]);
        }
        let mut png = Cursor::new(Vec::new());
        pixels.write_to(&mut png, ImageFormat::Png)?;
        let patch = CleanPatch::stage(area.bounds, png.get_ref(), &mask)?;
        Ok(Prepared {
            area,
            mask,
            draft: Some(Draft {
                patch,
                preview: pixels,
            }),
        })
    }

    #[test]
    fn overlap_and_late_or_stale_work_never_apply_a_patch() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("page.png");
        RgbaImage::new(160, 180).save(&input)?;
        let first = add_page(&mut editor, &input)?;
        let second = add_page(&mut editor, &input)?;
        show_page(&ctx, &mut editor, first)?;
        editor.add_region([10, 10, 20, 20]);
        editor.add_region([12, 12, 20, 20]);
        show_page(&ctx, &mut editor, second)?;
        editor.add_region([10, 10, 20, 20]);
        editor.start_clean_batch(&HashSet::from([first, second]));

        editor.clean_batch.items[0].state = State::Prepared(completed(10, 10, vec![0, 255, 0, 0])?);
        editor.clean_batch.items[1].state = State::Prepared(completed(11, 10, vec![255, 0, 0, 0])?);
        assert!(masks_overlap(&editor.clean_batch.items, false));
        let (sender, result) = std::sync::mpsc::channel();
        let cancel = Arc::new(AtomicBool::new(false));
        editor.clean_batch.active = Some(Active {
            index: 2,
            result,
            cancel: Arc::clone(&cancel),
        });
        editor.clean_batch.stop();
        assert!(cancel.load(Ordering::Relaxed));
        sender.send(Ok(Some(Output::Mask(completed(
            10,
            10,
            vec![255, 0, 0, 0],
        )?))))?;
        editor.poll_clean_batch(&ctx);
        assert!(matches!(editor.clean_batch.items[2].state, State::Waiting));
        assert!(editor.accept_clean_batch().is_err());
        assert!(
            editor
                .pages
                .iter()
                .all(|page| page.clean_patches.is_empty())
        );

        editor.clean_batch.items[1].state = State::Prepared(completed(11, 10, vec![0, 255, 0, 0])?);
        editor.clean_batch.items[2].state = State::Prepared(completed(10, 10, vec![0, 255, 0, 0])?);
        assert!(!masks_overlap(&editor.clean_batch.items, false));
        editor.regions[0].x += 1;
        editor.invalidate_clean_batch();
        editor.regions[0].x -= 1;
        assert!(matches!(editor.clean_batch.items[2].state, State::Stale));
        assert_eq!(editor.accept_clean_batch()?, 2);
        assert!(editor.pages[1].clean_patches.is_empty());
        assert_eq!(editor.pages[0].clean_patches.len(), 2);
        assert_eq!(editor.current_page(), Some(second));
        show_page(&ctx, &mut editor, first)?;
        editor.undo();
        assert!(editor.pages[0].clean_patches.is_empty());
        editor.redo();
        assert_eq!(editor.pages[0].clean_patches.len(), 2);
        assert_eq!(editor.accept_clean_batch()?, 0);
        Ok(())
    }

    #[test]
    fn retry_resets_errors_and_preserves_prepared_items() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("page.png");
        RgbaImage::new(180, 100).save(&path)?;
        let id = add_page(&mut editor, &path)?;
        show_page(&ctx, &mut editor, id)?;
        for index in 0..33 {
            editor.add_region([index, 5, 90, 40]);
        }
        editor.start_clean_batch(&HashSet::from([id]));
        let batch = &mut editor.clean_batch;
        assert_eq!(batch.items.len(), 32);
        batch.stop();
        batch.items[0].state = State::Prepared(completed(1, 1, vec![255; 4])?);
        batch.items[0].error = "leave unchanged".into();
        batch.items[1].state = State::Failed;
        batch.items[1].error = "clear on retry".into();
        batch.start(Phase::Mask);
        assert!(batch.items[1].error.is_empty());
        assert_eq!(batch.items[0].error, "leave unchanged");
        assert!(batch.items[0].prepared().unwrap().draft.is_some());
        Ok(())
    }

    #[test]
    fn model_setup_failure_pauses_the_pass_without_losing_masks() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("page.png");
        RgbaImage::new(160, 180).save(&input)?;
        let page = add_page(&mut editor, &input)?;
        show_page(&ctx, &mut editor, page)?;
        for x in [5, 15, 25] {
            editor.add_region([x, 5, 20, 20]);
        }
        editor.start_clean_batch(&HashSet::from([page]));
        for (index, item) in editor.clean_batch.items.iter_mut().enumerate() {
            let mut draft = completed(5 + index as u32 * 10, 5, vec![255, 0, 0, 0])?;
            if index > 0 {
                draft.draft = None;
            }
            item.state = State::Prepared(draft);
        }
        editor.clean_batch.start(Phase::Preview);
        let (sender, result) = std::sync::mpsc::channel();
        editor.clean_batch.active = Some(Active {
            index: 1,
            result,
            cancel: Arc::new(AtomicBool::new(false)),
        });
        sender.send(Ok(Some(Output::SetupRequired("model unavailable".into()))))?;
        editor.poll_clean_batch(&ctx);
        assert!(!editor.clean_batch.running());
        assert!(editor.clean_batch.report_open);
        assert!(
            editor.clean_batch.items[0]
                .prepared()
                .unwrap()
                .draft
                .is_some()
        );
        assert_eq!(editor.clean_batch.items[1].error, "model unavailable");
        assert_eq!(
            editor.clean_batch.items[2].prepared().unwrap().mask,
            [255, 0, 0, 0]
        );
        editor.clean_batch.start(Phase::Preview);
        assert!(editor.clean_batch.items[1].error.is_empty());
        Ok(())
    }

    fn finish(ctx: &egui::Context, editor: &mut Editor) {
        let deadline = Instant::now() + Duration::from_secs(100);
        while editor.clean_batch.running() {
            editor.poll_clean_batch(ctx);
            assert!(Instant::now() < deadline, "Clean batch timed out");
            std::thread::sleep(Duration::from_millis(20));
        }
        editor.poll_clean_batch(ctx);
        assert!(editor.clean_batch.report_open, "{}", editor.status);
    }

    #[test]
    #[ignore = "requires MOXZK_RUST_DETECT_WORKER, MOXZK_TEST_OCR_IMAGE and the installed LaMa model"]
    fn actual_batch_prepares_reviews_applies_and_saves_patches_by_page() -> document::Result<()> {
        let input =
            PathBuf::from(std::env::var_os("MOXZK_TEST_OCR_IMAGE").ok_or("missing Clean fixture")?);
        let original = std::fs::read(&input)?;
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let first = add_page(&mut editor, &input)?;
        let second = add_page(&mut editor, &input)?;
        let third = add_page(&mut editor, &input)?;
        for id in [first, second, third] {
            show_page(&ctx, &mut editor, id)?;
            editor.add_region([20, 40, 550, 100]);
        }
        editor.start_clean_batch(&HashSet::from([second, first]));
        assert_eq!(
            editor
                .clean_batch
                .items
                .iter()
                .map(|item| item.page.id)
                .collect::<Vec<_>>(),
            [first, second]
        );
        finish(&ctx, &mut editor);

        let worker = editor
            .clean_worker
            .process_id()
            .expect("Clean session remains available");
        let item = editor.clean_batch.items[0]
            .prepared()
            .expect("first prepared");
        let mut expected = item.mask.clone();
        assert!(expected.contains(&255));
        // The tested edit is outside the region's automatic mask but inside its context.
        expected[4] = 255;
        if let State::Prepared(item) = &mut editor.clean_batch.items[0].state {
            item.mask.clone_from(&expected);
        }
        let raw = egui::RawInput {
            screen_rect: Some(egui::Rect::from_min_size(
                egui::Pos2::ZERO,
                egui::vec2(1200.0, 700.0),
            )),
            ..Default::default()
        };
        ctx.run_ui(raw.clone(), |ui| editor.clean_batch_dialogs(ui.ctx()))
            .textures_delta
            .clear();
        editor.clean_batch.report_open = false;
        editor.clean_batch.editor = None;
        editor.clean_batch.open_report();
        ctx.run_ui(raw, |ui| editor.clean_batch_dialogs(ui.ctx()))
            .textures_delta
            .clear();
        assert_eq!(editor.clean_batch.editor.as_ref().unwrap().1.mask, expected);
        editor.preview_clean_item(&ctx, 0);
        finish(&ctx, &mut editor);
        assert!(
            editor.clean_batch.items[0]
                .prepared()
                .unwrap()
                .draft
                .is_some()
        );
        assert!(
            editor.clean_batch.items[1]
                .prepared()
                .unwrap()
                .draft
                .is_none()
        );
        assert_eq!(editor.clean_worker.process_id(), Some(worker));
        editor.clean_batch.start(Phase::Preview);
        finish(&ctx, &mut editor);
        assert!(
            editor
                .clean_batch
                .items
                .iter()
                .all(|item| item.prepared().is_some_and(|draft| draft.draft.is_some()))
        );
        assert!(
            editor
                .pages
                .iter()
                .all(|page| page.clean_patches.is_empty())
        );
        assert_eq!(editor.clean_worker.process_id(), Some(worker));
        assert_eq!(editor.accept_clean_batch()?, 2);
        assert_eq!(editor.current_page(), Some(third));
        assert_eq!(
            editor
                .pages
                .iter()
                .map(|page| page.clean_patches.len())
                .collect::<Vec<_>>(),
            [1, 1, 0]
        );
        show_page(&ctx, &mut editor, second)?;
        editor.undo();
        assert_eq!(
            editor
                .pages
                .iter()
                .map(|page| page.clean_patches.len())
                .collect::<Vec<_>>(),
            [1, 0, 0]
        );
        editor.redo();
        editor.remember_edits();
        let directory = tempfile::tempdir()?;
        let output = directory.path().join("clean.mzk");
        project::save_new(&output, &editor.pages, Reader::Local, None)?;
        let (pages, saved) = project::open(&output)?;
        for page in &pages[..2] {
            assert_eq!(page.clean_patches.len(), 1);
            assert_eq!(project::original_bytes(page, Some(&saved))?, original);
            assert_ne!(
                project::load_page(page, Some(&saved))?.canvas,
                project::load_artwork(page, Some(&saved))?.preview(2048)
            );
        }
        assert!(pages[2].clean_patches.is_empty());

        editor.start_guided_clean(&HashSet::from([third]));
        let deadline = Instant::now() + Duration::from_secs(90);
        while editor.clean_batch.running() {
            assert!(Instant::now() < deadline, "guided Clean timed out");
            editor.poll_clean_batch(&ctx);
            std::thread::sleep(Duration::from_millis(20));
        }
        assert!(
            matches!(editor.clean_batch.items[0].state, State::Applied),
            "{} · {}",
            editor.status,
            editor.clean_batch.items[0].error
        );
        assert_eq!(editor.pages[2].clean_patches.len(), 1);
        assert_eq!(editor.clean_worker.process_id(), Some(worker));
        show_page(&ctx, &mut editor, third)?;
        editor.undo();
        assert!(editor.pages[2].clean_patches.is_empty());
        editor.clear_document();
        assert_eq!(editor.clean_worker.process_id(), None);
        Ok(())
    }
}
