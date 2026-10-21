use anyhow::{Context, Result, bail, ensure};
use image::{Pixel, Rgba, RgbaImage};
use parley::{
    Alignment, AlignmentOptions, FontContext, FontFamily, FontFamilyName, FontWeight, Layout,
    LayoutContext, LineHeight, PositionedLayoutItem, StyleProperty,
};
use serde::Serialize;
use std::{env, fs, ops::Range, path::Path};
use swash::{
    FontRef,
    scale::{Render, ScaleContext, Source, StrikeWith, image::Content},
    zeno::{Format, Vector},
};
use unicode_segmentation::UnicodeSegmentation;

#[cfg(feature = "gui")]
mod gui;

#[cfg(feature = "directwrite")]
#[allow(
    unsafe_code,
    reason = "isolated checked Windows COM API boundary for the measuring-mode probe"
)]
mod directwrite;

#[derive(Clone, Copy, Debug, PartialEq)]
struct Brush(Rgba<u8>);
impl Default for Brush {
    fn default() -> Self {
        Self(Rgba([20, 40, 130, 255]))
    }
}

#[derive(Serialize)]
struct Metrics {
    case: String,
    text: String,
    family: String,
    resolved_families: Vec<String>,
    width: f32,
    height: f32,
    lines: usize,
    line_geometry: Vec<LineGeometry>,
    vertical_geometry: Vec<VerticalGeometry>,
    glyphs: usize,
    missing_glyphs: usize,
    clipped_pixels: usize,
    painted_pixels: usize,
}

#[derive(Serialize)]
struct VerticalGeometry {
    grapheme: String,
    x_right: f32,
    y: f32,
    advance: f32,
    standard_bounds: [f32; 4],
    ink_bounds: [f32; 4],
    primary_descent: f32,
}

#[derive(Serialize)]
struct LineGeometry {
    start_utf16: usize,
    length_utf16: usize,
    width: f32,
    ascent: f32,
    descent: f32,
    height: f32,
    baseline: f32,
}

fn line_geometry(text: &str, layout: &Layout<Brush>) -> Vec<LineGeometry> {
    layout
        .lines()
        .map(|line| {
            let range = line.text_range();
            let metrics = line.metrics();
            LineGeometry {
                start_utf16: text[..range.start].encode_utf16().count(),
                length_utf16: text[range]
                    .trim_end_matches(['\r', '\n'])
                    .encode_utf16()
                    .count(),
                width: metrics.advance - metrics.trailing_whitespace,
                ascent: line
                    .runs()
                    .map(|run| windows_metrics(&run).0)
                    .fold(0.0_f32, f32::max),
                descent: line
                    .runs()
                    .map(|run| windows_metrics(&run).1)
                    .fold(0.0_f32, f32::max),
                height: metrics.line_height,
                baseline: metrics.block_min_coord
                    + line
                        .runs()
                        .map(|run| windows_metrics(&run).0)
                        .fold(0.0_f32, f32::max),
            }
        })
        .collect()
}

fn utf16_to_byte(text: &str, offset: usize) -> Result<usize> {
    let mut units = 0;
    for (index, c) in text.char_indices() {
        if units == offset {
            return Ok(index);
        }
        units += c.len_utf16();
        ensure!(units <= offset, "UTF-16 offset splits a surrogate pair");
    }
    ensure!(units == offset, "UTF-16 offset outside text");
    Ok(text.len())
}

fn editable_range(text: &str, start: usize, end: usize) -> Result<Range<usize>> {
    ensure!(start <= end, "reversed selection");
    let range = utf16_to_byte(text, start)?..utf16_to_byte(text, end)?;
    let boundary =
        |index| index == text.len() || text.grapheme_indices(true).any(|(byte, _)| byte == index);
    ensure!(
        boundary(range.start) && boundary(range.end),
        "selection splits a grapheme"
    );
    Ok(range)
}

