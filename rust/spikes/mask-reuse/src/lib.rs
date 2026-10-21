//! Existing-library borders with Moxzk's start selection and ordering policy.
use anyhow::{Result, ensure};
use image::{GrayImage, Luma};
use imageproc::contours::find_contours_with_threshold;
use std::collections::HashMap;

/// Returns border points in reference scan order, or raw library order for diagnosis.
/// Errors if dimensions exceed the probe budget or a border start cannot be matched.
pub fn contours(mask: &GrayImage, raw: bool) -> Result<Vec<Vec<[i32; 2]>>> {
    ensure!(mask.width() > 0 && mask.height() > 0, "empty mask");
    ensure!(
        mask.width() <= 16384
            && mask.height() <= 16384
            && u64::from(mask.width()) * u64::from(mask.height()) <= 16 * 1024 * 1024,
        "mask exceeds pixel budget"
    );
    // The reference pads one background pixel; imageproc must see that border too.
    let padded = GrayImage::from_fn(mask.width() + 2, mask.height() + 2, |x, y| {
        if x == 0 || y == 0 || x > mask.width() || y > mask.height() {
            Luma([0])
        } else {
            *mask.get_pixel(x - 1, y - 1)
        }
    });
    let contours = find_contours_with_threshold::<i32>(&padded, 127);
    ensure!(
        contours.iter().all(|c| !c.points.is_empty()),
        "library returned an empty contour"
    );
    if raw {
        return Ok(contours
            .iter()
            .map(|c| c.points.iter().map(|p| [p.x - 1, p.y - 1]).collect())
            .collect());
    }
    // imkit admits left-background starts and consumes them after tracing a border.
    // Reuse library borders, selecting them by the reference's first directed edge.
    let first_neighbor = |x: i32, y: i32| {
        [
            (-1, -1),
            (0, -1),
            (1, -1),
            (1, 0),
            (1, 1),
            (0, 1),
            (-1, 1),
            (-1, 0),
        ]
        .into_iter()
        .map(|(dx, dy)| (x + dx, y + dy))
        .find(|&(nx, ny)| padded.get_pixel(nx as u32, ny as u32)[0] > 127)
    };
    let mut starts = HashMap::new();
    for (index, contour) in contours.iter().enumerate() {
        for (position, point) in contour.points.iter().enumerate() {
            if padded.get_pixel(point.x as u32 - 1, point.y as u32)[0] > 127 {
                continue;
            }
            let next =
                &contour.points[(position + contour.points.len() - 1) % contour.points.len()];
            if first_neighbor(point.x, point.y).is_none_or(|p| p == (next.x, next.y)) {
                let previous = starts.insert((point.x, point.y), index);
                ensure!(
                    previous.is_none_or(|old| old == index),
                    "ambiguous library contour start"
                );
            }
        }
    }
    let mut consumed = vec![false; padded.as_raw().len()];
    let mut selected = Vec::new();
    for y in 1..=mask.height() {
        for x in 1..=mask.width() {
            let at = (y * padded.width() + x) as usize;
            if padded.get_pixel(x, y)[0] <= 127
                || padded.get_pixel(x - 1, y)[0] > 127
                || consumed[at]
            {
                continue;
            }
            let index = *starts
                .get(&(x as i32, y as i32))
                .ok_or_else(|| anyhow::anyhow!("reference start has no matching library border"))?;
            let points = &contours[index].points;
            let start = points
                .iter()
                .enumerate()
                .position(|(position, point)| {
                    point.x == x as i32
                        && point.y == y as i32
                        && first_neighbor(point.x, point.y).is_none_or(|p| {
                            p == (
                                points[(position + points.len() - 1) % points.len()].x,
                                points[(position + points.len() - 1) % points.len()].y,
                            )
                        })
                })
                .ok_or_else(|| anyhow::anyhow!("missing directed border start"))?;
            let count = if points.len() == 1 {
                1
            } else {
                points.len() + 1
            };
            selected.push(
                (0..count)
                    .map(|step| {
                        let point =
                            &points[(start + points.len() - step % points.len()) % points.len()];
                        [point.x - 1, point.y - 1]
                    })
                    .collect(),
            );
            for point in &contours[index].points {
                if padded.get_pixel(point.x as u32 - 1, point.y as u32)[0] <= 127 {
                    consumed[(point.y as u32 * padded.width() + point.x as u32) as usize] = true;
                }
            }
        }
    }
    Ok(selected)
}

/// Returns exclusive mask rectangles in the same order as [`contours`].
pub fn boxes(mask: &GrayImage, raw: bool) -> Result<Vec<[i32; 4]>> {
    Ok(contours(mask, raw)?
        .into_iter()
        .map(|points| {
            let first = points[0];
            points
                .iter()
                .fold([first[0], first[1], first[0] + 1, first[1] + 1], |b, p| {
                    [
                        b[0].min(p[0]),
                        b[1].min(p[1]),
                        b[2].max(p[0] + 1),
                        b[3].max(p[1] + 1),
                    ]
                })
        })
        .collect())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn edge_touching_isolated_pixel_and_threshold_are_preserved() -> Result<()> {
        let mut mask = GrayImage::new(3, 3);
        mask.put_pixel(0, 0, Luma([128]));
        mask.put_pixel(2, 2, Luma([127]));
        assert_eq!(boxes(&mask, false)?, vec![[0, 0, 1, 1]]);
        Ok(())
    }
    #[test]
    fn empty_pixels_have_no_contours() -> Result<()> {
        assert!(boxes(&GrayImage::new(4, 5), false)?.is_empty());
        Ok(())
    }
}
