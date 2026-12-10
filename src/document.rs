use cosmic_text::{
    Align, Attrs, Buffer, Color, Family, FontSystem, Metrics, Shaping, Style, SwashCache,
    UnderlineStyle, Weight, Wrap,
};
use icu_segmenter::{
    GraphemeClusterSegmenter, LineSegmenter, LineSegmenterBorrowed, options::LineBreakOptions,
};
use image::{GrayImage, ImageFormat, ImageReader, Pixel, Rgba, RgbaImage, imageops};
use std::{error::Error, io::Cursor};
use uuid::Uuid;

pub type Result<T> = std::result::Result<T, Box<dyn Error>>;
pub const MAX_TEXT: usize = 4_000;
pub const MAX_SOURCE_TEXT: usize = 20_000;
pub const MAX_LETTERING_PER_PAGE: usize = 512;
pub const MAX_SOURCE_REGIONS_PER_PAGE: usize = 512;
pub const MAX_ENCODED: u64 = 64 * 1024 * 1024;
const MAX_PIXELS: u64 = 32_000_000;
pub const MIN_FONT: u32 = 1;
const MIN_AUTOMATIC_FONT: u32 = 12;
pub const MAX_FONT: u32 = 160;
pub const MAX_OUTLINE: u32 = 8;
pub const MIN_LINE_SPACING: u32 = 80;
pub const DEFAULT_LINE_SPACING: u32 = 120;
pub const MAX_LINE_SPACING: u32 = 250;
pub const DEFAULT_FONT_FAMILY: &str = "Segoe UI";

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, serde::Deserialize, serde::Serialize)]
#[serde(rename_all = "snake_case")]
pub enum TextAlignment {
    Left,
    #[default]
    Center,
    Right,
}

fn is_default_alignment(alignment: &TextAlignment) -> bool {
    *alignment == TextAlignment::Center
}

fn default_line_spacing() -> u32 {
    DEFAULT_LINE_SPACING
}

fn is_default_line_spacing(value: &u32) -> bool {
    *value == DEFAULT_LINE_SPACING
}

pub fn valid_source_text(value: &str) -> bool {
    value.encode_utf16().count() <= MAX_SOURCE_TEXT
}

pub struct Artwork {
    pub name: String,
    pub pixels: RgbaImage,
}

impl Artwork {
    pub fn decode(name: String, bytes: &[u8]) -> Result<(Self, ImageFormat)> {
        if bytes.len() as u64 > MAX_ENCODED {
            return Err("ไฟล์ภาพเกิน 64 MiB".into());
        }
        let reader = || ImageReader::new(Cursor::new(bytes)).with_guessed_format();
        let format = reader()?.format().ok_or("ไม่รู้จักชนิดไฟล์ภาพ")?;
        let (width, height) = reader()?.into_dimensions()?;
        validate_dimensions(width, height)?;
        let pixels = reader()?.decode()?.to_rgba8();
        Ok((Self { name, pixels }, format))
    }

    pub fn preview(&self, edge: u32) -> RgbaImage {
        let scale =
            (f64::from(edge) / f64::from(self.pixels.width().max(self.pixels.height()))).min(1.0);
        let width = (f64::from(self.pixels.width()) * scale).round().max(1.0) as u32;
        let height = (f64::from(self.pixels.height()) * scale).round().max(1.0) as u32;
        imageops::resize(&self.pixels, width, height, imageops::FilterType::Triangle)
    }
}

pub fn validate_dimensions(width: u32, height: u32) -> Result<()> {
    if u64::from(width) * u64::from(height) > MAX_PIXELS || width == 0 || height == 0 {
        return Err("ขนาดภาพเกิน 32 ล้านพิกเซลหรือไม่ถูกต้อง".into());
    }
    Ok(())
}

#[derive(Clone, Debug, PartialEq, Eq, serde::Deserialize, serde::Serialize)]
#[serde(deny_unknown_fields)]
pub struct Lettering {
    #[serde(default)]
    pub id: Uuid,
    pub text: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub source: String,
    pub x: u32,
    pub y: u32,
    pub width: u32,
    pub height: u32,
    pub size: u32,
    pub outline: u32,
    pub fill_color: [u8; 4],
    pub outline_color: [u8; 4],
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub bold: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub italic: bool,
    pub underline: bool,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub font_family: String,
    #[serde(default, skip_serializing_if = "is_default_alignment")]
    pub alignment: TextAlignment,
    #[serde(
        default = "default_line_spacing",
        skip_serializing_if = "is_default_line_spacing"
    )]
    pub line_spacing: u32,
}