fn rotate_point(x: f32, y: f32, origin: (f32, f32), degrees: f32) -> (f32, f32) {
    let (s, c) = degrees.to_radians().sin_cos();
    (
        origin.0 + (x - origin.0) * c - (y - origin.1) * s,
        origin.1 + (x - origin.0) * s + (y - origin.1) * c,
    )
}

fn layout(
    text: &str,
    fonts: &mut FontContext,
    context: &mut LayoutContext<Brush>,
    width: f32,
    rich: bool,
    family: &str,
) -> Layout<Brush> {
    let mut build = |line_heights: &[(Range<usize>, f32)]| {
        let mut builder = context.ranged_builder(fonts, text, 1.0, false);
        // Explicit retained Windows fallback order, confirmed with Qt QGlyphRun on this host.
        let families = [
            FontFamilyName::named(family),
            FontFamilyName::named("Tahoma"),
            FontFamilyName::named("MS UI Gothic"),
            FontFamilyName::named("Segoe UI Emoji"),
            FontFamilyName::named("Malgun Gothic"),
        ];
        builder.push_default(FontFamily::from(families.as_slice()));
        let cjk_families = [
            FontFamilyName::named(family),
            FontFamilyName::named("MS UI Gothic"),
            FontFamilyName::named("Tahoma"),
            FontFamilyName::named("Malgun Gothic"),
        ];
        for (index, ch) in text.char_indices() {
            if matches!(ch as u32, 0x3000..=0x30ff | 0x3400..=0x9fff | 0xff00..=0xffef) {
                builder.push(
                    FontFamily::from(cjk_families.as_slice()),
                    index..index + ch.len_utf8(),
                );
            }
        }
        builder.push_default(StyleProperty::FontSize(32.0));
        builder.push_default(LineHeight::MetricsRelative(1.2));
        builder.push_default(StyleProperty::OverflowWrap(parley::OverflowWrap::Anywhere));
        // QTextDocument on this host breaks continuous Thai only when a word overflows.
        // Preserve that policy instead of inserting ICU dictionary boundaries.
        builder.set_line_break_override(Some(&|cx| {
            if ('\u{0e00}'..='\u{0e7f}').contains(&cx.before)
                && ('\u{0e00}'..='\u{0e7f}').contains(&cx.after)
            {
                Some(false)
            } else {
                None
            }
        }));
        if rich && let Some(start) = text.find("English") {
            let range = start..start + "English".len();
            builder.push(StyleProperty::FontWeight(FontWeight::BOLD), range.clone());
            builder.push(StyleProperty::Underline(true), range.clone());
            builder.push(StyleProperty::Brush(Brush(Rgba([180, 25, 40, 255]))), range);
        }
        for (range, height) in line_heights {
            builder.push(LineHeight::Absolute(*height), range.clone());
        }
        let mut result = builder.build(text);
        result.break_all_lines(Some(width));
        result.align(Alignment::Start, AlignmentOptions::default());
        result
    };
    let initial = build(&[]);
    let heights: Vec<_> = initial
        .lines()
        .flat_map(|line| line.runs())
        .map(|run| {
            let (_, _, height) = windows_metrics(&run);
            (run.text_range(), height * 1.2)
        })
        .collect();
    build(&heights)
}

