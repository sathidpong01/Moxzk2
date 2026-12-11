use crate::document::{PixelRect, Result};
use image::{ImageFormat, ImageReader, Pixel, Rgba, RgbaImage};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, HashMap, HashSet},
    io::Cursor,
    sync::Arc,
};
use tempfile::NamedTempFile;

pub const EDGE: u32 = 256;
const MAX_PNG_BYTES: u32 = 1024 * 1024;

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Tile {
    pub bounds: PixelRect,
    pub png_bytes: u32,
    sha256: [u8; 32],
    #[serde(skip)]
    staged: Option<Arc<NamedTempFile>>,
}

impl PartialEq for Tile {
    fn eq(&self, other: &Self) -> bool {
        self.bounds == other.bounds
            && self.png_bytes == other.png_bytes
            && self.sha256 == other.sha256
    }
}

impl Tile {
    pub fn origin(&self) -> (u32, u32) {
        (self.bounds.x, self.bounds.y)
    }

    pub fn asset_key(&self) -> String {
        format!("paint-{}-{}", self.bounds.x, self.bounds.y)
    }

    pub fn valid(&self, width: u32, height: u32) -> bool {
        let bounds = self.bounds;
        bounds.within(width, height)
            && bounds.x.is_multiple_of(EDGE)
            && bounds.y.is_multiple_of(EDGE)
            && bounds.width == (width - bounds.x).min(EDGE)
            && bounds.height == (height - bounds.y).min(EDGE)
            && (1..=MAX_PNG_BYTES).contains(&self.png_bytes)
    }

    pub fn is_staged(&self) -> bool {
        self.staged.is_some()
    }

    pub fn staged_png(&self) -> Result<Option<Vec<u8>>> {
        use std::io::Read;
        let Some(staged) = &self.staged else {
            return Ok(None);
        };
        let mut png = Vec::new();
        std::fs::File::open(staged.path())?
            .take(u64::from(self.png_bytes) + 1)
            .read_to_end(&mut png)?;
        Ok(Some(png))
    }

    pub fn verify_png(&self, png: &[u8]) -> Result<()> {
        if png.len() != self.png_bytes as usize
            || self.png_bytes > MAX_PNG_BYTES
            || self.sha256 != <[u8; 32]>::from(Sha256::digest(png))
            || ImageReader::with_format(Cursor::new(png), ImageFormat::Png).into_dimensions()?
                != (self.bounds.width, self.bounds.height)
        {
            return Err("ข้อมูลภาพ Paint ไม่ตรงกับที่บันทึกไว้".into());
        }
        Ok(())
    }

    pub fn decode(&self, png: &[u8]) -> Result<RgbaImage> {
        self.verify_png(png)?;
        Ok(image::load_from_memory_with_format(png, ImageFormat::Png)?.into_rgba8())
    }

    pub fn stage(bounds: PixelRect, pixels: &RgbaImage) -> Result<Self> {
        let mut png = Cursor::new(Vec::new());
        pixels.write_to(&mut png, ImageFormat::Png)?;
        Self::stage_png(bounds, &png.into_inner())
    }

    fn stage_png(bounds: PixelRect, bytes: &[u8]) -> Result<Self> {
        use std::io::Write;
        let mut staged = NamedTempFile::new()?;
        staged.write_all(bytes)?;
        let tile = Self {
            bounds,
            png_bytes: u32::try_from(bytes.len())?,
            sha256: Sha256::digest(bytes).into(),
            staged: Some(Arc::new(staged)),
        };
        tile.verify_png(bytes)?;
        Ok(tile)
    }
}

pub type Origin = (u32, u32);

#[derive(Clone, Copy)]
pub struct Settings {
    pub color: [u8; 3],
    pub size: u32,
    pub hardness: u32,
    pub opacity: u32,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            color: [255; 3],
            size: 24,
            hardness: 100,
            opacity: 100,
        }
    }
}

#[derive(Default)]
pub struct Change(BTreeMap<Origin, Option<Tile>>);

impl Change {
    pub fn is_empty(&self) -> bool {
        self.0.is_empty()
    }

