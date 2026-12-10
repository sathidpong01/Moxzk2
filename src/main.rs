#![cfg_attr(
    all(not(debug_assertions), target_os = "windows"),
    windows_subsystem = "windows"
)]

mod automatic_lettering;
mod batch;
mod clean;
mod clean_batch;
mod clean_patch;
mod clean_ui;
mod color_ui;
mod detect;
mod detect_batch;
mod document;
mod edit_history;
mod export;
mod fit_ui;
mod google;
mod google_credential;
mod google_image;
mod google_ocr;
mod google_preferences;
mod google_ui;
mod gpu_ui;
mod guided;
mod model_ui;
mod ocr;
mod ocr_batch;
mod page_ops;
mod paint;
mod paint_ui;
mod project;
mod recovery;
mod search;
mod story;
mod toast;
mod translate;
mod translate_batch;
mod typography_ui;
mod worker;
mod workflow;
mod workflow_cache;
mod workspace_ui;

use clean_patch::CleanPatch;
use document::{Artwork, Lettering, PixelRect, SourceRegion, TextRenderer};
use eframe::egui::{
    self, Color32, Key, Modifiers, Pos2, Rect, TextureHandle, Vec2, ViewportCommand,
};
use image::RgbaImage;
use project::{PreparedArtwork, ProjectPage, SavedProject};
use std::{
    collections::{HashMap, HashSet},
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::{self, Receiver, TryRecvError},
    },
    time::{Duration, Instant},
};
use uuid::Uuid;

const SHELL: Color32 = Color32::from_rgb(33, 34, 39);
const INSPECTOR: Color32 = Color32::from_rgb(50, 51, 57);
const RECOVERY_INTERVAL: Duration = Duration::from_secs(30);
const CANVAS: Color32 = Color32::from_rgb(23, 24, 29);
const BLUE: Color32 = Color32::from_rgb(107, 159, 255);
const SOURCE_COLOR: Color32 = Color32::from_rgb(232, 183, 93);
const ORANGE: Color32 = Color32::from_rgb(255, 154, 86);
const UV: Rect = Rect::from_min_max(Pos2::ZERO, Pos2::new(1.0, 1.0));

#[derive(Clone, Copy, PartialEq, Eq)]
enum ViewTool {
    Select,
    Pan,
    Text,
    Region,
    Brush,
    Eraser,
    Eyedropper,
}

impl ViewTool {
    fn paints(self) -> bool {
        matches!(self, Self::Brush | Self::Eraser)
    }
}

struct CanvasPage {
    id: Uuid,
    artwork: Arc<Artwork>,
    canvas: TextureHandle,
    paint: paint_ui::Tiles,
    requested_clean_patches: Vec<CleanPatch>,
    refreshing_canvas: Option<Receiver<Result<RgbaImage, String>>>,
}

enum Opened {
    Project {
        pages: Vec<ProjectPage>,
        saved: SavedProject,
        first: Option<PreparedArtwork>,
        recovery_slot: Option<Arc<recovery::Slot>>,
    },
    Import {
        pages: Vec<ProjectPage>,
        before: Option<Uuid>,
        failures: Vec<String>,
    },
}

#[derive(Clone, Default)]
struct ObjectSelection {
    lettering: HashSet<Uuid>,
    region: Option<Uuid>,
}

impl ObjectSelection {
    fn lettering(id: Uuid) -> Self {
        Self {
            lettering: HashSet::from([id]),
            region: None,
        }
    }

    fn region(id: Uuid) -> Self {
        Self {
            lettering: HashSet::new(),
            region: Some(id),
        }
    }
}

#[derive(Default)]
struct History {
    selection: ObjectSelection,
    undo: Vec<HistoryEdit>,
    redo: Vec<HistoryEdit>,
}

struct HistoryEdit {
    order: u64,
    change: PageChange,
    memory: Option<story::MemoryEdit>,
    restore: ObjectSelection,
    replay: ObjectSelection,
}

#[derive(Default)]
enum ObjectChange<T> {
    #[default]
    Unchanged,
    Insert(Vec<(usize, T)>),
    Remove(Vec<usize>),
    Replace(Vec<(usize, T)>),
    Sequence(Vec<Self>),
}

impl<T> ObjectChange<T> {
    fn apply(self, objects: &mut Vec<T>) -> Self {
        match self {
            Self::Unchanged => Self::Unchanged,
            Self::Insert(entries) => {
                let mut indices = Vec::with_capacity(entries.len());
                for (index, object) in entries {
                    objects.insert(index, object);
                    indices.push(index);
                }
                Self::Remove(indices)
            }
            Self::Remove(indices) => {
                let mut entries = Vec::with_capacity(indices.len());
                // Remove from the back so the remaining entries retain their indices.
                for index in indices.into_iter().rev() {
                    entries.push((index, objects.remove(index)));
                }
                entries.reverse();
                Self::Insert(entries)
            }
            Self::Replace(entries) => Self::Replace(
                entries
                    .into_iter()
                    .map(|(index, object)| (index, std::mem::replace(&mut objects[index], object)))
                    .collect(),
            ),
            Self::Sequence(changes) => {
                let mut inverses: Vec<_> = changes
                    .into_iter()
                    .map(|change| change.apply(objects))
                    .collect();
                inverses.reverse();
                Self::Sequence(inverses)
            }
        }
    }
}

enum PageChange {
    Objects {
        lettering: ObjectChange<Lettering>,
        regions: ObjectChange<SourceRegion>,
    },
    Reorder(Vec<usize>),
    Clean(ObjectChange<CleanPatch>),
    Paint(paint::Change),
}

impl PageChange {
    fn lettering(edit: ObjectChange<Lettering>) -> Self {
        Self::Objects {
            lettering: edit,
            regions: ObjectChange::Unchanged,
        }
    }

    fn regions(edit: ObjectChange<SourceRegion>) -> Self {
        Self::Objects {
            lettering: ObjectChange::Unchanged,
            regions: edit,
        }
    }
}

enum ProjectChange {
    Owner(Arc<story::Story>),
    Memory(story::MemoryEdit),
    Text(search::TextChange),
    Typography(typography_ui::ProjectTypographyChange),
    PageStructure(page_ops::PageStructureChange<ProjectPage>),
}

struct StoryPreview {
    page: Uuid,
    order: [u8; 32],
    history: u64,
    story: Arc<story::Story>,
    language: google::Language,
    text: String,
}

