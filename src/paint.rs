use crate::document::{PixelRect, Result};
use image::{ImageFormat, ImageReader, RgbaImage};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{io::Cursor, sync::Arc};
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

    #[cfg(test)]
    pub fn stage(bounds: PixelRect, pixels: &RgbaImage) -> Result<Self> {
        use std::io::Write;
        let mut png = Cursor::new(Vec::new());
        pixels.write_to(&mut png, ImageFormat::Png)?;
        let bytes = png.into_inner();
        let mut staged = NamedTempFile::new()?;
        staged.write_all(&bytes)?;
        let tile = Self {
            bounds,
            png_bytes: u32::try_from(bytes.len())?,
            sha256: Sha256::digest(&bytes).into(),
            staged: Some(Arc::new(staged)),
        };
        tile.verify_png(&bytes)?;
        Ok(tile)
    }
}
