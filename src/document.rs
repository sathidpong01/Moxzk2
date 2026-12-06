use cosmic_text::{
    Align, Attrs, Buffer, Color, Family, FontSystem, Metrics, Shaping, SwashCache, Wrap,
};
use icu_segmenter::{LineSegmenter, LineSegmenterBorrowed, options::LineBreakOptions};
use image::{GrayImage, ImageFormat, ImageReader, Rgba, RgbaImage, imageops};
use std::{
    error::Error,
    fs::File,
    io::{Cursor, Read},
    path::Path,
};
use tempfile::NamedTempFile;

pub type Result<T> = std::result::Result<T, Box<dyn Error>>;
pub const MAX_TEXT: usize = 4_000;
const MAX_ENCODED: u64 = 64 * 1024 * 1024;
const MAX_PIXELS: u64 = 32_000_000;
pub const MIN_FONT: u32 = 6;
pub const MAX_FONT: u32 = 160;
pub const MAX_OUTLINE: u32 = 8;

pub struct Artwork {
    pub name: String,
    pub pixels: RgbaImage,
}

impl Artwork {
    pub fn open(path: &Path) -> Result<Self> {
        let mut bytes = Vec::new();
        File::open(path)?
            .take(MAX_ENCODED + 1)
            .read_to_end(&mut bytes)?;
        if bytes.len() as u64 > MAX_ENCODED {
            return Err("ไฟล์ภาพเกิน 64 MiB".into());
        }
        let reader = || ImageReader::new(Cursor::new(&bytes)).with_guessed_format();
        let (width, height) = reader()?.into_dimensions()?;
        if u64::from(width) * u64::from(height) > MAX_PIXELS || width == 0 || height == 0 {
            return Err("ขนาดภาพเกิน 32 ล้านพิกเซลหรือไม่ถูกต้อง".into());
        }
        let pixels = reader()?.decode()?.to_rgba8();
        let name = path
            .file_name()
            .unwrap_or_default()
            .to_string_lossy()
            .into_owned();
        Ok(Self { name, pixels })
    }

