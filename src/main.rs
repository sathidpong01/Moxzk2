#![cfg_attr(
    all(not(debug_assertions), target_os = "windows"),
    windows_subsystem = "windows"
)]

mod document;

use document::{Artwork, Layer, Lettering, TextRenderer};
use eframe::egui::{
    self, Color32, Key, Modifiers, Pos2, Rect, TextureHandle, Vec2, ViewportCommand,
};
use image::RgbaImage;
use std::{
    path::{Path, PathBuf},
    sync::{
        Arc,
        mpsc::{self, Receiver, TryRecvError},
    },
};

const SHELL: Color32 = Color32::from_rgb(33, 34, 39);
const INSPECTOR: Color32 = Color32::from_rgb(50, 51, 57);
const CANVAS: Color32 = Color32::from_rgb(23, 24, 29);
const BLUE: Color32 = Color32::from_rgb(107, 159, 255);
const ORANGE: Color32 = Color32::from_rgb(255, 154, 86);
const UV: Rect = Rect::from_min_max(Pos2::ZERO, Pos2::new(1.0, 1.0));

enum ViewTool {
    Select,
    Pan,
    Text,
}

struct PreparedArtwork {
    artwork: Artwork,
    canvas: RgbaImage,
    thumbnail: RgbaImage,
}

impl PreparedArtwork {
    fn open(path: &Path) -> document::Result<Self> {
        let artwork = Artwork::open(path)?;
        let canvas = artwork.preview(2_048);
        let thumbnail = artwork.preview(320);
        Ok(Self {
            artwork,
            canvas,
            thumbnail,
        })
    }
}

struct Page {
    artwork: Arc<Artwork>,
    canvas: TextureHandle,
    thumbnail: TextureHandle,
}