fn windows_metrics(run: &parley::Run<'_, Brush>) -> (f32, f32, f32) {
    let font = run.font();
    let native = run.metrics();
    let fallback = (
        native.ascent,
        native.descent,
        native.ascent + native.descent + native.leading,
    );
    let Some(reference) = FontRef::from_index(font.data.as_ref(), font.index as usize) else {
        return fallback;
    };
    let units = reference.metrics(&[]).units_per_em;
    let Some(table) = reference.table(swash::tag_from_bytes(b"OS/2")) else {
        return fallback;
    };
    if units == 0 || table.len() < 78 {
        return fallback;
    }
    let flags = u16::from_be_bytes([table[62], table[63]]);
    if flags & (1 << 7) != 0 {
        return (
            native.ascent.round(),
            native.descent.round(),
            fallback.2.ceil(),
        );
    }
    // OS/2 usWinAscent/usWinDescent: verified against Swash's installed table reader.
    let scale = run.font_size() / f32::from(units);
    let ascent = (f32::from(u16::from_be_bytes([table[74], table[75]])) * scale).round();
    let descent = (f32::from(u16::from_be_bytes([table[76], table[77]])) * scale).round();
    let height = (native.ascent + native.descent + native.leading)
        .ceil()
        .max(ascent + descent);
    (ascent, descent, height)
}

fn blend(image: &mut RgbaImage, x: i32, y: i32, pixel: Rgba<u8>, clipped: &mut usize) {
    if x >= 0 && y >= 0 && (x as u32) < image.width() && (y as u32) < image.height() {
        image.get_pixel_mut(x as u32, y as u32).blend(&pixel);
    } else if pixel.0[3] != 0 {
        *clipped += 1;
    }
}

fn ink_bounds(layout: &Layout<Brush>, scale: &mut ScaleContext) -> Result<[f32; 4]> {
    let mut bounds = [
        f32::INFINITY,
        f32::INFINITY,
        f32::NEG_INFINITY,
        f32::NEG_INFINITY,
    ];
    for line in layout.lines() {
        let compatible_ascent = line
            .runs()
            .map(|run| windows_metrics(&run).0)
            .fold(0.0_f32, f32::max);
        let shift = line.metrics().baseline - line.metrics().block_min_coord - compatible_ascent;
        for item in line.items() {
            let PositionedLayoutItem::GlyphRun(glyphs) = item else {
                continue;
            };
            let run = glyphs.run();
            let font = run.font();
            let reference = FontRef::from_index(font.data.as_ref(), font.index as usize)
                .context("invalid font")?;
            let mut scaler = scale
                .builder(reference)
                .size(run.font_size())
                .hint(false)
                .build();
            for glyph in glyphs.positioned_glyphs() {
                let id = u16::try_from(glyph.id)?;
                if let Some(outline) = scaler.scale_outline(id) {
                    let ink = outline.bounds();
                    bounds[0] = bounds[0].min(glyph.x + ink.min.x);
                    bounds[1] = bounds[1].min(glyph.y - shift - ink.max.y);
                    bounds[2] = bounds[2].max(glyph.x + ink.max.x);
                    bounds[3] = bounds[3].max(glyph.y - shift - ink.min.y);
                }
            }
        }
    }
    ensure!(
        bounds.iter().all(|v| v.is_finite()),
        "vertical glyph needs outline bounds"
    );
    Ok(bounds)
}

fn font_bounds(layout: &Layout<Brush>) -> Result<[f32; 4]> {
    use skrifa::{
        MetadataProvider,
        instance::{LocationRef, NormalizedCoord, Size},
    };
    let mut bounds = [
        f32::INFINITY,
        f32::INFINITY,
        f32::NEG_INFINITY,
        f32::NEG_INFINITY,
    ];
    for line in layout.lines() {
        let ascent = line
            .runs()
            .map(|run| windows_metrics(&run).0)
            .fold(0.0_f32, f32::max);
        let shift = line.metrics().baseline - line.metrics().block_min_coord - ascent;
        for item in line.items() {
            let PositionedLayoutItem::GlyphRun(glyphs) = item else {
                continue;
            };
            let run = glyphs.run();
            let font = run.font();
            let reference = skrifa::FontRef::from_index(font.data.as_ref(), font.index)?;
            let coords: Vec<_> = run
                .normalized_coords()
                .iter()
                .map(|coord| NormalizedCoord::from_bits(*coord))
                .collect();
            let metrics =
                reference.glyph_metrics(Size::new(run.font_size()), LocationRef::new(&coords));
            for glyph in glyphs.positioned_glyphs() {
                if let Some(ink) = metrics.bounds(skrifa::GlyphId::new(glyph.id)) {
                    bounds[0] = bounds[0].min(glyph.x + ink.x_min);
                    bounds[1] = bounds[1].min(glyph.y - shift - ink.y_max);
                    bounds[2] = bounds[2].max(glyph.x + ink.x_max);
                    bounds[3] = bounds[3].max(glyph.y - shift - ink.y_min);
                }
            }
        }
    }
    ensure!(
        bounds.iter().all(|v| v.is_finite()),
        "vertical glyph needs font bounds"
    );
    Ok(bounds)
}

