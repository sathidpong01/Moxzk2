//! Source-order RT-DETR slicing, geometric block construction and foreground colour.
use crate::TextBlock;
use anyhow::{Result, ensure};
use image::{GrayImage, Luma, RgbImage};
use moxzk_vision_spike::{
    Cancelled, JobCancellation,
    images::{HDConfig, VisionSession},
};

type Box4 = [i32; 4];

fn check(job: &JobCancellation) -> Result<()> {
    if job.is_cancelled() {
        return Err(Cancelled.into());
    }
    Ok(())
}

/// Source tuple path recomputes ceil count; the calculated 0.7 tail reduction is unused.
pub fn slice_ranges(width: u32, height: u32) -> Result<Vec<[u32; 2]>> {
    ensure!(
        width > 0
            && height > 0
            && width <= 16384
            && height <= 16384
            && u64::from(width) * u64::from(height) <= 16 * 1024 * 1024,
        "invalid raster dimensions"
    );
    if f64::from(height) / f64::from(width) <= 3.5 {
        return Ok(vec![[0, height]]);
    }
    let slice_height = width * 3;
    let effective = (f64::from(slice_height) * (1.0 - 0.2)) as u32;
    let count = height.div_ceil(effective);
    ensure!(count <= 1024, "detector slice count exceeds budget");
    Ok((0..count)
        .map(|i| {
            [
                i * effective,
                if i == count - 1 {
                    height
                } else {
                    (i * effective + slice_height).min(height)
                },
            ]
        })
        .collect())
}

/// Detect slices in source order using one caller-owned session and cancellation job.
pub fn detect_page(
    session: &mut VisionSession,
    image: &RgbImage,
    job: &JobCancellation,
) -> Result<Vec<TextBlock>> {
    check(job)?;
    let ranges = slice_ranges(image.width(), image.height())?;
    let mut bubbles = vec![];
    let mut texts = vec![];
    for &[start, end] in &ranges {
        check(job)?;
        let slice =
            image::imageops::crop_imm(image, 0, start, image.width(), end - start).to_image();
        let result = session.process(&slice, None, HDConfig::default(), job)?;
        let offset = |mut b: Box4| {
            b[1] = b[1].saturating_add(start as i32);
            b[3] = b[3].saturating_add(start as i32);
            b
        };
        bubbles.extend(result.report.bubble_boxes.into_iter().map(offset));
        texts.extend(result.report.text_boxes.into_iter().map(offset));
        ensure!(
            bubbles.len() + texts.len() <= 16384,
            "detector box count exceeds budget"
        );
    }
    if ranges.len() > 1 {
        bubbles = merge_slice_boxes(bubbles, image.height());
        texts = merge_slice_boxes(texts, image.height());
    }
    check(job)?;
    let blocks = create_text_blocks(image, &texts, &bubbles)?;
    check(job)?;
    Ok(blocks)
}

fn area(b: Box4) -> f64 {
    (f64::from(b[2]) - f64::from(b[0])) * (f64::from(b[3]) - f64::from(b[1]))
}
fn intersection(a: Box4, b: Box4) -> f64 {
    (i64::from(a[2].min(b[2])) - i64::from(a[0].max(b[0]))).max(0) as f64
        * (i64::from(a[3].min(b[3])) - i64::from(a[1].max(b[1]))).max(0) as f64
}
fn iou(a: Box4, b: Box4) -> f64 {
    let i = intersection(a, b);
    let u = area(a) + area(b) - i;
    if u == 0.0 { 0.0 } else { i / u }
}
fn union(a: Box4, b: Box4) -> Box4 {
    [
        a[0].min(b[0]),
        a[1].min(b[1]),
        a[2].max(b[2]),
        a[3].max(b[3]),
    ]
}

/// Check whether two bounding boxes overlap with intersection over smaller >= 0.5.
pub fn box_overlaps(a: Box4, b: Box4) -> bool {
    let inter = intersection(a, b);
    let smaller = area(a).min(area(b));
    smaller > 0.0 && (inter / smaller) >= 0.5
}

