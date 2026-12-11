use crate::{
    Editor, Lettering, ObjectChange, ObjectSelection, ProjectPage, background, batch,
    google::Google,
    google_preferences::{self, Preferences},
    icons::{self, Icon},
    ocr::Reader,
    take_result,
    workflow::{self, Job, Policy, Recipe, ResultState as Outcome, Step, Traversal},
    workflow_cache::{
        self, Cache, DraftEntry, DraftPayload, FitDraft, JobSnapshot, JobState, RunSnapshot,
    },
};
use eframe::egui;
use std::{
    collections::{HashMap, HashSet, VecDeque},
    path::PathBuf,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
};
use uuid::Uuid;

const SHELL: egui::Color32 = egui::Color32::from_rgb(35, 36, 41); // #232429
const BACKDROP: egui::Color32 = egui::Color32::from_rgb(30, 31, 36); // #1E1F24
const CARD_BG: egui::Color32 = egui::Color32::from_rgb(42, 43, 49); // #2A2B31
const CARD_HOVER: egui::Color32 = egui::Color32::from_rgb(49, 51, 59);
const INPUT_BG: egui::Color32 = egui::Color32::from_rgb(67, 68, 74); // #43444A
const INPUT_BORDER: egui::Color32 = egui::Color32::from_rgb(85, 87, 96);
const BORDER: egui::Color32 = egui::Color32::from_rgb(56, 58, 66); // #383A42
const PRIMARY_BLUE: egui::Color32 = egui::Color32::from_rgb(78, 161, 255); // #4EA1FF
const BLUE_TINT: egui::Color32 = egui::Color32::from_rgb(33, 49, 71);
const EMERALD: egui::Color32 = egui::Color32::from_rgb(52, 211, 153); // #34D399
const EMERALD_TINT: egui::Color32 = egui::Color32::from_rgb(28, 56, 49);
const AMBER: egui::Color32 = egui::Color32::from_rgb(245, 158, 11); // #F59E0B
const AMBER_TEXT: egui::Color32 = egui::Color32::from_rgb(251, 191, 36);
const AMBER_TINT: egui::Color32 = egui::Color32::from_rgb(61, 47, 26);
const MUTED_SKIP: egui::Color32 = egui::Color32::from_rgb(123, 128, 142); // #7B808E
const SKIP_TINT: egui::Color32 = egui::Color32::from_rgb(50, 52, 60);
const TEXT_PRIMARY: egui::Color32 = egui::Color32::from_rgb(240, 242, 246);
const TEXT_MUTED: egui::Color32 = egui::Color32::from_rgb(154, 160, 174);

#[derive(Clone, Copy, Default, PartialEq, Eq)]
enum Scope {
    #[default]
    All,
    Current,
    Selected,
}

impl Scope {
    fn label(self) -> &'static str {
        match self {
            Self::All => "ทั้งเรื่อง",
            Self::Current => "หน้านี้",
            Self::Selected => "หน้าที่เลือก",
        }
    }
}

pub(super) struct Guided {
    scope: Scope,
    selected: HashSet<Uuid>,
    picking: Option<HashSet<Uuid>>,
    setup: Option<Setup>,
    transient: Option<Recipe>,
    fit: Option<batch::Active<FitResult>>,
    fit_review: bool,
    fit_draft: Option<FitResult>,
    fit_outcome: Option<Outcome>,
    run: Option<Run>,
    run_report: bool,
    issues_open: bool,
    issues: Vec<Issue>,
    issue_index: usize,
    pending_issue: Option<Issue>,
    pub(super) issue_bounds: Option<(Uuid, crate::document::PixelRect)>,
    pub(super) cache_root: Option<PathBuf>,
}

impl Default for Guided {
    fn default() -> Self {
        Self {
            scope: Scope::default(),
            selected: HashSet::new(),
            picking: None,
            setup: None,
            transient: None,
            fit: None,
            fit_review: false,
            fit_draft: None,
            fit_outcome: None,
            run: None,
            run_report: false,
            issues_open: false,
            issues: Vec::new(),
            issue_index: 0,
            pending_issue: None,
            issue_bounds: None,
            cache_root: workflow_cache::root(),
        }
    }
}

impl Guided {
    pub(super) fn reset_for_document(&mut self) {
        let cache_root = self.cache_root.clone();
        *self = Self {
            cache_root,
            ..Self::default()
        };
    }
}

#[derive(Clone, Copy)]
enum IssueTarget {
    Page,
    Source(Uuid),
    Fit(Uuid),
    Text(Uuid),
}

#[derive(Clone)]
struct Issue {
    page: Uuid,
    target: IssueTarget,
    label: String,
    stamp: [u8; 32],
}

fn issue_stamp(page: Uuid, kind: &str, value: &impl serde::Serialize) -> [u8; 32] {
    use sha2::{Digest, Sha256};
    Sha256::digest(serde_json::to_vec(&(page, kind, value)).expect("serializable issue")).into()
}

type Connection = (Preferences, Google);

struct Run {
    recipe: Recipe,
    pages: Vec<(Uuid, String)>,
    artwork: HashMap<Uuid, [u8; 32]>,
    jobs: Vec<Job>,
    active: Option<usize>,
    paused: bool,
    complete: bool,
    ended: bool,
    story: Arc<crate::story::Story>,
    predecessors: HashMap<Uuid, [u8; 32]>,
    read_prefs: Option<Preferences>,
    translation_prefs: Option<Preferences>,
    read: Option<Connection>,
    translation: Option<Connection>,
    updated: HashSet<Uuid>,
    translation_before: Vec<(Uuid, String)>,
    deferred: VecDeque<DeferredReview>,
    deferred_bytes: usize,
    reviewed: HashSet<[u8; 32]>,
}

enum ReviewDraft {
    Detect(crate::detect_batch::BatchDetect),
    Read(crate::ocr_batch::OcrBatch),
    Clean(crate::clean_batch::CleanBatch),
    Fit(FitResult),
}

struct DeferredReview {
    index: usize,
    draft: ReviewDraft,
    bytes: usize,
}

const REVIEW_BUFFER_BYTES: usize = 64 * 1024 * 1024;

type FitResult = Vec<(Uuid, Vec<(Lettering, u32)>)>;

#[derive(Clone, Copy, Default, PartialEq, Eq)]
enum Panel {
    #[default]
    Steps,
    Pages,
    Advanced,
}

struct Setup {
    recipe: Recipe,
    panel: Panel,
    scope: Scope,
    selected: HashSet<Uuid>,
    remember: bool,
    machine_default: bool,
}

fn scoped_pages(
    scope: Scope,
    selected: &HashSet<Uuid>,
    pages: &[ProjectPage],
    current: Option<Uuid>,
) -> Vec<Uuid> {
    pages
        .iter()
        .map(|page| page.id)
        .filter(|id| match scope {
            Scope::All => true,
            Scope::Current => current == Some(*id),
            Scope::Selected => selected.contains(id),
        })
        .collect()
}

impl Editor {
    pub(super) fn workflow_ready_pages(&self) -> Option<HashSet<Uuid>> {
        let run = self.guided.run.as_ref()?;
        if run.recipe.translate == Policy::Skip {
            return None;
        }
        let mut candidates: HashSet<_> = run.artwork.keys().copied().collect();
        for job in &run.jobs {
            if !matches!(
                job.state,
                Outcome::Applied | Outcome::NoInput | Outcome::Skipped
            ) {
                candidates.remove(&job.page);
            }
        }
        candidates.retain(|&id| {
            let Some(page) = self.pages.iter().find(|page| page.id == id) else {
                return false;
            };
            if run.artwork.get(&id) != Some(&page.artwork_identity()) {
                return false;
            }
            let lettering = self.page_lettering(id).unwrap_or_default();
            let regions = self.page_regions(id).unwrap_or_default();
            if run.recipe.read != Policy::Skip
                && !lettering.iter().any(|frame| !frame.text.trim().is_empty())
                && regions.iter().any(|region| {
                    region.source.trim().is_empty()
                        && !run.reviewed.contains(&issue_stamp(id, "unread", region))
                        && region.detection.is_none_or(|info| {
                            info.kind != crate::document::RegionKind::BackgroundText
                        })
                })
            {
                return false;
            }
            matches!(
                crate::translate::Target::capture_classified(
                    self,
                    id,
                    crate::translate::Scope::Page,
                    false
                ),
                Err(crate::translate::CaptureError::NoInput(_))
            )
        });
        Some(candidates)
    }

    fn guided_recipe(&self) -> Recipe {
        self.project_workflow
            .or(self.guided.transient)
            .unwrap_or(self.machine_workflow)
    }

    fn guided_pages(&self) -> Vec<Uuid> {
        scoped_pages(
            self.guided.scope,
            &self.guided.selected,
            &self.pages,
            self.current_page(),
        )
    }

    fn guided_available(&self) -> bool {
        !self.file_operation_running()
            && !self.batch_running()
            && self.translation.is_none()
            && self.guided.fit.is_none()
            && self.drag.is_none()
            && !self.google_settings.open
            && !self.model_settings.open
            && self.recovery.entries.is_none()
            && !self.batch_detect.modal_open()
            && !self.ocr_batch.modal_open()
            && !self.clean_batch.modal_open()
            && !self.translation_batch.modal_open()
            && self.ocr.is_none()
            && self.detection.is_none()
    }

    pub(super) fn guided_modal(&self) -> bool {
        self.guided.picking.is_some() || self.guided.setup.is_some() || self.guided.run_report
    }

    pub(super) fn guided_fit_running(&self) -> bool {
        self.guided.fit.is_some()
    }

