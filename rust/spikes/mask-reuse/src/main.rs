//! Development probe for existing-library HD Crop contour bounds/order.
use anyhow::{Result, ensure};
use image::ImageReader;
use moxzk_mask_reuse_spike::{boxes, contours};
use std::{env, fs, path::Path};

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    ensure!(
        args.len() == 1 || (args.len() == 2 && (args[1] == "--raw" || args[1] == "--points")),
        "usage: moxzk-mask-reuse-spike MASK_PNG [--raw|--points]"
    );
    let path = Path::new(&args[0]);
    ensure!(
        fs::metadata(path)?.len() <= 32 * 1024 * 1024,
        "compressed mask exceeds budget"
    );
    let mut reader = ImageReader::open(path)?.with_guessed_format()?;
    ensure!(
        reader.format() == Some(image::ImageFormat::Png),
        "probe expects PNG"
    );
    let mut limits = image::Limits::default();
    limits.max_image_width = Some(16384);
    limits.max_image_height = Some(16384);
    limits.max_alloc = Some(64 * 1024 * 1024);
    reader.limits(limits);
    let image = reader.decode()?;
    ensure!(
        image.color() == image::ColorType::L8,
        "mask must be grayscale u8"
    );
    let mask = image.to_luma8();
    let json = if args.len() == 2 && args[1] == "--points" {
        serde_json::to_string(&contours(&mask, false)?)?
    } else {
        serde_json::to_string(&boxes(&mask, args.len() == 2)?)?
    };
    println!("{json}");
    Ok(())
}