/// Filter candidate boxes from detection so none overlap existing boxes or earlier candidates.
pub fn filter_missing_candidates(candidates: &[Box4], existing: &[Box4]) -> Vec<Box4> {
    let mut filtered = Vec::new();
    for &box_rect in candidates {
        if box_rect[0] >= box_rect[2] || box_rect[1] >= box_rect[3] {
            continue;
        }
        let overlaps_existing = existing.iter().any(|&other| box_overlaps(box_rect, other));
        let overlaps_accepted = filtered.iter().any(|&other| box_overlaps(box_rect, other));
        if !overlaps_existing && !overlaps_accepted {
            filtered.push(box_rect);
        }
    }
    filtered
}

/// Match current slice containment/duplicate/local-gap rules without reordering boxes.
pub fn merge_slice_boxes(mut boxes: Vec<Box4>, height: u32) -> Vec<Box4> {
    let mut i = 0;
    while i + 1 < boxes.len() {
        let mut j = i + 1;
        while j < boxes.len() {
            let (a, b) = (boxes[i], boxes[j]);
            let (a64, b64) = (a.map(i64::from), b.map(i64::from));
            let (aa, ba) = (area(a), area(b));
            let overlap = intersection(a, b);
            if overlap > 0.0 && overlap / aa.min(ba) >= 0.85 {
                if aa <= ba {
                    boxes[i] = b;
                }
                boxes.remove(j);
                continue;
            }
            if iou(a, b) >= 0.5 {
                if ba > aa {
                    boxes[i] = b;
                }
                boxes.remove(j);
                continue;
            }
            let (aw, bw, ah, bh) = (
                a64[2] - a64[0],
                b64[2] - b64[0],
                a64[3] - a64[1],
                b64[3] - b64[1],
            );
            let distance = (a64[1] - b64[3]).abs().min((a64[3] - b64[1]).abs());
            let gap = (0.1 * f64::from(height)).min(0.1 * (ah.max(bh)) as f64);
            let horizontal = (a64[2].min(b64[2]) - a64[0].max(b64[0])).max(0);
            let ratio = if aw.min(bw) > 0 {
                (horizontal) as f64 / (aw.min(bw)) as f64
            } else {
                0.0
            };
            let size = if aa.max(ba) > 0.0 {
                aa.min(ba) / aa.max(ba)
            } else {
                0.0
            };
            let merged = union(a, b);
            if (distance as f64) < gap
                && ratio > 0.2
                && size > 0.3
                && ((a64[0] - b64[0]).abs() as f64) < 0.5 * (aw.max(bw)) as f64
                && ((a64[2] - b64[2]).abs() as f64) < 0.5 * (aw.max(bw)) as f64
                && area(merged) <= 3.0 * aa.max(ba)
            {
                boxes[i] = merged;
                boxes.remove(j);
            } else {
                j += 1;
            }
        }
        i += 1;
    }
    boxes
}

fn fixed(boxes: &[Box4], width: u32, height: u32) -> Vec<Box4> {
    boxes
        .iter()
        .map(|b| {
            [
                b[0].clamp(0, width as i32),
                b[1].clamp(0, height as i32),
                b[2].clamp(0, width as i32),
                b[3].clamp(0, height as i32),
            ]
        })
        .filter(|b| b[2] - b[0] > 5 && b[3] - b[1] > 5)
        .collect()
}
fn mostly_contains(a: Box4, b: Box4) -> bool {
    area(a) >= area(b) && area(b) != 0.0 && intersection(a, b) / area(b) >= 0.3
}

