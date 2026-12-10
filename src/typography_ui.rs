use super::{Editor, ViewTool, egui};
use crate::document::{
    DEFAULT_LINE_SPACING, DEFAULT_OUTLINE_SLIDER_MAX, Lettering, MAX_FONT, MAX_LINE_SPACING,
    MAX_OUTLINE, MIN_FONT, MIN_LINE_SPACING, TextAlignment, TypographyChange, round_hundredths,
};
use egui::{Color32, Id, Key, Order, Pos2, Rect, Response, RichText, Ui, Vec2, vec2};
use uuid::Uuid;

#[derive(Default)]
struct FontSearchState {
    query: String,
    open: bool,
    highlighted: usize,
    editing: bool,
}

impl FontSearchState {
    fn reset(&mut self, common: Option<&str>) {
        self.query = common.unwrap_or_default().to_owned();
        self.open = false;
        self.highlighted = 0;
        self.editing = false;
    }

    fn sync_if_idle(&mut self, common: Option<&str>) {
        if !self.editing {
            self.query = common.unwrap_or_default().to_owned();
        }
    }
}

#[derive(Default)]
struct NumericDraft {
    text: String,
    editing: bool,
}

impl NumericDraft {
    fn sync_u32(&mut self, value: Option<u32>, force: bool) {
        if force || !self.editing {
            self.text = value.map(|v| v.to_string()).unwrap_or_default();
            if force {
                self.editing = false;
            }
        }
    }

    fn sync_f32(&mut self, value: Option<f32>, force: bool) {
        if force || !self.editing {
            self.text = value.map(format_number).unwrap_or_default();
            if force {
                self.editing = false;
            }
        }
    }
}

pub(super) struct TypographyUi {
    installed_fonts: Vec<String>,
    targets: Vec<Uuid>,
    inspector_font: FontSearchState,
    floating_font: FontSearchState,
    size_draft: NumericDraft,
    floating_size_draft: NumericDraft,
    outline_draft: NumericDraft,
    outline_slider_max: f32,
    spacing_draft: NumericDraft,
    floating_size: Vec2,
    floating_rect: Option<Rect>,
}

impl TypographyUi {
    pub fn new(installed_fonts: Vec<String>) -> Self {
        Self {
            installed_fonts,
            targets: Vec::new(),
            inspector_font: FontSearchState::default(),
            floating_font: FontSearchState::default(),
            size_draft: NumericDraft::default(),
            floating_size_draft: NumericDraft::default(),
            outline_draft: NumericDraft::default(),
            outline_slider_max: DEFAULT_OUTLINE_SLIDER_MAX,
            spacing_draft: NumericDraft::default(),
            floating_size: vec2(520.0, 36.0),
            floating_rect: None,
        }
    }

    pub fn close_floating_popup(&mut self) {
        self.floating_font.open = false;
        self.floating_font.editing = false;
        self.floating_rect = None;
    }

    #[cfg(test)]
    pub fn floating_rect(&self) -> Option<Rect> {
        self.floating_rect
    }

    pub fn reset_page(&mut self) {
        self.targets.clear();
        self.inspector_font.reset(None);
        self.floating_font.reset(None);
        self.size_draft.sync_u32(None, true);
        self.floating_size_draft.sync_u32(None, true);
        self.outline_draft.sync_f32(None, true);
        self.outline_slider_max = DEFAULT_OUTLINE_SLIDER_MAX;
        self.spacing_draft.sync_f32(None, true);
        self.floating_rect = None;
    }

    pub fn sync(&mut self, frames: &[&Lettering]) {
        let ids: Vec<Uuid> = frames.iter().map(|frame| frame.id).collect();
        let same_targets = self.targets == ids;
        for frame in frames {
            if !frame.font_family.trim().is_empty()
                && !self.installed_fonts.iter().any(|f| f == &frame.font_family)
            {
                self.installed_fonts.push(frame.font_family.clone());
            }
        }
        let summary = TypographySummary::from_frames(frames);
        let outline_range = DEFAULT_OUTLINE_SLIDER_MAX.max(summary.max_outline);
        self.outline_slider_max = if same_targets {
            self.outline_slider_max.max(outline_range)
        } else {
            outline_range
        };
        if !same_targets {
            self.inspector_font.reset(summary.font_family.as_deref());
            self.floating_font.reset(summary.font_family.as_deref());
            self.size_draft.sync_u32(summary.size, true);
            self.floating_size_draft.sync_u32(summary.size, true);
            self.outline_draft.sync_f32(summary.outline, true);
            self.spacing_draft.sync_f32(summary.line_spacing, true);
            self.targets = ids;
        } else {
            self.inspector_font
                .sync_if_idle(summary.font_family.as_deref());
            self.floating_font
                .sync_if_idle(summary.font_family.as_deref());
            self.size_draft.sync_u32(summary.size, false);
            self.floating_size_draft.sync_u32(summary.size, false);
            self.outline_draft.sync_f32(summary.outline, false);
            self.spacing_draft.sync_f32(summary.line_spacing, false);
        }
    }

    #[cfg(test)]
    pub fn outline_slider_max(&self) -> f32 {
        self.outline_slider_max
    }

    #[cfg(test)]
    pub fn font_query(&self) -> &str {
        &self.inspector_font.query
    }

    #[cfg(test)]
    pub fn installed_fonts(&self) -> &[String] {
        &self.installed_fonts
    }
}

pub(super) struct TypographySummary {
    pub count: usize,
    pub font_family: Option<String>,
    pub size: Option<u32>,
    pub line_spacing: Option<f32>,
    pub outline: Option<f32>,
    pub max_outline: f32,
    pub bold: Option<bool>,
    pub italic: Option<bool>,
    pub underline: Option<bool>,
    pub alignment: Option<TextAlignment>,
    pub all_bold: bool,
    pub all_italic: bool,
    pub all_underline: bool,
    pub primary_size: u32,
    pub primary_outline: f32,
    pub primary_line_spacing: f32,
}

