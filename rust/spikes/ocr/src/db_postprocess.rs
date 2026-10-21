//! Moxzk DB policy over reused imageproc borders/hulls and Clipper offsets.
use crate::db_score;
use anyhow::{Result, ensure};
use geo_clipper::{ClipperInt, EndType as ClipperEndType, JoinType as ClipperJoinType};
use geo_types::{Coord, LineString, Polygon};
use image::GrayImage;
use imageproc::{geometry::convex_hull, point::Point};
type Quad = [[f32; 2]; 4];
type ScoredBoxes = (Vec<[[i32; 2]; 4]>, Vec<f32>);

pub fn min_box(points: &[[i32; 2]]) -> Result<(Quad, f64)> {
    ensure!(!points.is_empty(), "empty min-box contour");
    let mut input: Vec<_> = points.iter().map(|p| Point::new(p[0], p[1])).collect();
    input.sort_by_key(|p| (p.x, p.y));
    input.dedup();
    if input.len() < 3 {
        return Ok(([[0.; 2]; 4], 0.));
    }
    let mut hull = convex_hull(input);
    let first = hull
        .iter()
        .enumerate()
        .min_by_key(|(_, p)| (p.x, p.y))
        .map(|(i, _)| i)
        .unwrap_or(0);
    hull.rotate_left(first);
    let mut best = (f64::INFINITY, [0.; 2], [0.; 2], [0.; 4]);
    for i in 0..hull.len() {
        let a = hull[i];
        let b = hull[(i + 1) % hull.len()];
        let dx = f64::from(b.x - a.x);
        let dy = f64::from(b.y - a.y);
        let length = dx.hypot(dy);
        if length <= 1e-12 {
            continue;
        }
        let ux = [dx / length, dy / length];
        let uy = [-ux[1], ux[0]];
        let mut bounds = [
            f64::INFINITY,
            f64::NEG_INFINITY,
            f64::INFINITY,
            f64::NEG_INFINITY,
        ];
        for p in &hull {
            let x = f64::from(p.x) * ux[0] + f64::from(p.y) * ux[1];
            let y = f64::from(p.x) * uy[0] + f64::from(p.y) * uy[1];
            bounds[0] = bounds[0].min(x);
            bounds[1] = bounds[1].max(x);
            bounds[2] = bounds[2].min(y);
            bounds[3] = bounds[3].max(y);
        }
        let area = (bounds[1] - bounds[0]) * (bounds[3] - bounds[2]);
        if area < best.0 {
            best = (area, ux, uy, bounds);
        }
    }
    let (_, ux, uy, b) = best;
    let cx_rot = 0.5 * (b[0] + b[1]);
    let cy_rot = 0.5 * (b[2] + b[3]);
    let center = [
        cx_rot * ux[0] + cy_rot * uy[0],
        cx_rot * ux[1] + cy_rot * uy[1],
    ];
    let mut width = b[1] - b[0];
    let mut height = b[3] - b[2];
    let mut angle = ux[1].atan2(ux[0]).to_degrees();
    while angle < -180. {
        angle += 360.;
    }
    while angle >= 180. {
        angle -= 360.;
    }
    if angle.abs() < 1e-6 || (angle.abs() - 180.).abs() < 1e-6 {
        std::mem::swap(&mut width, &mut height);
        angle = 90.;
    } else if (angle.abs() - 90.).abs() < 1e-6 {
        angle = 90.;
    } else if angle < 0. {
        angle += 90.;
        std::mem::swap(&mut width, &mut height);
    }
    let (s, c) = angle.to_radians().sin_cos();
    let raw = [
        [-width / 2., -height / 2.],
        [width / 2., -height / 2.],
        [width / 2., height / 2.],
        [-width / 2., height / 2.],
    ];
    let points = raw.map(|[x, y]| {
        [
            (x * c - y * s + center[0]) as f32,
            (x * s + y * c + center[1]) as f32,
        ]
    });
    Ok((order(points), width.min(height)))
}
fn order(mut points: Quad) -> Quad {
    points.sort_by(|a, b| a[0].total_cmp(&b[0]));
    if points[0][1] > points[1][1] {
        points.swap(0, 1);
    }
    if points[2][1] > points[3][1] {
        points.swap(2, 3);
    }
    [points[0], points[2], points[3], points[1]]
}
pub fn unclip(points: Quad) -> Vec<[i32; 2]> {
    let mut area = 0.;
    let mut perimeter = 0.;
    for i in 0..4 {
        let a = points[i].map(f64::from);
        let b = points[(i + 1) % 4].map(f64::from);
        area += a[0] * b[1] - a[1] * b[0];
        perimeter += (a[0] - b[0]).hypot(a[1] - b[1]);
    }
    let distance = area.abs() * 0.5 * 2.0 / (perimeter + 1e-6);
    let mut ring: Vec<_> = points
        .iter()
        .map(|p| Coord {
            x: p[0] as i64,
            y: p[1] as i64,
        })
        .collect();
    ring.push(ring[0]);
    let polygon = Polygon::new(LineString::new(ring), vec![]);
    let expanded = polygon.offset(
        distance,
        ClipperJoinType::Round(0.25),
        ClipperEndType::ClosedPolygon,
    );
    if let Some(polygon) = expanded.0.first() {
        let mut points: Vec<_> = polygon
            .exterior()
            .0
            .iter()
            .map(|p| [p.x as i32, p.y as i32])
            .collect();
        if points.first() == points.last() {
            points.pop();
        }
        points
    } else {
        points.map(|p| [p[0] as i32, p[1] as i32]).to_vec()
    }
}
pub fn boxes(
    prob: &[f32],
    width: usize,
    height: usize,
    dest_w: usize,
    dest_h: usize,
) -> Result<ScoredBoxes> {
    ensure!(
        width > 0
            && height > 0
            && u32::try_from(width).is_ok()
            && u32::try_from(height).is_ok()
            && width.checked_mul(height) == Some(prob.len())
            && prob
                .len()
                .checked_mul(size_of::<f32>())
                .is_some_and(|bytes| bytes <= 64 * 1024 * 1024),
        "invalid DB dimensions"
    );
    ensure!(
        prob.iter()
            .all(|p| p.is_finite() && (0.0..=1.0).contains(p)),
        "invalid probability map"
    );
    let bitmap = GrayImage::from_raw(
        width as u32,
        height as u32,
        prob.iter()
            .map(|&p| if p > 0.3 { 255 } else { 0 })
            .collect(),
    )
    .ok_or_else(|| anyhow::anyhow!("DB bitmap shape"))?;
    let contours = moxzk_mask_reuse_spike::contours(&bitmap, false)?;
    let mut boxes = Vec::new();
    let mut scores = Vec::new();
    for contour in contours.iter().take(1000) {
        let (points, short) = min_box(contour)?;
        if short < 3. {
            continue;
        }
        let score = db_score::score(prob, width, height, points)?;
        if score < 0.5 {
            continue;
        }
        let (points, short) = min_box(&unclip(points))?;
        if short < 5. {
            continue;
        }
        // NumPy performs divide and multiply in float32 before ties-even rounding.
        let points = points.map(|p| {
            [
                (p[0] / width as f32 * dest_w as f32)
                    .round_ties_even()
                    .clamp(0., dest_w as f32),
                (p[1] / height as f32 * dest_h as f32)
                    .round_ties_even()
                    .clamp(0., dest_h as f32),
            ]
        });
        let points = order(points).map(|p| {
            [
                p[0].clamp(0., dest_w as f32 - 1.),
                p[1].clamp(0., dest_h as f32 - 1.),
            ]
        });
        let distance = |a: [f32; 2], b: [f32; 2]| {
            let x = a[0] - b[0];
            let y = a[1] - b[1];
            (x * x + y * y).sqrt() as i32
        };
        if distance(points[0], points[1]) <= 3 || distance(points[0], points[3]) <= 3 {
            continue;
        }
        boxes.push(points.map(|p| [p[0] as i32, p[1] as i32]));
        scores.push(score);
    }
    Ok((boxes, scores))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn wide_empty_probability_map_is_valid_and_overflow_is_rejected() -> Result<()> {
        let (boxes, scores) = boxes(&vec![0.; 4800 * 960], 4800, 960, 800, 160)?;
        assert!(boxes.is_empty() && scores.is_empty());
        assert!(super::boxes(&[], usize::MAX, 2, 800, 160).is_err());
        Ok(())
    }
}