    pub fn apply(self, tiles: &mut Vec<Tile>) -> Self {
        let mut current: BTreeMap<_, _> =
            tiles.drain(..).map(|tile| (tile.origin(), tile)).collect();
        let mut inverse = BTreeMap::new();
        for (origin, tile) in self.0 {
            let prior = match tile {
                Some(tile) => current.insert(origin, tile),
                None => current.remove(&origin),
            };
            inverse.insert(origin, prior);
        }
        *tiles = current.into_values().collect();
        tiles.sort_unstable_by_key(|tile| (tile.bounds.y, tile.bounds.x));
        Self(inverse)
    }
}

struct DraftTile {
    bounds: PixelRect,
    png: Option<Vec<u8>>,
    original: RgbaImage,
    pixels: RgbaImage,
    coverage: Vec<u8>,
}

pub struct Stroke {
    dimensions: (u32, u32),
    settings: Settings,
    erase: bool,
    last: Option<[f32; 2]>,
    original: HashMap<Origin, Tile>,
    draft: HashMap<Origin, DraftTile>,
}

impl Stroke {
    pub fn new(dimensions: (u32, u32), settings: Settings, erase: bool, tiles: &[Tile]) -> Self {
        Self {
            dimensions,
            settings,
            erase,
            last: None,
            original: tiles
                .iter()
                .map(|tile| (tile.origin(), tile.clone()))
                .collect(),
            draft: HashMap::new(),
        }
    }

    pub fn add(
        &mut self,
        point: [f32; 2],
        read: impl Fn(&Tile) -> Result<Vec<u8>>,
    ) -> Result<HashSet<Origin>> {
        let mut updated = HashSet::new();
        if Some(point) == self.last || !point.into_iter().all(f32::is_finite) {
            return Ok(updated);
        }
        let start = self.last.replace(point).unwrap_or(point);
        let dx = point[0] - start[0];
        let dy = point[1] - start[1];
        let length_sq = dx * dx + dy * dy;
        let radius = self.settings.size as f32 / 2.0;
        let sigma = radius * (1.0 - self.settings.hardness as f32 / 100.0) / 2.0;
        let reach = radius + (3.0 * sigma).max(1.0);
        let (width, height) = self.dimensions;
        let top = ((start[1].min(point[1]) - reach).floor() as u32).min(height);
        let bottom = ((start[1].max(point[1]) + reach).ceil() as u32).min(height);
        for y in top..bottom {
            let py = y as f32 + 0.5 - start[1];
            let (first, last) = if dy == 0.0 {
                (0.0, 1.0)
            } else {
                let t0 = ((py - reach) / dy).clamp(0.0, 1.0);
                let t1 = ((py + reach) / dy).clamp(0.0, 1.0);
                (t0.min(t1), t0.max(t1))
            };
            let a = start[0] + first * dx;
            let b = start[0] + last * dx;
            let left = ((a.min(b) - reach).floor() as u32).min(width);
            let right = ((a.max(b) + reach).ceil() as u32).min(width);
            for x in left..right {
                let px = x as f32 + 0.5 - start[0];
                let t = if length_sq > 0.0 {
                    ((px * dx + py * dy) / length_sq).clamp(0.0, 1.0)
                } else {
                    0.0
                };
                let distance = (px - t * dx).hypot(py - t * dy);
                let alpha =
                    (coverage(radius - distance, sigma) * self.settings.opacity as f32 * 2.55)
                        .round() as u8;
                if alpha == 0 {
                    continue;
                }
                let origin = (x / EDGE * EDGE, y / EDGE * EDGE);
                let tile = match self.draft.entry(origin) {
                    std::collections::hash_map::Entry::Occupied(entry) => entry.into_mut(),
                    std::collections::hash_map::Entry::Vacant(entry) => {
                        let stored = self.original.get(&origin);
                        if self.erase && stored.is_none() {
                            continue;
                        }
                        let png = stored.map(&read).transpose()?;
                        let bounds = PixelRect {
                            x: origin.0,
                            y: origin.1,
                            width: (width - origin.0).min(EDGE),
                            height: (height - origin.1).min(EDGE),
                        };
                        let original = match (stored, &png) {
                            (Some(tile), Some(png)) => tile.decode(png)?,
                            _ => RgbaImage::new(bounds.width, bounds.height),
                        };
                        entry.insert(DraftTile {
                            bounds,
                            png,
                            pixels: original.clone(),
                            original,
                            coverage: vec![0; (bounds.width * bounds.height) as usize],
                        })
                    }
                };
                let local = (x - origin.0, y - origin.1);
                let mask = &mut tile.coverage[(local.1 * tile.bounds.width + local.0) as usize];
                if alpha > *mask {
                    *mask = alpha;
                    let mut pixel = *tile.original.get_pixel(local.0, local.1);
                    if self.erase {
                        pixel.0[3] =
                            ((u16::from(pixel.0[3]) * u16::from(255 - alpha) + 127) / 255) as u8;
                        if pixel.0[3] == 0 {
                            pixel = Rgba([0; 4]);
                        }
                    } else {
                        let [r, g, b] = self.settings.color;
                        pixel.blend(&Rgba([r, g, b, alpha]));
                    }
                    if *tile.pixels.get_pixel(local.0, local.1) != pixel {
                        tile.pixels.put_pixel(local.0, local.1, pixel);
                        updated.insert(origin);
                    }
                }
            }
        }
        Ok(updated)
    }