fn render_vertical(
    text: &str,
    family: &str,
    fonts: &mut FontContext,
    context: &mut LayoutContext<Brush>,
    scale: &mut ScaleContext,
    image: &mut RgbaImage,
    metrics: &mut Metrics,
) -> Result<()> {
    // Port the retained VerticalTextDocumentLayout's CJK reference box and 1.15 letter spacing.
    let mut standard = [
        f32::INFINITY,
        f32::INFINITY,
        f32::NEG_INFINITY,
        f32::NEG_INFINITY,
    ];
    for probe in ["木", "啊"] {
        let shaped = layout(probe, fonts, context, 100.0, false, family);
        let ink = font_bounds(&shaped)?;
        standard[0] = standard[0].min(ink[0]);
        standard[1] = standard[1].min(ink[1]);
        standard[2] = standard[2].max(ink[2]);
        standard[3] = standard[3].max(ink[3]);
    }
    let cell_width = standard[2] - standard[0];
    let cell_height = standard[3] - standard[1];
    let letter_extra = cell_height * 0.15;
    let primary = layout("A", fonts, context, 100.0, false, family);
    let primary_descent = primary
        .lines()
        .flat_map(|line| line.runs())
        .map(|run| windows_metrics(&run).1)
        .fold(0.0_f32, f32::max);
    let mut x_right = 650.0;
    let mut y = 28.0;
    for grapheme in text.graphemes(true) {
        let shaped = layout(grapheme, fonts, context, 100.0, false, family);
        let ink = ink_bounds(&shaped, scale)?;
        let bracket = matches!(grapheme, "（" | "）" | "(" | ")" | "「" | "」");
        let centered = matches!(
            grapheme,
            "。" | "．" | "，" | "、" | "·" | "：" | "；" | "！" | "？"
        );
        let declared = font_bounds(&shaped)?;
        let advance = if bracket {
            shaped.width()
        } else if centered {
            declared[3] - declared[1] + primary_descent
        } else {
            cell_height
        } + letter_extra;
        if y - 28.0 + advance - letter_extra > 352.0 {
            x_right -= cell_width * 1.2;
            y = 28.0;
        }
        let left = x_right - cell_width;
        metrics.vertical_geometry.push(VerticalGeometry {
            grapheme: grapheme.into(),
            x_right,
            y: y - 28.0,
            advance,
            standard_bounds: standard,
            ink_bounds: ink,
            primary_descent,
        });
        if bracket {
            let opening = matches!(grapheme, "（" | "(" | "「");
            let rotated_width = ink[3] - ink[1];
            let x = if opening {
                x_right - rotated_width
            } else {
                left
            };
            render(
                &shaped,
                image,
                scale,
                (x + ink[3], y - ink[0]),
                90.0,
                metrics,
            )?;
        } else {
            let x = left + (cell_width - (ink[2] - ink[0])) / 2.0 - ink[0];
            let top = if centered {
                y + (advance - letter_extra - (ink[3] - ink[1])) / 2.0
            } else {
                y + ink[1] - standard[1]
            };
            render(&shaped, image, scale, (x, top - ink[1]), 0.0, metrics)?;
        }
        y += advance;
    }
    Ok(())
}

