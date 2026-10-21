//! Retained regular-page fast cleanup, inference routing and owned output patches.
use crate::{TextBlock, masks::fast_bubble_cleanup};
use anyhow::{Result, ensure};
use image::{GrayImage, RgbImage};
use moxzk_vision_spike::{
    JobCancellation,
    images::{HDConfig, HDStrategy},
};
use serde::Serialize;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
pub enum CleanRoute {
    Empty,
    FastFill,
    NoContours,
    ForcedFull,
    Full,
    Patches,
}

#[derive(Debug, Serialize)]
pub struct CleanStats {
    pub route: CleanRoute,
    pub cleaned_blocks: usize,
    pub full_pixels: u64,
    pub estimated_patch_cost: u64,
    /// Exclusive page coordinates, in execution order.
    pub inference_bounds: Vec<[u32; 4]>,
}

pub struct CleanPatch {
    /// Source regular patches use x, y, width, height.
    pub bounds: [u32; 4],
    pub image: RgbImage,
}

pub struct CleanPage {
    pub image: RgbImage,
    pub patches: Vec<CleanPatch>,
    pub stats: CleanStats,
}

fn overlaps(a: [u32; 4], b: [u32; 4]) -> bool {
    !(a[2] < b[0] || a[0] > b[2] || a[3] < b[1] || a[1] > b[3])
}
fn union(a: [u32; 4], b: [u32; 4]) -> [u32; 4] {
    [
        a[0].min(b[0]),
        a[1].min(b[1]),
        a[2].max(b[2]),
        a[3].max(b[3]),
    ]
}
fn merged_boxes(mask: &GrayImage, pad: u32, job: &JobCancellation) -> Result<Vec<[u32; 4]>> {
    job.check()?;
    // imkit.find_contours uses >0 here; HD Crop's shared binary adapter uses >127.
    let mut binary = GrayImage::new(mask.width(), mask.height());
    for (source, target) in mask
        .as_raw()
        .chunks(mask.width() as usize)
        .zip(binary.as_mut().chunks_mut(mask.width() as usize))
    {
        job.check()?;
        for (source, target) in source.iter().zip(target) {
            *target = if *source > 0 { 255 } else { 0 };
        }
    }
    let boxes = moxzk_mask_reuse_spike::boxes(&binary, false)?;
    job.check()?;
    ensure!(boxes.len() <= 4096, "too many clean contours");
    let mut merged: Vec<[u32; 4]> = Vec::new();
    for b in boxes {
        job.check()?;
        let b = [
            (b[0] as u32).saturating_sub(pad),
            (b[1] as u32).saturating_sub(pad),
            (b[2] as u32 + pad).min(mask.width()),
            (b[3] as u32 + pad).min(mask.height()),
        ];
        if let Some(existing) = merged.iter_mut().find(|old| overlaps(**old, b)) {
            *existing = union(*existing, b);
        } else {
            merged.push(b);
        }
    }
    loop {
        let mut changed = false;
        for i in 0..merged.len() {
            job.check()?;
            for j in (i + 1..merged.len()).rev() {
                if overlaps(merged[i], merged[j]) {
                    merged[i] = union(merged[i], merged[j]);
                    merged.remove(j);
                    changed = true;
                }
            }
        }
        if !changed {
            break;
        }
    }
    Ok(merged)
}

fn crop_rgb(image: &RgbImage, b: [u32; 4], job: &JobCancellation) -> Result<RgbImage> {
    job.check()?;
    let mut out = RgbImage::new(b[2] - b[0], b[3] - b[1]);
    for y in 0..out.height() {
        job.check()?;
        let start = ((y + b[1]) * image.width() + b[0]) as usize * 3;
        let width = out.width() as usize * 3;
        out.as_mut()[y as usize * width..(y as usize + 1) * width]
            .copy_from_slice(&image.as_raw()[start..start + width]);
    }
    Ok(out)
}
fn crop_mask(image: &GrayImage, b: [u32; 4], job: &JobCancellation) -> Result<GrayImage> {
    job.check()?;
    let mut out = GrayImage::new(b[2] - b[0], b[3] - b[1]);
    for y in 0..out.height() {
        job.check()?;
        let start = ((y + b[1]) * image.width() + b[0]) as usize;
        let width = out.width() as usize;
        out.as_mut()[y as usize * width..(y as usize + 1) * width]
            .copy_from_slice(&image.as_raw()[start..start + width]);
    }
    Ok(out)
}
fn has_mask(mask: &GrayImage, job: &JobCancellation) -> Result<bool> {
    for row in mask.as_raw().chunks(mask.width() as usize) {
        job.check()?;
        if row.iter().any(|&p| p != 0) {
            return Ok(true);
        }
    }
    Ok(false)
}