#[derive(Clone, Debug, serde::Deserialize, serde::Serialize, PartialEq)]
#[serde(deny_unknown_fields)]
pub struct SourceRegion {
    pub id: Uuid,
    pub x: u32,
    pub y: u32,
    pub width: u32,
    pub height: u32,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub source: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub lettering_id: Option<Uuid>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub detection: Option<DetectionInfo>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Deserialize, serde::Serialize)]
#[serde(deny_unknown_fields)]
pub struct PixelRect {
    pub x: u32,
    pub y: u32,
    pub width: u32,
    pub height: u32,
}

impl PixelRect {
    pub fn within(self, width: u32, height: u32) -> bool {
        self.width > 0
            && self.height > 0
            && self
                .x
                .checked_add(self.width)
                .is_some_and(|right| right <= width)
            && self
                .y
                .checked_add(self.height)
                .is_some_and(|bottom| bottom <= height)
    }

    pub fn intersects(self, other: Self) -> bool {
        self.x < other.x.saturating_add(other.width)
            && other.x < self.x.saturating_add(self.width)
            && self.y < other.y.saturating_add(other.height)
            && other.y < self.y.saturating_add(self.height)
    }

    fn contains(self, bounds: Self) -> bool {
        self.x <= bounds.x
            && self.y <= bounds.y
            && self.x.saturating_add(self.width) >= bounds.x.saturating_add(bounds.width)
            && self.y.saturating_add(self.height) >= bounds.y.saturating_add(bounds.height)
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Deserialize, serde::Serialize)]
#[serde(rename_all = "snake_case")]
pub enum RegionKind {
    Unknown,
    Balloon,
    FreeText,
    SoundEffect,
    Aside,
    BackgroundText,
}

#[derive(Clone, Copy, Debug, PartialEq, serde::Deserialize, serde::Serialize)]
#[serde(deny_unknown_fields)]
pub struct TextPoint {
    pub x: f64,
    pub y: f64,
}

#[derive(Clone, Copy, Debug, PartialEq, serde::Deserialize, serde::Serialize)]
#[serde(deny_unknown_fields)]
pub struct DetectionInfo {
    pub kind: RegionKind,
    pub confidence: f32,
    pub balloon: Option<PixelRect>,
    pub text_shape: Option<[TextPoint; 4]>,
}

impl DetectionInfo {
    pub fn valid(self, bounds: PixelRect, width: u32, height: u32) -> bool {
        (0.30..=1.0).contains(&self.confidence)
            && self
                .balloon
                .is_none_or(|b| b.within(width, height) && b.contains(bounds))
            && self.text_shape.is_none_or(|points| {
                matches!(
                    self.kind,
                    RegionKind::FreeText
                        | RegionKind::SoundEffect
                        | RegionKind::Aside
                        | RegionKind::BackgroundText
                ) && points.iter().all(|point| {
                    (f64::from(bounds.x)..=f64::from(bounds.x + bounds.width)).contains(&point.x)
                        && (f64::from(bounds.y)..=f64::from(bounds.y + bounds.height))
                            .contains(&point.y)
                })
            })
    }
}

impl SourceRegion {
    pub fn bounds(&self) -> PixelRect {
        PixelRect {
            x: self.x,
            y: self.y,
            width: self.width,
            height: self.height,
        }
    }

    pub fn update_detection_bounds(&mut self, before: PixelRect) {
        let bounds = self.bounds();
        if bounds != before
            && let Some(info) = &mut self.detection
        {
            info.text_shape = None;
            info.balloon = info.balloon.filter(|balloon| balloon.contains(bounds));
        }
    }
}

impl Lettering {
    pub fn at(width: u32, height: u32, x: u32, y: u32) -> Self {
        let x = x.min(width - 1);
        let y = y.min(height - 1);
        Self {
            id: Uuid::new_v4(),
            text: String::new(),
            source: String::new(),
            x,
            y,
            width: (width / 4).clamp(1, width - x),
            height: (height / 7).clamp(1, height - y),
            size: (width / 30).clamp(12, 64),
            outline: 0,
            fill_color: [0, 0, 0, 255],
            outline_color: [255; 4],
            bold: false,
            italic: false,
            underline: false,
            font_family: String::new(),
            alignment: TextAlignment::Center,
            line_spacing: DEFAULT_LINE_SPACING,
        }
    }

