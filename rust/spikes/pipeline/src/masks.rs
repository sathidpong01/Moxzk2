//! Retained automatic text-removal masks; no Qt objects or inference runtime.
use crate::TextBlock;
use anyhow::{Result, ensure};
use image::{GrayImage, Luma, RgbImage};
use std::collections::VecDeque;

fn check_cancel(cancelled: &dyn Fn() -> bool) -> Result<()> {
    if cancelled() {
        return Err(moxzk_vision_spike::Cancelled.into());
    }
    Ok(())
}

#[derive(Clone, Copy)]
pub struct MaskOptions {
    pub padding: u32,
    pub require_text_or_translation: bool,
    pub clip_to_bubble: bool,
}
impl Default for MaskOptions {
    fn default() -> Self {
        Self {
            padding: 5,
            require_text_or_translation: true,
            clip_to_bubble: true,
        }
    }
}
pub struct BlockMask {
    pub bounds: [u32; 4],
    pub mask: GrayImage,
}

fn validate(image: &RgbImage) -> Result<()> {
    ensure!(
        image.width() > 0
            && image.height() > 0
            && image.width() <= 16384
            && image.height() <= 16384
            && u64::from(image.width()) * u64::from(image.height()) <= 16 * 1024 * 1024,
        "mask image exceeds 16 megapixel budget"
    );
    Ok(())
}
fn expanded(b: [i32; 4], image: &RgbImage) -> [u32; 4] {
    let dx = (b[2] - b[0]) / 20;
    let dy = (b[3] - b[1]) / 20;
    [
        (b[0] - dx).clamp(0, image.width() as i32) as u32,
        (b[1] - dy).clamp(0, image.height() as i32) as u32,
        (b[2] + dx).clamp(0, image.width() as i32) as u32,
        (b[3] + dy).clamp(0, image.height() as i32) as u32,
    ]
}
fn crop_bounds(image: &RgbImage, b: &TextBlock, padding: u32) -> [u32; 4] {
    let mut r = expanded(b.xyxy, image);
    if b.text_class == "text_bubble"
        && let Some(bb) = b.bubble_xyxy
    {
        let margin = (padding + 3).clamp(4, 12) as i32;
        let inset = (padding + 1).clamp(2, 8) as i32;
        r[0] = r[0].min((bb[0] - margin).max(0) as u32);
        r[1] = r[1].min((bb[1] + inset).max(0) as u32);
        r[2] = r[2].max((bb[2] + margin).min(image.width() as i32).max(0) as u32);
        r[3] = r[3].max((bb[3] - inset).min(image.height() as i32).max(0) as u32);
    }
    r
}
fn crop_rgb(image: &RgbImage, r: [u32; 4], cancelled: &dyn Fn() -> bool) -> Result<RgbImage> {
    check_cancel(cancelled)?;
    check_cancel(cancelled)?;
    let mut out = RgbImage::new(r[2] - r[0], r[3] - r[1]);
    for y in 0..out.height() {
        check_cancel(cancelled)?;
        let begin = ((y + r[1]) * image.width() + r[0]) as usize * 3;
        let length = out.width() as usize * 3;
        let dest = y as usize * length;
        out.as_mut()[dest..dest + length].copy_from_slice(&image.as_raw()[begin..begin + length]);
    }
    Ok(out)
}
fn crop_gray(image: &GrayImage, r: [u32; 4], cancelled: &dyn Fn() -> bool) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    check_cancel(cancelled)?;
    let mut out = GrayImage::new(r[2] - r[0], r[3] - r[1]);
    for y in 0..out.height() {
        check_cancel(cancelled)?;
        let begin = ((y + r[1]) * image.width() + r[0]) as usize;
        let length = out.width() as usize;
        let dest = y as usize * length;
        out.as_mut()[dest..dest + length].copy_from_slice(&image.as_raw()[begin..begin + length]);
    }
    Ok(out)
}
fn gray_image(
    w: u32,
    h: u32,
    mut pixel: impl FnMut(u32, u32) -> Luma<u8>,
    cancelled: &dyn Fn() -> bool,
) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    check_cancel(cancelled)?;
    let mut out = GrayImage::new(w, h);
    for y in 0..h {
        check_cancel(cancelled)?;
        for x in 0..w {
            out.put_pixel(x, y, pixel(x, y));
        }
    }
    Ok(out)
}
fn binary(
    w: u32,
    h: u32,
    mut predicate: impl FnMut(u32, u32) -> bool,
    cancelled: &dyn Fn() -> bool,
) -> Result<GrayImage> {
    gray_image(
        w,
        h,
        |x, y| Luma([if predicate(x, y) { 255 } else { 0 }]),
        cancelled,
    )
}