/// Run retained policy, requesting native inference only when fast cleanup leaves a residual.
pub fn clean_page(
    image: &RgbImage,
    mask: &GrayImage,
    blocks: &[TextBlock],
    inpaint: &mut dyn FnMut(&RgbImage, &GrayImage, HDConfig, &JobCancellation) -> Result<RgbImage>,
    config: HDConfig,
    job: &JobCancellation,
) -> Result<CleanPage> {
    clean_page_with(image, mask, blocks, config, false, job, inpaint)
}

fn clean_page_with(
    image: &RgbImage,
    mask: &GrayImage,
    blocks: &[TextBlock],
    config: HDConfig,
    force_full_image: bool,
    job: &JobCancellation,
    inpaint: &mut dyn FnMut(&RgbImage, &GrayImage, HDConfig, &JobCancellation) -> Result<RgbImage>,
) -> Result<CleanPage> {
    job.check()?;
    config.validate()?;
    ensure!(
        image.width() > 0
            && image.height() > 0
            && image.width() <= 16384
            && image.height() <= 16384
            && u64::from(image.width()) * u64::from(image.height()) <= 16 * 1024 * 1024,
        "clean image exceeds 16 megapixel budget"
    );
    ensure!(
        image.dimensions() == mask.dimensions(),
        "clean mask dimensions differ"
    );
    ensure!(blocks.len() <= 4096, "too many clean blocks");
    let bounds = [0, 0, image.width(), image.height()];
    let mut stats = CleanStats {
        route: CleanRoute::Empty,
        cleaned_blocks: 0,
        full_pixels: 0,
        estimated_patch_cost: 0,
        inference_bounds: Vec::new(),
    };
    let (mut cleaned, residual) = if has_mask(mask, job)? {
        let fast = fast_bubble_cleanup(image, mask, blocks, &|| job.is_cancelled())?;
        stats.cleaned_blocks = fast.cleaned_blocks;
        stats.route = CleanRoute::FastFill;
        (fast.image, fast.residual_mask)
    } else {
        (crop_rgb(image, bounds, job)?, crop_mask(mask, bounds, job)?)
    };
    if has_mask(&residual, job)? {
        let patches = merged_boxes(&residual, 32, job)?;
        if patches.is_empty() {
            stats.route = CleanRoute::NoContours;
        } else {
            let limit = match config.hd_strategy {
                HDStrategy::Resize => config.hd_strategy_resize_limit,
                HDStrategy::Original => image.width().max(image.height()),
                HDStrategy::Crop => 1024,
            };
            let scale = (f64::from(limit) / f64::from(image.width().max(image.height()))).min(1.0);
            stats.full_pixels = (f64::from(image.width()) * scale)
                .round_ties_even()
                .max(1.0) as u64
                * (f64::from(image.height()) * scale)
                    .round_ties_even()
                    .max(1.0) as u64;
            stats.estimated_patch_cost = patches
                .iter()
                .map(|b| {
                    u64::from((b[2] - b[0]).div_ceil(8).max(16) * 8)
                        * u64::from((b[3] - b[1]).div_ceil(8).max(16) * 8)
                })
                .sum::<u64>()
                + (patches.len() as u64 - 1) * 50000;
            if force_full_image || stats.estimated_patch_cost >= stats.full_pixels {
                stats.route = if force_full_image {
                    CleanRoute::ForcedFull
                } else {
                    CleanRoute::Full
                };
                job.check()?;
                let output = inpaint(&cleaned, &residual, config, job)?;
                job.check()?;
                ensure!(
                    output.dimensions() == image.dimensions(),
                    "cleaner changed page dimensions"
                );
                cleaned = output;
                stats.inference_bounds.push(bounds);
            } else {
                stats.route = CleanRoute::Patches;
                let mut output = crop_rgb(&cleaned, bounds, job)?;
                for b in patches {
                    job.check()?;
                    // Every inference reads the same fast-cleaned page, including overlapping crops.
                    let rgb = crop_rgb(&cleaned, b, job)?;
                    let mask = crop_mask(&residual, b, job)?;
                    let patch = inpaint(&rgb, &mask, config, job)?;
                    job.check()?;
                    ensure!(
                        patch.dimensions() == rgb.dimensions(),
                        "cleaner changed patch dimensions"
                    );
                    for y in 0..patch.height() {
                        job.check()?;
                        let start = ((y + b[1]) * output.width() + b[0]) as usize * 3;
                        let width = patch.width() as usize * 3;
                        output.as_mut()[start..start + width].copy_from_slice(
                            &patch.as_raw()[y as usize * width..(y as usize + 1) * width],
                        );
                    }
                    stats.inference_bounds.push(b);
                }
                cleaned = output;
            }
        }
    }
    let mut patches = Vec::new();
    for b in merged_boxes(mask, 8, job)? {
        patches.push(CleanPatch {
            bounds: [b[0], b[1], b[2] - b[0], b[3] - b[1]],
            image: crop_rgb(&cleaned, b, job)?,
        });
    }
    job.check()?;
    Ok(CleanPage {
        image: cleaned,
        patches,
        stats,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use anyhow::Context;
    use image::Luma;
    #[test]
    fn clean_contours_preserve_every_nonzero_mask_level() -> Result<()> {
        let job = JobCancellation::new()?;
        for value in [1, 127, 128, 255] {
            let mut mask = GrayImage::new(128, 128);
            mask.put_pixel(64, 64, Luma([value]));
            assert_eq!(merged_boxes(&mask, 8, &job)?, vec![[56, 56, 73, 73]]);
            assert_eq!(mask.get_pixel(64, 64)[0], value);
        }
        Ok(())
    }
    #[test]
    fn route_ties_choose_full_and_export_original_mask_patches() -> Result<()> {
        let job = JobCancellation::new()?;
        let image = RgbImage::new(128, 128);
        let mut mask = GrayImage::new(128, 128);
        mask.put_pixel(64, 64, Luma([255]));
        let mut calls = 0;
        let mut infer = |rgb: &RgbImage, _: &GrayImage, _: HDConfig, _: &JobCancellation| {
            calls += 1;
            Ok(rgb.clone())
        };
        let result = clean_page_with(
            &image,
            &mask,
            &[],
            HDConfig::default(),
            false,
            &job,
            &mut infer,
        )?;
        assert_eq!(result.stats.route, CleanRoute::Full);
        assert_eq!(result.stats.full_pixels, result.stats.estimated_patch_cost);
        assert_eq!(result.patches[0].bounds, [56, 56, 17, 17]);
        assert_eq!(calls, 1);
        Ok(())
    }
    #[test]
    fn forced_full_overrides_patch_cost_and_empty_never_infers() -> Result<()> {
        let job = JobCancellation::new()?;
        let image = RgbImage::new(400, 300);
        let mut mask = GrayImage::new(400, 300);
        let config = HDConfig::default();
        let mut calls = 0;
        let mut infer = |rgb: &RgbImage, _: &GrayImage, _: HDConfig, _: &JobCancellation| {
            calls += 1;
            Ok(rgb.clone())
        };
        let empty = clean_page_with(&image, &mask, &[], config, true, &job, &mut infer)?;
        assert_eq!(empty.stats.route, CleanRoute::Empty);
        assert!(empty.patches.is_empty());
        mask.put_pixel(64, 64, Luma([255]));
        let result = clean_page_with(&image, &mask, &[], config, true, &job, &mut infer)?;
        assert_eq!(result.stats.route, CleanRoute::ForcedFull);
        assert_eq!(result.stats.inference_bounds, vec![[0, 0, 400, 300]]);
        assert_eq!(calls, 1);
        Ok(())
    }
    #[test]
    fn pad32_touching_boxes_merge_and_pad8_exports_stay_separate() -> Result<()> {
        let job = JobCancellation::new()?;
        let mut mask = GrayImage::new(400, 300);
        mask.put_pixel(50, 60, Luma([255]));
        mask.put_pixel(115, 60, Luma([255]));
        assert_eq!(merged_boxes(&mask, 32, &job)?, vec![[18, 28, 148, 93]]);
        assert_eq!(
            merged_boxes(&mask, 8, &job)?,
            vec![[42, 52, 59, 69], [107, 52, 124, 69]]
        );
        Ok(())
    }
    #[test]
    fn cancellation_and_incorrect_engine_dimensions_never_return_partial_page() -> Result<()> {
        let job = JobCancellation::new()?;
        let image = RgbImage::new(400, 400);
        let mut mask = GrayImage::new(400, 400);
        mask.put_pixel(64, 64, Luma([255]));
        let config = HDConfig::default();
        assert!(
            clean_page_with(
                &image,
                &mask,
                &[],
                config,
                false,
                &job,
                &mut |_, _, _, _| Ok(RgbImage::new(1, 1))
            )
            .is_err()
        );
        let error = clean_page_with(
            &image,
            &mask,
            &[],
            config,
            false,
            &job,
            &mut |rgb, _, _, job| {
                job.cancel()?;
                Ok(rgb.clone())
            },
        )
        .err()
        .context("cancel returned a page")?;
        assert!(error.is::<moxzk_vision_spike::Cancelled>());
        Ok(())
    }
}
