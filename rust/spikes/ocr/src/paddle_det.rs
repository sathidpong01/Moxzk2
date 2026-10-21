//! Retained DB model input preparation; shared by native OCR and the isolated oracle probe.
use crate::resample::{self, Filter};
use anyhow::{Context, Result, ensure};

const MAX_BYTES: usize = 64 * 1024 * 1024;

fn input_shape(width: usize, height: usize) -> Result<(usize, usize, usize)> {
    ensure!(width > 0 && height > 0, "DB dimensions must be positive");
    let ratio = (960.0 / width.min(height) as f64).max(1.);
    let stride = |side: usize| -> Result<usize> {
        ((side as f64 * ratio / 32.).round_ties_even() as usize)
            .checked_mul(32)
            .map(|side| side.max(32))
            .context("DB resize dimension overflow")
    };
    let (h, w) = (stride(height)?, stride(width)?);
    let elements = h
        .checked_mul(w)
        .and_then(|pixels| pixels.checked_mul(3))
        .context("DB input shape overflow")?;
    ensure!(
        elements
            .checked_mul(size_of::<f32>())
            .is_some_and(|bytes| bytes <= MAX_BYTES),
        "DB input exceeds 64MiB"
    );
    Ok((h, w, elements))
}

pub fn preprocess(rgb: &[u8], width: usize, height: usize) -> Result<(usize, usize, Vec<f32>)> {
    ensure!(
        width > 0
            && height > 0
            && width
                .checked_mul(height)
                .and_then(|pixels| pixels.checked_mul(3))
                == Some(rgb.len()),
        "DB RGB shape mismatch"
    );
    let (h, w, elements) = input_shape(width, height)?;
    let pixels = if w == width && h == height {
        rgb.to_vec()
    } else {
        resample::resize(
            rgb,
            (width as u32, height as u32),
            (w as u32, h as u32),
            3,
            Filter::Lanczos,
        )?
    };
    let mut input = vec![0.; elements];
    for y in 0..h {
        for x in 0..w {
            for c in 0..3 {
                input[(c * h + y) * w + x] =
                    (f32::from(pixels[(y * w + x) * 3 + 2 - c]) / 255. - 0.5) / 0.5;
            }
        }
    }
    Ok((h, w, input))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn min960_stride32_accepts_wide_bounded_images() -> Result<()> {
        assert_eq!(input_shape(800, 160)?, (960, 4800, 13_824_000));
        assert_eq!(input_shape(160, 800)?, (4800, 960, 13_824_000));
        assert_eq!(input_shape(976, 1008)?, (1024, 960, 2_949_120));
        Ok(())
    }

    #[test]
    fn invalid_overflow_and_extreme_aspect_fail_before_allocation() {
        assert!(input_shape(0, 1).is_err());
        assert!(input_shape(usize::MAX, usize::MAX).is_err());
        assert!(input_shape(800, 1).is_err());
        assert!(input_shape(6000, 960).is_err());
        assert!(preprocess(&[], usize::MAX, 2).is_err());
    }

    #[test]
    fn unchanged_size_keeps_exact_bgr_chw_normalization() -> Result<()> {
        let rgb = [0, 128, 255].repeat(960 * 960);
        let (h, w, input) = preprocess(&rgb, 960, 960)?;
        assert_eq!((h, w), (960, 960));
        assert!(
            input[..h * w]
                .iter()
                .all(|value| value.to_bits() == 1f32.to_bits())
        );
        assert!(
            input[h * w..2 * h * w]
                .iter()
                .all(|value| value.to_bits() == ((128f32 / 255. - 0.5) / 0.5).to_bits())
        );
        assert!(
            input[2 * h * w..]
                .iter()
                .all(|value| value.to_bits() == (-1f32).to_bits())
        );
        Ok(())
    }
}