    pub fn effective_font_family(&self) -> &str {
        if self.font_family.trim().is_empty() {
            DEFAULT_FONT_FAMILY
        } else {
            self.font_family.trim()
        }
    }

    pub fn same_raster(&self, other: &Self) -> bool {
        self.text == other.text
            && self.width == other.width
            && self.height == other.height
            && self.size == other.size
            && self.outline == other.outline
            && self.fill_color == other.fill_color
            && self.outline_color == other.outline_color
            && self.bold == other.bold
            && self.italic == other.italic
            && self.underline == other.underline
            && self.font_family == other.font_family
            && self.alignment == other.alignment
            && self.line_spacing == other.line_spacing
    }
}

pub struct Layer {
    pub pixels: RgbaImage,
    pub x: i64,
    pub y: i64,
    pub overflow: bool,
}

pub struct TextRenderer {
    fonts: FontSystem,
    glyphs: SwashCache,
    breaks: LineSegmenterBorrowed<'static>,
}

impl TextRenderer {
    pub fn new() -> Self {
        Self {
            fonts: FontSystem::new(),
            glyphs: SwashCache::new(),
            breaks: LineSegmenter::new_dictionary(LineBreakOptions::default()),
        }
    }

    pub fn font_families(&self) -> Vec<String> {
        let mut names: Vec<String> = self
            .fonts
            .db()
            .faces()
            .filter_map(|face| face.families.first().map(|(name, _)| name.clone()))
            .collect();
        names.sort_unstable();
        names.dedup();
        if !names.iter().any(|n| n == DEFAULT_FONT_FAMILY) {
            names.insert(0, DEFAULT_FONT_FAMILY.to_owned());
        }
        names
    }

    #[allow(clippy::too_many_arguments)]
    fn buffer(
        &mut self,
        text: &str,
        size: u32,
        width: Option<u32>,
        wrap: Wrap,
        family: &str,
        weight: Weight,
        style: Style,
        underline: bool,
        alignment: TextAlignment,
        line_spacing: u32,
    ) -> Buffer {
        let spacing = line_spacing.clamp(MIN_LINE_SPACING, MAX_LINE_SPACING) as f32 / 100.0;
        let metrics = Metrics::new(size as f32, size as f32 * spacing);
        let mut buffer = Buffer::new_empty(metrics);
        buffer.set_wrap(wrap);
        buffer.set_size(width.map(|w| w as f32), None);
        let effective_family = if family.trim().is_empty() {
            DEFAULT_FONT_FAMILY
        } else {
            family.trim()
        };
        let mut attrs = Attrs::new()
            .family(Family::Name(effective_family))
            .weight(weight)
            .style(style);
        if underline {
            attrs = attrs.underline(UnderlineStyle::Single);
        }
        let align = if width.is_some() {
            match alignment {
                TextAlignment::Left => Align::Left,
                TextAlignment::Center => Align::Center,
                TextAlignment::Right => Align::Right,
            }
        } else {
            Align::Left
        };
        buffer.set_text(text, &attrs, Shaping::Advanced, Some(align));
        buffer.shape_until_scroll(&mut self.fonts, false);
        buffer
    }

    fn measure(&mut self, text: &str, size: u32, weight: Weight) -> f32 {
        self.measure_styled(text, size, DEFAULT_FONT_FAMILY, weight, Style::Normal)
    }

    fn measure_styled(
        &mut self,
        text: &str,
        size: u32,
        family: &str,
        weight: Weight,
        style: Style,
    ) -> f32 {
        self.buffer(
            text,
            size,
            None,
            Wrap::None,
            family,
            weight,
            style,
            false,
            TextAlignment::Left,
            DEFAULT_LINE_SPACING,
        )
        .layout_runs()
        .map(|run| run.line_w)
        .fold(0.0, f32::max)
    }

    fn wrap_thai(&mut self, text: &str, width: u32, size: u32, weight: Weight) -> String {
        self.wrap_thai_styled(text, width, size, DEFAULT_FONT_FAMILY, weight, Style::Normal)
    }