enum PendingEdit {
    Translation(Lettering),
    StandaloneSource(Lettering),
    Region(SourceRegion),
    Typography(typography_ui::TypographyField, Vec<(usize, Lettering)>),
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum LayerMove {
    Front,
    Forward,
    Backward,
    Back,
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum InspectorTab {
    Properties,
    Layers,
    Search,
    Story,
}

const STORY_NOTES: &str = "project-story-notes";
const STORY_GLOSSARY: &str = "project-story-glossary";

enum CanvasDrag {
    Frames {
        before: Vec<(usize, Lettering)>,
        origin: Pos2,
        resize: bool,
    },
    Marquee {
        origin: Pos2,
        additive: bool,
    },
    DrawRegion {
        origin: Pos2,
    },
    EditRegion {
        before: SourceRegion,
        origin: Pos2,
        resize: bool,
    },
}

struct RenderedLettering {
    frame: Lettering,
    texture: TextureHandle,
    size: Vec2,
    offset: Vec2,
    overflow: bool,
}

type LoadedThumbnails = Vec<(Uuid, Option<RgbaImage>)>;

enum ExportEnd {
    Png,
    Zip(usize),
    Cancelled,
    Overflow {
        page: Uuid,
        frame: Uuid,
        message: String,
    },
}

enum ExportEvent {
    ChooseZip {
        reply: mpsc::Sender<Option<PathBuf>>,
        ready_only: bool,
        count: usize,
    },
    Progress {
        done: usize,
        total: usize,
    },
    End(Result<ExportEnd, String>),
}

struct ExportJob {
    events: Receiver<ExportEvent>,
    cancel: Arc<AtomicBool>,
}

#[derive(Default)]
struct Recovery {
    root: Option<PathBuf>,
    active: Option<ActiveRecovery>,
    checkpoint: Option<Checkpoint>,
    due: Option<Instant>,
    scan: Option<RecoveryScan>,
    entries: Option<Vec<recovery::Entry>>,
    restored: bool,
    closing: bool,
}

struct ActiveRecovery {
    slot: Arc<recovery::Slot>,
    saved: Option<SavedProject>,
}

struct RecoveryScan {
    automatic: bool,
    result: Receiver<Result<Vec<recovery::Entry>, String>>,
}

struct Checkpoint {
    id: Uuid,
    result: Receiver<Result<SavedProject, String>>,
    discard: Option<Arc<recovery::Slot>>,
}

enum RecoveryChoice {
    Restore(Uuid),
    Delete(Uuid),
}

struct Detection {
    page: Uuid,
    lease: page_ops::PageProcessingToken,
    request: detect::Request,
    stage: DetectionStage,
    invalidated: bool,
}

enum DetectionStage {
    Ready,
    Running {
        results: Receiver<Result<Vec<detect::Candidate>, String>>,
        cancel: Arc<AtomicBool>,
    },
    Review {
        choices: Vec<DetectionChoice>,
        selected: Option<usize>,
    },
}

struct DetectionChoice {
    candidate: detect::Candidate,
    included: bool,
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum DetectionAction {
    Start,
    Apply,
    Close,
}

struct OcrReading {
    page: Uuid,
    lease: page_ops::PageProcessingToken,
    region: SourceRegion,
    stage: OcrStage,
    invalidated: bool,
}

enum OcrStage {
    Running {
        results: OcrOutput,
        cancel: Arc<AtomicBool>,
    },
    Review {
        text: String,
        language: String,
        preview: TextureHandle,
        focus: bool,
    },
}

struct Editor {
    pages: Vec<ProjectPage>,
    page: Option<CanvasPage>,
    project: Option<SavedProject>,
    recovery: Recovery,
    opening: Option<Receiver<Result<Opened, String>>>,
    loading_page: Option<(Uuid, Receiver<Result<PreparedArtwork, String>>)>,
    wanted_page: Option<Uuid>,
    loading_thumbnails: Option<Receiver<Result<LoadedThumbnails, String>>>,
    thumbnails: HashMap<Uuid, Option<TextureHandle>>,
    visible_thumbnails: HashSet<Uuid>,
    histories: HashMap<Uuid, History>,
    saving: Option<Receiver<Result<SavedProject, String>>>,
    exporting: Option<ExportJob>,
    detection: Option<Detection>,
    batch_detect: detect_batch::BatchDetect,
    ocr: Option<OcrReading>,
    reader: ocr::Reader,
    guided: guided::Guided,
    project_workflow: Option<workflow::Recipe>,
    machine_workflow: workflow::Recipe,
    ocr_batch: ocr_batch::OcrBatch,
    clean: Option<clean_ui::Session>,
    clean_worker: worker::CleanWorker,
    gpu_check: Option<gpu_ui::GpuCheck>,
    model_settings: model_ui::ModelSettings,
    google_settings: google_ui::GoogleSettings,
    translation: Option<translate::Job>,
    translation_batch: translate_batch::Batch,
    clean_batch: clean_batch::CleanBatch,
    lettering: Vec<Lettering>,
    regions: Vec<SourceRegion>,
    selected: HashSet<Uuid>,
    selected_region: Option<Uuid>,
    rendered: HashMap<Uuid, RenderedLettering>,
    preview_edge: u32,
    drag: Option<CanvasDrag>,
    paint: paint_ui::PaintUi,
    color: color_ui::ColorUi,
    typography: typography_ui::TypographyUi,
    toasts: toast::ToastHost,
    workspace: workspace_ui::WorkspaceState,
    history_popup: edit_history::EditHistoryPopup,
    page_leases: page_ops::PageLeaseTracker,
    unsaved_prompt: page_ops::UnsavedPrompt,
    allow_close: bool,
    renderer: TextRenderer,
    undo: Vec<HistoryEdit>,
    redo: Vec<HistoryEdit>,
    pending_edit: Option<PendingEdit>,
    history_order: u64,
    story: Arc<story::Story>,
    story_before: Option<Arc<story::Story>>,
    project_undo: Vec<(u64, ProjectChange)>,
    project_redo: Vec<(u64, ProjectChange)>,
    story_selection: Option<(Option<Uuid>, Uuid)>,
    story_language: google::Language,
    story_preview: Option<StoryPreview>,
    relayout: bool,
    focus_editor: bool,
    focus_source: bool,
    focus_fit: Option<(Uuid, Uuid)>,
    selected_fit: Option<fit_ui::SelectedFit>,
    inspector_tab: InspectorTab,
    search: search::Search,
    layer_anchor: Option<Uuid>,
    reveal_layer: bool,
    tool: ViewTool,
    zoom: f32,
    pan: Vec2,
    status: String,
    problem: bool,
    screenshot: Option<PathBuf>,
    probe_frames: u32,
}

impl Editor {
    fn new(ctx: &egui::Context) -> Self {
        egui_extras::install_image_loaders(ctx);
        let mut visuals = egui::Visuals::dark();
        visuals.panel_fill = SHELL;
        visuals.selection.bg_fill = Color32::from_rgb(45, 76, 122);
        visuals.window_fill = SHELL;
        ctx.set_visuals(visuals);
        let renderer = TextRenderer::new();
        let installed_fonts = renderer.installed_families();
        Self {
            pages: Vec::new(),
            page: None,
            project: None,
            recovery: Recovery::default(),
            opening: None,
            loading_page: None,
            wanted_page: None,
            loading_thumbnails: None,
            thumbnails: HashMap::new(),
            visible_thumbnails: HashSet::new(),
            histories: HashMap::new(),
            saving: None,
            exporting: None,
            detection: None,
            batch_detect: detect_batch::BatchDetect::default(),
            ocr: None,
            reader: ocr::Reader::default(),
            guided: guided::Guided::default(),
            project_workflow: None,
            machine_workflow: workflow::Recipe::default(),
            ocr_batch: ocr_batch::OcrBatch::default(),
            clean: None,
            clean_worker: worker::CleanWorker::default(),
            gpu_check: None,
            model_settings: model_ui::ModelSettings::default(),
            google_settings: google_ui::GoogleSettings::default(),
            translation: None,
            translation_batch: translate_batch::Batch::default(),
            clean_batch: clean_batch::CleanBatch::default(),
            lettering: Vec::new(),
            regions: Vec::new(),
            selected: HashSet::new(),
            selected_region: None,
            rendered: HashMap::new(),
            preview_edge: 0,
            drag: None,
            paint: paint_ui::PaintUi::default(),
            color: color_ui::ColorUi::default(),
            typography: typography_ui::TypographyUi::new(installed_fonts),
            toasts: toast::ToastHost::default(),
            workspace: workspace_ui::WorkspaceState::default(),
            history_popup: edit_history::EditHistoryPopup::default(),
            page_leases: page_ops::PageLeaseTracker::default(),
            unsaved_prompt: page_ops::UnsavedPrompt::default(),
            allow_close: false,
            renderer,
            undo: Vec::new(),
            redo: Vec::new(),
            pending_edit: None,
            history_order: 0,
            story: Arc::default(),
            story_before: None,
            project_undo: Vec::new(),
            project_redo: Vec::new(),
            story_selection: None,
            story_language: google_preferences::Preferences::default().language,
            story_preview: None,
            relayout: false,
            focus_editor: false,
            focus_source: false,
            focus_fit: None,
            selected_fit: None,
            inspector_tab: InspectorTab::Properties,
            search: search::Search::default(),
            layer_anchor: None,
            reveal_layer: false,
            tool: ViewTool::Select,
            zoom: 1.0,
            pan: Vec2::ZERO,
            status: String::new(),
            problem: false,
            screenshot: None,
            probe_frames: 0,
        }
    }

    fn current_page(&self) -> Option<Uuid> {
        self.page.as_ref().map(|page| page.id)
    }

    fn current_edits(&self) -> Option<(Uuid, project::PageEditsRef<'_>)> {
        self.current_page().and_then(|id| {
            let page = self.pages.iter().find(|page| page.id == id)?;
            Some((
                id,
                project::PageEditsRef {
                    lettering: &self.lettering,
                    regions: &self.regions,
                    clean_patches: &page.clean_patches,
                    paint_tiles: &page.paint_tiles,
                },
            ))
        })
    }

    fn remember_edits(&mut self) {
        if let Some(id) = self.current_page()
            && let Some(page) = self.pages.iter_mut().find(|page| page.id == id)
        {
            page.lettering.clone_from(&self.lettering);
            page.regions.clone_from(&self.regions);
        }
    }

    fn leave_page(&mut self) {
        self.stop_selected_fit(true);
        self.color.reset_page();
        self.typography.reset_page();
        self.cancel_canvas_gesture();
        self.story_selection = None;
        self.end_edit();
        self.remember_edits();
        if let Some(page) = self.page.take() {
            let history = History {
                selection: ObjectSelection {
                    lettering: std::mem::take(&mut self.selected),
                    region: self.selected_region.take(),
                },
                undo: std::mem::take(&mut self.undo),
                redo: std::mem::take(&mut self.redo),
            };
            self.histories.insert(page.id, history);
        }
        self.lettering.clear();
        self.regions.clear();
        self.selected.clear();
        self.selected_region = None;
        self.layer_anchor = None;
        self.reveal_layer = false;
        self.rendered.clear();
        self.relayout = false;
        self.focus_editor = false;
        self.focus_source = false;
        self.tool = ViewTool::Select;
    }

    fn show_page(&mut self, ctx: &egui::Context, id: Uuid, mut prepared: PreparedArtwork) -> bool {
        self.leave_page();
        let page = self
            .pages
            .iter_mut()
            .find(|page| page.id == id)
            .expect("selected page exists");
        let repaired = prepared.apply_thumbnail_repair(page);
        if repaired {
            self.thumbnails.remove(&id);
            self.loading_thumbnails = None;
        }
        self.lettering = page.lettering.clone();
        self.regions = page.regions.clone();
        self.page = Some(CanvasPage {
            id,
            artwork: Arc::new(prepared.artwork),
            canvas: texture(ctx, "page-artwork", &prepared.canvas),
            paint: prepared
                .paint
                .into_iter()
                .map(|(tile, pixels)| (tile.origin(), (tile, texture(ctx, "page-paint", &pixels))))
                .collect(),
            requested_clean_patches: page.clean_patches.clone(),
            refreshing_canvas: None,
        });
        if let Some(history) = self.histories.remove(&id) {
            self.restore_selection(history.selection);
            self.undo = history.undo;
            self.redo = history.redo;
        } else {
            self.selected
                .extend(self.lettering.last().map(|frame| frame.id));
        }
        if let Some((page, frame)) = self.focus_fit
            && page == id
        {
            self.select_lettering(Some(frame), false);
        }
        self.relayout = !self.lettering.is_empty();
        if let Some(saved) = self.workspace.viewports.get(&id).copied() {
            self.pan = saved.pan;
            if saved.fit_to_page {
                self.zoom = 1.0;
                self.pan = Vec2::ZERO;
            }
            self.workspace
                .zoom_bar
                .notify_viewport_activity(Instant::now());
        } else {
            self.fit_view();
        }
        self.focus_pending_workflow_issue(id);
        self.focus_search_result(id);
        repaired
    }

    fn accept_opened(&mut self, ctx: &egui::Context, opened: Opened) {
        match opened {
            Opened::Project {
                pages,
                saved,
                first,
                recovery_slot,
            } => {
                self.clear_document();
                self.pages = pages;
                self.reader = saved.reader;
                self.project_workflow = saved.recipe;
                self.story = Arc::clone(&saved.story);
                if let Some(slot) = recovery_slot {
                    self.recovery.restored = true;
                    self.recovery.active = Some(ActiveRecovery {
                        slot,
                        saved: Some(saved),
                    });
                } else {
                    self.project = Some(saved);
                }
                let repaired = if let Some(first) = first {
                    self.show_page(ctx, self.pages[0].id, first)
                } else {
                    false
                };
                let workflow_notice = if !self.recovery.restored {
                    self.restore_workflow_run()
                } else {
                    None
                };
                self.message(
                    if self.recovery.restored {
                        "กู้คืนงานแล้ว · Ctrl+S เพื่อเลือกไฟล์บันทึกใหม่".to_owned()
                    } else if let Some(notice) = workflow_notice {
                        notice
                    } else if repaired {
                        "เปิดโปรเจกต์และสร้างรูปย่อใหม่แล้ว".to_owned()
                    } else {
                        "เปิดโปรเจกต์แล้ว".to_owned()
                    },
                    false,
                );
            }
            Opened::Import {
                pages,
                before,
                failures,
            } => {
                let first = pages.first().map(|page| page.id);
                let count = pages.len();
                if count > 0 {
                    let previous_selection = self.wanted_page.or_else(|| self.current_page());
                    let change = page_ops::PageStructureChange::insert_before(
                        &self.pages,
                        before,
                        pages,
                        previous_selection,
                    );
                    let mut selected = previous_selection;
                    let inverse =
                        change.apply(&mut self.pages, &mut selected, &mut self.page_leases);
                    let order = self.next_history_order();
                    self.push_project_change(order, ProjectChange::PageStructure(inverse));
                    if first.is_some() {
                        self.wanted_page = first;
                    }
                }
                if let Some(problem) = failures.first() {
                    self.message(
                        format!(
                            "นำเข้าได้ {count} ภาพ · ข้าม {} ภาพ · {problem}",
                            failures.len()
                        ),
                        true,
                    );
                } else {
                    self.message(format!("นำเข้าแล้ว {count} ภาพ"), false);
                }
            }
        }
    }

    fn clear_document(&mut self) {
        self.search = search::Search::default();
        if let Some(OcrReading {
            stage: OcrStage::Running { cancel, .. },
            ..
        }) = self.ocr.take()
        {
            cancel.store(true, Ordering::Relaxed);
        }
        self.translation = None;
        self.translation_batch = translate_batch::Batch::default();
        self.batch_detect = detect_batch::BatchDetect::default();
        self.ocr_batch = ocr_batch::OcrBatch::default();
        self.clean = None;
        self.clean_batch = clean_batch::CleanBatch::default();
        self.gpu_check = None;
        self.clean_worker.release();
        self.reader = ocr::Reader::default();
        self.guided.reset_for_document();
        self.project_workflow = None;
        self.retire_recovery();
        self.recovery.restored = false;
        self.leave_page();
        self.selected_fit = None;
        self.story = Arc::default();
        self.project_undo.clear();
        self.project_redo.clear();
        self.story_selection = None;
        self.story_preview = None;
        self.history_order = 0;
        self.pages.clear();
        self.project = None;
        self.wanted_page = None;
        self.focus_fit = None;
        self.loading_page = None;
        self.histories.clear();
        self.thumbnails.clear();
        self.workspace.clear_viewports();
        self.page_leases.clear();
        self.loading_thumbnails = None;
        self.visible_thumbnails.clear();
    }

    fn request_new_project(&mut self, ctx: &egui::Context) {
        if self.file_operation_running() {
            return;
        }
        let prior = ctx.memory(|m| m.focused());
        if let Some(action) = self.unsaved_prompt.request(
            page_ops::PendingFileAction::NewProject,
            self.dirty(),
            prior,
        ) {
            self.execute_pending_file_action(ctx, action);
        }
    }

    fn execute_pending_file_action(
        &mut self,
        ctx: &egui::Context,
        action: page_ops::PendingFileAction,
    ) {
        match action {
            page_ops::PendingFileAction::NewProject => {
                self.clear_document();
                self.message("เริ่มโปรเจกต์ใหม่แล้ว", false);
            }
            page_ops::PendingFileAction::OpenProject(Some(path)) => {
                self.begin_open(ctx, path);
            }
            page_ops::PendingFileAction::OpenProject(None) => {
                if let Some(path) = rfd::FileDialog::new()
                    .set_title("เปิดโปรเจกต์")
                    .add_filter("โปรเจกต์ Moxzk", &["mzk"])
                    .pick_file()
                {
                    self.begin_open(ctx, path);
                }
            }
            page_ops::PendingFileAction::CloseApp => {
                self.allow_close = true;
                ctx.send_viewport_cmd(egui::ViewportCommand::Close);
            }
            page_ops::PendingFileAction::RecoverProject(_id) => {
                self.show_recovery(ctx, false);
            }
        }
    }

    fn handle_unsaved_decision(
        &mut self,
        ctx: &egui::Context,
        decision: page_ops::UnsavedDecision,
    ) {
        match decision {
            page_ops::UnsavedDecision::Proceed(action) => {
                self.execute_pending_file_action(ctx, action);
            }
            page_ops::UnsavedDecision::StartSave => {
                self.save(ctx, false);
                if self.saving.is_none()
                    && let Some(cancelled) = self.unsaved_prompt.on_save_cancelled()
                {
                    self.handle_unsaved_decision(ctx, cancelled);
                }
            }
            page_ops::UnsavedDecision::Aborted { message } => {
                self.message(message, false);
            }
        }
    }

    fn artwork_source(&self) -> Option<&SavedProject> {
        self.project.as_ref().or_else(|| {
            self.recovery
                .active
                .as_ref()
                .and_then(|draft| draft.saved.as_ref())
        })
    }

    fn retire_recovery(&mut self) {
        self.recovery.due = None;
        let Some(draft) = self.recovery.active.take() else {
            return;
        };
        if let Some(job) = &mut self.recovery.checkpoint
            && job.id == draft.slot.id
        {
            job.discard = Some(draft.slot);
        } else if let Err(error) = draft.slot.discard() {
            self.message(format!("ลบสำเนากู้คืนไม่สำเร็จ · {error}"), true);
        }
    }

    fn show_recovery(&mut self, ctx: &egui::Context, automatic: bool) {
        if self.file_operation_running() || self.recovery.scan.is_some() {
            return;
        }
        let Some(root) = self.recovery.root.clone() else {
            return;
        };
        self.recovery.scan = Some(RecoveryScan {
            automatic,
            result: background(ctx, move || recovery::abandoned(&root)),
        });
    }

    fn poll_recovery(&mut self, ctx: &egui::Context) {
        if let Some(result) = self
            .recovery
            .checkpoint
            .as_ref()
            .and_then(|job| take_result(&job.result))
        {
            let job = self.recovery.checkpoint.take().unwrap();
            if let Some(slot) = job.discard {
                if let Err(error) = slot.discard() {
                    self.message(format!("ลบสำเนากู้คืนไม่สำเร็จ · {error}"), true);
                }
            } else if let Some(active) = &mut self.recovery.active
                && active.slot.id == job.id
            {
                match result {
                    Ok(saved) => active.saved = Some(saved),
                    Err(error) => self.message(format!("เก็บสำเนากู้คืนไม่สำเร็จ · {error}"), true),
                }
            }
        }

        if let Some((automatic, result)) = self
            .recovery
            .scan
            .as_ref()
            .and_then(|scan| take_result(&scan.result).map(|result| (scan.automatic, result)))
        {
            self.recovery.scan = None;
            if !automatic || (self.pages.is_empty() && !self.dirty() && self.opening.is_none()) {
                match result {
                    Ok(entries) if !entries.is_empty() || !automatic => {
                        self.recovery.entries = Some(entries)
                    }
                    Ok(_) => {}
                    Err(error) => self.message(format!("อ่านรายการกู้คืนไม่สำเร็จ · {error}"), true),
                }
            }
        }

        if self.recovery.closing {
            if self.recovery.checkpoint.is_none() {
                ctx.send_viewport_cmd(ViewportCommand::Close);
            }
            return;
        }
        let Some(root) = self.recovery.root.clone() else {
            return;
        };
        if !self.dirty() {
            self.retire_recovery();
            return;
        }
        let current = self.current_edits();
        if self
            .recovery
            .active
            .as_ref()
            .and_then(|draft| draft.saved.as_ref())
            .is_some_and(|saved| {
                saved.matches(
                    &self.pages,
                    (self.reader, &self.story, self.project_workflow),
                    current,
                )
            })
        {
            self.recovery.due = None;
            return;
        }
        if self.recovery.checkpoint.is_some() {
            return;
        }
        let now = Instant::now();
        let due = *self.recovery.due.get_or_insert(now + RECOVERY_INTERVAL);
        if now < due {
            ctx.request_repaint_after(due - now);
            return;
        }
        if self.file_operation_running() || self.recovery.entries.is_some() || self.drag.is_some() {
            return;
        }

        self.recovery.due = Some(now + RECOVERY_INTERVAL);
        ctx.request_repaint_after(RECOVERY_INTERVAL);
        if self.recovery.active.is_none() {
            let title = self
                .project
                .as_ref()
                .and_then(|p| p.path.file_name())
                .map(|name| name.to_string_lossy())
                .or_else(|| self.pages.first().map(|page| page.name.as_str().into()))
                .unwrap_or_else(|| "โปรเจกต์ยังไม่ได้บันทึก".into());
            match recovery::Slot::create(&root, &title) {
                Ok(slot) => {
                    self.recovery.active = Some(ActiveRecovery {
                        slot: Arc::new(slot),
                        saved: None,
                    })
                }
                Err(error) => {
                    self.message(format!("สร้างสำเนากู้คืนไม่สำเร็จ · {error}"), true);
                    return;
                }
            }
        }
        self.remember_edits();
        let source = self.artwork_source().cloned();
        let pages = self.pages.clone();
        let draft = self.recovery.active.as_ref().unwrap();
        let slot = Arc::clone(&draft.slot);
        let saved = draft.saved.clone();
        let reader = self.reader;
        let story = Arc::clone(&self.story);
        let recipe = self.project_workflow;
        self.recovery.checkpoint = Some(Checkpoint {
            id: slot.id,
            discard: None,
            result: background(ctx, move || {
                slot.checkpoint(&pages, (reader, &story, recipe), source.as_ref(), saved)
            }),
        });
    }

    fn recovery_dialog(&mut self, ctx: &egui::Context) {
        let Some(entries) = &self.recovery.entries else {
            return;
        };
        let mut action = None;
        let modal = egui::Modal::new(egui::Id::unique("recovery-list")).show(ctx, |ui| {
            ui.set_min_width(420.0);
            ui.heading("กู้คืนงานที่ยังไม่บันทึก");
            if entries.is_empty() {
                ui.label("ไม่มีสำเนากู้คืนจากงานที่ปิดผิดปกติ");
            } else {
                ui.label("เมื่องานกลับมาแล้ว ให้กด Ctrl+S เพื่อเลือกไฟล์บันทึกใหม่");
                egui::ScrollArea::vertical()
                    .max_height(320.0)
                    .show(ui, |ui| {
                        for entry in entries {
                            ui.push_id(entry.id, |ui| {
                                let age = entry
                                    .updated
                                    .elapsed()
                                    .map_or(0, |elapsed| elapsed.as_secs() / 60);
                                ui.strong(&entry.title);
                                ui.horizontal(|ui| {
                                    ui.label(format!(
                                        "{age} นาทีที่แล้ว · {:.1} MiB",
                                        entry.size as f64 / 1048576.0
                                    ));
                                    if ui.button("กู้คืน").clicked() {
                                        action = Some(RecoveryChoice::Restore(entry.id));
                                    }
                                    if ui.button("ลบสำเนา").clicked() {
                                        action = Some(RecoveryChoice::Delete(entry.id));
                                    }
                                });
                                ui.separator();
                            });
                        }
                    });
            }
            if ui.button("ภายหลัง").clicked() {
                ui.close();
            }
        });
        if modal.should_close() {
            self.recovery.entries = None;
        }
        let Some(root) = self.recovery.root.clone() else {
            return;
        };
        match action {
            Some(RecoveryChoice::Restore(id)) if self.confirm_discard("กู้คืนโปรเจกต์") =>
            {
                self.recovery.entries = None;
                self.opening = Some(background(ctx, move || {
                    let slot = Arc::new(recovery::Slot::claim(&root, id)?);
                    let (pages, saved) = project::open(&slot.path())?;
                    let first = pages
                        .first()
                        .map(|page| project::load_page(page, Some(&saved)))
                        .transpose()?;
                    Ok(Opened::Project {
                        pages,
                        saved,
                        first,
                        recovery_slot: Some(slot),
                    })
                }));
                self.message("กำลังเปิดสำเนากู้คืน…", false);
            }
            Some(RecoveryChoice::Delete(id))
                if rfd::MessageDialog::new()
                    .set_title("ลบสำเนากู้คืน")
                    .set_description("ต้องการลบสำเนากู้คืนนี้หรือไม่?")
                    .set_buttons(rfd::MessageButtons::YesNo)
                    .show()
                    == rfd::MessageDialogResult::Yes =>
            {
                match recovery::Slot::claim(&root, id).and_then(|slot| slot.discard()) {
                    Ok(()) => {
                        if let Some(entries) = &mut self.recovery.entries {
                            entries.retain(|entry| entry.id != id);
                        }
                    }
                    Err(error) => self.message(format!("ลบสำเนากู้คืนไม่สำเร็จ · {error}"), true),
                }
            }
            _ => {}
        }
    }

    fn start_page_load(&mut self, ctx: &egui::Context) {
        if self.loading_page.is_some() || self.opening.is_some() {
            return;
        }
        let Some(id) = self.wanted_page else { return };
        let Some(page) = self.pages.iter().find(|page| page.id == id).cloned() else {
            self.wanted_page = None;
            return;
        };
        self.cancel_canvas_gesture();
        let saved = self.artwork_source().cloned();
        self.loading_page = Some((
            id,
            background(ctx, move || project::load_page(&page, saved.as_ref())),
        ));
    }

    fn move_page(&mut self, offset: isize) {
        if self.file_operation_running() {
            return;
        }
        if let Some(at) = self
            .pages
            .iter()
            .position(|page| Some(page.id) == self.current_page())
            && let Some(target) = at
                .checked_add_signed(offset)
                .filter(|index| *index < self.pages.len())
        {
            let page_id = self.pages[at].id;
            let mut selected = Some(page_id);
            let inverse = page_ops::PageStructureChange::move_page(page_id, at, target).apply(
                &mut self.pages,
                &mut selected,
                &mut self.page_leases,
            );
            let order = self.next_history_order();
            self.push_project_change(order, ProjectChange::PageStructure(inverse));
        }
    }

    fn remove_page(&mut self, ctx: &egui::Context) {
        if self.file_operation_running() {
            return;
        }
        let Some(at) = self
            .pages
            .iter()
            .position(|page| Some(page.id) == self.current_page())
        else {
            return;
        };
        let removed_id = self.pages[at].id;
        self.leave_page();
        let mut selected = Some(removed_id);
        let inverse = page_ops::PageStructureChange::remove_at(at, Some(removed_id)).apply(
            &mut self.pages,
            &mut selected,
            &mut self.page_leases,
        );
        self.project_redo.retain_mut(|(_, change)| {
            if let ProjectChange::Text(change) = change {
                change.remove_page(removed_id);
                !change.is_empty()
            } else if let ProjectChange::Typography(change) = change {
                change.remove_page(removed_id);
                !change.is_empty()
            } else {
                true
            }
        });
        let order = self.next_history_order();
        self.push_project_change(order, ProjectChange::PageStructure(inverse));
        self.histories.remove(&removed_id);
        self.thumbnails.remove(&removed_id);
        self.workspace.remove_page_viewport(removed_id);
        self.invalidate_batch_detection();
        self.invalidate_ocr_batch();
        self.invalidate_clean_batch();
        self.wanted_page = selected;
        self.start_page_load(ctx);
        self.message("นำหน้าออกจากโปรเจกต์แล้ว", false);
    }

    fn message(&mut self, text: impl Into<String>, problem: bool) {
        let message = text.into();
        self.status = message.clone();
        self.problem = problem;
        if message.trim().is_empty() {
            return;
        }
        let kind = if problem {
            toast::ToastKind::Error
        } else if message.contains("คำเตือน") || message.contains("ค้าง") {
            toast::ToastKind::Warning
        } else if message.ends_with("แล้ว") || message.contains("สำเร็จ") {
            toast::ToastKind::Success
        } else {
            toast::ToastKind::Info
        };
        let (title, detail) = if let Some((head, tail)) = message.split_once('\n') {
            (head.trim().to_owned(), Some(tail.trim().to_owned()))
        } else if problem && message.chars().count() > 90 {
            let short: String = message.chars().take(88).collect();
            (format!("{short}…"), Some(message))
        } else {
            (message, None)
        };
        self.toasts.publish(kind, title, detail);
    }

    fn modal_open(&self) -> bool {
        self.recovery.entries.is_some()
            || self.clean.is_some()
            || self.batch_detect.modal_open()
            || self.ocr_batch.modal_open()
            || self.clean_batch.modal_open()
            || self.translation_batch.modal_open()
            || self.guided_modal()
            || self.model_settings.open
            || self.google_settings.open
            || self.unsaved_prompt.is_open()
            || self.recovery.closing
            || self
                .ocr
                .as_ref()
                .is_some_and(|reading| matches!(reading.stage, OcrStage::Review { .. }))
            || self
                .detection
                .as_ref()
                .is_some_and(|d| !matches!(d.stage, DetectionStage::Running { .. }))
    }

    fn batch_running(&self) -> bool {
        self.batch_detect.running()
            || self.ocr_batch.running()
            || self.clean_batch.running()
            || self.translation_batch.running()
            || self.guided_fit_running()
            || self.selected_fit.is_some()
    }

    fn file_operation_running(&self) -> bool {
        self.opening.is_some()
            || self.loading_page.is_some()
            || self.saving.is_some()
            || self.exporting.is_some()
            || self.model_settings.busy()
            || self.google_settings.busy()
            || self.clean.is_some()
            || self
                .ocr
                .as_ref()
                .is_some_and(|reading| matches!(reading.stage, OcrStage::Running { .. }))
            || self
                .detection
                .as_ref()
                .is_some_and(|detect| matches!(detect.stage, DetectionStage::Running { .. }))
    }

    fn dirty(&self) -> bool {
        let current = self.current_edits();
        match &self.project {
            Some(saved) => !saved.matches(
                &self.pages,
                (self.reader, &self.story, self.project_workflow),
                current,
            ),
            None => {
                !self.pages.is_empty()
                    || !self.story.is_empty()
                    || self.reader != ocr::Reader::default()
                    || self.project_workflow.is_some()
                    || self.recovery.restored
            }
        }
    }

    fn confirm_discard(&self, title: &str) -> bool {
        !self.dirty()
            || rfd::MessageDialog::new()
                .set_title(title)
                .set_description("โปรเจกต์มีงานที่ยังไม่ได้บันทึก ต้องการละทิ้งงานนี้หรือไม่?")
                .set_buttons(rfd::MessageButtons::YesNo)
                .show()
                == rfd::MessageDialogResult::Yes
    }

    fn open(&mut self, ctx: &egui::Context) {
        if self.file_operation_running() {
            return;
        }
        let Some(path) = rfd::FileDialog::new()
            .set_title("เปิดโปรเจกต์")
            .add_filter("โปรเจกต์ Moxzk", &["mzk"])
            .pick_file()
        else {
            return;
        };
        let prior = ctx.memory(|m| m.focused());
        if let Some(action) = self.unsaved_prompt.request(
            page_ops::PendingFileAction::OpenProject(Some(path)),
            self.dirty(),
            prior,
        ) {
            self.execute_pending_file_action(ctx, action);
        }
    }

    fn begin_open(&mut self, ctx: &egui::Context, path: PathBuf) {
        let root = self.recovery.root.clone();
        self.opening = Some(background(ctx, move || {
            if root
                .as_ref()
                .is_some_and(|root| recovery::owns_path(root, &path))
            {
                return Err("เปิดไฟล์นี้ผ่านเมนูกู้คืนงานที่ยังไม่บันทึก".into());
            }
            let (pages, saved) = project::open(&path)?;
            let first = pages
                .first()
                .map(|page| project::load_page(page, Some(&saved)))
                .transpose()?;
            Ok(Opened::Project {
                pages,
                saved,
                first,
                recovery_slot: None,
            })
        }));
        self.message("กำลังเปิดโปรเจกต์…", false);
    }

    fn import(&mut self, ctx: &egui::Context, before: Option<Uuid>) {
        if self.file_operation_running() {
            return;
        }
        let title = if before.is_some() {
            "แทรกภาพก่อนหน้าที่เลือก"
        } else {
            "นำเข้าภาพต่อท้าย"
        };
        let Some(paths) = rfd::FileDialog::new()
            .set_title(title)
            .add_filter("ภาพ", &["png", "jpg", "jpeg", "webp"])
            .pick_files()
        else {
            return;
        };
        self.begin_import(ctx, paths, before);
    }

    fn begin_import(&mut self, ctx: &egui::Context, mut paths: Vec<PathBuf>, before: Option<Uuid>) {
        page_ops::natural_sort_paths(&mut paths);
        self.opening = Some(background(ctx, move || Ok(import_pages(&paths, before))));
        self.message("กำลังนำเข้าภาพ…", false);
    }

    fn can_save(&self) -> bool {
        !self.pages.is_empty()
            || !self.story.is_empty()
            || self.project.is_some()
            || self.recovery.restored
            || self.reader != ocr::Reader::default()
            || self.project_workflow.is_some()
    }

    fn save(&mut self, ctx: &egui::Context, save_as: bool) {
        if self.file_operation_running() || !self.can_save() {
            return;
        }
        self.cancel_drag();
        self.end_edit();
        self.typography.close_popups();
        self.remember_edits();
        let destination = if save_as || self.project.is_none() {
            let stem = self
                .project
                .as_ref()
                .and_then(|p| p.path.file_stem())
                .or_else(|| {
                    self.recovery
                        .active
                        .as_ref()
                        .filter(|_| self.recovery.restored)
                        .and_then(|draft| Path::new(&draft.slot.title).file_stem())
                })
                .or_else(|| {
                    self.pages
                        .first()
                        .and_then(|page| Path::new(&page.name).file_stem())
                })
                .unwrap_or_else(|| std::ffi::OsStr::new("Moxzk"))
                .to_string_lossy();
            let filename = if self.recovery.restored {
                format!("{stem}-recovered.mzk")
            } else {
                format!("{stem}.mzk")
            };
            let Some(path) = rfd::FileDialog::new()
                .set_title("บันทึกโปรเจกต์")
                .set_file_name(filename)
                .add_filter("โปรเจกต์ Moxzk", &["mzk"])
                .save_file()
            else {
                return;
            };
            let path = match path.extension() {
                Some(ext) if ext.eq_ignore_ascii_case("mzk") => path,
                None => path.with_extension("mzk"),
                Some(_) => {
                    self.message("เลือกชื่อไฟล์โปรเจกต์ที่ลงท้ายด้วย .mzk", true);
                    return;
                }
            };
            Some(path)
        } else {
            None
        };
        let saved = self.project.clone();
        let source = self.artwork_source().cloned();
        let root = self.recovery.root.clone();
        let pages = self.pages.clone();
        let reader = self.reader;
        let story = Arc::clone(&self.story);
        let recipe = self.project_workflow;
        self.saving = Some(background(ctx, move || {
            let metadata = (reader, &story, recipe);
            if let Some(path) = destination {
                if root
                    .as_ref()
                    .is_some_and(|root| recovery::owns_path(root, &path))
                {
                    return Err("เลือกที่บันทึกโปรเจกต์นอกโฟลเดอร์กู้คืน".into());
                }
                if let Some(saved) = saved
                    && path
                        .canonicalize()
                        .is_ok_and(|absolute| absolute == saved.path)
                {
                    return project::save(saved, &pages, metadata);
                }
                project::save_new(&path, &pages, metadata, source.as_ref())
            } else {
                project::save(
                    saved.expect("Save has an existing project"),
                    &pages,
                    metadata,
                )
            }
        }));
        self.message("กำลังบันทึกโปรเจกต์…", false);
    }

    fn refresh_layers(&mut self, ctx: &egui::Context) {
        if !std::mem::take(&mut self.relayout) {
            return;
        }
        // Budget the GPU preview cache as a whole; export uses the original resolution.
        let count = self.lettering.len().max(1).next_power_of_two();
        let edge = (((64 * 1024 * 1024 / (4 * count)) as f32).sqrt() as u32).min(2048);
        if edge != self.preview_edge {
            self.rendered.clear();
            self.preview_edge = edge;
        }
        let visible_ids: HashSet<_> = self
            .lettering
            .iter()
            .filter(|frame| !frame.text.trim().is_empty())
            .map(|frame| frame.id)
            .collect();
        self.rendered.retain(|id, _| visible_ids.contains(id));
        let page = self.current_page();
        for frame in self
            .lettering
            .iter()
            .filter(|frame| visible_ids.contains(&frame.id))
        {
            let mut preview;
            let frame = if let Some((outline, color)) =
                self.color
                    .frame_preview(page, frame.id, self.selected.contains(&frame.id))
            {
                preview = frame.clone();
                if outline {
                    preview.outline_color = color;
                } else {
                    preview.fill_color = color;
                }
                &preview
            } else {
                frame
            };
            if self
                .rendered
                .get(&frame.id)
                .is_some_and(|rendered| rendered.frame.same_raster(frame))
            {
                continue;
            }
            let layer = self.renderer.render(frame);
            let size = egui::vec2(layer.pixels.width() as f32, layer.pixels.height() as f32);
            let image_edge = layer.pixels.width().max(layer.pixels.height());
            let preview = if image_edge > edge {
                let scale = edge as f32 / image_edge as f32;
                image::imageops::resize(
                    &layer.pixels,
                    (size.x * scale).round().max(1.0) as u32,
                    (size.y * scale).round().max(1.0) as u32,
                    image::imageops::FilterType::Triangle,
                )
            } else {
                layer.pixels
            };
            self.rendered.insert(
                frame.id,
                RenderedLettering {
                    frame: frame.clone(),
                    texture: texture(ctx, "lettering", &preview),
                    size,
                    offset: egui::vec2(
                        (layer.x - i64::from(frame.x)) as f32,
                        (layer.y - i64::from(frame.y)) as f32,
                    ),
                    overflow: layer.overflow,
                },
            );
        }
    }

    fn lettering_index(&self, id: Uuid) -> Option<usize> {
        self.lettering.iter().position(|frame| frame.id == id)
    }

    fn single_selection(&self) -> Option<Uuid> {
        self.selected
            .iter()
            .copied()
            .next()
            .filter(|_| self.selected.len() == 1)
    }

    fn select_lettering(&mut self, id: Option<Uuid>, focus: bool) {
        self.set_lettering_selection(id.into_iter().collect());
        self.focus_editor = id.is_some() && focus;
    }

    fn read_source(&mut self, ctx: &egui::Context, index: usize) {
        if self.guided_run_locked() {
            return;
        }
        if self.reader == ocr::Reader::Google {
            self.begin_google_read(ctx, index);
            return;
        }
        if self.file_operation_running()
            || self.detection.is_some()
            || self.ocr.is_some()
            || self.batch_running()
        {
            return;
        }
        self.cancel_drag();
        self.end_edit();
        let Some(view) = self.page.as_ref() else {
            return;
        };
        let region = self.regions[index].clone();
        let page = self
            .pages
            .iter()
            .find(|page| page.id == view.id)
            .unwrap()
            .clone();
        let saved = self.artwork_source().cloned();
        let page_id = page.id;
        let (results, cancel) = launch_ocr(ctx, page, saved, region.clone(), self.reader);
        let lease = self.page_leases.capture(page_id);
        self.ocr = Some(OcrReading {
            page: page_id,
            lease,
            region,
            stage: OcrStage::Running { results, cancel },
            invalidated: false,
        });
        self.message(format!("กำลังอ่านต้นฉบับ · {}", self.reader.label()), false);
    }

    fn page_lettering(&self, page: Uuid) -> Option<&[Lettering]> {
        if self.current_page() == Some(page) {
            Some(&self.lettering)
        } else {
            self.pages
                .iter()
                .find(|item| item.id == page)
                .map(|item| item.lettering.as_slice())
        }
    }

    fn page_regions(&self, page: Uuid) -> Option<&[SourceRegion]> {
        if self.current_page() == Some(page) {
            Some(&self.regions)
        } else {
            self.pages
                .iter()
                .find(|entry| entry.id == page)
                .map(|entry| entry.regions.as_slice())
        }
    }

    fn current_ocr_region(&self, reading: &OcrReading) -> Option<usize> {
        if reading.invalidated {
            return None;
        }
        self.page_regions(reading.page)?
            .iter()
            .position(|region| same_ocr_target(region, &reading.region))
    }

    fn accept_ocr_text(&mut self, page: Uuid, target: &SourceRegion, text: &str) -> bool {
        let text = text.trim();
        if text.is_empty() || !document::valid_source_text(text) {
            return false;
        }
        let Some((index, region)) = self.page_regions(page).and_then(|regions| {
            regions
                .iter()
                .enumerate()
                .find(|(_, region)| same_ocr_target(region, target))
        }) else {
            return false;
        };
        if region.source != text {
            let mut region = region.clone();
            region.source = text.to_owned();
            let selection = if self.current_page() == Some(page) {
                self.selection()
            } else {
                ObjectSelection::region(region.id)
            };
            self.commit_objects_on(
                page,
                ObjectChange::Unchanged,
                ObjectChange::Replace(vec![(index, region)]),
                selection,
                None,
            );
        }
        true
    }

    fn invalidate_stale_ocr(&mut self) {
        if self.ocr.as_ref().is_some_and(|reading| {
            !self.page_leases.is_valid(
                &reading.lease,
                self.pages.iter().any(|p| p.id == reading.page),
            ) || self.current_ocr_region(reading).is_none()
        }) {
            let reading = self.ocr.as_mut().unwrap();
            reading.invalidated = true;
            if let OcrStage::Running { cancel, .. } = &reading.stage {
                cancel.store(true, Ordering::Relaxed);
            }
        }
    }

    fn poll_ocr(&mut self, ctx: &egui::Context) {
        self.invalidate_stale_ocr();
        if self.drag.is_some() {
            return;
        }
        let Some(reading) = self.ocr.as_ref() else {
            return;
        };
        let OcrStage::Running { results, cancel } = &reading.stage else {
            return;
        };
        let Some(result) = take_result(results) else {
            return;
        };
        let obsolete = reading.invalidated;
        if obsolete || cancel.load(Ordering::Relaxed) {
            self.ocr = None;
            self.message(
                if obsolete {
                    "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว · อ่านใหม่ได้"
                } else {
                    "หยุดอ่านต้นฉบับแล้ว"
                },
                obsolete,
            );
        } else {
            match result {
                Ok(Some(ocr::Outcome::Draft(draft))) => {
                    self.ocr.as_mut().unwrap().stage = OcrStage::Review {
                        text: draft.text,
                        language: draft.language,
                        preview: texture(ctx, "ocr-crop", &draft.preview),
                        focus: true,
                    };
                    self.message("อ่านต้นฉบับแล้ว · ตรวจผลก่อนยืนยัน", false);
                }
                Ok(None) => {
                    self.ocr = None;
                    self.message("หยุดอ่านต้นฉบับแล้ว", false);
                }
                Ok(Some(ocr::Outcome::OneOcrSetupRequired(error))) | Err(error) => {
                    self.ocr = None;
                    self.message(format!("อ่านต้นฉบับไม่สำเร็จ · {error}"), true);
                }
            }
        }
    }

    fn apply_ocr(&mut self, reading: OcrReading) {
        if !reading.invalidated
            && let OcrStage::Review { text, .. } = reading.stage
            && self.accept_ocr_text(reading.page, &reading.region, &text)
        {
            self.message("ใช้ข้อความที่ตรวจแล้วเป็นต้นฉบับ", false);
        } else {
            self.message("ใช้ผลการอ่านไม่ได้ · เลือกกรอบแล้วอ่านใหม่", true);
        }
    }

    fn ocr_dialog(&mut self, ctx: &egui::Context) {
        let Some(mut reading) = self.ocr.take() else {
            return;
        };
        if self.current_ocr_region(&reading).is_none()
            && !matches!(reading.stage, OcrStage::Running { .. })
        {
            self.message("กรอบหรือต้นฉบับเปลี่ยนไปแล้ว · อ่านใหม่ได้", true);
            return;
        }
        let OcrStage::Review {
            text,
            language,
            preview,
            focus,
        } = &mut reading.stage
        else {
            self.ocr = Some(reading);
            return;
        };
        let mut accept = false;
        let mut cancel = false;
        let modal = egui::Modal::new(egui::Id::unique("read-source")).show(ctx, |ui| {
            ui.set_width((ctx.content_rect().width() - 64.0).clamp(280.0, 620.0));
            ui.heading("ตรวจข้อความต้นฉบับ");
            ui.add(egui::Image::new((preview.id(), preview.resolution_vec2())));
            if !reading.region.source.is_empty() {
                ui.collapsing(
                    "ข้อความต้นฉบับเดิม",
                    |ui| {
                        egui::ScrollArea::vertical()
                            .max_height(70.0)
                            .show(ui, |ui| ui.label(&reading.region.source));
                    },
                );
            }
            let label = ui.label("ข้อความที่อ่านได้");
            let editor = ui
                .add(
                    egui::TextEdit::multiline(text)
                        .id_salt("ocr-draft")
                        .desired_width(f32::INFINITY)
                        .desired_rows(4)
                        .char_limit(document::MAX_SOURCE_TEXT),
                )
                .labelled_by(label.id);
            if std::mem::take(focus) {
                editor.request_focus();
                if let Some(mut state) = egui::TextEdit::load_state(ui.ctx(), editor.id) {
                    state
                        .cursor
                        .set_char_range(Some(egui::text::CCursorRange::select_all_str(text)));
                    egui::TextEdit::store_state(ui.ctx(), editor.id, state);
                }
            }
            if text.trim().is_empty() {
                ui.label("พิมพ์ต้นฉบับตามภาพก่อนยืนยัน");
            } else if !language.is_empty() && language != "und" {
                ui.label(language.as_str());
            }
            ui.horizontal(|ui| {
                accept = ui
                    .add_enabled(
                        !text.trim().is_empty() && document::valid_source_text(text.trim()),
                        egui::Button::new("ใช้เป็นต้นฉบับ"),
                    )
                    .clicked();
                cancel = ui.button("ยกเลิก").clicked();
            });
        });
        if accept {
            self.apply_ocr(reading);
        } else if cancel || modal.should_close() {
            self.message("ยกเลิกผลการอ่านต้นฉบับแล้ว", false);
        } else {
            self.ocr = Some(reading);
        }
    }

    fn begin_detection(&mut self) {
        if self.guided_run_locked() {
            return;
        }
        if self.file_operation_running()
            || self.detection.is_some()
            || self.ocr.is_some()
            || self.batch_running()
        {
            return;
        }
        self.cancel_drag();
        self.end_edit();
        if let Some(page) = &self.page {
            let (width, height) = page.artwork.pixels.dimensions();
            let page_id = page.id;
            let lease = self.page_leases.capture(page_id);
            self.detection = Some(Detection {
                page: page_id,
                lease,
                request: detect::Request::new(
                    width,
                    height,
                    self.regions.iter().map(SourceRegion::bounds).collect(),
                ),
                stage: DetectionStage::Ready,
                invalidated: false,
            });
        }
    }

    fn is_current_detection(&self, detection: &Detection) -> bool {
        !detection.invalidated
            && self.page_leases.is_valid(
                &detection.lease,
                self.pages.iter().any(|p| p.id == detection.page),
            )
            && self.current_page() == Some(detection.page)
            && self.regions.iter().map(SourceRegion::bounds).eq(detection
                .request
                .regions
                .iter()
                .copied())
    }

    fn invalidate_stale_detection(&mut self) {
        if self
            .detection
            .as_ref()
            .is_some_and(|detection| !self.is_current_detection(detection))
        {
            let detection = self.detection.as_mut().unwrap();
            detection.invalidated = true;
            if let DetectionStage::Running { cancel, .. } = &detection.stage {
                cancel.store(true, Ordering::Relaxed);
            }
        }
    }

    fn poll_detection(&mut self) {
        self.invalidate_stale_detection();
        if self.drag.is_some() {
            return;
        }
        let Some(detection) = self.detection.as_ref() else {
            return;
        };
        let DetectionStage::Running { results, cancel } = &detection.stage else {
            return;
        };
        let Some(result) = take_result(results) else {
            return;
        };
        let cancelled = cancel.load(Ordering::Relaxed);
        let stale = !self.is_current_detection(detection);
        if cancelled || stale {
            self.detection = None;
            if stale {
                self.message("หน้าหรือกรอบเปลี่ยนไปแล้ว · ตรวจจับใหม่ได้", true);
            } else {
                self.message("หยุดตรวจจับแล้ว", false);
            }
            return;
        }
        match result {
            Ok(candidates) => {
                let count = candidates.len();
                self.detection.as_mut().unwrap().stage = DetectionStage::Review {
                    choices: included_candidates(candidates),
                    selected: None,
                };
                self.message(format!("ตรวจจับพบ {count} กรอบใหม่"), false);
            }
            Err(error) => {
                self.detection = None;
                self.message(format!("ตรวจจับไม่สำเร็จ · {error}"), true);
            }
        }
    }

    fn apply_detection(&mut self, detection: Detection) {
        if !self.is_current_detection(&detection) {
            self.message("หน้าหรือกรอบเปลี่ยนไปแล้ว · ตรวจจับใหม่ได้", true);
            return;
        }
        let DetectionStage::Review { choices, .. } = detection.stage else {
            return;
        };
        self.accept_detection_choices(detection.page, &choices);
    }

    fn accept_detection_choices(&mut self, page_id: Uuid, choices: &[DetectionChoice]) -> bool {
        let Some(page) = self.pages.iter().find(|page| page.id == page_id) else {
            return false;
        };
        let current = self.current_page() == Some(page_id);
        let first = if current {
            self.regions.len()
        } else {
            page.regions.len()
        };
        let count = choices.iter().filter(|choice| choice.included).count();
        if first + count > document::MAX_SOURCE_REGIONS_PER_PAGE {
            self.message("กรอบที่เลือกเกินพื้นที่ว่างในหน้านี้", true);
            return false;
        }
        if count == 0 {
            return false;
        }
        let entries: Vec<_> = choices
            .iter()
            .filter(|choice| choice.included)
            .enumerate()
            .map(|(index, choice)| {
                let PixelRect {
                    x,
                    y,
                    width,
                    height,
                } = choice.candidate.bounds;
                (
                    first + index,
                    SourceRegion {
                        id: Uuid::new_v4(),
                        x,
                        y,
                        width,
                        height,
                        source: String::new(),
                        lettering_id: None,
                        detection: Some(choice.candidate.detection),
                    },
                )
            })
            .collect();
        let selection = ObjectSelection::region(entries[0].1.id);
        self.commit_objects_on(
            page_id,
            ObjectChange::Unchanged,
            ObjectChange::Insert(entries),
            selection,
            None,
        );
        if current {
            self.inspector_tab = InspectorTab::Layers;
        }
        self.message(format!("เพิ่มกรอบต้นฉบับ {count} กรอบ"), false);
        true
    }

    fn commit_objects_on(
        &mut self,
        page_id: Uuid,
        lettering: ObjectChange<Lettering>,
        regions: ObjectChange<SourceRegion>,
        selection: ObjectSelection,
        memory: Option<(Arc<story::Reference>, story::Memory)>,
    ) {
        let active = self.current_page() == Some(page_id);
        if active {
            self.commit_change(PageChange::Objects { lettering, regions }, selection);
        } else {
            self.finish_story_edit();
            let order = self.next_history_order();
            let page = self
                .pages
                .iter_mut()
                .find(|page| page.id == page_id)
                .expect("validated target page");
            let inverse = PageChange::Objects {
                lettering: lettering.apply(&mut page.lettering),
                regions: regions.apply(&mut page.regions),
            };
            let history = self.histories.entry(page_id).or_default();
            let previous = std::mem::replace(&mut history.selection, selection.clone());
            history.undo.push(HistoryEdit {
                order,
                change: inverse,
                memory: None,
                restore: previous,
                replay: selection,
            });
            history.redo.clear();
            self.project_redo.clear();
            self.invalidate_batch_detection();
            self.invalidate_ocr_batch();
            self.invalidate_clean_batch();
        }
        if let Some((reference, memory)) = memory {
            let edit = story::MemoryEdit {
                page: page_id,
                before: self.story.memories.get(&page_id).cloned(),
                after: Some(Arc::new(story::PageMemory {
                    page: page_id,
                    source_stamp: story::source_stamp(self, page_id),
                    prefix_stamp: reference.prefix_stamp.clone(),
                    owner_stamp: reference.owner_stamp.clone(),
                    memory,
                })),
            }
            .apply(&mut self.story);
            let undo = if active {
                &mut self.undo
            } else {
                &mut self
                    .histories
                    .get_mut(&page_id)
                    .expect("translated page has history")
                    .undo
            };
            undo.last_mut()
                .expect("translation recorded one edit")
                .memory = Some(edit);
        }
    }

    fn detection_dialog(&mut self, ctx: &egui::Context) {
        let Some(mut detection) = self.detection.take() else {
            return;
        };
        if matches!(detection.stage, DetectionStage::Running { .. }) {
            self.detection = Some(detection);
            return;
        }
        let Some(page) = self.page.as_ref().filter(|page| page.id == detection.page) else {
            return;
        };
        let mut actions = None;
        let space = document::MAX_SOURCE_REGIONS_PER_PAGE - self.regions.len();
        let modal = egui::Modal::new(egui::Id::unique("detect-page")).show(ctx, |ui| {
            ui.heading("ตรวจจับกรอบต้นฉบับหน้านี้");
            ui.label(&page.artwork.name);
            let window = ctx.content_rect();
            ui.horizontal_top(|ui| {
                let frame = egui::vec2(
                    (window.width() * 0.46).min(540.0),
                    (window.height() * 0.64).min(620.0),
                );
                let preview = DetectionPreview::new(
                    ui,
                    frame,
                    [detection.request.width, detection.request.height],
                    page.canvas.id(),
                    &self.regions,
                );
                if let DetectionStage::Review { choices, selected } = &mut detection.stage {
                    if detection_choices(ui, choices, selected, space, frame.y) {
                        actions = Some(DetectionAction::Apply);
                    }
                    preview.choices(choices, *selected);
                } else {
                    ui.vertical(|ui| {
                        ui.label("กรอบสีทองคืองานเดิม");
                        if ui.button("เริ่มตรวจจับ").clicked() {
                            actions = Some(DetectionAction::Start);
                        }
                    });
                }
            });
            if ui.button("ยกเลิก").clicked() {
                actions = Some(DetectionAction::Close);
            }
        });
        if modal.should_close() || actions == Some(DetectionAction::Close) {
            return;
        }
        match actions {
            Some(DetectionAction::Apply) => self.apply_detection(detection),
            Some(DetectionAction::Start) => {
                if !self.is_current_detection(&detection) {
                    self.message("หน้าหรือกรอบเปลี่ยนไปแล้ว · ตรวจจับใหม่ได้", true);
                    return;
                }
                let page = self
                    .pages
                    .iter()
                    .find(|page| page.id == detection.page)
                    .unwrap()
                    .clone();
                let saved = self.artwork_source().cloned();
                let (results, cancel) =
                    launch_detection(ctx, page, saved, detection.request.clone());
                detection.stage = DetectionStage::Running { results, cancel };
                self.message("กำลังตรวจจับกรอบต้นฉบับ…", false);
                self.detection = Some(detection);
            }
            _ => self.detection = Some(detection),
        }
    }

    fn region_index(&self, id: Uuid) -> Option<usize> {
        self.regions.iter().position(|region| region.id == id)
    }

    fn linked_region(&self, lettering: Uuid) -> Option<&SourceRegion> {
        self.regions
            .iter()
            .find(|region| region.lettering_id == Some(lettering))
    }

    fn add_region(&mut self, [x, y, width, height]: [u32; 4]) {
        if self.regions.len() >= document::MAX_SOURCE_REGIONS_PER_PAGE {
            self.message("จำนวนกรอบต้นฉบับในหน้านี้เต็มแล้ว", true);
            return;
        }
        let region = SourceRegion {
            id: Uuid::new_v4(),
            x,
            y,
            width,
            height,
            source: String::new(),
            lettering_id: None,
            detection: None,
        };
        let selection = ObjectSelection::region(region.id);
        self.commit_change(
            PageChange::regions(ObjectChange::Insert(vec![(self.regions.len(), region)])),
            selection,
        );
        self.focus_source = true;
    }

    fn add_linked_lettering(&mut self) {
        self.cancel_drag();
        let Some(index) = self.selected_region.and_then(|id| self.region_index(id)) else {
            return;
        };
        if self.lettering.len() >= document::MAX_LETTERING_PER_PAGE {
            self.message("จำนวนกล่องข้อความในหน้านี้เต็มแล้ว", true);
            return;
        }
        let mut region = self.regions[index].clone();
        if region.lettering_id.is_some() {
            return;
        }
        let pixels = &self.page.as_ref().unwrap().artwork.pixels;
        let mut frame = Lettering::at(pixels.width(), pixels.height(), region.x, region.y);
        (frame.x, frame.y, frame.width, frame.height) =
            (region.x, region.y, region.width, region.height);
        region.lettering_id = Some(frame.id);
        let selection = ObjectSelection::lettering(frame.id);
        self.commit_change(
            PageChange::Objects {
                lettering: ObjectChange::Insert(vec![(self.lettering.len(), frame)]),
                regions: ObjectChange::Replace(vec![(index, region)]),
            },
            selection,
        );
        self.focus_editor = true;
    }

    fn delete_selection(&mut self) {
        self.cancel_drag();
        let Some(index) = self.selected_region.and_then(|id| self.region_index(id)) else {
            self.remove_lettering();
            return;
        };
        let region = &self.regions[index];
        let lettering_index = region.lettering_id.and_then(|id| self.lettering_index(id));
        let (lettering, selection) = if let Some(index) = lettering_index {
            let mut frame = self.lettering[index].clone();
            frame.source.clone_from(&region.source);
            let selection = ObjectSelection::lettering(frame.id);
            (ObjectChange::Replace(vec![(index, frame)]), selection)
        } else {
            (ObjectChange::Unchanged, ObjectSelection::default())
        };
        self.commit_change(
            PageChange::Objects {
                lettering,
                regions: ObjectChange::Remove(vec![index]),
            },
            selection,
        );
    }

    fn use_select_tool(&mut self) {
        self.set_canvas_tool(ViewTool::Select);
        if let Some(index) = self.selected_region.and_then(|id| self.region_index(id)) {
            self.select_lettering(self.regions[index].lettering_id, false);
        }
    }

    fn selection(&self) -> ObjectSelection {
        ObjectSelection {
            lettering: self.selected.clone(),
            region: self.selected_region,
        }
    }

    fn restore_selection(&mut self, selection: ObjectSelection) {
        if self.selected != selection.lettering || self.selected_region != selection.region {
            self.stop_selected_fit(true);
        }
        self.selected = selection.lettering;
        self.selected_region = selection.region;
        if self.selected_region.is_some() {
            self.tool = ViewTool::Region;
        } else if !self.selected.is_empty() && matches!(self.tool, ViewTool::Region) {
            self.tool = ViewTool::Select;
        }
        self.focus_editor = false;
        self.focus_source = false;
    }

    fn set_lettering_selection(&mut self, ids: HashSet<Uuid>) {
        if self.selected != ids || self.selected_region.is_some() {
            self.end_edit();
        }
        self.restore_selection(ObjectSelection {
            lettering: ids,
            region: None,
        });
    }

    fn select_region(&mut self, id: Uuid, focus: bool) {
        if self.selected_region != Some(id) {
            self.end_edit();
        }
        self.restore_selection(ObjectSelection::region(id));
        self.focus_source = focus;
    }

    fn toggle_lettering(&mut self, id: Uuid) {
        let mut selected = self.selected.clone();
        if !selected.remove(&id) {
            selected.insert(id);
        }
        self.set_lettering_selection(selected);
    }

    fn select_all_lettering(&mut self) {
        self.cancel_drag();
        self.set_lettering_selection(self.lettering.iter().map(|frame| frame.id).collect());
    }

    fn selected_frames(&self) -> impl Iterator<Item = (usize, &Lettering)> {
        self.lettering
            .iter()
            .enumerate()
            .filter(|(_, frame)| self.selected.contains(&frame.id))
    }

    fn add_text(&mut self, x: u32, y: u32) {
        let Some(page) = &self.page else { return };
        if self.lettering.len() >= document::MAX_LETTERING_PER_PAGE {
            self.message("จำนวนกล่องข้อความในหน้านี้เต็มแล้ว", true);
            return;
        }
        let frame = Lettering::at(
            page.artwork.pixels.width(),
            page.artwork.pixels.height(),
            x,
            y,
        );
        let selection = ObjectSelection::lettering(frame.id);
        self.commit_change(
            PageChange::lettering(ObjectChange::Insert(vec![(self.lettering.len(), frame)])),
            selection,
        );
        self.focus_editor = true;
        self.tool = ViewTool::Select;
    }

    fn remove_lettering(&mut self) {
        self.cancel_drag();
        let indices: Vec<_> = self.selected_frames().map(|(index, _)| index).collect();
        if indices.is_empty() {
            return;
        }
        let regions = self
            .regions
            .iter()
            .enumerate()
            .filter_map(|(index, region)| {
                region
                    .lettering_id
                    .filter(|id| self.selected.contains(id))
                    .map(|_| {
                        let mut region = region.clone();
                        region.lettering_id = None;
                        (index, region)
                    })
            })
            .collect();
        self.commit_change(
            PageChange::Objects {
                lettering: ObjectChange::Remove(indices),
                regions: ObjectChange::Replace(regions),
            },
            ObjectSelection::default(),
        );
    }

    fn end_edit(&mut self) {
        self.finish_story_edit();
        match self.pending_edit.take() {
            Some(PendingEdit::Translation(before) | PendingEdit::StandaloneSource(before)) => {
                self.record_frame_change(before)
            }
            Some(PendingEdit::Region(before)) => self.record_region_change(before),
            Some(PendingEdit::Typography(_, before)) => self.record_frame_changes(before),
            None => {}
        }
    }

    fn record_frame_change(&mut self, before: Lettering) {
        if let Some(index) = self.lettering_index(before.id) {
            self.record_frame_changes(vec![(index, before)]);
        }
    }

    fn record_frame_changes(&mut self, mut before: Vec<(usize, Lettering)>) {
        before.retain(|(index, frame)| self.lettering[*index] != *frame);
        if !before.is_empty() {
            self.relayout = true;
            self.record_applied(PageChange::lettering(ObjectChange::Replace(before)));
        }
    }

    fn record_region_change(&mut self, before: SourceRegion) {
        if let Some(index) = self.region_index(before.id)
            && self.regions[index] != before
        {
            self.record_applied(PageChange::regions(ObjectChange::Replace(vec![(
                index, before,
            )])));
        }
    }

    fn next_history_order(&mut self) -> u64 {
        self.history_order += 1;
        self.history_order
    }

    fn edit_story(&mut self, story: story::Story) {
        if *self.story != story {
            if self.story_before.is_none() {
                self.end_edit();
                self.story_before = Some(Arc::clone(&self.story));
            }
            self.replace_story_owner(Arc::new(story));
        }
    }

    fn replace_story_owner(&mut self, mut target: Arc<story::Story>) -> Arc<story::Story> {
        if target.accumulate != self.story.accumulate {
            self.stop_translation();
            self.translation_batch.invalidate_story_mode();
        }
        if !Arc::ptr_eq(&target.memories, &self.story.memories) {
            Arc::make_mut(&mut target).memories = Arc::clone(&self.story.memories);
        }
        std::mem::replace(&mut self.story, target)
    }

    fn apply_project_history(&mut self, change: ProjectChange) -> ProjectChange {
        match change {
            ProjectChange::Owner(previous) => {
                ProjectChange::Owner(self.replace_story_owner(previous))
            }
            ProjectChange::Memory(edit) if self.pages.iter().any(|page| page.id == edit.page) => {
                ProjectChange::Memory(edit.apply(&mut self.story))
            }
            ProjectChange::Text(change) => ProjectChange::Text(self.swap_project_text(change)),
            ProjectChange::Typography(change) => {
                ProjectChange::Typography(self.swap_project_typography(change))
            }
            ProjectChange::PageStructure(change) => {
                let mut selected = self.wanted_page.or_else(|| self.current_page());
                self.leave_page();
                let inverse = change.apply(&mut self.pages, &mut selected, &mut self.page_leases);
                self.wanted_page = selected;
                self.invalidate_batch_detection();
                self.invalidate_ocr_batch();
                self.invalidate_clean_batch();
                ProjectChange::PageStructure(inverse)
            }
            removed_page => removed_page,
        }
    }

    fn finish_story_edit(&mut self) {
        if let Some(before) = self.story_before.take()
            && before != self.story
        {
            let order = self.next_history_order();
            self.push_project_change(order, ProjectChange::Owner(before));
        }
    }

    fn push_project_change(&mut self, order: u64, change: ProjectChange) {
        self.project_undo.push((order, change));
        self.project_redo.clear();
        self.redo.clear();
    }

    fn record_applied(&mut self, inverse: PageChange) {
        self.finish_story_edit();
        let selection = self.selection();
        self.push_page_edit(inverse, selection.clone(), selection);
    }

    fn commit_change(&mut self, change: PageChange, after: ObjectSelection) {
        self.end_edit();
        let before = self.selection();
        let inverse = self.apply_page_change(change);
        self.restore_selection(after.clone());
        self.invalidate_stale_detection();
        self.invalidate_stale_ocr();
        self.invalidate_batch_detection();
        self.invalidate_ocr_batch();
        self.invalidate_clean_batch();
        self.push_page_edit(inverse, before, after);
    }

    fn push_page_edit(
        &mut self,
        change: PageChange,
        restore: ObjectSelection,
        replay: ObjectSelection,
    ) {
        let order = self.next_history_order();
        self.undo.push(HistoryEdit {
            order,
            change,
            memory: None,
            restore,
            replay,
        });
        self.redo.clear();
        self.project_redo.clear();
    }

    fn apply_page_change(&mut self, change: PageChange) -> PageChange {
        match change {
            PageChange::Objects { lettering, regions } => {
                self.relayout |= !matches!(lettering, ObjectChange::Unchanged);
                PageChange::Objects {
                    lettering: lettering.apply(&mut self.lettering),
                    regions: regions.apply(&mut self.regions),
                }
            }
            PageChange::Clean(change) => {
                let id = self.current_page().expect("Clean history has a page");
                let page = self
                    .pages
                    .iter_mut()
                    .find(|page| page.id == id)
                    .expect("current page exists");
                PageChange::Clean(change.apply(&mut page.clean_patches))
            }
            PageChange::Paint(change) => {
                let id = self.current_page().expect("Paint history has a page");
                let page = self
                    .pages
                    .iter_mut()
                    .find(|page| page.id == id)
                    .expect("current page exists");
                PageChange::Paint(change.apply(&mut page.paint_tiles))
            }
            PageChange::Reorder(order) => {
                self.reveal_layer = true;
                let mut previous: Vec<_> = std::mem::take(&mut self.lettering)
                    .into_iter()
                    .map(Some)
                    .collect();
                let mut inverse = vec![0; order.len()];
                self.lettering = order
                    .into_iter()
                    .enumerate()
                    .map(|(index, old_index)| {
                        inverse[old_index] = index;
                        previous[old_index]
                            .take()
                            .expect("layer permutation contains each frame once")
                    })
                    .collect();
                PageChange::Reorder(inverse)
            }
        }
    }

    fn layer_directions(&self) -> (bool, bool) {
        let mut forward = false;
        let mut backward = false;
        for pair in self.lettering.windows(2) {
            let lower = self.selected.contains(&pair[0].id);
            let upper = self.selected.contains(&pair[1].id);
            forward |= lower && !upper;
            backward |= !lower && upper;
        }
        (forward, backward)
    }

    fn arrange_lettering(&mut self, movement: LayerMove) {
        if self.file_operation_running() || self.drag.is_some() {
            return;
        }
        let (forward, backward) = self.layer_directions();
        if !match movement {
            LayerMove::Front | LayerMove::Forward => forward,
            LayerMove::Back | LayerMove::Backward => backward,
        } {
            return;
        }
        self.end_edit();
        let selected = |index: usize| self.selected.contains(&self.lettering[index].id);
        let mut order: Vec<_> = (0..self.lettering.len()).collect();
        match movement {
            LayerMove::Front => order.sort_by_key(|index| selected(*index)),
            LayerMove::Back => order.sort_by_key(|index| !selected(*index)),
            LayerMove::Forward => {
                for i in (0..order.len() - 1).rev() {
                    if selected(order[i]) && !selected(order[i + 1]) {
                        order.swap(i, i + 1);
                    }
                }
            }
            LayerMove::Backward => {
                for i in 1..order.len() {
                    if selected(order[i]) && !selected(order[i - 1]) {
                        order.swap(i, i - 1);
                    }
                }
            }
        }
        self.commit_change(PageChange::Reorder(order), self.selection());
        self.message("จัดลำดับชั้นข้อความแล้ว", false);
    }

    fn apply_history_edit(&mut self, edit: HistoryEdit) -> HistoryEdit {
        let inverse = self.apply_page_change(edit.change);
        self.restore_selection(edit.restore.clone());
        self.invalidate_stale_detection();
        self.invalidate_stale_ocr();
        self.invalidate_batch_detection();
        self.invalidate_ocr_batch();
        self.invalidate_clean_batch();
        HistoryEdit {
            order: self.next_history_order(),
            change: inverse,
            memory: edit.memory.map(|memory| memory.apply(&mut self.story)),
            restore: edit.replay,
            replay: edit.restore,
        }
    }

    fn undo(&mut self) {
        if self.cancel_canvas_gesture() {
            return;
        }
        self.end_edit();
        if self.project_undo.last().map(|(order, _)| *order)
            > self.undo.last().map(|edit| edit.order)
        {
            if let Some((_, ProjectChange::Text(change))) = self.project_undo.last()
                && let Err(error) = self.validate_text_change(change)
            {
                self.message(error.to_string(), true);
                return;
            }
            let (_, before) = self.project_undo.pop().unwrap();
            let after = self.apply_project_history(before);
            let order = self.next_history_order();
            self.project_redo.push((order, after));
        } else if let Some(previous) = self.undo.pop() {
            let inverse = self.apply_history_edit(previous);
            self.redo.push(inverse);
        }
    }

    fn redo(&mut self) {
        if self.cancel_canvas_gesture() {
            return;
        }
        self.end_edit();
        if self.project_redo.last().map(|(order, _)| *order)
            > self.redo.last().map(|edit| edit.order)
        {
            if let Some((_, ProjectChange::Text(change))) = self.project_redo.last()
                && let Err(error) = self.validate_text_change(change)
            {
                self.message(error.to_string(), true);
                return;
            }
            let (_, after) = self.project_redo.pop().unwrap();
            let before = self.apply_project_history(after);
            let order = self.next_history_order();
            self.project_undo.push((order, before));
        } else if let Some(next) = self.redo.pop() {
            let inverse = self.apply_history_edit(next);
            self.undo.push(inverse);
        }
    }

    fn floating_text_focused(&self, ctx: &egui::Context) -> bool {
        typography_ui::floating_input_focused(ctx) || self.color.hex_input_focused(ctx)
    }

    fn history_revision(&self) -> u64 {
        self.history_order
            .wrapping_mul(1_000_003)
            .wrapping_add((self.undo.len() as u64) << 24)
            .wrapping_add((self.redo.len() as u64) << 16)
            .wrapping_add((self.project_undo.len() as u64) << 8)
            .wrapping_add(self.project_redo.len() as u64)
    }

    fn apply_history_jump(&mut self, plan: edit_history::JumpPlan) {
        match plan {
            edit_history::JumpPlan::Noop => {}
            edit_history::JumpPlan::Undo(steps) => {
                for _ in 0..steps {
                    self.undo();
                }
            }
            edit_history::JumpPlan::Redo(steps) => {
                for _ in 0..steps {
                    self.redo();
                }
            }
        }
    }

    fn history_shortcuts(&mut self, ctx: &egui::Context, page_shortcuts: bool) {
        if self.floating_text_focused(ctx) {
            return;
        }
        let shortcut = |mods, key| ctx.input_mut(|input| input.consume_key(mods, key));
        let story_focused = self.inspector_tab == InspectorTab::Story;
        let search_history = self.inspector_tab == InspectorTab::Search
            && !ctx.memory(|memory| {
                memory.has_focus(egui::Id::unique("search-query"))
                    || memory.has_focus(egui::Id::unique("search-replacement"))
            });
        if self.opening.is_none() && (page_shortcuts || story_focused || search_history) {
            if shortcut(Modifiers::CTRL | Modifiers::SHIFT, Key::Z)
                || shortcut(Modifiers::CTRL, Key::Y)
            {
                self.redo();
            } else if shortcut(Modifiers::CTRL, Key::Z) {
                self.undo();
            }
        }
    }

    fn handle_shortcuts(&mut self, ctx: &egui::Context) {
        let shortcut = |mods, key| ctx.input_mut(|input| input.consume_key(mods, key));
        if shortcut(Modifiers::CTRL, Key::N) {
            self.request_new_project(ctx);
        } else if shortcut(Modifiers::CTRL | Modifiers::SHIFT, Key::O) {
            self.open(ctx);
        } else if shortcut(Modifiers::CTRL, Key::O) {
            self.import(ctx, None);
        }
        if shortcut(Modifiers::CTRL | Modifiers::SHIFT, Key::S) {
            self.save(ctx, true);
        } else if shortcut(Modifiers::CTRL, Key::S) {
            self.save(ctx, false);
        } else if shortcut(Modifiers::CTRL, Key::Comma) {
            self.open_model_settings(ctx);
        }
        let floating_text_focused = self.floating_text_focused(ctx);
        let pages_focused = ctx.memory(|m| {
            m.has_focus(workspace_ui::pages_panel_id())
                || m.has_focus(
                    self.workspace
                        .pages_toggle_id
                        .unwrap_or_else(workspace_ui::pages_dock_toggle_id),
                )
        });
        if self.opening.is_none() && pages_focused && !floating_text_focused {
            if shortcut(Modifiers::ALT, Key::ArrowUp) {
                self.move_page(-1);
                return;
            }
            if shortcut(Modifiers::ALT, Key::ArrowDown) {
                self.move_page(1);
                return;
            }
            if shortcut(Modifiers::NONE, Key::Delete) {
                self.remove_page(ctx);
                return;
            }
        }
        let canvas_keys = canvas_shortcuts(ctx) && !floating_text_focused;
        let layers_active = self.inspector_tab == InspectorTab::Layers && !floating_text_focused;
        self.history_shortcuts(ctx, canvas_keys || layers_active);
        if self.opening.is_none() && (canvas_keys || layers_active) {
            if layers_active {
                if let Some(movement) = ctx.input_mut(layer_move_shortcut) {
                    self.arrange_lettering(movement);
                }
                if shortcut(Modifiers::CTRL, Key::A) {
                    self.select_all_lettering();
                }
            }
            if shortcut(Modifiers::NONE, Key::Delete) {
                self.delete_selection();
            }
            if !canvas_keys {
                return;
            }
            if shortcut(Modifiers::CTRL, Key::Num0) {
                self.fit_view();
            }
            if shortcut(Modifiers::NONE, Key::V) {
                self.use_select_tool();
            }
            if self.page.is_some() {
                if shortcut(Modifiers::NONE, Key::B) {
                    self.use_paint_tool(ViewTool::Brush, ctx);
                } else if shortcut(Modifiers::NONE, Key::E) {
                    self.use_paint_tool(ViewTool::Eraser, ctx);
                } else if shortcut(Modifiers::NONE, Key::I) {
                    self.use_paint_tool(ViewTool::Eyedropper, ctx);
                }
            }
            if shortcut(Modifiers::NONE, Key::R) && self.page.is_some() {
                self.set_canvas_tool(ViewTool::Region);
            }
            if shortcut(Modifiers::NONE, Key::Escape) {
                if self.cancel_canvas_gesture() {
                    return;
                }
                self.tool = ViewTool::Select;
                self.select_lettering(None, false);
            }
            if shortcut(Modifiers::NONE, Key::T)
                && self.page.is_some()
                && self.lettering.len() < document::MAX_LETTERING_PER_PAGE
            {
                self.set_canvas_tool(ViewTool::Text);
            }
            if matches!(self.tool, ViewTool::Select) && !ctx.input(|input| input.modifiers.alt) {
                if shortcut(Modifiers::CTRL, Key::A) {
                    self.select_all_lettering();
                }
                for (key, (x, y)) in [
                    (Key::ArrowLeft, (-1, 0)),
                    (Key::ArrowRight, (1, 0)),
                    (Key::ArrowUp, (0, -1)),
                    (Key::ArrowDown, (0, 1)),
                ] {
                    let step = if shortcut(Modifiers::SHIFT, key) {
                        10
                    } else if shortcut(Modifiers::NONE, key) {
                        1
                    } else {
                        continue;
                    };
                    self.nudge_lettering((x * step, y * step));
                }
            }
            if self.tool != ViewTool::Eyedropper && shortcut(Modifiers::NONE, Key::Enter) {
                if self.selected_region.is_some() {
                    self.focus_source = true;
                } else if matches!(self.tool, ViewTool::Region)
                    && let Some(page) = &self.page
                {
                    let (width, height) = page.artwork.pixels.dimensions();
                    let (w, h) = (width.min(260), height.min(140));
                    self.add_region([(width - w) / 2, (height - h) / 2, w, h]);
                } else if self.single_selection().is_some() {
                    self.focus_editor = true;
                }
            }
        }
    }

    fn cancel_drag(&mut self) {
        match self.drag.take() {
            Some(CanvasDrag::Frames { before, .. }) => {
                for (_, original) in before {
                    if let Some(frame) = self
                        .lettering
                        .iter_mut()
                        .find(|frame| frame.id == original.id)
                    {
                        self.relayout |=
                            frame.width != original.width || frame.height != original.height;
                        (frame.x, frame.y, frame.width, frame.height) =
                            (original.x, original.y, original.width, original.height);
                    }
                }
            }
            Some(CanvasDrag::EditRegion { before, .. }) => {
                if let Some(index) = self.region_index(before.id) {
                    let region = &mut self.regions[index];
                    (
                        region.x,
                        region.y,
                        region.width,
                        region.height,
                        region.detection,
                    ) = (
                        before.x,
                        before.y,
                        before.width,
                        before.height,
                        before.detection,
                    );
                }
            }
            _ => {}
        }
    }

    fn cancel_canvas_gesture(&mut self) -> bool {
        let active = self.drag.is_some() || self.paint.active();
        self.cancel_drag();
        self.paint.cancel();
        active
    }

    fn set_canvas_tool(&mut self, tool: ViewTool) {
        self.cancel_canvas_gesture();
        self.tool = tool;
    }

    fn commit_drag(&mut self) {
        match self.drag.take() {
            Some(CanvasDrag::Frames { before, .. }) => self.record_frame_changes(before),
            Some(CanvasDrag::EditRegion { before, .. }) => self.record_region_change(before),
            _ => {}
        }
    }

    fn nudge_lettering(&mut self, delta: (i64, i64)) {
        self.cancel_drag();
        self.end_edit();
        let Some(page) = &self.page else { return };
        let before: Vec<_> = self
            .selected_frames()
            .map(|(index, frame)| (index, frame.clone()))
            .collect();
        translate_frames(
            &mut self.lettering,
            &before,
            page.artwork.pixels.dimensions(),
            delta,
        );
        self.record_frame_changes(before);
    }

    fn fit_view(&mut self) {
        self.pan = Vec2::ZERO;
        self.zoom = 1.0;
        if let Some(id) = self.current_page()
            && let Some(view) = self.workspace.viewports.get_mut(&id)
        {
            view.fit_to_page = true;
            view.pan = Vec2::ZERO;
        }
        self.workspace
            .zoom_bar
            .notify_viewport_activity(Instant::now());
    }

    fn export_current(&mut self, ctx: &egui::Context) {
        if self.file_operation_running() {
            return;
        }
        self.cancel_drag();
        self.end_edit();
        self.refresh_layers(ctx);
        let Some(page) = &self.page else { return };
        if let Some((index, frame)) = self.lettering.iter().enumerate().find(|(_, frame)| {
            self.rendered
                .get(&frame.id)
                .is_some_and(|layer| layer.overflow)
        }) {
            self.focus_fit = Some((page.id, frame.id));
            self.select_lettering(Some(frame.id), false);
            self.message(
                format!("ข้อความกล่องที่ {} ล้นกรอบ · กดจัดให้พอดีก่อนส่งออก", index + 1),
                true,
            );
            return;
        }
        let stem = Path::new(&page.artwork.name)
            .file_stem()
            .unwrap_or_default()
            .to_string_lossy();
        let Some(path) =
            choose_export_path("ส่งออกหน้านี้", &format!("{stem}-moxzk.png"), "PNG", "png")
        else {
            return;
        };
        let current = self
            .pages
            .iter()
            .find(|entry| entry.id == page.id)
            .expect("current page exists")
            .clone();
        let original = Arc::clone(&page.artwork);
        let saved = self.artwork_source().cloned();
        let lettering = self.lettering.clone();
        self.exporting = Some(start_export(ctx, move |cancel, _| {
            let composite = if !current.has_artwork_edits() {
                None
            } else {
                Some(project::compose_loaded_artwork(
                    &current,
                    &original,
                    saved.as_ref(),
                )?)
            };
            export::export_png(
                composite.as_ref().unwrap_or(&original),
                &lettering,
                &mut TextRenderer::new(),
                &path,
                cancel,
            )?;
            Ok(ExportEnd::Png)
        }));
        self.message("กำลังส่งออก PNG…", false);
    }

    fn export_pages(&mut self, ctx: &egui::Context, ready_only: bool) {
        if self.file_operation_running() || self.pages.is_empty() {
            return;
        }
        self.cancel_drag();
        self.end_edit();
        self.typography.close_popups();
        self.remember_edits();
        let ready = if ready_only {
            let Some(ready) = self
                .workflow_ready_pages()
                .filter(|pages| !pages.is_empty())
            else {
                self.message("ยังไม่มีหน้าที่พร้อมส่งออก", true);
                return;
            };
            Some(ready)
        } else {
            None
        };
        let pages: Vec<_> = self
            .pages
            .iter()
            .enumerate()
            .filter(|(_, page)| ready.as_ref().is_none_or(|ids| ids.contains(&page.id)))
            .map(|(index, page)| (index + 1, page.clone()))
            .collect();
        let saved = self.artwork_source().cloned();
        self.exporting = Some(start_export(ctx, move |cancel, notify| {
            let mut renderer = TextRenderer::new();
            if let Some((index, frame_index)) =
                export::first_overflow(pages.iter().map(|(_, page)| page), &mut renderer, cancel)?
            {
                let (number, page) = &pages[index];
                return Ok(ExportEnd::Overflow {
                    page: page.id,
                    frame: page.lettering[frame_index].id,
                    message: format!(
                        "ยังส่งออกไม่ได้ · หน้า {} · {} · ข้อความกล่องที่ {} ล้นกรอบ",
                        number,
                        page.name,
                        frame_index + 1,
                    ),
                });
            }
            let (reply, destination) = mpsc::channel();
            notify(ExportEvent::ChooseZip {
                reply,
                ready_only,
                count: pages.len(),
            });
            let Some(path) = destination.recv().ok().flatten() else {
                return Ok(ExportEnd::Cancelled);
            };
            let numbered: Vec<_> = pages.iter().map(|(number, page)| (*number, page)).collect();
            export::export_numbered_zip(
                &numbered,
                saved.as_ref(),
                &mut renderer,
                &path,
                cancel,
                |done, total| {
                    notify(ExportEvent::Progress { done, total });
                },
            )?;
            Ok(ExportEnd::Zip(pages.len()))
        }));
        self.message("กำลังตรวจกรอบคำแปลก่อนส่งออก…", false);
    }

    fn poll_export(&mut self, ctx: &egui::Context) {
        while let Some(job) = self.exporting.as_ref() {
            let event = match job.events.try_recv() {
                Ok(event) => event,
                Err(TryRecvError::Empty) => break,
                Err(TryRecvError::Disconnected) => ExportEvent::End(Err("งานส่งออกหยุดทำงาน".into())),
            };
            match event {
                ExportEvent::ChooseZip {
                    reply,
                    ready_only,
                    count,
                } => {
                    let path = if job.cancel.load(Ordering::Relaxed) {
                        None
                    } else {
                        let title = if ready_only {
                            format!("ส่งออก {count} หน้าที่พร้อม")
                        } else {
                            "ส่งออกทุกหน้า".into()
                        };
                        let name = if ready_only {
                            "Moxzk-ready-pages.zip"
                        } else {
                            "Moxzk-pages.zip"
                        };
                        choose_export_path(&title, name, "ZIP", "zip")
                    };
                    if path.is_some() {
                        self.message("กำลังส่งออก ZIP…", false);
                    }
                    let _ = reply.send(path);
                }
                ExportEvent::Progress { done, total } => {
                    if !job.cancel.load(Ordering::Relaxed) {
                        self.message(format!("กำลังส่งออก ZIP · {done}/{total} หน้า"), false);
                    }
                }
                ExportEvent::End(result) => {
                    self.exporting = None;
                    match result {
                        Ok(ExportEnd::Png) => self.message("ส่งออก PNG แล้ว", false),
                        Ok(ExportEnd::Zip(pages)) => {
                            self.message(format!("ส่งออก ZIP แล้ว · {pages} หน้า"), false)
                        }
                        Ok(ExportEnd::Cancelled) => self.message("ยกเลิกการส่งออกแล้ว", false),
                        Ok(ExportEnd::Overflow {
                            page,
                            frame,
                            message,
                        }) => {
                            let on_page = self.current_page() == Some(page);
                            let frames = if on_page {
                                &self.lettering
                            } else {
                                &self
                                    .pages
                                    .iter()
                                    .find(|item| item.id == page)
                                    .unwrap()
                                    .lettering
                            };
                            if !frames.iter().any(|item| item.id == frame) {
                                self.message("กล่องข้อความเปลี่ยนระหว่างตรวจ · เริ่มส่งออกอีกครั้ง", true);
                                continue;
                            }
                            self.focus_fit = Some((page, frame));
                            if on_page {
                                self.cancel_drag();
                                self.select_lettering(Some(frame), false);
                            } else {
                                self.wanted_page = Some(page);
                                self.start_page_load(ctx);
                            }
                            self.message(message, true);
                        }
                        Err(error) => self.message(format!("ส่งออกไม่สำเร็จ · {error}"), true),
                    }
                }
            }
        }
    }

    fn inspector_panel(&mut self, ui: &mut egui::Ui) {
        if self.focus_editor
            || self.focus_source
            || self
                .focus_fit
                .is_some_and(|(page, _)| self.current_page() == Some(page))
        {
            self.inspector_tab = InspectorTab::Properties;
        }
        egui::Panel::right("inspector-tabs")
            .exact_size(40.0)
            .show(ui, |ui| {
                for (tab, icon, label) in [
                    (
                        InspectorTab::Properties,
                        egui::include_image!("../assets/inspector-properties.svg"),
                        "คุณสมบัติ",
                    ),
                    (
                        InspectorTab::Layers,
                        egui::include_image!("../assets/inspector-layers.svg"),
                        "ต้นฉบับและชั้นข้อความ",
                    ),
                    (
                        InspectorTab::Search,
                        egui::include_image!("../assets/inspector-search.svg"),
                        "ค้นหา · Ctrl+F",
                    ),
                    (
                        InspectorTab::Story,
                        egui::include_image!("../assets/inspector-story.svg"),
                        "บริบทเรื่อง",
                    ),
                ] {
                    let image = egui::Image::new(icon).fit_to_exact_size(Vec2::splat(16.0));
                    if ui
                        .add(egui::Button::image(image).selected(self.inspector_tab == tab))
                        .on_hover_text(label)
                        .accessible_name(label)
                        .clicked()
                    {
                        if tab == InspectorTab::Search {
                            self.open_search();
                        } else {
                            self.end_edit();
                            self.inspector_tab = tab;
                        }
                        if tab == InspectorTab::Story {
                            self.story_selection = None;
                            if let Ok(preferences) = google_preferences::preferences_path()
                                .and_then(|path| google_preferences::read_preferences(&path))
                            {
                                self.story_language = preferences.language;
                            }
                        }
                    }
                }
            });
        match self.inspector_tab {
            InspectorTab::Properties => {
                egui::ScrollArea::vertical().show(ui, |ui| {
                    self.inspector(ui);
                    if self.page.is_some() {
                        self.paint_controls(ui);
                    }
                });
            }
            InspectorTab::Layers => self.layers(ui),
            InspectorTab::Search => self.search_panel(ui),
            InspectorTab::Story => {
                egui::ScrollArea::vertical().show(ui, |ui| self.story_panel(ui));
            }
        }
    }

    fn story_panel(&mut self, ui: &mut egui::Ui) {
        ui.heading("บริบทโปรเจกต์");
        ui.label("ส่งให้ Gemini เมื่อกดแปล");
        for (id, title, hint) in [
            (STORY_NOTES, "บริบทเรื่อง", "ตัวละคร สรรพนาม น้ำเสียง"),
            (STORY_GLOSSARY, "คลังคำศัพท์", "เช่น Robin → โรบิน"),
        ] {
            let label = ui.label(title);
            let mut story = self.story.as_ref().clone();
            let text = if id == STORY_NOTES {
                &mut story.notes
            } else {
                &mut story.glossary
            };
            let response = egui::ScrollArea::vertical()
                .id_salt(id)
                .max_height(180.0)
                .show(ui, |ui| {
                    ui.add(
                        egui::TextEdit::multiline(text)
                            .id(egui::Id::unique(id))
                            .desired_width(f32::INFINITY)
                            .desired_rows(5)
                            .hint_text(hint),
                    )
                    .labelled_by(label.id)
                })
                .inner;
            if response.gained_focus() {
                self.finish_story_edit();
            }
            if response.changed() {
                match story.validate() {
                    Ok(()) => self.edit_story(story),
                    Err(error) => self.message(error.to_string(), true),
                }
            }
            if response.lost_focus() {
                self.finish_story_edit();
            }
        }
        let mut accumulate = self.story.accumulate;
        if ui
            .checkbox(&mut accumulate, "สะสมบริบทอัตโนมัติ")
            .on_hover_text("ปิดแล้วสรุปเดิมยังอยู่ · เปลี่ยนระหว่างแปลจะหยุดคิว")
            .changed()
        {
            self.end_edit();
            self.edit_story(story::Story {
                accumulate,
                ..self.story.as_ref().clone()
            });
            self.finish_story_edit();
        }
        self.story_memory_panel(ui);
    }

    fn remove_story_memory(&mut self, page: Uuid) {
        self.end_edit();
        let Some(record) = self.story.memories.get(&page).cloned() else {
            return;
        };
        let inverse = story::MemoryEdit {
            page,
            before: Some(record),
            after: None,
        }
        .apply(&mut self.story);
        let order = self.next_history_order();
        self.push_project_change(order, ProjectChange::Memory(inverse));
    }

    fn story_memory_panel(&mut self, ui: &mut egui::Ui) {
        let current = self.current_page();
        let selected = self
            .story_selection
            .filter(|(anchor, id)| *anchor == current && self.story.memories.contains_key(id))
            .map(|(_, id)| id)
            .or_else(|| {
                let end = current
                    .and_then(|id| self.pages.iter().position(|p| p.id == id))
                    .map_or(self.pages.len(), |i| i + 1);
                self.pages[..end]
                    .iter()
                    .rev()
                    .find(|p| self.story.memories.contains_key(&p.id))
                    .map(|p| p.id)
            });
        let label = |index, page: &ProjectPage| format!("{}. {}", index + 1, page.name);
        let selected_label = self
            .pages
            .iter()
            .enumerate()
            .find(|(_, p)| Some(p.id) == selected)
            .map_or_else(|| "หน้าที่มีสรุป".into(), |(index, page)| label(index, page));
        ui.horizontal(|ui| {
            ui.add_enabled_ui(!self.story.memories.is_empty(), |ui| {
                egui::ComboBox::from_id_salt("story-memory-page")
                    .selected_text(selected_label)
                    .show_ui(ui, |ui| {
                        for (index, page) in self
                            .pages
                            .iter()
                            .enumerate()
                            .filter(|(_, p)| self.story.memories.contains_key(&p.id))
                        {
                            if ui
                                .selectable_label(Some(page.id) == selected, label(index, page))
                                .clicked()
                            {
                                self.story_selection = Some((current, page.id));
                            }
                        }
                    });
            });
            if let Some(page) = selected
                && ui
                    .button("ลบสรุป")
                    .on_hover_text("ลบบริบทสะสมหน้านี้ · Undo ได้")
                    .clicked()
            {
                self.remove_story_memory(page);
            }
        });
        let Some(page) = selected.or(current) else {
            ui.label("ยังไม่มีบริบทสะสม");
            return;
        };
        let order = story::order_stamp(self, page);
        if self.story_preview.as_ref().is_none_or(|preview| {
            preview.page != page
                || preview.order != order
                || preview.history != self.history_order
                || preview.language != self.story_language
                || !Arc::ptr_eq(&preview.story, &self.story)
        }) {
            let reference = story::Reference::capture(self, page, &self.story, self.story_language);
            let text = if let Some(record) = self.story.memories.get(&page) {
                let stale = record.owner_stamp != reference.owner_stamp
                    || record.prefix_stamp != reference.prefix_stamp
                    || record.source_stamp != story::source_stamp(self, page);
                let warning = if stale {
                    "สรุปนี้ใช้กับข้อมูลเดิม\n\n"
                } else {
                    ""
                };
                let mut text = format!("{warning}{}", record.memory.summary);
                for term in &record.memory.terms {
                    text.push_str(&format!("\n{} → {}", term.source, term.translation));
                }
                text
            } else if reference.automatic.neighboring_dialogue.is_empty() {
                "ยังไม่มีบริบทสะสม".into()
            } else {
                let label = if self.story.accumulate {
                    "ต้นฉบับก่อนหน้า"
                } else {
                    "ต้นฉบับก่อนหน้า · ปิดใช้งาน"
                };
                format!("{label}\n\n{}", reference.automatic.neighboring_dialogue)
            };
            self.story_preview = Some(StoryPreview {
                page,
                order,
                history: self.history_order,
                story: Arc::clone(&self.story),
                language: self.story_language,
                text,
            });
        }
        let mut text = self.story_preview.as_ref().unwrap().text.as_str();
        egui::ScrollArea::vertical()
            .id_salt("automatic-story-preview")
            .max_height(180.0)
            .show(ui, |ui| {
                ui.add(
                    egui::TextEdit::multiline(&mut text)
                        .desired_width(f32::INFINITY)
                        .desired_rows(2),
                )
                .accessible_name("บริบทที่ AI สะสม");
            });
    }

    fn layers(&mut self, ui: &mut egui::Ui) {
        if self.lettering.is_empty() && self.regions.is_empty() {
            ui.label("ยังไม่มีกรอบต้นฉบับหรือข้อความ");
            return;
        }

        let mut movement = None;
        let (forward, backward) = self.layer_directions();
        let ready = !self.file_operation_running() && self.drag.is_none();
        egui::Panel::bottom("lettering-layer-tools")
            .exact_size(36.0)
            .show(ui, |ui| {
                ui.horizontal_centered(|ui| {
                    for (action, allowed, icon, label, key) in [
                        (
                            LayerMove::Front,
                            forward,
                            egui::include_image!("../assets/layer-front.svg"),
                            "ข้อความไปหน้าสุด",
                            "Alt+Shift+↑",
                        ),
                        (
                            LayerMove::Forward,
                            forward,
                            egui::include_image!("../assets/page-up.svg"),
                            "ข้อความขึ้นหนึ่งชั้น",
                            "Alt+↑",
                        ),
                        (
                            LayerMove::Backward,
                            backward,
                            egui::include_image!("../assets/page-down.svg"),
                            "ข้อความลงหนึ่งชั้น",
                            "Alt+↓",
                        ),
                        (
                            LayerMove::Back,
                            backward,
                            egui::include_image!("../assets/layer-back.svg"),
                            "ข้อความไปหลังสุด",
                            "Alt+Shift+↓",
                        ),
                    ] {
                        let image = egui::Image::new(icon).fit_to_exact_size(Vec2::splat(16.0));
                        if ui
                            .add_enabled(ready && allowed, egui::Button::image(image))
                            .on_hover_text(format!("{label} · {key}"))
                            .accessible_name(label)
                            .clicked()
                        {
                            movement = Some(action);
                        }
                    }
                });
            });
        if let Some(movement) = movement {
            self.arrange_lettering(movement);
        }

        ui.heading("ชั้นข้อความ");
        let row_height = ui.spacing().interact_size.y;
        let list_id = ("lettering-layer-list", self.current_page());
        let mut list = egui::ScrollArea::vertical().id_salt(list_id);
        let reveal = if std::mem::take(&mut self.reveal_layer) {
            self.layer_anchor
                .filter(|id| self.selected.contains(id))
                .or_else(|| self.selected_frames().last().map(|(_, frame)| frame.id))
        } else {
            None
        };
        if let Some(index) = reveal.and_then(|id| self.lettering_index(id)) {
            let height = row_height + ui.spacing().item_spacing.y;
            let row_top = (self.regions.len() + self.lettering.len() - index - 1) as f32 * height;
            let previous = egui::scroll_area::State::load(ui.ctx(), ui.make_persistent_id(list_id))
                .map_or(0.0, |state| state.clamped_offset().y);
            let closest_visible_offset =
                (row_top + height - ui.available_height()).clamp(0.0, row_top);
            list = list.vertical_scroll_offset(previous.clamp(closest_visible_offset, row_top));
        }
        let mut pick = None;
        let source_count = self.regions.len();
        let total = source_count + self.lettering.len();
        list.show_rows(ui, row_height, total, |ui, rows| {
            for row in rows {
                let source = row < source_count;
                let (id, label, full_text, selected) = if source {
                    let region = &self.regions[row];
                    (
                        region.id,
                        format!("ต้นฉบับ {}", row + 1),
                        &region.source,
                        self.selected_region == Some(region.id),
                    )
                } else {
                    let index = total - row - 1;
                    let frame = &self.lettering[index];
                    (
                        frame.id,
                        format!("กล่อง {}", index + 1),
                        &frame.text,
                        self.selected.contains(&frame.id),
                    )
                };
                let headline = full_text
                    .lines()
                    .map(str::trim)
                    .find(|line| !line.is_empty());
                let caption =
                    headline.map_or_else(|| label.clone(), |line| format!("{label} · {line}"));
                let response = ui
                    .push_id(id, |ui| {
                        ui.add_sized(
                            [ui.available_width(), row_height],
                            egui::Button::new(&caption).selected(selected).truncate(),
                        )
                        .accessible_name(&caption)
                        .on_hover_text(full_text)
                    })
                    .inner;
                if reveal == Some(id) {
                    response.request_focus();
                }
                if response.clicked() {
                    pick = Some((id, source, response.double_clicked()));
                }
            }
        });
        if let Some((id, source, edit)) = pick {
            self.cancel_drag();
            let modifiers = ui.input(|input| input.modifiers);
            if source {
                self.select_region(id, edit);
            } else if edit && !modifiers.ctrl && !modifiers.shift {
                self.select_lettering(Some(id), true);
            } else {
                self.select_layer(id, modifiers);
            }
        }
    }

    fn select_layer(&mut self, id: Uuid, modifiers: Modifiers) {
        if modifiers.shift {
            let first = self
                .single_selection()
                .or(self.layer_anchor.filter(|id| self.selected.contains(id)));
            if let Some(start) = first.and_then(|anchor| self.lettering_index(anchor))
                && let Some(end) = self.lettering_index(id)
            {
                let mut ids = if modifiers.ctrl {
                    self.selected.clone()
                } else {
                    HashSet::new()
                };
                ids.extend(
                    self.lettering[start.min(end)..=start.max(end)]
                        .iter()
                        .map(|frame| frame.id),
                );
                self.set_lettering_selection(ids);
                self.layer_anchor = first;
                return;
            }
        }
        if modifiers.ctrl {
            self.toggle_lettering(id);
        } else {
            self.select_lettering(Some(id), false);
        }
        self.layer_anchor = Some(id);
    }

    fn source_editor(
        &mut self,
        ui: &mut egui::Ui,
        region: Option<usize>,
        lettering: Option<usize>,
    ) {
        let (id, mut source) = if let Some(index) = region {
            let owner = &self.regions[index];
            (owner.id, owner.source.clone())
        } else if let Some(index) = lettering {
            let owner = &self.lettering[index];
            (owner.id, owner.source.clone())
        } else {
            return;
        };
        let label = ui.label("ข้อความต้นฉบับ");
        let editor = ui
            .add(
                egui::TextEdit::multiline(&mut source)
                    .id_salt(("source-editor", self.current_page(), id))
                    .char_limit(document::MAX_SOURCE_TEXT)
                    .desired_width(f32::INFINITY)
                    .desired_rows(3),
            )
            .labelled_by(label.id);
        if self.focus_source {
            editor.request_focus();
            self.focus_source = false;
        }
        if editor.gained_focus() {
            self.end_edit();
        }
        if editor.changed() && document::valid_source_text(&source) {
            if let Some(index) = region {
                if !matches!(&self.pending_edit, Some(PendingEdit::Region(before)) if before.id == id)
                {
                    self.end_edit();
                    self.pending_edit = Some(PendingEdit::Region(self.regions[index].clone()));
                }
                self.regions[index].source = source;
            } else if let Some(index) = lettering {
                if !matches!(&self.pending_edit, Some(PendingEdit::StandaloneSource(before)) if before.id == id)
                {
                    self.end_edit();
                    self.pending_edit =
                        Some(PendingEdit::StandaloneSource(self.lettering[index].clone()));
                }
                self.lettering[index].source = source;
            }
        }
        if editor.lost_focus() {
            self.end_edit();
        }
        self.translate_selected_button(ui, false);
        if let Some(index) = region
            && ui
                .add_enabled(
                    !self.file_operation_running()
                        && self.ocr.is_none()
                        && self.detection.is_none()
                        && !self.batch_running(),
                    egui::Button::new(if self.reader == ocr::Reader::Local {
                        "อ่านต้นฉบับ".to_owned()
                    } else {
                        format!("อ่านต้นฉบับ · {}", self.reader.label())
                    }),
                )
                .clicked()
        {
            self.read_source(ui.ctx(), index);
        }
        if let Some(index) = region
            && self.reader != ocr::Reader::Google
            && ui
                .add_enabled(
                    !self.file_operation_running()
                        && self.ocr.is_none()
                        && self.detection.is_none()
                        && !self.batch_running(),
                    egui::Button::new("อ่านกรอบนี้ · Google"),
                )
                .on_hover_text("ส่งครอปต้นฉบับไป Google · แนบภาพรวมเฉพาะเมื่อเปิดในตั้งค่า")
                .clicked()
        {
            self.begin_google_read(ui.ctx(), index);
        }
        if let Some(index) = region
            && ui
                .add_enabled(
                    !self.file_operation_running()
                        && self.ocr.is_none()
                        && self.detection.is_none()
                        && !self.batch_running(),
                    egui::Button::new("ลบข้อความบนภาพ"),
                )
                .clicked()
        {
            self.begin_clean(ui.ctx(), index);
        }
    }

    fn region_inspector(&mut self, ui: &mut egui::Ui, index: usize) {
        self.source_editor(ui, Some(index), None);
        let (width, height) = self.page.as_ref().unwrap().artwork.pixels.dimensions();
        let before = self.regions[index].clone();
        let mut edited = before.clone();
        egui::Grid::new("source-region-geometry")
            .num_columns(2)
            .show(ui, |ui| {
                for (name, value, range) in [
                    ("ตำแหน่ง X", &mut edited.x, 0..=width - before.width),
                    ("ตำแหน่ง Y", &mut edited.y, 0..=height - before.height),
                    ("ความกว้างกรอบต้นฉบับ", &mut edited.width, 1..=width - before.x),
                    ("ความสูงกรอบต้นฉบับ", &mut edited.height, 1..=height - before.y),
                ] {
                    let label = ui.label(name);
                    ui.add(egui::DragValue::new(value).range(range).suffix(" px"))
                        .labelled_by(label.id);
                    ui.end_row();
                }
            });
        edited.x = edited.x.min(width - edited.width);
        edited.y = edited.y.min(height - edited.height);
        edited.update_detection_bounds(before.bounds());
        if edited != before {
            self.cancel_drag();
            self.commit_change(
                PageChange::regions(ObjectChange::Replace(vec![(index, edited)])),
                self.selection(),
            );
        }
        if let Some(id) = self.regions[index].lettering_id {
            if ui.button("เลือกกล่องคำแปล").clicked() {
                self.cancel_drag();
                self.select_lettering(Some(id), true);
            }
        } else if ui
            .add_enabled(
                self.lettering.len() < document::MAX_LETTERING_PER_PAGE,
                egui::Button::new("สร้างกล่องคำแปล"),
            )
            .clicked()
        {
            self.add_linked_lettering();
        }
        if ui.button("ลบกรอบต้นฉบับ").clicked() {
            self.delete_selection();
        }
    }

    fn inspector(&mut self, ui: &mut egui::Ui) {
        ui.heading("คุณสมบัติ");
        ui.add_space(8.0);
        if let Some(index) = self.selected_region.and_then(|id| self.region_index(id)) {
            self.region_inspector(ui, index);
            return;
        }
        if self.lettering.is_empty() {
            return;
        }
        let count = self.selected.len();
        let single = self.single_selection();
        let selection = if count > 1 {
            format!("เลือก {} กล่อง", count)
        } else if let Some(index) = single.and_then(|id| self.lettering_index(id)) {
            format!("กล่อง {}", index + 1)
        } else {
            "เลือกกล่องข้อความ".to_owned()
        };
        let picker = ui
            .button(format!("{selection} ▾"))
            .accessible_name(if count > 0 {
                format!("เลือกกล่องข้อความ · {selection}")
            } else {
                selection
            });
        let mut pick = None;
        let mut select_all = false;
        egui::Popup::menu(&picker).show(|ui| {
            if self.lettering.len() > 1 && ui.button("เลือกทุกกล่อง").clicked()
            {
                select_all = true;
                ui.close();
            }
            egui::ScrollArea::vertical()
                .max_height(248.0)
                .show(ui, |ui| {
                    for (index, frame) in self.lettering.iter().enumerate() {
                        if ui
                            .selectable_label(
                                self.selected.contains(&frame.id),
                                format!("กล่อง {}", index + 1),
                            )
                            .on_hover_text(&frame.text)
                            .clicked()
                        {
                            pick = Some(frame.id);
                            ui.close();
                        }
                    }
                });
        });
        if select_all {
            self.select_all_lettering();
        } else if let Some(id) = pick {
            self.cancel_drag();
            self.select_lettering(Some(id), false);
        }
        if self.selected.len() > 1 {
            self.inspector_typography(ui);
            ui.add_space(8.0);
            self.selected_fit_button(ui);
            if ui.button("ลบกล่องที่เลือก").clicked() {
                self.remove_lettering();
            }
            return;
        }
        let Some(index) = self
            .single_selection()
            .and_then(|id| self.lettering_index(id))
        else {
            return;
        };
        let linked = self
            .linked_region(self.lettering[index].id)
            .and_then(|region| self.region_index(region.id));
        self.source_editor(ui, linked, Some(index));
        if let Some(region) = linked
            && ui.button("เลือกกรอบต้นฉบับ").clicked()
        {
            self.cancel_drag();
            self.select_region(self.regions[region].id, true);
            return;
        }
        let page_id = self.current_page().unwrap();
        let before = self.lettering[index].clone();
        let mut translation = before.text.clone();
        let translation_label = ui.label("คำแปล");
        let editor = ui
            .add(
                egui::TextEdit::multiline(&mut translation)
                    .id_salt(("lettering-editor", page_id, before.id))
                    .char_limit(document::MAX_TEXT)
                    .desired_width(f32::INFINITY)
                    .desired_rows(5),
            )
            .labelled_by(translation_label.id);
        if self.focus_editor {
            editor.request_focus();
            if let Some(mut state) = egui::TextEdit::load_state(ui.ctx(), editor.id) {
                state
                    .cursor
                    .set_char_range(Some(egui::text::CCursorRange::select_all_str(&translation)));
                egui::TextEdit::store_state(ui.ctx(), editor.id, state);
            }
            self.focus_editor = false;
        }
        if editor.changed() {
            if !matches!(&self.pending_edit, Some(PendingEdit::Translation(frame)) if frame.id == before.id)
            {
                self.end_edit();
                self.pending_edit = Some(PendingEdit::Translation(before));
            }
            self.lettering[index].text = translation;
            self.relayout = true;
        }
        let (width, height) = self.page.as_ref().unwrap().artwork.pixels.dimensions();
        if editor.lost_focus() {
            self.end_edit();
        }
        self.inspector_typography(ui);
        let before_fields = self.lettering[index].clone();
        let mut frame = before_fields.clone();
        ui.add_space(6.0);
        let mut fields_changed = false;
        egui::Grid::new("lettering-geometry")
            .num_columns(2)
            .spacing([12.0, 8.0])
            .show(ui, |ui| {
                ui.label("ความกว้างกรอบ");
                fields_changed |= ui
                    .add(
                        egui::DragValue::new(&mut frame.width)
                            .range(1..=width - frame.x)
                            .suffix(" px"),
                    )
                    .changed();
                ui.end_row();
                ui.label("ความสูงกรอบ");
                fields_changed |= ui
                    .add(
                        egui::DragValue::new(&mut frame.height)
                            .range(1..=height - frame.y)
                            .suffix(" px"),
                    )
                    .changed();
                ui.end_row();
            });
        if fields_changed {
            self.end_edit();
            self.lettering[index] = frame;
            self.record_frame_change(before_fields);
        }
        ui.add_space(10.0);
        self.selected_fit_button(ui);
        if self
            .single_selection()
            .and_then(|id| self.rendered.get(&id))
            .is_some_and(|layer| layer.overflow)
        {
            ui.colored_label(ORANGE, "ข้อความล้นกรอบ");
        }
        if ui.button("ลบกล่องข้อความ").clicked() {
            self.remove_lettering();
        }
    }

    fn canvas(&mut self, ui: &mut egui::Ui) {
        self.prune_color_draft(ui.ctx());
        if self.page.is_none() {
            ui.centered_and_justified(|ui| {
                if ui
                    .add(icon_action(
                        egui::include_image!("../assets/image-plus.svg"),
                        "นำเข้าภาพ",
                    ))
                    .clicked()
                {
                    self.import(ui.ctx(), None);
                }
            });
            return;
        }
        let size = ui.available_size().max(Vec2::splat(1.0));
        let (area, _) = ui.allocate_exact_size(size, egui::Sense::hover());
        let response = ui
            .interact(
                area,
                egui::Id::unique("page-canvas"),
                egui::Sense::click_and_drag(),
            )
            .accessible_name("พื้นที่ภาพ");
        if response.clicked() {
            response.request_focus();
        }
        let painter = ui.painter_at(area);
        painter.rect_filled(area, 0, CANVAS);
        let lost_capture = ui.input(|input| {
            !input.focused
                || input
                    .events
                    .iter()
                    .find_map(|event| match event {
                        egui::Event::PointerGone => Some(true),
                        egui::Event::PointerButton {
                            button: egui::PointerButton::Primary,
                            pressed: false,
                            ..
                        } => Some(false),
                        _ => None,
                    })
                    .unwrap_or(false)
        });
        if lost_capture
            || self.drag.is_some()
                && !ui
                    .input(|input| input.pointer.primary_down() || input.pointer.primary_released())
        {
            self.cancel_canvas_gesture();
        }
        let page = self.page.as_ref().unwrap();
        let page_id = page.id;
        let canvas = page.canvas.id();
        let (width, height) = page.artwork.pixels.dimensions();
        let pixels = egui::vec2(width as f32, height as f32);
        let fit = workspace_ui::PageViewport::fit_scale(size, pixels);
        let synced = self
            .workspace
            .sync_canvas_viewport(Some(page_id), size, pixels);
        if synced && let Some(view) = self.workspace.viewports.get(&page_id).copied() {
            if view.fit_to_page {
                self.zoom = 1.0;
                self.pan = Vec2::ZERO;
            } else {
                self.zoom = view.scale / fit;
                self.pan = view.pan;
            }
        }
        let mut viewport_edited = false;
        if let Some((id, bounds)) = self.guided.issue_bounds.take()
            && id == page_id
        {
            let target_fit = ((size.x * 0.65) / bounds.width.max(1) as f32)
                .min((size.y * 0.65) / bounds.height.max(1) as f32);
            self.zoom = (target_fit / fit).clamp(1.0, 6.0);
            let center = egui::vec2(
                bounds.x as f32 + bounds.width as f32 / 2.0,
                bounds.y as f32 + bounds.height as f32 / 2.0,
            );
            self.pan = (pixels / 2.0 - center) * (self.zoom * fit);
            viewport_edited = true;
        }
        if let Some((id, bounds)) = self.search.reveal.take()
            && id == page_id
        {
            let center = egui::vec2(
                bounds.x as f32 + bounds.width as f32 / 2.0,
                bounds.y as f32 + bounds.height as f32 / 2.0,
            );
            let scale = self.zoom * fit;
            let limit = ((pixels * scale - size) / 2.0).max(Vec2::ZERO);
            self.pan = ((pixels / 2.0 - center) * scale).clamp(-limit, limit);
            viewport_edited = true;
        }
        let space = canvas_shortcuts(ui.ctx()) && ui.input(|input| input.key_down(Key::Space));
        let panning = !self.color.picking() && (space || matches!(self.tool, ViewTool::Pan));
        if self.drag.is_none()
            && !self.paint.active()
            && (response.dragged_by(egui::PointerButton::Middle) || (panning && response.dragged()))
        {
            let delta = ui.input(|input| input.pointer.delta());
            if delta != Vec2::ZERO {
                self.pan += delta;
                viewport_edited = true;
            }
        }
        if response.hovered() {
            let scroll = ui.input(|input| input.smooth_scroll_delta.y);
            if scroll != 0.0
                && self.drag.is_none()
                && !self.paint.active()
                && !self.typography.focused_stepper_hovered(ui.ctx())
                && let Some(pointer) = response.hover_pos()
            {
                let old_zoom = self.zoom;
                let next_scale = (self.zoom * fit * (scroll * 0.004).exp())
                    .clamp(workspace_ui::MIN_ZOOM_SCALE, workspace_ui::MAX_ZOOM_SCALE);
                self.zoom = next_scale / fit;
                let before = pointer - area.center() - self.pan;
                self.pan += before * (1.0 - self.zoom / old_zoom);
                viewport_edited = true;
            }
            if panning {
                ui.ctx().set_cursor_icon(egui::CursorIcon::Grab);
            } else if matches!(self.tool, ViewTool::Text | ViewTool::Region) {
                ui.ctx().set_cursor_icon(egui::CursorIcon::Crosshair);
            }
        }
        if viewport_edited {
            self.workspace.save_viewport(
                page_id,
                workspace_ui::PageViewport {
                    fit_to_page: false,
                    scale: self.zoom * fit,
                    pan: self.pan,
                },
            );
            self.workspace
                .zoom_bar
                .notify_viewport_activity(Instant::now());
        } else {
            self.workspace
                .viewports
                .entry(page_id)
                .or_insert(workspace_ui::PageViewport {
                    fit_to_page: (self.zoom - 1.0).abs() < 1e-4 && self.pan == Vec2::ZERO,
                    scale: self.zoom * fit,
                    pan: self.pan,
                });
        }
        let scale = self.zoom * fit;
        let rect = Rect::from_center_size(area.center() + self.pan, pixels * scale);
        let sample_overlay = ui
            .painter_at(area.intersect(rect))
            .with_layer_id(egui::LayerId::new(
                egui::Order::Foreground,
                response.id.with("color-preview"),
            ));
        let sampling = !panning && self.color_input(ui, &sample_overlay, &response, rect, scale);
        let editable = self.opening.is_none() && !panning && !sampling && !lost_capture;
        self.paint_input(ui, &response, rect, scale, editable);
        let selecting = matches!(self.tool, ViewTool::Select);
        let additive = ui.input(|input| input.modifiers.ctrl);
        let region_tool = matches!(self.tool, ViewTool::Region);
        let handle = if region_tool {
            self.selected_region
                .and_then(|id| self.region_index(id))
                .map(|index| resize_handle(source_rect(&self.regions[index], rect, scale)))
        } else {
            self.single_selection()
                .filter(|_| !additive)
                .and_then(|id| self.lettering_index(id))
                .map(|index| resize_handle(frame_rect(&self.lettering[index], rect, scale)))
        };
        if editable
            && (selecting || region_tool)
            && response
                .hover_pos()
                .is_some_and(|at| handle.is_some_and(|handle| handle.contains(at)))
        {
            ui.ctx().set_cursor_icon(egui::CursorIcon::ResizeNwSe);
        }
        if editable
            && (selecting || region_tool)
            && response.drag_started_by(egui::PointerButton::Primary)
            && let Some(origin) = ui.input(|input| input.pointer.press_origin())
        {
            response.request_focus();
            let resize = handle.is_some_and(|handle| handle.contains(origin));
            if region_tool {
                let index = if resize {
                    self.selected_region.and_then(|id| self.region_index(id))
                } else {
                    self.regions
                        .iter()
                        .rposition(|region| source_rect(region, rect, scale).contains(origin))
                };
                if let Some(index) = index {
                    let before = self.regions[index].clone();
                    self.select_region(before.id, false);
                    self.end_edit();
                    self.drag = Some(CanvasDrag::EditRegion {
                        before,
                        origin,
                        resize,
                    });
                } else if rect.contains(origin) {
                    self.end_edit();
                    self.drag = Some(CanvasDrag::DrawRegion { origin });
                }
            } else {
                let hit = if resize {
                    self.single_selection()
                } else {
                    hit_lettering(&self.lettering, rect, scale, origin)
                };
                if let Some(id) = hit {
                    if !additive {
                        if !self.selected.contains(&id) {
                            self.select_lettering(Some(id), false);
                        }
                        self.end_edit();
                        let before = self
                            .selected_frames()
                            .map(|(index, frame)| (index, frame.clone()))
                            .collect();
                        self.drag = Some(CanvasDrag::Frames {
                            before,
                            origin,
                            resize,
                        });
                    }
                } else {
                    self.end_edit();
                    self.drag = Some(CanvasDrag::Marquee { origin, additive });
                }
            }
        }

        let mut marquee = None;
        let mut crop = None;
        if let (Some(drag), Some(pointer)) = (&self.drag, response.interact_pointer_pos()) {
            match drag {
                CanvasDrag::Frames {
                    before,
                    origin,
                    resize,
                } => {
                    let points = (pointer - *origin) / scale;
                    let delta = (points.x.round() as i64, points.y.round() as i64);
                    if *resize {
                        let (index, initial) = &before[0];
                        let frame = &mut self.lettering[*index];
                        let resized_width = (i64::from(initial.width) + delta.0)
                            .clamp(1, i64::from(width - frame.x))
                            as u32;
                        let resized_height = (i64::from(initial.height) + delta.1)
                            .clamp(1, i64::from(height - frame.y))
                            as u32;
                        self.relayout |=
                            (frame.width, frame.height) != (resized_width, resized_height);
                        (frame.width, frame.height) = (resized_width, resized_height);
                    } else {
                        translate_frames(&mut self.lettering, before, (width, height), delta);
                    }
                }
                CanvasDrag::Marquee { origin, additive } => {
                    marquee = Some((Rect::from_two_pos(*origin, pointer), *additive));
                }
                CanvasDrag::DrawRegion { origin } => {
                    crop = Some(Rect::from_two_pos(
                        *origin,
                        pointer.clamp(rect.min, rect.max),
                    ));
                }
                CanvasDrag::EditRegion {
                    before,
                    origin,
                    resize,
                } => {
                    if let Some(index) = self.region_index(before.id) {
                        let region = &mut self.regions[index];
                        let delta = (pointer - *origin) / scale;
                        let shifted = |value, movement: f32, min, max| {
                            (i64::from(value) + movement.round() as i64)
                                .clamp(i64::from(min), i64::from(max))
                                as u32
                        };
                        if *resize {
                            region.width = shifted(before.width, delta.x, 1, width - region.x);
                            region.height = shifted(before.height, delta.y, 1, height - region.y);
                        } else {
                            region.x = shifted(before.x, delta.x, 0, width - before.width);
                            region.y = shifted(before.y, delta.y, 0, height - before.height);
                        }
                        // Derive metadata from the drag start so returning to it is a true no-op.
                        region.detection = before.detection;
                        region.update_detection_bounds(before.bounds());
                    }
                }
            }
        }
        let released = ui.input(|input| input.pointer.primary_released());
        if self.drag.is_some() && released {
            self.commit_drag();
            if let Some(bounds) = crop.take()
                && bounds.width() >= 4.0
                && bounds.height() >= 4.0
            {
                let min = (bounds.min - rect.min) / scale;
                let max = (bounds.max - rect.min) / scale;
                let x = (min.x.round() as u32).min(width - 1);
                let y = (min.y.round() as u32).min(height - 1);
                let w = (max.x.round() as u32).clamp(x + 1, width) - x;
                let h = (max.y.round() as u32).clamp(y + 1, height) - y;
                self.add_region([x, y, w, h]);
            }
            if let Some((bounds, additive)) = marquee.take() {
                let mut selected = if additive {
                    self.selected.clone()
                } else {
                    HashSet::new()
                };
                selected.extend(
                    self.lettering
                        .iter()
                        .filter(|frame| bounds.intersects(frame_rect(frame, rect, scale)))
                        .map(|frame| frame.id),
                );
                self.set_lettering_selection(selected);
            }
        }
        if editable
            && response.clicked()
            && let Some(at) = response.interact_pointer_pos()
        {
            if matches!(self.tool, ViewTool::Text) && rect.contains(at) {
                let source = (at - rect.min) / scale;
                self.add_text(source.x as u32, source.y as u32);
            } else if region_tool {
                if let Some(region) = self
                    .regions
                    .iter()
                    .rev()
                    .find(|r| source_rect(r, rect, scale).contains(at))
                {
                    self.select_region(region.id, response.double_clicked());
                } else {
                    self.select_lettering(None, false);
                }
            } else if selecting {
                let hit = hit_lettering(&self.lettering, rect, scale, at);
                if additive {
                    if let Some(id) = hit {
                        self.toggle_lettering(id);
                    }
                } else {
                    self.select_lettering(hit, response.double_clicked());
                }
            }
        }

        if self.relayout {
            self.refresh_layers(ui.ctx());
            ui.ctx().request_repaint();
        }
        painter.rect_filled(rect, 0, Color32::WHITE);
        painter.image(canvas, rect, UV, Color32::WHITE);
        let overlay = painter.with_clip_rect(area.intersect(rect));
        self.draw_paint(&overlay, rect, scale);
        self.draw_search_matches(&overlay, rect, scale);
        for frame in &self.lettering {
            if let Some(layer) = self.rendered.get(&frame.id) {
                let origin = frame_rect(frame, rect, scale).min + layer.offset * scale;
                overlay.image(
                    layer.texture.id(),
                    Rect::from_min_size(origin, layer.size * scale),
                    UV,
                    Color32::WHITE,
                );
            }
        }
        for frame in &self.lettering {
            let bounds = frame_rect(frame, rect, scale);
            let selected = if let Some((selection, additive)) = marquee {
                selection.intersects(bounds) || (additive && self.selected.contains(&frame.id))
            } else {
                self.selected.contains(&frame.id)
            };
            if selected {
                let warning = self
                    .rendered
                    .get(&frame.id)
                    .is_some_and(|layer| layer.overflow);
                let color = if warning { ORANGE } else { BLUE };
                overlay.rect_stroke(bounds, 0, (1.0, color), egui::StrokeKind::Inside);
                if self.selected.len() == 1 && marquee.is_none() {
                    overlay.rect_filled(resize_handle(bounds), 0, color);
                }
            }
        }
        let linked = self
            .single_selection()
            .and_then(|id| self.linked_region(id))
            .map(|region| region.id);
        for region in &self.regions {
            let selected = self.selected_region == Some(region.id);
            if region_tool || selected || linked == Some(region.id) {
                let bounds = source_rect(region, rect, scale);
                let stroke = if selected { 2.0 } else { 1.0 };
                overlay.rect_stroke(bounds, 0, (stroke, SOURCE_COLOR), egui::StrokeKind::Inside);
                if selected && region_tool {
                    overlay.rect_filled(resize_handle(bounds), 0, SOURCE_COLOR);
                }
            }
        }
        if let Some(bounds) = crop {
            overlay.rect_stroke(bounds, 0, (2.0, SOURCE_COLOR), egui::StrokeKind::Inside);
        }
        if editable
            && self.tool.paints()
            && let Some(pointer) = response.hover_pos().filter(|at| rect.contains(*at))
        {
            ui.ctx().set_cursor_icon(egui::CursorIcon::None);
            let radius = self.paint.radius() * scale;
            overlay.circle_stroke(pointer, radius, (2.5, Color32::BLACK));
            overlay.circle_stroke(pointer, radius, (1.0, Color32::WHITE));
            if let Some([r, g, b]) = self.color.brush_preview(self.current_page()) {
                let swatch =
                    Rect::from_min_size(pointer + egui::vec2(10.0, 10.0), Vec2::splat(14.0));
                overlay.rect_filled(swatch, 2.0, Color32::from_rgb(r, g, b));
                overlay.rect_stroke(swatch, 2.0, (1.0, Color32::WHITE), egui::StrokeKind::Inside);
            }
        }
        if let Some((bounds, _)) = marquee {
            painter.rect_filled(bounds, 0, BLUE.gamma_multiply(0.16));
            painter.rect_stroke(bounds, 0, (1.0, BLUE), egui::StrokeKind::Inside);
        }
        let zoom_bar_visible =
            !self.color.picking() && !panning && size.x >= 260.0 && size.y >= 320.0;
        if zoom_bar_visible
            && let Some(action) =
                self.workspace
                    .zoom_bar
                    .show(ui.ctx(), area, scale, Instant::now())
        {
            let updated =
                self.workspace
                    .apply_zoom_bar_action(page_id, action, size, pixels, Instant::now());
            self.zoom = if updated.fit_to_page {
                1.0
            } else {
                updated.scale / fit
            };
            self.pan = updated.pan;
        }
        self.floating_toolbar(ui.ctx(), area, rect, scale, panning, zoom_bar_visible);
    }

    fn pages_panel(&mut self, ui: &mut egui::Ui) {
        let can_change = !self.file_operation_running();
        ui.horizontal(|ui| {
            ui.strong(format!("{} หน้า", self.pages.len()));
            if file_button(
                ui,
                can_change,
                egui::include_image!("../assets/image-plus.svg"),
                "เพิ่มภาพต่อท้ายโปรเจกต์",
            ) {
                self.import(ui.ctx(), None);
            }
        });
        ui.separator();
        let active = self.current_page();
        let mut visible = HashSet::new();
        let mut pick = None;
        let rows_enabled =
            self.opening.is_none() && self.saving.is_none() && self.exporting.is_none();
        egui::ScrollArea::vertical()
            .id_salt("project-pages")
            .max_height((ui.available_height() - 36.0).max(0.0))
            .auto_shrink([false, false])
            .show_rows(ui, 155.0, self.pages.len(), |ui, rows| {
                for index in rows {
                    let page = &self.pages[index];
                    visible.insert(page.id);
                    ui.allocate_ui(egui::vec2(ui.available_width(), 155.0), |ui| {
                        let selected = self.wanted_page.or(active) == Some(page.id);
                        let label = format!("หน้า {} · {}", index + 1, page.name);
                        let name = ui
                            .add_enabled(
                                rows_enabled,
                                egui::Button::new(egui::RichText::new(&label).strong())
                                    .selected(selected)
                                    .truncate(),
                            )
                            .on_hover_text(&page.name);
                        if name.clicked() {
                            pick = Some(page.id);
                        }
                        if let Some(Some(texture)) = self.thumbnails.get(&page.id) {
                            if ui
                                .add(
                                    egui::Image::new((texture.id(), texture.resolution_vec2()))
                                        .max_size(egui::vec2(ui.available_width(), 128.0))
                                        .alt_text(format!("รูปย่อหน้า {}", index + 1))
                                        .sense(egui::Sense::click()),
                                )
                                .clicked()
                                && rows_enabled
                            {
                                pick = Some(page.id);
                            }
                        } else {
                            ui.label(if self.thumbnails.contains_key(&page.id) {
                                "รอเปิดหน้าเพื่อสร้างรูปย่อ"
                            } else {
                                "กำลังโหลดรูปย่อ…"
                            });
                        }
                    });
                }
            });
        self.visible_thumbnails = visible;
        self.thumbnails
            .retain(|id, _| self.visible_thumbnails.contains(id));
        if self.loading_thumbnails.is_none() {
            let missing: Vec<_> = self
                .pages
                .iter()
                .filter(|page| {
                    self.visible_thumbnails.contains(&page.id)
                        && !self.thumbnails.contains_key(&page.id)
                })
                .cloned()
                .collect();
            if !missing.is_empty() {
                let source = self.artwork_source().cloned();
                self.loading_thumbnails = Some(background(ui.ctx(), move || {
                    Ok(project::load_thumbnails(&missing, source.as_ref()))
                }));
            }
        }
        if let Some(id) = pick {
            self.wanted_page = (Some(id) != active).then_some(id);
            self.start_page_load(ui.ctx());
        }
        let chosen = self.pages.iter().position(|page| Some(page.id) == active);
        ui.separator();
        ui.horizontal(|ui| {
            if file_button(
                ui,
                can_change && chosen.is_some(),
                egui::include_image!("../assets/page-insert.svg"),
                "แทรกภาพก่อนหน้าที่เลือก",
            ) {
                self.import(ui.ctx(), active);
            }
            if file_button(
                ui,
                can_change && chosen.is_some_and(|page| page > 0),
                egui::include_image!("../assets/page-up.svg"),
                "ย้ายหน้าขึ้น",
            ) {
                self.move_page(-1);
            }
            if file_button(
                ui,
                can_change && chosen.is_some_and(|page| page + 1 < self.pages.len()),
                egui::include_image!("../assets/page-down.svg"),
                "ย้ายหน้าลง",
            ) {
                self.move_page(1);
            }
            if file_button(
                ui,
                can_change && chosen.is_some(),
                egui::include_image!("../assets/page-remove.svg"),
                "นำหน้าออกจากโปรเจกต์",
            ) {
                self.remove_page(ui.ctx());
            }
        });
    }

    fn probe(
        &mut self,
        ctx: &egui::Context,
        paths: &[PathBuf],
        output: &Path,
    ) -> document::Result<()> {
        let Opened::Import {
            pages, failures, ..
        } = import_pages(paths, None)
        else {
            unreachable!()
        };
        if !failures.is_empty() {
            return Err(failures.join("\n").into());
        }
        self.pages = pages;
        let first = self
            .pages
            .first()
            .ok_or("probe requires at least one image")?;
        self.show_page(ctx, first.id, project::load_page(first, None)?);
        let (width, height) = self.page.as_ref().unwrap().artwork.pixels.dimensions();
        self.add_text(width / 5, height / 6);
        let frame = &mut self.lettering[0];
        frame.text = "สักสองหรือสามเดือนก่อนมั้ง?\nน้ำ เก้าอี้ 123".into();
        frame.size = 144;
        frame.underline = true;
        frame.fill_color = [22, 55, 130, 255];
        frame.outline_color = [255, 249, 213, 255];
        frame.outline = 3.0;
        self.fit_probe_text();
        if self.lettering[0].size >= 144 {
            return Err("The probe text was expected to shrink".into());
        }
        self.add_text(width / 2, height / 2);
        let frame = &mut self.lettering[1];
        frame.text = "บรรทัดที่สอง".into();
        frame.size = 26;
        self.fit_probe_text();
        self.add_region([
            width / 10,
            height / 10,
            (width / 4).max(1),
            (height / 8).max(1),
        ]);
        self.regions[0].source = "ข้อความต้นฉบับสำหรับตรวจงาน".into();
        self.remember_edits();
        let project_path = output.join("roundtrip.mzk");
        let saved = project::save_new(&project_path, &self.pages, self.reader, None)?;
        for page in &mut self.pages {
            page.mark_saved();
        }
        self.lettering[0].underline = false;
        self.remember_edits();
        project::save(saved, &self.pages, self.reader)?;
        let expected = self.lettering.clone();
        let expected_regions = self.regions.clone();
        let expected_order: Vec<_> = self.pages.iter().map(|page| page.id).collect();
        let (pages, saved) = project::open(&project_path)?;
        if pages[0].lettering != expected
            || pages[0].regions != expected_regions
            || !pages.iter().map(|page| page.id).eq(expected_order)
        {
            return Err("Opening the saved project changed the page order or lettering".into());
        }
        let first = Some(project::load_page(&pages[0], Some(&saved))?);
        self.accept_opened(
            ctx,
            Opened::Project {
                pages,
                saved,
                first,
                recovery_slot: None,
            },
        );
        let cancel = AtomicBool::new(false);
        export::export_png(
            &self.page.as_ref().unwrap().artwork,
            &self.lettering,
            &mut self.renderer,
            &output.join("export.png"),
            &cancel,
        )?;
        export::export_zip(
            &self.pages,
            self.project.as_ref(),
            &mut self.renderer,
            &output.join("all-pages.zip"),
            &cancel,
            |_, _| {},
        )?;
        self.select_region(expected_regions[0].id, false);
        self.inspector_tab = InspectorTab::Properties;
        self.screenshot = Some(output.join("workspace.png"));
        Ok(())
    }
}

impl eframe::App for Editor {
    fn logic(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        if self.probe_frames == 0 && ctx.input(|input| input.viewport().close_requested()) {
            if self.recovery.closing {
                if self.recovery.checkpoint.is_some() {
                    ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                }
            } else if self.batch_running() {
                self.pause_workflow_run();
                self.batch_detect.stop();
                self.ocr_batch.stop();
                self.clean_batch.stop();
                self.translation_batch.stop();
                self.stop_guided_fit();
                self.stop_selected_fit(false);
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                self.message("กำลังหยุดคิว…", false);
            } else if self.translation.is_some() {
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                self.stop_translation();
            } else if self.google_settings.open {
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                self.google_settings.stop_or_close();
            } else if self.model_settings.open {
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                self.model_settings.stop_or_close();
            } else if self.clean.is_some() {
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                self.close_clean();
            } else if self.file_operation_running() {
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                if let Some(Detection {
                    stage: DetectionStage::Running { cancel, .. },
                    ..
                }) = &self.detection
                {
                    cancel.store(true, Ordering::Relaxed);
                    self.message("กำลังหยุดตรวจจับ…", false);
                } else if let Some(OcrReading {
                    stage: OcrStage::Running { cancel, .. },
                    ..
                }) = &self.ocr
                {
                    cancel.store(true, Ordering::Relaxed);
                    self.message("กำลังหยุดอ่านต้นฉบับ…", false);
                } else {
                    self.message("รอให้งานไฟล์เสร็จก่อนปิด", false);
                }
            } else if !self.confirm_discard("ปิดหน้าต่าง") {
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
            } else {
                self.retire_recovery();
                if self.recovery.checkpoint.is_some() {
                    ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                    self.recovery.closing = true;
                    self.message("กำลังปิดสำเนากู้คืน…", false);
                }
            }
        }
        if let Some(result) = self.opening.as_ref().and_then(take_result) {
            self.opening = None;
            match result {
                Ok(opened) => self.accept_opened(ctx, opened),
                Err(error) => self.message(format!("เปิดไฟล์ไม่สำเร็จ · {error}"), true),
            }
        }
        if let Some(result) = self.saving.as_ref().and_then(take_result) {
            self.saving = None;
            let save_ok = match result {
                Ok(saved) => {
                    self.project = Some(saved);
                    self.recovery.restored = false;
                    for page in &mut self.pages {
                        page.mark_saved();
                    }
                    self.checkpoint_workflow_run();
                    let status = if self.dirty() {
                        "บันทึกแล้ว · ยังมีการแก้ไขใหม่"
                    } else {
                        "บันทึกโปรเจกต์แล้ว"
                    };
                    self.message(status, false);
                    true
                }
                Err(error) => {
                    self.message(format!("บันทึกโปรเจกต์ไม่สำเร็จ · {error}"), true);
                    false
                }
            };
            if let Some(decision) =
                self.unsaved_prompt
                    .on_save_finished(save_ok, self.dirty(), self.history_revision())
            {
                self.handle_unsaved_decision(ctx, decision);
            }
        }
        self.poll_export(ctx);
        self.poll_detection();
        self.poll_ocr(ctx);
        self.poll_gpu_check();
        self.poll_model_settings();
        self.poll_google_settings();
        self.poll_clean(ctx);
        self.refresh_clean_canvas(ctx);
        self.refresh_paint(ctx);
        if let Some((id, result)) = self
            .loading_page
            .as_ref()
            .and_then(|(id, receiver)| take_result(receiver).map(|result| (*id, result)))
        {
            self.loading_page = None;
            if self.wanted_page == Some(id) {
                self.wanted_page = None;
                match result {
                    Ok(page) => {
                        let repaired = self.show_page(ctx, id, page);
                        if repaired {
                            self.message("สร้างรูปย่อใหม่แล้ว", false);
                        }
                    }
                    Err(error) => self.message(format!("เปิดหน้าไม่สำเร็จ · {error}"), true),
                }
            }
        }
        self.start_page_load(ctx);
        self.poll_translation();
        if let Some(result) = self.loading_thumbnails.as_ref().and_then(take_result) {
            self.loading_thumbnails = None;
            if let Ok(loaded) = result {
                for (id, pixels) in loaded {
                    if self.visible_thumbnails.contains(&id) {
                        let thumbnail = pixels
                            .as_ref()
                            .map(|pixels| texture(ctx, "thumbnail", pixels));
                        self.thumbnails.insert(id, thumbnail);
                    }
                }
            }
        }
        self.poll_recovery(ctx);
        self.poll_batch_detection(ctx);
        self.poll_ocr_batch(ctx);
        self.poll_clean_batch(ctx);
        self.poll_translation_batch(ctx);
        if self.selected_fit.is_some()
            && self.drag.is_none()
            && !self.paint.active()
            && ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Escape))
        {
            self.stop_selected_fit(false);
        }
        self.poll_selected_fit();
        self.poll_guided_fit();
        self.poll_workflow_run(ctx);
        self.poll_replacement(ctx);
        self.refresh_search(ctx);
        if ctx.input(|input| input.viewport().close_requested())
            && !self.allow_close
            && self.dirty()
        {
            ctx.send_viewport_cmd(egui::ViewportCommand::CancelClose);
            let prior = ctx.memory(|m| m.focused());
            if let Some(action) =
                self.unsaved_prompt
                    .request(page_ops::PendingFileAction::CloseApp, true, prior)
            {
                self.execute_pending_file_action(ctx, action);
            }
        }
        self.history_popup
            .sync_revision(ctx, self.history_revision());
        let modal_open = self.modal_open();
        if !modal_open && !self.file_operation_running() {
            let dropped: Vec<PathBuf> = ctx.input(|input| {
                input
                    .raw
                    .dropped_files
                    .iter()
                    .map(|file| file.path().to_path_buf())
                    .collect()
            });
            if !dropped.is_empty() {
                let mut supported: Vec<PathBuf> = dropped
                    .into_iter()
                    .filter(|path| page_ops::is_supported_page_image(path))
                    .collect();
                if supported.is_empty() {
                    self.message("ไม่รองรับไฟล์ประเภทนี้ · ใช้ PNG, JPG, WebP, BMP หรือ GIF", true);
                } else {
                    page_ops::natural_sort_paths(&mut supported);
                    self.begin_import(ctx, supported, None);
                }
            }
        }
        if modal_open {
            self.history_popup.close(ctx, false);
            return;
        }
        if self.history_popup.is_open() {
            if let Some(plan) = self.history_popup.handle_keys(ctx) {
                self.apply_history_jump(plan);
            }
            return;
        }
        if self.workspace.handle_help_keys(ctx, modal_open) {
            return;
        }
        if self.workspace.pages_preview_open
            && ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Escape))
        {
            self.workspace.close_pages_preview(Some(ctx), true);
            return;
        }
        if (self.color.picking() && self.opening.is_none())
            || self.toasts.handle_escape(ctx)
            || self.color_popup_escape(ctx)
            || self.search_shortcuts(ctx)
        {
            return;
        }
        let focus_targets = workspace_ui::FocusTargets {
            pages: Some(if self.workspace.pages_docked {
                workspace_ui::pages_panel_id()
            } else {
                self.workspace
                    .pages_toggle_id
                    .unwrap_or_else(workspace_ui::pages_dock_toggle_id)
            }),
            workflow: Some(workspace_ui::workflow_toolbar_id()),
            canvas: self.page.is_some().then(workspace_ui::canvas_id),
            inspector: Some(if self.workspace.inspector_docked {
                workspace_ui::inspector_panel_id()
            } else {
                self.workspace
                    .inspector_toggle_id
                    .unwrap_or_else(workspace_ui::inspector_dock_toggle_id)
            }),
        };
        if self
            .workspace
            .handle_focus_cycle_keys(
                ctx,
                focus_targets,
                modal_open,
                self.drag.is_some() || self.paint.active(),
            )
            .is_some()
        {
            return;
        }
        self.handle_shortcuts(ctx);
    }

    fn ui(&mut self, ui: &mut egui::Ui, _frame: &mut eframe::Frame) {
        if self.recovery.closing {
            ui.disable();
        }
        let ctx = ui.ctx().clone();
        let has_page = self.page.is_some();
        let can_save = self.can_save();
        let mut pages_toggle_rect = Rect::NOTHING;
        let mut pages_toggle_hovered = false;
        let mut help_anchor = Pos2::new(ctx.content_rect().right() - 280.0, 46.0);
        let top_bar = egui::Panel::top("window-tools")
            .exact_size(42.0)
            .show(ui, |ui| {
                ui.horizontal_centered(|ui| {
                    ui.strong("MOXZK");
                    ui.add_space(6.0);
                    let pages_toggle = ui
                        .push_id(workspace_ui::pages_dock_toggle_id(), |ui| {
                            ui.add(egui::Button::selectable(self.workspace.pages_docked, "หน้า"))
                                .on_hover_text(self.workspace.pages_dock_tooltip())
                                .accessible_name(self.workspace.pages_dock_tooltip())
                        })
                        .inner;
                    self.workspace.pages_toggle_id = Some(pages_toggle.id);
                    pages_toggle_rect = pages_toggle.rect;
                    pages_toggle_hovered = pages_toggle.hovered();
                    if pages_toggle.clicked() {
                        self.workspace.toggle_pages_docked();
                    } else if pages_toggle_hovered && !self.workspace.pages_docked {
                        self.workspace.hover_pages_dock(
                            !self.file_operation_running(),
                            self.drag.is_some() || self.paint.active(),
                            ui.input(|i| i.pointer.primary_down()),
                        );
                    }
                    ui.add_space(6.0);
                    if ui
                        .add_enabled(
                            self.opening.is_none()
                                && (!self.undo.is_empty()
                                    || self.pending_edit.is_some()
                                    || !self.project_undo.is_empty()
                                    || self.story_before.is_some()),
                            egui::Button::new("เลิกทำ"),
                        )
                        .clicked()
                    {
                        self.undo();
                    }
                    if ui
                        .add_enabled(
                            self.opening.is_none()
                                && (!self.redo.is_empty() || !self.project_redo.is_empty()),
                            egui::Button::new("ทำซ้ำ"),
                        )
                        .clicked()
                    {
                        self.redo();
                    }
                    let has_history = !self.undo.is_empty()
                        || !self.redo.is_empty()
                        || !self.project_undo.is_empty()
                        || !self.project_redo.is_empty();
                    let history_rev = self.history_revision();
                    let has_project = self.project.is_some();
                    let page_number = self
                        .current_page()
                        .and_then(|id| self.pages.iter().position(|p| p.id == id))
                        .map(|idx| idx + 1);
                    let undo_ref = &self.undo;
                    let redo_ref = &self.redo;
                    let project_undo_ref = &self.project_undo;
                    let project_redo_ref = &self.project_redo;
                    self.history_popup
                        .button(ui, self.opening.is_none() && has_history, || {
                            let page_undo: Vec<_> = undo_ref
                                .iter()
                                .map(|edit| edit_history::TimelineItem {
                                    order: edit.order,
                                    action: page_change_action(&edit.change),
                                    page_number,
                                })
                                .collect();
                            let page_redo: Vec<_> = redo_ref
                                .iter()
                                .map(|edit| edit_history::TimelineItem {
                                    order: edit.order,
                                    action: page_change_action(&edit.change),
                                    page_number,
                                })
                                .collect();
                            let project_undo: Vec<_> = project_undo_ref
                                .iter()
                                .map(|(order, change)| edit_history::TimelineItem {
                                    order: *order,
                                    action: project_change_action(change),
                                    page_number: None,
                                })
                                .collect();
                            let project_redo: Vec<_> = project_redo_ref
                                .iter()
                                .map(|(order, change)| edit_history::TimelineItem {
                                    order: *order,
                                    action: project_change_action(change),
                                    page_number: None,
                                })
                                .collect();
                            edit_history::TimelineSnapshot::from_stacks(
                                history_rev,
                                has_project,
                                &page_undo,
                                &project_undo,
                                &page_redo,
                                &project_redo,
                            )
                        });
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        let inspector_toggle = ui
                            .push_id(workspace_ui::inspector_dock_toggle_id(), |ui| {
                                ui.add(egui::Button::selectable(
                                    self.workspace.inspector_docked,
                                    "แผงขวา",
                                ))
                                .on_hover_text(self.workspace.inspector_dock_tooltip())
                                .accessible_name(self.workspace.inspector_dock_tooltip())
                            })
                            .inner;
                        self.workspace.inspector_toggle_id = Some(inspector_toggle.id);
                        if inspector_toggle.clicked() {
                            self.workspace.toggle_inspector_docked();
                        }
                        if let Some(shortcut) = self
                            .workspace
                            .show_inspector_shortcut_rail(ui, self.opening.is_none())
                        {
                            self.inspector_tab = match shortcut {
                                workspace_ui::InspectorShortcut::Properties => {
                                    InspectorTab::Properties
                                }
                                workspace_ui::InspectorShortcut::Layers => InspectorTab::Layers,
                                workspace_ui::InspectorShortcut::Search => InspectorTab::Search,
                                workspace_ui::InspectorShortcut::Story => InspectorTab::Story,
                            };
                        }
                        let help_btn = ui
                            .push_id(workspace_ui::help_button_id(), |ui| {
                                ui.add(egui::Button::selectable(self.workspace.help_open, "?"))
                                    .on_hover_text("วิธีใช้และคีย์ลัด · F1")
                                    .accessible_name("วิธีใช้และคีย์ลัด")
                            })
                            .inner;
                        help_anchor = Pos2::new(
                            (help_btn.rect.right() - 294.0).max(8.0),
                            help_btn.rect.bottom() + 4.0,
                        );
                        if help_btn.clicked() {
                            self.workspace.toggle_help(&ctx);
                        }
                        self.gpu_menu(ui);
                        self.toasts.history_button(ui);
                        if can_save {
                            let name = self
                                .project
                                .as_ref()
                                .and_then(|p| p.path.file_name())
                                .map(|name| name.to_string_lossy())
                                .unwrap_or_else(|| "ยังไม่ได้บันทึก".into());
                            if self.dirty() {
                                ui.label(format!("{name} *"));
                            } else {
                                ui.label(name);
                            }
                        }
                    });
                });
            });
        egui::Panel::bottom("status")
            .exact_size(28.0)
            .show(ui, |ui| {
                ui.horizontal_centered(|ui| {
                    ui.colored_label(
                        if self.problem {
                            ORANGE
                        } else {
                            ui.visuals().text_color()
                        },
                        &self.status,
                    );
                    if self.batch_detect.can_stop() && ui.button("หยุดคิวตรวจจับ").clicked()
                    {
                        self.batch_detect.stop();
                        self.message("กำลังหยุดคิวตรวจจับ…", false);
                    }
                    if self.ocr_batch.can_stop() && ui.button("หยุดคิวอ่านต้นฉบับ").clicked()
                    {
                        self.ocr_batch.stop();
                        self.message("กำลังหยุดคิวอ่านต้นฉบับ…", false);
                    }
                    if self.clean_batch.can_stop() && ui.button("หยุดคิวลบข้อความ").clicked()
                    {
                        self.clean_batch.stop();
                        self.message("กำลังหยุดคิวลบข้อความ…", false);
                    }
                    if let Some(Detection {
                        stage: DetectionStage::Running { cancel, .. },
                        ..
                    }) = &self.detection
                        && ui
                            .add_enabled(
                                !cancel.load(Ordering::Relaxed),
                                egui::Button::new("หยุดตรวจจับ"),
                            )
                            .clicked()
                    {
                        cancel.store(true, Ordering::Relaxed);
                        self.message("กำลังหยุดตรวจจับ…", false);
                    }
                    if let Some(OcrReading {
                        stage: OcrStage::Running { cancel, .. },
                        ..
                    }) = &self.ocr
                        && ui
                            .add_enabled(
                                !cancel.load(Ordering::Relaxed),
                                egui::Button::new("หยุดอ่านต้นฉบับ"),
                            )
                            .clicked()
                    {
                        cancel.store(true, Ordering::Relaxed);
                        self.message("กำลังหยุดอ่านต้นฉบับ…", false);
                    }
                    if self.translation_batch.can_stop() && ui.button("หยุดคิวแปล").clicked()
                    {
                        self.translation_batch.stop();
                        self.message("กำลังหยุดคิวแปล…", false);
                    }
                    if self
                        .translation
                        .as_ref()
                        .is_some_and(translate::Job::can_stop)
                        && ui.button("หยุดแปล").clicked()
                    {
                        self.stop_translation();
                    }
                    if let Some(job) = &self.exporting
                        && ui
                            .add_enabled(
                                !job.cancel.load(Ordering::Relaxed),
                                egui::Button::new("ยกเลิกการส่งออก"),
                            )
                            .clicked()
                    {
                        job.cancel.store(true, Ordering::Relaxed);
                        self.message("กำลังยกเลิกการส่งออก…", false);
                    }
                });
            });
        let files_panel = egui::Panel::left("files").exact_size(48.0).show(ui, |ui| {
            let ready = !self.file_operation_running();
            if file_button(
                ui,
                ready,
                egui::include_image!("../assets/project-new.svg"),
                "โปรเจกต์ใหม่ · Ctrl+N",
            ) {
                self.request_new_project(&ctx);
            }
            if file_button(
                ui,
                ready,
                egui::include_image!("../assets/project-open.svg"),
                "เปิดโปรเจกต์ · Ctrl+Shift+O",
            ) {
                self.open(&ctx);
            }
            if self.recovery.root.is_some()
                && file_button(
                    ui,
                    ready && self.recovery.scan.is_none(),
                    egui::include_image!("../assets/project-recovery.svg"),
                    "กู้คืนงานที่ยังไม่บันทึก",
                )
            {
                self.show_recovery(&ctx, false);
            }
            if file_button(
                ui,
                ready,
                egui::include_image!("../assets/image-plus.svg"),
                "นำเข้าภาพ · Ctrl+O",
            ) {
                self.import(&ctx, None);
            }
            if file_button(
                ui,
                ready && has_page && !self.batch_running(),
                egui::include_image!("../assets/detect-region.svg"),
                "ตรวจจับกรอบต้นฉบับหน้านี้",
            ) {
                self.begin_detection();
            }
            self.batch_detect_menu(ui);
            ui.separator();
            if file_button(
                ui,
                ready && can_save,
                egui::include_image!("../assets/project-save.svg"),
                "บันทึกโปรเจกต์ · Ctrl+S",
            ) {
                self.save(&ctx, false);
            }
            if file_button(
                ui,
                ready && can_save,
                egui::include_image!("../assets/project-save-as.svg"),
                "บันทึกเป็น · Ctrl+Shift+S",
            ) {
                self.save(&ctx, true);
            }
            let icon = egui::Image::new(egui::include_image!("../assets/project-export.svg"))
                .fit_to_exact_size(Vec2::splat(16.0));
            let export = ui
                .add_enabled(ready && !self.pages.is_empty(), egui::Button::image(icon))
                .on_hover_text("ส่งออกภาพ")
                .accessible_name("ส่งออกภาพ");
            if export.enabled() {
                egui::Popup::menu(&export).show(|ui| {
                    let ready = self.workflow_ready_pages();
                    let pending = ready.as_ref().map_or(0, |ids| self.pages.len() - ids.len());
                    let current_pending = self
                        .current_page()
                        .is_some_and(|page| ready.as_ref().is_some_and(|ids| !ids.contains(&page)));
                    let current_label = if current_pending {
                        "หน้านี้ · ยังมีงานค้าง · PNG"
                    } else {
                        "หน้านี้ · PNG"
                    };
                    if ui
                        .add_enabled(has_page, egui::Button::new(current_label))
                        .clicked()
                    {
                        ui.close();
                        self.export_current(&ctx);
                    }
                    if let Some(ids) = ready.as_ref().filter(|ids| !ids.is_empty() && pending > 0)
                        && ui
                            .button(format!("เฉพาะ {} หน้าที่พร้อม · ZIP", ids.len()))
                            .clicked()
                    {
                        ui.close();
                        self.export_pages(&ctx, true);
                    }
                    let all_label = if pending > 0 {
                        format!("ทุกหน้า · รวม {pending} หน้าที่ยังค้าง · ZIP")
                    } else {
                        "ทุกหน้า · ZIP".into()
                    };
                    if ui.button(all_label).clicked() {
                        ui.close();
                        self.export_pages(&ctx, false);
                    }
                });
            }
        });
        let workspace_width = (ctx.content_rect().width() - workspace_ui::LEFT_RAIL_WIDTH).max(0.0);
        let (pages_w, inspector_w, dock_limits) = workspace_ui::clamp_dock_widths(
            workspace_width,
            self.workspace.pages_docked,
            self.workspace.inspector_docked,
            self.workspace.pages_width,
            self.workspace.inspector_width,
        );
        if self.workspace.pages_docked {
            let pages_panel = egui::Panel::left("pages")
                .default_size(pages_w)
                .min_size(dock_limits.pages_min)
                .max_size(dock_limits.pages_max)
                .show(ui, |ui| {
                    let _ = ui.interact(
                        Rect::from_min_size(ui.cursor().min, Vec2::splat(1.0)),
                        workspace_ui::pages_panel_id(),
                        egui::Sense::focusable_noninteractive(),
                    );
                    self.pages_panel(ui);
                });
            self.workspace.pages_width = pages_panel.response.rect.width();
        }
        if self.workspace.inspector_docked {
            let inspector_panel = egui::Panel::right("inspector")
                .default_size(inspector_w)
                .min_size(dock_limits.inspector_min)
                .max_size(dock_limits.inspector_max)
                .frame(egui::Frame::side_top_panel(ui.style()).fill(INSPECTOR))
                .show(ui, |ui| {
                    ui.set_min_width(ui.available_width());
                    let _ = ui.interact(
                        Rect::from_min_size(ui.cursor().min, Vec2::splat(1.0)),
                        workspace_ui::inspector_panel_id(),
                        egui::Sense::focusable_noninteractive(),
                    );
                    ui.add_enabled_ui(self.opening.is_none(), |ui| self.inspector_panel(ui));
                });
            self.workspace.inspector_width = inspector_panel.response.rect.width();
        }
        egui::CentralPanel::default()
            .frame(egui::Frame::new().fill(CANVAS))
            .show(ui, |ui| {
                if has_page {
                    ui.add_space(6.0);
                    ui.horizontal(|ui| {
                        if ui
                            .selectable_label(matches!(self.tool, ViewTool::Select), "เลือก")
                            .clicked()
                        {
                            self.use_select_tool();
                        }
                        if ui
                            .selectable_label(matches!(self.tool, ViewTool::Pan), "แพน")
                            .clicked()
                        {
                            self.set_canvas_tool(ViewTool::Pan);
                        }
                        if ui
                            .add_enabled(
                                self.lettering.len() < document::MAX_LETTERING_PER_PAGE
                                    && self.opening.is_none(),
                                icon_action(
                                    egui::include_image!("../assets/type.svg"),
                                    "เพิ่มข้อความ · T",
                                ),
                            )
                            .clicked()
                        {
                            self.set_canvas_tool(ViewTool::Text);
                        }
                        let icon =
                            egui::Image::new(egui::include_image!("../assets/source-region.svg"))
                                .fit_to_exact_size(Vec2::splat(16.0));
                        if ui
                            .add_enabled(
                                self.opening.is_none(),
                                egui::Button::image(icon)
                                    .selected(matches!(self.tool, ViewTool::Region)),
                            )
                            .accessible_name("กรอบต้นฉบับ · R")
                            .on_hover_text("กรอบต้นฉบับ · R · ลากวาดหรือกด Enter")
                            .clicked()
                        {
                            self.set_canvas_tool(ViewTool::Region);
                            ui.ctx().memory_mut(|memory| {
                                memory.request_focus(egui::Id::unique("page-canvas"))
                            });
                        }
                        if ui.button("พอดีหน้า").clicked() {
                            self.fit_view();
                        }
                        self.translate_selected_button(ui, true);
                        self.translate_page_button(ui);
                        self.translation_batch_menu(ui);
                    });
                    ui.add_space(6.0);
                }
                let _ = ui.interact(
                    Rect::from_min_size(ui.cursor().min, Vec2::splat(1.0)),
                    workspace_ui::workflow_toolbar_id(),
                    egui::Sense::focusable_noninteractive(),
                );
                self.guided_toolbar(ui);
                self.canvas(ui);
            });

        self.detection_dialog(&ctx);
        self.batch_detect_dialogs(&ctx);
        self.ocr_batch_dialogs(&ctx);
        self.clean_batch_dialogs(&ctx);
        self.translation_batch_dialogs(&ctx);
        self.guided_dialogs(&ctx);
        self.ocr_dialog(&ctx);
        self.clean_dialog(&ctx);
        self.model_settings_dialog(&ctx);
        self.google_settings_dialog(&ctx);
        self.recovery_dialog(&ctx);
        if let Some(decision) = self
            .unsaved_prompt
            .show_dialog(&ctx, self.history_revision())
        {
            self.handle_unsaved_decision(&ctx, decision);
        }
        if !self.workspace.pages_docked && self.workspace.pages_preview_open {
            let preview_anchor = Pos2::new(
                files_panel.response.rect.right() + 4.0,
                top_bar.response.rect.bottom() + 4.0,
            );
            let preview_height =
                (ctx.content_rect().height() - top_bar.response.rect.bottom() - 40.0).max(160.0);
            let panel_rect = workspace_ui::show_pages_preview_area(
                &ctx,
                preview_anchor,
                self.workspace.pages_width,
                preview_height,
                |ui| self.pages_panel(ui),
            );
            let over_panel = ctx
                .input(|i| i.pointer.hover_pos())
                .is_some_and(|pos| panel_rect.contains(pos));
            if let Some(delay) = self.workspace.update_pages_preview_hover(
                Instant::now(),
                pages_toggle_hovered,
                over_panel,
                false,
            ) {
                ctx.request_repaint_after(delay);
            }
            if ctx.input(|i| i.pointer.primary_pressed())
                && let Some(pos) = ctx.input(|i| i.pointer.interact_pos())
            {
                self.workspace.dismiss_pages_preview_on_outside_press(
                    pos,
                    pages_toggle_rect,
                    panel_rect,
                );
            }
        }
        self.workspace.show_help_flyout(&ctx, help_anchor);
        if let Some(plan) = self.history_popup.show(&ctx) {
            self.apply_history_jump(plan);
        }
        self.toasts
            .show_overlay(&ctx, top_bar.response.rect.bottom(), self.modal_open());
        if self.screenshot.is_some() && self.loading_thumbnails.is_some() {
            ctx.request_repaint_after(std::time::Duration::from_millis(20));
        } else if self.screenshot.is_some() && self.probe_frames < 3 {
            self.probe_frames += 1;
            ctx.request_repaint();
        } else if let Some(path) = self.screenshot.take() {
            ctx.request_screenshot({
                let ctx = ctx.clone();
                move |data| {
                    let bytes: Vec<_> = data
                        .pixels()
                        .iter()
                        .flat_map(|p| p.to_srgba_unmultiplied())
                        .collect();
                    let result = image::save_buffer(
                        &path,
                        &bytes,
                        data.resolution()[0] as u32,
                        data.resolution()[1] as u32,
                        image::ColorType::Rgba8,
                    );
                    if let Err(error) = result {
                        eprintln!("Screenshot failed: {error}");
                    }
                    ctx.send_viewport_cmd(ViewportCommand::Close);
                }
            });
        }
    }
}