// Numerical port of mahotas 1.4.18 _histogram.cpp otsu; MIT notice in THIRD_PARTY_NOTICES.md.
fn otsu(gray: &GrayImage, cancelled: &dyn Fn() -> bool) -> Result<u8> {
    check_cancel(cancelled)?;
    let mut hist = [0.0; 256];
    for (i, p) in gray.pixels().enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        hist[p[0] as usize] += 1.0;
    }
    let hsum: f64 = hist[1..].iter().sum();
    if hsum == 0.0 {
        return Ok(0);
    }
    let mut nb = [0.0; 256];
    nb[0] = hist[0];
    for i in 1..256 {
        nb[i] = hist[i] + nb[i - 1];
    }
    let mut no = [0.0; 256];
    for i in 0..256 {
        no[i] = nb[255] - nb[i];
    }
    let mut mb = 0.0;
    let mut mo = hist
        .iter()
        .enumerate()
        .skip(1)
        .map(|(i, h)| i as f64 * h)
        .sum::<f64>()
        / hsum;
    let mut best = nb[0] * no[0] * (mb - mo) * (mb - mo);
    let mut threshold = 0;
    for t in 1..256 {
        if nb[t] == 0.0 {
            continue;
        }
        if no[t] == 0.0 {
            break;
        }
        mb = (mb * nb[t - 1] + t as f64 * hist[t]) / nb[t];
        mo = (mo * no[t - 1] - t as f64 * hist[t]) / no[t];
        let between = nb[t] * no[t] * (mb - mo) * (mb - mo);
        if between > best {
            best = between;
            threshold = t as u8;
        }
    }
    Ok(threshold)
}
#[derive(Clone, Copy, Default)]
struct Component {
    x: i32,
    y: i32,
    w: i32,
    h: i32,
    area: usize,
}
fn components(
    mask: &GrayImage,
    eight: bool,
    cancelled: &dyn Fn() -> bool,
) -> Result<(Vec<usize>, Vec<Component>)> {
    check_cancel(cancelled)?;
    let w = mask.width() as i32;
    let h = mask.height() as i32;
    check_cancel(cancelled)?;
    let mut labels = vec![0; mask.as_raw().len()];
    check_cancel(cancelled)?;
    let mut stats = vec![Component::default()];
    let mut queue = VecDeque::new();
    for y in 0..h {
        check_cancel(cancelled)?;
        for x in 0..w {
            let at = (y * w + x) as usize;
            if mask.as_raw()[at] == 0 || labels[at] > 0 {
                continue;
            }
            let id = stats.len();
            let mut s = Component {
                x,
                y,
                w: 1,
                h: 1,
                area: 0,
            };
            let mut xmax = x;
            let mut ymax = y;
            labels[at] = id;
            queue.push_back((x, y));
            while let Some((cx, cy)) = queue.pop_front() {
                if s.area.is_multiple_of(1024) {
                    check_cancel(cancelled)?;
                }
                s.area += 1;
                s.x = s.x.min(cx);
                s.y = s.y.min(cy);
                xmax = xmax.max(cx);
                ymax = ymax.max(cy);
                for dy in -1i32..=1 {
                    for dx in -1i32..=1 {
                        if (dx == 0 && dy == 0) || (!eight && dx.abs() + dy.abs() != 1) {
                            continue;
                        }
                        let nx = cx + dx;
                        let ny = cy + dy;
                        if nx < 0 || ny < 0 || nx >= w || ny >= h {
                            continue;
                        }
                        let n = (ny * w + nx) as usize;
                        if mask.as_raw()[n] > 0 && labels[n] == 0 {
                            labels[n] = id;
                            queue.push_back((nx, ny));
                        }
                    }
                }
            }
            // imkit adds one to mahotas' already end-exclusive bbox dimensions.
            s.w = xmax - s.x + 2;
            s.h = ymax - s.y + 2;
            stats.push(s);
        }
    }
    Ok((labels, stats))
}
// Mahotas' even kernel origin is floor(size/2); off-image neighbors are ignored.
fn morph(
    mask: &GrayImage,
    size: u32,
    iterations: u32,
    dilate: bool,
    cross: bool,
    cancelled: &dyn Fn() -> bool,
) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    let mut out = crop_gray(mask, [0, 0, mask.width(), mask.height()], cancelled)?;
    for _ in 0..iterations {
        if cross {
            out = binary(
                mask.width(),
                mask.height(),
                |x, y| {
                    let mut value = !dilate;
                    for (dx, dy) in [(0, 0), (-1, 0), (1, 0), (0, -1), (0, 1)] {
                        let nx = x as i32 + dx;
                        let ny = y as i32 + dy;
                        if nx < 0
                            || ny < 0
                            || nx >= mask.width() as i32
                            || ny >= mask.height() as i32
                        {
                            continue;
                        }
                        let on = out.get_pixel(nx as u32, ny as u32)[0] > 0;
                        if dilate {
                            value |= on;
                        } else {
                            value &= on;
                        }
                    }
                    value
                },
                cancelled,
            )?;
        } else {
            // Prefix sums keep full rectangular kernels linear in image pixels.
            for vertical in [false, true] {
                let length = if vertical {
                    mask.height()
                } else {
                    mask.width()
                };
                let lines = if vertical {
                    mask.width()
                } else {
                    mask.height()
                };
                check_cancel(cancelled)?;
                check_cancel(cancelled)?;
                let mut next = GrayImage::new(mask.width(), mask.height());
                check_cancel(cancelled)?;
                let mut prefix = vec![0u32; length as usize + 1];
                let center = (size / 2) as i32;
                let left = if dilate {
                    center - size as i32 + 1
                } else {
                    -center
                };
                let right = if dilate {
                    center + 1
                } else {
                    size as i32 - center
                };
                for line in 0..lines {
                    check_cancel(cancelled)?;
                    prefix[0] = 0;
                    for at in 0..length {
                        let p = if vertical {
                            out.get_pixel(line, at)
                        } else {
                            out.get_pixel(at, line)
                        };
                        prefix[at as usize + 1] = prefix[at as usize] + u32::from(p[0] > 0);
                    }
                    for at in 0..length {
                        let begin = (at as i32 + left).clamp(0, length as i32) as usize;
                        let end = (at as i32 + right).clamp(0, length as i32) as usize;
                        let n = prefix[end] - prefix[begin];
                        let on = if dilate {
                            n > 0
                        } else {
                            n == (end - begin) as u32
                        };
                        let p = Luma([if on { 255 } else { 0 }]);
                        if vertical {
                            next.put_pixel(line, at, p);
                        } else {
                            next.put_pixel(at, line, p);
                        }
                    }
                }
                out = next;
            }
        }
    }
    Ok(out)
}