    pub(super) fn guided_toolbar(&mut self, ui: &mut egui::Ui) {
        let surface_fill = egui::Color32::from_rgb(30, 32, 37);
        let border_color = egui::Color32::from_rgb(45, 48, 56);
        let accent = egui::Color32::from_rgb(78, 161, 255);
        let warning_orange = egui::Color32::from_rgb(255, 154, 86);
        let muted = egui::Color32::from_rgb(154, 160, 174);

        egui::Frame::new()
            .fill(surface_fill)
            .inner_margin(egui::Margin {
                left: 12,
                right: 12,
                top: 6,
                bottom: 6,
            })
            .stroke(egui::Stroke::new(1.0, border_color))
            .show(ui, |ui| {
                ui.set_min_width(ui.available_width());
                ui.set_min_height(69.0);
                ui.set_max_height(69.0);

                let has_pages = !self.pages.is_empty();
                let available = self.guided_available();
                let locked = self.guided_run_locked();
                let can_configure = available && !locked;
                let running = self.batch_running();
                let pages = self.guided_pages();
                let recipe = self.guided_recipe();
                let needs_google = recipe.translate != Policy::Skip
                    || (recipe.read != Policy::Skip && recipe.reader == Reader::Google);
                let missing_google = if needs_google {
                    self.google_missing_prereq.clone()
                } else {
                    None
                };

                // Top row: GuidedTaskbar (36px)
                ui.allocate_ui_with_layout(
                    egui::vec2(ui.available_width(), 36.0),
                    egui::Layout::left_to_right(egui::Align::Center),
                    |ui| {
                        let scope = self.guided.scope;
                        ui.add_enabled_ui(has_pages && can_configure, |ui| {
                            egui::ComboBox::from_id_salt("guided-scope")
                                .width(84.0)
                                .selected_text(scope.label())
                                .show_ui(ui, |ui| {
                                    for option in [Scope::All, Scope::Current, Scope::Selected] {
                                        if ui
                                            .selectable_label(scope == option, option.label())
                                            .clicked()
                                        {
                                            if option == Scope::Selected {
                                                self.guided.picking =
                                                    Some(self.guided.selected.clone());
                                            } else {
                                                self.guided.scope = option;
                                            }
                                        }
                                    }
                                })
                                .response
                                .accessible_name("ขอบเขตงาน");
                        });

                        if has_pages {
                            ui.with_layout(
                                egui::Layout::right_to_left(egui::Align::Center),
                                |ui| {
                                    ui.spacing_mut().item_spacing.x = 8.0;
                                    // GuidedOptions ("...")
                                    let options_btn = crate::icons::button(
                                        ui,
                                        crate::icons::Icon::More,
                                        32.0,
                                        false,
                                        can_configure,
                                        "ตัวเลือกงาน · ปรับขั้นตอน",
                                    );
                                    if options_btn.clicked() {
                                        self.open_guided_setup();
                                    }

                                    // GuidedPrimary (blue primary button)
                                    let status = self
                                        .guided
                                        .run
                                        .as_ref()
                                        .and_then(|run| run.active.map(|i| &run.jobs[i].state));
                                    let run_working = locked
                                        && (running || status == Some(&Outcome::Working));
                                    let run_review = locked && status == Some(&Outcome::Review);
                                    let run_failed =
                                        locked && matches!(status, Some(Outcome::Failed(_)));
                                    let run_paused = locked
                                        && self.guided.run.as_ref().is_some_and(|run| run.paused);

                                    let (primary_label, primary_fill, primary_enabled) =
                                        if run_working && !run_paused {
                                            ("พักงาน", egui::Color32::from_rgb(198, 78, 78), true)
                                        } else if !locked && self.guided.fit.is_some() {
                                            (
                                                "หยุดจัดข้อความ",
                                                egui::Color32::from_rgb(198, 78, 78),
                                                true,
                                            )
                                        } else if run_review {
                                            ("ตรวจผล", accent, true)
                                        } else if run_failed {
                                            ("ลองใหม่", accent, available)
                                        } else if run_paused && !run_working {
                                            ("ทำงานต่อ", accent, available)
                                        } else if missing_google.is_some() {
                                            ("ตั้งค่า Google", accent, available)
                                        } else {
                                            (
                                                "เริ่มงาน",
                                                accent,
                                                available
                                                    && !locked
                                                    && !pages.is_empty()
                                                    && recipe.has_work(),
                                            )
                                        };
                                    let primary_text = egui::RichText::new(primary_label)
                                        .color(egui::Color32::WHITE)
                                        .strong();
                                    let primary_btn = ui
                                        .add_enabled(
                                            primary_enabled,
                                            egui::Button::new(primary_text)
                                                .fill(primary_fill)
                                                .corner_radius(4.0)
                                                .min_size(egui::vec2(180.0, 32.0)),
                                        )
                                        .accessible_name(primary_label);
                                    if primary_btn.clicked() {
                                        if run_working && !run_paused {
                                            self.pause_workflow_run();
                                        } else if !locked && self.guided.fit.is_some() {
                                            self.stop_guided_fit();
                                        } else if run_review {
                                            self.open_workflow_review(ui.ctx());
                                        } else if run_failed {
                                            self.resume_workflow_run(ui.ctx(), true);
                                        } else if run_paused && !run_working {
                                            self.resume_workflow_run(ui.ctx(), false);
                                        } else if missing_google.is_some() {
                                            self.open_unified_settings(
                                                crate::settings_ui::SettingsTab::GoogleAi,
                                            );
                                        } else {
                                            self.start_workflow_run(ui.ctx());
                                        }
                                    }

                                    // Secondary workflow controls (report / issues)
                                    if self.guided.run.is_some()
                                        && ui.button("รายงานงาน").clicked()
                                    {
                                        self.guided.run_report = true;
                                    }
                                    if self
                                        .guided
                                        .run
                                        .as_ref()
                                        .is_some_and(|run| run.complete || run.ended)
                                        && ui
                                            .add_enabled(
                                                available,
                                                egui::Button::new("ตรวจหน้าที่เหลือ"),
                                            )
                                            .clicked()
                                    {
                                        self.open_workflow_issues(ui.ctx());
                                    }

                                    // GuidedSingleStep ("ทำขั้นเดียว ▾")
                                    ui.add_enabled_ui(can_configure && !pages.is_empty(), |ui| {
                                        let label = egui::RichText::new("ทำขั้นเดียว ▾")
                                            .color(accent);
                                        ui.menu_button(label, |ui| {
                                            ui.label(format!(
                                                "{} · {} หน้า",
                                                self.guided.scope.label(),
                                                pages.len()
                                            ));
                                            ui.separator();
                                            for step in Step::ALL {
                                                if ui.button(step.label()).clicked() {
                                                    self.launch_guided_step(
                                                        ui.ctx(),
                                                        step,
                                                        &pages,
                                                    );
                                                    ui.close();
                                                }
                                            }
                                        });
                                    });
                                },
                            );
                        }
                    },
                );

                // Second row: GuidedStatus (18px)
                ui.add_space(4.0);
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    if !has_pages {
                        ui.label("");
                    } else if let Some(warning) = missing_google {
                        ui.label(
                            egui::RichText::new(warning)
                                .color(warning_orange)
                                .size(12.5),
                        );
                    } else if running || locked {
                        ui.label(
                            egui::RichText::new(&self.status)
                                .color(accent)
                                .size(12.5),
                        );
                    } else {
                        let summary = format!(
                            "{} · {} หน้า · {}",
                            self.guided.scope.label(),
                            pages.len(),
                            recipe.traversal.label()
                        );
                        ui.label(egui::RichText::new(summary).color(muted).size(12.0));
                    }
                });
            });
        self.workflow_issue_panel(ui);
    }

    pub(super) fn open_guided_setup(&mut self) {
        self.guided.setup = Some(Setup {
            recipe: self.guided_recipe(),
            panel: Panel::Steps,
            scope: self.guided.scope,
            selected: self.guided.selected.clone(),
            remember: self.project_workflow.is_some(),
            machine_default: false,
        });
    }

    pub(super) fn guided_dialogs(&mut self, ctx: &egui::Context) {
        self.workflow_report(ctx);
        if let Some(selected) = choose_guided_pages(ctx, &self.pages, &mut self.guided.picking) {
            self.guided.scope = Scope::Selected;
            self.guided.selected = selected;
        }
        let Some(mut setup) = self.guided.setup.take() else {
            return;
        };
        let mut apply = false;
        let mut cancel = false;

        let screen = ctx.content_rect();
        let width = 680.0_f32.min((screen.width() - 48.0).max(320.0));
        let height = 520.0_f32.min((screen.height() - 48.0).max(320.0));

        let selected_count = scoped_pages(
            setup.scope,
            &setup.selected,
            &self.pages,
            self.current_page(),
        )
        .len();
        let needs_google = setup.recipe.translate != Policy::Skip
            || (setup.recipe.read != Policy::Skip && setup.recipe.reader == Reader::Google);
        let missing_google = if needs_google {
            self.google_missing_prereq.clone()
        } else {
            None
        };
        let apply_enabled = setup.recipe.has_work() && selected_count > 0;

        let modal_frame = egui::Frame::NONE
            .fill(BACKDROP)
            .stroke(egui::Stroke::new(1.0, BORDER))
            .corner_radius(egui::CornerRadius::same(10))
            .inner_margin(egui::Margin::same(0));

        let modal = egui::Modal::new(egui::Id::unique("guided-setup"))
            .frame(modal_frame)
            .show(ctx, |ui| {
                ui.set_width(width);
                ui.set_max_width(width);
                ui.allocate_ui_with_layout(
                    egui::vec2(width, height),
                    egui::Layout::top_down(egui::Align::Min),
                    |ui| {
                        ui.set_width(width);
                        ui.set_max_width(width);
                        ui.spacing_mut().item_spacing = egui::vec2(8.0, 0.0);

                        // 1. Header row (SHELL)
                        egui::Frame::NONE
                            .fill(SHELL)
                            .inner_margin(egui::Margin {
                                left: 16,
                                right: 12,
                                top: 11,
                                bottom: 11,
                            })
                            .show(ui, |ui| {
                                ui.set_width(width - 28.0);
                                ui.horizontal(|ui| {
                                    ui.spacing_mut().item_spacing.x = 10.0;
                                    egui::Frame::NONE
                                        .fill(BLUE_TINT)
                                        .stroke(egui::Stroke::new(
                                            1.0,
                                            PRIMARY_BLUE.gamma_multiply(0.45),
                                        ))
                                        .corner_radius(egui::CornerRadius::same(7))
                                        .inner_margin(egui::Margin::same(5))
                                        .show(ui, |ui| {
                                            ui.add(
                                                icons::sized_image(Icon::Run, 16.0)
                                                    .tint(PRIMARY_BLUE),
                                            );
                                        });
                                    ui.label(
                                        egui::RichText::new("ปรับขั้นตอนการทำงาน")
                                            .size(15.0)
                                            .strong()
                                            .color(TEXT_PRIMARY),
                                    );

                                    ui.with_layout(
                                        egui::Layout::right_to_left(egui::Align::Center),
                                        |ui| {
                                            ui.spacing_mut().item_spacing.x = 8.0;
                                            let close_btn = egui::Button::image(
                                                icons::sized_image(Icon::Close, 14.0)
                                                    .tint(TEXT_MUTED),
                                            )
                                            .fill(egui::Color32::TRANSPARENT)
                                            .stroke(egui::Stroke::NONE)
                                            .corner_radius(egui::CornerRadius::same(6))
                                            .min_size(egui::vec2(28.0, 28.0));
                                            if ui
                                                .add(close_btn)
                                                .on_hover_text("ปิด")
                                                .accessible_name("ปิดหน้าต่างปรับขั้นตอน")
                                                .clicked()
                                            {
                                                cancel = true;
                                            }

                                            // Scope pill badge
                                            egui::Frame::NONE
                                                .fill(BLUE_TINT)
                                                .stroke(egui::Stroke::new(
                                                    1.0,
                                                    PRIMARY_BLUE.gamma_multiply(0.45),
                                                ))
                                                .corner_radius(egui::CornerRadius::same(12))
                                                .inner_margin(egui::Margin::symmetric(10, 4))
                                                .show(ui, |ui| {
                                                    ui.label(
                                                        egui::RichText::new(format!(
                                                            "{} · {selected_count} หน้า",
                                                            setup.scope.label()
                                                        ))
                                                        .size(11.5)
                                                        .strong()
                                                        .color(PRIMARY_BLUE),
                                                    );
                                                });
                                        },
                                    );
                                });
                            });

                        horizontal_divider(ui, width);

                        // 2. Segmented 3-tab navigation bar (SHELL)
                        egui::Frame::NONE
                            .fill(SHELL)
                            .inner_margin(egui::Margin {
                                left: 16,
                                right: 16,
                                top: 8,
                                bottom: 8,
                            })
                            .show(ui, |ui| {
                                let track_w = (width - 32.0).max(200.0);
                                ui.set_width(track_w);
                                egui::Frame::NONE
                                    .fill(BACKDROP)
                                    .stroke(egui::Stroke::new(1.0, BORDER))
                                    .corner_radius(egui::CornerRadius::same(8))
                                    .inner_margin(egui::Margin::same(3))
                                    .show(ui, |ui| {
                                        let inner_track_w = (track_w - 8.0).max(180.0);
                                        ui.set_width(inner_track_w);
                                        let tab_w = ((inner_track_w - 8.0) / 3.0).max(80.0);
                                        ui.horizontal(|ui| {
                                            ui.spacing_mut().item_spacing.x = 4.0;
                                            for (panel, icon, caption) in [
                                                (Panel::Steps, Icon::Properties, "ขั้นตอน"),
                                                (Panel::Pages, Icon::Layers, "เลือกหน้า"),
                                                (Panel::Advanced, Icon::Settings, "ตัวเลือกขั้นสูง"),
                                            ] {
                                                let active = setup.panel == panel;
                                                let resp = segmented_tab_button(
                                                    ui,
                                                    ("guided-tab", panel as u8),
                                                    icon,
                                                    caption,
                                                    active,
                                                    tab_w,
                                                );
                                                if resp.clicked() {
                                                    setup.panel = panel;
                                                }
                                            }
                                        });
                                    });
                            });

                        horizontal_divider(ui, width);

                        // 3. Scrollable body
                        let body_height = (height - 196.0).max(120.0);
                        egui::Frame::NONE
                            .fill(BACKDROP)
                            .inner_margin(egui::Margin {
                                left: 16,
                                right: 16,
                                top: 10,
                                bottom: 10,
                            })
                            .show(ui, |ui| {
                                let body_w = (width - 32.0).max(200.0);
                                ui.set_width(body_w);
                                ui.set_max_width(body_w);
                                egui::ScrollArea::vertical()
                                    .id_salt("guided-setup-body")
                                    .min_scrolled_height(body_height)
                                    .max_height(body_height)
                                    .auto_shrink([false, false])
                                    .show(ui, |ui| {
                                        ui.set_width(body_w);
                                        ui.spacing_mut().item_spacing = egui::vec2(8.0, 7.0);
                                        match setup.panel {
                                            Panel::Steps => setup.steps(ui),
                                            Panel::Pages => setup.pages(ui, &self.pages),
                                            Panel::Advanced => setup.advanced(ui),
                                        }
                                    });
                            });

                        horizontal_divider(ui, width);

                        // 4. Status strip
                        let (status_is_warn, status_text) = if !setup.recipe.has_work() {
                            (
                                true,
                                "ยังไม่ได้เลือกขั้นตอนใดเลย — กรุณาเลือกอย่างน้อย 1 ขั้นตอน"
                                    .to_owned(),
                            )
                        } else if selected_count == 0 {
                            (
                                true,
                                "ยังไม่ได้เลือกหน้าที่จะทำ — กรุณาเลือกอย่างน้อย 1 หน้าในแท็บเลือกหน้า"
                                    .to_owned(),
                            )
                        } else if let Some(warning) = missing_google {
                            (true, warning)
                        } else {
                            let mut auto_count = 0usize;
                            let mut review_count = 0usize;
                            let mut r = setup.recipe;
                            for step in Step::ALL {
                                match *r.policy(step) {
                                    Policy::Automatic => auto_count += 1,
                                    Policy::Review => review_count += 1,
                                    Policy::Skip => {}
                                }
                            }
                            let active_steps = auto_count + review_count;
                            let mut parts = Vec::new();
                            if auto_count > 0 {
                                parts.push(format!("อัตโนมัติ {auto_count}"));
                            }
                            if review_count > 0 {
                                parts.push(format!("ตรวจก่อน {review_count}"));
                            }
                            (
                                false,
                                format!(
                                    "พร้อมใช้งาน · {active_steps} ขั้นตอน ({}) · {} {selected_count} หน้า · {}",
                                    parts.join(", "),
                                    setup.scope.label(),
                                    setup.recipe.traversal.label(),
                                ),
                            )
                        };

                        egui::Frame::NONE
                            .fill(if status_is_warn { AMBER_TINT } else { BACKDROP })
                            .inner_margin(egui::Margin::symmetric(16, 7))
                            .show(ui, |ui| {
                                ui.set_width(width - 32.0);
                                ui.horizontal(|ui| {
                                    ui.spacing_mut().item_spacing.x = 7.0;
                                    let (icon, tint, text_color) = if status_is_warn {
                                        (Icon::Warning, AMBER, AMBER_TEXT)
                                    } else {
                                        (Icon::ToastInfo, PRIMARY_BLUE, TEXT_MUTED)
                                    };
                                    ui.add(icons::sized_image(icon, 14.0).tint(tint));
                                    ui.add(
                                        egui::Label::new(
                                            egui::RichText::new(status_text)
                                                .size(11.5)
                                                .color(text_color),
                                        )
                                        .truncate(),
                                    );
                                });
                            });

                        horizontal_divider(ui, width);

                        // 5. Fixed footer (SHELL)
                        egui::Frame::NONE
                            .fill(SHELL)
                            .inner_margin(egui::Margin::symmetric(16, 10))
                            .show(ui, |ui| {
                                ui.set_width(width - 32.0);
                                ui.horizontal(|ui| {
                                    let reset_btn = egui::Button::new(
                                        egui::RichText::new("คืนค่าเริ่มต้น")
                                            .size(12.0)
                                            .color(TEXT_MUTED),
                                    )
                                    .fill(egui::Color32::TRANSPARENT)
                                    .stroke(egui::Stroke::new(1.0, BORDER))
                                    .corner_radius(egui::CornerRadius::same(6))
                                    .min_size(egui::vec2(92.0, 30.0));
                                    if ui
                                        .add(reset_btn)
                                        .on_hover_text("รีเซ็ตทุกขั้นตอนกลับเป็นค่าเริ่มต้น")
                                        .clicked()
                                    {
                                        setup.recipe = Recipe::default();
                                    }

                                    ui.with_layout(
                                        egui::Layout::right_to_left(egui::Align::Center),
                                        |ui| {
                                            ui.spacing_mut().item_spacing.x = 8.0;
                                            let apply_btn = egui::Button::new(
                                                egui::RichText::new("ใช้ขั้นตอน")
                                                    .size(12.5)
                                                    .strong()
                                                    .color(egui::Color32::WHITE),
                                            )
                                            .fill(if apply_enabled {
                                                PRIMARY_BLUE
                                            } else {
                                                BLUE_TINT
                                            })
                                            .stroke(egui::Stroke::NONE)
                                            .corner_radius(egui::CornerRadius::same(6))
                                            .min_size(egui::vec2(104.0, 30.0));
                                            if ui
                                                .add_enabled(apply_enabled, apply_btn)
                                                .accessible_name("ใช้ขั้นตอน")
                                                .clicked()
                                            {
                                                apply = true;
                                            }

                                            let cancel_btn = egui::Button::new(
                                                egui::RichText::new("ยกเลิก")
                                                    .size(12.5)
                                                    .color(TEXT_PRIMARY),
                                            )
                                            .fill(CARD_BG)
                                            .stroke(egui::Stroke::new(1.0, BORDER))
                                            .corner_radius(egui::CornerRadius::same(6))
                                            .min_size(egui::vec2(72.0, 30.0));
                                            if ui
                                                .add(cancel_btn)
                                                .accessible_name("ยกเลิก")
                                                .clicked()
                                            {
                                                cancel = true;
                                            }
                                        },
                                    );
                                });
                            });
                    },
                );
            });
        if apply {
            if setup.machine_default
                && let Err(error) = self.save_machine_workflow(setup.recipe)
            {
                self.message(format!("บันทึกค่าเครื่องไม่ได้ · {error}"), true);
                self.guided.setup = Some(setup);
                return;
            }
            self.apply_guided_setup(setup);
        } else if !cancel && !modal.should_close() {
            self.guided.setup = Some(setup);
        }
    }

    fn apply_guided_setup(&mut self, setup: Setup) {
        self.guided.scope = setup.scope;
        self.guided.selected = setup.selected;
        self.project_workflow = setup.remember.then_some(setup.recipe);
        self.guided.transient = Some(setup.recipe);
        self.message("ใช้ชุดขั้นตอนแล้ว", false);
    }

    fn launch_guided_step(&mut self, ctx: &egui::Context, step: Step, pages: &[Uuid]) {
        if self.guided_run_locked() || !self.guided_available() || pages.is_empty() {
            return;
        }
        self.end_edit();
        self.remember_edits();
        let recipe = self.guided_recipe();
        let chosen = pages.iter().copied().collect();
        match step {
            Step::Detect => self.start_batch_detection_mode(&chosen, true),
            Step::Read => self.start_guided_ocr(&chosen, recipe.reader, recipe.read_overview),
            Step::Translate => {
                self.start_guided_translation(ctx, &chosen, recipe.translate_page_image)
            }
            Step::Clean => self.start_guided_clean(&chosen),
            Step::Fit => self.start_guided_fit(ctx, &chosen),
        }
    }

    fn start_guided_fit(&mut self, ctx: &egui::Context, chosen: &HashSet<Uuid>) {
        self.start_guided_fit_mode(ctx, chosen, None, false);
    }

    fn start_guided_fit_mode(
        &mut self,
        ctx: &egui::Context,
        chosen: &HashSet<Uuid>,
        translated: Option<&HashSet<Uuid>>,
        review: bool,
    ) {
        self.guided.fit_review = review;
        self.guided.fit_draft = None;
        self.guided.fit_outcome = None;
        let pages: Vec<_> = self
            .pages
            .iter()
            .filter(|page| chosen.contains(&page.id))
            .map(|page| {
                (
                    page.id,
                    page.lettering
                        .iter()
                        .filter(|frame| translated.is_none_or(|ids| ids.contains(&frame.id)))
                        .cloned()
                        .collect::<Vec<_>>(),
                )
            })
            .collect();
        let cancel = Arc::new(AtomicBool::new(false));
        let token = Arc::clone(&cancel);
        let result = background(ctx, move || {
            let mut renderer = crate::document::TextRenderer::new();
            let mut pages_fit = Vec::new();
            for (page, frames) in pages {
                let mut changed = Vec::new();
                for before in frames {
                    if token.load(Ordering::Relaxed) {
                        return Ok(Vec::new());
                    }
                    let mut fitted = before.clone();
                    if renderer.fit(&mut fitted) && fitted.size != before.size {
                        changed.push((before, fitted.size));
                    }
                }
                pages_fit.push((page, changed));
            }
            Ok(pages_fit)
        });
        self.guided.fit = Some(batch::Active {
            index: 0,
            cancel,
            result,
        });
        self.message("กำลังจัดข้อความให้พอดี", false);
    }

    pub(super) fn stop_guided_fit(&mut self) {
        if let Some(active) = &self.guided.fit {
            active.cancel.store(true, Ordering::Relaxed);
        }
    }

    pub(super) fn poll_guided_fit(&mut self) {
        if self.drag.is_some() || self.file_operation_running() {
            return;
        }
        let Some(active) = &self.guided.fit else {
            return;
        };
        let Some(result) = take_result(&active.result) else {
            return;
        };
        let stopped = active.cancel.load(Ordering::Relaxed);
        self.guided.fit = None;
        if stopped {
            self.guided.fit_outcome = Some(Outcome::Waiting);
            self.message("หยุดจัดข้อความแล้ว", false);
            return;
        }
        match result {
            Ok(pages) if pages.iter().all(|(_, frames)| frames.is_empty()) => {
                self.guided.fit_outcome = Some(Outcome::NoInput);
                self.message("ไม่มีกล่องที่ต้องลดขนาด", false);
            }
            Ok(pages) if self.guided.fit_review => {
                self.guided.fit_draft = Some(pages);
                self.message("ตรวจขนาดข้อความก่อนใช้ผล", false);
            }
            Ok(pages) => {
                let count = self.apply_guided_fit(pages);
                self.guided.fit_outcome = Some(if count > 0 {
                    Outcome::Applied
                } else {
                    Outcome::Stale
                });
                self.message(format!("จัดขนาดข้อความแล้ว {count} กล่อง"), false);
            }
            Err(error) => {
                self.message(format!("จัดข้อความไม่ได้ · {error}"), true);
                self.guided.fit_outcome = Some(Outcome::Failed(error));
            }
        }
    }

    pub(super) fn guided_run_locked(&self) -> bool {
        self.guided
            .run
            .as_ref()
            .is_some_and(|run| !run.complete && !run.ended)
    }

    pub(super) fn workflow_owner_current(&self) -> bool {
        self.guided.run.as_ref().is_none_or(|run| {
            run.story.notes == self.story.notes
                && run.story.glossary == self.story.glossary
                && run.story.accumulate == self.story.accumulate
        })
    }

    fn start_workflow_run(&mut self, ctx: &egui::Context) {
        if !self.guided_available() || self.guided_run_locked() {
            return;
        }
        let pages: HashSet<_> = self.guided_pages().into_iter().collect();
        let pages: Vec<_> = self
            .pages
            .iter()
            .enumerate()
            .filter(|(_, page)| pages.contains(&page.id))
            .map(|(index, page)| (page.id, format!("หน้า {} · {}", index + 1, page.name)))
            .collect();
        let recipe = self.guided_recipe();
        let jobs = match workflow::plan(&pages, recipe) {
            Ok(jobs) => jobs,
            Err(error) => {
                self.message(error.to_string(), true);
                return;
            }
        };
        let selected_read = recipe.reader == Reader::Google && recipe.read != Policy::Skip;
        let selected_translate = recipe.translate != Policy::Skip;
        let read = if selected_read {
            match self.workflow_connection(google_preferences::saved_reading()) {
                Some((mut prefs, client)) => {
                    prefs.read_overview = recipe.read_overview;
                    Some((prefs, client))
                }
                None => return,
            }
        } else {
            None
        };
        let translation = if selected_translate {
            match self.workflow_connection(google_preferences::saved_translation()) {
                Some((mut prefs, client)) => {
                    prefs.translate_page_image = recipe.translate_page_image;
                    Some((prefs, client))
                }
                None => return,
            }
        } else {
            None
        };
        self.install_workflow_run(ctx, recipe, pages, jobs, read, translation);
    }

    fn install_workflow_run(
        &mut self,
        ctx: &egui::Context,
        recipe: Recipe,
        pages: Vec<(Uuid, String)>,
        jobs: Vec<Job>,
        read: Option<Connection>,
        translation: Option<Connection>,
    ) {
        let artwork = pages
            .iter()
            .filter_map(|(id, _)| {
                self.pages
                    .iter()
                    .find(|page| page.id == *id)
                    .map(|page| (*id, page.artwork_identity()))
            })
            .collect();
        let predecessors = if self.story.accumulate {
            jobs.iter()
                .filter(|job| job.step == Step::Translate)
                .map(|job| (job.page, crate::story::order_stamp(self, job.page)))
                .collect()
        } else {
            HashMap::new()
        };
        let read_prefs = read.as_ref().map(|(prefs, _)| prefs.clone());
        let translation_prefs = translation.as_ref().map(|(prefs, _)| prefs.clone());
        self.guided.issues_open = false;
        self.guided.issues.clear();
        self.guided.issue_index = 0;
        self.guided.pending_issue = None;
        self.guided.run = Some(Run {
            recipe,
            pages,
            artwork,
            jobs,
            active: None,
            paused: false,
            complete: false,
            ended: false,
            read_prefs,
            translation_prefs,
            read,
            translation,
            story: Arc::clone(&self.story),
            predecessors,
            updated: HashSet::new(),
            translation_before: Vec::new(),
            deferred: VecDeque::new(),
            deferred_bytes: 0,
            reviewed: HashSet::new(),
        });
        self.checkpoint_workflow_run();
        ctx.request_repaint();
    }

    fn workflow_connection(
        &mut self,
        result: crate::document::Result<Option<Connection>>,
    ) -> Option<Connection> {
        match result {
            Ok(Some(connection)) => Some(connection),
            Ok(None) => {
                self.open_google_settings();
                None
            }
            Err(error) => {
                self.message(format!("เริ่มงานไม่ได้ · {error}"), true);
                None
            }
        }
    }

    pub(super) fn poll_workflow_run(&mut self, ctx: &egui::Context) {
        let Some(mut run) = self.guided.run.take() else {
            return;
        };
        let changed = self.advance_workflow(ctx, &mut run);
        self.guided.run = Some(run);
        if changed {
            self.checkpoint_workflow_run();
        }
    }

    fn stage_outcome(&self, step: Step) -> Outcome {
        match step {
            Step::Detect => self.batch_detect.workflow_state(),
            Step::Read => self.ocr_batch.workflow_state(),
            Step::Clean => self.clean_batch.workflow_state(),
            Step::Translate => self.translation_batch.workflow_state(),
            Step::Fit if self.guided.fit.is_some() => Outcome::Working,
            Step::Fit if self.guided.fit_draft.is_some() => Outcome::Review,
            Step::Fit => match &self.guided.fit_outcome {
                Some(Outcome::Failed(error)) => Outcome::Failed(error.clone()),
                Some(Outcome::Applied) => Outcome::Applied,
                Some(Outcome::Stale) => Outcome::Stale,
                Some(Outcome::Waiting) => Outcome::Waiting,
                _ => Outcome::NoInput,
            },
        }
    }

    fn defer_workflow_review(&mut self, run: &mut Run, index: usize) {
        let (draft, bytes) = match run.jobs[index].step {
            Step::Detect => (
                ReviewDraft::Detect(std::mem::take(&mut self.batch_detect)),
                0,
            ),
            Step::Read => {
                let batch = std::mem::take(&mut self.ocr_batch);
                let bytes = batch.workflow_review_bytes();
                (ReviewDraft::Read(batch), bytes)
            }
            Step::Clean => {
                let batch = std::mem::take(&mut self.clean_batch);
                let bytes = batch.draft_bytes();
                (ReviewDraft::Clean(batch), bytes)
            }
            Step::Fit => {
                let draft = self
                    .guided
                    .fit_draft
                    .take()
                    .expect("review exposes its Fit draft");
                let bytes = draft
                    .iter()
                    .flat_map(|(_, frames)| frames)
                    .map(|(frame, _)| frame.text.len() + frame.source.len())
                    .sum();
                (ReviewDraft::Fit(draft), bytes)
            }
            Step::Translate => unreachable!("translation review gates the next page's reference"),
        };
        run.active = None;
        run.deferred_bytes += bytes;
        run.deferred.push_back(DeferredReview {
            index,
            draft,
            bytes,
        });
    }

    fn restore_workflow_review(&mut self, run: &mut Run) -> bool {
        let Some(review) = run.deferred.pop_front() else {
            return false;
        };
        match review.draft {
            ReviewDraft::Detect(batch) => self.batch_detect = batch,
            ReviewDraft::Read(batch) => self.ocr_batch = batch,
            ReviewDraft::Clean(batch) => self.clean_batch = batch,
            ReviewDraft::Fit(draft) => self.guided.fit_draft = Some(draft),
        }
        run.deferred_bytes -= review.bytes;
        run.active = Some(review.index);
        true
    }

    fn advance_workflow(&mut self, ctx: &egui::Context, run: &mut Run) -> bool {
        let mut changed = false;
        if run.ended || run.complete {
            return false;
        }
        if let Some(index) = run.active {
            let job = &mut run.jobs[index];
            let outcome = self.stage_outcome(job.step);
            if outcome == Outcome::Working {
                return false;
            }
            if run.paused && outcome == Outcome::Waiting {
                if job.state != Outcome::Waiting {
                    job.state = Outcome::Waiting;
                    changed = true;
                }
                return changed;
            }
            let can_defer = run.recipe.traversal == Traversal::ByStage
                && job.step != Step::Translate
                && job.state != Outcome::Review
                && !run.paused;
            if outcome == Outcome::Review && can_defer {
                job.state = Outcome::Review;
                self.defer_workflow_review(run, index);
                changed = true;
            } else {
                match outcome {
                    Outcome::Review | Outcome::Failed(_) => {
                        if job.state != outcome {
                            job.state = outcome;
                            changed = true;
                        }
                        return changed;
                    }
                    Outcome::Waiting => {
                        if !run.paused || job.state != Outcome::Waiting {
                            run.paused = true;
                            job.state = Outcome::Waiting;
                            changed = true;
                        }
                        return changed;
                    }
                    Outcome::Applied if job.step == Step::Translate => {
                        for frame in self.page_lettering(job.page).unwrap_or_default() {
                            if !run
                                .translation_before
                                .iter()
                                .any(|(id, text)| *id == frame.id && *text == frame.text)
                            {
                                run.updated.insert(frame.id);
                            }
                        }
                    }
                    _ => {}
                }
                let step = job.step;
                job.state = outcome;
                self.close_workflow_stage_report(step);
                run.active = None;
                changed = true;
            }
        }
        if run.paused || !self.guided_available() || self.guided.run_report {
            return changed;
        }
        self.end_edit();
        self.remember_edits();
        let barrier = run
            .deferred
            .front()
            .map(|review| run.jobs[review.index].step);
        let next = run
            .jobs
            .iter()
            .find(|job| job.state == Outcome::Waiting)
            .map(|job| job.step);
        if barrier.is_some() && (next != barrier || run.deferred_bytes >= REVIEW_BUFFER_BYTES) {
            self.restore_workflow_review(run);
            return true;
        }
        for (index, job) in run.jobs.iter_mut().enumerate() {
            if job.state != Outcome::Waiting {
                continue;
            }
            if barrier.is_some_and(|step| step != job.step) {
                break;
            }
            let Some(page) = self.pages.iter().find(|page| page.id == job.page) else {
                job.state = Outcome::Stale;
                continue;
            };
            if run
                .artwork
                .get(&job.page)
                .is_some_and(|expected| *expected != page.artwork_identity())
            {
                job.state = Outcome::Stale;
                continue;
            }
            if job.step == Step::Detect && !page.regions.is_empty() {
                job.state = Outcome::NoInput;
                continue;
            }
            let chosen = HashSet::from([job.page]);
            let automatic = run.recipe.for_step(job.step) == Policy::Automatic;
            match job.step {
                Step::Detect => self.start_batch_detection_mode(&chosen, automatic),
                Step::Read => self.start_ocr_batch_configured(
                    &chosen,
                    run.recipe.reader,
                    run.read.clone(),
                    automatic,
                    true,
                ),
                Step::Translate => {
                    if run.story.notes != self.story.notes
                        || run.story.glossary != self.story.glossary
                        || run.story.accumulate != self.story.accumulate
                        || run.predecessors.get(&job.page).is_some_and(|order| {
                            *order != crate::story::order_stamp(self, job.page)
                        })
                    {
                        job.state = Outcome::Stale;
                        self.message("บริบทเรื่องเปลี่ยน · เริ่มรอบใหม่เพื่อใช้บริบทล่าสุด", true);
                        continue;
                    }
                    let Some(connection) = run.translation.clone() else {
                        job.state = Outcome::Stale;
                        continue;
                    };
                    run.translation_before = page
                        .lettering
                        .iter()
                        .map(|frame| (frame.id, frame.text.clone()))
                        .collect();
                    self.start_workflow_translation(&chosen, connection, !automatic);
                }
                Step::Clean => self.start_clean_batch_mode(
                    &chosen,
                    automatic,
                    true,
                    run.recipe.translate != Policy::Skip,
                ),
                Step::Fit => self.start_guided_fit_mode(
                    ctx,
                    &chosen,
                    (run.recipe.translate != Policy::Skip).then_some(&run.updated),
                    !automatic,
                ),
            }
            run.active = Some(index);
            job.state = Outcome::Working;
            ctx.request_repaint();
            return true;
        }
        if self.restore_workflow_review(run) {
            return true;
        }
        run.complete = true;
        let applied = run
            .jobs
            .iter()
            .filter(|job| job.state == Outcome::Applied)
            .count();
        self.message(
            format!("จบรอบงาน · ใช้ผล {applied}/{} งาน", run.jobs.len()),
            false,
        );
        true
    }

    pub(super) fn pause_workflow_run(&mut self) {
        let Some(run) = self
            .guided
            .run
            .as_mut()
            .filter(|run| !run.complete && !run.ended)
        else {
            return;
        };
        run.paused = true;
        if let Some(index) = run.active {
            match run.jobs[index].step {
                Step::Detect => self.batch_detect.stop(),
                Step::Read => self.ocr_batch.stop(),
                Step::Translate => self.translation_batch.stop(),
                Step::Clean => self.clean_batch.stop(),
                Step::Fit => self.stop_guided_fit(),
            }
        }
        self.checkpoint_workflow_run();
        self.message("พักงานแล้ว · ผลที่ใช้แล้วยังอยู่", false);
    }

    fn ensure_workflow_connections(&mut self, retry: bool) -> bool {
        let Some(run) = &self.guided.run else {
            return false;
        };
        let has_step = |step: Step| {
            run.jobs.iter().any(|job| {
                job.step == step
                    && (job.state == Outcome::Waiting
                        || (retry && matches!(job.state, Outcome::Failed(_))))
            })
        };
        let need_read =
            run.recipe.reader == Reader::Google && run.read.is_none() && has_step(Step::Read);
        let need_translate = run.translation.is_none() && has_step(Step::Translate);
        let read_prefs = run.read_prefs.clone();
        let translation_prefs = run.translation_prefs.clone();
        let read_conn = if need_read {
            match self.resolve_workflow_connection(read_prefs, false) {
                Some(connection) => Some(connection),
                None => return false,
            }
        } else {
            None
        };
        let translate_conn = if need_translate {
            match self.resolve_workflow_connection(translation_prefs, true) {
                Some(connection) => Some(connection),
                None => return false,
            }
        } else {
            None
        };
        if let Some(run) = &mut self.guided.run {
            if let Some(connection) = read_conn {
                run.read_prefs = Some(connection.0.clone());
                run.read = Some(connection);
            }
            if let Some(connection) = translate_conn {
                run.translation_prefs = Some(connection.0.clone());
                run.translation = Some(connection);
            }
        }
        true
    }

    fn resolve_workflow_connection(
        &mut self,
        captured: Option<Preferences>,
        for_translation: bool,
    ) -> Option<Connection> {
        if let Some(prefs) = captured {
            match google_preferences::saved_client(prefs.active_profile) {
                Ok(Some(client)) => return Some((prefs, client)),
                Ok(None) => {
                    self.open_google_settings();
                    self.message("ไม่พบคีย์ของโปรไฟล์ Google เดิม · ตั้งค่าก่อนทำงานต่อ", true);
                    return None;
                }
                Err(error) => {
                    self.message(format!("ทำงานต่อไม่ได้ · {error}"), true);
                    return None;
                }
            }
        }
        let result = if for_translation {
            google_preferences::saved_translation()
        } else {
            google_preferences::saved_reading()
        };
        self.workflow_connection(result)
    }

    fn resume_workflow_run(&mut self, ctx: &egui::Context, retry: bool) {
        if !self.guided_available() {
            return;
        }
        if !self.ensure_workflow_connections(retry) {
            return;
        }
        let Some(run) = &mut self.guided.run else {
            return;
        };
        run.paused = false;
        if let Some(index) = run.active {
            let job = &mut run.jobs[index];
            let can_resume =
                job.state == Outcome::Waiting || retry && matches!(job.state, Outcome::Failed(_));
            if !can_resume {
                return;
            }
            let has_adapter = match job.step {
                Step::Detect => self.batch_detect.workflow_state() != Outcome::NoInput,
                Step::Read => self.ocr_batch.has_report(),
                Step::Translate => self.translation_batch.workflow_state() != Outcome::NoInput,
                Step::Clean => self.clean_batch.has_report(),
                Step::Fit => false,
            };
            if !has_adapter {
                run.active = None;
                job.state = Outcome::Waiting;
                self.checkpoint_workflow_run();
                ctx.request_repaint();
                return;
            }
            match job.step {
                Step::Detect => self.batch_detect.resume_workflow(),
                Step::Read => self
                    .ocr_batch
                    .resume_workflow(run.read.as_ref().map(|(_, client)| client.clone()), retry),
                Step::Translate => {
                    if let Some((_, client)) = &run.translation {
                        self.translation_batch
                            .resume_workflow(client.clone(), retry);
                    }
                }
                Step::Clean => self.clean_batch.resume_workflow(retry),
                Step::Fit => unreachable!("Fit has no active adapter"),
            }
            job.state = Outcome::Working;
        }
        self.checkpoint_workflow_run();
        ctx.request_repaint();
    }

    fn close_workflow_stage_report(&mut self, step: Step) {
        match step {
            Step::Detect => self.batch_detect.close_workflow_report(),
            Step::Read => self.ocr_batch.close_workflow_report(),
            Step::Translate => self.translation_batch.close_workflow_report(),
            Step::Clean => self.clean_batch.close_workflow_report(),
            Step::Fit => (),
        }
    }

    fn clear_workflow_adapter(&mut self, step: Step) {
        match step {
            Step::Detect => self.batch_detect = Default::default(),
            Step::Read => self.ocr_batch = Default::default(),
            Step::Translate => self.translation_batch = Default::default(),
            Step::Clean => self.clean_batch = Default::default(),
            Step::Fit => {
                self.guided.fit = None;
                self.guided.fit_draft = None;
                self.guided.fit_outcome = None;
            }
        }
    }

    fn skip_workflow_job(&mut self, ctx: &egui::Context, end: bool) {
        if self.batch_running() {
            return;
        }
        let Some(mut run) = self.guided.run.take() else {
            return;
        };
        if let Some(index) = run.active.take() {
            let job = &mut run.jobs[index];
            self.clear_workflow_adapter(job.step);
            job.state = if end {
                Outcome::Waiting
            } else {
                Outcome::Skipped
            };
        }
        run.ended = end;
        if end {
            for review in run.deferred.drain(..) {
                run.jobs[review.index].state = Outcome::Waiting;
            }
            run.deferred_bytes = 0;
            self.message("จบรอบงาน · เก็บผลที่ใช้แล้ว", false);
        }
        self.guided.run = Some(run);
        self.checkpoint_workflow_run();
        ctx.request_repaint();
    }

    fn open_workflow_review(&mut self, ctx: &egui::Context) {
        let Some(job) = self
            .guided
            .run
            .as_ref()
            .and_then(|run| run.active.map(|i| &run.jobs[i]))
        else {
            return;
        };
        let step = job.step;
        let page = job.page;
        if self.current_page() != Some(page) {
            self.wanted_page = Some(page);
            self.start_page_load(ctx);
        }
        match step {
            Step::Detect => self.batch_detect.open_workflow_review(),
            Step::Read => self.ocr_batch.open_report(),
            Step::Translate => self.translation_batch.open_workflow_review(),
            Step::Clean => self.clean_batch.open_report(),
            Step::Fit => {
                self.guided.run_report = true;
                return;
            }
        }
        self.guided.run_report = false;
    }

    #[allow(dead_code)]
    fn workflow_toolbar(&mut self, ui: &mut egui::Ui, available: bool, pages: usize) {
        let locked = self.guided_run_locked();
        if self
            .guided
            .run
            .as_ref()
            .is_some_and(|run| run.complete || run.ended)
            && ui
                .add_enabled(available, egui::Button::new("ตรวจหน้าที่เหลือ"))
                .clicked()
        {
            self.open_workflow_issues(ui.ctx());
        }
        if !locked
            && ui
                .add_enabled(
                    available && pages > 0 && self.guided_recipe().has_work(),
                    egui::Button::new(format!("เริ่มงาน {pages} หน้า")),
                )
                .clicked()
        {
            self.start_workflow_run(ui.ctx());
        }
        let status = self
            .guided
            .run
            .as_ref()
            .and_then(|run| run.active.map(|i| &run.jobs[i].state));
        let running = locked && (self.batch_running() || status == Some(&Outcome::Working));
        let review = locked && status == Some(&Outcome::Review);
        let failed = locked && matches!(status, Some(Outcome::Failed(_)));
        let paused = locked && self.guided.run.as_ref().is_some_and(|run| run.paused);
        if running && !paused && ui.button("พักงาน").clicked() {
            self.pause_workflow_run();
        }
        if review && ui.button("ตรวจผล").clicked() {
            self.open_workflow_review(ui.ctx());
        }
        if failed
            && ui
                .add_enabled(available, egui::Button::new("ลองใหม่"))
                .clicked()
        {
            self.resume_workflow_run(ui.ctx(), true);
        }
        if paused
            && !running
            && !review
            && !failed
            && ui
                .add_enabled(available, egui::Button::new("ทำงานต่อ"))
                .clicked()
        {
            self.resume_workflow_run(ui.ctx(), false);
        }
        if self.guided.run.is_some() && ui.button("รายงานงาน").clicked() {
            self.guided.run_report = true;
        }
    }

    fn workflow_issues(&self) -> Vec<Issue> {
        let Some(run) = &self.guided.run else {
            return Vec::new();
        };
        if !run.complete && !run.ended {
            return Vec::new();
        }
        let mut renderer = crate::document::TextRenderer::new();
        let mut issues = Vec::new();
        for page in &self.pages {
            let id = page.id;
            if run.artwork.get(&id) != Some(&page.artwork_identity()) {
                continue;
            }
            let mut add = |target, label: String, stamp| {
                if !run.reviewed.contains(&stamp) {
                    issues.push(Issue {
                        page: id,
                        target,
                        label,
                        stamp,
                    });
                }
            };
            for job in run.jobs.iter().filter(|job| job.page == id) {
                let message = match &job.state {
                    Outcome::Stale => "ข้อมูลเปลี่ยนระหว่างทำงาน",
                    Outcome::Waiting if run.ended => "ยังทำไม่เสร็จ",
                    Outcome::Failed(message) => message,
                    _ => continue,
                };
                add(
                    IssueTarget::Page,
                    format!("{} · {message}", job.step.label()),
                    issue_stamp(id, "step", &(job.step.label(), message)),
                );
            }
            let frames = self.page_lettering(id).unwrap_or_default();
            let regions = self.page_regions(id).unwrap_or_default();
            for frame in frames {
                if renderer.overflows(frame) {
                    add(
                        IssueTarget::Fit(frame.id),
                        "ข้อความล้นกรอบ".into(),
                        issue_stamp(id, "fit", frame),
                    );
                }
                if run.recipe.translate != Policy::Skip
                    && frame.text.trim().is_empty()
                    && !frame.source.trim().is_empty()
                    && !regions.iter().any(|r| r.lettering_id == Some(frame.id))
                {
                    add(
                        IssueTarget::Text(frame.id),
                        "ยังไม่มีคำแปล".into(),
                        issue_stamp(id, "text", frame),
                    );
                }
            }
            for region in regions {
                if region
                    .detection
                    .is_some_and(|info| info.kind == crate::document::RegionKind::BackgroundText)
                {
                    continue;
                }
                let kind = if region.source.trim().is_empty() && run.recipe.read != Policy::Skip {
                    Some(("unread", "ยังไม่มีข้อความต้นฉบับ"))
                } else if run.recipe.translate != Policy::Skip
                    && !region.source.trim().is_empty()
                    && frames
                        .iter()
                        .find(|frame| Some(frame.id) == region.lettering_id)
                        .is_none_or(|frame| frame.text.trim().is_empty())
                {
                    Some(("translation", "ยังไม่มีคำแปล"))
                } else {
                    None
                };
                if let Some((kind, label)) = kind {
                    add(
                        IssueTarget::Source(region.id),
                        label.into(),
                        issue_stamp(id, kind, region),
                    );
                }
            }
        }
        issues
    }

    fn open_workflow_issues(&mut self, ctx: &egui::Context) {
        self.guided.issue_index = 0;
        self.refresh_issues();
        self.guided.issues_open = true;
        self.reveal_issue(ctx);
    }

    fn refresh_issues(&mut self) {
        self.end_edit();
        self.guided.issues = self.workflow_issues();
        self.guided.issue_index = self
            .guided
            .issue_index
            .min(self.guided.issues.len().saturating_sub(1));
    }

    fn reveal_issue(&mut self, ctx: &egui::Context) {
        let Some(issue) = self.guided.issues.get(self.guided.issue_index).cloned() else {
            return;
        };
        self.cancel_drag();
        self.end_edit();
        self.guided.pending_issue = Some(issue.clone());
        if self.current_page() == Some(issue.page) {
            self.focus_pending_workflow_issue(issue.page);
        } else if self.pages.iter().any(|page| page.id == issue.page) {
            self.wanted_page = Some(issue.page);
            self.start_page_load(ctx);
        }
    }

    pub(super) fn cancel_workflow_issue_reveal(&mut self) {
        self.guided.pending_issue = None;
        self.guided.issue_bounds = None;
    }

    pub(super) fn focus_pending_workflow_issue(&mut self, page: Uuid) {
        let Some(issue) = self
            .guided
            .pending_issue
            .take()
            .filter(|issue| issue.page == page)
        else {
            return;
        };
        self.inspector_tab = crate::InspectorTab::Properties;
        match issue.target {
            IssueTarget::Source(id) if let Some(index) = self.region_index(id) => {
                self.guided.issue_bounds = Some((page, self.regions[index].bounds()));
                self.tool = crate::ViewTool::Region;
                self.select_region(id, true);
            }
            IssueTarget::Fit(id) | IssueTarget::Text(id)
                if let Some(index) = self.lettering_index(id) =>
            {
                let frame = &self.lettering[index];
                self.guided.issue_bounds = Some((
                    page,
                    crate::document::PixelRect {
                        x: frame.x,
                        y: frame.y,
                        width: frame.width,
                        height: frame.height,
                    },
                ));
                self.tool = crate::ViewTool::Select;
                self.select_lettering(Some(id), false);
                if matches!(issue.target, IssueTarget::Fit(_)) {
                    self.focus_fit = Some((page, id));
                } else {
                    self.focus_editor = true;
                }
            }
            _ => (),
        }
    }

    fn queue_reviewed_source(&mut self, issue: &Issue) -> bool {
        let IssueTarget::Source(region) = issue.target else {
            return false;
        };
        let Some(run) = self.guided.run.as_ref() else {
            return false;
        };
        if !run.complete
            || run.ended
            || self.current_page() != Some(issue.page)
            || !run.jobs.iter().any(|job| {
                job.page == issue.page
                    && job.step == Step::Translate
                    && job.state == Outcome::NoInput
            })
        {
            return false;
        }
        let target = crate::translate::Target::capture_classified(
            self,
            issue.page,
            crate::translate::Scope::Page,
            run.recipe.translate_page_image,
        );
        if !target.is_ok_and(|target| target.translates(region)) {
            return false;
        }
        if !self.workflow_owner_current()
            || run
                .predecessors
                .get(&issue.page)
                .is_some_and(|order| *order != crate::story::order_stamp(self, issue.page))
        {
            self.message("บริบทหรือลำดับหน้าเปลี่ยน · เริ่มรอบใหม่เพื่อแปลต้นฉบับที่แก้", true);
            return false;
        }
        let run = self
            .guided
            .run
            .as_mut()
            .expect("checked completed workflow");
        for job in &mut run.jobs {
            if job.page == issue.page
                && job.state == Outcome::NoInput
                && matches!(job.step, Step::Translate | Step::Clean | Step::Fit)
            {
                job.state = Outcome::Waiting;
            }
        }
        run.complete = false;
        run.paused = true;
        true
    }

    fn mark_workflow_issue_reviewed(&mut self, ctx: &egui::Context, issue: &Issue) {
        self.end_edit();
        let queued = self.queue_reviewed_source(issue);
        if let Some(run) = &mut self.guided.run
            && run.reviewed.len() < workflow_cache::MAX_REVIEWED_ISSUES
        {
            run.reviewed.insert(issue.stamp);
        }
        self.checkpoint_workflow_run();
        if queued {
            self.guided.issues_open = false;
            self.guided.pending_issue = None;
            self.message("เพิ่มหน้าที่แก้เข้าคิวแล้ว · กดทำงานต่อเพื่อแปล", false);
        } else {
            self.refresh_issues();
            self.reveal_issue(ctx);
        }
    }

    fn workflow_issue_panel(&mut self, ui: &mut egui::Ui) {
        if !self.guided.issues_open {
            return;
        }
        let ctx = ui.ctx().clone();
        let ready = !self.file_operation_running() && self.drag.is_none();
        ui.horizontal_wrapped(|ui| {
            if let Some(issue) = self.guided.issues.get(self.guided.issue_index).cloned() {
                let n = self
                    .pages
                    .iter()
                    .position(|page| page.id == issue.page)
                    .map_or(0, |i| i + 1);
                ui.label(format!(
                    "{}/{} · หน้า {n} · {}",
                    self.guided.issue_index + 1,
                    self.guided.issues.len(),
                    issue.label
                ));
                if ui.add_enabled(ready, egui::Button::new("ไปแก้")).clicked() {
                    self.reveal_issue(&ctx);
                }
                if ui
                    .add_enabled(
                        ready && self.current_page() == Some(issue.page),
                        egui::Button::new("ตรวจแล้ว"),
                    )
                    .clicked()
                {
                    self.mark_workflow_issue_reviewed(&ctx, &issue);
                }
                if ui
                    .add_enabled(
                        ready && self.guided.issue_index + 1 < self.guided.issues.len(),
                        egui::Button::new("ถัดไป"),
                    )
                    .clicked()
                {
                    self.guided.issue_index += 1;
                    self.reveal_issue(&ctx);
                }
            } else {
                ui.label("ไม่มีจุดที่ต้องตรวจ");
            }
            if ui
                .add_enabled(ready, egui::Button::new("ตรวจใหม่"))
                .clicked()
            {
                self.refresh_issues();
            }
            if ui.button("ปิด").clicked() {
                self.guided.issues_open = false;
                self.guided.pending_issue = None;
            }
        });
    }

    fn accept_workflow_fit(&mut self) {
        if let Some(draft) = self.guided.fit_draft.take() {
            self.guided.fit_outcome = Some(if self.apply_guided_fit(draft) > 0 {
                Outcome::Applied
            } else {
                Outcome::Stale
            });
            self.checkpoint_workflow_run();
        }
    }

    pub(super) fn checkpoint_workflow_run(&mut self) {
        let (Some(root), Some(saved), Some(run)) = (
            self.guided.cache_root.as_deref(),
            self.project.as_ref(),
            self.guided.run.as_ref(),
        ) else {
            return;
        };
        let cache = Cache::for_project(root, saved.id());
        if run.ended {
            let _ = cache.clear();
            return;
        }
        match self.build_workflow_snapshot(&cache, saved.id(), run) {
            Ok(snapshot) => {
                if let Err(error) = cache.save(&snapshot) {
                    self.message(
                        format!("เก็บร่างงานอัตโนมัติไม่สำเร็จ · งานในเอกสารยังอยู่ · {error}"),
                        true,
                    );
                }
            }
            Err(error) => {
                self.message(
                    format!("เก็บร่างงานอัตโนมัติไม่สำเร็จ · งานในเอกสารยังอยู่ · {error}"),
                    true,
                );
            }
        }
    }

    fn build_workflow_snapshot(
        &self,
        cache: &Cache,
        project_id: Uuid,
        run: &Run,
    ) -> crate::document::Result<RunSnapshot> {
        let mut drafts = Vec::new();
        if let Some(index) = run.active {
            let step = run.jobs[index].step;
            let payload = match step {
                Step::Detect => self
                    .batch_detect
                    .workflow_snapshot()
                    .map(DraftPayload::Detect),
                Step::Read => self
                    .ocr_batch
                    .workflow_snapshot(cache)?
                    .map(DraftPayload::Read),
                Step::Translate => self
                    .translation_batch
                    .workflow_snapshot()
                    .map(|draft| DraftPayload::Translate(Box::new(draft))),
                Step::Clean => self
                    .clean_batch
                    .workflow_snapshot(cache)?
                    .map(DraftPayload::Clean),
                Step::Fit => self.guided.fit_draft.as_ref().map(|pages| {
                    DraftPayload::Fit(FitDraft {
                        pages: pages.clone(),
                    })
                }),
            };
            if let Some(payload) = payload {
                drafts.push(DraftEntry { index, payload });
            }
        }
        for review in &run.deferred {
            let payload = match &review.draft {
                ReviewDraft::Detect(batch) => batch.workflow_snapshot().map(DraftPayload::Detect),
                ReviewDraft::Read(batch) => batch.workflow_snapshot(cache)?.map(DraftPayload::Read),
                ReviewDraft::Clean(batch) => {
                    batch.workflow_snapshot(cache)?.map(DraftPayload::Clean)
                }
                ReviewDraft::Fit(pages) => Some(DraftPayload::Fit(FitDraft {
                    pages: pages.clone(),
                })),
            };
            if let Some(payload) = payload {
                drafts.push(DraftEntry {
                    index: review.index,
                    payload,
                });
            }
        }
        let mut updated: Vec<_> = run.updated.iter().copied().collect();
        updated.sort_unstable();
        Ok(RunSnapshot {
            version: workflow_cache::VERSION,
            project_id,
            recipe: run.recipe,
            pages: run.pages.clone(),
            artwork: run.artwork.clone(),
            jobs: run
                .jobs
                .iter()
                .map(|job| JobSnapshot {
                    page: job.page,
                    label: job.label.clone(),
                    step: job.step,
                    state: JobState::from(&job.state),
                })
                .collect(),
            active: run.active,
            complete: run.complete,
            ended: run.ended,
            owner_notes: run.story.notes.clone(),
            owner_glossary: run.story.glossary.clone(),
            owner_accumulate: run.story.accumulate,
            predecessors: run.predecessors.clone(),
            updated,
            translation_before: run.translation_before.clone(),
            read_prefs: run.read_prefs.clone(),
            translation_prefs: run.translation_prefs.clone(),
            drafts,
            reviewed: run.reviewed.iter().copied().collect(),
        })
    }

    pub(super) fn restore_workflow_run(&mut self) -> Option<String> {
        let (Some(root), Some(saved)) = (self.guided.cache_root.as_deref(), self.project.as_ref())
        else {
            return None;
        };
        let cache = Cache::for_project(root, saved.id());
        let snapshot = match cache.load(saved.id()) {
            Ok(Some(snapshot)) => snapshot,
            Ok(None) => return None,
            Err(_) => {
                return Some("เปิดโปรเจกต์แล้ว · ร่างงานอัตโนมัติอ่านไม่ได้ · เริ่มรอบใหม่ได้".into());
            }
        };
        if snapshot.ended {
            return None;
        }
        let story = Arc::new(crate::story::Story {
            notes: snapshot.owner_notes,
            glossary: snapshot.owner_glossary,
            accumulate: snapshot.owner_accumulate,
            memories: Arc::default(),
        });
        let owner_current = story.notes == self.story.notes
            && story.glossary == self.story.glossary
            && story.accumulate == self.story.accumulate;
        let mut jobs: Vec<_> = snapshot
            .jobs
            .into_iter()
            .map(|job| {
                let mut state = Outcome::from(job.state);
                let live_page = self.pages.iter().find(|page| page.id == job.page);
                let artwork_matches = live_page.is_some_and(|page| {
                    snapshot
                        .artwork
                        .get(&job.page)
                        .is_some_and(|expected| *expected == page.artwork_identity())
                });
                let pending = matches!(
                    state,
                    Outcome::Waiting | Outcome::Review | Outcome::Failed(_)
                );
                if pending && !artwork_matches {
                    state = Outcome::Stale;
                } else if pending && job.step == Step::Translate {
                    let order_matches =
                        snapshot.predecessors.get(&job.page).is_none_or(|expected| {
                            *expected == crate::story::order_stamp(self, job.page)
                        });
                    if !owner_current || !order_matches {
                        state = Outcome::Stale;
                    }
                }
                Job {
                    page: job.page,
                    label: job.label,
                    step: job.step,
                    state,
                }
            })
            .collect();
        let read_prefs = snapshot.read_prefs;
        let translation_prefs = snapshot.translation_prefs;
        let mut run = Run {
            recipe: snapshot.recipe,
            pages: snapshot.pages,
            artwork: snapshot.artwork,
            jobs: Vec::new(),
            active: None,
            paused: !snapshot.complete,
            complete: snapshot.complete,
            ended: false,
            story,
            predecessors: snapshot.predecessors,
            read_prefs: read_prefs.clone(),
            translation_prefs: translation_prefs.clone(),
            read: None,
            translation: None,
            updated: snapshot.updated.into_iter().collect(),
            translation_before: snapshot.translation_before,
            deferred: VecDeque::new(),
            deferred_bytes: 0,
            reviewed: snapshot.reviewed.into_iter().collect(),
        };
        // Temporarily expose owner context for translation_batch::restore_workflow.
        self.guided.run = Some(Run {
            recipe: run.recipe,
            pages: Vec::new(),
            artwork: HashMap::new(),
            jobs: Vec::new(),
            active: None,
            paused: true,
            complete: false,
            ended: false,
            story: Arc::clone(&run.story),
            predecessors: HashMap::new(),
            read_prefs: None,
            translation_prefs: None,
            read: None,
            translation: None,
            updated: HashSet::new(),
            translation_before: Vec::new(),
            deferred: VecDeque::new(),
            deferred_bytes: 0,
            reviewed: HashSet::new(),
        });

        let mut corrupt_draft = false;
        let mut attached_indices = HashSet::new();
        for entry in snapshot.drafts {
            if jobs[entry.index].state == Outcome::Stale {
                continue;
            }
            let is_active = snapshot.active == Some(entry.index);
            match entry.payload {
                DraftPayload::Detect(draft) => {
                    let mut batch = crate::detect_batch::BatchDetect::default();
                    let outcome = batch.restore_workflow(draft, self);
                    if outcome == Outcome::Review {
                        attached_indices.insert(entry.index);
                        if is_active {
                            self.batch_detect = batch;
                            run.active = Some(entry.index);
                        } else {
                            run.deferred.push_back(DeferredReview {
                                index: entry.index,
                                draft: ReviewDraft::Detect(batch),
                                bytes: 0,
                            });
                        }
                        jobs[entry.index].state = Outcome::Review;
                    } else {
                        jobs[entry.index].state = outcome;
                    }
                }
                DraftPayload::Read(draft) => {
                    let mut batch = crate::ocr_batch::OcrBatch::default();
                    match batch.restore_workflow(draft, &cache, self, read_prefs.clone()) {
                        Ok(outcome)
                            if outcome == Outcome::Review
                                || (is_active
                                    && matches!(
                                        outcome,
                                        Outcome::Waiting | Outcome::Failed(_)
                                    )) =>
                        {
                            attached_indices.insert(entry.index);
                            if is_active {
                                self.ocr_batch = batch;
                                run.active = Some(entry.index);
                            } else {
                                let bytes = batch.workflow_review_bytes();
                                run.deferred_bytes += bytes;
                                run.deferred.push_back(DeferredReview {
                                    index: entry.index,
                                    draft: ReviewDraft::Read(batch),
                                    bytes,
                                });
                            }
                            jobs[entry.index].state = outcome;
                        }
                        Ok(outcome) => {
                            jobs[entry.index].state = outcome;
                        }
                        Err(_) => {
                            corrupt_draft = true;
                            if jobs[entry.index].state == Outcome::Review {
                                jobs[entry.index].state = Outcome::Waiting;
                            }
                        }
                    }
                }
                DraftPayload::Translate(draft) => {
                    let mut batch = crate::translate_batch::Batch::default();
                    let prefs = translation_prefs.clone().unwrap_or_default();
                    match batch.restore_workflow(*draft, self, prefs) {
                        Ok(outcome)
                            if outcome == Outcome::Review
                                || (is_active
                                    && matches!(
                                        outcome,
                                        Outcome::Waiting | Outcome::Failed(_)
                                    )) =>
                        {
                            attached_indices.insert(entry.index);
                            self.translation_batch = batch;
                            run.active = Some(entry.index);
                            jobs[entry.index].state = outcome;
                        }
                        Ok(outcome) => {
                            jobs[entry.index].state = outcome;
                        }
                        Err(_) => {
                            corrupt_draft = true;
                            if jobs[entry.index].state == Outcome::Review {
                                jobs[entry.index].state = Outcome::Waiting;
                            }
                        }
                    }
                }
                DraftPayload::Clean(draft) => {
                    let mut batch = crate::clean_batch::CleanBatch::default();
                    match batch.restore_workflow(draft, &cache, self) {
                        Ok(outcome)
                            if outcome == Outcome::Review
                                || (is_active
                                    && matches!(
                                        outcome,
                                        Outcome::Waiting | Outcome::Failed(_)
                                    )) =>
                        {
                            attached_indices.insert(entry.index);
                            if is_active {
                                self.clean_batch = batch;
                                run.active = Some(entry.index);
                            } else {
                                let bytes = batch.draft_bytes();
                                run.deferred_bytes += bytes;
                                run.deferred.push_back(DeferredReview {
                                    index: entry.index,
                                    draft: ReviewDraft::Clean(batch),
                                    bytes,
                                });
                            }
                            jobs[entry.index].state = outcome;
                        }
                        Ok(outcome) => {
                            jobs[entry.index].state = outcome;
                        }
                        Err(_) => {
                            corrupt_draft = true;
                            if jobs[entry.index].state == Outcome::Review {
                                jobs[entry.index].state = Outcome::Waiting;
                            }
                        }
                    }
                }
                DraftPayload::Fit(draft) => {
                    let filtered: FitResult = draft
                        .pages
                        .into_iter()
                        .filter_map(|(page_id, frames)| {
                            let current = self.page_lettering(page_id)?;
                            let kept: Vec<_> = frames
                                .into_iter()
                                .filter(|(before, _)| current.iter().any(|frame| frame == before))
                                .collect();
                            (!kept.is_empty()).then_some((page_id, kept))
                        })
                        .collect();
                    if filtered.is_empty() {
                        jobs[entry.index].state = Outcome::Stale;
                    } else {
                        attached_indices.insert(entry.index);
                        if is_active {
                            self.guided.fit_draft = Some(filtered);
                            run.active = Some(entry.index);
                        } else {
                            let bytes = filtered
                                .iter()
                                .flat_map(|(_, frames)| frames)
                                .map(|(frame, _)| frame.text.len() + frame.source.len())
                                .sum();
                            run.deferred_bytes += bytes;
                            run.deferred.push_back(DeferredReview {
                                index: entry.index,
                                draft: ReviewDraft::Fit(filtered),
                                bytes,
                            });
                        }
                        jobs[entry.index].state = Outcome::Review;
                    }
                }
            }
        }
        for (index, job) in jobs.iter_mut().enumerate() {
            if job.state == Outcome::Review && !attached_indices.contains(&index) {
                corrupt_draft = true;
                job.state = Outcome::Waiting;
            }
        }
        if run.active.is_none()
            && let Some(index) = snapshot.active
            && matches!(jobs[index].state, Outcome::Failed(_))
        {
            run.active = Some(index);
        }
        run.jobs = jobs;
        if run.active.is_none() && !run.deferred.is_empty() {
            self.restore_workflow_review(&mut run);
        }
        let all_terminal = run.jobs.iter().all(|job| {
            matches!(
                job.state,
                Outcome::Applied | Outcome::NoInput | Outcome::Stale | Outcome::Skipped
            )
        });
        if all_terminal {
            run.complete = true;
            run.paused = false;
        } else {
            run.complete = false;
            run.paused = true;
        }
        let complete = run.complete;
        self.guided.run = Some(run);
        Some(if corrupt_draft {
            "เปิดโปรเจกต์แล้ว · ร่างงานอัตโนมัติบางส่วนเสียหายหรือหาย · งานที่รับแล้วยังอยู่".into()
        } else if complete {
            "เปิดโปรเจกต์แล้ว · กู้รายงานรอบงานอัตโนมัติที่เสร็จแล้ว".into()
        } else {
            "เปิดโปรเจกต์แล้ว · พบงานอัตโนมัติที่ค้าง · กดตรวจผลหรือทำงานต่อ (ยังไม่ส่งคำขอ)".into()
        })
    }

    fn workflow_report(&mut self, ctx: &egui::Context) {
        if !self.guided.run_report {
            return;
        }
        let Some(run) = &self.guided.run else {
            return;
        };
        let mut close = false;
        let mut review = false;
        let mut issues = false;
        let mut accept_fit = false;
        let mut skip = false;
        let mut end = false;
        let active = run.active.map(|i| &run.jobs[i]);
        let ready = !self.batch_running() && !self.file_operation_running() && self.drag.is_none();
        let report = egui::Modal::new(egui::Id::unique("guided-run-report")).show(ctx, |ui| {
            ui.set_width(610.0_f32.min((ctx.content_rect().width() - 64.0).max(280.0)));
            ui.heading("งานอัตโนมัติ");
            let complete = run
                .jobs
                .iter()
                .filter(|job| {
                    matches!(
                        job.state,
                        Outcome::Applied | Outcome::NoInput | Outcome::Stale | Outcome::Skipped
                    )
                })
                .count();
            ui.add(
                egui::ProgressBar::new(complete as f32 / run.jobs.len() as f32)
                    .text(format!("{complete} / {} งาน", run.jobs.len())),
            );
            if let Some(job) = active {
                ui.strong(format!("{} · {}", job.label, job.step.label()));
                if let Outcome::Failed(error) = &job.state {
                    ui.label(error);
                }
            }
            egui::ScrollArea::vertical()
                .max_height(300.0)
                .show(ui, |ui| {
                    if let Some(draft) = &self.guided.fit_draft {
                        for (_, frames) in draft {
                            for (before, size) in frames {
                                ui.label(format!(
                                    "{} → {} px · {}",
                                    before.size, size, before.text
                                ));
                            }
                        }
                        ui.separator();
                    }
                    let height =
                        ui.text_style_height(&egui::TextStyle::Body) + ui.spacing().item_spacing.y;
                    for job in &run.jobs {
                        ui.allocate_ui_with_layout(
                            egui::vec2(ui.available_width(), height),
                            *ui.layout(),
                            |ui| {
                                ui.label(format!(
                                    "{} · {} · {}",
                                    job.label,
                                    job.step.label(),
                                    job.state.label()
                                ));
                            },
                        );
                    }
                });
            ui.horizontal_wrapped(|ui| {
                if let Some(job) = active.filter(|job| {
                    job.state == Outcome::Review || matches!(job.state, Outcome::Failed(_))
                }) {
                    if job.step == Step::Fit && job.state == Outcome::Review {
                        accept_fit = ui
                            .add_enabled(ready, egui::Button::new("รับผลจัดข้อความ"))
                            .clicked();
                    } else if job.step != Step::Fit {
                        review = ui
                            .add_enabled(ready, egui::Button::new("เปิดผลขั้นนี้"))
                            .clicked();
                    }
                    skip = ui
                        .add_enabled(ready, egui::Button::new("ข้ามขั้นนี้ของหน้า"))
                        .clicked();
                }
                if !run.ended && !run.complete {
                    end = ui.add_enabled(ready, egui::Button::new("จบรอบ")).clicked();
                }
                if run.complete || run.ended {
                    issues = ui
                        .add_enabled(ready, egui::Button::new("ตรวจหน้าที่เหลือ"))
                        .clicked();
                }
                close = ui.button("ปิดรายงาน").clicked();
            });
        });
        if issues {
            self.open_workflow_issues(ctx);
            close = true;
        }
        if accept_fit {
            self.accept_workflow_fit();
            close = true;
        }
        if review {
            self.open_workflow_review(ctx);
            return;
        }
        if skip || end {
            self.skip_workflow_job(ctx, end);
            close = true;
        }
        if close || report.should_close() {
            self.guided.run_report = false;
        }
    }

    fn apply_guided_fit(&mut self, fit: FitResult) -> usize {
        let mut count = 0;
        for (page, frames) in fit {
            let Some(current) = self.page_lettering(page) else {
                continue;
            };
            let changed: Vec<_> = frames
                .into_iter()
                .filter_map(|(mut before, size)| {
                    let index = current.iter().position(|frame| frame == &before)?;
                    before.size = size;
                    Some((index, before))
                })
                .collect();
            if !changed.is_empty() {
                count += changed.len();
                let selection = if self.current_page() == Some(page) {
                    self.selection()
                } else {
                    self.histories
                        .get(&page)
                        .map_or_else(ObjectSelection::default, |history| {
                            history.selection.clone()
                        })
                };
                self.commit_objects_on(
                    page,
                    ObjectChange::Replace(changed),
                    ObjectChange::Unchanged,
                    selection,
                    None,
                );
            }
        }
        count
    }
}