fn render(
    layout: &Layout<Brush>,
    image: &mut RgbaImage,
    scale: &mut ScaleContext,
    offset: (f32, f32),
    rotation: f32,
    metrics: &mut Metrics,
) -> Result<()> {
    if rotation == 0.0 {
        return render_glyphs(layout, image, scale, offset, metrics);
    }
    let mut layer = RgbaImage::new(image.width(), image.height());
    render_glyphs(layout, &mut layer, scale, offset, metrics)?;
    for (x, y, pixel) in layer.enumerate_pixels() {
        if pixel.0[3] != 0 {
            let (tx, ty) = rotate_point(x as f32, y as f32, offset, rotation);
            if tx < 0.0 || ty < 0.0 || tx >= image.width() as f32 || ty >= image.height() as f32 {
                metrics.clipped_pixels += 1;
            }
        }
    }
    // Inverse sampling preserves coverage: forward rounding leaves holes when rotated.
    for y in 0..image.height() {
        for x in 0..image.width() {
            let (sx, sy) = rotate_point(x as f32, y as f32, offset, -rotation);
            let pixel = sample_bilinear(&layer, sx, sy);
            if pixel.0[3] != 0 {
                image.get_pixel_mut(x, y).blend(&pixel);
            }
        }
    }
    Ok(())
}

fn sample_bilinear(image: &RgbaImage, x: f32, y: f32) -> Rgba<u8> {
    let ix = x.floor() as i32;
    let iy = y.floor() as i32;
    let fx = x - x.floor();
    let fy = y - y.floor();
    let mut rgba = [0.0_f32; 4];
    for (dx, dy, weight) in [
        (0, 0, (1.0 - fx) * (1.0 - fy)),
        (1, 0, fx * (1.0 - fy)),
        (0, 1, (1.0 - fx) * fy),
        (1, 1, fx * fy),
    ] {
        if ix + dx < 0
            || iy + dy < 0
            || ix + dx >= image.width() as i32
            || iy + dy >= image.height() as i32
        {
            continue;
        }
        let pixel = image.get_pixel((ix + dx) as u32, (iy + dy) as u32);
        let alpha = f32::from(pixel.0[3]) / 255.0;
        rgba[3] += alpha * weight;
        for (channel, value) in rgba[..3].iter_mut().enumerate() {
            *value += f32::from(pixel.0[channel]) * alpha * weight;
        }
    }
    if rgba[3] == 0.0 {
        return Rgba([0, 0, 0, 0]);
    }
    Rgba([
        (rgba[0] / rgba[3]).round() as u8,
        (rgba[1] / rgba[3]).round() as u8,
        (rgba[2] / rgba[3]).round() as u8,
        (rgba[3] * 255.0).round() as u8,
    ])
}

