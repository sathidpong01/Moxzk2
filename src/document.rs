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
pub const DEFAULT_FONT_FAMILY: &str = "Segoe UI";
pub const MIN_FONT: u32 = 1;
const MIN_AUTOMATIC_FONT: u32 = 12;
pub const MAX_FONT: u32 = 999;
pub const DEFAULT_LINE_SPACING: f32 = 120.0;
pub const MIN_LINE_SPACING: f32 = 50.0;
pub const MAX_LINE_SPACING: f32 = 300.0;
pub const DEFAULT_OUTLINE_SLIDER_MAX: f32 = 100.0;
pub const MAX_OUTLINE: f32 = 1000.0;

pub fn default_font_family() -> String {
    DEFAULT_FONT_FAMILY.to_owned()
}

fn is_default_font_family(value: &str) -> bool {
    value == DEFAULT_FONT_FAMILY
}

pub fn default_line_spacing() -> f32 {
    DEFAULT_LINE_SPACING
}

fn is_default_line_spacing(value: &f32) -> bool {
    (*value - DEFAULT_LINE_SPACING).abs() < f32::EPSILON
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, serde::Deserialize, serde::Serialize)]
#[serde(rename_all = "snake_case")]
pub enum TextAlignment {
    Left,
    #[default]
    Center,
    Right,
}

impl TextAlignment {
    pub fn is_default(&self) -> bool {
        matches!(self, Self::Center)
    }

    fn to_cosmic(self) -> Align {
        match self {
            Self::Left => Align::Left,
            Self::Center => Align::Center,
            Self::Right => Align::Right,
        }
    }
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

#[derive(Clone, Debug, PartialEq, serde::Deserialize, serde::Serialize)]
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
    #[serde(
        default = "default_font_family",
        skip_serializing_if = "is_default_font_family"
    )]
    pub font_family: String,
    pub size: u32,
    #[serde(
        default = "default_line_spacing",
        skip_serializing_if = "is_default_line_spacing"
    )]
    pub line_spacing: f32,
    pub outline: f32,
    pub fill_color: [u8; 4],
    pub outline_color: [u8; 4],
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub bold: bool,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    pub italic: bool,
    pub underline: bool,
    #[serde(default, skip_serializing_if = "TextAlignment::is_default")]
    pub alignment: TextAlignment,
}

#[derive(Clone, Debug, Default, PartialEq)]
pub struct TypographyChange {
    pub font_family: Option<String>,
    pub size: Option<u32>,
    pub line_spacing: Option<f32>,
    pub bold: Option<bool>,
    pub italic: Option<bool>,
    pub underline: Option<bool>,
    pub alignment: Option<TextAlignment>,
    pub fill_color: Option<[u8; 4]>,
    pub outline: Option<f32>,
    pub outline_color: Option<[u8; 4]>,
    pub preserve_color_alpha: bool,
}

impl TypographyChange {
    fn resolve_color(&self, original: [u8; 4], next: Option<[u8; 4]>) -> [u8; 4] {
        match next {
            None => original,
            Some([r, g, b, _]) if self.preserve_color_alpha => [r, g, b, original[3]],
            Some(value) => value,
        }
    }

    pub fn is_valid(&self) -> bool {
        self.font_family
            .as_deref()
            .is_none_or(|family| !family.trim().is_empty())
            && self
                .size
                .is_none_or(|size| (MIN_FONT..=MAX_FONT).contains(&size))
            && self.line_spacing.is_none_or(|spacing| {
                spacing.is_finite() && (MIN_LINE_SPACING..=MAX_LINE_SPACING).contains(&spacing)
            })
            && self
                .outline
                .is_none_or(|outline| outline.is_finite() && (0.0..=MAX_OUTLINE).contains(&outline))
    }

    pub fn apply(&self, frame: &mut Lettering) -> bool {
        if !self.is_valid() {
            return false;
        }
        let before = frame.clone();
        if let Some(family) = &self.font_family {
            frame.font_family = family.clone();
        }
        if let Some(size) = self.size {
            frame.size = size;
        }
        if let Some(line_spacing) = self.line_spacing {
            frame.line_spacing = round_hundredths(line_spacing);
        }
        if let Some(bold) = self.bold {
            frame.bold = bold;
        }
        if let Some(italic) = self.italic {
            frame.italic = italic;
        }
        if let Some(underline) = self.underline {
            frame.underline = underline;
        }
        if let Some(alignment) = self.alignment {
            frame.alignment = alignment;
        }
        frame.fill_color = self.resolve_color(frame.fill_color, self.fill_color);
        if let Some(outline) = self.outline {
            frame.outline = round_hundredths(outline);
        }
        frame.outline_color = self.resolve_color(frame.outline_color, self.outline_color);
        *frame != before
    }
}