fn frame_rect(frame: &Lettering, page: Rect, scale: f32) -> Rect {
    Rect::from_min_size(
        page.min + egui::vec2(frame.x as f32, frame.y as f32) * scale,
        egui::vec2(frame.width as f32, frame.height as f32) * scale,
    )
}

fn source_rect(region: &SourceRegion, page: Rect, scale: f32) -> Rect {
    pixel_rect(region.bounds(), page, scale)
}

fn pixel_rect(bounds: PixelRect, page: Rect, scale: f32) -> Rect {
    Rect::from_min_size(
        page.min + egui::vec2(bounds.x as f32, bounds.y as f32) * scale,
        egui::vec2(bounds.width as f32, bounds.height as f32) * scale,
    )
}

fn included_candidates(candidates: Vec<detect::Candidate>) -> Vec<DetectionChoice> {
    candidates
        .into_iter()
        .map(|candidate| DetectionChoice {
            candidate,
            included: true,
        })
        .collect()
}

struct DetectionPreview {
    painter: egui::Painter,
    rect: Rect,
    scale: f32,
}

impl DetectionPreview {
    fn new(
        ui: &mut egui::Ui,
        size: Vec2,
        [width, height]: [u32; 2],
        image: egui::TextureId,
        regions: &[SourceRegion],
    ) -> Self {
        let (area, _) = ui.allocate_exact_size(size, egui::Sense::hover());
        let image_size = egui::vec2(width as f32, height as f32);
        let scale = (area.width() / image_size.x).min(area.height() / image_size.y);
        let rect = Rect::from_center_size(area.center(), image_size * scale);
        let painter = ui.painter_at(area);
        painter.rect_filled(rect, 0, Color32::WHITE);
        painter.image(image, rect, UV, Color32::WHITE);
        for region in regions {
            painter.rect_stroke(
                source_rect(region, rect, scale),
                0,
                (1.0, SOURCE_COLOR),
                egui::StrokeKind::Inside,
            );
        }
        Self {
            painter,
            rect,
            scale,
        }
    }