    fn wrap_thai_styled(
        &mut self,
        text: &str,
        width: u32,
        size: u32,
        family: &str,
        weight: Weight,
        style: Style,
    ) -> String {
        let mut output = String::with_capacity(text.len());
        let graphemes = GraphemeClusterSegmenter::new();
        for (index, paragraph) in text.split('\n').enumerate() {
            if index > 0 {
                output.push('\n');
            }
            let boundaries: Vec<_> = graphemes.segment_str(paragraph).collect();
            // A final มั้ง can alter the dictionary result for the word before it.
            let particle_breaks = paragraph.match_indices("มั้ง").filter_map(|(at, word)| {
                let preceding = paragraph[..at].chars().next_back()?;
                let after = paragraph[at + word.len()..].chars().next();
                (('\u{0e01}'..='\u{0e4e}').contains(&preceding)
                    && after.is_none_or(|c| c.is_whitespace() || "?!.,…".contains(c))
                    && boundaries.binary_search(&at).is_ok())
                .then_some(at)
            });
            let mut segment_start = 0;
            let mut start = 0;
            let mut last = 0;
            for segment_end in particle_breaks.chain(std::iter::once(paragraph.len())) {
                let offsets = self
                    .breaks
                    .segment_str(&paragraph[segment_start..segment_end]);
                for end in offsets.map(|offset| segment_start + offset) {
                    if end <= last || boundaries.binary_search(&end).is_err() {
                        continue;
                    }
                    let candidate = paragraph[start..end].trim_end();
                    if last > start
                        && start + candidate.len() > last
                        && self.measure_styled(candidate, size, family, weight, style)
                            > width as f32
                    {
                        output.push_str(&paragraph[start..last]);
                        output.push('\n');
                        start = last;
                    }
                    last = end;
                }
                segment_start = segment_end;
            }
            output.push_str(&paragraph[start..]);
        }
        output
    }

    fn layout(&mut self, text: &Lettering, size: u32) -> (Buffer, f32, bool) {
        let has_thai = text
            .text
            .chars()
            .any(|c| ('\u{0e00}'..='\u{0e7f}').contains(&c));
        let weight = if text.bold {
            Weight::BOLD
        } else {
            Weight::NORMAL
        };
        let style = if text.italic {
            Style::Italic
        } else {
            Style::Normal
        };
        let family = text.effective_font_family();
        let wrapped = if has_thai {
            self.wrap_thai_styled(&text.text, text.width, size, family, weight, style)
        } else {
            text.text.clone()
        };
        let visible: Vec<_> = wrapped.split('\n').map(str::trim_end).collect();
        let buffer = self.buffer(
            &visible.join("\n"),
            size,
            Some(text.width),
            if has_thai {
                Wrap::None
            } else {
                Wrap::WordOrGlyph
            },
            family,
            weight,
            style,
            text.underline,
            text.alignment,
            text.line_spacing,
        );
        let height = buffer
            .layout_runs()
            .map(|run| run.line_top + run.line_height)
            .fold(0.0, f32::max);
        let overflow = !text.text.trim().is_empty()
            && (height > text.height as f32 + 0.01
                || buffer
                    .layout_runs()
                    .any(|run| run.line_w > text.width as f32 + 0.01));
        (buffer, height, overflow)
    }

    pub fn fit(&mut self, text: &mut Lettering) -> bool {
        if !self.overflows(text) {
            return true;
        }
        let mut low = text.size.min(MIN_AUTOMATIC_FONT);
        let mut high = text.size - 1;
        let mut best = None;
        while low <= high {
            let middle = low + (high - low) / 2;
            if self.layout(text, middle).2 {
                high = middle - 1;
            } else {
                best = Some(middle);
                low = middle + 1;
            }
        }
        let Some(size) = best else { return false };
        text.size = size;
        true
    }

    pub fn overflows(&mut self, text: &Lettering) -> bool {
        !text.text.trim().is_empty() && self.layout(text, text.size).2
    }