fn horizontal_divider(ui: &mut egui::Ui, width: f32) {
    let (rect, _) = ui.allocate_exact_size(egui::vec2(width, 1.0), egui::Sense::hover());
    ui.painter().rect_filled(rect, 0.0, BORDER);
}

fn segmented_tab_button(
    ui: &mut egui::Ui,
    id: (&str, u8),
    icon: Icon,
    label: &str,
    active: bool,
    width: f32,
) -> egui::Response {
    ui.push_id(id, |ui| {
        let text_color = if active { TEXT_PRIMARY } else { TEXT_MUTED };
        let icon_tint = if active { PRIMARY_BLUE } else { TEXT_MUTED };
        let text = egui::RichText::new(label).size(12.5).color(text_color);
        let btn = egui::Button::image_and_text(
            icons::sized_image(icon, 14.0).tint(icon_tint),
            if active { text.strong() } else { text },
        )
        .fill(if active {
            BLUE_TINT
        } else {
            egui::Color32::TRANSPARENT
        })
        .stroke(if active {
            egui::Stroke::new(1.0, PRIMARY_BLUE.gamma_multiply(0.8))
        } else {
            egui::Stroke::NONE
        })
        .corner_radius(egui::CornerRadius::same(6))
        .min_size(egui::vec2(width, 28.0));
        ui.add(btn).accessible_name(label)
    })
    .inner
}

