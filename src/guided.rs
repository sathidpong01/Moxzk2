use crate::{
    Editor, Lettering, ObjectChange, ObjectSelection, ProjectPage, background, batch,
    icons::{self, Icon},
    ocr::Reader,
    take_result,
    workflow::{Policy, Recipe, Step, Traversal},
    workflow_runner::WorkflowRun,
};
use eframe::egui;
use std::{
    collections::HashSet,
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

#[derive(Default)]
pub(super) struct Guided {
    scope: Scope,
    selected: HashSet<Uuid>,
    picking: Option<HashSet<Uuid>>,
    setup: Option<Setup>,
    transient: Option<Recipe>,
    fit: Option<batch::Active<FitResult>>,
    run: Option<WorkflowRun>,
    active_stage: Option<usize>,
}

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
            && self.ocr.is_none()
            && self.detection.is_none()
    }

    pub(super) fn guided_modal(&self) -> bool {
        self.guided.picking.is_some() || self.guided.setup.is_some()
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

        // Sync active WorkflowRun stage completion when batch finishes
        if !self.batch_running()
            && let Some(active_idx) = self.guided.active_stage.take()
            && let Some(run) = &mut self.guided.run
        {
            if !run.is_stopped() {
                run.complete_stage(active_idx, false);
                self.dispatch_next_workflow_stage(ui.ctx());
            }
        }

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
                        ui.add_enabled_ui(has_pages && available, |ui| {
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
                                        available,
                                        "ตัวเลือกงาน · ปรับขั้นตอน",
                                    );
                                    if options_btn.clicked() {
                                        self.open_guided_setup();
                                    }

                                    // GuidedPrimary (blue primary button)
                                    let run_active = self
                                        .guided
                                        .run
                                        .as_ref()
                                        .is_some_and(|run| run.is_running());
                                    let (primary_label, primary_fill, primary_enabled) =
                                        if running || run_active {
                                            ("หยุด", egui::Color32::from_rgb(198, 78, 78), true)
                                        } else if missing_google.is_some() {
                                            ("ตั้งค่า Google", accent, available)
                                        } else if let Some(run) =
                                            self.guided.run.as_ref().filter(|r| !r.is_finished())
                                        {
                                            (
                                                run.primary_label(),
                                                accent,
                                                available && !pages.is_empty(),
                                            )
                                        } else {
                                            (
                                                "เริ่มงาน",
                                                accent,
                                                available && !pages.is_empty() && recipe.has_work(),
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
                                        if running || run_active {
                                            if let Some(run) = &mut self.guided.run {
                                                run.stop();
                                            }
                                            self.guided.active_stage = None;
                                            self.stop_all_batches();
                                        } else if missing_google.is_some() {
                                            self.open_unified_settings(
                                                crate::settings_ui::SettingsTab::GoogleAi,
                                            );
                                        } else {
                                            let needs_new_run = self
                                                .guided
                                                .run
                                                .as_ref()
                                                .is_none_or(|run| run.is_finished());
                                            if needs_new_run {
                                                self.guided.run = Some(WorkflowRun::start(
                                                    pages.clone(),
                                                    recipe,
                                                ));
                                            } else if let Some(run) = &mut self.guided.run {
                                                if run.is_stopped() {
                                                    run.continue_run();
                                                } else if run.has_failed() {
                                                    run.retry_failed();
                                                }
                                            }
                                            self.dispatch_next_workflow_stage(ui.ctx());
                                        }
                                    }

                                    // GuidedSingleStep ("ทำขั้นเดียว ▾")
                                    ui.add_enabled_ui(available && !pages.is_empty(), |ui| {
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
                    } else if let Some(run) = &self.guided.run {
                        let color = if running || run.is_running() {
                            accent
                        } else {
                            muted
                        };
                        ui.label(
                            egui::RichText::new(run.progress_summary())
                                .color(color)
                                .size(12.0),
                        );
                    } else if running {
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

    fn dispatch_next_workflow_stage(&mut self, ctx: &egui::Context) {
        if !self.guided_available() {
            return;
        }
        let next = self
            .guided
            .run
            .as_ref()
            .and_then(|run| run.next_actionable());
        let Some((index, page_id, step, _policy)) = next else {
            return;
        };
        if let Some(run) = &mut self.guided.run {
            run.mark_running(index);
        }
        self.guided.active_stage = Some(index);
        self.launch_guided_step(ctx, step, &[page_id]);
    }

    fn launch_guided_step(&mut self, ctx: &egui::Context, step: Step, pages: &[Uuid]) {
        if !self.guided_available() || pages.is_empty() {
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
        let pages: Vec<_> = self
            .pages
            .iter()
            .filter(|page| chosen.contains(&page.id))
            .map(|page| (page.id, page.lettering.clone()))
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
            self.message("หยุดจัดข้อความแล้ว", false);
            return;
        }
        match result {
            Ok(pages) => {
                let count = self.apply_guided_fit(pages);
                self.message(format!("จัดขนาดข้อความแล้ว {count} กล่อง"), false);
            }
            Err(error) => self.message(format!("จัดข้อความไม่ได้ · {error}"), true),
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
}