    pub fn render(&mut self, text: &Lettering) -> Layer {
        let (mut buffer, measured, overflow) = self.layout(text, text.size);
        let height = text.height.min(measured.ceil() as u32).max(1);
        let radius = text.outline as i32;
        let inset = radius as u32;
        let mut mask = GrayImage::new(text.width + inset * 2, height + inset * 2);
        let mut left = text.width;
        let mut top = height;
        let mut right = 0;
        let mut bottom = 0;
        buffer.draw(
            &mut self.fonts,
            &mut self.glyphs,
            Color::rgb(255, 255, 255),
            |x, y, w, h, color| {
                let x0 = x.max(0) as u32;
                let y0 = y.max(0) as u32;
                let x1 = (x + w as i32).clamp(0, text.width as i32) as u32;
                let y1 = (y + h as i32).clamp(0, height as i32) as u32;
                if color.a() == 0 || x0 >= x1 || y0 >= y1 {
                    return;
                }
                left = left.min(x0);
                top = top.min(y0);
                right = right.max(x1);
                bottom = bottom.max(y1);
                for py in y0..y1 {
                    for px in x0..x1 {
                        let value = &mut mask.get_pixel_mut(px + inset, py + inset).0[0];
                        *value = (*value).max(color.a());
                    }
                }
            },
        );
        if left >= right || top >= bottom {
            return Layer {
                pixels: RgbaImage::new(1, 1),
                x: i64::from(text.x),
                y: i64::from(text.y),
                overflow,
            };
        }
        // Preserve the outline halo while keeping the layer texture proportional to the glyphs.
        let mask = imageops::crop_imm(
            &mask,
            left,
            top,
            right - left + inset * 2,
            bottom - top + inset * 2,
        )
        .to_image();
        let pixels = style_mask(&mask, radius, text.fill_color, text.outline_color);
        Layer {
            pixels,
            x: i64::from(text.x + left) - i64::from(inset),
            y: i64::from(text.y + top) - i64::from(inset),
            overflow,
        }
    }
}

fn style_mask(mask: &GrayImage, radius: i32, fill: [u8; 4], outline: [u8; 4]) -> RgbaImage {
    let mut layer = RgbaImage::new(mask.width(), mask.height());
    // shortcut: raster outline is a prototype; compare glyph-path coverage before accepting typography parity.
    let disk: Vec<_> = (-radius..=radius)
        .flat_map(|dy| {
            (-radius..=radius)
                .filter(move |dx| dx * dx + dy * dy <= radius * radius)
                .map(move |dx| (dx, dy))
        })
        .collect();
    if radius > 0 && outline[3] > 0 {
        for (x, y, src) in mask.enumerate_pixels().filter(|(_, _, p)| p.0[0] != 0) {
            let alpha = covered_alpha(outline[3], src.0[0]);
            for &(dx, dy) in &disk {
                let pixel = layer.get_pixel_mut((x as i32 + dx) as u32, (y as i32 + dy) as u32);
                if alpha > pixel.0[3] {
                    *pixel = Rgba([outline[0], outline[1], outline[2], alpha]);
                }
            }
        }
    }
    for (x, y, pixel) in mask.enumerate_pixels() {
        let alpha = covered_alpha(fill[3], pixel.0[0]);
        if alpha > 0 {
            layer
                .get_pixel_mut(x, y)
                .blend(&Rgba([fill[0], fill[1], fill[2], alpha]));
        }
    }
    layer
}