fn step_meta(step: Step) -> (usize, Icon, &'static str) {
    match step {
        Step::Detect => (1, Icon::Detect, "ค้นหากรอบคำพูดและพื้นที่ข้อความในหน้าภาพ"),
        Step::Read => (2, Icon::Ocr, "อ่านข้อความต้นฉบับจากกรอบที่ตรวจพบ"),
        Step::Translate => (3, Icon::Translate, "แปลข้อความต้นฉบับเป็นภาษาไทยด้วย Google AI"),
        Step::Clean => (4, Icon::Clean, "ลบข้อความเดิมและเติมพื้นหลังให้เนียนอัตโนมัติ"),
        Step::Fit => (5, Icon::TextFit, "ปรับขนาดตัวอักษรให้พอดีกับกรอบคำพูด"),
    }
}

fn policy_short_label(policy: Policy) -> &'static str {
    match policy {
        Policy::Skip => "ข้าม",
        Policy::Review => "ตรวจก่อน",
        Policy::Automatic => "อัตโนมัติ",
    }
}

fn policy_colors(policy: Policy) -> (egui::Color32, egui::Color32, egui::Color32) {
    match policy {
        Policy::Skip => (SKIP_TINT, MUTED_SKIP, egui::Color32::from_rgb(200, 204, 214)),
        Policy::Review => (AMBER_TINT, AMBER, AMBER_TEXT),
        Policy::Automatic => (EMERALD_TINT, EMERALD, EMERALD),
    }
}

