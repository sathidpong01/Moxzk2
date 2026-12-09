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
}

#[derive(Clone, Copy)]
struct Pick {
    page: Uuid,
    target: Target,
    anchor: Id,
    popup: Id,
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
    cache: Option<SampleArea>,
}

impl ColorUi {
    pub fn reset_page(&mut self) {
        self.compare = false;
        self.pick = None;
        self.cache = None;
    }

    pub fn picking(&self) -> bool {
        self.pick.is_some()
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
        let popup = ui
            .scope_id()
            .with(("page-color", self.current_page(), target));
        let [r, g, b, _] = *value;
        let anchor = ui
            .add(
                egui::Button::new("")
                    .fill(Color32::from_rgb(r, g, b))
                    .min_size(vec2(34.0, ui.spacing().interact_size.y)),
            )
            .accessible_name(label)
            .on_hover_text(label);
        let mut changed = false;
        let mut sample = false;
        egui::Popup::menu(&anchor)
            .id(popup)
            .close_behavior(egui::PopupCloseBehavior::CloseOnClickOutside)
            .show(|ui| {
                use egui::color_picker::{Alpha, color_picker_hsva_2d};
                use egui::ecolor::Hsva;
                ui.spacing_mut().slider_width = 250.0;
                let state = popup.with("hsva");
                let mut color = ui
                    .data_mut(|data| data.get_temp::<([u8; 4], Hsva)>(state))
                    .filter(|(previous, _)| previous == value)
                    .map_or_else(|| Hsva::from_srgba_unmultiplied(*value), |(_, color)| color);
                let alpha = if target == Target::Brush {
                    Alpha::Opaque
                } else {
                    Alpha::OnlyBlend
                };
                if color_picker_hsva_2d(ui, &mut color, alpha) {
                    *value = color.to_srgba_unmultiplied();
                    changed = true;
                }
                ui.data_mut(|data| data.insert_temp(state, (*value, color)));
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
            });
        if sample {
            self.begin_color_pick(ui.ctx(), target, anchor.id, popup);
        }
        changed
    }

    pub(super) fn begin_color_pick(
        &mut self,
        ctx: &egui::Context,
        target: Target,
        anchor: Id,
        popup: Id,
    ) {
        let Some(page) = self.current_page() else {
            return;
        };
        self.finish_drag();
        self.end_edit();
        self.paint.cancel();
        egui::Popup::close_id(ctx, popup);
        self.color.pick = Some(Pick {
            page,
            target,
            anchor,
            popup,
        });
        ctx.memory_mut(|memory| memory.request_focus(Id::unique("page-canvas")));
    }

    fn finish_color_pick(&mut self, ctx: &egui::Context, picked: Option<[u8; 3]>) {
        let request = self.color.pick.take();
        let target = request.map_or(Target::Brush, |request| request.target);
        if let Some(rgb) = picked {
            match target {
                Target::Brush => self.paint.settings.color = rgb,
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
            && (Some(pick.page) != self.current_page()
                || self.inspector_tab != super::InspectorTab::Properties
                || match pick.target {
                    Target::Brush => false,
                    Target::Fill(id) | Target::Outline(id) => self.single_selection() != Some(id),
                })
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
        editor.begin_color_pick(&ctx, Target::Fill(frame), anchor, popup);
        click(&mut editor, Modifiers::NONE);
        assert_eq!(editor.lettering[0].fill_color, [180, 30, 9, 192]);
        assert_eq!(editor.undo.len(), undo + 1);
        assert!(ctx.memory(|memory| memory.has_focus(anchor)));
        assert!(egui::Popup::is_id_open(&ctx, popup));

        let outline = editor.lettering[0].outline_color;
        editor.begin_color_pick(&ctx, Target::Outline(frame), anchor, popup);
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

        editor.begin_color_pick(&ctx, Target::Outline(frame), anchor, popup);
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
}
