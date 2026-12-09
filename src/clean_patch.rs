use crate::document::{PixelRect, Result};
use image::{ImageFormat, ImageReader};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    fs::File,
    io::{Cursor, Read, Write},
    sync::Arc,
};
use tempfile::NamedTempFile;
use uuid::Uuid;

pub const MAX_PATCHES_PER_PAGE: usize = 128;
pub const MAX_EDGE: u32 = 1024;
pub const MAX_PNG_BYTES: usize = 4 * 1024 * 1024;
pub const MAX_PAGE_BYTES: u64 = 64 * 1024 * 1024;
pub const MAX_PROJECT_BYTES: u64 = 512 * 1024 * 1024;

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct CleanPatch {
    pub id: Uuid,
    pub bounds: PixelRect,
    pub png_bytes: u32,
    sha256: [u8; 32],
    #[serde(skip)]
    staged: Option<Arc<NamedTempFile>>,
}

impl PartialEq for CleanPatch {
    fn eq(&self, other: &Self) -> bool {
        self.id == other.id
            && self.bounds == other.bounds
            && self.png_bytes == other.png_bytes
            && self.sha256 == other.sha256
    }
}

impl CleanPatch {
    pub fn stage(bounds: PixelRect, png: &[u8], mask: &[u8]) -> Result<Self> {
        Self::stage_with_id(Uuid::new_v4(), bounds, png, mask, None)
    }

    pub fn restage(&self, png: &[u8], mask: &[u8]) -> Result<Self> {
        Self::stage_with_id(self.id, self.bounds, png, mask, Some(self.sha256))
    }

    fn stage_with_id(
        id: Uuid,
        bounds: PixelRect,
        png: &[u8],
        mask: &[u8],
        expected_sha256: Option<[u8; 32]>,
    ) -> Result<Self> {
        if id.is_nil() {
            return Err("รหัสชั้นแก้ภาพไม่ถูกต้อง".into());
        }
        if png.len() > MAX_PNG_BYTES {
            return Err("ภาพผลลบข้อความเกินขนาดที่รองรับ".into());
        }
        let digest: [u8; 32] = Sha256::digest(png).into();
        if expected_sha256.is_some_and(|expected| expected != digest) {
            return Err("ข้อมูลชั้นแก้ภาพไม่ตรงกับที่บันทึกไว้".into());
        }
        let mut staged = NamedTempFile::new()?;
        staged.write_all(png)?;
        let patch = Self {
            id,
            bounds,
            png_bytes: png.len() as u32,
            sha256: digest,
            staged: Some(Arc::new(staged)),
        };
        patch.verify_png(png)?;
        let decoded = image::load_from_memory_with_format(png, ImageFormat::Png)?.into_rgba8();
        if decoded.pixels().len() != mask.len()
            || !decoded
                .pixels()
                .zip(mask)
                .all(|(pixel, alpha)| pixel[3] == *alpha)
        {
            return Err("ผลลบข้อความมีพื้นที่ไม่ตรงกับมาสก์".into());
        }
        Ok(patch)
    }

    pub fn valid(&self, width: u32, height: u32) -> bool {
        !self.id.is_nil()
            && self.bounds.within(width, height)
            && self.bounds.width <= MAX_EDGE
            && self.bounds.height <= MAX_EDGE
            && (1..=MAX_PNG_BYTES as u32).contains(&self.png_bytes)
    }

    pub fn asset_key(&self) -> String {
        format!("clean-{}", self.id)
    }

    pub fn is_staged(&self) -> bool {
        self.staged.is_some()
    }

    pub fn staged_png(&self) -> Result<Option<Vec<u8>>> {
        let Some(file) = &self.staged else {
            return Ok(None);
        };
        let mut bytes = Vec::new();
        File::open(file.path())?
            .take(u64::from(self.png_bytes) + 1)
            .read_to_end(&mut bytes)?;
        Ok(Some(bytes))
    }

    pub fn verify_png(&self, png: &[u8]) -> Result<()> {
        if png.len() != self.png_bytes as usize
            || png.is_empty()
            || png.len() > MAX_PNG_BYTES
            || self.sha256 != <[u8; 32]>::from(Sha256::digest(png))
        {
            return Err("ข้อมูลชั้นแก้ภาพไม่ตรงกับที่บันทึกไว้".into());
        }
        let size =
            ImageReader::with_format(Cursor::new(png), ImageFormat::Png).into_dimensions()?;
        if size != (self.bounds.width, self.bounds.height) || size.0.max(size.1) > MAX_EDGE {
            return Err("ขนาดชั้นแก้ภาพในโปรเจกต์ไม่ถูกต้อง".into());
        }
        Ok(())
    }
}