    pub fn preview(&self, origin: Origin) -> (PixelRect, &RgbaImage) {
        let tile = &self.draft[&origin];
        (tile.bounds, &tile.pixels)
    }

    pub fn complete(self) -> Result<(Change, Change)> {
        let mut before = BTreeMap::new();
        let mut after = BTreeMap::new();
        for (origin, tile) in self.draft {
            if tile.original == tile.pixels {
                continue;
            }
            let prior = match (self.original.get(&origin), tile.png) {
                (Some(prior), _) if prior.is_staged() => Some(prior.clone()),
                (_, Some(png)) => Some(Tile::stage_png(tile.bounds, &png)?),
                _ => None,
            };
            before.insert(origin, prior);
            let visible = tile.pixels.pixels().any(|pixel| pixel.0[3] > 0);
            let updated = visible
                .then(|| Tile::stage(tile.bounds, &tile.pixels))
                .transpose()?;
            after.insert(origin, updated);
        }
        Ok((Change(before), Change(after)))
    }
}

fn coverage(distance_inside: f32, sigma: f32) -> f32 {
    if sigma < 0.5 {
        return (distance_inside + 0.5).clamp(0.0, 1.0);
    }
    let normal = distance_inside / sigma;
    if normal.abs() >= 3.0 {
        return f32::from(normal > 0.0);
    }
    // shortcut: approximate curved-edge blur as a straight edge until Skia fixture parity is needed.
    let x = normal.abs() * std::f32::consts::FRAC_1_SQRT_2;
    let t = 1.0 / (1.0 + 0.327_591_1 * x);
    let erf = 1.0
        - (((((1.061_405_4 * t - 1.453_152_1) * t) + 1.421_413_8) * t - 0.284_496_72) * t
            + 0.254_829_6)
            * t
            * (-x * x).exp();
    0.5 + 0.5 * erf.copysign(normal)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn brush_retracing_preserves_opacity_and_soft_edges() -> Result<()> {
        let settings = Settings {
            size: 32,
            hardness: 50,
            opacity: 50,
            ..Settings::default()
        };
        let mut stroke = Stroke::new((100, 100), settings, false, &[]);
        let read = |_: &Tile| Err("no stored tiles".into());
        stroke.add([20.5, 50.5], read)?;
        stroke.add([80.5, 50.5], read)?;
        stroke.add([20.5, 50.5], read)?;
        let (_, pixels) = stroke.preview((0, 0));
        assert_eq!(pixels.get_pixel(50, 50).0[3], 128);
        assert!(pixels.get_pixel(50, 66).0[3] > pixels.get_pixel(50, 70).0[3]);
        assert!(pixels.get_pixel(50, 70).0[3] > 0);
        assert_eq!(pixels.get_pixel(50, 80).0[3], 0);
        Ok(())
    }
}