impl TypographySummary {
    pub fn from_frames(frames: &[&Lettering]) -> Self {
        let Some(first) = frames.first() else {
            return Self {
                count: 0,
                font_family: None,
                size: None,
                line_spacing: None,
                outline: None,
                max_outline: 0.0,
                bold: Some(false),
                italic: Some(false),
                underline: Some(false),
                alignment: None,
                all_bold: false,
                all_italic: false,
                all_underline: false,
                primary_size: 32,
                primary_outline: 0.0,
                primary_line_spacing: DEFAULT_LINE_SPACING,
            };
        };
        let font_family = frames
            .iter()
            .all(|f| f.font_family == first.font_family)
            .then(|| first.font_family.clone());
        let size = frames
            .iter()
            .all(|f| f.size == first.size)
            .then_some(first.size);
        let line_spacing = frames
            .iter()
            .all(|f| (f.line_spacing - first.line_spacing).abs() < 0.005)
            .then_some(first.line_spacing);
        let outline = frames
            .iter()
            .all(|f| (f.outline - first.outline).abs() < 0.005)
            .then_some(first.outline);
        let max_outline = frames.iter().map(|f| f.outline).fold(0.0_f32, f32::max);
        let bold = frames
            .iter()
            .all(|f| f.bold == first.bold)
            .then_some(first.bold);
        let italic = frames
            .iter()
            .all(|f| f.italic == first.italic)
            .then_some(first.italic);
        let underline = frames
            .iter()
            .all(|f| f.underline == first.underline)
            .then_some(first.underline);
        let alignment = frames
            .iter()
            .all(|f| f.alignment == first.alignment)
            .then_some(first.alignment);
        Self {
            count: frames.len(),
            font_family,
            size,
            line_spacing,
            outline,
            max_outline,
            bold,
            italic,
            underline,
            alignment,
            all_bold: frames.iter().all(|f| f.bold),
            all_italic: frames.iter().all(|f| f.italic),
            all_underline: frames.iter().all(|f| f.underline),
            primary_size: first.size,
            primary_outline: first.outline,
            primary_line_spacing: first.line_spacing,
        }
    }
}

pub(super) fn format_number(value: f32) -> String {
    let rounded = round_hundredths(value);
    if (rounded - rounded.round()).abs() < 0.005 {
        format!("{}", rounded.round() as i64)
    } else if ((rounded * 10.0) - (rounded * 10.0).round()).abs() < 0.05 {
        format!("{rounded:.1}")
    } else {
        format!("{rounded:.2}")
    }
}

fn filter_fonts(installed: &[String], query: &str, editing: bool) -> Vec<String> {
    let needle = query.trim().to_lowercase();
    if !editing || needle.is_empty() {
        return installed.to_vec();
    }
    installed
        .iter()
        .filter(|name| name.to_lowercase().contains(&needle))
        .cloned()
        .collect()
}

fn format_toggle_button(
    ui: &mut Ui,
    state: Option<bool>,
    label: impl Into<egui::WidgetText>,
    name: &str,
) -> Response {
    let selected = state == Some(true);
    let mut button = egui::Button::new(label)
        .min_size(vec2(28.0, 26.0))
        .selected(selected);
    if state.is_none() {
        button = button.stroke(egui::Stroke::new(1.0, Color32::from_rgb(132, 165, 224)));
    }
    ui.add(button).accessible_name(name).on_hover_text(name)
}

fn align_toggle_button(
    ui: &mut Ui,
    active: bool,
    image: egui::ImageSource<'static>,
    name: &str,
) -> Response {
    let icon = egui::Image::new(image).fit_to_exact_size(vec2(15.0, 15.0));
    ui.add(
        egui::Button::image(icon)
            .min_size(vec2(28.0, 26.0))
            .selected(active),
    )
    .accessible_name(name)
    .on_hover_text(name)
}

impl Editor {
    pub(super) fn selected_lettering_refs(&self) -> Vec<&Lettering> {
        let mut refs = Vec::new();
        if let Some(primary) = self.active_lettering_id()
            && let Some(index) = self.lettering_index(primary)
        {
            refs.push(&self.lettering[index]);
        }
        for frame in &self.lettering {
            if self.selected.contains(&frame.id)
                && !refs.iter().any(|existing| existing.id == frame.id)
            {
                refs.push(frame);
            }
        }
        refs
    }

    fn active_lettering_id(&self) -> Option<Uuid> {
        self.selected.iter().copied().next()
    }

    fn selected_lettering_snapshot(&self) -> Vec<(usize, Lettering)> {
        self.lettering
            .iter()
            .enumerate()
            .filter(|(_, frame)| self.selected.contains(&frame.id))
            .map(|(index, frame)| (index, frame.clone()))
            .collect()
    }

    pub(super) fn apply_typography_now(&mut self, change: TypographyChange) -> usize {
        if self.selected.is_empty() || !change.is_valid() {
            return 0;
        }
        self.end_edit();
        let before = self.selected_lettering_snapshot();
        let mut changed = 0;
        for frame in &mut self.lettering {
            if self.selected.contains(&frame.id) && change.apply(frame) {
                changed += 1;
            }
        }
        if changed > 0 {
            self.record_frame_changes(before);
        }
        changed
    }

    pub(super) fn apply_typography_live(&mut self, change: TypographyChange) -> usize {
        if self.selected.is_empty() || !change.is_valid() {
            return 0;
        }
        if !matches!(self.pending_edit, Some(super::PendingEdit::Typography(_))) {
            self.end_edit();
            let before = self.selected_lettering_snapshot();
            self.pending_edit = Some(super::PendingEdit::Typography(before));
        }
        let mut changed = 0;
        for frame in &mut self.lettering {
            if self.selected.contains(&frame.id) && change.apply(frame) {
                changed += 1;
            }
        }
        if changed > 0 {
            self.relayout = true;
        }
        changed
    }

