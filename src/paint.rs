use eframe::egui::{self, Color32, Pos2, Rect, Sense, Stroke, StrokeKind, Vec2};
use image::{Rgba, RgbaImage};
use std::collections::HashMap;

pub const TILE_SIZE: u32 = 256;
pub const TILE_BYTES: usize = (TILE_SIZE * TILE_SIZE * 4) as usize;
pub const MIN_BRUSH_SIZE: f32 = 1.0;
pub const MAX_BRUSH_SIZE: f32 = 512.0;
pub const MIN_OPACITY: f32 = 0.01;

const BUTTON_BG: Color32 = Color32::from_rgb(50, 51, 57);
const BUTTON_HOVER: Color32 = Color32::from_rgb(64, 66, 74);
const BUTTON_ACTIVE: Color32 = Color32::from_rgb(56, 92, 152);
const BUTTON_ACTIVE_BORDER: Color32 = Color32::from_rgb(107, 159, 255);
const ICON_ENABLED: Color32 = Color32::from_rgb(230, 232, 238);
const ICON_DISABLED: Color32 = Color32::from_rgb(112, 116, 126);
const SEPARATOR_COLOR: Color32 = Color32::from_rgb(76, 79, 88);
const META_TEXT: Color32 = Color32::from_rgb(168, 173, 184);

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum PaintTool {
    Brush,
    Eraser,
    Eyedropper,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct PaintSettings {
    pub color: [u8; 4],
    pub size: f32,
    pub hardness: f32,
    pub opacity: f32,
    pub compare_before: bool,
}

impl Default for PaintSettings {
    fn default() -> Self {
        Self {
            color: [255, 255, 255, 255],
            size: 24.0,
            hardness: 1.0,
            opacity: 1.0,
            compare_before: false,
        }
    }
}

impl PaintSettings {
    pub fn clamp_in_place(&mut self) {
        if !self.size.is_finite() {
            self.size = 24.0;
        }
        if !self.hardness.is_finite() {
            self.hardness = 1.0;
        }
        if !self.opacity.is_finite() {
            self.opacity = 1.0;
        }
        self.size = self.size.clamp(MIN_BRUSH_SIZE, MAX_BRUSH_SIZE);
        self.hardness = self.hardness.clamp(0.0, 1.0);
        self.opacity = self.opacity.clamp(MIN_OPACITY, 1.0);
    }

    pub fn clamped(mut self) -> Self {
        self.clamp_in_place();
        self
    }
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct PaintUiEvent {
    pub tool_changed: Option<Option<PaintTool>>,
    pub color_changed: bool,
    pub compare_toggled: Option<bool>,
    pub settings_changed: bool,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct PaintTileDiff {
    pub tile: (u32, u32),
    pub before: Option<Vec<u8>>,
    pub after: Option<Vec<u8>>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct PaintUndoDiff {
    pub tiles: Vec<PaintTileDiff>,
    pub is_eraser: bool,
}

impl PaintUndoDiff {
    pub fn is_empty(&self) -> bool {
        self.tiles.is_empty()
    }
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct PaintLayer {
    tiles: HashMap<(u32, u32), Vec<u8>>,
}

impl PaintLayer {
    pub fn new() -> Self {
        Self {
            tiles: HashMap::new(),
        }
    }

    #[allow(dead_code)]
    pub fn from_tiles(tiles: HashMap<(u32, u32), Vec<u8>>) -> Self {
        Self { tiles }
    }

    pub fn is_empty(&self) -> bool {
        self.tiles.is_empty()
    }

    #[allow(dead_code)]
    pub fn tile_count(&self) -> usize {
        self.tiles.len()
    }

    #[allow(dead_code)]
    pub fn tiles(&self) -> &HashMap<(u32, u32), Vec<u8>> {
        &self.tiles
    }

    #[allow(dead_code)]
    pub fn clear(&mut self) {
        self.tiles.clear();
    }

    pub fn tile(&self, tx: u32, ty: u32) -> Option<&[u8]> {
        self.tiles.get(&(tx, ty)).map(Vec::as_slice)
    }

    pub fn pixel(&self, x: u32, y: u32) -> [u8; 4] {
        let tx = x / TILE_SIZE;
        let ty = y / TILE_SIZE;
        let Some(tile) = self.tiles.get(&(tx, ty)) else {
            return [0, 0, 0, 0];
        };
        let lx = x % TILE_SIZE;
        let ly = y % TILE_SIZE;
        let idx = ((ly * TILE_SIZE + lx) * 4) as usize;
        if idx + 4 > tile.len() {
            return [0, 0, 0, 0];
        }
        [tile[idx], tile[idx + 1], tile[idx + 2], tile[idx + 3]]
    }

    pub fn apply_diff(&mut self, diff: &PaintUndoDiff) {
        for entry in &diff.tiles {
            match &entry.after {
                Some(bytes) => {
                    self.tiles.insert(entry.tile, bytes.clone());
                }
                None => {
                    self.tiles.remove(&entry.tile);
                }
            }
        }
    }

    pub fn revert_diff(&mut self, diff: &PaintUndoDiff) {
        for entry in &diff.tiles {
            match &entry.before {
                Some(bytes) => {
                    self.tiles.insert(entry.tile, bytes.clone());
                }
                None => {
                    self.tiles.remove(&entry.tile);
                }
            }
        }
    }

    pub fn composite_onto(&self, target: &mut RgbaImage) {
        self.composite_with_draft_onto(None, target);
    }

    pub fn composite_with_draft_onto(&self, draft: Option<&PaintStrokeDraft>, target: &mut RgbaImage) {
        let (width, height) = target.dimensions();
        if width == 0 || height == 0 {
            return;
        }
        for (&(tx, ty), tile) in &self.tiles {
            if draft.is_some_and(|d| d.contains_tile(tx, ty)) {
                continue;
            }
            composite_tile_onto(tx, ty, tile, target);
        }
        if let Some(draft) = draft {
            for (&(tx, ty), tile) in &draft.draft_tiles {
                composite_tile_onto(tx, ty, tile, target);
            }
        }
    }
}

pub struct PaintStrokeDraft {
    canvas_width: u32,
    canvas_height: u32,
    tool: PaintTool,
    color: [u8; 4],
    size: f32,
    hardness: f32,
    opacity: f32,
    last_point: Option<(f32, f32)>,
    original_tiles: HashMap<(u32, u32), Option<Vec<u8>>>,
    stroke_coverage: HashMap<(u32, u32), Vec<f32>>,
    draft_tiles: HashMap<(u32, u32), Vec<u8>>,
}

impl PaintStrokeDraft {
    pub fn begin(
        canvas_width: u32,
        canvas_height: u32,
        tool: PaintTool,
        settings: PaintSettings,
    ) -> Option<Self> {
        if !matches!(tool, PaintTool::Brush | PaintTool::Eraser)
            || canvas_width == 0
            || canvas_height == 0
        {
            return None;
        }
        let settings = settings.clamped();
        Some(Self {
            canvas_width,
            canvas_height,
            tool,
            color: settings.color,
            size: settings.size,
            hardness: settings.hardness,
            opacity: settings.opacity,
            last_point: None,
            original_tiles: HashMap::new(),
            stroke_coverage: HashMap::new(),
            draft_tiles: HashMap::new(),
        })
    }

    #[allow(dead_code)]
    pub fn tool(&self) -> PaintTool {
        self.tool
    }

    pub fn contains_tile(&self, tx: u32, ty: u32) -> bool {
        self.draft_tiles.contains_key(&(tx, ty))
    }

    #[allow(dead_code)]
    pub fn draft_tile(&self, tx: u32, ty: u32) -> Option<&[u8]> {
        self.draft_tiles.get(&(tx, ty)).map(Vec::as_slice)
    }

    #[allow(dead_code)]
    pub fn touched_tiles(&self) -> impl Iterator<Item = (u32, u32)> + '_ {
        self.draft_tiles.keys().copied()
    }

    pub fn pixel(&self, x: u32, y: u32, committed: &PaintLayer) -> [u8; 4] {
        let tx = x / TILE_SIZE;
        let ty = y / TILE_SIZE;
        if let Some(tile) = self.draft_tiles.get(&(tx, ty)) {
            let lx = x % TILE_SIZE;
            let ly = y % TILE_SIZE;
            let idx = ((ly * TILE_SIZE + lx) * 4) as usize;
            if idx + 4 <= tile.len() {
                return [tile[idx], tile[idx + 1], tile[idx + 2], tile[idx + 3]];
            }
        }
        committed.pixel(x, y)
    }

    pub fn add_point(&mut self, layer: &PaintLayer, x: f32, y: f32) {
        if !x.is_finite() || !y.is_finite() {
            return;
        }
        match self.last_point {
            None => {
                self.stamp_dab(layer, x, y);
            }
            Some((lx, ly)) => {
                let dx = x - lx;
                let dy = y - ly;
                let dist = dx.hypot(dy);
                if dist < 1e-4 {
                    return;
                }
                let radius = (self.size * 0.5).max(0.5);
                let step = (radius * 0.25).clamp(0.5, 8.0);
                let steps = (dist / step).ceil().max(1.0) as u32;
                for i in 1..=steps {
                    let t = i as f32 / steps as f32;
                    self.stamp_dab(layer, lx + dx * t, ly + dy * t);
                }
            }
        }
        self.last_point = Some((x, y));
    }

    fn stamp_dab(&mut self, layer: &PaintLayer, cx: f32, cy: f32) {
        let radius = (self.size * 0.5).max(0.5);
        let reach = radius + 1.0;

        let min_x = (cx - reach).floor().max(0.0) as i64;
        let min_y = (cy - reach).floor().max(0.0) as i64;
        let max_x = (cx + reach).ceil().min(self.canvas_width as f32) as i64;
        let max_y = (cy + reach).ceil().min(self.canvas_height as f32) as i64;
        if min_x >= max_x || min_y >= max_y {
            return;
        }

        let min_tx = (min_x as u32) / TILE_SIZE;
        let min_ty = (min_y as u32) / TILE_SIZE;
        let max_tx = ((max_x - 1) as u32) / TILE_SIZE;
        let max_ty = ((max_y - 1) as u32) / TILE_SIZE;

        let inner_radius = radius * self.hardness;
        let feather = (radius - inner_radius).max(1.0);
        let is_eraser = self.tool == PaintTool::Eraser;
        let brush_alpha = (f32::from(self.color[3]) / 255.0) * self.opacity;

        for ty in min_ty..=max_ty {
            let tile_origin_y = ty * TILE_SIZE;
            let py_start = (min_y as u32).max(tile_origin_y);
            let py_end = (max_y as u32).min(tile_origin_y + TILE_SIZE);

            for tx in min_tx..=max_tx {
                let key = (tx, ty);
                if !self.draft_tiles.contains_key(&key) {
                    let committed = layer.tile(tx, ty);
                    if is_eraser && committed.is_none() {
                        continue;
                    }
                    let orig_opt = committed.map(|s| s.to_vec());
                    let initial = orig_opt
                        .clone()
                        .unwrap_or_else(|| vec![0u8; TILE_BYTES]);
                    self.original_tiles.insert(key, orig_opt);
                    self.stroke_coverage
                        .insert(key, vec![0.0f32; (TILE_SIZE * TILE_SIZE) as usize]);
                    self.draft_tiles.insert(key, initial);
                }

                let tile_origin_x = tx * TILE_SIZE;
                let px_start = (min_x as u32).max(tile_origin_x);
                let px_end = (max_x as u32).min(tile_origin_x + TILE_SIZE);

                let orig_tile = self.original_tiles.get(&key).and_then(|o| o.as_deref());
                let coverage = self.stroke_coverage.get_mut(&key).unwrap();
                let draft = self.draft_tiles.get_mut(&key).unwrap();

                for py in py_start..py_end {
                    let ly = py - tile_origin_y;
                    let dy = (py as f32 + 0.5) - cy;
                    for px in px_start..px_end {
                        let lx = px - tile_origin_x;
                        let dx = (px as f32 + 0.5) - cx;
                        let dist = dx.hypot(dy);
                        if dist >= radius + 0.5 {
                            continue;
                        }

                        let dab_cov = if self.hardness >= 0.999 {
                            // Crisp edge with 1px antialiasing.
                            (radius + 0.5 - dist).clamp(0.0, 1.0)
                        } else if dist <= inner_radius {
                            1.0
                        } else {
                            let t = ((dist - inner_radius) / feather).clamp(0.0, 1.0);
                            1.0 - t * t * (3.0 - 2.0 * t)
                        };

                        if dab_cov <= 0.0 {
                            continue;
                        }

                        let cov_idx = (ly * TILE_SIZE + lx) as usize;
                        if dab_cov <= coverage[cov_idx] {
                            continue;
                        }
                        coverage[cov_idx] = dab_cov;

                        let byte_idx = cov_idx * 4;
                        let orig = match orig_tile {
                            Some(src) => [
                                src[byte_idx],
                                src[byte_idx + 1],
                                src[byte_idx + 2],
                                src[byte_idx + 3],
                            ],
                            None => [0, 0, 0, 0],
                        };

                        let out = if is_eraser {
                            let erase_strength = (dab_cov * self.opacity).clamp(0.0, 1.0);
                            let new_a = (f32::from(orig[3]) * (1.0 - erase_strength))
                                .round()
                                .clamp(0.0, 255.0) as u8;
                            if new_a == 0 {
                                [0, 0, 0, 0]
                            } else {
                                [orig[0], orig[1], orig[2], new_a]
                            }
                        } else {
                            let src_a = (dab_cov * brush_alpha).clamp(0.0, 1.0);
                            blend_src_over_straight(
                                [self.color[0], self.color[1], self.color[2]],
                                src_a,
                                orig,
                            )
                        };

                        draft[byte_idx] = out[0];
                        draft[byte_idx + 1] = out[1];
                        draft[byte_idx + 2] = out[2];
                        draft[byte_idx + 3] = out[3];
                    }
                }
            }
        }
    }

    pub fn cancel(self) {
        drop(self);
    }

    pub fn commit(mut self, layer: &mut PaintLayer) -> Option<PaintUndoDiff> {
        let mut diffs = Vec::new();
        let mut keys: Vec<(u32, u32)> = self.draft_tiles.keys().copied().collect();
        keys.sort_unstable_by_key(|&(tx, ty)| (ty, tx));

        for key in keys {
            let after_bytes = self.draft_tiles.remove(&key).unwrap();
            let before_opt = self.original_tiles.remove(&key).unwrap_or(None);

            let is_visible = after_bytes.chunks_exact(4).any(|px| px[3] != 0);
            let after_opt = if is_visible { Some(after_bytes) } else { None };

            if before_opt == after_opt {
                continue;
            }

            match &after_opt {
                Some(bytes) => {
                    layer.tiles.insert(key, bytes.clone());
                }
                None => {
                    layer.tiles.remove(&key);
                }
            }

            diffs.push(PaintTileDiff {
                tile: key,
                before: before_opt,
                after: after_opt,
            });
        }

        if diffs.is_empty() {
            None
        } else {
            Some(PaintUndoDiff {
                tiles: diffs,
                is_eraser: self.tool == PaintTool::Eraser,
            })
        }
    }
}

pub fn sample_eyedropper(
    base_artwork: &RgbaImage,
    paint: &PaintLayer,
    compare_before: bool,
    x: f32,
    y: f32,
) -> Option<[u8; 4]> {
    sample_eyedropper_with_draft(base_artwork, paint, None, compare_before, x, y)
}

pub fn sample_eyedropper_with_draft(
    base_artwork: &RgbaImage,
    paint: &PaintLayer,
    draft: Option<&PaintStrokeDraft>,
    compare_before: bool,
    x: f32,
    y: f32,
) -> Option<[u8; 4]> {
    if !x.is_finite() || !y.is_finite() || x < 0.0 || y < 0.0 {
        return None;
    }
    let px = x.floor() as u32;
    let py = y.floor() as u32;
    let (width, height) = base_artwork.dimensions();
    if px >= width || py >= height {
        return None;
    }

    let base = base_artwork.get_pixel(px, py).0;
    if compare_before {
        return Some(base);
    }

    let paint_px = match draft {
        Some(d) => d.pixel(px, py, paint),
        None => paint.pixel(px, py),
    };
    if paint_px[3] == 0 {
        return Some(base);
    }
    Some(blend_src_over_straight(
        [paint_px[0], paint_px[1], paint_px[2]],
        f32::from(paint_px[3]) / 255.0,
        base,
    ))
}

fn composite_tile_onto(tx: u32, ty: u32, tile: &[u8], target: &mut RgbaImage) {
    if tile.len() < TILE_BYTES {
        return;
    }
    let (width, height) = target.dimensions();
    let origin_x = tx.saturating_mul(TILE_SIZE);
    let origin_y = ty.saturating_mul(TILE_SIZE);
    if origin_x >= width || origin_y >= height {
        return;
    }
    let copy_w = TILE_SIZE.min(width - origin_x);
    let copy_h = TILE_SIZE.min(height - origin_y);

    for ly in 0..copy_h {
        let py = origin_y + ly;
        let row_offset = (ly * TILE_SIZE * 4) as usize;
        for lx in 0..copy_w {
            let idx = row_offset + (lx * 4) as usize;
            let alpha = tile[idx + 3];
            if alpha == 0 {
                continue;
            }
            let px = origin_x + lx;
            let dst = target.get_pixel(px, py).0;
            let out = if alpha == 255 {
                [tile[idx], tile[idx + 1], tile[idx + 2], 255]
            } else {
                blend_src_over_straight(
                    [tile[idx], tile[idx + 1], tile[idx + 2]],
                    f32::from(alpha) / 255.0,
                    dst,
                )
            };
            target.put_pixel(px, py, Rgba(out));
        }
    }
}

fn blend_src_over_straight(src_rgb: [u8; 3], src_a: f32, dst: [u8; 4]) -> [u8; 4] {
    if src_a <= 0.0 {
        return dst;
    }
    if src_a >= 1.0 {
        return [src_rgb[0], src_rgb[1], src_rgb[2], 255];
    }
    let dst_a = f32::from(dst[3]) / 255.0;
    let out_a = src_a + dst_a * (1.0 - src_a);
    if out_a <= 1e-6 {
        return [0, 0, 0, 0];
    }
    let inv = 1.0 / out_a;
    let r = ((f32::from(src_rgb[0]) * src_a + f32::from(dst[0]) * dst_a * (1.0 - src_a)) * inv)
        .round()
        .clamp(0.0, 255.0) as u8;
    let g = ((f32::from(src_rgb[1]) * src_a + f32::from(dst[1]) * dst_a * (1.0 - src_a)) * inv)
        .round()
        .clamp(0.0, 255.0) as u8;
    let b = ((f32::from(src_rgb[2]) * src_a + f32::from(dst[2]) * dst_a * (1.0 - src_a)) * inv)
        .round()
        .clamp(0.0, 255.0) as u8;
    let a = (out_a * 255.0).round().clamp(0.0, 255.0) as u8;
    [r, g, b, a]
}

pub fn paint_controls_ui(
    ui: &mut egui::Ui,
    settings: &mut PaintSettings,
    active_tool: &mut Option<PaintTool>,
    has_paint: bool,
) -> PaintUiEvent {
    let mut event = PaintUiEvent::default();
    settings.clamp_in_place();
    if !has_paint && settings.compare_before {
        settings.compare_before = false;
    }

    ui.vertical(|ui| {
        ui.spacing_mut().item_spacing.y = 7.0;
        ui.label(egui::RichText::new("เก็บรอยภาพ").strong().size(14.0));

        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = 4.0;

            let brush_selected = *active_tool == Some(PaintTool::Brush);
            if paint_icon_button(ui, brush_selected, true, "แปรงทาสี · B", draw_brush_icon)
                .clicked()
            {
                let next = if brush_selected {
                    None
                } else {
                    if settings.compare_before {
                        settings.compare_before = false;
                        event.compare_toggled = Some(false);
                    }
                    Some(PaintTool::Brush)
                };
                *active_tool = next;
                event.tool_changed = Some(next);
            }

            let mut swatch = Color32::from_rgba_unmultiplied(
                settings.color[0],
                settings.color[1],
                settings.color[2],
                255,
            );
            let color_resp = ui
                .color_edit_button_srgba(&mut swatch)
                .on_hover_text("สีแปรง");
            if color_resp.changed() {
                settings.color = [swatch.r(), swatch.g(), swatch.b(), 255];
                event.color_changed = true;
                event.settings_changed = true;
            }

            let eyedropper_selected = *active_tool == Some(PaintTool::Eyedropper);
            if paint_icon_button(
                ui,
                eyedropper_selected,
                true,
                "ดูดสีจากภาพ · I",
                draw_eyedropper_icon,
            )
            .clicked()
            {
                let next = if eyedropper_selected {
                    None
                } else {
                    Some(PaintTool::Eyedropper)
                };
                *active_tool = next;
                event.tool_changed = Some(next);
            }

            let eraser_selected = *active_tool == Some(PaintTool::Eraser);
            if paint_icon_button(
                ui,
                eraser_selected,
                true,
                "ยางลบสีที่ทา · E",
                draw_eraser_icon,
            )
            .clicked()
            {
                let next = if eraser_selected {
                    None
                } else {
                    if settings.compare_before {
                        settings.compare_before = false;
                        event.compare_toggled = Some(false);
                    }
                    Some(PaintTool::Eraser)
                };
                *active_tool = next;
                event.tool_changed = Some(next);
            }

            let (sep_rect, _) = ui.allocate_exact_size(Vec2::new(7.0, 24.0), Sense::hover());
            ui.painter().line_segment(
                [
                    Pos2::new(sep_rect.center().x, sep_rect.top() + 3.0),
                    Pos2::new(sep_rect.center().x, sep_rect.bottom() - 3.0),
                ],
                Stroke::new(1.0, SEPARATOR_COLOR),
            );

            let comparing = has_paint && settings.compare_before;
            let compare_tip = if !has_paint {
                "ดูภาพก่อนทาสี · ใช้ได้เมื่อหน้านี้มีรอยทา"
            } else if comparing {
                "ดูภาพหลังทาสี"
            } else {
                "ดูภาพก่อนทาสี"
            };
            let compare_resp = paint_icon_button(
                ui,
                comparing,
                has_paint,
                compare_tip,
                if comparing {
                    draw_eye_off_icon
                } else {
                    draw_eye_icon
                },
            );
            if compare_resp.clicked() && has_paint {
                settings.compare_before = !settings.compare_before;
                event.compare_toggled = Some(settings.compare_before);
                if settings.compare_before
                    && matches!(*active_tool, Some(PaintTool::Brush | PaintTool::Eraser))
                {
                    *active_tool = None;
                    event.tool_changed = Some(None);
                }
            }
        });

        let mut size_px = settings.size.round().clamp(MIN_BRUSH_SIZE, MAX_BRUSH_SIZE);
        if parameter_row(ui, "ขนาด", &mut size_px, MIN_BRUSH_SIZE..=MAX_BRUSH_SIZE, " px") {
            settings.size = size_px;
            event.settings_changed = true;
        }

        let mut hardness_pct = (settings.hardness * 100.0).round().clamp(0.0, 100.0);
        if parameter_row(ui, "ความแข็ง", &mut hardness_pct, 0.0..=100.0, " %") {
            settings.hardness = hardness_pct / 100.0;
            event.settings_changed = true;
        }

        let mut opacity_pct = (settings.opacity * 100.0).round().clamp(1.0, 100.0);
        if parameter_row(ui, "ความทึบ", &mut opacity_pct, 1.0..=100.0, " %") {
            settings.opacity = opacity_pct / 100.0;
            event.settings_changed = true;
        }
    });

    event
}

fn parameter_row(
    ui: &mut egui::Ui,
    label: &str,
    value: &mut f32,
    range: std::ops::RangeInclusive<f32>,
    suffix: &str,
) -> bool {
    let mut changed = false;
    ui.horizontal(|ui| {
        ui.spacing_mut().item_spacing.x = 8.0;
        ui.add_sized(
            Vec2::new(56.0, 24.0),
            egui::Label::new(egui::RichText::new(label).color(META_TEXT).size(12.5)),
        );
        let slider_w = (ui.available_width() - 82.0).max(60.0);
        ui.spacing_mut().slider_width = slider_w;
        if ui
            .add(
                egui::Slider::new(value, range.clone())
                    .show_value(false)
                    .step_by(1.0),
            )
            .changed()
        {
            changed = true;
        }
        if ui
            .add_sized(
                Vec2::new(72.0, 24.0),
                egui::DragValue::new(value)
                    .range(range)
                    .speed(1.0)
                    .fixed_decimals(0)
                    .suffix(suffix),
            )
            .changed()
        {
            changed = true;
        }
    });
    changed
}

fn paint_icon_button(
    ui: &mut egui::Ui,
    selected: bool,
    enabled: bool,
    tooltip: &str,
    draw_icon: fn(&egui::Painter, Rect, Color32),
) -> egui::Response {
    let sense = if enabled {
        Sense::click()
    } else {
        Sense::hover()
    };
    let (rect, response) = ui.allocate_exact_size(Vec2::splat(32.0), sense);
    if ui.is_rect_visible(rect) {
        let bg = if selected {
            BUTTON_ACTIVE
        } else if enabled && response.hovered() {
            BUTTON_HOVER
        } else {
            BUTTON_BG
        };
        let border = if selected {
            Stroke::new(1.0, BUTTON_ACTIVE_BORDER)
        } else {
            Stroke::NONE
        };
        ui.painter().rect(rect, 6.0, bg, border, StrokeKind::Inside);
        let fg = if enabled { ICON_ENABLED } else { ICON_DISABLED };
        draw_icon(ui.painter(), rect.shrink(7.0), fg);
    }
    response.on_hover_text(tooltip)
}

fn draw_brush_icon(painter: &egui::Painter, r: Rect, color: Color32) {
    let s = Stroke::new(1.6, color);
    let head = Rect::from_min_max(
        Pos2::new(r.left() + 2.0, r.top() + 1.0),
        Pos2::new(r.right() - 2.0, r.center().y),
    );
    painter.rect_stroke(head, 1.5, s, StrokeKind::Middle);
    painter.line_segment(
        [
            Pos2::new(r.center().x, r.center().y),
            Pos2::new(r.center().x, r.bottom() - 1.0),
        ],
        Stroke::new(2.2, color),
    );
}

fn draw_eyedropper_icon(painter: &egui::Painter, r: Rect, color: Color32) {
    let s = Stroke::new(1.6, color);
    painter.line_segment(
        [
            Pos2::new(r.left() + 2.0, r.bottom() - 2.0),
            Pos2::new(r.right() - 3.0, r.top() + 3.0),
        ],
        s,
    );
    painter.line_segment(
        [
            Pos2::new(r.center().x - 1.0, r.center().y - 3.0),
            Pos2::new(r.center().x + 3.0, r.center().y + 1.0),
        ],
        s,
    );
    painter.circle_filled(Pos2::new(r.right() - 2.5, r.top() + 2.5), 2.5, color);
}

fn draw_eraser_icon(painter: &egui::Painter, r: Rect, color: Color32) {
    let s = Stroke::new(1.6, color);
    let poly = vec![
        Pos2::new(r.left() + 5.0, r.bottom() - 2.0),
        Pos2::new(r.left() + 1.5, r.center().y + 1.0),
        Pos2::new(r.center().x + 1.0, r.top() + 2.0),
        Pos2::new(r.right() - 1.5, r.center().y - 1.5),
        Pos2::new(r.center().x + 2.0, r.bottom() - 2.0),
    ];
    painter.add(egui::Shape::closed_line(poly, s));
    painter.line_segment(
        [
            Pos2::new(r.left() + 2.0, r.bottom() - 2.0),
            Pos2::new(r.right() - 1.5, r.bottom() - 2.0),
        ],
        s,
    );
}

fn draw_eye_icon(painter: &egui::Painter, r: Rect, color: Color32) {
    let s = Stroke::new(1.5, color);
    let cy = r.center().y;
    let pts_top = vec![
        Pos2::new(r.left() + 1.0, cy),
        Pos2::new(r.center().x, r.top() + 3.0),
        Pos2::new(r.right() - 1.0, cy),
    ];
    let pts_bot = vec![
        Pos2::new(r.left() + 1.0, cy),
        Pos2::new(r.center().x, r.bottom() - 3.0),
        Pos2::new(r.right() - 1.0, cy),
    ];
    painter.add(egui::Shape::line(pts_top, s));
    painter.add(egui::Shape::line(pts_bot, s));
    painter.circle_stroke(r.center(), 2.5, s);
}

fn draw_eye_off_icon(painter: &egui::Painter, r: Rect, color: Color32) {
    draw_eye_icon(painter, r, color);
    painter.line_segment(
        [
            Pos2::new(r.left() + 2.0, r.top() + 2.0),
            Pos2::new(r.right() - 2.0, r.bottom() - 2.0),
        ],
        Stroke::new(1.7, color),
    );
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cross_tile_stroke_paints_both_tiles_and_draft_cancels_cleanly() {
        let mut layer = PaintLayer::new();
        let settings = PaintSettings {
            color: [220, 40, 60, 255],
            size: 20.0,
            hardness: 1.0,
            opacity: 1.0,
            compare_before: false,
        };

        // Draft stroke crossing the x=256 boundary (tile 0,0 -> tile 1,0).
        let mut canceled = PaintStrokeDraft::begin(600, 600, PaintTool::Brush, settings).unwrap();
        canceled.add_point(&layer, 248.0, 100.0);
        canceled.add_point(&layer, 264.0, 100.0);
        assert!(canceled.contains_tile(0, 0));
        assert!(canceled.contains_tile(1, 0));
        canceled.cancel();
        assert!(layer.is_empty(), "canceled draft must not mutate committed layer");

        // Now commit a real cross-tile stroke.
        let mut draft = PaintStrokeDraft::begin(600, 600, PaintTool::Brush, settings).unwrap();
        draft.add_point(&layer, 248.0, 100.0);
        draft.add_point(&layer, 264.0, 100.0);
        let diff = draft.commit(&mut layer).expect("expected non-empty diff");

        assert_eq!(layer.tile_count(), 2);
        assert_eq!(diff.tiles.len(), 2);
        assert!(!diff.is_eraser);
        assert_eq!(layer.pixel(250, 100), [220, 40, 60, 255]);
        assert_eq!(layer.pixel(255, 100), [220, 40, 60, 255]);
        assert_eq!(layer.pixel(256, 100), [220, 40, 60, 255]);
        assert_eq!(layer.pixel(262, 100), [220, 40, 60, 255]);
        assert_eq!(layer.pixel(10, 10), [0, 0, 0, 0]);
    }

    #[test]
    fn undo_diff_roundtrip_restores_before_and_after_states() {
        let mut layer = PaintLayer::new();
        let settings = PaintSettings {
            color: [30, 140, 250, 255],
            size: 16.0,
            hardness: 0.5,
            opacity: 0.8,
            compare_before: false,
        };

        let mut draft1 = PaintStrokeDraft::begin(512, 512, PaintTool::Brush, settings).unwrap();
        draft1.add_point(&layer, 255.0, 255.0);
        let diff1 = draft1.commit(&mut layer).expect("first stroke diff");
        let after_first = layer.clone();

        let settings2 = PaintSettings {
            color: [250, 200, 10, 255],
            size: 10.0,
            hardness: 1.0,
            opacity: 1.0,
            compare_before: false,
        };
        let mut draft2 = PaintStrokeDraft::begin(512, 512, PaintTool::Brush, settings2).unwrap();
        draft2.add_point(&layer, 255.0, 255.0);
        let diff2 = draft2.commit(&mut layer).expect("second stroke diff");
        let after_second = layer.clone();
        assert_ne!(after_first, after_second);

        layer.revert_diff(&diff2);
        assert_eq!(layer, after_first);

        layer.revert_diff(&diff1);
        assert!(layer.is_empty());

        layer.apply_diff(&diff1);
        assert_eq!(layer, after_first);

        layer.apply_diff(&diff2);
        assert_eq!(layer, after_second);
    }

    #[test]
    fn eraser_reduces_alpha_and_prunes_fully_erased_tiles() {
        let mut layer = PaintLayer::new();
        let brush = PaintSettings {
            color: [255, 255, 255, 255],
            size: 12.0,
            hardness: 1.0,
            opacity: 1.0,
            compare_before: false,
        };

        let mut paint = PaintStrokeDraft::begin(300, 300, PaintTool::Brush, brush).unwrap();
        paint.add_point(&layer, 50.0, 50.0);
        paint.commit(&mut layer).expect("paint diff");
        assert_eq!(layer.pixel(50, 50)[3], 255);

        // Partial opacity eraser reduces alpha.
        let half_eraser = PaintSettings {
            size: 12.0,
            hardness: 1.0,
            opacity: 0.5,
            ..brush
        };
        let mut erase1 = PaintStrokeDraft::begin(300, 300, PaintTool::Eraser, half_eraser).unwrap();
        erase1.add_point(&layer, 50.0, 50.0);
        let diff1 = erase1.commit(&mut layer).expect("partial erase diff");
        assert!(diff1.is_eraser);
        let mid_alpha = layer.pixel(50, 50)[3];
        assert!((120..=135).contains(&mid_alpha), "expected ~128 alpha, got {mid_alpha}");

        // Full eraser over entire dab removes the tile completely.
        let full_eraser = PaintSettings {
            size: 32.0,
            hardness: 1.0,
            opacity: 1.0,
            ..brush
        };
        let mut erase2 = PaintStrokeDraft::begin(300, 300, PaintTool::Eraser, full_eraser).unwrap();
        erase2.add_point(&layer, 50.0, 50.0);
        let diff2 = erase2.commit(&mut layer).expect("full erase diff");
        assert!(layer.is_empty(), "fully erased tile should be pruned");

        // Reverting full erase restores partial-alpha tile.
        layer.revert_diff(&diff2);
        assert_eq!(layer.pixel(50, 50)[3], mid_alpha);
    }

    #[test]
    fn eyedropper_samples_pre_lettering_composited_artwork_and_respects_compare() {
        let mut base = RgbaImage::from_pixel(100, 100, Rgba([20, 40, 60, 255]));
        let mut layer = PaintLayer::new();

        let settings = PaintSettings {
            color: [200, 100, 50, 255],
            size: 16.0,
            hardness: 1.0,
            opacity: 0.5,
            compare_before: false,
        };
        let mut draft = PaintStrokeDraft::begin(100, 100, PaintTool::Brush, settings).unwrap();
        draft.add_point(&layer, 50.0, 50.0);

        // Sample while still in draft (before commit).
        let live = sample_eyedropper_with_draft(&base, &layer, Some(&draft), false, 50.2, 50.7)
            .expect("in-bounds sample");
        assert_eq!(live, [110, 70, 55, 255]);

        draft.commit(&mut layer).unwrap();

        // Sample committed paint over base artwork.
        let composited = sample_eyedropper(&base, &layer, false, 50.0, 50.0).unwrap();
        assert_eq!(composited, [110, 70, 55, 255]);

        // Compare-before ignores paint layer and returns raw artwork pixel.
        let before = sample_eyedropper(&base, &layer, true, 50.0, 50.0).unwrap();
        assert_eq!(before, [20, 40, 60, 255]);

        // Out-of-bounds returns None.
        assert_eq!(sample_eyedropper(&base, &layer, false, -1.0, 50.0), None);
        assert_eq!(sample_eyedropper(&base, &layer, false, 100.0, 50.0), None);

        // Verify composite_onto produces the exact same pixel as eyedropper.
        layer.composite_onto(&mut base);
        assert_eq!(base.get_pixel(50, 50).0, composited);
    }
}