/// Match source clamp/minimum sizes, ordered merge/prune, first bubble match and color.
/// shortcut: heuristic line annotation remains absent, add only with its own exact corpus.
pub fn create_text_blocks(
    image: &RgbImage,
    texts: &[Box4],
    bubbles: &[Box4],
) -> Result<Vec<TextBlock>> {
    slice_ranges(image.width(), image.height())?;
    ensure!(
        texts.len() + bubbles.len() <= 16384,
        "detector box count exceeds budget"
    );
    let texts = fixed(texts, image.width(), image.height());
    let bubbles = fixed(bubbles, image.width(), image.height());
    let mut accepted: Vec<Box4> = vec![];
    for (i, &b) in texts.iter().enumerate() {
        let mut merged = b;
        for (j, &other) in texts.iter().enumerate() {
            if i != j && (mostly_contains(merged, other) || mostly_contains(other, merged)) {
                merged = union(merged, other);
            }
        }
        if accepted
            .iter()
            .any(|&a| a == merged || iou(merged, a) >= 0.5)
        {
            continue;
        }
        accepted.retain(|&a| a != merged && iou(merged, a) < 0.5);
        accepted.push(merged);
    }
    Ok(accepted
        .into_iter()
        .map(|b| {
            let bubble = bubbles.iter().copied().find(|a| {
                (a[0] <= b[0] && a[1] <= b[1] && a[2] >= b[2] && a[3] >= b[3]) || iou(*a, b) >= 0.2
            });
            let crop = image::imageops::crop_imm(
                image,
                b[0] as u32,
                b[1] as u32,
                (b[2] - b[0]) as u32,
                (b[3] - b[1]) as u32,
            )
            .to_image();
            TextBlock {
                xyxy: b,
                bubble_xyxy: bubble,
                text_class: if bubble.is_some() {
                    "text_bubble"
                } else {
                    "text_free"
                }
                .to_owned(),
                font_color: foreground_color(&crop),
                text: String::new(),
                translation: String::new(),
            }
        })
        .collect())
}

fn percentile(values: &mut [f64], percent: f64) -> f64 {
    values.sort_by(f64::total_cmp);
    let rank = (values.len() - 1) as f64 * percent / 100.0;
    let low = rank.floor() as usize;
    let high = rank.ceil() as usize;
    values[low] + (values[high] - values[low]) * (rank - low as f64)
}
fn channel_percentile(pixels: &[[f64; 3]], percent: f64) -> [f64; 3] {
    std::array::from_fn(|c| {
        percentile(
            &mut pixels.iter().map(|p| p[c]).collect::<Vec<_>>(),
            percent,
        )
    })
}
fn luma(p: [f64; 3]) -> f64 {
    0.299 * p[0] + 0.587 * p[1] + 0.114 * p[2]
}
fn snap(rgb: [f64; 3]) -> [u8; 3] {
    let rgb = rgb.map(|v| v.round_ties_even() as u8);
    if rgb.iter().max().copied().unwrap_or(0) - rgb.iter().min().copied().unwrap_or(0) < 40 {
        if luma(rgb.map(f64::from)) < 128.0 {
            [0; 3]
        } else {
            [255; 3]
        }
    } else {
        rgb
    }
}