fn card_frame() -> egui::Frame {
    egui::Frame::NONE
        .fill(CARD_BG)
        .stroke(egui::Stroke::new(1.0, BORDER))
        .corner_radius(egui::CornerRadius::same(8))
        .inner_margin(egui::Margin::symmetric(12, 10))
}

fn page_grid(ui: &mut egui::Ui, pages: &[ProjectPage], selected: &mut HashSet<Uuid>) {
    if pages.is_empty() {
        ui.label(
            egui::RichText::new("ยังไม่มีหน้าในโปรเจกต์นี้")
                .size(12.0)
                .color(TEXT_MUTED),
        );
        return;
    }
    let col_width = ((ui.available_width() - 8.0) * 0.5).max(120.0);
    for (row_idx, pair) in pages.chunks(2).enumerate() {
        ui.push_id(("page-row", row_idx), |ui| {
            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 8.0;
                for (offset, page) in pair.iter().enumerate() {
                    let page_num = row_idx * 2 + offset + 1;
                    let is_selected = selected.contains(&page.id);
                    ui.push_id(("page-card", page.id), |ui| {
                        let fill = if is_selected { BLUE_TINT } else { BACKDROP };
                        let stroke = if is_selected {
                            egui::Stroke::new(1.0, PRIMARY_BLUE.gamma_multiply(0.75))
                        } else {
                            egui::Stroke::new(1.0, BORDER)
                        };
                        let resp = egui::Frame::NONE
                            .fill(fill)
                            .stroke(stroke)
                            .corner_radius(egui::CornerRadius::same(7))
                            .inner_margin(egui::Margin::symmetric(9, 7))
                            .show(ui, |ui| {
                                ui.set_min_width((col_width - 20.0).max(80.0));
                                ui.set_max_width((col_width - 20.0).max(80.0));
                                ui.horizontal(|ui| {
                                    ui.spacing_mut().item_spacing.x = 7.0;
                                    let mut checked = is_selected;
                                    let cb = ui.checkbox(&mut checked, "");
                                    if cb.changed() {
                                        if checked {
                                            selected.insert(page.id);
                                        } else {
                                            selected.remove(&page.id);
                                        }
                                    }
                                    egui::Frame::NONE
                                        .fill(if is_selected {
                                            PRIMARY_BLUE.gamma_multiply(0.22)
                                        } else {
                                            SHELL
                                        })
                                        .corner_radius(egui::CornerRadius::same(4))
                                        .inner_margin(egui::Margin::symmetric(5, 1))
                                        .show(ui, |ui| {
                                            ui.label(
                                                egui::RichText::new(format!("#{page_num}"))
                                                    .size(11.0)
                                                    .strong()
                                                    .color(if is_selected {
                                                        PRIMARY_BLUE
                                                    } else {
                                                        TEXT_MUTED
                                                    }),
                                            );
                                        });
                                    ui.add(
                                        egui::Label::new(
                                            egui::RichText::new(&page.name)
                                                .size(12.0)
                                                .color(if is_selected {
                                                    TEXT_PRIMARY
                                                } else {
                                                    TEXT_MUTED
                                                }),
                                        )
                                        .truncate(),
                                    );
                                });
                            })
                            .response
                            .interact(egui::Sense::click());
                        if resp.clicked() {
                            if selected.contains(&page.id) {
                                selected.remove(&page.id);
                            } else {
                                selected.insert(page.id);
                            }
                        }
                    });
                }
            });
        });
    }
}

fn choose_guided_pages(
    ctx: &egui::Context,
    pages: &[ProjectPage],
    pending: &mut Option<HashSet<Uuid>>,
) -> Option<HashSet<Uuid>> {
    let mut chosen = pending.take()?;
    let mut apply = false;
    let mut cancel = false;

    let screen = ctx.content_rect();
    let width = 540.0_f32.min((screen.width() - 48.0).max(320.0));
    let height = 440.0_f32.min((screen.height() - 48.0).max(280.0));

    let modal_frame = egui::Frame::NONE
        .fill(BACKDROP)
        .stroke(egui::Stroke::new(1.0, BORDER))
        .corner_radius(egui::CornerRadius::same(10))
        .inner_margin(egui::Margin::same(0));

    let modal = egui::Modal::new(egui::Id::unique("เลือกหน้าที่จะทำ"))
        .frame(modal_frame)
        .show(ctx, |ui| {
            ui.set_width(width);
            ui.set_max_width(width);
            ui.allocate_ui_with_layout(
                egui::vec2(width, height),
                egui::Layout::top_down(egui::Align::Min),
                |ui| {
                    ui.set_width(width);
                    ui.set_max_width(width);
                    ui.spacing_mut().item_spacing = egui::vec2(8.0, 0.0);

                    // Header
                    egui::Frame::NONE
                        .fill(SHELL)
                        .inner_margin(egui::Margin {
                            left: 16,
                            right: 12,
                            top: 11,
                            bottom: 11,
                        })
                        .show(ui, |ui| {
                            ui.set_width(width - 28.0);
                            ui.horizontal(|ui| {
                                ui.spacing_mut().item_spacing.x = 10.0;
                                egui::Frame::NONE
                                    .fill(BLUE_TINT)
                                    .stroke(egui::Stroke::new(
                                        1.0,
                                        PRIMARY_BLUE.gamma_multiply(0.45),
                                    ))
                                    .corner_radius(egui::CornerRadius::same(7))
                                    .inner_margin(egui::Margin::same(5))
                                    .show(ui, |ui| {
                                        ui.add(
                                            icons::sized_image(Icon::Layers, 16.0)
                                                .tint(PRIMARY_BLUE),
                                        );
                                    });
                                ui.label(
                                    egui::RichText::new("เลือกหน้าที่จะทำ")
                                        .size(15.0)
                                        .strong()
                                        .color(TEXT_PRIMARY),
                                );
                                ui.with_layout(
                                    egui::Layout::right_to_left(egui::Align::Center),
                                    |ui| {
                                        ui.spacing_mut().item_spacing.x = 8.0;
                                        let close_btn = egui::Button::image(
                                            icons::sized_image(Icon::Close, 14.0).tint(TEXT_MUTED),
                                        )
                                        .fill(egui::Color32::TRANSPARENT)
                                        .stroke(egui::Stroke::NONE)
                                        .corner_radius(egui::CornerRadius::same(6))
                                        .min_size(egui::vec2(28.0, 28.0));
                                        if ui
                                            .add(close_btn)
                                            .on_hover_text("ปิด")
                                            .accessible_name("ปิดหน้าต่างเลือกหน้า")
                                            .clicked()
                                        {
                                            cancel = true;
                                        }
                                        egui::Frame::NONE
                                            .fill(BLUE_TINT)
                                            .stroke(egui::Stroke::new(
                                                1.0,
                                                PRIMARY_BLUE.gamma_multiply(0.45),
                                            ))
                                            .corner_radius(egui::CornerRadius::same(12))
                                            .inner_margin(egui::Margin::symmetric(10, 4))
                                            .show(ui, |ui| {
                                                ui.label(
                                                    egui::RichText::new(format!(
                                                        "เลือกแล้ว {} / {} หน้า",
                                                        chosen.len(),
                                                        pages.len()
                                                    ))
                                                    .size(11.5)
                                                    .strong()
                                                    .color(PRIMARY_BLUE),
                                                );
                                            });
                                    },
                                );
                            });
                        });

                    horizontal_divider(ui, width);

                    // Body
                    let body_height = (height - 108.0).max(120.0);
                    egui::Frame::NONE
                        .fill(BACKDROP)
                        .inner_margin(egui::Margin::symmetric(16, 12))
                        .show(ui, |ui| {
                            let body_w = (width - 32.0).max(200.0);
                            ui.set_width(body_w);
                            ui.set_max_width(body_w);
                            ui.horizontal(|ui| {
                                ui.spacing_mut().item_spacing.x = 6.0;
                                ui.label(
                                    egui::RichText::new("คลิกเพื่อเลือกหรือยกเลิกหน้าที่ต้องการ")
                                        .size(12.0)
                                        .color(TEXT_MUTED),
                                );
                                ui.with_layout(
                                    egui::Layout::right_to_left(egui::Align::Center),
                                    |ui| {
                                        ui.spacing_mut().item_spacing.x = 6.0;
                                        let clear_btn = egui::Button::new(
                                            egui::RichText::new("ล้างที่เลือก")
                                                .size(11.5)
                                                .color(TEXT_MUTED),
                                        )
                                        .fill(CARD_BG)
                                        .stroke(egui::Stroke::new(1.0, BORDER))
                                        .corner_radius(egui::CornerRadius::same(6));
                                        if ui.add(clear_btn).clicked() {
                                            chosen.clear();
                                        }
                                        let all_btn = egui::Button::new(
                                            egui::RichText::new("เลือกทั้งหมด")
                                                .size(11.5)
                                                .color(TEXT_PRIMARY),
                                        )
                                        .fill(CARD_BG)
                                        .stroke(egui::Stroke::new(1.0, BORDER))
                                        .corner_radius(egui::CornerRadius::same(6));
                                        if ui.add(all_btn).clicked() {
                                            chosen = pages.iter().map(|page| page.id).collect();
                                        }
                                    },
                                );
                            });
                            ui.add_space(10.0);

                            let list_h = (body_height - 38.0).max(80.0);
                            egui::ScrollArea::vertical()
                                .id_salt("guided-picker-pages")
                                .min_scrolled_height(list_h)
                                .max_height(list_h)
                                .auto_shrink([false, false])
                                .show(ui, |ui| {
                                    ui.set_width(body_w);
                                    ui.spacing_mut().item_spacing.y = 8.0;
                                    page_grid(ui, pages, &mut chosen);
                                });
                        });

                    horizontal_divider(ui, width);

                    // Footer
                    egui::Frame::NONE
                        .fill(SHELL)
                        .inner_margin(egui::Margin::symmetric(16, 10))
                        .show(ui, |ui| {
                            ui.set_width(width - 32.0);
                            ui.with_layout(
                                egui::Layout::right_to_left(egui::Align::Center),
                                |ui| {
                                    ui.spacing_mut().item_spacing.x = 8.0;
                                    let enabled = !chosen.is_empty();
                                    let apply_btn = egui::Button::new(
                                        egui::RichText::new(format!("ใช้ {} หน้า", chosen.len()))
                                            .size(12.5)
                                            .strong()
                                            .color(egui::Color32::WHITE),
                                    )
                                    .fill(if enabled { PRIMARY_BLUE } else { BLUE_TINT })
                                    .stroke(egui::Stroke::NONE)
                                    .corner_radius(egui::CornerRadius::same(6))
                                    .min_size(egui::vec2(96.0, 30.0));
                                    if ui.add_enabled(enabled, apply_btn).clicked() {
                                        apply = true;
                                    }
                                    let cancel_btn = egui::Button::new(
                                        egui::RichText::new("ยกเลิก")
                                            .size(12.5)
                                            .color(TEXT_PRIMARY),
                                    )
                                    .fill(CARD_BG)
                                    .stroke(egui::Stroke::new(1.0, BORDER))
                                    .corner_radius(egui::CornerRadius::same(6))
                                    .min_size(egui::vec2(72.0, 30.0));
                                    if ui.add(cancel_btn).clicked() {
                                        cancel = true;
                                    }
                                },
                            );
                        });
                },
            );
        });

    if apply {
        return Some(chosen);
    }
    if !cancel && !modal.should_close() {
        *pending = Some(chosen);
    }
    None
}