    fn choices(&self, choices: &[DetectionChoice], selected: Option<usize>) {
        for (index, choice) in choices.iter().enumerate() {
            let active = selected == Some(index);
            if !choice.included && !active {
                continue;
            }
            let bounds = pixel_rect(choice.candidate.bounds, self.rect, self.scale);
            let color = if choice.included { BLUE } else { Color32::GRAY };
            self.painter.rect_stroke(
                bounds,
                0,
                (if active { 3.0 } else { 1.5 }, color),
                egui::StrokeKind::Inside,
            );
            self.painter.text(
                bounds.left_top(),
                egui::Align2::LEFT_BOTTOM,
                (index + 1).to_string(),
                egui::FontId::proportional(13.0),
                color,
            );
        }
    }
}

type DetectionOutput = Receiver<Result<Vec<detect::Candidate>, String>>;

fn same_ocr_target(live: &SourceRegion, target: &SourceRegion) -> bool {
    live.id == target.id
        && live.bounds() == target.bounds()
        && live.source == target.source
        && live.detection == target.detection
}

type OcrOutput = Receiver<Result<Option<ocr::Outcome>, String>>;

fn launch_ocr(
    ctx: &egui::Context,
    page: ProjectPage,
    saved: Option<SavedProject>,
    region: SourceRegion,
    reader: ocr::Reader,
) -> (OcrOutput, Arc<AtomicBool>) {
    let cancel = Arc::new(AtomicBool::new(false));
    let worker_cancel = Arc::clone(&cancel);
    let results = background(ctx, move || {
        let artwork = project::original_bytes(&page, saved.as_ref())?;
        let (width, height) = page.dimensions();
        ocr::run(width, height, &region, reader, &artwork, &worker_cancel)
    });
    (results, cancel)
}

