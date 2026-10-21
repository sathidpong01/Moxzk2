//! Pillow-compatible u8 separable convolution, with fixed-point intermediate rounding.
//! Numerical reference: Pillow 12.3.0 src/libImaging/Resample.c (see Pillow license notice).
use anyhow::{Result, ensure};

#[derive(Clone, Copy)]
pub(super) enum Filter {
    Bilinear,
    Bicubic,
    Lanczos,
}

impl Filter {
    fn support(self) -> f64 {
        match self {
            Self::Bilinear => 1.0,
            Self::Bicubic => 2.0,
            Self::Lanczos => 3.0,
        }
    }
    fn weight(self, distance: f64) -> f64 {
        let x = distance.abs();
        match self {
            Self::Bilinear => (1.0 - x).max(0.0),
            Self::Bicubic if x < 1.0 => (1.5 * x - 2.5) * x * x + 1.0,
            Self::Bicubic if x < 2.0 => (((x - 5.0) * x + 8.0) * x - 4.0) * -0.5,
            Self::Lanczos if x == 0.0 => 1.0,
            Self::Lanczos if x < 3.0 => {
                let angle = std::f64::consts::PI * x;
                (angle.sin() / angle) * ((angle / 3.0).sin() / (angle / 3.0))
            }
            _ => 0.0,
        }
    }
}

const PRECISION: u32 = 22;
struct Tap {
    start: usize,
    weights: Vec<i64>,
}

fn taps(source: u32, destination: u32, filter: Filter) -> Vec<Tap> {
    let scale = f64::from(source) / f64::from(destination);
    let filter_scale = scale.max(1.0);
    let inverse_scale = 1.0 / filter_scale;
    let radius = filter.support() * filter_scale;
    (0..destination)
        .map(|position| {
            let center = (f64::from(position) + 0.5) * scale;
            let start = ((center - radius + 0.5) as i64).max(0) as usize;
            let end = ((center + radius + 0.5) as i64).min(i64::from(source)) as usize;
            let weights: Vec<f64> = (start..end)
                .map(|index| filter.weight((index as f64 - center + 0.5) * inverse_scale))
                .collect();
            let total: f64 = weights.iter().sum();
            Tap {
                start,
                weights: weights
                    .into_iter()
                    .map(|weight| (weight / total * (1u32 << PRECISION) as f64).round() as i64)
                    .collect(),
            }
        })
        .collect()
}

pub(super) fn resize(
    data: &[u8],
    from: (u32, u32),
    to: (u32, u32),
    channels: usize,
    filter: Filter,
) -> Result<Vec<u8>> {
    ensure!(matches!(channels, 1 | 3), "unsupported resample channels");
    ensure!(
        from.0 > 0 && from.1 > 0 && to.0 > 0 && to.1 > 0,
        "invalid resize dimensions"
    );
    ensure!(
        data.len() == from.0 as usize * from.1 as usize * channels,
        "invalid resample input length"
    );
    if from == to {
        return Ok(data.to_vec());
    }
    // Horizontal rounding/clipping must precede vertical, including negative bicubic lobes.
    let intermediate = if from.0 == to.0 {
        data.to_vec()
    } else {
        let coefficients = taps(from.0, to.0, filter);
        let mut buffer = vec![0; to.0 as usize * from.1 as usize * channels];
        for row in 0..from.1 as usize {
            for (column, tap) in coefficients.iter().enumerate() {
                for channel in 0..channels {
                    let sum = tap.weights.iter().enumerate().fold(
                        1i64 << (PRECISION - 1),
                        |sum, (index, &weight)| {
                            sum + i64::from(
                                data[(row * from.0 as usize + tap.start + index) * channels
                                    + channel],
                            ) * weight
                        },
                    );
                    buffer[(row * to.0 as usize + column) * channels + channel] =
                        (sum >> PRECISION).clamp(0, 255) as u8;
                }
            }
        }
        buffer
    };
    if from.1 == to.1 {
        return Ok(intermediate);
    }
    let coefficients = taps(from.1, to.1, filter);
    let mut buffer = vec![0; to.0 as usize * to.1 as usize * channels];
    for (row, tap) in coefficients.iter().enumerate() {
        for column in 0..to.0 as usize {
            for channel in 0..channels {
                let sum = tap.weights.iter().enumerate().fold(
                    1i64 << (PRECISION - 1),
                    |sum, (index, &weight)| {
                        sum + i64::from(
                            intermediate[((tap.start + index) * to.0 as usize + column) * channels
                                + channel],
                        ) * weight
                    },
                );
                buffer[(row * to.0 as usize + column) * channels + channel] =
                    (sum >> PRECISION).clamp(0, 255) as u8;
            }
        }
    }
    Ok(buffer)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn asymmetric_high_contrast_bicubic_matches_pillow_golden() -> Result<()> {
        let input = [
            0, 255, 17, 255, 0, 193, 40, 180, 250, 230, 31, 0, 90, 170, 21, 255, 255, 0, 0, 0, 255,
            131, 24, 210, 2, 200, 199, 170, 80, 40, 250, 250, 250, 0, 12, 120,
        ];
        // Independently generated with Pillow 12.3.0, RGB 4x3 -> 3x5 bicubic.
        let expected = [
            70, 180, 61, 152, 83, 244, 178, 84, 52, 104, 192, 31, 138, 100, 197, 141, 48, 128, 145,
            206, 1, 129, 130, 128, 84, 3, 236, 79, 178, 94, 190, 157, 134, 68, 50, 197, 31, 158,
            159, 232, 172, 145, 65, 87, 159,
        ];
        assert_eq!(
            resize(&input, (4, 3), (3, 5), 3, Filter::Bicubic)?,
            expected
        );
        Ok(())
    }
    #[test]
    fn constant_and_one_pixel_images_survive_up_and_downsampling() -> Result<()> {
        assert_eq!(
            resize(&[17, 89, 203], (1, 1), (5, 7), 3, Filter::Bicubic)?,
            [17, 89, 203].repeat(35)
        );
        assert_eq!(
            resize(&[127; 35], (5, 7), (2, 3), 1, Filter::Bilinear)?,
            [127; 6]
        );
        assert!(resize(&[], (1, 1), (2, 3), 1, Filter::Bicubic).is_err());
        Ok(())
    }
}
