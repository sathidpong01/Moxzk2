use super::{Editor, ViewTool, egui};
use crate::{
    clean_patch::CleanPatch,
    document::{PixelRect, Result},
    paint::{self, Tile},
    project,
};
use egui::{Color32, Id, Key, Modifiers, Pos2, Rect, Response, Ui, vec2};
use image::RgbaImage;
use uuid::Uuid;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub(super) enum Target {
    Brush,
    Fill(Uuid),
    Outline(Uuid),
    GroupFill,
    GroupOutline,
}

#[derive(Clone, Copy, PartialEq, Eq)]
struct Pick {
    page: Uuid,
    target: Target,
    anchor: Id,
    popup: Id,
    floating: bool,
}

struct ColorDraft {
    owner: Pick,
    original: [u8; 4],
    pending: Option<[u8; 4]>,
    hsva: egui::ecolor::Hsva,
    hex: String,
    hex_edited: bool,
    dragging: bool,
}

impl ColorDraft {
    fn new(owner: Pick, original: [u8; 4]) -> Self {
        Self {
            owner,
            original,
            pending: None,
            hsva: egui::ecolor::Hsva::from_srgba_unmultiplied(original),
            hex: format_hex(original),
            hex_edited: false,
            dragging: false,
        }
    }

    fn update_hex(&mut self) {
        self.hex_edited = true;
        self.pending = parse_hex(&self.hex, self.original[3]);
        self.hsva =
            egui::ecolor::Hsva::from_srgba_unmultiplied(self.pending.unwrap_or(self.original));
    }

    fn commit(&mut self, value: &mut [u8; 4]) -> bool {
        let changed = self.pending.take().is_some_and(|ready| {
            if ready == *value {
                return false;
            }
            *value = ready;
            true
        });
        self.original = *value;
        self.hex = format_hex(*value);
        self.hex_edited = false;
        self.dragging = false;
        changed
    }
}

fn format_hex([r, g, b, _]: [u8; 4]) -> String {
    format!("#{r:02X}{g:02X}{b:02X}")
}

fn parse_hex(value: &str, alpha: u8) -> Option<[u8; 4]> {
    let value = value.trim();
    let value = value.strip_prefix('#').unwrap_or(value);
    if value.len() != 6 || !value.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return None;
    }
    let [_, r, g, b] = u32::from_str_radix(value, 16).ok()?.to_be_bytes();
    Some([r, g, b, alpha])
}

struct SampleArea {
    page: Uuid,
    bounds: PixelRect,
    clean: Vec<CleanPatch>,
    paint: Vec<Tile>,
    include_paint: bool,
    pixels: RgbaImage,
}

#[derive(Default)]
pub(super) struct ColorUi {
    pub compare: bool,
    average: bool,
    pick: Option<Pick>,
    draft: Option<ColorDraft>,
    cache: Option<SampleArea>,
}

impl ColorUi {
    pub fn reset_page(&mut self) {
        self.compare = false;
        self.pick = None;
        self.draft = None;
        self.cache = None;
    }

    pub fn picking(&self) -> bool {
        self.pick.is_some()
    }

    pub fn hex_input_focused(&self, ctx: &egui::Context) -> bool {
        self.draft.as_ref().is_some_and(|draft| {
            ctx.memory(|memory| memory.has_focus(draft.owner.popup.with("hex")))
        })
    }

    fn preview(&self) -> Option<(Pick, [u8; 4])> {
        let draft = self.draft.as_ref()?;
        Some((draft.owner, draft.pending?))
    }

    pub fn frame_preview(
        &self,
        page: Option<Uuid>,
        id: Uuid,
        selected: bool,
    ) -> Option<(bool, [u8; 4])> {
        let (owner, color) = self.preview()?;
        if Some(owner.page) != page {
            return None;
        }
        match owner.target {
            Target::Fill(target) if target == id => Some((false, color)),
            Target::Outline(target) if target == id => Some((true, color)),
            Target::GroupFill if selected => Some((false, color)),
            Target::GroupOutline if selected => Some((true, color)),
            _ => None,
        }
    }