    pub fn preview(&self, edge: u32) -> RgbaImage {
        let scale =
            (f64::from(edge) / f64::from(self.pixels.width().max(self.pixels.height()))).min(1.0);
        let width = (f64::from(self.pixels.width()) * scale).round().max(1.0) as u32;
        let height = (f64::from(self.pixels.height()) * scale).round().max(1.0) as u32;
        imageops::resize(&self.pixels, width, height, imageops::FilterType::Triangle)
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Lettering {
    pub text: String,
    pub x: u32,
    pub y: u32,
    pub width: u32,
    pub height: u32,
    pub size: u32,
    pub outline: u32,
}

impl Lettering {
    pub fn at(width: u32, height: u32, x: u32, y: u32) -> Self {
        let x = x.min(width - 1);
        let y = y.min(height - 1);
        Self {
            text: String::new(),
            x,
            y,
            width: (width / 4).clamp(1, width - x),
            height: (height / 7).clamp(1, height - y),
            size: 36,
            outline: 2,
        }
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

    fn buffer(&mut self, text: &str, size: u32, width: Option<u32>) -> Buffer {
        let metrics = Metrics::new(size as f32, size as f32 * 1.20);
        let mut buffer = Buffer::new_empty(metrics);
        buffer.set_wrap(Wrap::None);
        buffer.set_size(width.map(|w| w as f32), None);
        let attrs = Attrs::new().family(Family::Name("Leelawadee UI"));
        buffer.set_text(
            text,
            &attrs,
            Shaping::Advanced,
            Some(if width.is_some() {
                Align::Center
            } else {
                Align::Left
            }),
        );
        buffer.shape_until_scroll(&mut self.fonts, false);
        buffer
    }

    fn measure(&mut self, text: &str, size: u32) -> f32 {
        self.buffer(text, size, None)
            .layout_runs()
            .map(|run| run.line_w)
            .fold(0.0, f32::max)
    }

    fn wrap(&mut self, text: &str, width: u32, size: u32) -> String {
        let mut output = String::with_capacity(text.len());
        for (index, paragraph) in text.split('\n').enumerate() {
            if index > 0 {
                output.push('\n');
            }
            let paragraph = paragraph.strip_suffix('\r').unwrap_or(paragraph);
            let breaks: Vec<_> = self
                .breaks
                .segment_str(paragraph)
                .filter(|offset| *offset > 0)
                .collect();
            let mut start = 0;
            let mut last = 0;
            for end in breaks {
                if last > start
                    && self.measure(paragraph[start..end].trim_end(), size) > width as f32
                {
                    output.push_str(paragraph[start..last].trim_end());
                    output.push('\n');
                    start = last;
                }
                last = end;
            }
            output.push_str(&paragraph[start..]);
        }
        output
    }

    fn layout(&mut self, text: &Lettering, size: u32) -> (Buffer, f32, bool) {
        let wrapped = self.wrap(&text.text, text.width, size);
        let buffer = self.buffer(&wrapped, size, Some(text.width));
        let height = buffer
            .layout_runs()
            .map(|run| run.line_top + run.line_height)
            .fold(0.0, f32::max);
        let overflow = height > text.height as f32 + 0.01
            || buffer
                .layout_runs()
                .any(|run| run.line_w > text.width as f32 + 0.01);
        (buffer, height, overflow)
    }

    pub fn fit(&mut self, text: &mut Lettering) -> bool {
        if text.text.is_empty() || !self.layout(text, text.size).2 {
            return true;
        }
        if self.layout(text, MIN_FONT).2 {
            return false;
        }
        let mut low = MIN_FONT;
        let mut high = text.size - 1;
        while low < high {
            let middle = (low + high).div_ceil(2);
            if self.layout(text, middle).2 {
                high = middle - 1;
            } else {
                low = middle;
            }
        }
        text.size = low;
        true
    }

    pub fn render(&mut self, text: &Lettering) -> Layer {
        let (mut buffer, measured, overflow) = self.layout(text, text.size);
        let height = text.height.min(measured.ceil() as u32).max(1);
        let radius = text.outline as i32;
        let inset = radius as u32;
        let mut mask = GrayImage::new(text.width + inset * 2, height + inset * 2);
        buffer.draw(
            &mut self.fonts,
            &mut self.glyphs,
            Color::rgb(255, 255, 255),
            |x, y, w, h, color| {
                for py in y.max(0)..(y + h as i32).min(height as i32) {
                    for px in x.max(0)..(x + w as i32).min(text.width as i32) {
                        let value =
                            &mut mask.get_pixel_mut(px as u32 + inset, py as u32 + inset).0[0];
                        *value = (*value).max(color.a());
                    }
                }
            },
        );
        let pixels = style_mask(&mask, radius);
        Layer {
            pixels,
            x: i64::from(text.x) - i64::from(inset),
            y: i64::from(text.y) - i64::from(inset),
            overflow,
        }
    }
}

fn style_mask(mask: &GrayImage, radius: i32) -> RgbaImage {
    let mut layer = RgbaImage::new(mask.width(), mask.height());
    // shortcut: raster outline is a prototype; compare glyph-path coverage before accepting typography parity.
    let disk: Vec<_> = (-radius..=radius)
        .flat_map(|dy| {
            (-radius..=radius)
                .filter(move |dx| dx * dx + dy * dy <= radius * radius)
                .map(move |dx| (dx, dy))
        })
        .collect();
    if radius > 0 {
        for (x, y, src) in mask.enumerate_pixels().filter(|(_, _, p)| p.0[0] != 0) {
            for &(dx, dy) in &disk {
                let alpha = &mut layer
                    .get_pixel_mut((x as i32 + dx) as u32, (y as i32 + dy) as u32)
                    .0[3];
                *alpha = (*alpha).max(src.0[0]);
            }
        }
    }
    for (x, y, pixel) in mask.enumerate_pixels() {
        let fill = u16::from(pixel.0[0]);
        if fill == 0 {
            continue;
        }
        let background = u16::from(layer.get_pixel(x, y).0[3]);
        let alpha = fill + (background * (255 - fill) + 127) / 255;
        let gray = ((fill * 255 + alpha / 2) / alpha) as u8;
        layer.put_pixel(x, y, Rgba([gray, gray, gray, alpha as u8]));
    }
    layer
}

pub fn export_png(artwork: &Artwork, layer: Option<&Layer>, path: &Path) -> Result<()> {
    if layer.is_some_and(|layer| layer.overflow) {
        return Err("ข้อความล้นกรอบ · กดจัดให้พอดีก่อนส่งออก".into());
    }
    let parent = path
        .parent()
        .filter(|p| !p.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    let mut temp = NamedTempFile::new_in(parent)?;
    if let Some(layer) = layer {
        let mut pixels = artwork.pixels.clone();
        imageops::overlay(&mut pixels, &layer.pixels, layer.x, layer.y);
        pixels.write_to(temp.as_file_mut(), ImageFormat::Png)?;
    } else {
        artwork
            .pixels
            .write_to(temp.as_file_mut(), ImageFormat::Png)?;
    }
    temp.as_file().sync_all()?;
    temp.persist_noclobber(path)?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn thai_word_is_kept_whole_when_too_wide() {
        let mut engine = TextRenderer::new();
        let mut text = Lettering::at(320, 320, 12, 12);
        text.text = "ก่อน".into();
        text.width = 1;
        assert_eq!(engine.wrap(&text.text, 1, text.size), "ก่อน");
        assert!(engine.render(&text).overflow);
        assert!(!engine.fit(&mut text));
    }

    #[test]
    fn fit_and_export_share_the_visible_layer_without_replacing_a_file() -> Result<()> {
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
        assert!(engine.render(&text).overflow);
        assert!(export_png(&art, Some(&engine.render(&text)), &path).is_err());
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
        export_png(&art, Some(&layer), &path)?;
        assert_eq!(image::open(&path)?.to_rgba8(), expected);
        let saved = std::fs::read(&path)?;
        assert!(export_png(&art, None, &path).is_err());
        assert_eq!(saved, std::fs::read(&path)?);
        Ok(())
    }
}