fn render_glyphs(
    layout: &Layout<Brush>,
    image: &mut RgbaImage,
    scale: &mut ScaleContext,
    offset: (f32, f32),
    metrics: &mut Metrics,
) -> Result<()> {
    for line in layout.lines() {
        // Qt puts paragraph extra leading after the baseline; Parley divides it equally.
        let metrics_line = line.metrics();
        let compatible_ascent = line
            .runs()
            .map(|run| windows_metrics(&run).0)
            .fold(0.0_f32, f32::max);
        let baseline_shift =
            metrics_line.baseline - metrics_line.block_min_coord - compatible_ascent;
        for item in line.items() {
            let PositionedLayoutItem::GlyphRun(glyph_run) = item else {
                continue;
            };
            let run = glyph_run.run();
            let font = run.font();
            let reference = FontRef::from_index(font.data.as_ref(), font.index as usize)
                .context("invalid resolved font")?;
            if let Some(name) = reference
                .localized_strings()
                .find(|name| name.id() == swash::StringId::Family)
            {
                let family = name.to_string();
                if !metrics.resolved_families.contains(&family) {
                    metrics.resolved_families.push(family);
                }
            }
            let mut scaler = scale
                .builder(reference)
                .size(run.font_size())
                .hint(true)
                .normalized_coords(run.normalized_coords().iter().copied())
                .build();
            for glyph in glyph_run.positioned_glyphs() {
                let glyph_x = glyph.x + offset.0;
                let glyph_y = glyph.y - baseline_shift + offset.1;
                metrics.glyphs += 1;
                metrics.missing_glyphs += usize::from(glyph.id == 0);
                let id = u16::try_from(glyph.id).context("glyph id outside OpenType range")?;
                let Some(bitmap) = Render::new(&[
                    Source::ColorOutline(0),
                    Source::ColorBitmap(StrikeWith::BestFit),
                    Source::Outline,
                ])
                .format(Format::Alpha)
                .offset(Vector::new(glyph_x.fract(), glyph_y.fract()))
                .render(&mut scaler, id) else {
                    continue;
                };
                let channels = match bitmap.content {
                    Content::Mask => 1,
                    Content::Color => 4,
                    Content::SubpixelMask => bail!("unexpected subpixel glyph"),
                };
                for row in 0..bitmap.placement.height {
                    for col in 0..bitmap.placement.width {
                        let index = ((row * bitmap.placement.width + col) * channels) as usize;
                        let pixel = if channels == 1 {
                            let mut rgba = glyph_run.style().brush.0;
                            rgba.0[3] = bitmap.data[index];
                            rgba
                        } else {
                            Rgba(bitmap.data[index..index + 4].try_into()?)
                        };
                        if pixel.0[3] == 0 {
                            continue;
                        }
                        let (x, y) = (
                            glyph_x.floor() + bitmap.placement.left as f32 + col as f32,
                            glyph_y.floor() - bitmap.placement.top as f32 + row as f32,
                        );
                        blend(
                            image,
                            x as i32,
                            y as i32,
                            pixel,
                            &mut metrics.clipped_pixels,
                        );
                    }
                }
            }
            if let Some(underline) = &glyph_run.style().underline {
                let font_metrics = run.metrics();
                let y = glyph_run.baseline()
                    - baseline_shift
                    - underline.offset.unwrap_or(font_metrics.underline_offset);
                let thickness = underline
                    .size
                    .unwrap_or(font_metrics.underline_size)
                    .max(1.0)
                    .ceil() as usize;
                for dx in 0..glyph_run.advance().ceil() as usize {
                    for dy in 0..thickness {
                        let (x, y) = (glyph_run.offset() + dx as f32, y + dy as f32);
                        blend(
                            image,
                            (x + offset.0).round() as i32,
                            (y + offset.1).round() as i32,
                            underline.brush.0,
                            &mut metrics.clipped_pixels,
                        );
                    }
                }
            }
        }
    }
    Ok(())
}