    pub fn brush_preview(&self, page: Option<Uuid>) -> Option<[u8; 3]> {
        let (owner, [r, g, b, _]) = self.preview()?;
        (Some(owner.page) == page && owner.target == Target::Brush).then_some([r, g, b])
    }
}

impl Editor {
    pub(super) fn color_swatch(
        &mut self,
        ui: &mut Ui,
        target: Target,
        value: &mut [u8; 4],
        label: &str,
    ) -> bool {
        self.color_swatch_with_scope(ui, target, value, label, false)
    }

    pub(super) fn color_swatch_with_scope(
        &mut self,
        ui: &mut Ui,
        target: Target,
        value: &mut [u8; 4],
        label: &str,
        floating: bool,
    ) -> bool {
        let Some(page) = self.current_page() else {
            return false;
        };
        let popup = ui.scope_id().with(("page-color", page, target));
        let before = self.color.preview();
        let [r, g, b, _] = before
            .filter(|(owner, _)| owner.page == page && owner.target == target)
            .map_or(*value, |(_, color)| color);
        let anchor = ui
            .add(
                egui::Button::new("")
                    .fill(Color32::from_rgb(r, g, b))
                    .min_size(vec2(34.0, ui.spacing().interact_size.y)),
            )
            .accessible_name(label)
            .on_hover_text(label);
        let owner = Pick {
            page,
            target,
            anchor: anchor.id,
            popup,
            floating,
        };
        let mut changed = false;
        let mut sample = false;
        let opened = egui::Popup::menu(&anchor)
            .id(popup)
            .close_behavior(egui::PopupCloseBehavior::CloseOnClickOutside)
            .show(|ui| {
                use egui::color_picker::{Alpha, color_picker_hsva_2d};
                ui.spacing_mut().slider_width = 250.0;
                let mut draft = self
                    .color
                    .draft
                    .take()
                    .filter(|draft| draft.owner == owner && draft.original == *value)
                    .unwrap_or_else(|| ColorDraft::new(owner, *value));
                let (down, released, lost) = ui.input(|input| {
                    (
                        input.pointer.primary_down(),
                        input.pointer.primary_released(),
                        !input.focused
                            || input
                                .events
                                .iter()
                                .any(|event| matches!(event, egui::Event::PointerGone)),
                    )
                });
                if draft.dragging && (lost || (!down && !released)) {
                    draft = ColorDraft::new(owner, *value);
                }
                let hex = ui
                    .add(
                        egui::TextEdit::singleline(&mut draft.hex)
                            .id(popup.with("hex"))
                            .char_limit(16)
                            .hint_text("#RRGGBB"),
                    )
                    .accessible_name("รหัสสี HEX");
                if hex.changed() {
                    draft.update_hex();
                }
                if draft.hex_edited && draft.pending.is_none() {
                    ui.colored_label(super::ORANGE, "ใช้รหัสสี HEX 6 หลัก");
                }
                if draft.hex_edited
                    && (hex.lost_focus()
                        || hex.has_focus()
                            && ui.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Enter)))
                {
                    changed |= draft.commit(value);
                }
                let alpha = if target == Target::Brush {
                    Alpha::Opaque
                } else {
                    Alpha::OnlyBlend
                };
                if color_picker_hsva_2d(ui, &mut draft.hsva, alpha) && !lost {
                    let color = draft.hsva.to_srgba_unmultiplied();
                    draft.pending = Some(color);
                    draft.hex = format_hex(color);
                    draft.hex_edited = false;
                    if down {
                        draft.dragging = true;
                    } else {
                        changed |= draft.commit(value);
                    }
                }
                if draft.dragging && released && !lost {
                    changed |= draft.commit(value);
                }
                ui.horizontal(|ui| {
                    sample = ui
                        .add(egui::Button::image_and_text(
                            egui::Image::new(egui::include_image!("../assets/paint-pipette.svg"))
                                .fit_to_exact_size(vec2(16.0, 16.0)),
                            "ดูดสีจากภาพ",
                        ))
                        .clicked();
                    ui.checkbox(&mut self.color.average, "เฉลี่ย 3 × 3");
                });
                if sample && !draft.dragging {
                    changed |= draft.commit(value);
                }
                self.color.draft = Some(draft);
            });
        if (opened.is_none() || sample)
            && self
                .color
                .draft
                .as_ref()
                .is_some_and(|draft| draft.owner == owner)
        {
            self.color.draft = None;
        }
        if sample {
            self.begin_color_pick(ui.ctx(), target, anchor.id, popup, floating);
        }
        self.relayout |= before != self.color.preview();
        changed
    }

    fn color_owner_is_current(&self, owner: Pick) -> bool {
        let host_visible = if owner.floating {
            !matches!(self.tool, ViewTool::Region | ViewTool::Text) && !self.tool.paints()
        } else {
            self.inspector_tab == super::InspectorTab::Properties
        };
        Some(owner.page) == self.current_page()
            && host_visible
            && match owner.target {
                Target::Brush => !owner.floating,
                Target::Fill(id) | Target::Outline(id) => self.single_selection() == Some(id),
                Target::GroupFill | Target::GroupOutline => self.selected.len() > 1,
            }
    }

    pub(super) fn prune_color_draft(&mut self, ctx: &egui::Context) {
        if let Some(draft) = &self.color.draft
            && (!self.color_owner_is_current(draft.owner)
                || !egui::Popup::is_id_open(ctx, draft.owner.popup))
        {
            self.relayout |= draft.pending.is_some();
            self.color.draft = None;
        }
    }

    pub(super) fn color_popup_escape(&mut self, ctx: &egui::Context) -> bool {
        let Some(draft) = &self.color.draft else {
            return false;
        };
        if !ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Escape)) {
            return false;
        }
        let owner = draft.owner;
        self.relayout |= draft.pending.is_some();
        self.color.draft = None;
        egui::Popup::close_id(ctx, owner.popup);
        ctx.memory_mut(|memory| memory.request_focus(owner.anchor));
        true
    }

    pub(super) fn begin_color_pick(
        &mut self,
        ctx: &egui::Context,
        target: Target,
        anchor: Id,
        popup: Id,
        floating: bool,
    ) {
        let Some(page) = self.current_page() else {
            return;
        };
        self.cancel_drag();
        self.end_edit();
        self.paint.cancel();
        egui::Popup::close_id(ctx, popup);
        self.color.pick = Some(Pick {
            page,
            target,
            anchor,
            popup,
            floating,
        });
        ctx.memory_mut(|memory| memory.request_focus(Id::unique("page-canvas")));
    }

    fn finish_color_pick(&mut self, ctx: &egui::Context, picked: Option<[u8; 3]>) {
        let request = self.color.pick.take();
        let target = request.map_or(Target::Brush, |request| request.target);
        if let Some(rgb) = picked {
            match target {
                Target::Brush => self.paint.settings.color = rgb,
                Target::GroupFill | Target::GroupOutline => {
                    let change = if target == Target::GroupFill {
                        crate::document::TypographyChange {
                            fill_color: Some([rgb[0], rgb[1], rgb[2], 255]),
                            preserve_color_alpha: true,
                            ..crate::document::TypographyChange::default()
                        }
                    } else {
                        crate::document::TypographyChange {
                            outline_color: Some([rgb[0], rgb[1], rgb[2], 255]),
                            preserve_color_alpha: true,
                            ..crate::document::TypographyChange::default()
                        }
                    };
                    self.apply_typography_now(change);
                }
                Target::Fill(id) | Target::Outline(id) => {
                    if let Some(index) = self.lettering_index(id) {
                        self.end_edit();
                        let before = self.lettering[index].clone();
                        let frame = &mut self.lettering[index];
                        let color = if matches!(target, Target::Fill(_)) {
                            &mut frame.fill_color
                        } else {
                            &mut frame.outline_color
                        };
                        color[..3].copy_from_slice(&rgb);
                        self.record_frame_change(before);
                    }
                }
            }
        }
        if let Some(request) = request {
            egui::Popup::open_id(ctx, request.popup);
            ctx.memory_mut(|memory| memory.request_focus(request.anchor));
        }
    }

    pub(super) fn toggle_paint_compare(&mut self, ctx: &egui::Context) {
        if self.color.compare
            || self
                .current_page()
                .and_then(|id| self.pages.iter().find(|page| page.id == id))
                .is_some_and(|page| !page.paint_tiles.is_empty())
        {
            self.paint.cancel();
            self.color.compare = !self.color.compare;
            if self.color.compare && self.tool.paints() {
                self.tool = ViewTool::Select;
            }
            ctx.memory_mut(|memory| memory.request_focus(Id::unique("page-canvas")));
        }
    }

    pub(super) fn paint_compare_button(&mut self, ui: &mut Ui) {
        let enabled = self.color.compare
            || self
                .page
                .as_ref()
                .is_some_and(|view| !view.paint.is_empty());
        let (icon, label) = if self.color.compare {
            (
                egui::include_image!("../assets/paint-eye-off.svg"),
                "ดูภาพหลังทาสี",
            )
        } else {
            (
                egui::include_image!("../assets/paint-eye.svg"),
                "ดูภาพก่อนทาสี",
            )
        };
        let button =
            egui::Button::image(egui::Image::new(icon).fit_to_exact_size(vec2(16.0, 16.0)))
                .selected(self.color.compare);
        if ui
            .add_enabled(enabled, button)
            .accessible_name(label)
            .on_hover_text(label)
            .clicked()
        {
            self.toggle_paint_compare(ui.ctx());
        }
    }

    pub(super) fn color_input(
        &mut self,
        ui: &Ui,
        painter: &egui::Painter,
        response: &Response,
        rect: Rect,
        scale: f32,
    ) -> bool {
        if let Some(pick) = self.color.pick
            && !self.color_owner_is_current(pick)
        {
            self.color.pick = None;
        }
        let picking = self.color.picking();
        let active = picking
            || self.tool == ViewTool::Eyedropper
            || self.tool.paints() && !self.paint.active() && ui.input(|input| input.modifiers.alt);
        if !active || self.opening.is_some() {
            self.color.cache = None;
            return false;
        }
        let ctx = ui.ctx();
        if picking && ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Escape)) {
            self.finish_color_pick(ctx, None);
            return true;
        }
        let contains = |point: Pos2| {
            let area = rect.intersect(response.rect);
            area.contains(point) && point.x < rect.max.x && point.y < rect.max.y
        };
        let hover = response.hover_pos().filter(|&point| contains(point));
        let click = if picking {
            response
                .clicked_by(egui::PointerButton::Primary)
                .then(|| response.interact_pointer_pos())
                .flatten()
                .filter(|&point| contains(point))
        } else if response.is_pointer_button_down_on()
            || response.clicked()
            || response.contains_pointer()
        {
            ui.input(|input| {
                input.events.iter().find_map(|event| match event {
                    egui::Event::PointerButton {
                        pos,
                        button: egui::PointerButton::Primary,
                        pressed: true,
                        modifiers,
                    } if contains(*pos) && (self.tool == ViewTool::Eyedropper || modifiers.alt) => {
                        Some(*pos)
                    }
                    _ => None,
                })
            })
        } else {
            None
        };
        let accept =
            picking && ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Enter));
        if let Some(point) = click.or_else(|| {
            accept
                .then(|| hover.unwrap_or(response.rect.center()))
                .filter(|&point| contains(point))
        }) {
            let pos = (point - rect.min) / scale;
            match self.sample_page_color((pos.x as u32, pos.y as u32)) {
                Ok(color) => self.finish_color_pick(ctx, Some(color)),
                Err(error) => self.message(format!("ดูดสีไม่สำเร็จ · {error}"), true),
            }
        } else if let Some(point) = hover {
            ctx.set_cursor_icon(egui::CursorIcon::Crosshair);
            let pos = (point - rect.min) / scale;
            if let Ok([r, g, b]) = self.sample_page_color((pos.x as u32, pos.y as u32)) {
                let rect = Rect::from_min_size(point + vec2(10.0, 10.0), vec2(14.0, 14.0));
                painter.rect_filled(rect, 2.0, Color32::from_rgb(r, g, b));
                painter.rect_stroke(rect, 2.0, (1.0, Color32::WHITE), egui::StrokeKind::Inside);
            }
        }
        true
    }

    pub(super) fn sample_page_color(&mut self, (x, y): (u32, u32)) -> Result<[u8; 3]> {
        let view = self.page.as_ref().ok_or("ไม่พบหน้าที่กำลังดูดสี")?;
        let page = self
            .pages
            .iter()
            .find(|page| page.id == view.id)
            .ok_or("ไม่พบหน้าที่กำลังดูดสี")?;
        let (width, height) = page.dimensions();
        if x >= width || y >= height {
            return Err("ตำแหน่งดูดสีอยู่นอกภาพ".into());
        }
        let include_paint = !self.color.compare;
        let edge = paint::EDGE;
        let left = (x / edge * edge).saturating_sub(1);
        let top = (y / edge * edge).saturating_sub(1);
        let area = PixelRect {
            x: left,
            y: top,
            width: ((x / edge + 1) * edge + 1).min(width) - left,
            height: ((y / edge + 1) * edge + 1).min(height) - top,
        };
        if !self.color.cache.as_ref().is_some_and(|cache| {
            cache.page == page.id
                && cache.bounds == area
                && cache.include_paint == include_paint
                && cache.clean == page.clean_patches
                && (!include_paint || cache.paint == page.paint_tiles)
        }) {
            let pixels = project::sample_area(
                page,
                &view.artwork,
                self.artwork_source(),
                area,
                include_paint,
            )?;
            self.color.cache = Some(SampleArea {
                page: page.id,
                bounds: area,
                clean: page.clean_patches.clone(),
                paint: if include_paint {
                    page.paint_tiles.clone()
                } else {
                    Vec::new()
                },
                include_paint,
                pixels,
            });
        }
        let pixels = &self.color.cache.as_ref().unwrap().pixels;
        let radius = u32::from(self.color.average);
        let mut total = [0u32; 3];
        let mut count = 0;
        for sy in y.saturating_sub(radius)..=(y + radius).min(height - 1) {
            for sx in x.saturating_sub(radius)..=(x + radius).min(width - 1) {
                let pixel = pixels.get_pixel(sx - area.x, sy - area.y);
                for (sum, value) in total.iter_mut().zip(pixel.0) {
                    *sum += u32::from(value);
                }
                count += 1;
            }
        }
        Ok(total.map(|sum| (f64::from(sum) / f64::from(count)).round_ties_even() as u8))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{
        ProjectPage,
        tests::{draw_canvas, pointer_button},
    };
    use image::{ImageFormat, Rgba};
    use std::io::Cursor;

    #[test]
    fn hex_and_drag_preview_are_scoped_and_a_release_records_one_change() -> Result<()> {
        use crate::document::Lettering;
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("page.png");
        RgbaImage::new(300, 240).save(&input)?;
        let mut first = ProjectPage::import(&input)?;
        let second = ProjectPage::import(&input)?;
        let mut text = Lettering::at(300, 240, 16, 20);
        text.text = "ก่อน".into();
        text.fill_color = [14, 24, 32, 170];
        let mut other = Lettering::at(300, 240, 50, 80);
        other.text = "อีกกรอบ".into();
        let id = first.id;
        let other_id = other.id;
        first.lettering = vec![text.clone(), other.clone()];
        let prepared = project::load_page(&first, None)?;
        editor.pages = vec![first, second];
        editor.show_page(&ctx, id, prepared);
        editor.select_lettering(Some(text.id), false);
        let target = Target::Fill(text.id);
        let anchor = Id::unique("test-color-draft-anchor");
        let owner = Pick {
            page: id,
            target,
            anchor,
            popup: anchor.with("popup"),
            floating: false,
        };

        let mut draft = ColorDraft::new(owner, text.fill_color);
        draft.hex = "#FFX002".into();
        draft.update_hex();
        let mut color = text.fill_color;
        assert!(!draft.commit(&mut color));
        assert_eq!(color, text.fill_color);
        assert_eq!(parse_hex(" #a1b2f0 ", 170), Some([161, 178, 240, 170]));
        assert_eq!(parse_hex("น้ำสี", 255), None);

        draft.hex = "#3456AB".into();
        draft.update_hex();
        editor.color.draft = Some(draft);
        egui::Popup::open_id(&ctx, owner.popup);
        editor.refresh_layers(&ctx);
        assert_eq!(
            editor.rendered[&text.id].frame.fill_color,
            [52, 86, 171, 170]
        );
        assert_eq!(
            editor.rendered[&other_id].frame.fill_color,
            other.fill_color
        );
        assert_eq!(editor.lettering[0].fill_color, text.fill_color);
        assert!(editor.undo.is_empty());

        editor.select_lettering(Some(other_id), false);
        editor.prune_color_draft(&ctx);
        assert!(editor.color.draft.is_none());
        editor.refresh_layers(&ctx);
        assert_eq!(editor.rendered[&text.id].frame.fill_color, text.fill_color);

        editor.select_lettering(Some(text.id), false);
        let paint_picker = |editor: &mut Editor, open, events| {
            ctx.run_ui(
                egui::RawInput {
                    screen_rect: Some(Rect::from_min_size(Pos2::ZERO, vec2(520.0, 480.0))),
                    events,
                    ..Default::default()
                },
                |ui| {
                    if open {
                        let popup = ui.scope_id().with(("page-color", id, target));
                        egui::Popup::open_id(ui.ctx(), popup);
                    }
                    let before = editor.lettering[0].clone();
                    let mut value = before.fill_color;
                    if editor.color_swatch(ui, target, &mut value, "สีข้อความ") {
                        editor.lettering[0].fill_color = value;
                        editor.record_frame_change(before);
                    }
                },
            )
            .textures_delta
            .clear();
        };
        paint_picker(&mut editor, true, vec![]);
        assert!(editor.color.draft.is_some());
        let pointer = Pos2::new(500.0, 460.0);
        paint_picker(
            &mut editor,
            false,
            vec![
                egui::Event::PointerMoved(pointer),
                pointer_button(pointer, true, Modifiers::NONE),
            ],
        );
        let draft = editor.color.draft.as_mut().unwrap();
        draft.pending = Some([240, 215, 11, 170]);
        draft.dragging = true;
        assert!(editor.undo.is_empty());
        paint_picker(
            &mut editor,
            false,
            vec![pointer_button(pointer, false, Modifiers::NONE)],
        );
        assert_eq!(editor.lettering[0].fill_color, [240, 215, 11, 170]);
        assert_eq!(editor.undo.len(), 1);
        editor.undo();
        assert_eq!(editor.lettering[0].fill_color, text.fill_color);

        let mut draft = ColorDraft::new(owner, text.fill_color);
        draft.hex = "#FF0000".into();
        draft.update_hex();
        editor.color.draft = Some(draft);
        let second_id = editor.pages[1].id;
        let second_ready = project::load_page(&editor.pages[1], None)?;
        editor.show_page(&ctx, second_id, second_ready);
        assert!(editor.color.draft.is_none());
        assert_eq!(editor.pages[0].lettering[0].fill_color, text.fill_color);
        Ok(())
    }

    #[test]
    fn eyedropper_respects_compare_and_restores_the_target_picker() -> Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("source.png");
        let mut original = RgbaImage::from_pixel(300, 240, Rgba([13, 31, 100, 255]));
        original.put_pixel(0, 0, Rgba([0; 4]));
        original.save(&input)?;
        let mut page = ProjectPage::import(&input)?;
        let clean_bounds = PixelRect {
            x: 250,
            y: 15,
            width: 20,
            height: 10,
        };
        let mut png = Cursor::new(Vec::new());
        RgbaImage::from_pixel(20, 10, Rgba([180, 30, 9, 255]))
            .write_to(&mut png, ImageFormat::Png)?;
        page.clean_patches
            .push(CleanPatch::stage(clean_bounds, png.get_ref(), &[255; 200])?);
        let mut pixels = RgbaImage::new(44, 240);
        pixels.put_pixel(0, 20, Rgba([0, 210, 99, 255]));
        page.paint_tiles.push(Tile::stage(
            PixelRect {
                x: 256,
                y: 0,
                width: 44,
                height: 240,
            },
            &pixels,
        )?);
        let id = page.id;
        let prepared = project::load_page(&page, None)?;
        editor.pages.push(page);
        editor.show_page(&ctx, id, prepared);
        editor.add_text(250, 17);
        editor.lettering[0].text = "หมึก".into();
        editor.lettering[0].fill_color = [12, 20, 60, 192];
        let frame = editor.lettering[0].id;

        let paint_texture = editor.page.as_ref().unwrap().paint[&(256, 0)].1.id();
        let canvas_displays_paint = |editor: &mut Editor| {
            let mut output = ctx.run_ui(
                egui::RawInput {
                    screen_rect: Some(Rect::from_min_size(Pos2::ZERO, vec2(364.0, 304.0))),
                    ..Default::default()
                },
                |ui| editor.canvas(ui),
            );
            output.textures_delta.clear();
            ctx.tessellate(output.shapes, output.pixels_per_point)
                .iter()
                .any(|primitive| matches!(&primitive.primitive, egui::epaint::Primitive::Mesh(mesh) if mesh.texture_id == paint_texture))
        };
        assert!(canvas_displays_paint(&mut editor));
        let area = draw_canvas(&ctx, &mut editor, Modifiers::NONE, vec![]);
        let point = area.min + vec2(256.5, 20.5) * (area.width() / 300.0);
        let click = |editor: &mut Editor, modifiers| {
            draw_canvas(
                &ctx,
                editor,
                modifiers,
                vec![
                    egui::Event::PointerMoved(point),
                    pointer_button(point, true, modifiers),
                ],
            );
            draw_canvas(
                &ctx,
                editor,
                modifiers,
                vec![pointer_button(point, false, modifiers)],
            );
        };
        assert_eq!(editor.sample_page_color((0, 0))?, [255; 3]);
        assert_eq!(editor.sample_page_color((256, 20))?, [0, 210, 99]);
        editor.color.average = true;
        assert_eq!(editor.sample_page_color((255, 20))?, [160, 50, 19]);
        editor.color.average = false;
        editor.use_paint_tool(ViewTool::Brush, &ctx);
        click(&mut editor, Modifiers::ALT);
        assert_eq!(editor.paint.settings.color, [0, 210, 99]);
        assert!(editor.tool == ViewTool::Brush);
        assert_eq!(editor.pages[0].paint_tiles.len(), 1);
        editor.toggle_paint_compare(&ctx);
        assert!(editor.color.compare);
        assert!(!canvas_displays_paint(&mut editor));
        assert!(editor.tool == ViewTool::Select);
        editor.use_paint_tool(ViewTool::Eyedropper, &ctx);
        click(&mut editor, Modifiers::NONE);
        assert_eq!(editor.paint.settings.color, [180, 30, 9]);
        assert_eq!(editor.sample_page_color((256, 20))?, [180, 30, 9]);

        let anchor = Id::unique("fill-swatch");
        let popup = anchor.with("popup");
        let undo = editor.undo.len();
        editor.begin_color_pick(&ctx, Target::Fill(frame), anchor, popup, false);
        click(&mut editor, Modifiers::NONE);
        assert_eq!(editor.lettering[0].fill_color, [180, 30, 9, 192]);
        assert_eq!(editor.undo.len(), undo + 1);
        assert!(ctx.memory(|memory| memory.has_focus(anchor)));
        assert!(egui::Popup::is_id_open(&ctx, popup));

        let outline = editor.lettering[0].outline_color;
        editor.begin_color_pick(&ctx, Target::Outline(frame), anchor, popup, false);
        draw_canvas(
            &ctx,
            &mut editor,
            Modifiers::NONE,
            vec![egui::Event::Key {
                key: Key::Escape,
                physical_key: Some(Key::Escape),
                pressed: true,
                repeat: false,
                modifiers: Modifiers::NONE,
            }],
        );
        assert_eq!(editor.lettering[0].outline_color, outline);
        assert_eq!(editor.undo.len(), undo + 1);
        assert!(ctx.memory(|memory| memory.has_focus(anchor)));

        editor.begin_color_pick(&ctx, Target::Outline(frame), anchor, popup, false);
        draw_canvas(
            &ctx,
            &mut editor,
            Modifiers::NONE,
            vec![egui::Event::Key {
                key: Key::Enter,
                physical_key: Some(Key::Enter),
                pressed: true,
                repeat: false,
                modifiers: Modifiers::NONE,
            }],
        );
        assert_eq!(&editor.lettering[0].outline_color[..3], &[180, 30, 9]);
        assert_eq!(editor.lettering[0].outline_color[3], outline[3]);
        editor.undo();
        editor.undo();
        assert_eq!(editor.lettering[0].fill_color, [12, 20, 60, 192]);
        assert_eq!(editor.lettering[0].outline_color, outline);
        editor.use_paint_tool(ViewTool::Eraser, &ctx);
        assert!(!editor.color.compare);
        assert!(canvas_displays_paint(&mut editor));
        assert_eq!(editor.sample_page_color((256, 20))?, [0, 210, 99]);
        Ok(())
    }

    #[test]
    fn floating_color_swatch_and_eyedropper_stay_active_outside_properties_tab() -> Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("floating-color.png");
        RgbaImage::from_pixel(300, 240, Rgba([40, 120, 200, 255])).save(&input)?;
        let mut page = ProjectPage::import(&input)?;
        let mut frame = crate::document::Lettering::at(300, 240, 20, 20);
        frame.text = "สีลอย".into();
        frame.fill_color = [10, 20, 30, 200];
        let frame_id = frame.id;
        let page_id = page.id;
        page.lettering.push(frame);
        let prepared = project::load_page(&page, None)?;
        editor.pages.push(page);
        editor.show_page(&ctx, page_id, prepared);
        editor.select_lettering(Some(frame_id), false);

        for tab in [
            crate::InspectorTab::Layers,
            crate::InspectorTab::Search,
            crate::InspectorTab::Story,
        ] {
            editor.inspector_tab = tab;

            // Floating color draft survives prune_color_draft outside Properties tab.
            let anchor = Id::unique("floating-fill-swatch");
            let popup = anchor.with("popup");
            let floating_owner = Pick {
                page: page_id,
                target: Target::Fill(frame_id),
                anchor,
                popup,
                floating: true,
            };
            let mut draft = ColorDraft::new(floating_owner, editor.lettering[0].fill_color);
            draft.hex = "#123456".into();
            draft.update_hex();
            editor.color.draft = Some(draft);
            egui::Popup::open_id(&ctx, popup);
            editor.prune_color_draft(&ctx);
            assert!(editor.color.draft.is_some());

            // Non-floating (Inspector) color draft is still pruned outside Properties tab.
            let inspector_owner = Pick {
                floating: false,
                ..floating_owner
            };
            editor.color.draft = Some(ColorDraft::new(
                inspector_owner,
                editor.lettering[0].fill_color,
            ));
            editor.prune_color_draft(&ctx);
            assert!(editor.color.draft.is_none());
        }

        // Eyedropper launched from floating toolbar works on Layers tab.
        editor.inspector_tab = crate::InspectorTab::Layers;
        let anchor = Id::unique("floating-fill-pick");
        let popup = anchor.with("popup");
        editor.begin_color_pick(&ctx, Target::Fill(frame_id), anchor, popup, true);
        let area = draw_canvas(&ctx, &mut editor, Modifiers::NONE, vec![]);
        assert!(editor.color.picking());
        let point = area.center();
        draw_canvas(
            &ctx,
            &mut editor,
            Modifiers::NONE,
            vec![
                egui::Event::PointerMoved(point),
                pointer_button(point, true, Modifiers::NONE),
            ],
        );
        draw_canvas(
            &ctx,
            &mut editor,
            Modifiers::NONE,
            vec![pointer_button(point, false, Modifiers::NONE)],
        );
        assert_eq!(editor.lettering[0].fill_color, [40, 120, 200, 200]);
        assert!(egui::Popup::is_id_open(&ctx, popup));
        Ok(())
    }
}