fn launch_detection(
    ctx: &egui::Context,
    page: ProjectPage,
    saved: Option<SavedProject>,
    request: detect::Request,
) -> (DetectionOutput, Arc<AtomicBool>) {
    let cancel = Arc::new(AtomicBool::new(false));
    let worker_cancel = Arc::clone(&cancel);
    let results = background(ctx, move || {
        let artwork = project::original_bytes(&page, saved.as_ref())?;
        detect::run(&request, &artwork, &worker_cancel)
    });
    (results, cancel)
}

fn detection_choices(
    ui: &mut egui::Ui,
    choices: &mut [DetectionChoice],
    selected: &mut Option<usize>,
    space: usize,
    height: f32,
) -> bool {
    ui.vertical(|ui| {
        ui.set_width(290.0);
        if choices.is_empty() {
            ui.label("ไม่พบกรอบใหม่");
            return false;
        }
        ui.horizontal(|ui| {
            for (label, included) in [("เลือกทั้งหมด", true), ("ล้างที่เลือก", false)]
            {
                if ui.button(label).clicked() {
                    for choice in choices.iter_mut() {
                        choice.included = included;
                    }
                }
            }
        });
        egui::ScrollArea::vertical()
            .max_height((height - 92.0).max(52.0))
            .show(ui, |ui| {
                for (index, choice) in choices.iter_mut().enumerate() {
                    ui.horizontal(|ui| {
                        ui.checkbox(&mut choice.included, format!("เพิ่มกรอบ {}", index + 1));
                        let PixelRect { width, height, .. } = choice.candidate.bounds;
                        if ui
                            .selectable_label(
                                *selected == Some(index),
                                format!(
                                    "{:.0}% · {width} × {height}",
                                    choice.candidate.detection.confidence * 100.0
                                ),
                            )
                            .accessible_name(format!("ผลตรวจจับ {}", index + 1))
                            .clicked()
                        {
                            *selected = Some(index);
                        }
                    });
                }
            });
        ui.horizontal(|ui| {
            for (label, offset) in [("ขึ้นในลำดับอ่าน", -1), ("ลงในลำดับอ่าน", 1)]
            {
                let next = selected
                    .and_then(|index| index.checked_add_signed(offset))
                    .filter(|&index| index < choices.len());
                if ui
                    .add_enabled(next.is_some(), egui::Button::new(label))
                    .clicked()
                {
                    let next = next.unwrap();
                    choices.swap(selected.unwrap(), next);
                    *selected = Some(next);
                }
            }
        });
        let count = choices.iter().filter(|choice| choice.included).count();
        ui.label(format!(
            "เลือก {count}/{} · เพิ่มได้อีก {space} กรอบ",
            choices.len()
        ));
        ui.add_enabled(
            count > 0 && count <= space,
            egui::Button::new("เพิ่มกรอบที่เลือก"),
        )
        .clicked()
    })
    .inner
}