fn content_mask(image: &RgbImage, cancelled: &dyn Fn() -> bool) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    let gray = gray_image(
        image.width(),
        image.height(),
        |x, y| {
            let p = image.get_pixel(x, y);
            Luma([((19595 * u32::from(p[0])
                + 38470 * u32::from(p[1])
                + 7471 * u32::from(p[2])
                + 32768)
                >> 16) as u8])
        },
        cancelled,
    )?;
    let t = otsu(&gray, cancelled)?;
    let mut minimum = 255;
    let mut maximum = 0;
    for (i, &p) in gray.as_raw().iter().enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        minimum = minimum.min(p);
        maximum = maximum.max(p);
    }
    let black = minimum < t;
    let white = maximum > t;
    check_cancel(cancelled)?;
    let mut result = GrayImage::new(image.width(), image.height());
    for dark in [true, false] {
        let m = binary(
            image.width(),
            image.height(),
            |x, y| {
                let p = gray.get_pixel(x, y)[0];
                if dark {
                    if black { p < t } else { p == minimum }
                } else if white {
                    p > t
                } else {
                    p == maximum
                }
            },
            cancelled,
        )?;
        let (labels, stats) = components(&m, true, cancelled)?;
        check_cancel(cancelled)?;
        let mut keep = vec![false; stats.len()];
        for (id, s) in stats.iter().enumerate().skip(1) {
            if id % 1024 == 0 {
                check_cancel(cancelled)?;
            }
            keep[id] = (s.area > 10 || (s.area >= 4 && s.w <= 6 && s.h <= 6))
                && s.x >= 1
                && s.y >= 1
                && s.x + s.w < image.width() as i32
                && s.y + s.h < image.height() as i32
                && (image.width() * image.height() <= 150
                    || s.area < (image.width() * image.height() / 2) as usize);
        }
        for (i, (p, &label)) in result.pixels_mut().zip(&labels).enumerate() {
            if i % 1024 == 0 {
                check_cancel(cancelled)?;
            }
            if keep[label] {
                p[0] = 255;
            }
        }
    }
    Ok(result)
}
fn in_rect(x: i32, y: i32, r: [i32; 4]) -> bool {
    x >= r[0] && y >= r[1] && x < r[2] && y < r[3]
}
fn anchored(
    mask: &GrayImage,
    text: [i32; 4],
    padding: i32,
    cancelled: &dyn Fn() -> bool,
) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    let (labels, stats) = components(mask, false, cancelled)?;
    check_cancel(cancelled)?;
    let mut core = vec![0usize; stats.len()];
    check_cancel(cancelled)?;
    let mut candidate = vec![false; stats.len()];
    for y in 0..mask.height() {
        check_cancel(cancelled)?;
        for x in 0..mask.width() {
            let id = labels[(y * mask.width() + x) as usize];
            if in_rect(
                x as i32,
                y as i32,
                [
                    text[0] - padding,
                    text[1] - padding,
                    text[2] + padding,
                    text[3] + padding,
                ],
            ) {
                candidate[id] = true;
            }
            if in_rect(
                x as i32,
                y as i32,
                [text[0] - 2, text[1] - 2, text[2] + 2, text[3] + 2],
            ) {
                core[id] += 1;
            }
        }
    }
    let limit = 24.max(
        (0.3 * f64::from((text[2] - text[0]).max(text[3] - text[1]).max(1))).round_ties_even()
            as i32,
    );
    let outline = |s: &Component| {
        s.area as f64 / f64::from((s.w * s.h).max(1)) < 0.08 && s.w.max(s.h) > limit
    };
    let mut anchors = Vec::new();
    for id in 1..stats.len() {
        if id % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        if candidate[id] && core[id] as f64 / stats[id].area as f64 >= 0.2 && !outline(&stats[id]) {
            anchors.push(id);
        }
    }
    check_cancel(cancelled)?;
    let mut keep = vec![false; stats.len()];
    for &id in &anchors {
        check_cancel(cancelled)?;
        keep[id] = true;
    }
    for id in 1..stats.len() {
        check_cancel(cancelled)?;
        if !candidate[id] || keep[id] || outline(&stats[id]) {
            continue;
        }
        let c = stats[id];
        for &a in &anchors {
            check_cancel(cancelled)?;
            let a = stats[a];
            let area = c.area.min(a.area) as f64 / c.area.max(a.area) as f64;
            let row = (c.y + c.h).min(a.y + a.h) - c.y.max(a.y);
            let col = (c.x + c.w).min(a.x + a.w) - c.x.max(a.x);
            let gx = (c.x.max(a.x) - (c.x + c.w).min(a.x + a.w)).max(0);
            let gy = (c.y.max(a.y) - (c.y + c.h).min(a.y + a.h)).max(0);
            let same_row = f64::from(row.max(0)) >= 0.5 * f64::from(c.h.min(a.h))
                && f64::from(c.h.min(a.h)) / f64::from(c.h.max(a.h)) >= 0.45
                && gx <= 18.max((0.8 * f64::from(c.h.max(a.h))).round_ties_even() as i32);
            let same_col = f64::from(col.max(0)) >= 0.5 * f64::from(c.w.min(a.w))
                && f64::from(c.w.min(a.w)) / f64::from(c.w.max(a.w)) >= 0.45
                && gy <= 18.max((0.8 * f64::from(c.w.max(a.w))).round_ties_even() as i32);
            if area >= 0.18 && (same_row || same_col) {
                keep[id] = true;
                break;
            }
        }
    }
    binary(
        mask.width(),
        mask.height(),
        |x, y| keep[labels[(y * mask.width() + x) as usize]],
        cancelled,
    )
}
fn fill_holes(mask: &GrayImage, cancelled: &dyn Fn() -> bool) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    let inverse = binary(
        mask.width(),
        mask.height(),
        |x, y| mask.get_pixel(x, y)[0] == 0,
        cancelled,
    )?;
    let (labels, stats) = components(&inverse, false, cancelled)?;
    check_cancel(cancelled)?;
    let mut border = vec![false; stats.len()];
    for y in 0..mask.height() {
        check_cancel(cancelled)?;
        for x in 0..mask.width() {
            if x == 0 || y == 0 || x + 1 == mask.width() || y + 1 == mask.height() {
                border[labels[(y * mask.width() + x) as usize]] = true;
            }
        }
    }
    binary(
        mask.width(),
        mask.height(),
        |x, y| !border[labels[(y * mask.width() + x) as usize]] || mask.get_pixel(x, y)[0] > 0,
        cancelled,
    )
}
/// Seed-background connected segmentation, with the retained ellipse/envelope fallback.
pub fn bubble_clip(
    image: &RgbImage,
    bounds: [u32; 4],
    bubble: [i32; 4],
    seed: Option<[i32; 4]>,
    inset: u32,
    cancelled: &dyn Fn() -> bool,
) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    validate(image)?;
    ensure!(
        bounds[0] < bounds[2]
            && bounds[1] < bounds[3]
            && bounds[2] <= image.width()
            && bounds[3] <= image.height(),
        "invalid clip bounds"
    );
    ensure!(
        bubble.iter().all(|&v| v.unsigned_abs() <= 1000000)
            && seed.is_none_or(|r| r.iter().all(|&v| v.unsigned_abs() <= 1000000)),
        "excessive bubble coordinates"
    );
    let w = bounds[2] - bounds[0];
    let h = bounds[3] - bounds[1];
    let x1 = bounds[0] as i32;
    let y1 = bounds[1] as i32;
    let cx = f64::from(bubble[0] + bubble[2]) / 2.0 - f64::from(x1);
    let cy = f64::from(bubble[1] + bubble[3]) / 2.0 - f64::from(y1);
    let rx = (f64::from(bubble[2] - bubble[0]) / 2.0 - f64::from(inset)).max(1.0);
    let ry = (f64::from(bubble[3] - bubble[1]) / 2.0 - f64::from(inset)).max(1.0);
    let ellipse = binary(
        w,
        h,
        |x, y| ((f64::from(x) - cx) / rx).powi(2) + ((f64::from(y) - cy) / ry).powi(2) <= 1.0,
        cancelled,
    )?;
    let crop = [
        (bubble[0] - 5).clamp(0, image.width() as i32) as u32,
        (bubble[1] - 5).clamp(0, image.height() as i32) as u32,
        (bubble[2] + 5).clamp(0, image.width() as i32) as u32,
        (bubble[3] + 5).clamp(0, image.height() as i32) as u32,
    ];
    if crop[0] >= crop[2] || crop[1] >= crop[3] {
        return Ok(ellipse);
    }
    let rgb = crop_rgb(image, crop, cancelled)?;
    let gray = gray_image(
        rgb.width(),
        rgb.height(),
        |x, y| {
            let p = rgb.get_pixel(x, y);
            Luma([
                (0.299 * f64::from(p[2]) + 0.587 * f64::from(p[1]) + 0.114 * f64::from(p[0])) as u8,
            ])
        },
        cancelled,
    )?;
    let center = [(bubble[0] + bubble[2]) / 2, (bubble[1] + bubble[3]) / 2];
    let seedbox = seed.unwrap_or([center[0] - 5, center[1] - 5, center[0] + 5, center[1] + 5]);
    let s = [
        (seedbox[0] - crop[0] as i32).clamp(0, rgb.width() as i32),
        (seedbox[1] - crop[1] as i32).clamp(0, rgb.height() as i32),
        (seedbox[2] - crop[0] as i32).clamp(0, rgb.width() as i32),
        (seedbox[3] - crop[1] as i32).clamp(0, rgb.height() as i32),
    ];
    if s[0] >= s[2] || s[1] >= s[3] {
        return Ok(ellipse);
    }
    let mut hist = [0usize; 16];
    for y in s[1]..s[3] {
        check_cancel(cancelled)?;
        for x in s[0]..s[2] {
            hist[(gray.get_pixel(x as u32, y as u32)[0] / 16) as usize] += 1;
        }
    }
    let mut mode = 0;
    for i in 1..16 {
        if hist[i] > hist[mode] {
            mode = i;
        }
    }
    let bg = (mode * 16 + 8) as f64;
    let candidate = binary(
        rgb.width(),
        rgb.height(),
        |x, y| (f64::from(gray.get_pixel(x, y)[0]) - bg).abs() <= 20.0,
        cancelled,
    )?;
    let (labels, stats) = components(&candidate, false, cancelled)?;
    check_cancel(cancelled)?;
    let mut keep = vec![false; stats.len()];
    for y in s[1]..s[3] {
        check_cancel(cancelled)?;
        for x in s[0]..s[2] {
            let id = labels[(y as u32 * rgb.width() + x as u32) as usize];
            if id > 0 {
                keep[id] = true;
            }
        }
    }
    if !keep.iter().any(|&v| v) {
        return Ok(ellipse);
    }
    let mut segmented = binary(
        rgb.width(),
        rgb.height(),
        |x, y| keep[labels[(y * rgb.width() + x) as usize]],
        cancelled,
    )?;
    let br = [
        bubble[0] - crop[0] as i32,
        bubble[1] - crop[1] as i32,
        bubble[2] - crop[0] as i32,
        bubble[3] - crop[1] as i32,
    ];
    let mut touch = 0;
    let mut total = 0;
    for y in [br[1], br[3] - 1] {
        check_cancel(cancelled)?;
        if y >= 0 && y < rgb.height() as i32 {
            for x in br[0].max(0)..br[2].min(rgb.width() as i32) {
                total += 1;
                if segmented.get_pixel(x as u32, y as u32)[0] > 0 {
                    touch += 1;
                }
            }
        }
    }
    for x in [br[0], br[2] - 1] {
        if x >= 0 && x < rgb.width() as i32 {
            for y in br[1].max(0)..br[3].min(rgb.height() as i32) {
                check_cancel(cancelled)?;
                total += 1;
                if segmented.get_pixel(x as u32, y as u32)[0] > 0 {
                    touch += 1;
                }
            }
        }
    }
    if total > 0 && f64::from(touch) / f64::from(total) >= 0.5 {
        return Ok(ellipse);
    }
    segmented = fill_holes(&segmented, cancelled)?;
    if inset > 0 {
        segmented = morph(&segmented, 3, inset.min(2), false, true, cancelled)?;
    }
    binary(
        w,
        h,
        |x, y| {
            let gx = x + bounds[0];
            let gy = y + bounds[1];
            let mapped = gx >= crop[0]
                && gy >= crop[1]
                && gx < crop[2]
                && gy < crop[3]
                && segmented.get_pixel(gx - crop[0], gy - crop[1])[0] > 0;
            mapped
                || (seed.is_some()
                    && ellipse.get_pixel(x, y)[0] > 0
                    && in_rect(
                        gx as i32,
                        gy as i32,
                        [
                            seedbox[0] - 2,
                            seedbox[1] - 2,
                            seedbox[2] + 2,
                            seedbox[3] + 2,
                        ],
                    ))
        },
        cancelled,
    )
}
fn clip_components(
    mask: &GrayImage,
    clip: &GrayImage,
    padding: u32,
    iterations: u32,
    cancelled: &dyn Fn() -> bool,
) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    let (labels, stats) = components(mask, false, cancelled)?;
    check_cancel(cancelled)?;
    let mut keep = vec![false; stats.len()];
    for (i, (&label, p)) in labels.iter().zip(clip.pixels()).enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        if label > 0 && p[0] > 0 {
            keep[label] = true;
        }
    }
    let kept = binary(
        mask.width(),
        mask.height(),
        |x, y| clip.get_pixel(x, y)[0] > 0 && keep[labels[(y * mask.width() + x) as usize]],
        cancelled,
    )?;
    if padding == 0 {
        return Ok(kept);
    }
    let dilated = morph(&kept, padding, iterations, true, false, cancelled)?;
    binary(
        mask.width(),
        mask.height(),
        |x, y| clip.get_pixel(x, y)[0] > 0 && dilated.get_pixel(x, y)[0] > 0,
        cancelled,
    )
}
/// Reproduces build_block_mask_data; an empty-but-present clipped result stays present.
pub fn block_mask(
    image: &RgbImage,
    block: &TextBlock,
    options: MaskOptions,
    cancelled: &dyn Fn() -> bool,
) -> Result<Option<BlockMask>> {
    check_cancel(cancelled)?;
    validate(image)?;
    ensure!(
        options.padding > 0 && options.padding <= 64,
        "mask padding must be 1..64"
    );
    ensure!(
        block.xyxy.iter().all(|&v| v.unsigned_abs() <= 1000000)
            && block
                .bubble_xyxy
                .is_none_or(|r| r.iter().all(|&v| v.unsigned_abs() <= 1000000)),
        "excessive mask coordinates"
    );
    if options.require_text_or_translation && block.text.is_empty() && block.translation.is_empty()
    {
        return Ok(None);
    }
    let bounds = crop_bounds(image, block, options.padding);
    if bounds[0] >= bounds[2]
        || bounds[1] >= bounds[3]
        || bounds[2] > image.width()
        || bounds[3] > image.height()
    {
        return Ok(None);
    }
    let mut mask = content_mask(&crop_rgb(image, bounds, cancelled)?, cancelled)?;
    if count(&mask, cancelled)? == 0 {
        return Ok(None);
    }
    mask = morph(
        &morph(&mask, 3, 1, true, false, cancelled)?,
        3,
        1,
        false,
        false,
        cancelled,
    )?;
    let bubble = block
        .bubble_xyxy
        .filter(|_| options.clip_to_bubble && block.text_class == "text_bubble");
    let text = [
        block.xyxy[0] - bounds[0] as i32,
        block.xyxy[1] - bounds[1] as i32,
        block.xyxy[2] - bounds[0] as i32,
        block.xyxy[3] - bounds[1] as i32,
    ];
    if let Some(bb) = bubble {
        mask = anchored(
            &mask,
            text,
            (options.padding + 23).clamp(16, 32) as i32,
            cancelled,
        )?;
        let clip = bubble_clip(
            image,
            bounds,
            bb,
            Some(block.xyxy),
            options.padding.max(1),
            cancelled,
        )?;
        let mut dilated = clip_components(&mask, &clip, options.padding, 3, cancelled)?;
        let halo = morph(&mask, 5, 1, true, false, cancelled)?;
        for y in 0..mask.height() {
            check_cancel(cancelled)?;
            for x in 0..mask.width() {
                if !in_rect(
                    x as i32,
                    y as i32,
                    [text[0] - 2, text[1] - 2, text[2] + 2, text[3] + 2],
                ) && halo.get_pixel(x, y)[0] == 0
                {
                    dilated.put_pixel(x, y, Luma([0]));
                }
            }
        }
        mask = dilated;
    } else {
        mask = morph(&mask, options.padding, 3, true, false, cancelled)?;
    }
    check_cancel(cancelled)?;
    Ok(Some(BlockMask { bounds, mask }))
}
pub fn generate_mask(
    image: &RgbImage,
    blocks: &[TextBlock],
    padding: u32,
    cancelled: &dyn Fn() -> bool,
) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    validate(image)?;
    ensure!(blocks.len() <= 4096, "too many mask blocks");
    check_cancel(cancelled)?;
    let mut result = GrayImage::new(image.width(), image.height());
    for block in blocks {
        check_cancel(cancelled)?;
        if let Some(entry) = block_mask(
            image,
            block,
            MaskOptions {
                padding,
                ..Default::default()
            },
            cancelled,
        )? {
            for y in 0..entry.mask.height() {
                check_cancel(cancelled)?;
                for x in 0..entry.mask.width() {
                    result.get_pixel_mut(x + entry.bounds[0], y + entry.bounds[1])[0] |=
                        entry.mask.get_pixel(x, y)[0];
                }
            }
        }
    }
    check_cancel(cancelled)?;
    Ok(result)
}