    pub(super) fn inspector_typography(&mut self, ui: &mut Ui) {
        let frames: Vec<Lettering> = self
            .selected_lettering_refs()
            .into_iter()
            .cloned()
            .collect();
        let refs: Vec<&Lettering> = frames.iter().collect();
        self.typography.sync(&refs);
        let summary = TypographySummary::from_frames(&refs);
        if summary.count == 0 {
            return;
        }

        ui.add_space(10.0);
        ui.label(RichText::new("รูปแบบข้อความ").strong());
        if summary.count > 1 {
            ui.small("หลายค่าแสดงเป็นช่องว่างหรือขีด");
        }

        // Row 1: Font search + Font size spinner
        ui.horizontal(|ui| {
            let font_width = (ui.available_width() - 96.0).max(90.0);
            if let Some(family) = self.font_search_box(
                ui,
                false,
                "inspector-font-search",
                "ค้นหาฟอนต์",
                font_width,
                300.0,
                summary.font_family.as_deref(),
                summary.count > 1,
            ) {
                self.apply_typography_now(TypographyChange {
                    font_family: Some(family),
                    ..TypographyChange::default()
                });
            }
            if let Some((next_size, commit)) = self.font_size_stepper(
                ui,
                false,
                "inspector-font-size",
                "ขนาดตัวอักษร",
                summary.size,
                summary.primary_size,
            ) {
                self.apply_typography_live(TypographyChange {
                    size: Some(next_size),
                    ..TypographyChange::default()
                });
                if commit {
                    self.end_edit();
                }
            }
        });

        ui.add_space(4.0);
        // Row 2: Align Left / Center / Right + B / I / U
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = 3.0;
            if align_toggle_button(
                ui,
                summary.alignment == Some(TextAlignment::Left),
                egui::include_image!("../assets/align-left.svg"),
                "ชิดซ้าย",
            )
            .clicked()
            {
                self.apply_typography_now(TypographyChange {
                    alignment: Some(TextAlignment::Left),
                    ..TypographyChange::default()
                });
            }
            if align_toggle_button(
                ui,
                summary.alignment == Some(TextAlignment::Center),
                egui::include_image!("../assets/align-center.svg"),
                "กึ่งกลาง",
            )
            .clicked()
            {
                self.apply_typography_now(TypographyChange {
                    alignment: Some(TextAlignment::Center),
                    ..TypographyChange::default()
                });
            }
            if align_toggle_button(
                ui,
                summary.alignment == Some(TextAlignment::Right),
                egui::include_image!("../assets/align-right.svg"),
                "ชิดขวา",
            )
            .clicked()
            {
                self.apply_typography_now(TypographyChange {
                    alignment: Some(TextAlignment::Right),
                    ..TypographyChange::default()
                });
            }
            ui.separator();
            if format_toggle_button(ui, summary.bold, RichText::new("B").strong(), "ตัวหนา")
                .clicked()
            {
                self.apply_typography_now(TypographyChange {
                    bold: Some(!summary.all_bold),
                    ..TypographyChange::default()
                });
            }
            if format_toggle_button(ui, summary.italic, RichText::new("I").italics(), "ตัวเอียง")
                .clicked()
            {
                self.apply_typography_now(TypographyChange {
                    italic: Some(!summary.all_italic),
                    ..TypographyChange::default()
                });
            }
            if format_toggle_button(
                ui,
                summary.underline,
                RichText::new("U").underline(),
                "ขีดเส้นใต้",
            )
            .clicked()
            {
                self.apply_typography_now(TypographyChange {
                    underline: Some(!summary.all_underline),
                    ..TypographyChange::default()
                });
            }
        });

        ui.add_space(4.0);
        // Row 3: Fill & Outline color swatches (single-frame for now; W25 extends to group)
        if let Some(id) = self.single_selection()
            && let Some(index) = self.lettering_index(id)
        {
            let before = self.lettering[index].clone();
            let mut fill = before.fill_color;
            let mut outline_color = before.outline_color;
            let mut color_changed = false;
            ui.horizontal(|ui| {
                ui.label("สีข้อความ");
                color_changed |=
                    self.color_swatch(ui, crate::color_ui::Target::Fill(id), &mut fill, "สีข้อความ");
                ui.add_space(6.0);
                ui.label("สีเส้นขอบ");
                color_changed |= self.color_swatch(
                    ui,
                    crate::color_ui::Target::Outline(id),
                    &mut outline_color,
                    "สีเส้นขอบ",
                );
            });
            if color_changed {
                self.end_edit();
                self.lettering[index].fill_color = fill;
                self.lettering[index].outline_color = outline_color;
                self.record_frame_change(before);
            }
        }

        ui.add_space(4.0);
        // Row 4: Outline width slider + stepper
        self.outline_width_controls(ui, summary.outline, summary.primary_outline);

        ui.add_space(2.0);
        // Row 5: Line spacing slider + stepper
        self.line_spacing_controls(ui, summary.line_spacing, summary.primary_line_spacing);
    }

    pub(super) fn floating_toolbar(
        &mut self,
        ctx: &egui::Context,
        viewport: Rect,
        image_rect: Rect,
        scale: f32,
        panning: bool,
        zoom_bar_visible: bool,
    ) {
        if matches!(self.tool, ViewTool::Region | ViewTool::Text)
            || self.tool.paints()
            || self.color.picking()
            || self.selected.is_empty()
        {
            self.typography.close_floating_popup();
            return;
        }
        let mut selected_bounds: Option<Rect> = None;
        for frame in &self.lettering {
            if self.selected.contains(&frame.id) {
                let r = Rect::from_min_size(
                    image_rect.min + vec2(frame.x as f32, frame.y as f32) * scale,
                    vec2(frame.width as f32, frame.height as f32) * scale,
                );
                selected_bounds = Some(match selected_bounds {
                    Some(existing) => existing.union(r),
                    None => r,
                });
            }
        }
        let Some(frame_bounds) = selected_bounds else {
            self.typography.close_floating_popup();
            return;
        };
        let max_width = (viewport.width() - 16.0).max(120.0);
        let estimated = vec2(
            self.typography.floating_size.x.min(max_width),
            self.typography.floating_size.y,
        );
        let Some(pos) =
            floating_toolbar_position(viewport, frame_bounds, estimated, zoom_bar_visible)
        else {
            self.typography.close_floating_popup();
            return;
        };

        let frames: Vec<Lettering> = self
            .selected_lettering_refs()
            .into_iter()
            .cloned()
            .collect();
        let refs: Vec<&Lettering> = frames.iter().collect();
        self.typography.sync(&refs);
        let summary = TypographySummary::from_frames(&refs);

        let area = egui::Area::new(Id::unique("floating-typography-toolbar"))
            .order(Order::Middle)
            .fixed_pos(pos)
            .interactable(!panning)
            .show(ctx, |ui| {
                egui::Frame::popup(ui.style())
                    .inner_margin(egui::Margin::same(4))
                    .show(ui, |ui| {
                        ui.set_max_width(max_width);
                        ui.horizontal_wrapped(|ui| {
                            ui.spacing_mut().item_spacing = vec2(3.0, 4.0);
                            if let Some(family) = self.font_search_box(
                                ui,
                                true,
                                "floating-font-search",
                                "ค้นหาฟอนต์บนภาพ",
                                140.0,
                                220.0,
                                summary.font_family.as_deref(),
                                summary.count > 1,
                            ) {
                                self.apply_typography_now(TypographyChange {
                                    font_family: Some(family),
                                    ..TypographyChange::default()
                                });
                            }
                            if let Some((next_size, commit)) = self.font_size_stepper(
                                ui,
                                true,
                                "floating-font-size",
                                "ขนาดตัวอักษรบนภาพ",
                                summary.size,
                                summary.primary_size,
                            ) {
                                self.apply_typography_live(TypographyChange {
                                    size: Some(next_size),
                                    ..TypographyChange::default()
                                });
                                if commit {
                                    self.end_edit();
                                }
                            }
                            ui.separator();
                            if format_toggle_button(
                                ui,
                                summary.bold,
                                RichText::new("B").strong(),
                                "ตัวหนา",
                            )
                            .clicked()
                            {
                                self.apply_typography_now(TypographyChange {
                                    bold: Some(!summary.all_bold),
                                    ..TypographyChange::default()
                                });
                            }
                            if format_toggle_button(
                                ui,
                                summary.italic,
                                RichText::new("I").italics(),
                                "ตัวเอียง",
                            )
                            .clicked()
                            {
                                self.apply_typography_now(TypographyChange {
                                    italic: Some(!summary.all_italic),
                                    ..TypographyChange::default()
                                });
                            }
                            if format_toggle_button(
                                ui,
                                summary.underline,
                                RichText::new("U").underline(),
                                "ขีดเส้นใต้",
                            )
                            .clicked()
                            {
                                self.apply_typography_now(TypographyChange {
                                    underline: Some(!summary.all_underline),
                                    ..TypographyChange::default()
                                });
                            }
                            ui.separator();
                            if align_toggle_button(
                                ui,
                                summary.alignment == Some(TextAlignment::Left),
                                egui::include_image!("../assets/align-left.svg"),
                                "ชิดซ้าย",
                            )
                            .clicked()
                            {
                                self.apply_typography_now(TypographyChange {
                                    alignment: Some(TextAlignment::Left),
                                    ..TypographyChange::default()
                                });
                            }
                            if align_toggle_button(
                                ui,
                                summary.alignment == Some(TextAlignment::Center),
                                egui::include_image!("../assets/align-center.svg"),
                                "กึ่งกลาง",
                            )
                            .clicked()
                            {
                                self.apply_typography_now(TypographyChange {
                                    alignment: Some(TextAlignment::Center),
                                    ..TypographyChange::default()
                                });
                            }
                            if align_toggle_button(
                                ui,
                                summary.alignment == Some(TextAlignment::Right),
                                egui::include_image!("../assets/align-right.svg"),
                                "ชิดขวา",
                            )
                            .clicked()
                            {
                                self.apply_typography_now(TypographyChange {
                                    alignment: Some(TextAlignment::Right),
                                    ..TypographyChange::default()
                                });
                            }
                            if let Some(id) = self.single_selection()
                                && let Some(index) = self.lettering_index(id)
                            {
                                ui.separator();
                                let before = self.lettering[index].clone();
                                let mut fill = before.fill_color;
                                let mut outline_color = before.outline_color;
                                let mut changed = false;
                                changed |= self.color_swatch(
                                    ui,
                                    crate::color_ui::Target::Fill(id),
                                    &mut fill,
                                    "สีข้อความบนภาพ",
                                );
                                changed |= self.color_swatch(
                                    ui,
                                    crate::color_ui::Target::Outline(id),
                                    &mut outline_color,
                                    "สีเส้นขอบบนภาพ",
                                );
                                if changed {
                                    self.end_edit();
                                    self.lettering[index].fill_color = fill;
                                    self.lettering[index].outline_color = outline_color;
                                    self.record_frame_change(before);
                                }
                            }
                            ui.separator();
                            let fit_icon =
                                egui::Image::new(egui::include_image!("../assets/text-fit.svg"))
                                    .fit_to_exact_size(vec2(15.0, 15.0));
                            if ui
                                .add(egui::Button::image(fit_icon).min_size(vec2(26.0, 26.0)))
                                .accessible_name("ย่ออักษรให้พอดีกรอบ")
                                .on_hover_text("ย่ออักษรให้พอดีกรอบ")
                                .clicked()
                            {
                                self.start_selected_fit(ctx);
                            }
                            let delete_icon =
                                egui::Image::new(egui::include_image!("../assets/page-remove.svg"))
                                    .fit_to_exact_size(vec2(15.0, 15.0));
                            if ui
                                .add(egui::Button::image(delete_icon).min_size(vec2(26.0, 26.0)))
                                .accessible_name("ลบข้อความ")
                                .on_hover_text("ลบข้อความ")
                                .clicked()
                            {
                                self.remove_lettering();
                            }
                        });
                    });
            });
        self.typography.floating_size = area.response.rect.size();
        self.typography.floating_rect = Some(area.response.rect);
    }

    #[allow(clippy::too_many_arguments)]
    pub(super) fn font_search_box(
        &mut self,
        ui: &mut Ui,
        floating: bool,
        id_salt: &'static str,
        accessible_name: &str,
        width: f32,
        max_dropdown_height: f32,
        common: Option<&str>,
        mixed: bool,
    ) -> Option<String> {
        let placeholder = if mixed && common.is_none() {
            "หลายค่า"
        } else {
            "ค้นหาฟอนต์"
        };
        let state = if floating {
            &mut self.typography.floating_font
        } else {
            &mut self.typography.inspector_font
        };
        let filtered = filter_fonts(
            &self.typography.installed_fonts,
            &state.query,
            state.editing,
        );
        let input_id = Id::unique(id_salt);
        let has_focus = ui.ctx().memory(|memory| memory.has_focus(input_id));
        let mut chosen: Option<String> = None;
        let mut cancelled = false;

        if has_focus {
            ui.ctx().input_mut(|input| {
                if input.consume_key(egui::Modifiers::NONE, Key::Escape) {
                    cancelled = true;
                } else if input.consume_key(egui::Modifiers::NONE, Key::ArrowDown) {
                    state.open = true;
                    if !filtered.is_empty() {
                        state.highlighted = (state.highlighted + 1).min(filtered.len() - 1);
                    }
                } else if input.consume_key(egui::Modifiers::NONE, Key::ArrowUp) {
                    state.open = true;
                    state.highlighted = state.highlighted.saturating_sub(1);
                } else if input.consume_key(egui::Modifiers::NONE, Key::Enter) {
                    let needle = state.query.trim().to_lowercase();
                    chosen = filtered.get(state.highlighted).cloned().or_else(|| {
                        self.typography
                            .installed_fonts
                            .iter()
                            .find(|f| f.to_lowercase() == needle)
                            .cloned()
                    });
                }
            });
        }

        let response = ui
            .add(
                egui::TextEdit::singleline(&mut state.query)
                    .id(input_id)
                    .hint_text(placeholder)
                    .desired_width(width),
            )
            .accessible_name(accessible_name)
            .on_hover_text("พิมพ์ค้นหาฟอนต์ · ↑↓ และ Enter เลือก");

        if cancelled {
            state.reset(common);
            response.surrender_focus();
            return None;
        }
        if response.gained_focus() {
            state.open = true;
            state.highlighted = 0;
        }
        if response.changed() {
            state.editing = true;
            state.open = true;
            state.highlighted = 0;
        }
        if let Some(family) = chosen {
            state.reset(Some(&family));
            response.surrender_focus();
            return Some(family);
        }

        let mut popup_interacted = false;
        let mut popup_rect = Rect::NOTHING;
        if state.open {
            let popup_id = Id::unique((id_salt, "popup"));
            let filtered = filter_fonts(
                &self.typography.installed_fonts,
                &state.query,
                state.editing,
            );
            let anchor = Pos2::new(response.rect.left(), response.rect.bottom() + 2.0);
            let area = egui::Area::new(popup_id)
                .order(Order::Foreground)
                .fixed_pos(anchor)
                .show(ui.ctx(), |ui| {
                    egui::Frame::popup(ui.style()).show(ui, |ui| {
                        ui.set_min_width(response.rect.width());
                        egui::ScrollArea::vertical()
                            .max_height(max_dropdown_height)
                            .show(ui, |ui| {
                                if filtered.is_empty() {
                                    ui.weak("ไม่พบฟอนต์ที่ตรงกัน");
                                } else {
                                    for (idx, family) in filtered.iter().enumerate() {
                                        let selected = idx == state.highlighted
                                            || common == Some(family.as_str());
                                        let item = ui.selectable_label(selected, family);
                                        if item.clicked() {
                                            chosen = Some(family.clone());
                                            popup_interacted = true;
                                        }
                                    }
                                }
                            });
                    });
                });
            popup_rect = area.response.rect;
        }

        if let Some(family) = chosen {
            state.reset(Some(&family));
            response.surrender_focus();
            return Some(family);
        }

        if response.lost_focus() && !popup_interacted {
            let clicked_popup = ui.ctx().input(|input| {
                input
                    .pointer
                    .interact_pos()
                    .is_some_and(|pos| popup_rect.contains(pos))
            });
            if !clicked_popup {
                state.reset(common);
            }
        }
        None
    }

    pub(super) fn font_size_stepper(
        &mut self,
        ui: &mut Ui,
        floating: bool,
        id_salt: &'static str,
        accessible_name: &str,
        common: Option<u32>,
        fallback: u32,
    ) -> Option<(u32, bool)> {
        let draft = if floating {
            &mut self.typography.floating_size_draft
        } else {
            &mut self.typography.size_draft
        };
        let input_id = Id::unique(id_salt);
        let has_focus = ui.ctx().memory(|memory| memory.has_focus(input_id));
        let mut step_delta = 0_i32;
        let mut commit = false;

        if has_focus {
            ui.ctx().input_mut(|input| {
                if input.consume_key(egui::Modifiers::NONE, Key::ArrowUp) {
                    step_delta += 1;
                }
                if input.consume_key(egui::Modifiers::NONE, Key::ArrowDown) {
                    step_delta -= 1;
                }
                if input.consume_key(egui::Modifiers::NONE, Key::Enter) {
                    commit = true;
                }
                let mut wheel_steps = 0_i32;
                input.events.retain(|event| {
                    if let egui::Event::MouseWheel { delta, .. } = event
                        && delta.y.abs() > 0.0
                    {
                        wheel_steps += if delta.y > 0.0 { 1 } else { -1 };
                        false
                    } else {
                        true
                    }
                });
                if wheel_steps != 0 {
                    step_delta += wheel_steps;
                    input.smooth_scroll_delta.y = 0.0;
                }
            });
        }

        let mut next_value: Option<u32> = None;
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = 2.0;
            let response = ui
                .add(
                    egui::TextEdit::singleline(&mut draft.text)
                        .id(input_id)
                        .hint_text(if common.is_none() { "" } else { "px" })
                        .desired_width(42.0),
                )
                .accessible_name(accessible_name)
                .on_hover_text("ขนาดตัวอักษร · ↑↓ · หมุนล้อเมื่อโฟกัส");

            if ui
                .add(egui::Button::new("−").min_size(vec2(20.0, 22.0)))
                .accessible_name("ลดขนาดตัวอักษร")
                .clicked()
            {
                step_delta -= 1;
            }
            if ui
                .add(egui::Button::new("+").min_size(vec2(20.0, 22.0)))
                .accessible_name("เพิ่มขนาดตัวอักษร")
                .clicked()
            {
                step_delta += 1;
            }

            if response.changed() {
                draft.editing = true;
                if let Ok(parsed) = draft.text.trim().parse::<u32>()
                    && (MIN_FONT..=MAX_FONT).contains(&parsed)
                {
                    next_value = Some(parsed);
                }
            }
            if step_delta != 0 {
                let base = draft
                    .text
                    .trim()
                    .parse::<u32>()
                    .ok()
                    .or(common)
                    .unwrap_or(fallback);
                let stepped = (i64::from(base) + i64::from(step_delta))
                    .clamp(i64::from(MIN_FONT), i64::from(MAX_FONT))
                    as u32;
                draft.text = stepped.to_string();
                draft.editing = false;
                next_value = Some(stepped);
            }
            if response.lost_focus() || commit {
                if let Ok(parsed) = draft.text.trim().parse::<u32>() {
                    let clamped = parsed.clamp(MIN_FONT, MAX_FONT);
                    draft.text = clamped.to_string();
                    if common != Some(clamped) {
                        next_value = Some(clamped);
                    }
                } else {
                    draft.sync_u32(common, true);
                }
                draft.editing = false;
                commit = true;
            }
        });
        if let Some(value) = next_value {
            Some((value, commit))
        } else if commit {
            self.end_edit();
            None
        } else {
            None
        }
    }

    fn outline_width_controls(&mut self, ui: &mut Ui, common: Option<f32>, fallback: f32) {
        let mut slider_val = common.unwrap_or(fallback);
        let slider_max = self.typography.outline_slider_max;
        ui.horizontal(|ui| {
            ui.spacing_mut().slider_width = 76.0;
            ui.label("ความหนาขอบ");
            let slider = ui
                .add(
                    egui::Slider::new(&mut slider_val, 0.0..=slider_max)
                        .show_value(false)
                        .step_by(0.5),
                )
                .accessible_name("เลื่อนความหนาเส้นขอบ")
                .on_hover_text("เลื่อนปรับเส้นขอบ · พิมพ์ค่าที่มากกว่าได้");
            if slider.changed() {
                let rounded = round_hundredths(slider_val).clamp(0.0, MAX_OUTLINE);
                if common.is_none_or(|c| (c - rounded).abs() >= 0.005) {
                    self.typography.outline_draft.text = format_number(rounded);
                    self.typography.outline_draft.editing = false;
                    self.apply_typography_live(TypographyChange {
                        outline: Some(rounded),
                        ..TypographyChange::default()
                    });
                }
            }
            if slider.drag_stopped() || slider.lost_focus() {
                self.end_edit();
            }
            if let Some((next, commit)) = self.float_stepper(
                ui,
                "inspector-outline-width",
                "ความหนาเส้นขอบเป็นพิกเซล",
                "px",
                0.0,
                MAX_OUTLINE,
                0.5,
                common,
                fallback,
                true,
            ) {
                self.typography.outline_slider_max = self.typography.outline_slider_max.max(next);
                self.apply_typography_live(TypographyChange {
                    outline: Some(next),
                    ..TypographyChange::default()
                });
                if commit {
                    self.end_edit();
                }
            }
        });
    }

    fn line_spacing_controls(&mut self, ui: &mut Ui, common: Option<f32>, fallback: f32) {
        let mut slider_val = common.unwrap_or(fallback);
        ui.horizontal(|ui| {
            ui.spacing_mut().slider_width = 76.0;
            ui.label("ระยะบรรทัด");
            let slider = ui
                .add(
                    egui::Slider::new(&mut slider_val, MIN_LINE_SPACING..=MAX_LINE_SPACING)
                        .show_value(false)
                        .step_by(5.0),
                )
                .accessible_name("เลื่อนระยะบรรทัด")
                .on_hover_text("เลื่อนปรับระยะบรรทัด");
            if slider.changed() {
                let rounded =
                    round_hundredths(slider_val).clamp(MIN_LINE_SPACING, MAX_LINE_SPACING);
                if common.is_none_or(|c| (c - rounded).abs() >= 0.005) {
                    self.typography.spacing_draft.text = format_number(rounded);
                    self.typography.spacing_draft.editing = false;
                    self.apply_typography_live(TypographyChange {
                        line_spacing: Some(rounded),
                        ..TypographyChange::default()
                    });
                }
            }
            if slider.drag_stopped() || slider.lost_focus() {
                self.end_edit();
            }
            if let Some((next, commit)) = self.float_stepper(
                ui,
                "inspector-line-spacing",
                "ระยะห่างระหว่างบรรทัดเป็นเปอร์เซ็นต์",
                "%",
                MIN_LINE_SPACING,
                MAX_LINE_SPACING,
                5.0,
                common,
                fallback,
                false,
            ) {
                self.apply_typography_live(TypographyChange {
                    line_spacing: Some(next),
                    ..TypographyChange::default()
                });
                if commit {
                    self.end_edit();
                }
            }
        });
    }

    #[allow(clippy::too_many_arguments)]
    fn float_stepper(
        &mut self,
        ui: &mut Ui,
        id_salt: &'static str,
        accessible_name: &str,
        unit: &str,
        min: f32,
        max: f32,
        increment: f32,
        common: Option<f32>,
        fallback: f32,
        is_outline: bool,
    ) -> Option<(f32, bool)> {
        let draft = if is_outline {
            &mut self.typography.outline_draft
        } else {
            &mut self.typography.spacing_draft
        };
        let input_id = Id::unique(id_salt);
        let has_focus = ui.ctx().memory(|memory| memory.has_focus(input_id));
        let mut step_delta = 0.0_f32;
        let mut commit = false;

        if has_focus {
            ui.ctx().input_mut(|input| {
                if input.consume_key(egui::Modifiers::NONE, Key::ArrowUp) {
                    step_delta += increment;
                }
                if input.consume_key(egui::Modifiers::NONE, Key::ArrowDown) {
                    step_delta -= increment;
                }
                if input.consume_key(egui::Modifiers::NONE, Key::Enter) {
                    commit = true;
                }
                let mut wheel_steps = 0_i32;
                input.events.retain(|event| {
                    if let egui::Event::MouseWheel { delta, .. } = event
                        && delta.y.abs() > 0.0
                    {
                        wheel_steps += if delta.y > 0.0 { 1 } else { -1 };
                        false
                    } else {
                        true
                    }
                });
                if wheel_steps != 0 {
                    step_delta += wheel_steps as f32 * increment;
                    input.smooth_scroll_delta.y = 0.0;
                }
            });
        }

        let mut next_value: Option<f32> = None;
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = 2.0;
            let response = ui
                .add(
                    egui::TextEdit::singleline(&mut draft.text)
                        .id(input_id)
                        .desired_width(48.0),
                )
                .accessible_name(accessible_name);
            ui.weak(unit);
            if ui
                .add(egui::Button::new("−").min_size(vec2(18.0, 20.0)))
                .accessible_name(format!("ลด{accessible_name}"))
                .clicked()
            {
                step_delta -= increment;
            }
            if ui
                .add(egui::Button::new("+").min_size(vec2(18.0, 20.0)))
                .accessible_name(format!("เพิ่ม{accessible_name}"))
                .clicked()
            {
                step_delta += increment;
            }

            if response.changed() {
                draft.editing = true;
                if let Ok(parsed) = draft.text.trim().parse::<f32>()
                    && parsed.is_finite()
                    && (min..=max).contains(&parsed)
                {
                    let rounded = round_hundredths(parsed);
                    if common.is_none_or(|c| (c - rounded).abs() >= 0.005) {
                        next_value = Some(rounded);
                    }
                }
            }
            if step_delta != 0.0 {
                let base = draft
                    .text
                    .trim()
                    .parse::<f32>()
                    .ok()
                    .filter(|v| v.is_finite())
                    .or(common)
                    .unwrap_or(fallback);
                let stepped = round_hundredths((base + step_delta).clamp(min, max));
                draft.text = format_number(stepped);
                draft.editing = false;
                if common.is_none_or(|c| (c - stepped).abs() >= 0.005) {
                    next_value = Some(stepped);
                }
            }
            if response.lost_focus() || commit {
                if let Ok(parsed) = draft.text.trim().parse::<f32>()
                    && parsed.is_finite()
                {
                    let clamped = round_hundredths(parsed.clamp(min, max));
                    draft.text = format_number(clamped);
                    if common.is_none_or(|c| (c - clamped).abs() >= 0.005) {
                        next_value = Some(clamped);
                    }
                } else {
                    draft.sync_f32(common, true);
                }
                draft.editing = false;
                commit = true;
            }
        });
        if let Some(value) = next_value {
            Some((value, commit))
        } else if commit {
            self.end_edit();
            None
        } else {
            None
        }
    }
}