/// Full-crop border median, Euclidean/Otsu text split and current percentile tail policy.
pub fn foreground_color(image: &RgbImage) -> Option<[u8; 3]> {
    let (w, h) = image.dimensions();
    if w < 6 || h < 6 {
        return None;
    }
    let ring = 2.max(w.min(h) / 8);
    if h <= ring * 2 || w <= ring * 2 {
        return None;
    }
    let border: Vec<[f64; 3]> = image
        .enumerate_pixels()
        .filter(|(x, y, _)| {
            ((*y < ring || *y >= h - ring) && *x >= ring && *x < w - ring)
                || ((*x < ring || *x >= w - ring) && *y >= ring && *y < h - ring)
        })
        .map(|(_, _, p)| p.0.map(f64::from))
        .collect();
    if border.is_empty() {
        return None;
    }
    let bg = channel_percentile(&border, 50.0);
    let distance: Vec<f64> = image
        .pixels()
        .map(|p| {
            p.0.iter()
                .zip(bg)
                .map(|(&v, b)| (f64::from(v) - b).powi(2))
                .sum::<f64>()
                .sqrt()
        })
        .collect();
    let gray = GrayImage::from_fn(w, h, |x, y| {
        Luma([distance[(y * w + x) as usize].clamp(0.0, 255.0) as u8])
    });
    let threshold = f64::from(imageproc::contrast::otsu_level(&gray)).max(25.0);
    let text: Vec<[f64; 3]> = image
        .pixels()
        .zip(distance)
        .filter(|(_, d)| *d > threshold)
        .map(|(p, _)| p.0.map(f64::from))
        .collect();
    if text.len() < 5 {
        return None;
    }
    let bg_luma = luma(bg);
    let percent = if bg_luma >= 170.0 {
        20.0
    } else if bg_luma <= 85.0 {
        80.0
    } else {
        50.0
    };
    let mut result = snap(channel_percentile(&text, percent));
    if result != [0; 3]
        && result != [255; 3]
        && bg_luma <= 85.0
        && text.len() as f64 / f64::from(w * h) >= 0.45
    {
        let mut lum: Vec<f64> = text.iter().copied().map(luma).collect();
        let median = percentile(&mut lum, 50.0);
        let spread = percentile(&mut lum, 90.0) - percentile(&mut lum, 10.0);
        if median >= 140.0 && spread >= 30.0 {
            result = snap(channel_percentile(&text, 20.0));
        }
    }
    Some(result)
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::Rgb;

    #[test]
    fn slices_preserve_strict_threshold_offsets_and_source_tail() -> Result<()> {
        assert_eq!(slice_ranges(10, 35)?, vec![[0, 35]]);
        assert_eq!(slice_ranges(10, 36)?, vec![[0, 30], [24, 36]]);
        assert_eq!(
            slice_ranges(11, 99)?,
            vec![[0, 33], [26, 59], [52, 85], [78, 99]]
        );
        assert!(slice_ranges(0, 5).is_err());
        assert!(slice_ranges(1, 16384).is_err());
        Ok(())
    }

    #[test]
    fn slice_merge_keeps_larger_contained_boxes_and_distant_order() {
        assert_eq!(
            merge_slice_boxes(
                vec![[5, 5, 10, 10], [0, 0, 20, 20], [40, 80, 70, 100]],
                1000
            ),
            vec![[0, 0, 20, 20], [40, 80, 70, 100]]
        );
        assert_eq!(
            merge_slice_boxes(vec![[0, 0, 20, 20], [0, 21, 20, 41]], 1000),
            vec![[0, 0, 20, 41]]
        );
        assert_eq!(
            merge_slice_boxes(vec![[0, 0, 20, 20], [0, 25, 20, 45]], 1000),
            vec![[0, 0, 20, 20], [0, 25, 20, 45]]
        );
    }

    #[test]
    fn blocks_clamp_drop_small_merge_and_match_first_bubble() -> Result<()> {
        let image = RgbImage::from_pixel(100, 100, Rgb([255; 3]));
        let blocks = create_text_blocks(
            &image,
            &[
                [-2, -3, 20, 20],
                [3, 4, 15, 18],
                [90, 90, 200, 200],
                [30, 30, 35, 90],
            ],
            &[[0, 0, 25, 25], [0, 0, 40, 40]],
        )?;
        assert_eq!(
            blocks.iter().map(|b| b.xyxy).collect::<Vec<_>>(),
            vec![[0, 0, 20, 20], [90, 90, 100, 100]]
        );
        assert_eq!(blocks[0].bubble_xyxy, Some([0, 0, 25, 25]));
        assert_eq!(blocks[1].text_class, "text_free");
        assert_eq!(blocks[0].font_color, None);
        Ok(())
    }

    #[test]
    fn border_foreground_color_preserves_colored_text_and_neutral_snap() {
        let image = RgbImage::from_fn(30, 20, |x, y| {
            if (8..22).contains(&x) && (6..14).contains(&y) {
                Rgb([200, 30, 50])
            } else {
                Rgb([255; 3])
            }
        });
        assert_eq!(foreground_color(&image), Some([200, 30, 50]));
        assert_eq!(snap([150.0, 155.0, 151.0]), [255; 3]);
        assert_eq!(
            foreground_color(&RgbImage::from_pixel(5, 10, Rgb([0; 3]))),
            None
        );
    }
}
