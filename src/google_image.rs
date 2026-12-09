use super::{Artwork, document::Result, google};
use image::{
    ExtendedColorType, ImageEncoder, ImageFormat, ImageReader, RgbaImage,
    codecs::png::{CompressionType, FilterType, PngEncoder},
    imageops,
};
use std::{
    io::{self, Cursor, Write},
    sync::atomic::{AtomicBool, Ordering},
};

pub(super) fn prepare_translation_page(
    bytes: Vec<u8>,
    dimensions: (u32, u32),
    maximum_mib: u8,
    layout_bytes: usize,
    cancel: &AtomicBool,
) -> Result<Vec<u8>> {
    if cancel.load(Ordering::Relaxed) {
        return Err(google::CANCELLED.into());
    }
    let budget = google::image_budget(maximum_mib)?
        .checked_sub(256 * 1024 + layout_bytes)
        .ok_or(google::PAGE_IMAGE_TOO_LARGE)?;
    if bytes.starts_with(google::PNG_HEADER) && google::image_part_bytes(&bytes) + 128 <= budget {
        if ImageReader::with_format(Cursor::new(&bytes), ImageFormat::Png).into_dimensions()?
            != dimensions
        {
            return Err("ขนาดภาพต้นฉบับไม่ตรงกับหน้า".into());
        }
        return Ok(bytes);
    }
    let (source, _) = Artwork::decode(String::new(), &bytes)?;
    if source.pixels.dimensions() != dimensions {
        return Err("ขนาดภาพต้นฉบับไม่ตรงกับหน้า".into());
    }
    let mut scale = 1.0;
    while scale >= 0.25 {
        if cancel.load(Ordering::Relaxed) {
            return Err(google::CANCELLED.into());
        }
        let resized = (scale < 1.0).then(|| {
            imageops::resize(
                &source.pixels,
                (f64::from(dimensions.0) * scale).max(1.0) as u32,
                (f64::from(dimensions.1) * scale).max(1.0) as u32,
                imageops::FilterType::Triangle,
            )
        });
        match encode_png(
            resized.as_ref().unwrap_or(&source.pixels),
            budget.saturating_sub(256),
            cancel,
        ) {
            Ok(png) => return Ok(png),
            Err(error) if error.is::<PngBudgetExceeded>() => {}
            Err(error) => return Err(error),
        }
        scale *= 0.8;
    }
    Err(google::PAGE_IMAGE_TOO_LARGE.into())
}

#[derive(Debug)]
struct PngBudgetExceeded;

impl std::fmt::Display for PngBudgetExceeded {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(google::IMAGE_TOO_LARGE)
    }
}

impl std::error::Error for PngBudgetExceeded {}

struct PngBuffer<'a> {
    bytes: Vec<u8>,
    limit: usize,
    cancel: &'a AtomicBool,
    budget_exceeded: bool,
}

impl Write for PngBuffer<'_> {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        if self.cancel.load(Ordering::Relaxed) {
            return Err(io::Error::other(google::CANCELLED));
        }
        if bytes.len() > self.limit - self.bytes.len() {
            self.budget_exceeded = true;
            return Err(io::Error::other(PngBudgetExceeded));
        }
        self.bytes.extend_from_slice(bytes);
        Ok(bytes.len())
    }

    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

pub(super) fn encode_png(
    image: &RgbaImage,
    base64_limit: usize,
    cancel: &AtomicBool,
) -> Result<Vec<u8>> {
    let mut buffer = PngBuffer {
        bytes: Vec::new(),
        limit: base64_limit / 4 * 3,
        cancel,
        budget_exceeded: false,
    };
    let encoded =
        PngEncoder::new_with_quality(&mut buffer, CompressionType::Default, FilterType::Adaptive)
            .write_image(
                image.as_raw(),
                image.width(),
                image.height(),
                ExtendedColorType::Rgba8,
            );
    if buffer.budget_exceeded {
        return Err(PngBudgetExceeded.into());
    }
    encoded?;
    Ok(buffer.bytes)
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::Rgba;

    #[test]
    fn page_image_resizes_to_fit_budget_and_can_stop() -> Result<()> {
        let mut seed = 0x71a8_b2c3u32;
        let original = RgbaImage::from_fn(760, 660, |_, _| {
            seed ^= seed << 13;
            seed ^= seed >> 17;
            seed ^= seed << 5;
            Rgba(seed.to_le_bytes())
        });
        let cancel = AtomicBool::new(false);
        let bytes = encode_png(&original, 8 * 1024 * 1024, &cancel)?;
        let png = prepare_translation_page(bytes.clone(), original.dimensions(), 1, 512, &cancel)?;
        assert!(google::image_part_bytes(&png) < 1024 * 1024 - 256 * 1024 - 512);
        let (width, height) =
            ImageReader::with_format(Cursor::new(&png), ImageFormat::Png).into_dimensions()?;
        assert!(width < original.width() && height < original.height());
        assert!(width >= original.width() / 4 && height >= original.height() / 4);
        cancel.store(true, Ordering::Relaxed);
        assert_eq!(
            prepare_translation_page(bytes, original.dimensions(), 1, 512, &cancel)
                .unwrap_err()
                .to_string(),
            google::CANCELLED
        );
        Ok(())
    }
}
