//! Image context uses the same canvas baseline and coordinates as the requested blocks.
use anyhow::{Result, ensure};
use image::{RgbImage, RgbaImage};
use moxzk_translation_spike::image_context::ImageContext;
use serde_json::{Map, Value, json};
use std::collections::HashSet;

unsafe extern "C" {
    fn moxzk_qt_translation_labels(
        rgba: *mut u8,
        rgba_length: usize,
        width: u32,
        height: u32,
        json: *const u8,
        json_length: usize,
        error: *mut u8,
        error_capacity: usize,
    ) -> i32;
}

const MAX_CROPS: usize = 180;

/// Owned source pixels and geometry captured before starting the translation worker.
pub struct VisualInput {
    pub image: RgbImage,
    pub blocks: Vec<(String, String, [i64; 4])>,
}

fn clipped(bounds: [i64; 4], width: u32, height: u32, padding: i64) -> Option<[u32; 4]> {
    let [left, top, right, bottom] = bounds;
    let left = left.saturating_sub(padding).max(0);
    let top = top.saturating_sub(padding).max(0);
    let right = right.saturating_add(padding).min(i64::from(width));
    let bottom = bottom.saturating_add(padding).min(i64::from(height));
    (left < right && top < bottom).then_some([left as u32, top as u32, right as u32, bottom as u32])
}

fn crop_size(width: u32, height: u32) -> (u32, u32) {
    let scale = (300.0 / f64::from(width))
        .min(224.0 / f64::from(height))
        .min(3.0);
    (
        (f64::from(width) * scale).round_ties_even().max(1.0) as u32,
        (f64::from(height) * scale).round_ties_even().max(1.0) as u32,
    )
}

/// Prepare the complete selected request before any provider batching.
/// May run on an owned worker after the Qt GUI application has initialized.
pub fn prepare(
    image: &RgbImage,
    blocks: &[(String, String, [i64; 4])],
    detail: bool,
) -> Result<ImageContext> {
    let (width, height) = image.dimensions();
    ensure!(
        width > 0
            && height > 0
            && width <= 16384
            && height <= 16384
            && u64::from(width) * u64::from(height) <= 64_000_000,
        "translation page exceeds raster limits"
    );
    ensure!(
        blocks.len() <= 4096,
        "translation image has excessive block count"
    );
    let mut keys = HashSet::new();
    let mut boxes = Map::new();
    let mut crops = Vec::new();
    let mut text_bytes = 0usize;
    for (key, source, bounds) in blocks {
        ensure!(
            !key.is_empty()
                && key.len() <= 128
                && !key.chars().any(char::is_control)
                && keys.insert(key),
            "invalid or duplicate translation block identity"
        );
        text_bytes = text_bytes.saturating_add(source.len());
        ensure!(
            text_bytes <= 8 * 1024 * 1024,
            "translation source exceeds 8 MiB"
        );
        if let Some(bounds) = clipped(*bounds, width, height, 0) {
            boxes.insert(key.clone(), json!(bounds));
        }
        if detail
            && !source.trim().is_empty()
            && let Some(bounds) = clipped(*bounds, width, height, 4)
        {
            ensure!(
                crops.len() < MAX_CROPS,
                "translation detail sheet exceeds 180 crops; select fewer blocks"
            );
            crops.push((key, bounds));
        }
    }
    let layout = {
        format!(
            "Current image layout (context only; translate only the requested text JSON):\nImage width={width}, height={height}. Boxes use pixel [left, top, right, bottom] from the top-left of this image, keyed to the same text blocks. Use these locations to match OCR to visible balloons and panels. Block numbering identifies text; infer panel reading order from the image.\n{}",
            Value::Object(boxes)
        )
    };
    let detail_png = if crops.is_empty() {
        None
    } else {
        let columns = crops.len().min(3) as u32;
        let rows = (crops.len() as u32).div_ceil(columns);
        let mut sheet = RgbaImage::from_pixel(columns * 320, rows * 264, image::Rgba([255; 4]));
        let mut labels = Vec::with_capacity(crops.len());
        for (index, (key, [left, top, right, bottom])) in crops.into_iter().enumerate() {
            let crop =
                image::imageops::crop_imm(image, left, top, right - left, bottom - top).to_image();
            let size = crop_size(crop.width(), crop.height());
            let crop = moxzk_vision_spike::images::resize_lanczos(&crop, size.0, size.1)?;
            let x = (index as u32 % columns) * 320 + 8;
            let y = (index as u32 / columns) * 264;
            for (cx, cy, pixel) in crop.enumerate_pixels() {
                sheet.put_pixel(
                    x + cx,
                    y + 30 + cy,
                    image::Rgba([pixel[0], pixel[1], pixel[2], 255]),
                );
            }
            labels.push(json!({"text":key, "x":x, "y":y+4}));
        }
        // Qt's Tahoma labels preserve identity and placement; Pillow's bundled font has different glyphs.
        let labels = serde_json::to_vec(&labels)?;
        let mut error = vec![0; 4096];
        // SAFETY: exact live raster buffer and bounded JSON/error buffers; no pointers are retained.
        let status = unsafe {
            moxzk_qt_translation_labels(
                sheet.as_mut_ptr(),
                sheet.as_raw().len(),
                sheet.width(),
                sheet.height(),
                labels.as_ptr(),
                labels.len(),
                error.as_mut_ptr(),
                error.len(),
            )
        };
        ensure!(
            status == 0,
            "translation label error {status}: {}",
            String::from_utf8_lossy(&error)
        );
        Some(moxzk_qt_text_spike::export::encode(&sheet, "png")?)
    };
    let rgba = RgbaImage::from_fn(width, height, |x, y| {
        let pixel = image.get_pixel(x, y);
        image::Rgba([pixel[0], pixel[1], pixel[2], 255])
    });
    let jpeg = moxzk_qt_text_spike::export::encode(&rgba, "jpeg")?;
    ensure!(
        jpeg.len() + detail_png.as_ref().map_or(0, Vec::len) <= 12 * 1024 * 1024,
        "translation image payload exceeds 12 MiB; select fewer blocks or a smaller page"
    );
    Ok(ImageContext::new(jpeg, detail_png, layout)?)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn clips_padding_without_overflow() {
        assert_eq!(
            clipped([i64::MIN, -2, 12, i64::MAX], 10, 20, 4),
            Some([0, 0, 10, 20])
        );
    }

    #[test]
    fn discards_boxes_outside_page() {
        assert_eq!(clipped([20, 0, 30, 10], 10, 20, 4), None);
    }

    #[test]
    fn rounds_half_sizes_like_python() {
        assert_eq!(crop_size(26, 896), (6, 224));
        assert_eq!(crop_size(30, 896), (8, 224));
    }
}