fn percentile(pixels: &[[u8; 3]], q: f64, cancelled: &dyn Fn() -> bool) -> Result<[f64; 3]> {
    check_cancel(cancelled)?;
    let mut hist = [[0usize; 256]; 3];
    for (i, p) in pixels.iter().enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        for c in 0..3 {
            hist[c][p[c] as usize] += 1;
        }
    }
    let pos = (pixels.len() - 1) as f64 * q;
    Ok(std::array::from_fn(|c| {
        let select = |index| {
            let mut total = 0;
            for (value, n) in hist[c].iter().enumerate() {
                total += n;
                if total > index {
                    return value as f64;
                }
            }
            255.0
        };
        let low = select(pos.floor() as usize);
        let high = select(pos.ceil() as usize);
        low + (high - low) * (pos - pos.floor())
    }))
}
fn median_rgb(pixels: &[[u8; 3]], cancelled: &dyn Fn() -> bool) -> Result<[f32; 3]> {
    Ok(percentile(pixels, 0.5, cancelled)?.map(|v| v as f32))
}
fn region_pixels(
    image: &RgbImage,
    mask: &GrayImage,
    cancelled: &dyn Fn() -> bool,
) -> Result<Vec<[u8; 3]>> {
    check_cancel(cancelled)?;
    let mut out = Vec::new();
    for (i, (p, m)) in image.pixels().zip(mask.pixels()).enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        if m[0] > 0 {
            out.push(p.0);
        }
    }
    Ok(out)
}
fn count(mask: &GrayImage, cancelled: &dyn Fn() -> bool) -> Result<usize> {
    check_cancel(cancelled)?;
    let mut n = 0;
    for (i, p) in mask.pixels().enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        n += usize::from(p[0] > 0);
    }
    Ok(n)
}
fn matching_pixels(
    pixels: &[[u8; 3]],
    mut predicate: impl FnMut(&[u8; 3]) -> bool,
    cancelled: &dyn Fn() -> bool,
) -> Result<usize> {
    let mut n = 0;
    for (i, p) in pixels.iter().enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        n += usize::from(predicate(p));
    }
    Ok(n)
}
fn uniform(
    image: &RgbImage,
    b: &TextBlock,
    r: [u32; 4],
    mask: &GrayImage,
    cancelled: &dyn Fn() -> bool,
) -> Result<bool> {
    check_cancel(cancelled)?;
    let Some(bb) = b.bubble_xyxy else {
        return Ok(false);
    };
    let clip = bubble_clip(image, r, bb, Some(b.xyxy), 7, cancelled)?;
    let crop = crop_rgb(image, r, cancelled)?;
    let halo = morph(mask, 5, 2, true, false, cancelled)?;
    let sample = binary(
        mask.width(),
        mask.height(),
        |x, y| clip.get_pixel(x, y)[0] > 0 && halo.get_pixel(x, y)[0] == 0,
        cancelled,
    )?;
    let pixels = region_pixels(&crop, &sample, cancelled)?;
    if pixels.len() < 64 {
        return Ok(false);
    }
    let med = median_rgb(&pixels, cancelled)?;
    let close = matching_pixels(
        &pixels,
        |p| (0..3).all(|c| (f32::from(p[c]) - med[c]).abs() <= 12.0),
        cancelled,
    )?;
    if close as f64 / (pixels.len() as f64) < 0.94 {
        return Ok(false);
    }
    let mut bbox = [mask.width(), mask.height(), 0, 0];
    for y in 0..mask.height() {
        check_cancel(cancelled)?;
        for x in 0..mask.width() {
            if clip.get_pixel(x, y)[0] > 0 {
                bbox[0] = bbox[0].min(x);
                bbox[1] = bbox[1].min(y);
                bbox[2] = bbox[2].max(x + 1);
                bbox[3] = bbox[3].max(y + 1);
            }
        }
    }
    let min_count = 64.max((pixels.len() as f64 * 0.015).round_ties_even() as usize);
    if bbox[0] < bbox[2] && bbox[1] < bbox[3] {
        for gy in 0..3 {
            for gx in 0..3 {
                let cell = [
                    bbox[0] + (f64::from(gx * (bbox[2] - bbox[0])) / 3.0).round_ties_even() as u32,
                    bbox[1] + (f64::from(gy * (bbox[3] - bbox[1])) / 3.0).round_ties_even() as u32,
                    bbox[0]
                        + (f64::from((gx + 1) * (bbox[2] - bbox[0])) / 3.0).round_ties_even()
                            as u32,
                    bbox[1]
                        + (f64::from((gy + 1) * (bbox[3] - bbox[1])) / 3.0).round_ties_even()
                            as u32,
                ];
                let cp = region_pixels(
                    &crop_rgb(&crop, cell, cancelled)?,
                    &crop_gray(&sample, cell, cancelled)?,
                    cancelled,
                )?;
                if cp.len() >= min_count {
                    let cm = median_rgb(&cp, cancelled)?;
                    if (0..3).any(|c| (cm[c] - med[c]).abs() > 12.0) {
                        return Ok(false);
                    }
                }
            }
        }
    }
    let masked = binary(
        mask.width(),
        mask.height(),
        |x, y| clip.get_pixel(x, y)[0] > 0 && mask.get_pixel(x, y)[0] > 0,
        cancelled,
    )?;
    let n = count(&masked, cancelled)?;
    if n >= 64 && n as f64 / count(&clip, cancelled)?.max(1) as f64 >= 0.2 {
        let mm = median_rgb(&region_pixels(&crop, &masked, cancelled)?, cancelled)?;
        if (0..3).any(|c| (mm[c] - med[c]).abs() > 12.0) {
            return Ok(false);
        }
    }
    Ok(true)
}
fn fill_color(
    crop: &RgbImage,
    masked: &GrayImage,
    background: &GrayImage,
    cancelled: &dyn Fn() -> bool,
) -> Result<Option<[f32; 3]>> {
    check_cancel(cancelled)?;
    let pixels = region_pixels(crop, background, cancelled)?;
    if pixels.len() < 64
        || count(masked, cancelled)? as f64 / (count(masked, cancelled)? + pixels.len()) as f64
            > 0.9
    {
        return Ok(None);
    }
    check_cancel(cancelled)?;
    let mut bins: Vec<Vec<[u8; 3]>> = vec![Vec::new(); 4096];
    for (i, &p) in pixels.iter().enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        let k =
            (usize::from(p[0] / 16) << 8) | (usize::from(p[1] / 16) << 4) | usize::from(p[2] / 16);
        bins[k].push(p);
    }
    let mut order: Vec<_> = (0..4096).filter(|&i| !bins[i].is_empty()).collect();
    order.sort_by_key(|&i| std::cmp::Reverse((bins[i].len(), i)));
    order.truncate(16);
    let minimum = 48.max((pixels.len() as f64 * 0.015) as usize);
    let mut candidates = Vec::new();
    for i in order {
        if bins[i].len() < minimum {
            continue;
        }
        let med = median_rgb(&bins[i], cancelled)?;
        let lo = percentile(&bins[i], 0.1, cancelled)?;
        let hi = percentile(&bins[i], 0.9, cancelled)?;
        let spread = (0..3).map(|c| hi[c] - lo[c]).fold(0.0, f64::max);
        candidates.push((bins[i].len(), med, (med[0] + med[1] + med[2]) / 3.0, spread));
    }
    let Some(&largest) = candidates.first() else {
        return Ok(None);
    };
    let selected = candidates
        .iter()
        .find(|c| c.2 >= 150.0 && c.0 >= minimum.max((largest.0 as f64 * 0.12) as usize))
        .copied()
        .unwrap_or(largest);
    let pixel_count = pixels.len();
    let mut valid = Vec::new();
    for (i, &p) in pixels.iter().enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        if selected.2 < 80.0
            || 0.299 * f64::from(p[2]) + 0.587 * f64::from(p[1]) + 0.114 * f64::from(p[0]) >= 50.0
        {
            valid.push(p);
        }
    }
    if valid.is_empty() {
        check_cancel(cancelled)?;
        valid = pixels;
    }
    let close = matching_pixels(
        &valid,
        |p| (0..3).all(|c| (f32::from(p[c]) - selected.1[c]).abs() <= 15.0),
        cancelled,
    )?;
    if close as f64 / (valid.len() as f64) < 0.55
        || (selected.0 < 96 && selected.0 as f64 / (pixel_count as f64) < 0.03)
        || selected.3 > 48.0
    {
        return Ok(None);
    }
    Ok(Some(selected.1))
}
// Pillow12.3 GaussianBlur(1.0): three fractional box passes per axis, byte rounding each pass.
fn soft_blur(mask: &GrayImage, cancelled: &dyn Fn() -> bool) -> Result<GrayImage> {
    check_cancel(cancelled)?;
    let radius = 0.25f32;
    let ww = ((1u32 << 24) as f32 / (radius * 2.0 + 1.0)) as u32;
    let fw = ((1u32 << 24) - ww) / 2;
    let mut out = crop_gray(mask, [0, 0, mask.width(), mask.height()], cancelled)?;
    for vertical in [false, true] {
        for _ in 0..3 {
            out = gray_image(
                mask.width(),
                mask.height(),
                |x, y| {
                    let at = if vertical { y } else { x };
                    let last = if vertical {
                        mask.height() - 1
                    } else {
                        mask.width() - 1
                    };
                    let get = |p| {
                        u32::from(if vertical {
                            out.get_pixel(x, p)[0]
                        } else {
                            out.get_pixel(p, y)[0]
                        })
                    };
                    Luma([((get(at) * ww
                        + (get(at.saturating_sub(1)) + get((at + 1).min(last))) * fw
                        + (1 << 23))
                        >> 24) as u8])
                },
                cancelled,
            )?;
        }
    }
    Ok(out)
}
fn fast_fill(
    image: &mut RgbImage,
    residual: &mut GrayImage,
    b: &TextBlock,
    r: [u32; 4],
    mask: &GrayImage,
    cancelled: &dyn Fn() -> bool,
) -> Result<bool> {
    check_cancel(cancelled)?;
    let crop = crop_rgb(image, r, cancelled)?;
    let remainder = crop_gray(residual, r, cancelled)?;
    let masked = binary(
        mask.width(),
        mask.height(),
        |x, y| mask.get_pixel(x, y)[0] > 0 && remainder.get_pixel(x, y)[0] > 0,
        cancelled,
    )?;
    if count(&masked, cancelled)? == 0 {
        return Ok(false);
    }
    let mut background = binary(
        mask.width(),
        mask.height(),
        |x, y| mask.get_pixel(x, y)[0] == 0,
        cancelled,
    )?;
    let text = [
        b.xyxy[0] - r[0] as i32,
        b.xyxy[1] - r[1] as i32,
        b.xyxy[2] - r[0] as i32,
        b.xyxy[3] - r[1] as i32,
    ];
    let inside = binary(
        mask.width(),
        mask.height(),
        |x, y| masked.get_pixel(x, y)[0] > 0 && in_rect(x as i32, y as i32, text),
        cancelled,
    )?;
    if count(&inside, cancelled)? >= 8
        && count(&inside, cancelled)? as f64 / count(&masked, cancelled)? as f64 >= 0.6
    {
        let local = binary(
            mask.width(),
            mask.height(),
            |x, y| background.get_pixel(x, y)[0] > 0 && in_rect(x as i32, y as i32, text),
            cancelled,
        )?;
        if count(&local, cancelled)? >= 32 {
            background = local;
        }
    }
    let halo = morph(mask, 3, 1, true, false, cancelled)?;
    let safe = binary(
        mask.width(),
        mask.height(),
        |x, y| background.get_pixel(x, y)[0] > 0 && halo.get_pixel(x, y)[0] == 0,
        cancelled,
    )?;
    if count(&safe, cancelled)? >= 32 {
        background = safe;
    }
    if count(&background, cancelled)? < 32 {
        return Ok(false);
    }
    let Some(color) = fill_color(&crop, &masked, &background, cancelled)? else {
        return Ok(false);
    };
    let near = morph(&masked, 17, 1, true, false, cancelled)?;
    let (labels, stats) = components(&remainder, true, cancelled)?;
    check_cancel(cancelled)?;
    let mut keep = vec![false; stats.len()];
    for (i, (&l, p)) in labels.iter().zip(near.pixels()).enumerate() {
        if i % 1024 == 0 {
            check_cancel(cancelled)?;
        }
        if l > 0 && p[0] > 0 {
            keep[l] = true;
        }
    }
    let mut applied = binary(
        mask.width(),
        mask.height(),
        |x, y| keep[labels[(y * mask.width() + x) as usize]],
        cancelled,
    )?;
    if !keep.iter().any(|&v| v) {
        applied = masked;
    }
    let clip = bubble_clip(
        image,
        r,
        b.bubble_xyxy
            .ok_or_else(|| anyhow::anyhow!("fast fill requires bubble bounds"))?,
        Some(b.xyxy),
        7,
        cancelled,
    )?;
    applied = clip_components(&applied, &clip, 0, 1, cancelled)?;
    let soft = soft_blur(&applied, cancelled)?;
    for y in 0..mask.height() {
        check_cancel(cancelled)?;
        for x in 0..mask.width() {
            let alpha = if clip.get_pixel(x, y)[0] > 0 {
                f32::from(soft.get_pixel(x, y)[0]) / 255.0
            } else {
                0.0
            };
            let mut p = *crop.get_pixel(x, y);
            for c in 0..3 {
                p[c] = (f32::from(p[c]) * (1.0 - alpha) + color[c] * alpha)
                    .round_ties_even()
                    .clamp(0.0, 255.0) as u8;
            }
            image.put_pixel(r[0] + x, r[1] + y, p);
            if applied.get_pixel(x, y)[0] > 0 {
                residual.put_pixel(r[0] + x, r[1] + y, Luma([0]));
            }
        }
    }
    Ok(true)
}
pub struct FastCleanup {
    pub image: RgbImage,
    pub residual_mask: GrayImage,
    pub cleaned_blocks: usize,
}
/// Returns owned flat-fill results and the untouched residual for the native cleaner.
pub fn fast_bubble_cleanup(
    image: &RgbImage,
    mask: &GrayImage,
    blocks: &[TextBlock],
    cancelled: &dyn Fn() -> bool,
) -> Result<FastCleanup> {
    check_cancel(cancelled)?;
    validate(image)?;
    ensure!(
        mask.dimensions() == image.dimensions(),
        "cleanup mask dimensions differ"
    );
    ensure!(blocks.len() <= 4096, "too many cleanup blocks");
    let mut out = FastCleanup {
        image: crop_rgb(image, [0, 0, image.width(), image.height()], cancelled)?,
        residual_mask: crop_gray(mask, [0, 0, mask.width(), mask.height()], cancelled)?,
        cleaned_blocks: 0,
    };
    let mut cleaned = Vec::new();
    for b in blocks {
        check_cancel(cancelled)?;
        if b.text_class != "text_bubble" || b.bubble_xyxy.is_none() {
            continue;
        }
        ensure!(
            b.xyxy
                .iter()
                .chain(b.bubble_xyxy.iter().flatten())
                .all(|v| v.unsigned_abs() <= 1000000),
            "excessive cleanup bounds"
        );
        let r = expanded(b.bubble_xyxy.unwrap_or(b.xyxy), image);
        if r[0] >= r[2] || r[1] >= r[3] {
            continue;
        }
        let mut local = crop_gray(&out.residual_mask, r, cancelled)?;
        for (i, p) in local.pixels_mut().enumerate() {
            if i % 1024 == 0 {
                check_cancel(cancelled)?;
            }
            if p[0] > 0 {
                p[0] = 255;
            }
        }
        if count(&local, cancelled)? == 0 {
            continue;
        }
        if !uniform(image, b, r, &local, cancelled)? {
            continue;
        }
        let fallback = block_mask(
            image,
            b,
            MaskOptions {
                require_text_or_translation: false,
                ..Default::default()
            },
            cancelled,
        )?;
        let routing = if let Some(entry) = fallback.as_ref() {
            check_cancel(cancelled)?;
            let mut route = GrayImage::new(local.width(), local.height());
            for y in 0..entry.mask.height() {
                check_cancel(cancelled)?;
                for x in 0..entry.mask.width() {
                    let gx = x + entry.bounds[0];
                    let gy = y + entry.bounds[1];
                    if gx >= r[0] && gy >= r[1] && gx < r[2] && gy < r[3] {
                        route.put_pixel(gx - r[0], gy - r[1], *entry.mask.get_pixel(x, y));
                    }
                }
            }
            if count(&route, cancelled)? > 0 {
                route
            } else {
                crop_gray(&local, [0, 0, local.width(), local.height()], cancelled)?
            }
        } else {
            crop_gray(&local, [0, 0, local.width(), local.height()], cancelled)?
        };
        if !uniform(image, b, r, &routing, cancelled)? {
            continue;
        }
        local = clip_components(
            &local,
            &bubble_clip(
                image,
                r,
                b.bubble_xyxy.unwrap_or(b.xyxy),
                Some(b.xyxy),
                7,
                cancelled,
            )?,
            0,
            1,
            cancelled,
        )?;
        if count(&local, cancelled)? == 0 {
            continue;
        }
        if !fast_fill(
            &mut out.image,
            &mut out.residual_mask,
            b,
            r,
            &local,
            cancelled,
        )? {
            let Some(entry) = fallback else {
                continue;
            };
            if !fast_fill(
                &mut out.image,
                &mut out.residual_mask,
                b,
                entry.bounds,
                &entry.mask,
                cancelled,
            )? {
                continue;
            }
            if r != entry.bounds {
                let retry = crop_gray(&out.residual_mask, r, cancelled)?;
                if count(&retry, cancelled)? > 0 {
                    let _ = fast_fill(
                        &mut out.image,
                        &mut out.residual_mask,
                        b,
                        r,
                        &retry,
                        cancelled,
                    )?;
                }
            }
        }
        out.cleaned_blocks += 1;
        cleaned.push((b, r));
    }
    if !cleaned.is_empty() {
        check_cancel(cancelled)?;
        check_cancel(cancelled)?;
        let mut scope = GrayImage::new(image.width(), image.height());
        check_cancel(cancelled)?;
        let mut allowed = GrayImage::new(image.width(), image.height());
        for (b, r) in cleaned {
            let clip = bubble_clip(
                image,
                r,
                b.bubble_xyxy.unwrap_or(b.xyxy),
                Some(b.xyxy),
                7,
                cancelled,
            )?;
            for y in 0..clip.height() {
                check_cancel(cancelled)?;
                for x in 0..clip.width() {
                    scope.put_pixel(r[0] + x, r[1] + y, Luma([255]));
                    allowed.get_pixel_mut(r[0] + x, r[1] + y)[0] |= clip.get_pixel(x, y)[0];
                }
            }
        }
        for (i, ((p, s), a)) in out
            .residual_mask
            .pixels_mut()
            .zip(scope.pixels())
            .zip(allowed.pixels())
            .enumerate()
        {
            if i % 1024 == 0 {
                check_cancel(cancelled)?;
            }
            if s[0] > 0 && a[0] == 0 {
                p[0] = 0;
            }
        }
    }
    check_cancel(cancelled)?;
    Ok(out)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn threshold_and_even_origin() -> Result<()> {
        let cancelled = &|| false;
        assert_eq!(
            otsu(
                &GrayImage::from_raw(2, 1, vec![0, 255]).unwrap_or_default(),
                cancelled
            )?,
            0
        );
        assert_eq!(
            otsu(
                &GrayImage::from_raw(4, 1, vec![1, 2, 3, 4]).unwrap_or_default(),
                cancelled
            )?,
            2
        );
        let mut mask = GrayImage::new(6, 6);
        mask.put_pixel(2, 2, Luma([255]));
        let output = morph(&mask, 2, 1, true, false, cancelled)?;
        assert_eq!(output.pixels().filter(|p| p[0] > 0).count(), 4);
        assert_eq!(output.get_pixel(1, 1)[0], 255);
        assert_eq!(output.get_pixel(3, 3)[0], 0);
        Ok(())
    }
    #[test]
    fn holes_and_diagonal_connectivity() -> Result<()> {
        let cancelled = &|| false;
        let mask = binary(5, 5, |x, y| x == 0 || y == 0 || x == 4 || y == 4, cancelled)?;
        assert!(fill_holes(&mask, cancelled)?.pixels().all(|p| p[0] == 255));
        let diagonal = binary(3, 3, |x, y| x == y, cancelled)?;
        assert_eq!(components(&diagonal, false, cancelled)?.1.len(), 4);
        assert_eq!(components(&diagonal, true, cancelled)?.1.len(), 2);
        let rectangle = binary(
            8,
            8,
            |x, y| (3..7).contains(&x) && (2..5).contains(&y),
            cancelled,
        )?;
        let (_, stats) = components(&rectangle, true, cancelled)?;
        assert_eq!((stats[1].w, stats[1].h, stats[1].area), (5, 4, 12));
        Ok(())
    }
    #[test]
    fn cancellation_inside_component_traversal() -> Result<()> {
        let mask = GrayImage::from_pixel(128, 128, Luma([255]));
        let calls = std::cell::Cell::new(0usize);
        let result = components(&mask, false, &|| {
            let n = calls.get() + 1;
            calls.set(n);
            n >= 10
        });
        let error = match result {
            Err(error) => error,
            Ok(_) => anyhow::bail!("cancelled component traversal returned data"),
        };
        assert!(error.is::<moxzk_vision_spike::Cancelled>());
        assert_eq!(calls.get(), 10);
        assert_eq!(components(&mask, false, &|| false)?.1[1].area, 128 * 128);
        Ok(())
    }
    #[test]
    fn empty_skip_and_invalid_boundary() -> Result<()> {
        let cancelled = &|| false;
        let block = TextBlock {
            xyxy: [1, 1, 5, 5],
            bubble_xyxy: None,
            text_class: "text_free".into(),
            font_color: None,
            text: String::new(),
            translation: String::new(),
        };
        let image = RgbImage::new(10, 10);
        assert!(block_mask(&image, &block, MaskOptions::default(), cancelled)?.is_none());
        assert!(
            block_mask(
                &image,
                &block,
                MaskOptions {
                    padding: 0,
                    ..Default::default()
                },
                cancelled
            )
            .is_err()
        );
        let mut invalid = block;
        invalid.xyxy[0] = i32::MIN;
        assert!(block_mask(&image, &invalid, MaskOptions::default(), cancelled).is_err());
        Ok(())
    }
}
