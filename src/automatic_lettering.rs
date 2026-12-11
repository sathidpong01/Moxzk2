use super::{
    Artwork, ProjectPage, SavedProject,
    document::{Lettering, RegionKind, SourceRegion},
    google::Translated,
    project,
};
use image::RgbaImage;
use std::{
    collections::HashMap,
    sync::atomic::{AtomicBool, Ordering},
};
use uuid::Uuid;

const BLACK: [u8; 4] = [0, 0, 0, 255];
const WHITE: [u8; 4] = [255; 4];
const CONTRAST_THRESHOLD: usize = 118;

pub(super) struct Appearance {
    fill_color: [u8; 4],
    outline_color: [u8; 4],
    outline: u32,
    bold: bool,
}

impl Appearance {
    pub(super) fn apply(&self, frame: &mut Lettering) {
        frame.fill_color = self.fill_color;
        frame.outline_color = self.outline_color;
        frame.outline = self.outline as f32;
        frame.bold = self.bold;
    }

    pub(super) fn to_draft(&self) -> crate::workflow_cache::AppearanceDraft {
        crate::workflow_cache::AppearanceDraft {
            fill_color: self.fill_color,
            outline_color: self.outline_color,
            outline: self.outline,
            bold: self.bold,
        }
    }

    pub(super) fn from_draft(draft: crate::workflow_cache::AppearanceDraft) -> Self {
        Self {
            fill_color: draft.fill_color,
            outline_color: draft.outline_color,
            outline: draft.outline,
            bold: draft.bold,
        }
    }
}

pub(super) fn prepare(
    page: &ProjectPage,
    saved: Option<&SavedProject>,
    original: Option<&Artwork>,
    regions: &[SourceRegion],
    outputs: &[Translated],
    cancel: &AtomicBool,
) -> HashMap<Uuid, Appearance> {
    if regions.is_empty() || cancel.load(Ordering::Relaxed) {
        return HashMap::new();
    }
    let composed;
    let pixels = match original {
        Some(original) if !page.has_artwork_edits() => &original.pixels,
        cached => {
            let loaded = match cached {
                Some(original) => project::compose_loaded_artwork(page, original, saved),
                None => project::load_composited_artwork(page, saved),
            };
            let Ok(artwork) = loaded else {
                return HashMap::new();
            };
            composed = artwork;
            &composed.pixels
        }
    };
    let kinds: HashMap<_, _> = outputs
        .iter()
        .filter_map(|output| output.kind.map(|kind| (output.id, kind)))
        .collect();
    regions
        .iter()
        .take_while(|_| !cancel.load(Ordering::Relaxed))
        .map(|region| {
            let kind = kinds.get(&region.id).copied().unwrap_or_else(|| {
                region
                    .detection
                    .map_or(RegionKind::Unknown, |info| info.kind)
            });
            (region.id, sample(pixels, region, kind))
        })
        .collect()
}

fn sample(image: &RgbaImage, region: &SourceRegion, kind: RegionKind) -> Appearance {
    let outside = matches!(
        kind,
        RegionKind::FreeText
            | RegionKind::SoundEffect
            | RegionKind::Aside
            | RegionKind::BackgroundText
    );
    let short_side = f64::from(region.width.min(region.height));
    let padding = (short_side / 8.0).clamp(2.0, 12.0);
    let left = f64::from(region.x) - padding;
    let top = f64::from(region.y) - padding;
    let right = f64::from(region.x + region.width) + padding;
    let bottom = f64::from(region.y + region.height) + padding;
    // Sample the balloon margin only when it can cover the padded rectangle.
    let use_margin = !outside
        && region
            .detection
            .and_then(|info| info.balloon)
            .is_some_and(|balloon| {
                f64::from(balloon.x) <= left
                    && f64::from(balloon.y) <= top
                    && f64::from(balloon.x + balloon.width) >= right
                    && f64::from(balloon.y + balloon.height) >= bottom
            });
    let mut brightness = [0usize; 256];
    let mut count = 0;
    for row in 0..32 {
        for col in 0..32 {
            let x = (left + (f64::from(col) + 0.5) * (right - left) / 32.0) as i64;
            let y = (top + (f64::from(row) + 0.5) * (bottom - top) / 32.0) as i64;
            if x < 0 || y < 0 || x >= i64::from(image.width()) || y >= i64::from(image.height()) {
                continue;
            }
            let x = x as u32;
            let y = y as u32;
            let inside = (region.x..region.x + region.width).contains(&x)
                && (region.y..region.y + region.height).contains(&y);
            if use_margin == inside {
                continue;
            }
            let [r, g, b, a] = image.get_pixel(x, y).0.map(u32::from);
            let luminance = (2126 * r + 7152 * g + 722 * b) / 10000;
            let opacity_adjusted = (luminance * a + 255 * (255 - a)) / 255;
            brightness[opacity_adjusted as usize] += 1;
            count += 1;
        }
    }
    let percentile = |index| {
        let mut cumulative = 0;
        brightness
            .iter()
            .position(|samples| {
                cumulative += samples;
                cumulative > index
            })
            .unwrap_or(255)
    };
    let mixed = count > 0
        && percentile(count / 5) < CONTRAST_THRESHOLD
        && percentile(count * 4 / 5) > CONTRAST_THRESHOLD;
    let light_ink = percentile(count / 2) < CONTRAST_THRESHOLD && (!outside || !mixed);
    Appearance {
        fill_color: if light_ink { WHITE } else { BLACK },
        outline_color: if light_ink { BLACK } else { WHITE },
        outline: if outside || mixed {
            (short_side * 0.045).clamp(1.0, 4.0).round() as u32
        } else {
            0
        },
        bold: kind == RegionKind::SoundEffect,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::document::{DetectionInfo, PixelRect};
    use image::Rgba;

    #[test]
    fn matches_avalonia_contrast_fixture_for_balloon_and_sound_effect() {
        let image = RgbaImage::from_fn(320, 100, |x, _| {
            Rgba(if (100..240).contains(&x) {
                WHITE
            } else {
                BLACK
            })
        });
        let make_region = |x, kind, balloon| SourceRegion {
            id: Uuid::new_v4(),
            x,
            y: 30,
            width: 60,
            height: 40,
            source: String::new(),
            lettering_id: None,
            detection: Some(DetectionInfo {
                kind,
                confidence: 0.9,
                balloon,
                text_shape: None,
            }),
        };
        let dark = make_region(
            20,
            RegionKind::Balloon,
            Some(PixelRect {
                x: 0,
                y: 0,
                width: 100,
                height: 100,
            }),
        );
        let light = make_region(120, RegionKind::Balloon, None);
        let effect = make_region(210, RegionKind::FreeText, None);
        let dark = sample(&image, &dark, RegionKind::Balloon);
        let light = sample(&image, &light, RegionKind::Balloon);
        let effect = sample(&image, &effect, RegionKind::SoundEffect);
        assert_eq!(
            (dark.fill_color, dark.outline, dark.bold),
            (WHITE, 0, false)
        );
        assert_eq!(
            (light.fill_color, light.outline, light.bold),
            (BLACK, 0, false)
        );
        assert_eq!(
            (
                effect.fill_color,
                effect.outline_color,
                effect.outline,
                effect.bold
            ),
            (BLACK, WHITE, 2, true)
        );
    }
}
