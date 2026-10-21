//! Moxzk fast DB score: mahotas polygon coverage and NumPy float32 mean.
//! Polygon filling adapted from mahotas/polygon.py; see licenses/mahotas.txt.
use anyhow::{Result, ensure};

pub fn score(prob: &[f32], width: usize, height: usize, box_points: [[f32; 2]; 4]) -> Result<f32> {
    ensure!(
        width > 0 && height > 0 && prob.len() == width * height,
        "probability shape mismatch"
    );
    ensure!(
        prob.iter()
            .all(|v| v.is_finite() && (0.0..=1.0).contains(v)),
        "invalid probability map"
    );
    ensure!(
        box_points
            .iter()
            .flatten()
            .all(|v| v.is_finite() && v.abs() < 16384.),
        "invalid score polygon"
    );
    let xmin = box_points
        .iter()
        .map(|p| p[0])
        .fold(f32::INFINITY, f32::min)
        .floor()
        .clamp(0., width as f32 - 1.) as usize;
    let xmax = box_points
        .iter()
        .map(|p| p[0])
        .fold(f32::NEG_INFINITY, f32::max)
        .ceil()
        .clamp(0., width as f32 - 1.) as usize;
    let ymin = box_points
        .iter()
        .map(|p| p[1])
        .fold(f32::INFINITY, f32::min)
        .floor()
        .clamp(0., height as f32 - 1.) as usize;
    let ymax = box_points
        .iter()
        .map(|p| p[1])
        .fold(f32::NEG_INFINITY, f32::max)
        .ceil()
        .clamp(0., height as f32 - 1.) as usize;
    let points = box_points.map(|p| [(p[0] - xmin as f32) as i32, (p[1] - ymin as f32) as i32]);
    let mut values = Vec::new();
    for y in ymin..=ymax {
        let py = (y - ymin) as i32;
        let mut nodes = Vec::with_capacity(4);
        for i in 0..4 {
            let p = points[i];
            let q = points[(i + 3) % 4];
            if (p[1] < py && q[1] >= py) || (q[1] < py && p[1] >= py) {
                nodes.push(
                    f64::from(p[0])
                        + f64::from(py - p[1]) / f64::from(q[1] - p[1]) * f64::from(q[0] - p[0]),
                );
            }
        }
        nodes.sort_by(f64::total_cmp);
        for pair in nodes.as_chunks::<2>().0 {
            let length = (xmax - xmin + 1) as i32;
            // NumPy slice endpoints wrap negative indices before clipping.
            let slice = |n: f64| {
                let n = n as i32;
                if n < 0 {
                    (length + n).max(0)
                } else {
                    n.min(length)
                }
            };
            let start = slice(pair[0]);
            let end = slice(pair[1] + 1.);
            for x in start..end {
                values.push(prob[y * width + xmin + x as usize]);
            }
        }
    }
    if values.is_empty() {
        return Ok(0.);
    }
    Ok(pairwise(&values) / values.len() as f32)
}

// NumPy FLOAT_pairwise_sum uses eight accumulators for blocks of at most 128.
fn pairwise(values: &[f32]) -> f32 {
    if values.len() < 8 {
        return values.iter().fold(-0f32, |s, &v| s + v);
    }
    if values.len() <= 128 {
        let mut r: [f32; 8] = values[..8].try_into().unwrap_or([0.; 8]);
        let mut i = 8;
        while i + 8 <= values.len() {
            for k in 0..8 {
                r[k] += values[i + k];
            }
            i += 8;
        }
        let mut sum = ((r[0] + r[1]) + (r[2] + r[3])) + ((r[4] + r[5]) + (r[6] + r[7]));
        for &v in &values[i..] {
            sum += v;
        }
        sum
    } else {
        let mid = (values.len() / 2) / 8 * 8;
        pairwise(&values[..mid]) + pairwise(&values[mid..])
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn top_edge_is_excluded_like_mahotas() -> Result<()> {
        assert_eq!(
            score(
                &[1., 1., 1., 0., 0., 0., 0., 0., 0.],
                3,
                3,
                [[0., 0.], [2., 0.], [2., 2.], [0., 2.]]
            )?,
            0.
        );
        Ok(())
    }
    #[test]
    fn nonfinite_probability_rejected() {
        assert!(score(&[f32::NAN], 1, 1, [[0., 0.]; 4]).is_err());
    }
}
