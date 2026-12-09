use super::{Editor, UV, ViewTool, egui, texture};
use crate::{
    document::{PixelRect, Result},
    paint::{Change, Origin, Settings, Stroke, Tile},
    project,
};
use egui::{Color32, Event, PointerButton, Pos2, Rect, Response, TextureHandle, Ui, vec2};
use std::collections::{HashMap, HashSet};

pub(super) type Tiles = HashMap<Origin, (Tile, TextureHandle)>;

#[derive(Default)]
pub(super) struct PaintUi {
    pub(super) settings: Settings,
    draft: Option<Stroke>,
    preview: HashMap<Origin, (PixelRect, TextureHandle)>,
}

impl PaintUi {
    pub fn active(&self) -> bool {
        self.draft.is_some()
    }

    pub fn cancel(&mut self) {
        self.draft = None;
        self.preview.clear();
    }

    pub fn radius(&self) -> f32 {
        self.settings.size as f32 / 2.0
    }
}

impl Editor {
    pub(super) fn use_paint_tool(&mut self, tool: ViewTool, ctx: &egui::Context) {
        self.finish_drag();
        self.end_edit();
        self.paint.cancel();
        self.tool = tool;
        if tool.paints() {
            self.color.compare = false;
        }
        ctx.memory_mut(|memory| memory.request_focus(egui::Id::unique("page-canvas")));
    }

    pub(super) fn paint_controls(&mut self, ui: &mut Ui) {
        ui.separator();
        ui.heading("เก็บรอยภาพ");
        ui.horizontal(|ui| {
            self.paint_button(
                ui,
                ViewTool::Brush,
                egui::include_image!("../assets/paint-brush.svg"),
                "แปรงทาสี · B",
            );
            let [r, g, b] = self.paint.settings.color;
            let mut color = [r, g, b, 255];
            if self.color_swatch(ui, crate::color_ui::Target::Brush, &mut color, "สีแปรง")
            {
                let [r, g, b, _] = color;
                self.paint.settings.color = [r, g, b];
            }
            self.paint_button(
                ui,
                ViewTool::Eraser,
                egui::include_image!("../assets/paint-eraser.svg"),
                "ยางลบสีที่ทา · E",
            );
            self.paint_compare_button(ui);
        });
        let settings = &mut self.paint.settings;
        ui.add(
            egui::Slider::new(&mut settings.size, 1..=512)
                .text("ขนาด")
                .suffix(" px"),
        );
        ui.add(
            egui::Slider::new(&mut settings.hardness, 0..=100)
                .text("ความแข็ง")
                .suffix("%"),
        );
        ui.add(
            egui::Slider::new(&mut settings.opacity, 1..=100)
                .text("ความทึบ")
                .suffix("%"),
        );
    }

    fn paint_button(
        &mut self,
        ui: &mut Ui,
        tool: ViewTool,
        icon: egui::ImageSource<'_>,
        label: &str,
    ) {
        let icon = egui::Image::new(icon).fit_to_exact_size(egui::Vec2::splat(16.0));
        if ui
            .add(egui::Button::image(icon).selected(self.tool == tool))
            .accessible_name(label)
            .on_hover_text(label)
            .clicked()
        {
            let tool = if self.tool == tool {
                ViewTool::Select
            } else {
                tool
            };
            self.use_paint_tool(tool, ui.ctx());
        }
    }

    pub(super) fn paint_input(
        &mut self,
        ui: &Ui,
        response: &Response,
        rect: Rect,
        scale: f32,
        editable: bool,
    ) {
        if !editable || !self.tool.paints() || !ui.input(|input| input.focused) {
            self.paint.cancel();
            return;
        }
        let area = response.rect.intersect(rect);
        let claimed = response.contains_pointer()
            || response.is_pointer_button_down_on()
            || response.clicked();
        let mut changed = HashSet::new();
        for event in ui.input(|input| input.events.clone()) {
            match event {
                Event::PointerButton {
                    pos,
                    button: PointerButton::Primary,
                    pressed: true,
                    modifiers,
                } if claimed && area.contains(pos) && !modifiers.alt => {
                    response.request_focus();
                    changed.clear();
                    self.paint.cancel();
                    if let Some(page) = self
                        .current_page()
                        .and_then(|id| self.pages.iter().find(|page| page.id == id))
                    {
                        self.paint.draft = Some(Stroke::new(
                            page.dimensions(),
                            self.paint.settings,
                            self.tool == ViewTool::Eraser,
                            &page.paint_tiles,
                        ));
                    }
                    changed.extend(self.add_paint_point(pos, rect, scale));
                }
                Event::PointerMoved(pos) if self.paint.active() => {
                    changed.extend(self.add_paint_point(pos, rect, scale));
                }
                Event::PointerButton {
                    pos,
                    button: PointerButton::Primary,
                    pressed: false,
                    ..
                } if self.paint.active() => {
                    changed.extend(self.add_paint_point(pos, rect, scale));
                    self.update_paint_preview(ui.ctx(), std::mem::take(&mut changed));
                    if let Some(draft) = self.paint.draft.take() {
                        match draft
                            .complete()
                            .and_then(|(before, after)| self.commit_paint(before, after))
                        {
                            Ok(()) => self.refresh_paint(ui.ctx()),
                            Err(error) => {
                                self.message(format!("บันทึกชั้น Paint ไม่สำเร็จ · {error}"), true)
                            }
                        }
                    }
                    self.paint.cancel();
                }
                Event::PointerGone => self.paint.cancel(),
                _ => {}
            }
        }
        if ui.input(|input| input.pointer.primary_down()) {
            self.update_paint_preview(ui.ctx(), changed);
        } else {
            self.paint.cancel();
        }
    }