#[allow(dead_code)]
#[derive(Clone, Debug, PartialEq)]
pub struct TypographyStyle {
    pub font_family: String,
    pub size: u32,
    pub line_spacing: f32,
    pub bold: bool,
    pub italic: bool,
    pub underline: bool,
    pub alignment: TextAlignment,
    pub fill_color: [u8; 4],
    pub outline: f32,
    pub outline_color: [u8; 4],
}

pub fn round_hundredths(value: f32) -> f32 {
    (value * 100.0).round() / 100.0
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
            font_family: default_font_family(),
            size: (width / 30).clamp(12, 64),
            line_spacing: DEFAULT_LINE_SPACING,
            outline: 0.0,
            fill_color: [0, 0, 0, 255],
            outline_color: [255; 4],
            bold: false,
            italic: false,
            underline: false,
            alignment: TextAlignment::Center,
        }
    }

    #[allow(dead_code)]
    pub fn typography_style(&self) -> TypographyStyle {
        TypographyStyle {
            font_family: self.font_family.clone(),
            size: self.size,
            line_spacing: self.line_spacing,
            bold: self.bold,
            italic: self.italic,
            underline: self.underline,
            alignment: self.alignment,
            fill_color: self.fill_color,
            outline: self.outline,
            outline_color: self.outline_color,
        }
    }

    #[allow(dead_code)]
    pub fn apply_style(&mut self, style: &TypographyStyle) -> bool {
        let before = self.clone();
        self.font_family = style.font_family.clone();
        self.size = style.size;
        self.line_spacing = style.line_spacing;
        self.bold = style.bold;
        self.italic = style.italic;
        self.underline = style.underline;
        self.alignment = style.alignment;
        self.fill_color = style.fill_color;
        self.outline = style.outline;
        self.outline_color = style.outline_color;
        *self != before
    }

    pub fn same_raster(&self, other: &Self) -> bool {
        self.text == other.text
            && self.width == other.width
            && self.height == other.height
            && self.font_family == other.font_family
            && self.size == other.size
            && self.line_spacing.to_bits() == other.line_spacing.to_bits()
            && self.outline.to_bits() == other.outline.to_bits()
            && self.fill_color == other.fill_color
            && self.outline_color == other.outline_color
            && self.bold == other.bold
            && self.italic == other.italic
            && self.underline == other.underline
            && self.alignment == other.alignment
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

    pub fn installed_families(&self) -> Vec<String> {
        let mut families: Vec<String> = self
            .fonts
            .db()
            .faces()
            .flat_map(|face| face.families.iter().map(|(name, _)| name.clone()))
            .filter(|name| !name.trim().is_empty())
            .collect();
        families.push(DEFAULT_FONT_FAMILY.to_owned());
        families.sort_by(|a, b| {
            a.to_lowercase()
                .cmp(&b.to_lowercase())
                .then_with(|| a.cmp(b))
        });
        families.dedup();
        families
    }

    #[allow(clippy::too_many_arguments)]
    fn buffer(
        &mut self,
        text: &str,
        family: &str,
        size: u32,
        line_spacing: f32,
        width: Option<u32>,
        wrap: Wrap,
        weight: Weight,
        style: Style,
        underline: bool,
        alignment: TextAlignment,
    ) -> Buffer {
        let metrics = Metrics::new(size as f32, size as f32 * (line_spacing / 100.0));
        let mut buffer = Buffer::new_empty(metrics);
        buffer.set_wrap(wrap);
        buffer.set_size(width.map(|w| w as f32), None);
        let family_name = if family.trim().is_empty() {
            DEFAULT_FONT_FAMILY
        } else {
            family
        };
        let mut attrs = Attrs::new()
            .family(Family::Name(family_name))
            .weight(weight)
            .style(style);
        if underline {
            attrs = attrs.underline(UnderlineStyle::Single);
        }
        buffer.set_text(
            text,
            &attrs,
            Shaping::Advanced,
            Some(if width.is_some() {
                alignment.to_cosmic()
            } else {
                Align::Left
            }),
        );
        buffer.shape_until_scroll(&mut self.fonts, false);
        buffer
    }

    fn measure(
        &mut self,
        text: &str,
        family: &str,
        size: u32,
        line_spacing: f32,
        weight: Weight,
        style: Style,
    ) -> f32 {
        self.buffer(
            text,
            family,
            size,
            line_spacing,
            None,
            Wrap::None,
            weight,
            style,
            false,
            TextAlignment::Left,
        )
        .layout_runs()
        .map(|run| run.line_w)
        .fold(0.0, f32::max)
    }

    #[allow(clippy::too_many_arguments)]
    fn wrap_thai(
        &mut self,
        text: &str,
        family: &str,
        width: u32,
        size: u32,
        line_spacing: f32,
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
                        && self.measure(candidate, family, size, line_spacing, weight, style)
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

    fn layout(
        &mut self,
        text: &Lettering,
        size: u32,
        line_offsets: Option<&mut Vec<usize>>,
    ) -> (Buffer, f32, bool) {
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
        let wrapped = if has_thai {
            self.wrap_thai(
                &text.text,
                &text.font_family,
                text.width,
                size,
                text.line_spacing,
                weight,
                style,
            )
        } else {
            text.text.clone()
        };
        let visible: Vec<_> = wrapped.split('\n').map(str::trim_end).collect();
        let prepared = visible.join("\n");
        if let Some(offsets) = line_offsets {
            let mut original = 0;
            let mut prepared_offset = 0;
            let mut starts = Vec::with_capacity(visible.len());
            for (line, trimmed) in wrapped.split('\n').zip(visible) {
                starts.push((prepared_offset, original));
                prepared_offset += trimmed.len() + 1;
                original += line.len();
                if text.text.as_bytes().get(original) == Some(&b'\n') {
                    original += 1;
                }
            }
            offsets.extend(cosmic_text::LineIter::new(&prepared).map(|(line, _)| {
                let (rendered, original) =
                    starts[starts.partition_point(|&(start, _)| start <= line.start) - 1];
                original + line.start - rendered
            }));
        }
        let buffer = self.buffer(
            &prepared,
            &text.font_family,
            size,
            text.line_spacing,
            Some(text.width),
            if has_thai {
                Wrap::None
            } else {
                Wrap::WordOrGlyph
            },
            weight,
            style,
            text.underline,
            text.alignment,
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
            if self.layout(text, middle, None).2 {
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
        !text.text.trim().is_empty() && self.layout(text, text.size, None).2
    }

    pub fn search_highlights(
        &mut self,
        text: &Lettering,
        matches: &[std::ops::Range<usize>],
    ) -> Vec<([f32; 4], usize)> {
        let mut offsets = Vec::new();
        let (buffer, _, _) = self.layout(text, text.size, Some(&mut offsets));
        let mut rectangles = Vec::new();
        for run in buffer.layout_runs() {
            let Some(&offset) = offsets.get(run.line_i) else {
                continue;
            };
            let top = run.line_top.max(0.0);
            let bottom = (run.line_top + run.line_height).min(text.height as f32);
            if top >= bottom {
                continue;
            }
            for glyph in run.glyphs {
                let start = offset + glyph.start;
                let end = offset + glyph.end;
                let index = matches.partition_point(|hit| hit.end <= start);
                if let Some(hit) = matches.get(index).filter(|hit| hit.start < end) {
                    let left = glyph.x.max(0.0);
                    let right = (glyph.x + glyph.w).min(text.width as f32);
                    if left < right {
                        rectangles.push(([left, top, right, bottom], hit.start));
                    }
                }
            }
        }
        rectangles
    }

    pub fn render(&mut self, text: &Lettering) -> Layer {
        let (mut buffer, measured, overflow) = self.layout(text, text.size, None);
        let height = text.height.min(measured.ceil() as u32).max(1);
        let radius = text.outline.clamp(0.0, MAX_OUTLINE);
        let inset = radius.ceil() as u32;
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

fn style_mask(mask: &GrayImage, radius: f32, fill: [u8; 4], outline: [u8; 4]) -> RgbaImage {
    let mut layer = RgbaImage::new(mask.width(), mask.height());
    // shortcut: raster outline is a prototype; compare glyph-path coverage before accepting typography parity.
    if radius > 0.0 && outline[3] > 0 {
        if radius <= 8.0 {
            let ceil = radius.ceil() as i32;
            let r2 = radius * radius;
            let disk: Vec<_> = (-ceil..=ceil)
                .flat_map(|dy| {
                    (-ceil..=ceil)
                        .filter(move |dx| {
                            (*dx as f32) * (*dx as f32) + (dy as f32) * (dy as f32) <= r2
                        })
                        .map(move |dx| (dx, dy))
                })
                .collect();
            for (x, y, src) in mask.enumerate_pixels().filter(|(_, _, p)| p.0[0] != 0) {
                let alpha = covered_alpha(outline[3], src.0[0]);
                for &(dx, dy) in &disk {
                    let pixel = layer.get_pixel_mut((x as i32 + dx) as u32, (y as i32 + dy) as u32);
                    if alpha > pixel.0[3] {
                        *pixel = Rgba([outline[0], outline[1], outline[2], alpha]);
                    }
                }
            }
        } else {
            apply_edt_outline(&mut layer, mask, radius, outline);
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

fn edt_1d(f: &[f32], out: &mut [f32], v: &mut [usize], z: &mut [f32]) {
    let n = f.len();
    if n == 0 {
        return;
    }
    let mut k = 0usize;
    v[0] = 0;
    z[0] = f32::NEG_INFINITY;
    z[1] = f32::INFINITY;
    for q in 1..n {
        let mut s;
        loop {
            let r = v[k];
            s = ((f[q] + (q * q) as f32) - (f[r] + (r * r) as f32)) / (2.0 * (q as f32 - r as f32));
            if s <= z[k] {
                if k == 0 {
                    break;
                }
                k -= 1;
            } else {
                break;
            }
        }
        k += 1;
        v[k] = q;
        z[k] = s;
        z[k + 1] = f32::INFINITY;
    }
    let mut k = 0usize;
    for (q, dst) in out.iter_mut().enumerate() {
        while z[k + 1] < q as f32 {
            k += 1;
        }
        let d = q as f32 - v[k] as f32;
        *dst = d * d + f[v[k]];
    }
}

fn apply_edt_outline(layer: &mut RgbaImage, mask: &GrayImage, radius: f32, outline: [u8; 4]) {
    let w = mask.width() as usize;
    let h = mask.height() as usize;
    if w == 0 || h == 0 {
        return;
    }
    let inf = 1.0e12_f32;
    let mut dist = vec![inf; w * h];
    for y in 0..h {
        for x in 0..w {
            if mask.get_pixel(x as u32, y as u32).0[0] >= 128 {
                dist[y * w + x] = 0.0;
            }
        }
    }
    let max_dim = w.max(h);
    let mut f = vec![0.0_f32; max_dim];
    let mut out = vec![0.0_f32; max_dim];
    let mut v = vec![0usize; max_dim];
    let mut z = vec![0.0_f32; max_dim + 1];
    for x in 0..w {
        for y in 0..h {
            f[y] = dist[y * w + x];
        }
        edt_1d(&f[..h], &mut out[..h], &mut v, &mut z);
        for y in 0..h {
            dist[y * w + x] = out[y];
        }
    }
    let r2 = radius * radius;
    let aa_outer = (radius + 0.75) * (radius + 0.75);
    for y in 0..h {
        let row = &dist[y * w..(y + 1) * w];
        edt_1d(row, &mut out[..w], &mut v, &mut z);
        for (x, &d2) in out[..w].iter().enumerate() {
            if d2 <= r2 {
                *layer.get_pixel_mut(x as u32, y as u32) = Rgba(outline);
            } else if d2 < aa_outer {
                let d = d2.sqrt();
                let cov = ((radius + 0.75 - d) / 0.75).clamp(0.0, 1.0);
                let alpha = covered_alpha(outline[3], (cov * 255.0).round() as u8);
                if alpha > 0 {
                    *layer.get_pixel_mut(x as u32, y as u32) =
                        Rgba([outline[0], outline[1], outline[2], alpha]);
                }
            }
        }
    }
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
            engine.wrap_thai(
                &text.text,
                DEFAULT_FONT_FAMILY,
                1,
                text.size,
                DEFAULT_LINE_SPACING,
                Weight::NORMAL,
                Style::Normal,
            ),
            "ก่อน"
        );
        assert!(engine.render(&text).overflow);
        assert!(!engine.fit(&mut text));
        assert_eq!(
            engine.wrap_thai(
                "ก่อน  \r\nหลัง",
                DEFAULT_FONT_FAMILY,
                1,
                32,
                DEFAULT_LINE_SPACING,
                Weight::NORMAL,
                Style::Normal,
            ),
            "ก่อน  \r\nหลัง"
        );
    }

    #[test]
    fn thai_wrapping_preserves_graphemes_spaces_and_sentence_endings() {
        let mut engine = TextRenderer::new();
        let width = engine
            .measure(
                "ทดสอบก",
                DEFAULT_FONT_FAMILY,
                32,
                DEFAULT_LINE_SPACING,
                Weight::NORMAL,
                Style::Normal,
            )
            .ceil() as u32;
        let phrase = "ทดสอบการตัดคำภาษาไทย";
        let wrapped = engine.wrap_thai(
            phrase,
            DEFAULT_FONT_FAMILY,
            width,
            32,
            DEFAULT_LINE_SPACING,
            Weight::NORMAL,
            Style::Normal,
        );
        assert_eq!(wrapped, "ทดสอบ\nการตัด\nคำภาษา\nไทย");
        for sample in [
            "อืม...\nสักสองหรือสามเดือนก่อนมั้ง?",
            "น้ำ กิ๊ง เก้าอี้ ภาษาไทย🙂Google 123",
            "ภาษาไทย\r\nEnglish  two spaces\nคำใหม่",
            "ไทย\u{200b}ไทย\u{00a0}ไทย\u{2060}ไทย",
        ] {
            let wrapped = engine.wrap_thai(
                sample,
                DEFAULT_FONT_FAMILY,
                width,
                32,
                DEFAULT_LINE_SPACING,
                Weight::NORMAL,
                Style::Normal,
            );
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
                engine.wrap_thai(
                    &wrapped,
                    DEFAULT_FONT_FAMILY,
                    width,
                    32,
                    DEFAULT_LINE_SPACING,
                    Weight::NORMAL,
                    Style::Normal,
                ),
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
        text.outline = 3.0;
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

    #[test]
    fn typography_fields_and_large_outline_render_without_causing_overflow() {
        let mut engine = TextRenderer::new();
        let mut base = Lettering::at(720, 900, 150, 180);
        base.width = 300;
        base.height = 200;
        base.text = "น้ำไทย\nFont".into();
        base.size = 40;
        base.alignment = TextAlignment::Left;
        base.outline_color = [0, 0, 0, 255];

        let plain = engine.render(&base);
        assert!(!plain.overflow);

        let mut italic = base.clone();
        italic.italic = true;
        assert!(!base.same_raster(&italic));
        assert_ne!(plain.pixels, engine.render(&italic).pixels);

        let mut right = base.clone();
        right.alignment = TextAlignment::Right;
        assert!(!base.same_raster(&right));
        let right_layer = engine.render(&right);
        assert!(right_layer.x > plain.x);

        let mut spaced = base.clone();
        spaced.line_spacing = 180.0;
        assert!(!base.same_raster(&spaced));
        let spaced_layer = engine.render(&spaced);
        assert!(spaced_layer.pixels.height() > plain.pixels.height());

        let mut outlined = base.clone();
        outlined.outline = 64.0;
        assert!(!engine.overflows(&outlined));
        let mut fit_check = outlined.clone();
        assert!(engine.fit(&mut fit_check));
        assert_eq!(fit_check.size, base.size);
        let outlined_layer = engine.render(&outlined);
        assert!(!outlined_layer.overflow);
        assert!(outlined_layer.x < i64::from(base.x));
        assert!(outlined_layer.y < i64::from(base.y));

        let invalid = TypographyChange {
            size: Some(0),
            ..TypographyChange::default()
        };
        assert!(!invalid.is_valid());
        assert!(!invalid.apply(&mut fit_check));
    }
}