impl Setup {
    fn set_all_policies(&mut self, policy: Policy) {
        for step in Step::ALL {
            *self.recipe.policy(step) = policy;
        }
    }

    fn all_policies_equal(&mut self, policy: Policy) -> bool {
        Step::ALL
            .into_iter()
            .all(|step| *self.recipe.policy(step) == policy)
    }

    fn steps(&mut self, ui: &mut egui::Ui) {
        // Quick preset strip
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = 6.0;
            ui.label(
                egui::RichText::new("ตั้งค่าด่วน:")
                    .size(12.0)
                    .color(TEXT_MUTED),
            );
            for (policy, caption) in [
                (Policy::Automatic, "อัตโนมัติทั้งหมด"),
                (Policy::Review, "ตรวจทุกขั้น"),
                (Policy::Skip, "ข้ามทั้งหมด"),
            ] {
                let active = self.all_policies_equal(policy);
                let (tint_bg, border_col, text_col) = policy_colors(policy);
                let btn = egui::Button::new(
                    egui::RichText::new(caption)
                        .size(11.5)
                        .color(if active { text_col } else { TEXT_PRIMARY }),
                )
                .fill(if active { tint_bg } else { CARD_BG })
                .stroke(egui::Stroke::new(
                    1.0,
                    if active { border_col } else { BORDER },
                ))
                .corner_radius(egui::CornerRadius::same(14))
                .min_size(egui::vec2(0.0, 24.0));
                if ui.add(btn).clicked() {
                    self.set_all_policies(policy);
                }
            }
        });

        ui.add_space(2.0);

        // 5 grouped step cards
        let card_inner_w = (ui.available_width() - 26.0).max(200.0);
        let selector_w = 198.0;
        let text_col_w = (card_inner_w - 24.0 - 10.0 - 16.0 - 10.0 - selector_w - 10.0).max(120.0);
        for step in Step::ALL {
            let (number, icon, hint) = step_meta(step);
            let current_policy = *self.recipe.policy(step);
            let is_skipped = current_policy == Policy::Skip;
            let (badge_bg, badge_border, badge_text) = policy_colors(current_policy);

            ui.push_id(("guided-step-card", number), |ui| {
                egui::Frame::NONE
                    .fill(CARD_BG)
                    .stroke(egui::Stroke::new(1.0, BORDER))
                    .corner_radius(egui::CornerRadius::same(8))
                    .inner_margin(egui::Margin::symmetric(12, 8))
                    .show(ui, |ui| {
                        ui.set_width(card_inner_w);
                        ui.horizontal(|ui| {
                            ui.spacing_mut().item_spacing.x = 10.0;

                            // Fixed 24x24 step number badge (never expands)
                            let (badge_rect, _) = ui.allocate_exact_size(
                                egui::vec2(24.0, 24.0),
                                egui::Sense::hover(),
                            );
                            ui.painter().rect(
                                badge_rect,
                                12.0,
                                badge_bg,
                                egui::Stroke::new(1.0, badge_border.gamma_multiply(0.75)),
                                egui::StrokeKind::Inside,
                            );
                            ui.painter().text(
                                badge_rect.center(),
                                egui::Align2::CENTER_CENTER,
                                number.to_string(),
                                egui::FontId::proportional(11.5),
                                badge_text,
                            );

                            // Step icon
                            ui.add(icons::sized_image(icon, 16.0).tint(if is_skipped {
                                MUTED_SKIP
                            } else {
                                TEXT_PRIMARY
                            }));

                            // Bounded vertical column: Title + 1-line Thai hint
                            ui.allocate_ui_with_layout(
                                egui::vec2(text_col_w, 34.0),
                                egui::Layout::top_down(egui::Align::Min),
                                |ui| {
                                    ui.set_width(text_col_w);
                                    ui.spacing_mut().item_spacing.y = 1.0;
                                    ui.add(
                                        egui::Label::new(
                                            egui::RichText::new(step.label())
                                                .size(13.0)
                                                .strong()
                                                .color(if is_skipped {
                                                    MUTED_SKIP
                                                } else {
                                                    TEXT_PRIMARY
                                                }),
                                        )
                                        .truncate(),
                                    );
                                    ui.add(
                                        egui::Label::new(
                                            egui::RichText::new(hint).size(11.0).color(
                                                if is_skipped {
                                                    MUTED_SKIP.gamma_multiply(0.85)
                                                } else {
                                                    TEXT_MUTED
                                                },
                                            ),
                                        )
                                        .truncate(),
                                    );
                                },
                            );

                            // Right-aligned color-coded 3-way segmented pill selector (L->R: ข้าม | ตรวจก่อน | อัตโนมัติ)
                            egui::Frame::NONE
                                .fill(BACKDROP)
                                .stroke(egui::Stroke::new(1.0, BORDER))
                                .corner_radius(egui::CornerRadius::same(7))
                                .inner_margin(egui::Margin::same(2))
                                .show(ui, |ui| {
                                    ui.horizontal(|ui| {
                                        ui.spacing_mut().item_spacing.x = 2.0;
                                        let policy = self.recipe.policy(step);
                                        for choice in Policy::ALL {
                                            let selected = *policy == choice;
                                            let (fill, stroke_col, text_col) =
                                                policy_colors(choice);
                                            let btn = egui::Button::new(
                                                egui::RichText::new(policy_short_label(choice))
                                                    .size(11.5)
                                                    .color(if selected {
                                                        text_col
                                                    } else {
                                                        TEXT_MUTED
                                                    }),
                                            )
                                            .fill(if selected {
                                                fill
                                            } else {
                                                egui::Color32::TRANSPARENT
                                            })
                                            .stroke(if selected {
                                                egui::Stroke::new(1.0, stroke_col)
                                            } else {
                                                egui::Stroke::NONE
                                            })
                                            .corner_radius(egui::CornerRadius::same(5))
                                            .min_size(egui::vec2(62.0, 24.0));
                                            if ui
                                                .add(btn)
                                                .accessible_name(format!(
                                                    "{} · {}",
                                                    step.label(),
                                                    choice.label()
                                                ))
                                                .clicked()
                                            {
                                                *policy = choice;
                                            }
                                        }
                                    });
                                });
                        });
                    });
            });
        }
    }

    fn pages(&mut self, ui: &mut egui::Ui, pages: &[ProjectPage]) {
        let card_inner_w = (ui.available_width() - 24.0).max(200.0);

        // Card 1: ขอบเขตหน้า
        card_frame().show(ui, |ui| {
            ui.set_width(card_inner_w);
            ui.spacing_mut().item_spacing.y = 8.0;
            ui.horizontal(|ui| {
                ui.label(
                    egui::RichText::new("ขอบเขตหน้า")
                        .size(13.0)
                        .strong()
                        .color(TEXT_PRIMARY),
                );
                ui.label(
                    egui::RichText::new("· เลือกว่าจะรันชุดขั้นตอนนี้กับหน้าใดบ้าง")
                        .size(11.5)
                        .color(TEXT_MUTED),
                );
            });
            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 8.0;
                let pill_w = ((card_inner_w - 16.0) / 3.0).max(84.0);
                for (scope, caption) in [
                    (Scope::All, "ทั้งเรื่อง"),
                    (Scope::Current, "หน้านี้"),
                    (Scope::Selected, "เลือกเอง"),
                ] {
                    let active = self.scope == scope;
                    let btn = egui::Button::new(
                        egui::RichText::new(caption)
                            .size(12.5)
                            .color(if active { PRIMARY_BLUE } else { TEXT_PRIMARY }),
                    )
                    .fill(if active { BLUE_TINT } else { BACKDROP })
                    .stroke(egui::Stroke::new(
                        1.0,
                        if active { PRIMARY_BLUE } else { BORDER },
                    ))
                    .corner_radius(egui::CornerRadius::same(7))
                    .min_size(egui::vec2(pill_w, 30.0));
                    if ui.add(btn).clicked() {
                        self.scope = scope;
                    }
                }
            });
        });

        // Card 2: รายการหน้า
        card_frame().show(ui, |ui| {
            ui.set_width(card_inner_w);
            ui.spacing_mut().item_spacing.y = 8.0;
            ui.horizontal(|ui| {
                ui.label(
                    egui::RichText::new("รายการหน้า")
                        .size(13.0)
                        .strong()
                        .color(TEXT_PRIMARY),
                );
                egui::Frame::NONE
                    .fill(BLUE_TINT)
                    .stroke(egui::Stroke::new(1.0, PRIMARY_BLUE.gamma_multiply(0.45)))
                    .corner_radius(egui::CornerRadius::same(10))
                    .inner_margin(egui::Margin::symmetric(8, 2))
                    .show(ui, |ui| {
                        ui.label(
                            egui::RichText::new(format!(
                                "เลือกแล้ว {} / {} หน้า",
                                self.selected.len(),
                                pages.len()
                            ))
                            .size(11.0)
                            .strong()
                            .color(PRIMARY_BLUE),
                        );
                    });

                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    ui.spacing_mut().item_spacing.x = 6.0;
                    ui.add_enabled_ui(self.scope == Scope::Selected, |ui| {
                        let clear_btn = egui::Button::new(
                            egui::RichText::new("ล้างที่เลือก").size(11.5).color(TEXT_MUTED),
                        )
                        .fill(BACKDROP)
                        .stroke(egui::Stroke::new(1.0, BORDER))
                        .corner_radius(egui::CornerRadius::same(6));
                        if ui.add(clear_btn).clicked() {
                            self.selected.clear();
                        }
                        let all_btn = egui::Button::new(
                            egui::RichText::new("เลือกทั้งหมด")
                                .size(11.5)
                                .color(TEXT_PRIMARY),
                        )
                        .fill(BACKDROP)
                        .stroke(egui::Stroke::new(1.0, BORDER))
                        .corner_radius(egui::CornerRadius::same(6));
                        if ui.add(all_btn).clicked() {
                            self.selected = pages.iter().map(|page| page.id).collect();
                        }
                    });
                });
            });

            if self.scope != Scope::Selected {
                ui.label(
                    egui::RichText::new(
                        "เลือกขอบเขต \"เลือกเอง\" ด้านบนเพื่อติ๊กเลือกรายหน้า",
                    )
                    .size(11.5)
                    .color(TEXT_MUTED),
                );
            }

            ui.add_enabled_ui(self.scope == Scope::Selected, |ui| {
                page_grid(ui, pages, &mut self.selected);
            });
        });
    }

    fn advanced(&mut self, ui: &mut egui::Ui) {
        let card_inner_w = (ui.available_width() - 24.0).max(200.0);

        // Card 1: ลำดับการเดินงาน
        card_frame().show(ui, |ui| {
            ui.set_width(card_inner_w);
            ui.spacing_mut().item_spacing.y = 8.0;
            ui.label(
                egui::RichText::new("ลำดับการเดินงาน")
                    .size(13.0)
                    .strong()
                    .color(TEXT_PRIMARY),
            );
            let col_w = ((card_inner_w - 8.0) * 0.5).max(120.0);
            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 8.0;
                for (choice, title, desc) in [
                    (
                        Traversal::ByStage,
                        "ทีละขั้นทั้งเรื่อง (ByStage)",
                        "ทำทีละขั้นให้ครบทุกหน้าก่อนเริ่มขั้นถัดไป เหมาะสำหรับตรวจงานเป็นช่วง",
                    ),
                    (
                        Traversal::ByPage,
                        "ทีละหน้าจนจบ (ByPage)",
                        "ทำครบทุกขั้นในแต่ละหน้าให้จบก่อนข้ามหน้าถัดไป เหมาะสำหรับดูผลทีละหน้า",
                    ),
                ] {
                    let active = self.recipe.traversal == choice;
                    let resp = egui::Frame::NONE
                        .fill(if active { BLUE_TINT } else { BACKDROP })
                        .stroke(egui::Stroke::new(
                            1.0,
                            if active { PRIMARY_BLUE } else { BORDER },
                        ))
                        .corner_radius(egui::CornerRadius::same(7))
                        .inner_margin(egui::Margin::symmetric(10, 8))
                        .show(ui, |ui| {
                            ui.set_min_width((col_w - 22.0).max(100.0));
                            ui.set_max_width((col_w - 22.0).max(100.0));
                            ui.spacing_mut().item_spacing.y = 3.0;
                            ui.horizontal(|ui| {
                                let dot_color = if active { PRIMARY_BLUE } else { BORDER };
                                let (dot_rect, _) =
                                    ui.allocate_exact_size(egui::vec2(10.0, 10.0), egui::Sense::hover());
                                ui.painter().circle(
                                    dot_rect.center(),
                                    4.0,
                                    if active { PRIMARY_BLUE } else { egui::Color32::TRANSPARENT },
                                    egui::Stroke::new(1.5, dot_color),
                                );
                                ui.label(
                                    egui::RichText::new(title)
                                        .size(12.0)
                                        .strong()
                                        .color(if active { PRIMARY_BLUE } else { TEXT_PRIMARY }),
                                );
                            });
                            ui.label(egui::RichText::new(desc).size(11.0).color(TEXT_MUTED));
                        })
                        .response
                        .interact(egui::Sense::click());
                    if resp.clicked() {
                        self.recipe.traversal = choice;
                    }
                }
            });
        });

        // Card 2: ตัวอ่านและการส่งภาพ
        card_frame().show(ui, |ui| {
            ui.set_width(card_inner_w);
            ui.spacing_mut().item_spacing.y = 8.0;
            ui.label(
                egui::RichText::new("ตัวอ่านและการส่งภาพ")
                    .size(13.0)
                    .strong()
                    .color(TEXT_PRIMARY),
            );

            ui.horizontal(|ui| {
                let reader_lbl = ui.label(
                    egui::RichText::new("ตัวอ่านต้นฉบับ (OCR)")
                        .size(12.0)
                        .color(TEXT_PRIMARY),
                );
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    ui.scope(|ui| {
                        let visuals = ui.visuals_mut();
                        visuals.widgets.inactive.bg_fill = INPUT_BG;
                        visuals.widgets.inactive.weak_bg_fill = INPUT_BG;
                        visuals.widgets.inactive.bg_stroke = egui::Stroke::new(1.0, INPUT_BORDER);
                        visuals.widgets.hovered.bg_fill = CARD_HOVER;
                        visuals.widgets.hovered.weak_bg_fill = CARD_HOVER;
                        visuals.widgets.hovered.bg_stroke = egui::Stroke::new(1.0, PRIMARY_BLUE);
                        visuals.widgets.open.bg_fill = INPUT_BG;
                        visuals.widgets.open.weak_bg_fill = INPUT_BG;
                        visuals.widgets.open.bg_stroke = egui::Stroke::new(1.0, PRIMARY_BLUE);
                        egui::ComboBox::from_id_salt("guided-reader")
                            .width(240.0)
                            .selected_text(self.recipe.reader.label())
                            .show_ui(ui, |ui| {
                                for choice in Reader::ALL {
                                    ui.selectable_value(
                                        &mut self.recipe.reader,
                                        choice,
                                        choice.label(),
                                    );
                                }
                            })
                            .response
                            .labelled_by(reader_lbl.id);
                    });
                });
            });

            let google_reader = self.recipe.reader == Reader::Google;
            ui.add_enabled_ui(google_reader, |ui| {
                ui.vertical(|ui| {
                    ui.spacing_mut().item_spacing.y = 2.0;
                    ui.checkbox(
                        &mut self.recipe.read_overview,
                        egui::RichText::new("แนบภาพเต็มหน้าตอนอ่านด้วย Google")
                            .size(12.0)
                            .color(if google_reader {
                                TEXT_PRIMARY
                            } else {
                                MUTED_SKIP
                            }),
                    );
                    ui.horizontal(|ui| {
                        ui.add_space(22.0);
                        ui.label(
                            egui::RichText::new(
                                "ส่งภาพเต็มหน้าประกอบการอ่านเมื่อใช้ตัวอ่าน Google เพื่อให้จับบริบทแม่นยำขึ้น",
                            )
                            .size(11.0)
                            .color(TEXT_MUTED),
                        );
                    });
                });
            });

            ui.vertical(|ui| {
                ui.spacing_mut().item_spacing.y = 2.0;
                ui.checkbox(
                    &mut self.recipe.translate_page_image,
                    egui::RichText::new("แนบภาพต้นฉบับเต็มหน้าตอนแปลภาษา")
                        .size(12.0)
                        .color(TEXT_PRIMARY),
                );
                ui.horizontal(|ui| {
                    ui.add_space(22.0);
                    ui.label(
                        egui::RichText::new(
                            "ส่งภาพทั้งหน้าให้ AI ดูฉากและสีหน้าตัวละครเพื่อให้คำแปลเป็นธรรมชาติมากขึ้น",
                        )
                        .size(11.0)
                        .color(TEXT_MUTED),
                    );
                });
            });
        });

        // Card 3: การบันทึกชุดขั้นตอน
        card_frame().show(ui, |ui| {
            ui.set_width(card_inner_w);
            ui.spacing_mut().item_spacing.y = 6.0;
            ui.label(
                egui::RichText::new("การบันทึกชุดขั้นตอน")
                    .size(13.0)
                    .strong()
                    .color(TEXT_PRIMARY),
            );

            ui.vertical(|ui| {
                ui.spacing_mut().item_spacing.y = 2.0;
                ui.checkbox(
                    &mut self.remember,
                    egui::RichText::new("จำชุดขั้นตอนนี้ไว้กับโปรเจกต์")
                        .size(12.0)
                        .color(TEXT_PRIMARY),
                );
                ui.horizontal(|ui| {
                    ui.add_space(22.0);
                    ui.label(
                        egui::RichText::new("เก็บชุดขั้นตอนนี้ไว้ในไฟล์ .mzk เมื่อบันทึกโปรเจกต์")
                            .size(11.0)
                            .color(TEXT_MUTED),
                    );
                });
            });

            ui.vertical(|ui| {
                ui.spacing_mut().item_spacing.y = 2.0;
                ui.checkbox(
                    &mut self.machine_default,
                    egui::RichText::new("ตั้งเป็นค่าเริ่มต้นของเครื่อง")
                        .size(12.0)
                        .color(TEXT_PRIMARY),
                );
                ui.horizontal(|ui| {
                    ui.add_space(22.0);
                    ui.label(
                        egui::RichText::new("ใช้เป็นชุดขั้นตอนตั้งต้นสำหรับโปรเจกต์ใหม่ทุกเรื่องบนเครื่องนี้")
                            .size(11.0)
                            .color(TEXT_MUTED),
                    );
                });
            });
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{document, project};
    use image::RgbaImage;
    use std::time::{Duration, Instant};

    fn open_page(editor: &mut Editor, ctx: &egui::Context, index: usize) -> document::Result<()> {
        let page = &editor.pages[index];
        let id = page.id;
        let artwork = project::load_page(page, None)?;
        editor.show_page(ctx, id, artwork);
        Ok(())
    }

    #[test]
    fn guided_scope_and_recipe_survive_setup_and_save() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let png = dir.path().join("chapter.png");
        RgbaImage::new(300, 200).save(&png)?;
        for _ in 0..3 {
            editor.pages.push(ProjectPage::import(&png)?);
        }
        open_page(&mut editor, &ctx, 1)?;
        let ids: Vec<_> = editor.pages.iter().map(|page| page.id).collect();
        assert_eq!(editor.guided_pages(), ids);
        editor.guided.scope = Scope::Current;
        assert_eq!(editor.guided_pages(), [ids[1]]);
        let recipe = Recipe {
            clean: Policy::Review,
            reader: Reader::Japanese,
            traversal: Traversal::ByPage,
            ..Default::default()
        };
        let mut skipped = recipe;
        for step in Step::ALL {
            *skipped.policy(step) = Policy::Skip;
        }
        assert!(!skipped.has_work());
        editor.machine_workflow = Recipe {
            detect: Policy::Skip,
            ..Default::default()
        };
        editor.apply_guided_setup(Setup {
            recipe,
            panel: Panel::Advanced,
            scope: Scope::Selected,
            selected: HashSet::from([ids[2], ids[0]]),
            remember: true,
            machine_default: false,
        });
        assert_eq!(editor.guided_pages(), [ids[0], ids[2]]);
        let path = dir.path().join("guided.mzk");
        let saved = project::save_new(
            &path,
            &editor.pages,
            (editor.reader, &editor.story, editor.project_workflow),
            None,
        )?;
        let (pages, opened) = project::open(&path)?;
        editor.guided.transient = Some(Recipe::default());
        assert_eq!(editor.guided_recipe(), recipe);
        assert_eq!(opened.recipe, Some(recipe));
        let copy = dir.path().join("guide-copy.mzk");
        project::save_new(&copy, &pages, editor.reader, Some(&opened))?;
        assert_eq!(project::open(&copy)?.1.recipe, Some(recipe));
        project::save(saved, &pages, (editor.reader, &editor.story, None))?;
        assert!(project::open(&path)?.1.recipe.is_none());
        assert!(
            project::save(
                opened,
                &pages,
                (editor.reader, &editor.story, Some(skipped))
            )
            .is_err()
        );
        editor.clear_document();
        assert_eq!(editor.guided_recipe(), editor.machine_workflow);
        Ok(())
    }

    #[test]
    fn guided_fit_uses_original_scope_preserves_edits_and_undoes_on_the_target_page()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let png = dir.path().join("fit.png");
        RgbaImage::new(300, 200).save(&png)?;
        let frame = |y| {
            let mut frame = Lettering::at(300, 200, 20, y);
            frame.width = 180;
            frame.height = 48;
            frame.size = 40;
            frame.text = "สักสองหรือสามเดือนก่อนมั้ง?".into();
            frame
        };
        for _ in 0..2 {
            let mut page = ProjectPage::import(&png)?;
            page.lettering.extend([frame(12), frame(75)]);
            editor.pages.push(page);
        }
        let id = editor.pages[0].id;
        let excluded = editor.pages[1].lettering.clone();
        editor.launch_guided_step(&ctx, Step::Fit, &[id]);
        editor.pages[0].lettering[1].size = 23;
        open_page(&mut editor, &ctx, 1)?;
        let deadline = Instant::now() + Duration::from_secs(15);
        while editor.guided_fit_running() {
            assert!(Instant::now() < deadline, "guided Fit did not finish");
            editor.poll_guided_fit();
            std::thread::sleep(Duration::from_millis(5));
        }
        assert!(editor.pages[0].lettering[0].size < 40);
        assert_eq!(editor.pages[0].lettering[1].size, 23);
        assert_eq!(editor.lettering, excluded);
        open_page(&mut editor, &ctx, 0)?;
        editor.undo();
        assert_eq!(editor.lettering[0].size, 40);
        assert_eq!(editor.lettering[1].size, 23);
        Ok(())
    }

    #[test]
    fn guided_modals_render_all_tabs_and_page_picker_cleanly() -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let png = dir.path().join("page.png");
        RgbaImage::new(200, 200).save(&png)?;
        for _ in 0..3 {
            editor.pages.push(ProjectPage::import(&png)?);
        }
        open_page(&mut editor, &ctx, 0)?;

        // Render setup modal across all three tabs
        editor.open_guided_setup();
        for panel in [Panel::Steps, Panel::Pages, Panel::Advanced] {
            if let Some(setup) = &mut editor.guided.setup {
                setup.panel = panel;
                setup.scope = Scope::Selected;
                setup.selected.insert(editor.pages[0].id);
            }
            let mut out = ctx.run_ui(egui::RawInput::default(), |ui| {
                editor.guided_dialogs(ui.ctx());
            });
            out.textures_delta.clear();
            assert!(editor.guided.setup.is_some());
        }

        // Render standalone page picker modal
        editor.guided.setup = None;
        editor.guided.picking = Some(HashSet::from([editor.pages[0].id, editor.pages[2].id]));
        let mut out = ctx.run_ui(egui::RawInput::default(), |ui| {
            editor.guided_dialogs(ui.ctx());
        });
        out.textures_delta.clear();
        assert!(editor.guided.picking.is_some());
        Ok(())
    }

    fn drive_workflow(ctx: &egui::Context, editor: &mut Editor, until: impl Fn(&Run) -> bool) {
        let deadline = Instant::now() + Duration::from_secs(12);
        while !until(editor.guided.run.as_ref().unwrap()) {
            assert!(
                Instant::now() < deadline,
                "guided run stalled: {}",
                editor.status
            );
            editor.poll_batch_detection(ctx);
            editor.poll_ocr_batch(ctx);
            editor.poll_clean_batch(ctx);
            editor.poll_translation_batch(ctx);
            editor.poll_guided_fit();
            editor.poll_workflow_run(ctx);
            std::thread::sleep(Duration::from_millis(5));
        }
    }

    #[test]
    fn workflow_pause_keeps_original_scope_and_by_stage_prepares_both_reviews()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let png = dir.path().join("guide.png");
        RgbaImage::new(300, 200).save(&png)?;
        let add_page = || -> document::Result<ProjectPage> {
            let mut page = ProjectPage::import(&png)?;
            let mut frame = Lettering::at(300, 200, 20, 20);
            frame.width = 180;
            frame.height = 48;
            frame.size = 40;
            frame.text = "สักสองหรือสามเดือนก่อนมั้ง?".into();
            page.lettering.push(frame);
            Ok(page)
        };
        for _ in 0..2 {
            editor.pages.push(add_page()?);
        }
        let first = editor.pages[0].id;
        let second = editor.pages[1].id;
        editor.machine_workflow = Recipe {
            detect: Policy::Skip,
            read: Policy::Skip,
            translate: Policy::Skip,
            clean: Policy::Skip,
            fit: Policy::Review,
            traversal: Traversal::ByStage,
            ..Recipe::default()
        };
        editor.start_workflow_run(&ctx);
        editor.poll_workflow_run(&ctx);
        assert!(editor.guided_fit_running());
        editor.pause_workflow_run();
        drive_workflow(&ctx, &mut editor, |run| {
            run.paused && run.jobs[0].state == Outcome::Waiting
        });
        assert_eq!(editor.pages[0].lettering[0].size, 40);
        editor.pages.push(add_page()?);
        let excluded = editor.pages[2].id;
        open_page(&mut editor, &ctx, 2)?;
        editor.resume_workflow_run(&ctx, false);
        drive_workflow(&ctx, &mut editor, |run| {
            run.active == Some(0) && run.deferred.len() == 1
        });
        let run = editor.guided.run.as_ref().unwrap();
        assert_eq!(
            run.jobs.iter().map(|job| job.page).collect::<Vec<_>>(),
            [first, second]
        );
        assert!(run.jobs.iter().all(|job| job.state == Outcome::Review));
        assert_eq!(editor.pages[0].lettering[0].size, 40);
        editor.accept_workflow_fit();
        drive_workflow(&ctx, &mut editor, |run| {
            run.active == Some(1) && run.jobs[0].state == Outcome::Applied
        });
        assert!(editor.pages[0].lettering[0].size < 40);
        editor.skip_workflow_job(&ctx, false);
        drive_workflow(&ctx, &mut editor, |run| run.complete);
        assert_eq!(
            editor.guided.run.as_ref().unwrap().jobs[1].state,
            Outcome::Skipped
        );
        assert_eq!(editor.pages[1].lettering[0].size, 40);
        assert_eq!(editor.current_page(), Some(excluded));
        assert_eq!(editor.lettering[0].size, 40);
        open_page(&mut editor, &ctx, 0)?;
        editor.undo();
        assert_eq!(editor.lettering[0].size, 40);
        assert_eq!(
            editor.guided.run.as_ref().unwrap().jobs[0].state,
            Outcome::Applied
        );
        Ok(())
    }

    #[test]
    fn workflow_translation_review_gates_retry_and_rejects_obsolete_draft() -> document::Result<()>
    {
        use crate::google::tests::{mock_key, replay_client, server};
        use serde_json::{Value, json};
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let png = dir.path().join("chapter.png");
        RgbaImage::new(250, 200).save(&png)?;
        let mut regions = Vec::new();
        for (index, source) in ["First page", "Second page"].into_iter().enumerate() {
            editor.pages.push(ProjectPage::import(&png)?);
            open_page(&mut editor, &ctx, index)?;
            editor.add_region([20, 20, 140, 75]);
            editor.regions[0].source = source.into();
            regions.push(editor.regions[0].id);
        }
        let first = regions[0];
        let second = regions[1];
        let validate = |headers: &str, body: &[u8], id: Uuid| {
            mock_key(headers);
            let request: Value = serde_json::from_slice(body).unwrap();
            let input: Value = serde_json::from_str(request["input"].as_str().unwrap()).unwrap();
            assert_eq!(input["frames"][0]["id"], id.to_string());
            assert_eq!(input["frames"].as_array().unwrap().len(), 1);
        };
        let reply = |id: Uuid, value: &str| {
            let text = json!({"translations":[{"id":id,"text":value}],"memory":{"summary":value,"terms":[]}}).to_string();
            (200, json!({"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":text}]}]}).to_string())
        };
        let (base, handle) = server(vec![
            Box::new(move |headers, body| {
                validate(headers, body, first);
                reply(first, "คำแปลหน้าแรก")
            }),
            Box::new(move |headers, body| {
                validate(headers, body, second);
                (403, r#"{"error":"fixture failure"}"#.into())
            }),
            Box::new(move |headers, body| {
                validate(headers, body, second);
                reply(second, "คำแปลหน้าสอง")
            }),
        ])?;
        let recipe = Recipe {
            detect: Policy::Skip,
            read: Policy::Skip,
            translate: Policy::Review,
            clean: Policy::Skip,
            fit: Policy::Skip,
            ..Recipe::default()
        };
        let pages: Vec<_> = editor
            .pages
            .iter()
            .map(|page| (page.id, page.name.clone()))
            .collect();
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        editor.install_workflow_run(
            &ctx,
            recipe,
            pages.clone(),
            workflow::plan(&pages, recipe)?,
            None,
            Some((prefs, replay_client(&base)?)),
        );
        drive_workflow(&ctx, &mut editor, |run| {
            run.jobs[0].state == Outcome::Review
        });
        assert_eq!(
            editor.guided.run.as_ref().unwrap().jobs[1].state,
            Outcome::Waiting
        );
        assert!(editor.pages[0].lettering.is_empty());
        editor.accept_workflow_translation();
        drive_workflow(&ctx, &mut editor, |run| {
            matches!(run.jobs[1].state, Outcome::Failed(_))
        });
        assert_eq!(editor.pages[0].lettering[0].text, "คำแปลหน้าแรก");
        editor.resume_workflow_run(&ctx, true);
        drive_workflow(&ctx, &mut editor, |run| {
            run.jobs[1].state == Outcome::Review
        });
        editor.regions[0].source = "Edited after review".into();
        editor.accept_workflow_translation();
        drive_workflow(&ctx, &mut editor, |run| run.complete);
        handle.join().unwrap();
        let run = editor.guided.run.as_ref().unwrap();
        assert_eq!(run.jobs[0].state, Outcome::Applied);
        assert_eq!(run.jobs[1].state, Outcome::Stale);
        assert!(editor.lettering.is_empty());
        assert_eq!(editor.regions[0].source, "Edited after review");
        assert_eq!(
            editor.workflow_ready_pages(),
            Some(HashSet::from([pages[0].0]))
        );
        open_page(&mut editor, &ctx, 0)?;
        editor.undo();
        assert_eq!(editor.workflow_ready_pages(), Some(HashSet::new()));
        editor.redo();
        assert_eq!(
            editor.workflow_ready_pages(),
            Some(HashSet::from([pages[0].0]))
        );
        // Ending a partially finished round must not turn unresolved jobs into approved skips.
        editor.guided.run.as_mut().unwrap().jobs[0].state = Outcome::Waiting;
        editor.skip_workflow_job(&ctx, true);
        assert_eq!(editor.workflow_ready_pages(), Some(HashSet::new()));
        Ok(())
    }

    #[test]
    fn workflow_issue_review_focuses_source_and_survives_reopen_without_bypassing_overflow()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let image = dir.path().join("page.png");
        RgbaImage::new(250, 200).save(&image)?;
        let cache = dir.path().join("workflow-cache");
        editor.guided.cache_root = Some(cache.clone());
        editor.pages.push(ProjectPage::import(&image)?);
        editor.pages.push(ProjectPage::import(&image)?);
        open_page(&mut editor, &ctx, 0)?;
        editor.add_region([10, 10, 110, 70]);
        let region = editor.regions[0].id;
        let first = editor.pages[0].id;
        let second = editor.pages[1].id;
        let mut long = Lettering::at(250, 200, 10, 10);
        long.text = "ข้อความล้น".repeat(15);
        long.width = 14;
        long.height = 14;
        editor.pages[1].lettering.push(long.clone());
        editor.remember_edits();
        let recipe = Recipe {
            detect: Policy::Skip,
            read: Policy::Automatic,
            translate: Policy::Automatic,
            clean: Policy::Skip,
            fit: Policy::Skip,
            ..Default::default()
        };
        let pages: Vec<_> = editor
            .pages
            .iter()
            .map(|page| (page.id, page.name.clone()))
            .collect();
        let mut jobs = workflow::plan(&pages, recipe)?;
        for job in &mut jobs {
            job.state = Outcome::Applied;
        }
        editor.install_workflow_run(&ctx, recipe, pages, jobs, None, None);
        editor.guided.run.as_mut().unwrap().complete = true;
        let path = dir.path().join("issues.mzk");
        editor.project = Some(project::save_new(
            &path,
            &editor.pages,
            Reader::Local,
            None,
        )?);

        editor.guided.issues_open = true;
        editor.refresh_issues();
        assert_eq!(editor.guided.issues.len(), 2);
        assert!(!editor.workflow_ready_pages().unwrap().contains(&first));
        editor.reveal_issue(&ctx);
        assert_eq!(editor.selected_region, Some(region));
        let issue = editor.guided.issues[0].clone();
        editor.mark_workflow_issue_reviewed(&ctx, &issue);
        assert!(editor.workflow_ready_pages().unwrap().contains(&first));
        assert_eq!(editor.guided.issues[0].page, second);
        assert_eq!(editor.guided.pending_issue.as_ref().unwrap().page, second);

        let reopened = reopen_into(&ctx, &path, &cache)?;
        assert!(reopened.workflow_ready_pages().unwrap().contains(&first));
        assert_eq!(reopened.workflow_issues().len(), 1);
        assert_eq!(reopened.workflow_issues()[0].page, second);
        let mut renderer = crate::document::TextRenderer::new();
        let cancel = AtomicBool::new(false);
        assert_eq!(
            crate::export::first_overflow(&reopened.pages, &mut renderer, &cancel)?,
            Some((1, 0))
        );
        Ok(())
    }

    #[test]
    fn workflow_reviewed_source_requeues_only_downstream_no_input_jobs() -> document::Result<()> {
        use crate::google::tests::{mock_key, replay_client, server};
        use serde_json::{Value, json};
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let image = dir.path().join("page.png");
        RgbaImage::new(300, 220).save(&image)?;
        for _ in 0..2 {
            editor.pages.push(ProjectPage::import(&image)?);
        }
        open_page(&mut editor, &ctx, 0)?;
        editor.add_region([15, 15, 180, 100]);
        let source = editor.regions[0].id;
        let second = editor.pages[1].id;
        let mut kept = Lettering::at(300, 220, 15, 15);
        kept.text = "คำแปลรับแล้ว".into();
        kept.source = "Existing".into();
        editor.pages[1].lettering.push(kept.clone());
        editor.remember_edits();

        let (request, received) = std::sync::mpsc::channel();
        let (base, handle) = server(vec![Box::new(move |headers, body| {
            mock_key(headers);
            let value: Value = serde_json::from_slice(body).unwrap();
            let input: Value = serde_json::from_str(value["input"].as_str().unwrap()).unwrap();
            assert_eq!(input["frames"].as_array().unwrap().len(), 1);
            assert_eq!(input["frames"][0]["id"], source.to_string());
            assert_eq!(input["frames"][0]["source"], "Newly typed source");
            request.send(()).unwrap();
            let text = json!({"translations":[{"id":source,"text":"คำแปลใหม่"}]}).to_string();
            (200,json!({"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":text}]}]}).to_string())
        })])?;
        let recipe = Recipe {
            detect: Policy::Skip,
            read: Policy::Automatic,
            translate: Policy::Automatic,
            clean: Policy::Skip,
            fit: Policy::Automatic,
            ..Default::default()
        };
        let pages: Vec<_> = editor
            .pages
            .iter()
            .map(|page| (page.id, page.name.clone()))
            .collect();
        let mut jobs = workflow::plan(&pages, recipe)?;
        for job in &mut jobs {
            job.state = if job.page == second {
                Outcome::Applied
            } else {
                Outcome::NoInput
            };
        }
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        editor.install_workflow_run(
            &ctx,
            recipe,
            pages,
            jobs,
            None,
            Some((prefs, replay_client(&base)?)),
        );
        editor.guided.run.as_mut().unwrap().complete = true;
        editor.refresh_issues();
        let issue = editor.guided.issues[0].clone();
        editor.regions[0].source = "Newly typed source".into();
        editor.mark_workflow_issue_reviewed(&ctx, &issue);
        let run = editor.guided.run.as_ref().unwrap();
        assert!(run.paused && !run.complete);
        assert_eq!(
            run.jobs
                .iter()
                .filter(|job| job.state == Outcome::Waiting)
                .map(|job| job.step)
                .collect::<Vec<_>>(),
            [Step::Translate, Step::Fit]
        );
        editor.poll_workflow_run(&ctx);
        editor.poll_translation_batch(&ctx);
        assert!(received.try_recv().is_err());
        assert!(!editor.translation_batch.running());

        editor.resume_workflow_run(&ctx, false);
        drive_workflow(&ctx, &mut editor, |run| run.complete);
        received.recv_timeout(Duration::from_secs(1))?;
        handle.join().unwrap();
        assert_eq!(editor.lettering[0].text, "คำแปลใหม่");
        assert_eq!(editor.pages[1].lettering, [kept]);
        assert!(
            editor
                .guided
                .run
                .as_ref()
                .unwrap()
                .jobs
                .iter()
                .all(|job| !matches!(job.state, Outcome::Waiting | Outcome::Stale))
        );
        Ok(())
    }

    fn reopen_into(
        ctx: &egui::Context,
        path: &std::path::Path,
        cache_root: &std::path::Path,
    ) -> document::Result<Editor> {
        let mut reopened = Editor::new(ctx);
        reopened.guided.cache_root = Some(cache_root.to_path_buf());
        let (pages, saved) = project::open(path)?;
        let first = pages
            .first()
            .map(|page| project::load_page(page, Some(&saved)))
            .transpose()?;
        reopened.accept_opened(
            ctx,
            crate::Opened::Project {
                pages,
                saved,
                first,
                recovery_slot: None,
            },
        );
        Ok(reopened)
    }

    #[test]
    fn workflow_reopen_restores_deferred_reviews_and_rejects_stale_or_corrupt_cache()
    -> document::Result<()> {
        let ctx = egui::Context::default();
        let dir = tempfile::tempdir()?;
        let cache_dir = dir.path().join("cache");
        let png = dir.path().join("guide.png");
        RgbaImage::new(300, 200).save(&png)?;
        let add_page = || -> document::Result<ProjectPage> {
            let mut page = ProjectPage::import(&png)?;
            let mut frame = Lettering::at(300, 200, 20, 20);
            frame.width = 180;
            frame.height = 48;
            frame.size = 40;
            frame.text = "สักสองหรือสามเดือนก่อนมั้ง?".into();
            page.lettering.push(frame);
            Ok(page)
        };
        let mut editor = Editor::new(&ctx);
        editor.guided.cache_root = Some(cache_dir.clone());
        editor.pages.push(add_page()?);
        editor.pages.push(add_page()?);
        let project_path = dir.path().join("chapter.mzk");
        let saved = project::save_new(
            &project_path,
            &editor.pages,
            (editor.reader, &editor.story, editor.project_workflow),
            None,
        )?;
        let project_id = saved.id();
        editor.project = Some(saved);
        editor.machine_workflow = Recipe {
            detect: Policy::Skip,
            read: Policy::Skip,
            translate: Policy::Skip,
            clean: Policy::Skip,
            fit: Policy::Review,
            traversal: Traversal::ByStage,
            ..Recipe::default()
        };
        editor.start_workflow_run(&ctx);
        drive_workflow(&ctx, &mut editor, |run| {
            run.active == Some(0) && run.deferred.len() == 1
        });
        assert!(editor.pages[0].lettering[0].size == 40);

        // Reopen into a clean Editor and verify paused state + both reviews restored.
        let mut reopened = reopen_into(&ctx, &project_path, &cache_dir)?;
        let run = reopened.guided.run.as_ref().expect("restored run");
        assert!(run.paused);
        assert_eq!(run.active, Some(0));
        assert_eq!(run.deferred.len(), 1);
        assert_eq!(run.jobs[0].state, Outcome::Review);
        assert_eq!(run.jobs[1].state, Outcome::Review);
        let page0 = reopened.pages[0].id;
        let page1 = reopened.pages[1].id;
        reopened.accept_workflow_fit();
        reopened.poll_workflow_run(&ctx);
        assert!(reopened.page_lettering(page0).unwrap()[0].size < 40);
        // Paused after accepting first review; explicit Continue restores the deferred second review.
        reopened.resume_workflow_run(&ctx, false);
        drive_workflow(&ctx, &mut reopened, |run| run.active == Some(1));
        assert_eq!(
            reopened.guided.run.as_ref().unwrap().jobs[1].state,
            Outcome::Review
        );
        reopened.accept_workflow_fit();
        drive_workflow(&ctx, &mut reopened, |run| run.complete);
        assert!(reopened.page_lettering(page1).unwrap()[0].size < 40);

        // Verify stale draft rejection when saved page lettering changes before reopen.
        let mut stale_editor = Editor::new(&ctx);
        stale_editor.guided.cache_root = Some(cache_dir.clone());
        stale_editor.pages.push(add_page()?);
        stale_editor.pages.push(add_page()?);
        let stale_path = dir.path().join("stale.mzk");
        let stale_saved = project::save_new(
            &stale_path,
            &stale_editor.pages,
            (stale_editor.reader, &stale_editor.story, None),
            None,
        )?;
        stale_editor.project = Some(stale_saved.clone());
        stale_editor.machine_workflow = editor.machine_workflow;
        stale_editor.start_workflow_run(&ctx);
        drive_workflow(&ctx, &mut stale_editor, |run| {
            run.active == Some(0) && run.deferred.len() == 1
        });
        // Modify page 0 lettering and save without refreshing the draft -> page 0 draft becomes stale.
        let mut modified_pages = stale_editor.pages.clone();
        modified_pages[0].lettering[0].text = "แก้คำแปลหลังเซฟ".into();
        project::save(
            stale_saved,
            &modified_pages,
            (stale_editor.reader, &stale_editor.story, None),
        )?;
        let stale_reopened = reopen_into(&ctx, &stale_path, &cache_dir)?;
        let stale_run = stale_reopened
            .guided
            .run
            .as_ref()
            .expect("restored stale run");
        assert_eq!(stale_run.jobs[0].state, Outcome::Stale);
        assert_eq!(stale_run.jobs[1].state, Outcome::Review);
        assert_eq!(stale_run.active, Some(1));

        // Verify corrupt run.json preserves the opened project and accepted edits safely.
        let corrupt_file = cache_dir
            .join(project_id.simple().to_string())
            .join("run.json");
        std::fs::write(&corrupt_file, b"{corrupt json")?;
        let after_corrupt = reopen_into(&ctx, &project_path, &cache_dir)?;
        assert!(after_corrupt.guided.run.is_none());
        assert_eq!(after_corrupt.pages.len(), 2);
        assert!(after_corrupt.status.contains("อ่านไม่ได้"));
        Ok(())
    }

    #[test]
    fn workflow_reopen_keeps_cloud_paused_until_explicit_resume() -> document::Result<()> {
        use crate::google::tests::{mock_key, replay_client, server};
        use serde_json::{Value, json};
        let ctx = egui::Context::default();
        let dir = tempfile::tempdir()?;
        let cache_dir = dir.path().join("cache");
        let png = dir.path().join("chapter.png");
        RgbaImage::new(250, 200).save(&png)?;
        let mut editor = Editor::new(&ctx);
        editor.guided.cache_root = Some(cache_dir.clone());
        let mut regions = Vec::new();
        for (index, source) in ["First page", "Second page"].into_iter().enumerate() {
            editor.pages.push(ProjectPage::import(&png)?);
            open_page(&mut editor, &ctx, index)?;
            editor.add_region([20, 20, 140, 75]);
            editor.regions[0].source = source.into();
            regions.push(editor.regions[0].id);
        }
        editor.remember_edits();
        let project_path = dir.path().join("cloud-resume.mzk");
        let saved = project::save_new(
            &project_path,
            &editor.pages,
            (editor.reader, &editor.story, None),
            None,
        )?;
        editor.project = Some(saved.clone());

        let first = regions[0];
        let second = regions[1];
        let validate = |headers: &str, body: &[u8], id: Uuid| {
            mock_key(headers);
            let request: Value = serde_json::from_slice(body).unwrap();
            let input: Value = serde_json::from_str(request["input"].as_str().unwrap()).unwrap();
            assert_eq!(input["frames"][0]["id"], id.to_string());
        };
        let reply = |id: Uuid, value: &str| {
            let text = json!({"translations":[{"id":id,"text":value}],"memory":{"summary":value,"terms":[]}}).to_string();
            (200, json!({"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":text}]}]}).to_string())
        };
        let (base, handle) = server(vec![
            Box::new(move |headers, body| {
                validate(headers, body, first);
                reply(first, "คำแปลหน้าแรก")
            }),
            Box::new(move |headers, body| {
                validate(headers, body, second);
                reply(second, "คำแปลหน้าสอง")
            }),
        ])?;
        let recipe = Recipe {
            detect: Policy::Skip,
            read: Policy::Skip,
            translate: Policy::Review,
            clean: Policy::Skip,
            fit: Policy::Skip,
            ..Recipe::default()
        };
        let pages: Vec<_> = editor
            .pages
            .iter()
            .map(|page| (page.id, page.name.clone()))
            .collect();
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        editor.install_workflow_run(
            &ctx,
            recipe,
            pages.clone(),
            workflow::plan(&pages, recipe)?,
            None,
            Some((prefs.clone(), replay_client(&base)?)),
        );
        drive_workflow(&ctx, &mut editor, |run| {
            run.jobs[0].state == Outcome::Review
        });

        // Reopen into a fresh Editor; verify ZERO cloud calls happen automatically.
        let mut reopened = reopen_into(&ctx, &project_path, &cache_dir)?;
        for _ in 0..5 {
            reopened.poll_translation_batch(&ctx);
            reopened.poll_workflow_run(&ctx);
        }
        {
            let run = reopened.guided.run.as_ref().expect("restored cloud run");
            assert!(run.paused);
            assert!(run.translation.is_none());
            assert_eq!(run.active, Some(0));
            assert_eq!(run.jobs[0].state, Outcome::Review);
            assert_eq!(run.jobs[1].state, Outcome::Waiting);
        }
        let page0 = reopened.pages[0].id;
        let page1 = reopened.pages[1].id;
        // Accept page 0 translation review while paused; page 1 must NOT start until explicit resume.
        reopened.accept_workflow_translation();
        for _ in 0..5 {
            reopened.poll_translation_batch(&ctx);
            reopened.poll_workflow_run(&ctx);
        }
        assert_eq!(
            reopened.page_lettering(page0).unwrap()[0].text,
            "คำแปลหน้าแรก"
        );
        assert_eq!(
            reopened.guided.run.as_ref().unwrap().jobs[0].state,
            Outcome::Applied
        );
        assert_eq!(
            reopened.guided.run.as_ref().unwrap().jobs[1].state,
            Outcome::Waiting
        );
        // Explicitly attach replay connection and resume -> page 1 runs and completes.
        reopened.guided.run.as_mut().unwrap().translation = Some((prefs, replay_client(&base)?));
        reopened.resume_workflow_run(&ctx, false);
        drive_workflow(&ctx, &mut reopened, |run| {
            run.jobs[1].state == Outcome::Review
        });
        reopened.accept_workflow_translation();
        drive_workflow(&ctx, &mut reopened, |run| run.complete);
        handle.join().unwrap();
        assert_eq!(
            reopened.page_lettering(page1).unwrap()[0].text,
            "คำแปลหน้าสอง"
        );
        Ok(())
    }

    #[test]
    fn workflow_cache_rejects_corrupt_blob_and_preserves_accepted_edits() -> document::Result<()> {
        let ctx = egui::Context::default();
        let dir = tempfile::tempdir()?;
        let cache_dir = dir.path().join("cache");
        let png = dir.path().join("ocr.png");
        RgbaImage::new(200, 150).save(&png)?;
        let mut editor = Editor::new(&ctx);
        editor.guided.cache_root = Some(cache_dir.clone());
        editor.pages.push(ProjectPage::import(&png)?);
        open_page(&mut editor, &ctx, 0)?;
        editor.add_region([10, 10, 100, 40]);
        let mut accepted = Lettering::at(200, 150, 10, 60);
        accepted.text = "คำแปลที่รับไว้แล้ว".into();
        editor.lettering.push(accepted);
        editor.remember_edits();
        let project_path = dir.path().join("blob-check.mzk");
        let saved = project::save_new(
            &project_path,
            &editor.pages,
            (editor.reader, &editor.story, None),
            None,
        )?;
        let cache = Cache::for_project(&cache_dir, saved.id());
        let preview_blob = cache.put_rgba_png(&RgbaImage::new(16, 16))?;
        let page = &editor.pages[0];
        let region = page.regions[0].clone();
        let recipe = Recipe {
            detect: Policy::Skip,
            read: Policy::Review,
            translate: Policy::Skip,
            clean: Policy::Skip,
            fit: Policy::Skip,
            ..Recipe::default()
        };
        let pages = vec![(page.id, page.name.clone())];
        let snapshot = RunSnapshot {
            version: workflow_cache::VERSION,
            project_id: saved.id(),
            recipe,
            pages: pages.clone(),
            artwork: HashMap::from([(page.id, page.artwork_identity())]),
            jobs: vec![JobSnapshot {
                page: page.id,
                label: page.name.clone(),
                step: Step::Read,
                state: JobState::Review,
            }],
            active: Some(0),
            complete: false,
            ended: false,
            owner_notes: String::new(),
            owner_glossary: String::new(),
            owner_accumulate: true,
            predecessors: HashMap::new(),
            updated: Vec::new(),
            translation_before: Vec::new(),
            read_prefs: None,
            translation_prefs: None,
            drafts: vec![DraftEntry {
                index: 0,
                payload: DraftPayload::Read(workflow_cache::ReadDraft {
                    reader: Reader::Local,
                    automatic: false,
                    items: vec![workflow_cache::ReadItemDraft {
                        page: page.id,
                        region,
                        label: page.name.clone(),
                        draft_edited: false,
                        state: workflow_cache::ReadItemState::Review {
                            text: "ARE YOU AWAKE?".into(),
                            language: "en".into(),
                            preview_blob: preview_blob.clone(),
                        },
                    }],
                    review: 0,
                }),
            }],
            reviewed: Vec::new(),
        };
        cache.save(&snapshot)?;

        // Tamper with the blob on disk so SHA-256 verification fails.
        let blob_path = cache_dir
            .join(saved.id().simple().to_string())
            .join(format!("{preview_blob}.blob"));
        std::fs::write(&blob_path, b"tampered png bytes")?;

        let reopened = reopen_into(&ctx, &project_path, &cache_dir)?;
        assert_eq!(reopened.pages[0].lettering[0].text, "คำแปลที่รับไว้แล้ว");
        let run = reopened.guided.run.as_ref().expect("run remains paused");
        assert!(run.paused);
        assert_eq!(run.jobs[0].state, Outcome::Waiting);
        assert!(reopened.status.contains("เสียหาย"));
        Ok(())
    }

    #[test]
    fn workflow_translation_separates_no_input_from_preflight_failure_and_retries()
    -> document::Result<()> {
        use crate::google::tests::{mock_key, replay_client, server};
        use serde_json::{Value, json};
        let ctx = egui::Context::default();
        let dir = tempfile::tempdir()?;
        let png = dir.path().join("preflight.png");
        RgbaImage::new(250, 200).save(&png)?;
        let mut editor = Editor::new(&ctx);
        editor.guided.cache_root = Some(dir.path().join("cache"));

        // Page 0: genuinely empty (no source regions -> NoInput).
        editor.pages.push(ProjectPage::import(&png)?);
        // Page 1: 512 existing lettering boxes + 1 unread source region -> preflight failure (box limit).
        let mut full_page = ProjectPage::import(&png)?;
        for index in 0..document::MAX_LETTERING_PER_PAGE {
            let mut frame = Lettering::at(250, 200, (index % 200) as u32, (index % 150) as u32);
            frame.text = format!("box {index}");
            full_page.lettering.push(frame);
        }
        editor.pages.push(full_page);
        open_page(&mut editor, &ctx, 1)?;
        editor.add_region([20, 20, 140, 75]);
        editor.regions[0].source = "Needs room".into();
        let full_region_id = editor.regions[0].id;
        editor.remember_edits();

        // Page 2: one oversized source + existing translation exceeding 20,000 UTF-16 units -> preflight failure.
        editor.pages.push(ProjectPage::import(&png)?);
        open_page(&mut editor, &ctx, 2)?;
        editor.add_region([20, 20, 140, 75]);
        editor.regions[0].source = "a".repeat(18_000);
        editor.select_region(editor.regions[0].id, false);
        editor.add_linked_lettering();
        editor.lettering[0].text = "b".repeat(3_000);
        // Add a second writable region so Page scope has work to translate and runs chunking.
        editor.add_region([20, 100, 140, 75]);
        editor.regions[1].source = "Second frame".into();
        editor.remember_edits();

        let (base, handle) = server(vec![Box::new(move |headers, body| {
            mock_key(headers);
            let request: Value = serde_json::from_slice(body).unwrap();
            let input: Value = serde_json::from_str(request["input"].as_str().unwrap()).unwrap();
            assert_eq!(input["frames"][0]["id"], full_region_id.to_string());
            let text = json!({
                "translations": [{"id": full_region_id, "text": "แปลหลังเพิ่มพื้นที่"}],
                "memory": {"summary": "สรุป", "terms": []}
            })
            .to_string();
            (
                200,
                json!({"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":text}]}]}).to_string(),
            )
        })])?;
        let recipe = Recipe {
            detect: Policy::Skip,
            read: Policy::Skip,
            translate: Policy::Automatic,
            clean: Policy::Skip,
            fit: Policy::Skip,
            ..Recipe::default()
        };
        let pages: Vec<_> = editor
            .pages
            .iter()
            .map(|page| (page.id, page.name.clone()))
            .collect();
        let mut prefs = Preferences::default();
        prefs.model = "gemini-3.8-flash".into();
        editor.install_workflow_run(
            &ctx,
            recipe,
            pages.clone(),
            workflow::plan(&pages, recipe)?,
            None,
            Some((prefs, replay_client(&base)?)),
        );

        // Page 0 must be NoInput, and Page 1 must fail preflight (NOT NoInput).
        drive_workflow(&ctx, &mut editor, |run| {
            run.active == Some(1) && matches!(run.jobs[1].state, Outcome::Failed(_))
        });
        assert_eq!(
            editor.guided.run.as_ref().unwrap().jobs[0].state,
            Outcome::NoInput
        );
        assert!(matches!(
            &editor.guided.run.as_ref().unwrap().jobs[1].state,
            Outcome::Failed(message) if message.contains("เกินพื้นที่")
        ));

        // Free one lettering box on Page 1 and Retry -> succeeds and advances to Page 2 preflight failure.
        editor.pages[1].lettering.pop();
        editor.resume_workflow_run(&ctx, true);
        drive_workflow(&ctx, &mut editor, |run| {
            run.active == Some(2) && matches!(run.jobs[2].state, Outcome::Failed(_))
        });
        assert_eq!(
            editor.guided.run.as_ref().unwrap().jobs[1].state,
            Outcome::Applied
        );
        assert!(
            editor.pages[1]
                .lettering
                .iter()
                .any(|frame| frame.text == "แปลหลังเพิ่มพื้นที่")
        );
        assert!(matches!(
            &editor.guided.run.as_ref().unwrap().jobs[2].state,
            Outcome::Failed(message) if message.contains("20,000")
        ));

        // Skip the oversized Page 2 failure -> run finishes cleanly.
        editor.skip_workflow_job(&ctx, false);
        drive_workflow(&ctx, &mut editor, |run| run.complete);
        handle.join().unwrap();
        assert_eq!(
            editor.guided.run.as_ref().unwrap().jobs[2].state,
            Outcome::Skipped
        );
        Ok(())
    }
}