struct Editor {
    page: Option<Page>,
    opening: Option<Receiver<Result<PreparedArtwork, String>>>,
    exporting: Option<Receiver<Result<(), String>>>,
    lettering: Option<Lettering>,
    layer: Option<Arc<Layer>>,
    layer_texture: Option<TextureHandle>,
    renderer: TextRenderer,
    undo: Vec<Option<Lettering>>,
    redo: Vec<Option<Lettering>>,
    pending_edit: Option<Lettering>,
    relayout: bool,
    focus_editor: bool,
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
        Self {
            page: None,
            opening: None,
            exporting: None,
            lettering: None,
            layer: None,
            layer_texture: None,
            renderer: TextRenderer::new(),
            undo: Vec::new(),
            redo: Vec::new(),
            pending_edit: None,
            relayout: false,
            focus_editor: false,
            tool: ViewTool::Select,
            zoom: 1.0,
            pan: Vec2::ZERO,
            status: String::new(),
            problem: false,
            screenshot: None,
            probe_frames: 0,
        }
    }

    fn attach_page(&mut self, ctx: &egui::Context, prepared: PreparedArtwork) {
        self.page = Some(Page {
            artwork: Arc::new(prepared.artwork),
            canvas: texture(ctx, "original", &prepared.canvas),
            thumbnail: texture(ctx, "thumbnail", &prepared.thumbnail),
        });
        self.lettering = None;
        self.layer = None;
        self.layer_texture = None;
        self.pending_edit = None;
        self.focus_editor = false;
        self.undo.clear();
        self.redo.clear();
        self.tool = ViewTool::Select;
        self.fit_view();
        self.message("เปิดภาพแล้ว", false);
    }

    fn message(&mut self, text: impl Into<String>, problem: bool) {
        self.status = text.into();
        self.problem = problem;
    }

    fn open(&mut self, ctx: &egui::Context) {
        if self.opening.is_some() || self.exporting.is_some() {
            return;
        }
        if self
            .lettering
            .as_ref()
            .is_some_and(|frame| !frame.text.is_empty())
            && rfd::MessageDialog::new()
                .set_title("เปิดภาพใหม่")
                .set_description("การเปิดภาพใหม่จะแทนงานที่กำลังแก้อยู่ ต้องการดำเนินการต่อหรือไม่?")
                .set_buttons(rfd::MessageButtons::YesNo)
                .show()
                != rfd::MessageDialogResult::Yes
        {
            return;
        }
        let Some(path) = rfd::FileDialog::new()
            .set_title("นำเข้าภาพ")
            .add_filter("ภาพ", &["png", "jpg", "jpeg", "webp"])
            .pick_file()
        else {
            return;
        };
        let (tx, rx) = mpsc::channel();
        let ctx = ctx.clone();
        self.opening = Some(rx);
        self.message("กำลังเปิดภาพ…", false);
        std::thread::spawn(move || {
            let _ = tx.send(PreparedArtwork::open(&path).map_err(|error| error.to_string()));
            ctx.request_repaint();
        });
    }

    fn refresh_layer(&mut self, ctx: &egui::Context) {
        if !std::mem::take(&mut self.relayout) {
            return;
        }
        self.layer = self
            .lettering
            .as_ref()
            .map(|frame| Arc::new(self.renderer.render(frame)));
        self.layer_texture = self
            .layer
            .as_ref()
            .map(|layer| texture(ctx, "lettering", &layer.pixels));
    }

    fn add_text(&mut self, x: u32, y: u32) {
        let Some(page) = &self.page else { return };
        if self.lettering.is_some() {
            return;
        }
        self.lettering = Some(Lettering::at(
            page.artwork.pixels.width(),
            page.artwork.pixels.height(),
            x,
            y,
        ));
        self.undo.push(None);
        self.redo.clear();
        self.relayout = true;
        self.focus_editor = true;
        self.tool = ViewTool::Select;
    }

    fn end_edit(&mut self) {
        if let Some(before) = self.pending_edit.take()
            && self.lettering.as_ref() != Some(&before)
        {
            self.undo.push(Some(before));
            self.redo.clear();
        }
    }

    fn undo(&mut self) {
        self.end_edit();
        if let Some(previous) = self.undo.pop() {
            self.redo
                .push(std::mem::replace(&mut self.lettering, previous));
            self.relayout = true;
        }
    }

    fn redo(&mut self) {
        self.end_edit();
        if let Some(next) = self.redo.pop() {
            self.undo.push(std::mem::replace(&mut self.lettering, next));
            self.relayout = true;
        }
    }

    fn fit_text(&mut self) {
        self.end_edit();
        if let Some(frame) = self.lettering.as_mut() {
            let previous = frame.clone();
            if !self.renderer.fit(frame) {
                self.message("จัดข้อความไม่พอดี · ขยายกรอบหรือแก้ข้อความ", true);
                return;
            }
            if previous != *frame {
                self.undo.push(Some(previous));
                self.redo.clear();
                self.relayout = true;
            }
            self.message("ข้อความพอดีกับกรอบ", false);
        }
    }

    fn fit_view(&mut self) {
        self.pan = Vec2::ZERO;
        self.zoom = 1.0;
    }

    fn export(&mut self, ctx: &egui::Context) {
        if self.exporting.is_some() || self.opening.is_some() {
            return;
        }
        self.end_edit();
        self.refresh_layer(ctx);
        if self.layer.as_ref().is_some_and(|layer| layer.overflow) {
            self.message("ข้อความล้นกรอบ · กดจัดให้พอดีก่อนส่งออก", true);
            return;
        }
        let Some(page) = &self.page else { return };
        let stem = Path::new(&page.artwork.name)
            .file_stem()
            .unwrap_or_default()
            .to_string_lossy();
        let Some(path) = rfd::FileDialog::new()
            .set_title("ส่งออก PNG")
            .set_file_name(format!("{stem}-moxzk.png"))
            .add_filter("PNG", &["png"])
            .save_file()
        else {
            return;
        };
        let path = if !path
            .extension()
            .is_some_and(|extension| extension.eq_ignore_ascii_case("png"))
        {
            path.with_extension("png")
        } else {
            path
        };
        let (tx, rx) = mpsc::channel();
        let ctx = ctx.clone();
        let artwork = Arc::clone(&page.artwork);
        let layer = self.layer.clone();
        self.exporting = Some(rx);
        self.message("กำลังส่งออก PNG…", false);
        std::thread::spawn(move || {
            let _ = tx.send(
                document::export_png(&artwork, layer.as_deref(), &path)
                    .map_err(|error| error.to_string()),
            );
            ctx.request_repaint();
        });
    }

    fn inspector(&mut self, ui: &mut egui::Ui) {
        ui.heading("คุณสมบัติ");
        ui.add_space(8.0);
        let Some(frame) = self.lettering.as_mut() else {
            return;
        };
        let image = &self
            .page
            .as_ref()
            .expect("lettering belongs to a page")
            .artwork
            .pixels;
        let before = frame.clone();
        let translation_label = ui.label("คำแปล");
        let editor = ui
            .add(
                egui::TextEdit::multiline(&mut frame.text)
                    .id_salt("lettering-editor")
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
                    .set_char_range(Some(egui::text::CCursorRange::select_all_str(&frame.text)));
                egui::TextEdit::store_state(ui.ctx(), editor.id, state);
            }
            self.focus_editor = false;
        }
        if editor.changed() {
            self.pending_edit.get_or_insert_with(|| before.clone());
            self.relayout = true;
        }
        let before_fields = frame.clone();
        ui.add_space(10.0);
        ui.label("รูปแบบข้อความ");
        let mut fields_changed = false;
        egui::Grid::new("lettering-properties")
            .num_columns(2)
            .spacing([12.0, 8.0])
            .show(ui, |ui| {
                let fill_label = ui.label("สีข้อความ");
                fields_changed |= ui
                    .color_edit_button_srgba_unmultiplied(&mut frame.fill_color)
                    .labelled_by(fill_label.id)
                    .changed();
                ui.end_row();
                let outline_label = ui.label("สีเส้นขอบ");
                fields_changed |= ui
                    .color_edit_button_srgba_unmultiplied(&mut frame.outline_color)
                    .labelled_by(outline_label.id)
                    .changed();
                ui.end_row();
                ui.label("ขนาดตัวอักษร");
                fields_changed |= ui
                    .add(
                        egui::DragValue::new(&mut frame.size)
                            .range(document::MIN_FONT..=document::MAX_FONT)
                            .suffix(" px"),
                    )
                    .changed();
                ui.end_row();
                ui.label("ความหนาขอบ");
                fields_changed |= ui
                    .add(
                        egui::DragValue::new(&mut frame.outline)
                            .range(0..=document::MAX_OUTLINE)
                            .suffix(" px"),
                    )
                    .changed();
                ui.end_row();
                ui.label("ความกว้างกรอบ");
                fields_changed |= ui
                    .add(
                        egui::DragValue::new(&mut frame.width)
                            .range(1..=image.width() - frame.x)
                            .suffix(" px"),
                    )
                    .changed();
                ui.end_row();
                ui.label("ความสูงกรอบ");
                fields_changed |= ui
                    .add(
                        egui::DragValue::new(&mut frame.height)
                            .range(1..=image.height() - frame.y)
                            .suffix(" px"),
                    )
                    .changed();
                ui.end_row();
            });
        fields_changed |= ui.checkbox(&mut frame.underline, "ขีดเส้นใต้").changed();
        if fields_changed {
            self.end_edit();
            self.undo.push(Some(before_fields));
            self.redo.clear();
            self.relayout = true;
        } else if editor.lost_focus() {
            self.end_edit();
        }
        ui.add_space(10.0);
        if ui.button("จัดข้อความให้พอดี").clicked() {
            self.fit_text();
        }
        if self.layer.as_ref().is_some_and(|layer| layer.overflow) {
            ui.colored_label(ORANGE, "ข้อความล้นกรอบ");
        }
    }

    fn canvas(&mut self, ui: &mut egui::Ui) {
        if self.page.is_none() {
            ui.centered_and_justified(|ui| {
                if ui
                    .add(icon_action(
                        egui::include_image!("../assets/image-plus.svg"),
                        "นำเข้าภาพ",
                    ))
                    .clicked()
                {
                    self.open(ui.ctx());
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
        let page = self.page.as_ref().unwrap();
        let pixels = egui::vec2(
            page.artwork.pixels.width() as f32,
            page.artwork.pixels.height() as f32,
        );
        let fit = ((size.x - 64.0).max(1.0) / pixels.x).min((size.y - 64.0).max(1.0) / pixels.y);
        let space = canvas_shortcuts(ui.ctx()) && ui.input(|input| input.key_down(Key::Space));
        let panning = space || matches!(self.tool, ViewTool::Pan);
        if response.dragged_by(egui::PointerButton::Middle) || (panning && response.dragged()) {
            self.pan += ui.input(|input| input.pointer.delta());
        }
        if response.hovered() {
            let scroll = ui.input(|input| input.smooth_scroll_delta.y);
            if scroll != 0.0
                && let Some(pointer) = response.hover_pos()
            {
                let old_zoom = self.zoom;
                self.zoom = (self.zoom * (scroll * 0.004).exp()).clamp(0.25, 6.0);
                let before = pointer - area.center() - self.pan;
                self.pan += before * (1.0 - self.zoom / old_zoom);
            }
            if panning {
                ui.ctx().set_cursor_icon(egui::CursorIcon::Grab);
            } else if matches!(self.tool, ViewTool::Text) {
                ui.ctx().set_cursor_icon(egui::CursorIcon::Crosshair);
            }
        }
        let scale = self.zoom * fit;
        let rect = Rect::from_center_size(area.center() + self.pan, pixels * scale);
        painter.rect_filled(rect, 0, Color32::WHITE);
        painter.image(page.canvas.id(), rect, UV, Color32::WHITE);
        if let (Some(layer), Some(texture)) = (&self.layer, &self.layer_texture) {
            let origin = rect.min + egui::vec2(layer.x as f32, layer.y as f32) * scale;
            painter.with_clip_rect(area.intersect(rect)).image(
                texture.id(),
                Rect::from_min_size(origin, texture.resolution_vec2() * scale),
                UV,
                Color32::WHITE,
            );
        }

        if let Some(frame) = &self.lettering {
            let origin = rect.min + egui::vec2(frame.x as f32, frame.y as f32) * scale;
            let frame_rect = Rect::from_min_size(
                origin,
                egui::vec2(frame.width as f32, frame.height as f32) * scale,
            );
            let warning = self.layer.as_ref().is_some_and(|layer| layer.overflow);
            painter.with_clip_rect(area.intersect(rect)).rect_stroke(
                frame_rect,
                0,
                (1.0, if warning { ORANGE } else { BLUE }),
                egui::StrokeKind::Inside,
            );
            if response.double_clicked()
                && response
                    .interact_pointer_pos()
                    .is_some_and(|at| frame_rect.contains(at))
            {
                self.focus_editor = true;
            }
        } else if matches!(self.tool, ViewTool::Text)
            && response.clicked()
            && let Some(at) = response
                .interact_pointer_pos()
                .filter(|point| rect.contains(*point))
        {
            let source = (at - rect.min) / scale;
            self.add_text(source.x as u32, source.y as u32);
        }
    }

    fn probe(&mut self, ctx: &egui::Context, path: &Path, output: &Path) -> document::Result<()> {
        self.attach_page(ctx, PreparedArtwork::open(path)?);
        let page = &self.page.as_ref().unwrap().artwork.pixels;
        self.add_text(page.width() / 5, page.height() / 6);
        let frame = self.lettering.as_mut().unwrap();
        frame.text = "สักสองหรือสามเดือนก่อนมั้ง?\nน้ำ เก้าอี้ 123".into();
        frame.size = 144;
        frame.underline = true;
        frame.fill_color = [22, 55, 130, 255];
        frame.outline_color = [255, 249, 213, 255];
        frame.outline = 3;
        self.fit_text();
        if self.lettering.as_ref().unwrap().size >= 144 {
            return Err("The probe text was expected to shrink".into());
        }
        self.refresh_layer(ctx);
        self.focus_editor = false;
        document::export_png(
            &self.page.as_ref().unwrap().artwork,
            self.layer.as_deref(),
            &output.join("export.png"),
        )?;
        self.screenshot = Some(output.join("workspace.png"));
        Ok(())
    }
}

impl eframe::App for Editor {
    fn logic(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        if self.probe_frames == 0 && ctx.input(|input| input.viewport().close_requested()) {
            if self.exporting.is_some() {
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                self.message("รอให้ส่งออก PNG เสร็จก่อนปิด", false);
            } else if self
                .lettering
                .as_ref()
                .is_some_and(|frame| !frame.text.is_empty())
                && rfd::MessageDialog::new()
                    .set_title("ปิดหน้าต่าง")
                    .set_description("กล่องข้อความที่กำลังแก้อยู่จะหายเมื่อปิดหน้าต่าง ต้องการปิดหรือไม่?")
                    .set_buttons(rfd::MessageButtons::YesNo)
                    .show()
                    != rfd::MessageDialogResult::Yes
            {
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
            }
        }
        if let Some(result) = self.opening.as_ref().and_then(take_result) {
            self.opening = None;
            match result {
                Ok(page) => self.attach_page(ctx, page),
                Err(error) => self.message(format!("เปิดภาพไม่สำเร็จ · {error}"), true),
            }
        }
        if let Some(result) = self.exporting.as_ref().and_then(take_result) {
            self.exporting = None;
            match result {
                Ok(()) => self.message("ส่งออก PNG แล้ว", false),
                Err(error) => self.message(format!("ส่งออกไม่สำเร็จ · {error}"), true),
            }
        }
        let shortcut = |mods, key| ctx.input_mut(|input| input.consume_key(mods, key));
        if shortcut(Modifiers::CTRL, Key::O) {
            self.open(ctx);
        }
        if canvas_shortcuts(ctx) {
            if shortcut(Modifiers::CTRL, Key::Z) {
                self.undo();
            }
            if shortcut(Modifiers::CTRL, Key::Y)
                || shortcut(Modifiers::CTRL | Modifiers::SHIFT, Key::Z)
            {
                self.redo();
            }
            if shortcut(Modifiers::CTRL, Key::Num0) {
                self.fit_view();
            }
            if shortcut(Modifiers::NONE, Key::V) || shortcut(Modifiers::NONE, Key::Escape) {
                self.tool = ViewTool::Select;
            }
            if shortcut(Modifiers::NONE, Key::T) && self.page.is_some() && self.lettering.is_none()
            {
                self.tool = ViewTool::Text;
            }
            if shortcut(Modifiers::NONE, Key::Enter) && self.lettering.is_some() {
                self.focus_editor = true;
            }
        }
    }

    fn ui(&mut self, ui: &mut egui::Ui, _frame: &mut eframe::Frame) {
        let ctx = ui.ctx().clone();
        let has_page = self.page.is_some();
        egui::Panel::top("window-tools")
            .exact_size(42.0)
            .show(ui, |ui| {
                ui.horizontal_centered(|ui| {
                    ui.strong("MOXZK");
                    ui.add_space(12.0);
                    if ui
                        .add_enabled(
                            !self.undo.is_empty() || self.pending_edit.is_some(),
                            egui::Button::new("เลิกทำ"),
                        )
                        .clicked()
                    {
                        self.undo();
                    }
                    if ui
                        .add_enabled(!self.redo.is_empty(), egui::Button::new("ทำซ้ำ"))
                        .clicked()
                    {
                        self.redo();
                    }
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        if let Some(page) = &self.page {
                            ui.label(&page.artwork.name);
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
                });
            });
        egui::Panel::left("files").exact_size(48.0).show(ui, |ui| {
            let label = "นำเข้าภาพ · Ctrl+O";
            let open = ui
                .add(egui::Button::image(
                    egui::Image::new(egui::include_image!("../assets/image-plus.svg"))
                        .fit_to_exact_size(Vec2::splat(16.0)),
                ))
                .on_hover_text(label);
            open.widget_info(|| egui::WidgetInfo::labeled(egui::Role::Button, true, label));
            if open.clicked() {
                self.open(&ctx);
            }
        });
        egui::Panel::left("pages")
            .default_size(206.0)
            .min_size(116.0)
            .show(ui, |ui| {
                if let Some(page) = &self.page {
                    ui.strong("หน้า 1");
                    ui.add_space(8.0);
                    ui.add(
                        egui::Image::new((page.thumbnail.id(), page.thumbnail.resolution_vec2()))
                            .max_size(egui::vec2(ui.available_width(), 180.0))
                            .alt_text("รูปย่อหน้า 1"),
                    );
                }
            });
        egui::Panel::right("inspector")
            .default_size(350.0)
            .min_size(252.0)
            .frame(egui::Frame::side_top_panel(ui.style()).fill(INSPECTOR))
            .show(ui, |ui| {
                egui::ScrollArea::vertical().show(ui, |ui| self.inspector(ui));
            });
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
                            self.tool = ViewTool::Select;
                        }
                        if ui
                            .selectable_label(matches!(self.tool, ViewTool::Pan), "แพน")
                            .clicked()
                        {
                            self.tool = ViewTool::Pan;
                        }
                        if ui
                            .add_enabled(
                                self.lettering.is_none(),
                                icon_action(
                                    egui::include_image!("../assets/type.svg"),
                                    "เพิ่มข้อความ · T",
                                ),
                            )
                            .clicked()
                        {
                            self.tool = ViewTool::Text;
                        }
                        if ui.button("พอดีหน้า").clicked() {
                            self.fit_view();
                        }
                        if ui
                            .add_enabled(
                                self.exporting.is_none() && self.opening.is_none(),
                                egui::Button::new("ส่งออก PNG"),
                            )
                            .clicked()
                        {
                            self.export(&ctx);
                        }
                    });
                    ui.add_space(6.0);
                }
                self.refresh_layer(&ctx);
                self.canvas(ui);
            });

        if self.screenshot.is_some() && self.probe_frames < 3 {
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

fn canvas_shortcuts(ctx: &egui::Context) -> bool {
    !ctx.egui_wants_keyboard_input()
        || ctx.memory(|memory| memory.has_focus(egui::Id::unique("page-canvas")))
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

fn main() -> document::Result<()> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let probe = match args.as_slice() {
        [] => None,
        [flag, path, output] if flag == "--probe" => {
            let output = PathBuf::from(output);
            std::fs::create_dir(&output)?;
            Some((PathBuf::from(path), output))
        }
        _ => return Err("usage: moxzk [--probe IMAGE NEW_OUTPUT_DIRECTORY]".into()),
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
            if let Some((path, output)) = probe {
                editor
                    .probe(&creation.egui_ctx, &path, &output)
                    .map_err(|error| std::io::Error::other(error.to_string()))?;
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
    fn inspector_focus_selects_thai_text_and_editing_invalidates_redo() {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let pixels = RgbaImage::new(300, 240);
        editor.attach_page(
            &ctx,
            PreparedArtwork {
                artwork: Artwork {
                    name: "fixture.png".into(),
                    pixels: pixels.clone(),
                },
                canvas: pixels,
                thumbnail: RgbaImage::new(32, 24),
            },
        );
        editor.add_text(12, 12);
        let original = "สักสองหรือสามเดือนก่อนมั้ง?";
        editor.lettering.as_mut().unwrap().text = original.into();
        let mut abandoned = editor.lettering.clone();
        abandoned.as_mut().unwrap().text = "ข้อความที่จะทำซ้ำ".into();
        editor.redo.push(abandoned);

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
        assert_eq!(editor.lettering.as_ref().unwrap().text, replacement);
        editor.redo();
        assert_eq!(editor.lettering.as_ref().unwrap().text, replacement);
        editor.undo();
        assert_eq!(editor.lettering.as_ref().unwrap().text, original);

        ctx.memory_mut(|memory| memory.request_focus(egui::Id::unique("page-canvas")));
        assert!(canvas_shortcuts(&ctx));
    }
}