fn resize_handle(bounds: Rect) -> Rect {
    Rect::from_min_max(
        bounds.min.max(bounds.right_bottom() - Vec2::splat(8.0)),
        bounds.right_bottom(),
    )
}

fn hit_lettering(frames: &[Lettering], page: Rect, scale: f32, at: Pos2) -> Option<Uuid> {
    frames
        .iter()
        .rev()
        .find(|frame| frame_rect(frame, page, scale).contains(at))
        .map(|frame| frame.id)
}

fn translate_frames(
    frames: &mut [Lettering],
    before: &[(usize, Lettering)],
    (width, height): (u32, u32),
    (mut dx, mut dy): (i64, i64),
) {
    // Clamp one shared movement to keep the gaps between boxes at the page edges.
    for (_, frame) in before {
        dx = dx.clamp(
            -i64::from(frame.x),
            i64::from(width - frame.x - frame.width),
        );
        dy = dy.clamp(
            -i64::from(frame.y),
            i64::from(height - frame.y - frame.height),
        );
    }
    for (index, frame) in before {
        frames[*index].x = (i64::from(frame.x) + dx) as u32;
        frames[*index].y = (i64::from(frame.y) + dy) as u32;
    }
}

fn layer_move_shortcut(input: &mut egui::InputState) -> Option<LayerMove> {
    for (modifiers, key, movement) in [
        (
            Modifiers::ALT | Modifiers::SHIFT,
            Key::ArrowUp,
            LayerMove::Front,
        ),
        (
            Modifiers::ALT | Modifiers::SHIFT,
            Key::ArrowDown,
            LayerMove::Back,
        ),
        (Modifiers::ALT, Key::ArrowUp, LayerMove::Forward),
        (Modifiers::ALT, Key::ArrowDown, LayerMove::Backward),
    ] {
        if let Some(index) = input.events.iter().position(|event| {
            matches!(event, egui::Event::Key { key: pressed, modifiers: held, pressed: true, .. }
                if *pressed == key && held.matches_exact(modifiers))
        }) {
            input.events.remove(index);
            return Some(movement);
        }
    }
    None
}