    fn add_paint_point(&mut self, pos: Pos2, rect: Rect, scale: f32) -> HashSet<Origin> {
        let (Some(page), Some(draft)) = (self.current_page(), &mut self.paint.draft) else {
            return HashSet::new();
        };
        let point = (pos - rect.min) / scale;
        let source = self.project.as_ref().or_else(|| {
            self.recovery
                .active
                .as_ref()
                .and_then(|draft| draft.saved.as_ref())
        });
        match draft.add([point.x, point.y], |tile| {
            project::read_paint_tile(page, tile, source)
        }) {
            Ok(changed) => changed,
            Err(error) => {
                self.paint.cancel();
                self.message(format!("เปิดชั้น Paint ไม่สำเร็จ · {error}"), true);
                HashSet::new()
            }
        }
    }

    fn update_paint_preview(&mut self, ctx: &egui::Context, changed: HashSet<Origin>) {
        let Some(draft) = &self.paint.draft else {
            return;
        };
        for origin in changed {
            let (bounds, pixels) = draft.preview(origin);
            if let Some((_, preview)) = self.paint.preview.get_mut(&origin) {
                preview.set(
                    egui::ColorImage::from_rgba_unmultiplied(
                        [pixels.width() as usize, pixels.height() as usize],
                        pixels.as_raw(),
                    ),
                    egui::TextureOptions::LINEAR,
                );
            } else {
                self.paint
                    .preview
                    .insert(origin, (bounds, texture(ctx, "draft-paint", pixels)));
            }
        }
    }

    fn commit_paint(&mut self, before: Change, after: Change) -> Result<()> {
        if after.is_empty() {
            return Ok(());
        }
        let id = self.current_page().ok_or("ไม่พบหน้าที่กำลังแก้ไข")?;
        let page = self
            .pages
            .iter_mut()
            .find(|page| page.id == id)
            .ok_or("ไม่พบหน้าที่กำลังแก้ไข")?;
        let revert = after.apply(&mut page.paint_tiles);
        if let Err(error) = project::check_clean_budget(&self.pages, |_| 0) {
            let page = self
                .pages
                .iter_mut()
                .find(|page| page.id == id)
                .expect("current page exists");
            revert.apply(&mut page.paint_tiles);
            return Err(error);
        }
        self.record_applied(super::PageChange::Paint(before));
        Ok(())
    }

    pub(super) fn refresh_paint(&mut self, ctx: &egui::Context) {
        let Some(view) = &self.page else { return };
        let Some(page) = self.pages.iter().find(|page| page.id == view.id) else {
            return;
        };
        if page.paint_tiles.is_empty() {
            self.color.compare = false;
        }
        if view.paint.len() == page.paint_tiles.len()
            && page.paint_tiles.iter().all(|tile| {
                view.paint
                    .get(&tile.origin())
                    .is_some_and(|(old, _)| old == tile)
            })
        {
            return;
        }
        let source = self.artwork_source();
        let updated = page
            .paint_tiles
            .iter()
            .map(|tile| {
                let origin = tile.origin();
                let preview = if let Some((existing, preview)) =
                    view.paint.get(&origin).filter(|(old, _)| old == tile)
                {
                    return Ok((origin, (existing.clone(), preview.clone())));
                } else if let Some((_, preview)) = self.paint.preview.get(&origin) {
                    preview.clone()
                } else {
                    let png = project::read_paint_tile(page.id, tile, source)?;
                    texture(ctx, "page-paint", &tile.decode(&png)?)
                };
                Ok((origin, (tile.clone(), preview)))
            })
            .collect::<Result<Tiles>>();
        match updated {
            Ok(tiles) => self.page.as_mut().unwrap().paint = tiles,
            Err(error) => self.message(format!("แสดงชั้น Paint ไม่สำเร็จ · {error}"), true),
        }
    }

    pub(super) fn draw_paint(&self, painter: &egui::Painter, rect: Rect, scale: f32) {
        if self.color.compare {
            return;
        }
        let Some(view) = &self.page else { return };
        let draw = |bounds: PixelRect, texture: &TextureHandle| {
            let area = Rect::from_min_size(
                rect.min + vec2(bounds.x as f32, bounds.y as f32) * scale,
                vec2(bounds.width as f32, bounds.height as f32) * scale,
            );
            if area.intersects(painter.clip_rect()) {
                painter.image(texture.id(), area, UV, Color32::WHITE);
            }
        };
        for (origin, (tile, texture)) in &view.paint {
            if !self.paint.preview.contains_key(origin) {
                draw(tile.bounds, texture);
            }
        }
        for (bounds, texture) in self.paint.preview.values() {
            draw(*bounds, texture);
        }
    }
}