pub(super) fn floating_toolbar_position(
    viewport: Rect,
    frame: Rect,
    toolbar_size: Vec2,
    zoom_bar_visible: bool,
) -> Option<Pos2> {
    const EDGE: f32 = 8.0;
    const GAP: f32 = 8.0;
    if viewport.width() <= 2.0 * EDGE
        || viewport.height() <= 2.0 * EDGE
        || !viewport.intersects(frame)
    {
        return None;
    }
    let visible_frame = frame.intersect(viewport);
    let max_x = (viewport.right() - EDGE - toolbar_size.x).max(viewport.left() + EDGE);
    let x = (visible_frame.center().x - toolbar_size.x / 2.0).clamp(viewport.left() + EDGE, max_x);
    let above = frame.top() - GAP - toolbar_size.y;
    let below = frame.bottom() + GAP;
    let zoom_bar_clearance = if zoom_bar_visible { 56.0 } else { EDGE };
    let max_y =
        (viewport.bottom() - zoom_bar_clearance - toolbar_size.y).max(viewport.top() + EDGE);
    let y = (if above >= viewport.top() + EDGE {
        above
    } else {
        below
    })
    .clamp(viewport.top() + EDGE, max_y);
    Some(Pos2::new(x, y))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{ProjectPage, document::Result, ocr::Reader, project};
    use egui::{Event, Modifiers, RawInput};
    use image::{Rgba, RgbaImage};

    fn test_editor() -> Result<(egui::Context, Editor, tempfile::TempDir)> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let input = dir.path().join("01.png");
        RgbaImage::from_pixel(720, 900, Rgba([255, 255, 255, 255])).save(&input)?;
        let mut page = ProjectPage::import(&input)?;
        let mut frame = Lettering::at(720, 900, 100, 120);
        frame.text = "น้ำไทย\nFont".into();
        frame.size = 36;
        let id = frame.id;
        page.lettering.push(frame);
        let page_id = page.id;
        let prepared = project::load_page(&page, None)?;
        editor.pages.push(page);
        editor.show_page(&ctx, page_id, prepared);
        editor.select_lettering(Some(id), false);
        Ok((ctx, editor, dir))
    }

    fn run_inspector(ctx: &egui::Context, editor: &mut Editor, events: Vec<Event>) {
        let input = RawInput {
            screen_rect: Some(Rect::from_min_size(Pos2::ZERO, vec2(1100.0, 650.0))),
            events,
            ..Default::default()
        };
        let mut output = ctx.run_ui(input, |ui| {
            egui::Panel::right("test-inspector")
                .default_size(300.0)
                .show(ui, |ui| {
                    editor.inspector(ui);
                });
        });
        output.textures_delta.clear();
    }

    fn key_event(key: Key) -> Event {
        Event::Key {
            key,
            physical_key: Some(key),
            pressed: true,
            repeat: false,
            modifiers: Modifiers::NONE,
        }
    }

    #[test]
    fn w22_font_search_stepper_wheel_and_expandable_outline_isolate_shortcuts() -> Result<()> {
        let (ctx, mut editor, _dir) = test_editor()?;
        run_inspector(&ctx, &mut editor, vec![]);
        let initial_family = editor.lettering[0].font_family.clone();
        let alternate_family = editor
            .typography
            .installed_fonts()
            .iter()
            .find(|name| name.as_str() != initial_family.as_str())
            .cloned()
            .expect("system should have more than one installed font");

        // Focus font search and type partial query; document must not change yet.
        let font_id = Id::unique("inspector-font-search");
        ctx.memory_mut(|m| m.request_focus(font_id));
        run_inspector(&ctx, &mut editor, vec![]);
        editor.typography.inspector_font.query = alternate_family
            .chars()
            .take(3)
            .collect::<String>()
            .to_lowercase();
        editor.typography.inspector_font.editing = true;
        editor.typography.inspector_font.open = true;
        assert_eq!(editor.lettering[0].font_family, initial_family);
        assert_eq!(editor.undo.len(), 0);

        // Escape cancels font search and restores committed family without creating Undo.
        run_inspector(&ctx, &mut editor, vec![key_event(Key::Escape)]);
        assert_eq!(editor.lettering[0].font_family, initial_family);
        assert_eq!(editor.typography.font_query(), initial_family);
        assert_eq!(editor.undo.len(), 0);

        // Search exact alternate family and commit with Enter as one Undo step.
        ctx.memory_mut(|m| m.request_focus(font_id));
        run_inspector(&ctx, &mut editor, vec![]);
        editor.typography.inspector_font.query = alternate_family.clone();
        editor.typography.inspector_font.editing = true;
        editor.typography.inspector_font.open = true;
        run_inspector(&ctx, &mut editor, vec![key_event(Key::Enter)]);
        assert_eq!(editor.lettering[0].font_family, alternate_family);
        assert_eq!(editor.undo.len(), 1);

        // Focused font size wheel steps size up and consumes wheel event.
        let size_id = Id::unique("inspector-font-size");
        ctx.memory_mut(|m| m.request_focus(size_id));
        run_inspector(
            &ctx,
            &mut editor,
            vec![Event::MouseWheel {
                unit: egui::MouseWheelUnit::Line,
                delta: vec2(0.0, 1.0),
                phase: egui::TouchPhase::Move,
                source: egui::MouseWheelSource::Wheel,
                modifiers: Modifiers::NONE,
            }],
        );
        assert_eq!(editor.lettering[0].size, 37);
        // Pressing Enter commits the coalesced live size edit as one Undo entry.
        run_inspector(&ctx, &mut editor, vec![key_event(Key::Enter)]);
        assert_eq!(editor.undo.len(), 2);

        // Expandable outline slider range and empty draft protection.
        let outline_id = Id::unique("inspector-outline-width");
        ctx.memory_mut(|m| m.request_focus(outline_id));
        run_inspector(&ctx, &mut editor, vec![]);
        editor.typography.outline_draft.text = "150.5".into();
        editor.typography.outline_draft.editing = true;
        run_inspector(&ctx, &mut editor, vec![key_event(Key::Enter)]);
        assert_eq!(
            editor.lettering[0].outline,
            150.5,
            "draft={:?}, focused={:?}",
            editor.typography.outline_draft.text,
            ctx.memory(|m| m.focused())
        );
        assert!(editor.typography.outline_slider_max() >= 150.5);

        // Empty draft on blur restores accepted value and does not erase typography.
        ctx.memory_mut(|m| m.request_focus(outline_id));
        run_inspector(&ctx, &mut editor, vec![]);
        editor.typography.outline_draft.text.clear();
        editor.typography.outline_draft.editing = true;
        ctx.memory_mut(|m| m.surrender_focus(outline_id));
        run_inspector(&ctx, &mut editor, vec![]);
        assert!((editor.lettering[0].outline - 150.5).abs() < 0.01);
        assert_eq!(editor.typography.outline_draft.text, "150.5");

        // Undo restores previous outline and size cleanly.
        editor.undo();
        assert!((editor.lettering[0].outline - 0.0).abs() < 0.01);
        editor.undo();
        assert_eq!(editor.lettering[0].size, 36);
        Ok(())
    }

    #[test]
    fn w23_typography_controls_preview_undo_and_mzk_roundtrip() -> Result<()> {
        let (_ctx, mut editor, _dir) = test_editor()?;
        let original = editor.lettering[0].clone();

        editor.apply_typography_now(TypographyChange {
            size: Some(44),
            line_spacing: Some(155.5),
            bold: Some(true),
            italic: Some(true),
            underline: Some(true),
            alignment: Some(TextAlignment::Right),
            fill_color: Some([18, 52, 86, 255]),
            outline: Some(12.5),
            outline_color: Some([240, 220, 120, 255]),
            ..TypographyChange::default()
        });
        assert_eq!(editor.undo.len(), 1);
        let styled = editor.lettering[0].clone();
        assert_eq!(styled.size, 44);
        assert!((styled.line_spacing - 155.5).abs() < 0.01);
        assert!(styled.bold && styled.italic && styled.underline);
        assert_eq!(styled.alignment, TextAlignment::Right);
        assert!((styled.outline - 12.5).abs() < 0.01);

        // Coalesced live slider updates commit as one Undo step.
        editor.apply_typography_live(TypographyChange {
            line_spacing: Some(160.0),
            ..TypographyChange::default()
        });
        editor.apply_typography_live(TypographyChange {
            line_spacing: Some(175.0),
            ..TypographyChange::default()
        });
        editor.end_edit();
        assert_eq!(editor.undo.len(), 2);
        assert!((editor.lettering[0].line_spacing - 175.0).abs() < 0.01);
        editor.undo();
        assert!((editor.lettering[0].line_spacing - 155.5).abs() < 0.01);
        editor.redo();
        assert!((editor.lettering[0].line_spacing - 175.0).abs() < 0.01);

        // .mzk Save and reopen preserves all new typography fields.
        editor.pages[0].lettering = editor.lettering.clone();
        let path = _dir.path().join("w23-typography.mzk");
        project::save_new(&path, &editor.pages, Reader::default(), None)?;
        let (reopened, _) = project::open(&path)?;
        assert_eq!(reopened[0].lettering[0], editor.lettering[0]);

        // Undo back to original restores exact baseline.
        editor.undo();
        editor.undo();
        assert_eq!(editor.lettering[0], original);
        assert_eq!(format_number(155.5), "155.5");
        assert_eq!(format_number(120.0), "120");
        Ok(())
    }

    fn run_canvas_and_inspector(ctx: &egui::Context, editor: &mut Editor, events: Vec<Event>) {
        let input = RawInput {
            screen_rect: Some(Rect::from_min_size(Pos2::ZERO, vec2(1100.0, 650.0))),
            events,
            ..Default::default()
        };
        let mut output = ctx.run_ui(input, |ui| {
            egui::Panel::right("test-inspector")
                .default_size(300.0)
                .show(ui, |ui| {
                    editor.inspector(ui);
                });
            egui::CentralPanel::default().show(ui, |ui| {
                editor.canvas(ui);
            });
        });
        output.textures_delta.clear();
    }

    #[test]
    fn w24_floating_toolbar_flips_clamps_hides_and_shares_selection_with_inspector() -> Result<()> {
        let viewport = Rect::from_min_size(Pos2::ZERO, vec2(800.0, 600.0));
        let bar = vec2(400.0, 36.0);

        // Centered frame -> toolbar sits above frame.
        let mid = Rect::from_min_size(Pos2::new(250.0, 260.0), vec2(200.0, 80.0));
        let pos_mid = floating_toolbar_position(viewport, mid, bar, true).unwrap();
        assert!(pos_mid.y + bar.y <= mid.top());
        assert!(pos_mid.x >= 8.0 && pos_mid.x + bar.x <= viewport.right() - 8.0);

        // Near top edge -> flips below frame.
        let top = Rect::from_min_size(Pos2::new(250.0, 10.0), vec2(200.0, 60.0));
        let pos_top = floating_toolbar_position(viewport, top, bar, true).unwrap();
        assert!(pos_top.y >= top.bottom());

        // Near bottom edge -> stays above frame and clears zoom bar (56px).
        let bottom = Rect::from_min_size(Pos2::new(250.0, 520.0), vec2(200.0, 70.0));
        let pos_bottom = floating_toolbar_position(viewport, bottom, bar, true).unwrap();
        assert!(pos_bottom.y + bar.y <= viewport.bottom() - 56.0);

        // Near left & right edges -> clamped inside [8, right - 8].
        let left = Rect::from_min_size(Pos2::new(0.0, 200.0), vec2(60.0, 60.0));
        assert_eq!(
            floating_toolbar_position(viewport, left, bar, true)
                .unwrap()
                .x,
            8.0
        );
        let right = Rect::from_min_size(Pos2::new(760.0, 200.0), vec2(60.0, 60.0));
        assert_eq!(
            floating_toolbar_position(viewport, right, bar, true)
                .unwrap()
                .x,
            viewport.right() - 8.0 - bar.x
        );

        // Offscreen frame -> hidden.
        let offscreen = Rect::from_min_size(Pos2::new(1200.0, 1200.0), vec2(100.0, 50.0));
        assert!(floating_toolbar_position(viewport, offscreen, bar, true).is_none());

        // Headless Canvas + Inspector shared selection and Undo.
        let (ctx, mut editor, _dir) = test_editor()?;
        editor.lettering[0].y = 400;
        run_canvas_and_inspector(&ctx, &mut editor, vec![]);
        let rect_mid = editor
            .typography
            .floating_rect()
            .expect("floating toolbar should show for selected lettering");
        assert!(rect_mid.left() >= 8.0);

        // Move frame to top of page and zoom in so above-frame has no room -> flips below.
        editor.lettering[0].y = 2;
        editor.zoom = 2.0;
        editor.pan = vec2(0.0, 800.0);
        run_canvas_and_inspector(&ctx, &mut editor, vec![]);
        run_canvas_and_inspector(&ctx, &mut editor, vec![]);
        let rect_top = editor
            .typography
            .floating_rect()
            .expect("floating toolbar should stay visible near top edge");
        assert!(rect_top.top() >= 8.0);

        // Edit size from floating toolbar -> updates shared selection and Undo.
        let float_size_id = Id::unique("floating-font-size");
        ctx.memory_mut(|m| m.request_focus(float_size_id));
        run_canvas_and_inspector(&ctx, &mut editor, vec![]);
        run_canvas_and_inspector(&ctx, &mut editor, vec![key_event(Key::ArrowUp)]);
        run_canvas_and_inspector(&ctx, &mut editor, vec![key_event(Key::Enter)]);
        assert_eq!(editor.lettering[0].size, 37);
        assert_eq!(editor.undo.len(), 1);
        editor.undo();
        assert_eq!(editor.lettering[0].size, 36);

        // Region mode, Paint mode, and clearing selection hide the floating toolbar.
        editor.tool = ViewTool::Region;
        run_canvas_and_inspector(&ctx, &mut editor, vec![]);
        assert!(editor.typography.floating_rect().is_none());

        editor.tool = ViewTool::Brush;
        run_canvas_and_inspector(&ctx, &mut editor, vec![]);
        assert!(editor.typography.floating_rect().is_none());

        editor.tool = ViewTool::Select;
        editor.select_lettering(None, false);
        run_canvas_and_inspector(&ctx, &mut editor, vec![]);
        assert!(editor.typography.floating_rect().is_none());
        Ok(())
    }
}