fn page_change_action(change: &PageChange) -> edit_history::EditAction {
    use edit_history::{EditAction, EditKind};
    match change {
        PageChange::Clean(_) => EditAction::new(EditKind::Clean),
        PageChange::Paint(_) => EditAction::new(EditKind::Paint),
        PageChange::Reorder(_) => EditAction::new(EditKind::ArrangeText),
        PageChange::Objects { lettering, regions } => match (lettering, regions) {
            (ObjectChange::Insert(_), ObjectChange::Unchanged) => {
                EditAction::new(EditKind::AddText)
            }
            (ObjectChange::Remove(_), _) => EditAction::new(EditKind::RemoveText),
            (ObjectChange::Replace(_), ObjectChange::Unchanged) => {
                EditAction::new(EditKind::EditText)
            }
            (ObjectChange::Unchanged, ObjectChange::Insert(_)) => {
                EditAction::new(EditKind::AddRegion)
            }
            (ObjectChange::Unchanged, ObjectChange::Remove(_)) => {
                EditAction::new(EditKind::RemoveRegion)
            }
            (ObjectChange::Unchanged, ObjectChange::Replace(_)) => {
                EditAction::new(EditKind::EditRegion)
            }
            _ => EditAction::new(EditKind::GroupedEdit),
        },
    }
}

fn project_change_action(change: &ProjectChange) -> edit_history::EditAction {
    use edit_history::{EditAction, EditKind};
    match change {
        ProjectChange::Owner(_) | ProjectChange::Memory(_) => EditAction::new(EditKind::Story),
        ProjectChange::Text(_) => EditAction::with_count(EditKind::ReplaceText, 1),
        ProjectChange::Typography(_) => EditAction::new(EditKind::ApplyTypography),
        ProjectChange::PageStructure(change) => match change {
            page_ops::PageStructureChange::InsertPages { pages, .. } => {
                EditAction::with_count(EditKind::Insert, pages.len().max(1))
            }
            page_ops::PageStructureChange::MovePage { .. } => EditAction::new(EditKind::MovePage),
            page_ops::PageStructureChange::RemovePage { .. }
            | page_ops::PageStructureChange::RemoveRange { .. } => {
                EditAction::new(EditKind::RemovePage)
            }
        },
    }
}

fn canvas_shortcuts(ctx: &egui::Context) -> bool {
    !ctx.egui_wants_keyboard_input()
        || ctx.memory(|memory| memory.has_focus(egui::Id::unique("page-canvas")))
}

fn import_pages(paths: &[PathBuf], before: Option<Uuid>) -> Opened {
    let mut pages = Vec::new();
    let mut failures = Vec::new();
    for path in paths {
        match ProjectPage::import(path) {
            Ok(page) => pages.push(page),
            Err(error) => {
                let name = path.file_name().unwrap_or_default().to_string_lossy();
                failures.push(format!("{name}: {error}"));
            }
        }
    }
    Opened::Import {
        pages,
        before,
        failures,
    }
}

fn choose_export_path(title: &str, name: &str, label: &str, extension: &str) -> Option<PathBuf> {
    let path = rfd::FileDialog::new()
        .set_title(title)
        .set_file_name(name)
        .add_filter(label, &[extension])
        .save_file()?;
    Some(if path.extension().is_none() {
        path.with_extension(extension)
    } else {
        path
    })
}

fn start_export(
    ctx: &egui::Context,
    work: impl FnOnce(&AtomicBool, &dyn Fn(ExportEvent)) -> document::Result<ExportEnd> + Send + 'static,
) -> ExportJob {
    let (tx, events) = mpsc::channel();
    let ctx = ctx.clone();
    let cancel = Arc::new(AtomicBool::new(false));
    let flag = Arc::clone(&cancel);
    std::thread::spawn(move || {
        let notify = |event| {
            let _ = tx.send(event);
            ctx.request_repaint();
        };
        let result = match work(&flag, &notify) {
            Err(_) if flag.load(Ordering::Relaxed) => Ok(ExportEnd::Cancelled),
            result => result.map_err(|error| error.to_string()),
        };
        notify(ExportEvent::End(result));
    });
    ExportJob { events, cancel }
}

fn background<T: Send + 'static>(
    ctx: &egui::Context,
    operation: impl FnOnce() -> document::Result<T> + Send + 'static,
) -> Receiver<Result<T, String>> {
    let (tx, rx) = mpsc::channel();
    let ctx = ctx.clone();
    std::thread::spawn(move || {
        let _ = tx.send(operation().map_err(|error| error.to_string()));
        ctx.request_repaint();
    });
    rx
}

fn take_result<T>(receiver: &Receiver<Result<T, String>>) -> Option<Result<T, String>> {
    match receiver.try_recv() {
        Ok(value) => Some(value),
        Err(TryRecvError::Empty) => None,
        Err(TryRecvError::Disconnected) => Some(Err("งานเบื้องหลังหยุดทำงาน".into())),
    }
}

fn texture(ctx: &egui::Context, name: &str, pixels: &RgbaImage) -> TextureHandle {
    ctx.load_texture(
        name,
        egui::ColorImage::from_rgba_unmultiplied(
            [pixels.width() as usize, pixels.height() as usize],
            pixels.as_raw(),
        ),
        egui::TextureOptions::LINEAR,
    )
}

fn icon_action<'a>(source: egui::ImageSource<'a>, text: &'a str) -> egui::Button<'a> {
    egui::Button::image_and_text(
        egui::Image::new(source).fit_to_exact_size(Vec2::splat(16.0)),
        text,
    )
}

fn file_button(
    ui: &mut egui::Ui,
    enabled: bool,
    source: egui::ImageSource<'_>,
    label: &str,
) -> bool {
    let image = egui::Image::new(source).fit_to_exact_size(Vec2::splat(16.0));
    ui.add_enabled(enabled, egui::Button::image(image))
        .on_hover_text(label)
        .accessible_name(label)
        .clicked()
}