fn run(output: &Path, family: &str) -> Result<()> {
    ensure!(!output.exists(), "output directory already exists");
    fs::create_dir_all(output.parent().context("output needs parent directory")?)?;
    fs::create_dir(output)?;
    let mut fonts = FontContext::new();
    ensure!(
        fonts.collection.family_by_name(family).is_some(),
        "requested font family is not installed: {family}"
    );
    let mut context = LayoutContext::new();
    let mut scaler = ScaleContext::new();
    let mut reports = Vec::new();
    for (name, text, rotation, vertical) in [
        (
            "thai",
            "กิ กี กุ กู้ น้ำ เกื้อ เดี๋ยว ข้อความภาษาไทยที่ไม่มีช่องว่างระหว่างคำ",
            0.0,
            false,
        ),
        (
            "mixed-rich",
            "ภาษาไทย English 👩‍👩‍👧‍👦 😀\n日本語（縦書き） 한국어",
            0.0,
            false,
        ),
        ("rotation", "หมุนข้อความ English น้ำ 45°", 25.0, false),
        ("vertical-candidate", "日本語（縦書き）ABC。", 0.0, true),
    ] {
        let shaped = layout(text, &mut fonts, &mut context, 540.0, true, family);
        let mut metrics = Metrics {
            case: name.to_owned(),
            text: text.to_owned(),
            family: family.to_owned(),
            resolved_families: Vec::new(),
            width: shaped.width(),
            height: shaped.height(),
            lines: shaped.lines().count(),
            line_geometry: line_geometry(text, &shaped),
            vertical_geometry: Vec::new(),
            glyphs: 0,
            missing_glyphs: 0,
            clipped_pixels: 0,
            painted_pixels: 0,
        };
        let mut image = RgbaImage::from_pixel(800, 400, Rgba([255, 255, 255, 255]));
        if vertical {
            render_vertical(
                text,
                family,
                &mut fonts,
                &mut context,
                &mut scaler,
                &mut image,
                &mut metrics,
            )?;
        } else {
            render(
                &shaped,
                &mut image,
                &mut scaler,
                (70.0, 35.0),
                rotation,
                &mut metrics,
            )?;
        }
        metrics.painted_pixels = image
            .pixels()
            .filter(|p| **p != Rgba([255, 255, 255, 255]))
            .count();
        ensure!(
            metrics.painted_pixels > 0
                && metrics.clipped_pixels == 0
                && metrics.missing_glyphs == 0,
            "{name}: rendering failure (missing {}, clipped {}, painted {})",
            metrics.missing_glyphs,
            metrics.clipped_pixels,
            metrics.painted_pixels
        );
        image.save(output.join(format!("{name}.png")))?;
        reports.push(metrics);
    }
    fs::write(
        output.join("result.json"),
        serde_json::to_vec_pretty(&reports)?,
    )?;
    println!("Rendered {} native text cases", reports.len());
    Ok(())
}

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    #[cfg(feature = "directwrite")]
    if args.first().is_some_and(|arg| arg == "--directwrite") {
        ensure!(
            args.len() == 3,
            "usage: moxzk-text-spike --directwrite NEW_OUTPUT_DIRECTORY FONT_FAMILY"
        );
        return directwrite::run(
            Path::new(&args[1]),
            args[2].to_str().context("font family must be Unicode")?,
        );
    }
    #[cfg(feature = "gui")]
    if args.first().is_some_and(|arg| arg == "--gui") {
        ensure!(
            args.len() == 2,
            "usage: moxzk-text-spike --gui NEW_SNAPSHOT.json"
        );
        return gui::launch(Path::new(&args[1]));
    }
    ensure!(
        args.len() == 2,
        "usage: moxzk-text-spike NEW_OUTPUT_DIRECTORY FONT_FAMILY"
    );
    // Exercise legacy offset validation in the executable as well as the tests.
    ensure!(
        editable_range("น้ำ😀", 0, 5)?.end == "น้ำ😀".len(),
        "offset conversion failed"
    );
    run(
        Path::new(&args[0]),
        args[1].to_str().context("font family must be Unicode")?,
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn retained_qt_thai_wrap_spans_match_for_installed_owner_fonts() {
        let text = "กิ กี กุ กู้ น้ำ เกื้อ เดี๋ยว ข้อความภาษาไทยที่ไม่มีช่องว่างระหว่างคำ";
        let mut fonts = FontContext::new();
        let mut context = LayoutContext::new();
        for (family, lengths) in [
            ("Tahoma", vec![30, 37, 2]),
            ("MN Kha Ki", vec![30, 39]),
            ("Layiji TaMaiTine1", vec![30, 39]),
        ] {
            assert!(
                fonts.collection.family_by_name(family).is_some(),
                "font fixture missing: {family}"
            );
            let shaped = layout(text, &mut fonts, &mut context, 540.0, false, family);
            assert_eq!(
                line_geometry(text, &shaped)
                    .iter()
                    .map(|line| line.length_utf16)
                    .collect::<Vec<_>>(),
                lengths,
                "{family}"
            );
        }
    }

    #[test]
    fn bilinear_sampling_preserves_colour_at_transparent_edges() {
        let mut layer = RgbaImage::new(2, 1);
        layer.put_pixel(0, 0, Rgba([200, 40, 10, 255]));
        assert_eq!(sample_bilinear(&layer, 0.5, 0.0), Rgba([200, 40, 10, 128]));
    }
    #[test]
    fn utf16_offsets_reject_surrogates_and_combining_cluster_splits() -> Result<()> {
        assert_eq!(editable_range("น้ำ😀", 0, 5)?, 0..13);
        assert!(utf16_to_byte("😀", 1).is_err());
        assert!(editable_range("กิ", 0, 1).is_err());
        assert!(editable_range("กิ", 2, 1).is_err());
        assert!(utf16_to_byte("x", 2).is_err());
        Ok(())
    }
    #[test]
    fn emoji_zwj_selection_replaces_one_whole_grapheme() -> Result<()> {
        let mut text = "A👩‍👩‍👧‍👦น้ำ".to_owned();
        let range = editable_range(&text, 1, 12)?;
        text.replace_range(range, "😀");
        assert_eq!(text, "A😀น้ำ");
        Ok(())
    }
    #[test]
    fn transform_roundtrip_preserves_hit_test_point() {
        let point = rotate_point(15.0, 37.0, (10.0, 20.0), 33.0);
        let original = rotate_point(point.0, point.1, (10.0, 20.0), -33.0);
        assert!((original.0 - 15.0).abs() < 0.0001 && (original.1 - 37.0).abs() < 0.0001);
    }
    #[test]
    fn parley_preedit_is_transient_and_commit_is_explicit() {
        let mut fonts = FontContext::new();
        let mut context = LayoutContext::<Brush>::new();
        let mut editor = parley::PlainEditor::<Brush>::new(32.0);
        editor.set_text("เดิม");
        {
            let mut driver = editor.driver(&mut fonts, &mut context);
            driver.move_to_text_end();
            driver.set_compose("กิ", Some(("กิ".len(), "กิ".len())));
        }
        assert_eq!(editor.text().to_string(), "เดิม");
        assert!(editor.is_composing());
        editor.driver(&mut fonts, &mut context).finish_compose();
        assert_eq!(editor.text().to_string(), "เดิมกิ");
        assert!(!editor.is_composing());
    }

    #[test]
    fn parley_selection_and_delete_preserve_thai_neighbors() -> Result<()> {
        let mut fonts = FontContext::new();
        let mut context = LayoutContext::<Brush>::new();
        let mut editor = parley::PlainEditor::<Brush>::new(32.0);
        editor.set_text("กิ👩‍👩‍👧‍👦น้ำ");
        let range = editable_range(editor.raw_text(), 2, 13)?;
        {
            let mut driver = editor.driver(&mut fonts, &mut context);
            driver.select_byte_range(range.start, range.end);
        }
        assert_eq!(editor.selected_text(), Some("👩‍👩‍👧‍👦"));
        assert!(!editor.selection_geometry().is_empty());
        editor.driver(&mut fonts, &mut context).delete_selection();
        assert_eq!(editor.text().to_string(), "กิน้ำ");
        Ok(())
    }

    #[test]
    fn canceled_preedit_does_not_change_original_text() {
        let mut fonts = FontContext::new();
        let mut context = LayoutContext::<Brush>::new();
        let mut editor = parley::PlainEditor::<Brush>::new(32.0);
        editor.set_text("น้ำ");
        {
            let mut driver = editor.driver(&mut fonts, &mut context);
            driver.move_to_text_end();
            driver.set_compose("กิ", None);
            driver.clear_compose();
        }
        assert_eq!(editor.text().to_string(), "น้ำ");
        assert!(!editor.is_composing());
    }
}
