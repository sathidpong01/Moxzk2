use crate::{
    Editor, Lettering, ObjectChange, ObjectSelection, ProjectPage, background, batch,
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
        if let Some(selected) = batch::choose_pages(
            ctx,
            "เลือกหน้าที่จะทำ",
            "ใช้",
            &self.pages,
            &mut self.guided.picking,
        ) {
            self.guided.scope = Scope::Selected;
            self.guided.selected = selected;
        }
        let Some(mut setup) = self.guided.setup.take() else {
            return;
        };
        let mut apply = false;
        let mut cancel = false;
        let modal = egui::Modal::new(egui::Id::unique("guided-setup")).show(ctx, |ui| {
            ui.set_width(636.0_f32.min((ctx.content_rect().width() - 64.0).max(280.0)));
            ui.heading("ปรับขั้นตอน");
            ui.horizontal(|ui| {
                let count = scoped_pages(
                    setup.scope,
                    &setup.selected,
                    &self.pages,
                    self.current_page(),
                )
                .len();
                ui.label(format!("{} · {count} หน้า", setup.scope.label()));
                for (panel, caption) in [
                    (Panel::Steps, "ขั้นตอน"),
                    (Panel::Pages, "เลือกหน้า…"),
                    (Panel::Advanced, "ตัวเลือกขั้นสูง"),
                ] {
                    ui.selectable_value(&mut setup.panel, panel, caption);
                }
            });
            let pane = 286.0_f32.min((ctx.content_rect().height() - 155.0).max(110.0));
            egui::ScrollArea::vertical()
                .min_scrolled_height(pane)
                .max_height(pane)
                .show(ui, |ui| match setup.panel {
                    Panel::Steps => setup.steps(ui),
                    Panel::Pages => setup.pages(ui, &self.pages),
                    Panel::Advanced => setup.advanced(ui),
                });
            let enabled = setup.recipe.has_work()
                && !scoped_pages(
                    setup.scope,
                    &setup.selected,
                    &self.pages,
                    self.current_page(),
                )
                .is_empty();
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                apply = ui
                    .add_enabled(
                        enabled,
                        egui::Button::new(
                            egui::RichText::new("ใช้ขั้นตอนนี้").color(egui::Color32::WHITE),
                        )
                        .fill(egui::Color32::from_rgb(78, 161, 255)),
                    )
                    .clicked();
                cancel = ui.button("ยกเลิก").clicked();
            });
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

impl Setup {
    fn steps(&mut self, ui: &mut egui::Ui) {
        egui::Grid::new("guided-step-policies")
            .min_col_width(170.0)
            .spacing([12.0, 6.0])
            .show(ui, |ui| {
                for step in Step::ALL {
                    let label = ui.label(step.label());
                    let policy = self.recipe.policy(step);
                    egui::ComboBox::from_id_salt(step.label())
                        .width(202.0)
                        .selected_text(policy.label())
                        .show_ui(ui, |ui| {
                            for choice in Policy::ALL {
                                ui.selectable_value(policy, choice, choice.label());
                            }
                        })
                        .response
                        .labelled_by(label.id);
                    ui.end_row();
                }
            });
    }

    fn pages(&mut self, ui: &mut egui::Ui, pages: &[ProjectPage]) {
        ui.horizontal(|ui| {
            for scope in [Scope::All, Scope::Current, Scope::Selected] {
                ui.selectable_value(&mut self.scope, scope, scope.label());
            }
        });
        ui.add_enabled_ui(self.scope == Scope::Selected, |ui| {
            ui.horizontal(|ui| {
                if ui.button("เลือกทุกหน้า").clicked() {
                    self.selected = pages.iter().map(|page| page.id).collect();
                }
                if ui.button("ล้างที่เลือก").clicked() {
                    self.selected.clear();
                }
            });
            for (index, page) in pages.iter().enumerate() {
                let mut selected = self.selected.contains(&page.id);
                if ui
                    .checkbox(&mut selected, format!("{} · {}", index + 1, page.name))
                    .changed()
                {
                    if selected {
                        self.selected.insert(page.id);
                    } else {
                        self.selected.remove(&page.id);
                    }
                }
            }
        });
    }

    fn advanced(&mut self, ui: &mut egui::Ui) {
        egui::Grid::new("guided-advanced")
            .min_col_width(170.0)
            .spacing([12.0, 6.0])
            .show(ui, |ui| {
                let reader = ui.label("อ่านต้นฉบับด้วย");
                egui::ComboBox::from_id_salt("guided-reader")
                    .width(240.0)
                    .selected_text(self.recipe.reader.label())
                    .show_ui(ui, |ui| {
                        for choice in Reader::ALL {
                            ui.selectable_value(&mut self.recipe.reader, choice, choice.label());
                        }
                    })
                    .response
                    .labelled_by(reader.id);
                ui.end_row();
                let image = ui.label("ภาพที่แนบตอนแปล");
                let image_choice = if self.recipe.translate_page_image {
                    "ภาพต้นฉบับเต็มหน้า"
                } else {
                    "ไม่แนบภาพ"
                };
                egui::ComboBox::from_id_salt("guided-image")
                    .width(240.0)
                    .selected_text(image_choice)
                    .show_ui(ui, |ui| {
                        ui.selectable_value(
                            &mut self.recipe.translate_page_image,
                            false,
                            "ไม่แนบภาพ",
                        );
                        ui.selectable_value(
                            &mut self.recipe.translate_page_image,
                            true,
                            "ภาพต้นฉบับเต็มหน้า",
                        );
                    })
                    .response
                    .labelled_by(image.id);
                ui.end_row();
                let traversal = ui.label("ลำดับการทำงาน");
                egui::ComboBox::from_id_salt("guided-traversal")
                    .width(240.0)
                    .selected_text(self.recipe.traversal.label())
                    .show_ui(ui, |ui| {
                        for choice in [Traversal::ByStage, Traversal::ByPage] {
                            ui.selectable_value(&mut self.recipe.traversal, choice, choice.label());
                        }
                    })
                    .response
                    .labelled_by(traversal.id);
                ui.end_row();
            });
        ui.add_enabled(
            self.recipe.reader == Reader::Google,
            egui::Checkbox::new(
                &mut self.recipe.read_overview,
                "แนบภาพเต็มหน้าตอนอ่านด้วย Google",
            ),
        );
        ui.checkbox(&mut self.remember, "จำชุดขั้นตอนกับโปรเจกต์");
        ui.checkbox(&mut self.machine_default, "ใช้ชุดขั้นตอนนี้เป็นค่าเริ่มต้นของเครื่อง");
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
}