fn main() -> document::Result<()> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let (open, probe) =
        match args.as_slice() {
            [] => (None, None),
            [flag, rest @ ..] if flag == "--probe" && rest.len() >= 2 => {
                let (output, images) = rest.split_last().unwrap();
                let output = PathBuf::from(output);
                std::fs::create_dir(&output)?;
                (
                    None,
                    Some((images.iter().map(PathBuf::from).collect::<Vec<_>>(), output)),
                )
            }
            [path]
                if Path::new(path)
                    .extension()
                    .is_some_and(|ext| ext.eq_ignore_ascii_case("mzk")) =>
            {
                (Some(PathBuf::from(path)), None)
            }
            _ => return Err(
                "usage: moxzk [PROJECT.mzk | --probe IMAGE [MORE_IMAGES ...] NEW_OUTPUT_DIRECTORY]"
                    .into(),
            ),
        };
    let mut viewport = egui::ViewportBuilder::default()
        .with_inner_size([1440.0, 900.0])
        .with_min_inner_size([1000.0, 560.0]);
    if probe.is_some() {
        viewport = viewport.with_active(false);
    }
    eframe::run_native(
        "Moxzk Rust",
        eframe::NativeOptions {
            viewport,
            renderer: eframe::Renderer::Glow,
            ..Default::default()
        },
        Box::new(move |creation| {
            let mut editor = Editor::new(&creation.egui_ctx);
            if probe.is_none() {
                editor.load_processing_preferences();
                editor.recovery.root = recovery::root();
                if open.is_none() {
                    editor.show_recovery(&creation.egui_ctx, true);
                }
            }
            if let Some((paths, output)) = probe {
                editor
                    .probe(&creation.egui_ctx, &paths, &output)
                    .map_err(|error| std::io::Error::other(error.to_string()))?;
            }
            if let Some(path) = open {
                editor.begin_open(&creation.egui_ctx, path);
            }
            Ok(Box::new(editor))
        }),
    )?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn story_typing_and_history_work_without_pages_and_interleave_with_page_edits()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        editor.inspector_tab = InspectorTab::Story;
        let draw = |editor: &mut Editor, events| {
            ctx.run_ui(
                egui::RawInput {
                    events,
                    ..Default::default()
                },
                |ui| {
                    editor.history_shortcuts(&ctx, false);
                    editor.story_panel(ui);
                },
            )
            .textures_delta
            .clear();
        };
        let key = |key| {
            vec![egui::Event::Key {
                key,
                physical_key: Some(key),
                pressed: true,
                repeat: false,
                modifiers: Modifiers {
                    ctrl: true,
                    command: true,
                    ..Default::default()
                },
            }]
        };
        assert!(!editor.dirty() && !editor.can_save());
        draw(&mut editor, vec![]);
        ctx.memory_mut(|memory| memory.request_focus(egui::Id::unique(STORY_NOTES)));
        draw(&mut editor, vec![egui::Event::Text("โทนอบอุ่น".into())]);
        assert_eq!(editor.story.notes, "โทนอบอุ่น");
        assert!(editor.dirty() && editor.can_save());
        draw(&mut editor, key(Key::Z));
        assert!(!editor.dirty() && !editor.can_save());
        draw(&mut editor, key(Key::Y));
        assert_eq!(editor.story.notes, "โทนอบอุ่น");

        let dir = tempfile::tempdir()?;
        let path = dir.path().join("chapter.png");
        RgbaImage::new(240, 160).save(&path)?;
        let page = ProjectPage::import(&path)?;
        let artwork = project::load_page(&page, None)?;
        let id = page.id;
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        editor.add_text(30, 25);
        let lettering = editor.lettering.clone();
        editor.edit_story(story::Story {
            notes: editor.story.notes.clone(),
            glossary: "Robin → โรบิน".into(),
            ..Default::default()
        });
        editor.undo();
        assert!(editor.story.glossary.is_empty());
        assert_eq!(editor.lettering, lettering);
        editor.undo();
        assert!(editor.lettering.is_empty());
        assert_eq!(editor.story.notes, "โทนอบอุ่น");
        editor.redo();
        assert_eq!(editor.lettering, lettering);
        editor.redo();
        assert_eq!(editor.story.glossary, "Robin → โรบิน");
        Ok(())
    }

    pub(super) fn draw_canvas(
        ctx: &egui::Context,
        editor: &mut Editor,
        modifiers: Modifiers,
        mut events: Vec<egui::Event>,
    ) -> Rect {
        events.insert(0, egui::Event::ModifiersChanged(modifiers));
        let mut canvas = Rect::NOTHING;
        ctx.run_ui(
            egui::RawInput {
                screen_rect: Some(Rect::from_min_size(Pos2::ZERO, Vec2::new(364.0, 304.0))),
                events,
                ..Default::default()
            },
            |ui| {
                canvas = Rect::from_min_size(ui.next_widget_position(), ui.available_size());
                editor.canvas(ui);
            },
        )
        .textures_delta
        .clear();
        let scale = ((canvas.width() - 64.0) / 300.0).min((canvas.height() - 64.0) / 240.0);
        Rect::from_center_size(canvas.center(), Vec2::new(300.0, 240.0) * scale)
    }

    pub(super) fn pointer_button(pos: Pos2, pressed: bool, modifiers: Modifiers) -> egui::Event {
        egui::Event::PointerButton {
            pos,
            button: egui::PointerButton::Primary,
            pressed,
            modifiers,
        }
    }

    #[test]
    fn brush_and_eraser_gestures_keep_draft_history_and_saved_tiles() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("source.png");
        let path = directory.path().join("paint.mzk");
        let source = image::Rgba([30, 50, 70, 255]);
        RgbaImage::from_pixel(300, 240, source).save(&input)?;
        let page = ProjectPage::import(&input)?;
        project::save_new(&path, &[page], ocr::Reader::default(), None)?;
        let reopen = |editor: &mut Editor| -> document::Result<()> {
            let (pages, saved) = project::open(&path)?;
            let id = pages[0].id;
            let artwork = project::load_page(&pages[0], Some(&saved))?;
            editor.clear_document();
            editor.pages = pages;
            editor.project = Some(saved);
            editor.show_page(&ctx, id, artwork);
            Ok(())
        };
        let save = |editor: &mut Editor| -> document::Result<()> {
            editor.project = Some(project::save(
                editor.project.take().unwrap(),
                &editor.pages,
                ocr::Reader::default(),
            )?);
            Ok(())
        };
        reopen(&mut editor)?;
        editor.use_paint_tool(ViewTool::Brush, &ctx);
        let area = draw_canvas(&ctx, &mut editor, Modifiers::NONE, vec![]);
        let scale = area.width() / 300.0;
        let from = area.min + egui::vec2(240.5, 100.5) * scale;
        let to = area.min + egui::vec2(305.5, 100.5) * scale;
        let press = || {
            vec![
                egui::Event::PointerMoved(from),
                pointer_button(from, true, Modifiers::NONE),
            ]
        };
        let lift = || {
            vec![
                egui::Event::PointerMoved(to),
                pointer_button(to, false, Modifiers::NONE),
            ]
        };

        draw_canvas(&ctx, &mut editor, Modifiers::NONE, press());
        assert!(editor.paint.active());
        draw_canvas(
            &ctx,
            &mut editor,
            Modifiers::NONE,
            vec![egui::Event::PointerMoved(to)],
        );
        assert!(editor.paint.active());
        assert!(editor.pages[0].paint_tiles.is_empty() && editor.undo.is_empty());
        draw_canvas(
            &ctx,
            &mut editor,
            Modifiers::NONE,
            vec![egui::Event::PointerGone],
        );
        draw_canvas(&ctx, &mut editor, Modifiers::NONE, lift());
        assert!(editor.pages[0].paint_tiles.is_empty() && editor.undo.is_empty());

        draw_canvas(&ctx, &mut editor, Modifiers::NONE, press());
        draw_canvas(&ctx, &mut editor, Modifiers::NONE, lift());
        assert_eq!(editor.undo.len(), 1);
        assert_eq!(editor.pages[0].paint_tiles.len(), 2);
        assert_eq!(editor.page.as_ref().unwrap().paint.len(), 2);
        editor.undo();
        assert!(editor.pages[0].paint_tiles.is_empty());
        editor.redo();
        save(&mut editor)?;
        reopen(&mut editor)?;

        let artwork = project::load_composited_artwork(&editor.pages[0], editor.artwork_source())?;
        for x in 245..300 {
            assert_eq!(*artwork.pixels.get_pixel(x, 100), image::Rgba([255; 4]));
        }
        assert_eq!(*artwork.pixels.get_pixel(260, 120), source);
        let png = directory.path().join("export.png");
        export::export_png(
            &artwork,
            &[],
            &mut editor.renderer,
            &png,
            &std::sync::atomic::AtomicBool::new(false),
        )?;
        assert_eq!(image::open(png)?.into_rgba8(), artwork.pixels);

        editor.use_paint_tool(ViewTool::Eraser, &ctx);
        draw_canvas(&ctx, &mut editor, Modifiers::NONE, press());
        draw_canvas(&ctx, &mut editor, Modifiers::NONE, lift());
        assert_eq!(editor.undo.len(), 1);
        save(&mut editor)?;
        let erased = project::load_composited_artwork(&editor.pages[0], editor.artwork_source())?;
        assert_eq!(*erased.pixels.get_pixel(256, 100), source);
        assert_eq!(*erased.pixels.get_pixel(299, 100), source);
        editor.undo();
        save(&mut editor)?;
        let (pages, saved) = project::open(&path)?;
        assert_eq!(
            project::load_composited_artwork(&pages[0], Some(&saved))?.pixels,
            artwork.pixels
        );
        editor.redo();
        save(&mut editor)?;
        let (pages, saved) = project::open(&path)?;
        assert_eq!(
            project::load_composited_artwork(&pages[0], Some(&saved))?.pixels,
            erased.pixels
        );
        assert_eq!(
            project::original_bytes(&pages[0], Some(&saved))?,
            std::fs::read(input)?
        );
        Ok(())
    }

    #[test]
    fn overlapping_frames_select_front_and_undo_restores_order() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("fixture.png");
        RgbaImage::new(300, 240).save(&input)?;
        let page = ProjectPage::import(&input)?;
        let artwork = project::load_page(&page, None)?;
        let id = page.id;
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        editor.add_text(12, 12);
        editor.add_text(12, 12);
        let expected = editor.lettering.clone();
        let draw = |editor: &mut Editor, events| draw_canvas(&ctx, editor, Modifiers::NONE, events);
        let page_area = draw(&mut editor, vec![]);
        let scale = page_area.width() / 300.0;
        let pointer_button = |pos, pressed| pointer_button(pos, pressed, Modifiers::NONE);
        let at = page_area.min + Vec2::splat(20.0) * scale;
        editor.select_lettering(None, false);
        draw(
            &mut editor,
            vec![egui::Event::PointerMoved(at), pointer_button(at, true)],
        );
        draw(&mut editor, vec![pointer_button(at, false)]);
        let selection = Some(expected[1].id);
        assert_eq!(editor.single_selection(), selection);
        let to = at + Vec2::new(30.0, 40.0) * scale;
        draw(&mut editor, vec![pointer_button(at, true)]);
        draw(&mut editor, vec![egui::Event::PointerMoved(to)]);
        draw(&mut editor, vec![pointer_button(to, false)]);
        assert_eq!((editor.lettering[1].x, editor.lettering[1].y), (42, 52));
        let handle = resize_handle(frame_rect(&editor.lettering[1], page_area, scale)).center();
        let to = handle + Vec2::new(20.0, 15.0) * scale;
        draw(
            &mut editor,
            vec![
                egui::Event::PointerMoved(handle),
                pointer_button(handle, true),
            ],
        );
        draw(&mut editor, vec![egui::Event::PointerMoved(to)]);
        draw(&mut editor, vec![pointer_button(to, false)]);
        assert_eq!(editor.lettering[1].width, expected[1].width + 20);
        assert_eq!(editor.lettering[1].height, expected[1].height + 15);
        editor.undo();
        editor.undo();
        assert_eq!(editor.lettering, expected);
        editor.remove_lettering();
        assert_eq!(editor.lettering.as_slice(), &expected[..1]);
        assert!(editor.selected.is_empty());
        editor.undo();
        assert_eq!(editor.lettering, expected);
        assert_eq!(editor.single_selection(), selection);
        editor.redo();
        assert_eq!(editor.lettering.as_slice(), &expected[..1]);

        editor.tool = ViewTool::Text;
        let at = page_area.min + Vec2::new(200.0, 170.0) * scale;
        draw(
            &mut editor,
            vec![egui::Event::PointerMoved(at), pointer_button(at, true)],
        );
        draw(&mut editor, vec![pointer_button(at, false)]);
        assert_eq!(editor.lettering.len(), 2);
        assert_ne!(editor.lettering[1].id, expected[1].id);
        assert_eq!(editor.single_selection(), Some(editor.lettering[1].id));
        assert!(editor.focus_editor && matches!(editor.tool, ViewTool::Select));
        Ok(())
    }

    #[test]
    fn canvas_interruptions_discard_geometry_without_creating_history() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let source = directory.path().join("fixture.png");
        RgbaImage::new(300, 240).save(&source)?;
        editor.pages = vec![ProjectPage::import(&source)?, ProjectPage::import(&source)?];
        let first = editor.pages[0].id;
        let second = editor.pages[1].id;
        editor.show_page(&ctx, first, project::load_page(&editor.pages[0], None)?);
        editor.add_text(30, 25);
        editor.add_region([110, 110, 30, 24]);
        editor.use_select_tool();
        editor.select_lettering(Some(editor.lettering[0].id), false);
        let start = editor.lettering[0].clone();
        let region = editor.regions[0].clone();
        let history = editor.undo.len();
        let area = draw_canvas(&ctx, &mut editor, Modifiers::NONE, Vec::new());
        let at = |x, y| area.min + Vec2::new(x, y) * (area.width() / 300.0);
        let drag = |editor: &mut Editor, from, to| {
            draw_canvas(
                &ctx,
                editor,
                Modifiers::NONE,
                vec![
                    egui::Event::PointerMoved(from),
                    pointer_button(from, true, Modifiers::NONE),
                ],
            );
            draw_canvas(
                &ctx,
                editor,
                Modifiers::NONE,
                vec![egui::Event::PointerMoved(to)],
            );
            assert!(editor.drag.is_some());
        };
        let release = |editor: &mut Editor, point| {
            draw_canvas(
                &ctx,
                editor,
                Modifiers::NONE,
                vec![pointer_button(point, false, Modifiers::NONE)],
            );
        };

        drag(&mut editor, at(42.0, 34.0), at(60.0, 54.0));
        assert_ne!(editor.lettering[0].x, start.x);
        draw_canvas(
            &ctx,
            &mut editor,
            Modifiers::NONE,
            vec![egui::Event::PointerGone],
        );
        release(&mut editor, at(60.0, 54.0));
        assert_eq!(editor.lettering[0], start);
        assert_eq!(editor.undo.len(), history);

        drag(&mut editor, at(42.0, 34.0), at(60.0, 54.0));
        assert!(editor.cancel_canvas_gesture());
        assert_eq!(editor.single_selection(), Some(start.id));
        release(&mut editor, at(60.0, 54.0));
        assert_eq!(editor.lettering[0], start);

        drag(&mut editor, at(42.0, 34.0), at(60.0, 54.0));
        editor.undo();
        release(&mut editor, at(60.0, 54.0));
        assert_eq!(editor.lettering[0], start);
        assert_eq!(editor.undo.len(), history);

        editor.select_region(region.id, false);
        let scale = area.width() / 300.0;
        let handle = resize_handle(source_rect(&region, area, scale)).center();
        drag(&mut editor, handle, handle + Vec2::new(16.0, 19.0) * scale);
        assert_ne!(editor.regions[0].width, region.width);
        editor.set_canvas_tool(ViewTool::Pan);
        release(&mut editor, handle + Vec2::new(16.0, 19.0) * scale);
        assert_eq!(editor.regions[0], region);

        editor.use_select_tool();
        editor.select_lettering(Some(start.id), false);
        drag(&mut editor, at(42.0, 34.0), at(60.0, 54.0));
        editor.show_page(&ctx, second, project::load_page(&editor.pages[1], None)?);
        assert_eq!(editor.pages[0].lettering[0], start);
        editor.show_page(&ctx, first, project::load_page(&editor.pages[0], None)?);
        assert_eq!(editor.undo.len(), history);
        assert_eq!(editor.regions[0], region);
        Ok(())
    }

    #[test]
    fn group_selection_moves_together_and_restores_nonadjacent_boxes_in_one_undo()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("fixture.png");
        RgbaImage::new(300, 240).save(&input)?;
        for _ in 0..2 {
            editor.pages.push(ProjectPage::import(&input)?);
        }
        let first = editor.pages[0].id;
        let second = editor.pages[1].id;
        editor.show_page(&ctx, first, project::load_page(&editor.pages[0], None)?);
        for (x, y) in [(12, 12), (100, 90), (205, 180)] {
            editor.add_text(x, y);
        }
        let original = editor.lettering.clone();
        let page_area = draw_canvas(&ctx, &mut editor, Modifiers::NONE, vec![]);
        let at = |x, y| page_area.min + Vec2::new(x, y) * (page_area.width() / 300.0);
        let gesture = |editor: &mut Editor, from, to, mods| {
            draw_canvas(
                &ctx,
                editor,
                mods,
                vec![
                    egui::Event::PointerMoved(from),
                    pointer_button(from, true, mods),
                ],
            );
            if to != from {
                draw_canvas(&ctx, editor, mods, vec![egui::Event::PointerMoved(to)]);
            }
            draw_canvas(&ctx, editor, mods, vec![pointer_button(to, false, mods)]);
        };
        let (a, c) = (at(20.0, 20.0), at(215.0, 190.0));
        let group = HashSet::from([original[0].id, original[2].id]);
        gesture(&mut editor, a, a, Modifiers::NONE);
        gesture(&mut editor, c, c, Modifiers::CTRL);
        assert_eq!(editor.selected, group);
        gesture(&mut editor, c, c, Modifiers::CTRL);
        assert_eq!(editor.single_selection(), Some(original[0].id));
        gesture(
            &mut editor,
            at(295.0, 230.0),
            at(195.0, 170.0),
            Modifiers::CTRL,
        );
        assert_eq!(editor.selected, group);

        gesture(&mut editor, a, at(90.0, 110.0), Modifiers::NONE);
        let moved = editor.lettering.clone();
        for index in [0, 2] {
            assert_eq!(moved[index].x, original[index].x + 20);
            assert_eq!(moved[index].y, original[index].y + 26);
        }
        assert_eq!(moved[1], original[1]);
        editor.nudge_lettering((10, 10));
        assert_eq!(editor.lettering, moved);
        editor.nudge_lettering((-10, -10));
        for index in [0, 2] {
            assert_eq!(editor.lettering[index].x, moved[index].x - 10);
            assert_eq!(editor.lettering[index].y, moved[index].y - 10);
        }
        assert_eq!(editor.lettering[1], moved[1]);
        editor.undo();
        assert_eq!(editor.lettering, moved);
        editor.undo();
        assert_eq!(editor.lettering, original);
        editor.redo();
        assert_eq!(editor.lettering, moved);

        editor.show_page(&ctx, second, project::load_page(&editor.pages[1], None)?);
        assert!(editor.selected.is_empty());
        editor.show_page(&ctx, first, project::load_page(&editor.pages[0], None)?);
        assert_eq!(editor.selected, group);
        editor.remove_lettering();
        assert_eq!(editor.lettering, [moved[1].clone()]);
        assert!(editor.selected.is_empty());
        editor.undo();
        assert_eq!(editor.lettering, moved);
        assert_eq!(editor.selected, group);
        editor.redo();
        assert_eq!(editor.lettering, [moved[1].clone()]);
        editor.undo();

        editor.remember_edits();
        let saved = directory.path().join("group.mzk");
        project::save_new(&saved, &editor.pages, ocr::Reader::default(), None)?;
        assert_eq!(project::open(&saved)?.0[0].lettering, moved);

        // Start from exposed canvas outside the floating toolbar to marquee-select all 3 boxes.
        gesture(&mut editor, at(304.0, 2.0), at(5.0, 238.0), Modifiers::NONE);
        assert_eq!(editor.selected.len(), 3);
        Ok(())
    }

    #[test]
    fn layer_commands_keep_group_order_and_the_top_glyph_in_canvas_and_exports()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("layers.png");
        RgbaImage::from_pixel(400, 400, image::Rgba([255; 4])).save(&input)?;
        let page = ProjectPage::import(&input)?;
        let id = page.id;
        let artwork = project::load_page(&page, None)?;
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        for red in [15, 55, 95, 135, 175] {
            editor.add_text(30, 30);
            let frame = editor.lettering.last_mut().unwrap();
            frame.text = "น้ำ".into();
            frame.size = 32;
            frame.fill_color = [red, 25, 40, 255];
        }
        let original = editor.lettering.clone();
        let selected = HashSet::from([original[1].id, original[3].id]);
        editor.select_layer(original[1].id, Modifiers::NONE);
        editor.select_layer(original[3].id, Modifiers::SHIFT);
        assert_eq!(
            editor.selected,
            HashSet::from([original[1].id, original[2].id, original[3].id])
        );
        editor.select_layer(original[2].id, Modifiers::CTRL);
        assert_eq!(editor.selected, selected);
        let assert_order = |editor: &Editor, positions: [usize; 5]| {
            assert!(
                editor
                    .lettering
                    .iter()
                    .eq(positions.iter().map(|&index| &original[index]))
            );
        };

        for (movement, positions) in [
            (LayerMove::Forward, [0, 2, 1, 4, 3]),
            (LayerMove::Backward, [1, 0, 3, 2, 4]),
            (LayerMove::Back, [1, 3, 0, 2, 4]),
            (LayerMove::Front, [0, 2, 4, 1, 3]),
        ] {
            editor.arrange_lettering(movement);
            assert_order(&editor, positions);
            assert_eq!(editor.selected, selected);
            editor.select_layer(original[0].id, Modifiers::NONE);
            editor.undo();
            assert_order(&editor, [0, 1, 2, 3, 4]);
            assert_eq!(editor.selected, selected);
            editor.redo();
            assert_order(&editor, positions);
            editor.undo();
        }
        editor.select_all_lettering();
        assert_eq!(editor.layer_directions(), (false, false));
        let history = editor.undo.len();
        editor.arrange_lettering(LayerMove::Front);
        assert_eq!(editor.undo.len(), history);
        editor.set_lettering_selection(selected);
        editor.arrange_lettering(LayerMove::Front);
        assert_eq!(editor.layer_directions(), (false, true));
        let top = &original[3];
        let page_rect = Rect::from_min_size(Pos2::ZERO, Vec2::splat(400.0));
        assert_eq!(
            hit_lettering(&editor.lettering, page_rect, 1.0, Pos2::new(35.0, 35.0)),
            Some(top.id)
        );

        let mut output = ctx.run_ui(egui::RawInput::default(), |ui| editor.canvas(ui));
        output.textures_delta.clear();
        let original_texture = editor.page.as_ref().unwrap().canvas.id();
        let painted: Vec<_> = output
            .shapes
            .iter()
            .filter_map(|item| match &item.shape {
                egui::Shape::Mesh(mesh) if mesh.texture_id != original_texture => {
                    Some(mesh.texture_id)
                }
                _ => None,
            })
            .collect();
        let expected: Vec<_> = [0, 2, 4, 1, 3]
            .iter()
            .map(|&index| editor.rendered[&original[index].id].texture.id())
            .collect();
        assert_eq!(painted, expected);

        editor.remember_edits();
        let path = directory.path().join("layers.mzk");
        project::save_new(&path, &editor.pages, ocr::Reader::default(), None)?;
        let (pages, saved) = project::open(&path)?;
        assert_eq!(pages[0].lettering, editor.lettering);
        let png = directory.path().join("page.png");
        let zip = directory.path().join("pages.zip");
        let cancel = AtomicBool::new(false);
        let art = project::load_artwork(&pages[0], Some(&saved))?;
        export::export_png(
            &art,
            &pages[0].lettering,
            &mut editor.renderer,
            &png,
            &cancel,
        )?;
        let pixels = image::open(&png)?.into_rgba8();
        assert!(pixels.pixels().any(|pixel| pixel.0 == top.fill_color));
        assert!(
            !pixels
                .pixels()
                .any(|pixel| pixel.0 == original[4].fill_color)
        );
        export::export_zip(
            &pages,
            Some(&saved),
            &mut editor.renderer,
            &zip,
            &cancel,
            |_, _| {},
        )?;
        let mut archive = zip::ZipArchive::new(std::fs::File::open(zip)?)?;
        let mut stored = Vec::new();
        std::io::Read::read_to_end(&mut archive.by_index(0)?, &mut stored)?;
        assert_eq!(std::fs::read(png)?, stored);
        Ok(())
    }

    #[test]
    fn layer_shortcuts_use_exact_alt_and_shift_combinations() {
        let ctx = egui::Context::default();
        for (modifiers, key, expected) in [
            (Modifiers::ALT, Key::ArrowUp, Some(LayerMove::Forward)),
            (Modifiers::ALT, Key::ArrowDown, Some(LayerMove::Backward)),
            (
                Modifiers::ALT | Modifiers::SHIFT,
                Key::ArrowUp,
                Some(LayerMove::Front),
            ),
            (
                Modifiers::ALT | Modifiers::SHIFT,
                Key::ArrowDown,
                Some(LayerMove::Back),
            ),
            (Modifiers::NONE, Key::ArrowUp, None),
            (Modifiers::ALT | Modifiers::CTRL, Key::ArrowDown, None),
        ] {
            let events = vec![egui::Event::Key {
                key,
                physical_key: Some(key),
                pressed: true,
                repeat: false,
                modifiers,
            }];
            ctx.run_ui(
                egui::RawInput {
                    events,
                    ..Default::default()
                },
                |ui| {
                    assert_eq!(ui.ctx().input_mut(layer_move_shortcut), expected);
                },
            )
            .textures_delta
            .clear();
        }
    }

    #[test]
    fn ocr_review_updates_owned_source_only_and_rejects_an_obsolete_draft() -> document::Result<()>
    {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("page.png");
        RgbaImage::new(300, 220).save(&path)?;
        let page = ProjectPage::import(&path)?;
        let id = page.id;
        let artwork = project::load_page(&page, None)?;
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        editor.add_region([12, 15, 100, 80]);
        editor.regions[0].source = "ต้นฉบับเดิม".into();
        editor.add_linked_lettering();
        editor.lettering[0].text = "คำแปลเดิม".into();
        let translation = editor.lettering.clone();
        let lease = editor.page_leases.capture(id);
        let make = |region: &SourceRegion, text: &str| OcrReading {
            page: id,
            lease,
            region: region.clone(),
            invalidated: false,
            stage: OcrStage::Review {
                text: text.into(),
                language: "Latin".into(),
                preview: texture(&ctx, "crop-test", &RgbaImage::new(8, 8)),
                focus: false,
            },
        };
        editor.ocr = Some(make(&editor.regions[0], "stale OCR"));
        editor.regions[0].source = "ต้นฉบับใหม่กว่า".into();
        editor.invalidate_stale_ocr();
        editor.regions[0].source = "ต้นฉบับเดิม".into();
        let stale = editor.ocr.take().unwrap();
        assert!(stale.invalidated);
        editor.apply_ocr(stale);
        assert_eq!(editor.regions[0].source, "ต้นฉบับเดิม");

        editor.apply_ocr(make(&editor.regions[0], "  น้ำ เก้าอี้  "));
        assert_eq!(editor.regions[0].source, "น้ำ เก้าอี้");
        assert_eq!(editor.lettering, translation);
        editor.undo();
        assert_eq!(editor.regions[0].source, "ต้นฉบับเดิม");
        editor.redo();
        assert_eq!(editor.regions[0].source, "น้ำ เก้าอี้");
        Ok(())
    }

    #[test]
    #[ignore = "requires MOXZK_RUST_DETECT_WORKER, MOXZK_TEST_OCR_IMAGE, and installed Local Auto OCR models"]
    fn installed_worker_returns_original_crop_and_accepts_the_edited_draft_headlessly()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let path =
            PathBuf::from(std::env::var_os("MOXZK_TEST_OCR_IMAGE").ok_or("missing OCR fixture")?);
        let page = ProjectPage::import(&path)?;
        let id = page.id;
        let artwork = project::load_page(&page, None)?;
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        editor.add_region([20, 40, 550, 100]);
        editor.regions[0].source = "ต้นฉบับก่อน OCR".into();
        editor.add_linked_lettering();
        editor.lettering[0].text = "คำแปลเดิม".into();
        let translation = editor.lettering.clone();
        editor.read_source(&ctx, 0);
        let deadline = std::time::Instant::now() + Duration::from_secs(30);
        loop {
            editor.poll_ocr(&ctx);
            match editor.ocr.as_ref().map(|reading| &reading.stage) {
                Some(OcrStage::Review { .. }) => break,
                None => panic!("{}", editor.status),
                _ if std::time::Instant::now() < deadline => {
                    std::thread::sleep(Duration::from_millis(25))
                }
                _ => panic!("OCR worker timed out in the headless integration test"),
            }
        }
        ctx.run_ui(egui::RawInput::default(), |ui| editor.ocr_dialog(ui.ctx()))
            .textures_delta
            .clear();
        let mut reading = editor.ocr.take().unwrap();
        let OcrStage::Review { text, preview, .. } = &mut reading.stage else {
            unreachable!()
        };
        assert_eq!(text, "ARE YOU AWAKE?");
        assert_eq!(preview.resolution(), [320, 58]);
        assert_eq!(editor.regions[0].source, "ต้นฉบับก่อน OCR");
        *text = "ARE YOU AWAKE?!".into();
        editor.apply_ocr(reading);
        assert_eq!(editor.lettering, translation);
        editor.remember_edits();
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("ocr-result.mzk");
        project::save_new(&path, &editor.pages, ocr::Reader::default(), None)?;
        let (reopened, _) = project::open(&path)?;
        assert_eq!(reopened[0].regions[0].source, "ARE YOU AWAKE?!");
        assert_eq!(reopened[0].lettering, translation);
        Ok(())
    }

    #[test]
    fn detection_applies_only_reviewed_current_boxes_as_one_edit() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("detect.png");
        RgbaImage::new(300, 240).save(&input)?;
        let page = ProjectPage::import(&input)?;
        let id = page.id;
        let artwork = project::load_page(&page, None)?;
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        editor.add_region([10, 20, 30, 40]);
        let existing = editor.regions[0].clone();
        let detection = document::DetectionInfo {
            kind: document::RegionKind::FreeText,
            confidence: 0.81,
            balloon: None,
            text_shape: None,
        };
        let review = || DetectionStage::Review {
            choices: [(70, true), (130, false), (190, true)]
                .into_iter()
                .map(|(x, included)| DetectionChoice {
                    candidate: detect::Candidate {
                        bounds: PixelRect {
                            x,
                            y: 90,
                            width: 40,
                            height: 30,
                        },
                        detection,
                    },
                    included,
                })
                .collect(),
            selected: None,
        };

        editor.begin_detection();
        editor.regions[0].x = 12;
        editor.invalidate_stale_detection();
        editor.regions[0] = existing.clone();
        let mut stale = editor.detection.take().unwrap();
        assert!(stale.invalidated);
        stale.stage = review();
        editor.apply_detection(stale);
        assert_eq!(editor.regions.as_slice(), std::slice::from_ref(&existing));

        editor.begin_detection();
        let mut target = editor.detection.take().unwrap();
        target.stage = review();
        let DetectionStage::Review { choices, .. } = &mut target.stage else {
            unreachable!()
        };
        choices.swap(0, 2);
        editor.apply_detection(target);
        assert_eq!(
            editor
                .regions
                .iter()
                .map(|region| region.x)
                .collect::<Vec<_>>(),
            [10, 190, 70]
        );
        assert_eq!(editor.regions[1].detection, Some(detection));
        assert_eq!(editor.regions[2].detection, Some(detection));
        let accepted = editor.regions.clone();
        editor.undo();
        assert_eq!(editor.regions, [existing]);
        editor.redo();
        assert_eq!(editor.regions, accepted);
        editor.remember_edits();
        let path = directory.path().join("detect.mzk");
        project::save_new(&path, &editor.pages, ocr::Reader::default(), None)?;
        assert_eq!(project::open(&path)?.0[0].regions, accepted);
        Ok(())
    }

    #[test]
    fn source_geometry_and_ownership_survive_link_undo_export_and_reopen() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("fixture.png");
        RgbaImage::from_pixel(300, 240, image::Rgba([245, 240, 235, 255])).save(&input)?;
        let page = ProjectPage::import(&input)?;
        let artwork = project::load_page(&page, None)?;
        let id = page.id;
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        editor.tool = ViewTool::Region;
        let area = draw_canvas(&ctx, &mut editor, Modifiers::NONE, vec![]);
        let scale = area.width() / 300.0;
        let at = |x, y| area.min + Vec2::new(x, y) * scale;
        let drag = |editor: &mut Editor, from, to| {
            let mods = Modifiers::NONE;
            draw_canvas(
                &ctx,
                editor,
                mods,
                vec![
                    egui::Event::PointerMoved(from),
                    pointer_button(from, true, mods),
                ],
            );
            draw_canvas(&ctx, editor, mods, vec![egui::Event::PointerMoved(to)]);
            draw_canvas(&ctx, editor, mods, vec![pointer_button(to, false, mods)]);
        };
        drag(&mut editor, at(140.0, 120.0), at(30.0, 35.0));
        let initial = editor.regions[0].clone();
        assert_eq!(
            (initial.x, initial.y, initial.width, initial.height),
            (30, 35, 110, 85)
        );
        assert_eq!(editor.selected_region, Some(initial.id));
        drag(&mut editor, at(60.0, 60.0), at(70.0, 75.0));
        let handle = resize_handle(source_rect(&editor.regions[0], area, scale)).center();
        drag(&mut editor, handle, handle + Vec2::new(20.0, 10.0) * scale);
        let region = &editor.regions[0];
        assert_eq!(
            (region.x, region.y, region.width, region.height),
            (40, 50, 130, 95)
        );
        editor.undo();
        assert_eq!(editor.regions[0].width, 110);
        editor.redo();

        editor.focus_source = true;
        let source = "ต้นฉบับ น้ำ เก้าอี้";
        ctx.run_ui(egui::RawInput::default(), |ui| editor.inspector(ui))
            .textures_delta
            .clear();
        ctx.run_ui(
            egui::RawInput {
                events: vec![egui::Event::Text(source.into())],
                ..Default::default()
            },
            |ui| editor.inspector(ui),
        )
        .textures_delta
        .clear();
        assert_eq!(editor.regions[0].source, source);
        editor.add_linked_lettering();
        assert_eq!(editor.regions[0].lettering_id, editor.single_selection());
        assert!(editor.lettering[0].source.is_empty());
        editor.undo();
        assert!(editor.lettering.is_empty());
        assert_eq!(editor.regions[0].source, source);
        assert!(editor.regions[0].lettering_id.is_none());
        editor.redo();
        editor.lettering[0].text = "คำแปล".into();
        let linked = editor.regions[0].clone();
        editor.nudge_lettering((17, 10));
        assert_eq!(editor.regions[0], linked);
        assert_eq!((editor.lettering[0].x, editor.lettering[0].y), (57, 60));
        let translated = editor.lettering[0].clone();

        editor.delete_selection();
        assert!(editor.lettering.is_empty());
        assert_eq!(editor.regions[0].source, source);
        assert!(editor.regions[0].lettering_id.is_none());
        editor.undo();
        assert_eq!(editor.regions[0], linked);
        assert_eq!(editor.lettering[0], translated);

        editor.remember_edits();
        let project_path = directory.path().join("sources.mzk");
        let saved = project::save_new(&project_path, &editor.pages, ocr::Reader::default(), None)?;
        assert!(saved.matches(&editor.pages, editor.reader, editor.current_edits()));
        let (pages, _) = project::open(&project_path)?;
        assert_eq!(pages[0].regions.as_slice(), std::slice::from_ref(&linked));
        assert_eq!(
            pages[0].lettering.as_slice(),
            std::slice::from_ref(&translated)
        );
        let art = Arc::clone(&editor.page.as_ref().unwrap().artwork);
        let linked_png = directory.path().join("linked.png");
        let cancel = AtomicBool::new(false);
        export::export_png(
            &art,
            &editor.lettering,
            &mut editor.renderer,
            &linked_png,
            &cancel,
        )?;
        editor.select_region(initial.id, false);
        editor.delete_selection();
        assert!(editor.regions.is_empty());
        let mut detached = translated.clone();
        detached.source = source.into();
        assert_eq!(editor.lettering, [detached.clone()]);
        assert!(!saved.matches(&editor.pages, editor.reader, editor.current_edits()));
        editor.undo();
        assert_eq!(editor.regions, [linked]);
        assert_eq!(editor.lettering, [translated]);
        editor.redo();
        assert!(editor.regions.is_empty());
        assert_eq!(editor.lettering, [detached]);
        editor.remember_edits();
        project::save(saved, &editor.pages, ocr::Reader::default())?;
        let (pages, _) = project::open(&project_path)?;
        assert!(pages[0].regions.is_empty());
        assert_eq!(pages[0].lettering[0].source, source);
        let detached_png = directory.path().join("detached.png");
        export::export_png(
            &art,
            &pages[0].lettering,
            &mut editor.renderer,
            &detached_png,
            &cancel,
        )?;
        assert_eq!(std::fs::read(linked_png)?, std::fs::read(detached_png)?);
        Ok(())
    }

    #[test]
    fn inspector_focus_selects_thai_text_and_editing_invalidates_redo() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("fixture.png");
        RgbaImage::new(300, 240).save(&input)?;
        let page = ProjectPage::import(&input)?;
        let artwork = project::load_page(&page, None)?;
        let id = page.id;
        editor.pages.push(page);
        editor.show_page(&ctx, id, artwork);
        editor.add_text(12, 12);
        let original = "สักสองหรือสามเดือนก่อนมั้ง?";
        editor.lettering[0].text = original.into();
        let mut abandoned = editor.lettering[0].clone();
        abandoned.text = "ข้อความที่จะทำซ้ำ".into();
        let selection = editor.selection();
        editor.redo.push(HistoryEdit {
            order: 0,
            memory: None,
            change: PageChange::lettering(ObjectChange::Replace(vec![(0, abandoned)])),
            restore: selection.clone(),
            replay: selection,
        });

        ctx.run_ui(egui::RawInput::default(), |ui| editor.inspector(ui))
            .textures_delta
            .clear();
        assert!(!canvas_shortcuts(&ctx));

        let replacement = "น้ำ เก้าอี้ 123";
        let input = egui::RawInput {
            events: vec![egui::Event::Text(replacement.into())],
            ..Default::default()
        };
        ctx.run_ui(input, |ui| editor.inspector(ui))
            .textures_delta
            .clear();
        assert_eq!(editor.lettering[0].text, replacement);
        editor.redo();
        assert_eq!(editor.lettering[0].text, replacement);
        editor.undo();
        assert_eq!(editor.lettering[0].text, original);

        ctx.memory_mut(|memory| memory.request_focus(egui::Id::unique("page-canvas")));
        assert!(canvas_shortcuts(&ctx));
        Ok(())
    }

    #[test]
    fn page_structure_undo_preserves_selection_and_keeps_removed_page_leases_stale()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let img = dir.path().join("page.png");
        RgbaImage::from_pixel(120, 120, image::Rgba([255, 255, 255, 255])).save(&img)?;
        for _ in 0..3 {
            editor.pages.push(ProjectPage::import(&img)?);
        }
        let (p0, p1, p2) = (editor.pages[0].id, editor.pages[1].id, editor.pages[2].id);
        editor.show_page(&ctx, p1, project::load_page(&editor.pages[1], None)?);

        // Move page 1 down to index 2, then Undo -> order and active selection restore to p1.
        editor.move_page(1);
        assert_eq!(
            editor.pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![p0, p2, p1]
        );
        editor.undo();
        assert_eq!(
            editor.pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![p0, p1, p2]
        );
        assert_eq!(editor.wanted_page, Some(p1));

        // Capture a single-page Detection job on p1, remove p1, then Undo removal.
        editor.show_page(&ctx, p1, project::load_page(&editor.pages[1], None)?);
        let stale_token = editor.page_leases.capture(p1);
        editor.begin_detection();
        let saved_detection = editor.detection.take().expect("detection created");
        assert!(editor.is_current_detection(&saved_detection));

        editor.remove_page(&ctx);
        assert_eq!(
            editor.pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![p0, p2]
        );
        assert!(!editor.page_leases.is_valid(&stale_token, false));

        // Undo restores p1 and selects it, but the pre-removal token & Detection stay stale (W06 ◆).
        editor.undo();
        assert_eq!(
            editor.pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![p0, p1, p2]
        );
        assert_eq!(editor.wanted_page, Some(p1));
        editor.show_page(&ctx, p1, project::load_page(&editor.pages[1], None)?);
        assert!(!editor.page_leases.is_valid(&stale_token, true));
        assert!(!editor.is_current_detection(&saved_detection));
        Ok(())
    }
}
