//! Moxzk's float32 quad dimensions and Pillow RGB perspective sampling policy.
//! Sampling adapted from Pillow 12.3.0 Geometry.c; see licenses/Pillow.txt.
use anyhow::{Result, ensure};
use nalgebra::{Matrix3, SMatrix, SVector};

#[allow(
    dead_code,
    reason = "rejected nalgebra candidate retained for differential oracle"
)]
pub fn crop(
    rgb: &[u8],
    width: usize,
    height: usize,
    pts: [[f32; 2]; 4],
) -> Result<Option<(usize, usize, Vec<u8>)>> {
    crop_using(rgb, width, height, pts, |a, b| {
        let Some(solution) = a.lu().solve(&b) else {
            return Ok(None);
        };
        let m = Matrix3::new(
            solution[0],
            solution[1],
            solution[2],
            solution[3],
            solution[4],
            solution[5],
            solution[6],
            solution[7],
            1.,
        );
        Ok(m.try_inverse())
    })
}

pub fn crop_using(
    rgb: &[u8],
    width: usize,
    height: usize,
    pts: [[f32; 2]; 4],
    inverse_solver: impl FnOnce(SMatrix<f64, 8, 8>, SVector<f64, 8>) -> Result<Option<Matrix3<f64>>>,
) -> Result<Option<(usize, usize, Vec<u8>)>> {
    ensure!(
        width > 0 && height > 0 && rgb.len() == width * height * 3,
        "quad RGB shape mismatch"
    );
    ensure!(
        pts.iter()
            .flatten()
            .all(|v| v.is_finite() && v.abs() < 16384.),
        "invalid quad coordinates"
    );
    let mut area = 0f32;
    for i in 0..4 {
        if pts[i + 1..].contains(&pts[i]) {
            return Ok(None);
        }
        let next = pts[(i + 1) % 4];
        area += pts[i][0] * next[1] - pts[i][1] * next[0];
    }
    if (area * 0.5).abs() < 1e-3 {
        return Ok(None);
    }
    let (w, h) = dimensions(pts);
    ensure!(
        w > 0 && h > 0 && w <= 2048 && h <= 2048 && w * h * 3 <= 64 * 1024 * 1024,
        "quad crop exceeds bounded dimensions"
    );
    let dst = [
        [0., 0.],
        [w as f32, 0.],
        [w as f32, h as f32],
        [0., h as f32],
    ];
    let mut a = SMatrix::<f64, 8, 8>::zeros();
    let mut b = SVector::<f64, 8>::zeros();
    for i in 0..4 {
        let [x, y] = pts[i];
        let [u, v] = dst[i];
        for (row, target, offset) in [(2 * i, u, 0), (2 * i + 1, v, 3)] {
            a[(row, offset)] = f64::from(x);
            a[(row, offset + 1)] = f64::from(y);
            a[(row, offset + 2)] = 1.;
            // NumPy forms these products in float32 before assigning into A.
            a[(row, 6)] = f64::from(-x * target);
            a[(row, 7)] = f64::from(-y * target);
            b[row] = f64::from(target);
        }
    }
    let Some(mut inverse) = inverse_solver(a, b)? else {
        return Ok(None);
    };
    inverse /= inverse[(2, 2)];
    let pixels = warp(rgb, width, height, w, h, inverse)?;
    Ok(Some(orient(w, h, pixels)))
}

pub fn warp(
    rgb: &[u8],
    width: usize,
    height: usize,
    w: usize,
    h: usize,
    inverse: Matrix3<f64>,
) -> Result<Vec<u8>> {
    ensure!(
        width > 0
            && height > 0
            && rgb.len() == width * height * 3
            && w > 0
            && h > 0
            && w <= 2048
            && h <= 2048,
        "invalid perspective image shape"
    );
    ensure!(
        inverse.iter().all(|v| v.is_finite()),
        "nonfinite perspective coefficients"
    );
    let mut pixels = vec![0; w * h * 3];
    for y in 0..h {
        for x in 0..w {
            let u = x as f64 + 0.5;
            let v = y as f64 + 0.5;
            let divisor = inverse[(2, 0)] * u + inverse[(2, 1)] * v + 1.;
            let sx = (inverse[(0, 0)] * u + inverse[(0, 1)] * v + inverse[(0, 2)]) / divisor;
            let sy = (inverse[(1, 0)] * u + inverse[(1, 1)] * v + inverse[(1, 2)]) / divisor;
            if !(0.0..width as f64).contains(&sx) || !(0.0..height as f64).contains(&sy) {
                continue;
            }
            let fx = sx - 0.5;
            let fy = sy - 0.5;
            let ix = fx.floor() as i64 - 1;
            let iy = fy.floor() as i64 - 1;
            let dx = fx - fx.floor();
            let dy = fy - fy.floor();
            for c in 0..3 {
                let mut rows = [0.; 4];
                for r in 0..4 {
                    let yy = iy + r as i64;
                    if r > 0 && !(0..height as i64).contains(&yy) {
                        rows[r] = rows[r - 1];
                        continue;
                    }
                    let yy = yy.clamp(0, height as i64 - 1) as usize;
                    let values = std::array::from_fn(|k| {
                        let xx = (ix + k as i64).clamp(0, width as i64 - 1) as usize;
                        f64::from(rgb[(yy * width + xx) * 3 + c])
                    });
                    rows[r] = cubic(values, dx);
                }
                pixels[(y * w + x) * 3 + c] = cubic(rows, dy).clamp(0., 255.) as u8;
            }
        }
    }
    Ok(pixels)
}

pub fn orient(w: usize, h: usize, pixels: Vec<u8>) -> (usize, usize, Vec<u8>) {
    if h as f64 / w as f64 >= 1.5 {
        let mut rotated = vec![0; pixels.len()];
        for y in 0..h {
            for x in 0..w {
                let dest = ((w - 1 - x) * h + y) * 3;
                rotated[dest..dest + 3]
                    .copy_from_slice(&pixels[(y * w + x) * 3..(y * w + x + 1) * 3]);
            }
        }
        (h, w, rotated)
    } else {
        (w, h, pixels)
    }
}

fn cubic([a, b, c, d]: [f64; 4], t: f64) -> f64 {
    let p2 = -a + c;
    let p3 = 2. * (a - b) + c - d;
    let p4 = -a + b - c + d;
    b + t * (p2 + t * (p3 + t * p4))
}

pub fn dimensions(pts: [[f32; 2]; 4]) -> (usize, usize) {
    let distance = |a: [f32; 2], b: [f32; 2]| {
        let x = a[0] - b[0];
        let y = a[1] - b[1];
        (x * x + y * y).sqrt()
    };
    let w = distance(pts[0], pts[1])
        .max(distance(pts[2], pts[3]))
        .ceil() as usize;
    let h = distance(pts[0], pts[3])
        .max(distance(pts[1], pts[2]))
        .ceil() as usize;
    (w, h)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn collapsed_quad_is_empty() -> Result<()> {
        assert!(crop(&[0; 12], 2, 2, [[0., 0.]; 4])?.is_none());
        Ok(())
    }
    #[test]
    fn mismatched_rgb_is_rejected() {
        assert!(crop(&[], 2, 2, [[0., 0.]; 4]).is_err());
    }
}