fn covered_alpha(alpha: u8, coverage: u8) -> u8 {
    ((u16::from(alpha) * u16::from(coverage) + 127) / 255) as u8
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::export::export_png;
    use std::sync::atomic::AtomicBool;

    #[test]
    fn bold_lettering_changes_the_shared_raster() {
        let mut engine = TextRenderer::new();
        let mut normal = Lettering::at(300, 200, 0, 0);
        normal.text = "Sound!".into();
        normal.width = 220;
        normal.height = 120;
        normal.size = 36;
        let mut bold = normal.clone();
        bold.bold = true;
        assert!(!normal.same_raster(&bold));
        assert_ne!(engine.render(&normal).pixels, engine.render(&bold).pixels);
    }

    #[test]
    fn thai_word_is_kept_whole_when_too_wide() {
        let mut engine = TextRenderer::new();
        let mut text = Lettering::at(320, 320, 12, 12);
        text.text = "ก่อน".into();
        text.width = 1;
        assert_eq!(
            engine.wrap_thai(&text.text, 1, text.size, Weight::NORMAL),
            "ก่อน"
        );
        assert!(engine.render(&text).overflow);
        assert!(!engine.fit(&mut text));
        assert_eq!(
            engine.wrap_thai("ก่อน  \r\nหลัง", 1, 32, Weight::NORMAL),
            "ก่อน  \r\nหลัง"
        );
    }

    #[test]
    fn thai_wrapping_preserves_graphemes_spaces_and_sentence_endings() {
        let mut engine = TextRenderer::new();
        let width = engine.measure("ทดสอบก", 32, Weight::NORMAL).ceil() as u32;
        let phrase = "ทดสอบการตัดคำภาษาไทย";
        let wrapped = engine.wrap_thai(phrase, width, 32, Weight::NORMAL);
        assert_eq!(wrapped, "ทดสอบ\nการตัด\nคำภาษา\nไทย");
        for sample in [
            "อืม...\nสักสองหรือสามเดือนก่อนมั้ง?",
            "น้ำ กิ๊ง เก้าอี้ ภาษาไทย🙂Google 123",
            "ภาษาไทย\r\nEnglish  two spaces\nคำใหม่",
            "ไทย\u{200b}ไทย\u{00a0}ไทย\u{2060}ไทย",
        ] {
            let wrapped = engine.wrap_thai(sample, width, 32, Weight::NORMAL);
            // The underlying string and existing newlines must survive inserted layout breaks.
            let boundaries: Vec<_> = GraphemeClusterSegmenter::new()
                .segment_str(sample)
                .collect();
            let mut offset = 0;
            for letter in wrapped.chars() {
                if sample[offset..].starts_with(letter) {
                    offset += letter.len_utf8();
                } else {
                    assert_eq!(letter, '\n', "{sample:?} → {wrapped:?}");
                    assert!(boundaries.binary_search(&offset).is_ok(), "{wrapped:?}");
                }
            }
            assert_eq!(offset, sample.len(), "{wrapped:?}");
            assert_eq!(
                engine.wrap_thai(&wrapped, width, 32, Weight::NORMAL),
                wrapped
            );
            if sample.contains("ก่อน") {
                assert!(wrapped.contains("ก่อน"), "{wrapped:?}");
            }
        }
    }

    #[test]
    fn styled_layer_uses_fill_outline_underline_and_the_automatic_fit_floor() {
        let mut engine = TextRenderer::new();
        let mut text = Lettering::at(800, 800, 0, 0);
        text.text = "น้ำ เก้าอี้".into();
        text.size = 32;
        text.fill_color = [34, 65, 168, 255];
        text.outline_color = [245, 213, 116, 176];
        text.outline = 3;
        let plain = engine.render(&text);
        text.underline = true;
        let styled = engine.render(&text);
        assert!(
            styled
                .pixels
                .pixels()
                .any(|pixel| pixel.0 == text.fill_color)
        );
        assert!(
            styled
                .pixels
                .pixels()
                .any(|pixel| pixel.0 == text.outline_color)
        );
        assert!(
            styled
                .pixels
                .pixels()
                .zip(plain.pixels.pixels())
                .any(|(after, before)| after.0[3] > 0 && before.0[3] == 0)
        );

        text.height = 13;
        assert!(!engine.fit(&mut text));
        assert_eq!(text.size, 32);
        text.size = 10;
        assert!(engine.fit(&mut text));
        assert_eq!(text.size, 10);
    }

    #[test]
    fn fit_and_export_share_the_visible_layer_without_replacing_a_file() -> Result<()> {
        let cancel = AtomicBool::new(false);
        let parent = tempfile::tempdir()?;
        let path = parent.path().join("proof.png");
        let art = Artwork {
            name: "test.png".into(),
            pixels: RgbaImage::from_pixel(300, 240, Rgba([168, 130, 104, 255])),
        };
        let mut engine = TextRenderer::new();
        let mut text = Lettering::at(300, 240, 12, 12);
        text.text = "สักสองหรือสามเดือน\nก่อนมั้ง?".into();
        text.width = 164;
        text.height = 82;
        text.size = 36;
        assert!(engine.render(&text).overflow);
        assert!(
            export_png(
                &art,
                std::slice::from_ref(&text),
                &mut engine,
                &path,
                &cancel
            )
            .is_err()
        );
        assert!(!path.exists());
        let original = text.text.clone();
        assert!(engine.fit(&mut text));
        assert_eq!(text.text, original);
        let layer = engine.render(&text);
        assert!(!layer.overflow);
        assert!(layer.pixels.pixels().any(|pixel| pixel.0[3] > 0));
        let mut expected = art.pixels.clone();
        imageops::overlay(&mut expected, &layer.pixels, layer.x, layer.y);
        assert_ne!(expected, art.pixels);
        export_png(
            &art,
            std::slice::from_ref(&text),
            &mut engine,
            &path,
            &cancel,
        )?;
        assert_eq!(image::open(&path)?.to_rgba8(), expected);
        let saved = std::fs::read(&path)?;
        assert!(export_png(&art, &[], &mut engine, &path, &cancel).is_err());
        assert_eq!(saved, std::fs::read(&path)?);
        Ok(())
    }
}
