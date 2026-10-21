mod native;
mod process;

use anyhow::{Context, Result, bail, ensure};
use serde::{Deserialize, Serialize};
use std::{
    env, fs,
    io::Write,
    path::{Component, Path},
    time::{Duration, Instant},
};

const MAX_IMAGE_BYTES: usize = 64 * 1024 * 1024;
const MAX_RESULT_BYTES: usize = 8 * 1024 * 1024;
const DEADLINE: Duration = Duration::from_secs(120);

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    width: usize,
    height: usize,
    rgb_file: String,
    boxes: Vec<[i64; 4]>,
}

#[derive(Serialize)]
struct Response {
    texts: Vec<String>,
    crops: Vec<native::Recognition>,
    inference_ms: f64,
}

fn byte_count(width: usize, height: usize, channels: usize) -> Result<usize> {
    ensure!(width > 0 && height > 0, "image dimensions must be positive");
    let size = width
        .checked_mul(height)
        .and_then(|n| n.checked_mul(channels))
        .context("image size overflow")?;
    ensure!(size <= MAX_IMAGE_BYTES, "image exceeds 64 MiB pixel limit");
    Ok(size)
}

fn read_request(path: &Path) -> Result<(Request, Vec<u8>)> {
    ensure!(fs::metadata(path)?.len() <= 65536, "request exceeds 64 KiB");
    let request: Request = serde_json::from_slice(&fs::read(path)?)?;
    ensure!(
        request.boxes.len() <= 1000,
        "at most 1000 boxes per request"
    );
    let expected = byte_count(request.width, request.height, 3)?;
    let relative = Path::new(&request.rgb_file);
    ensure!(
        !request.rgb_file.is_empty()
            && relative
                .components()
                .all(|p| matches!(p, Component::Normal(_))),
        "rgb_file must be a relative path without traversal"
    );
    let parent = fs::canonicalize(path)?
        .parent()
        .context("request has no parent")?
        .to_path_buf();
    let image_path = fs::canonicalize(parent.join(relative))?;
    ensure!(
        image_path.starts_with(&parent),
        "rgb_file escapes request directory"
    );
    ensure!(
        fs::metadata(&image_path)?.len() == expected as u64,
        "RGB byte length does not match dimensions"
    );
    let rgb = fs::read(image_path)?;
    ensure!(rgb.len() == expected, "RGB byte length changed during read");
    Ok((request, rgb))
}

fn crop_rgba(
    rgb: &[u8],
    width: usize,
    height: usize,
    box_: [i64; 4],
) -> Result<(Vec<u8>, usize, usize)> {
    ensure!(
        rgb.len() == byte_count(width, height, 3)?,
        "invalid RGB pixels"
    );
    let [left, top, right, bottom] = box_;
    let x1 = left.max(0);
    let y1 = top.max(0);
    let x2 = right.min(width as i64);
    let y2 = bottom.min(height as i64);
    ensure!(x2 >= x1 && y2 >= y1, "reversed or outside crop bounds");
    let crop_width = (x2 - x1) as usize;
    let crop_height = (y2 - y1) as usize;
    let out_width = crop_width.max(50);
    let out_height = crop_height.max(50);
    let mut rgba = vec![255; byte_count(out_width, out_height, 4)?];
    let offset_x = (out_width - crop_width) / 2;
    let offset_y = (out_height - crop_height) / 2;
    for y in 0..crop_height {
        for x in 0..crop_width {
            let source = ((y + y1 as usize) * width + x + x1 as usize) * 3;
            let destination = ((y + offset_y) * out_width + x + offset_x) * 4;
            // Existing recognize_pil keeps RGB order despite its misleading BGRA comment.
            rgba[destination..destination + 3].copy_from_slice(&rgb[source..source + 3]);
        }
    }
    Ok((rgba, out_width, out_height))
}

fn validate_runtime(runtime: &Path) -> Result<()> {
    for file in ["oneocr.dll", "oneocr.onemodel", "onnxruntime.dll"] {
        let path = runtime.join(file);
        ensure!(
            path.is_file() && fs::metadata(&path)?.len() > 0,
            "missing or empty runtime artifact: {file}"
        );
    }
    Ok(())
}

fn worker(runtime: &Path, request_path: &Path, output: &Path) -> Result<()> {
    validate_runtime(runtime)?;
    let (request, rgb) = read_request(request_path)?;
    let started = Instant::now();
    let mut crops = Vec::with_capacity(request.boxes.len());
    let mut result_bytes = 0;
    if !request.boxes.is_empty() {
        let mut engine = native::Engine::new(runtime)?;
        for box_ in request.boxes {
            let (rgba, width, height) = crop_rgba(&rgb, request.width, request.height, box_)?;
            let crop = engine.recognize(&rgba, width, height)?;
            result_bytes += crop.memory_bytes();
            ensure!(
                result_bytes <= MAX_RESULT_BYTES,
                "OCR result exceeds 8 MiB memory budget"
            );
            crops.push(crop);
        }
    }
    let response = Response {
        texts: crops
            .iter()
            .map(native::Recognition::reading_order_text)
            .collect(),
        crops,
        inference_ms: started.elapsed().as_secs_f64() * 1000.0,
    };
    let encoded = serde_json::to_vec_pretty(&response)?;
    ensure!(
        encoded.len() <= MAX_IMAGE_BYTES,
        "serialized OCR result exceeds 64 MiB"
    );
    fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(output)?
        .write_all(&encoded)?;
    Ok(())
}

fn supervise(runtime: &Path, request: &Path, output: &Path) -> Result<()> {
    validate_runtime(runtime)?;
    read_request(request)?;
    fs::create_dir(output).context("output directory must be new and have an existing parent")?;
    let staged = output.join("worker-result.json");
    let executable = env::current_exe()?;
    let child = process::Worker::start(
        &executable,
        &[
            std::ffi::OsStr::new("--worker"),
            runtime.as_os_str(),
            request.as_os_str(),
            staged.as_os_str(),
        ],
    )?;
    match child.wait(DEADLINE, || false)? {
        process::Outcome::Completed => {}
        process::Outcome::Failed(code) => bail!("native OneOCR worker exited: 0x{code:08x}"),
        process::Outcome::Cancelled => bail!("native OneOCR cancelled; worker terminated"),
        process::Outcome::TimedOut => bail!(
            "native OneOCR exceeded {} ms; worker terminated",
            DEADLINE.as_millis()
        ),
    }
    ensure!(staged.is_file(), "native OneOCR worker produced no result");
    fs::rename(staged, output.join("result.json"))?;
    Ok(())
}

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    if args.len() == 1 && args[0] == "--discover-runtime" {
        let runtime = moxzk_oneocr_spike::runtime::discover()?;
        println!(
            "{}",
            serde_json::json!({
                "directory": runtime.directory, "version": runtime.version,
                "architecture": runtime.architecture, "source": format!("{:?}", runtime.source),
                "package_source": runtime.package_source,
            })
        );
        return Ok(());
    }
    if args.first().is_some_and(|arg| arg == "--worker") {
        ensure!(
            args.len() == 4,
            "worker requires runtime, request and result path"
        );
        return worker(
            Path::new(&args[1]),
            Path::new(&args[2]),
            Path::new(&args[3]),
        );
    }
    ensure!(
        args.len() == 3,
        "usage: moxzk-oneocr-spike RUNTIME_DIRECTORY RGB_REQUEST_JSON NEW_OUTPUT_DIRECTORY"
    );
    supervise(
        Path::new(&args[0]),
        Path::new(&args[1]),
        Path::new(&args[2]),
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn crop_centers_small_pixels_and_preserves_rgb_order() -> Result<()> {
        let (crop, width, height) = crop_rgba(&[10, 20, 30, 40, 50, 60], 2, 1, [-3, -2, 3, 2])?;
        assert_eq!((width, height), (50, 50));
        assert_eq!(
            &crop[(24 * 50 + 24) * 4..(24 * 50 + 26) * 4],
            &[10, 20, 30, 255, 40, 50, 60, 255]
        );
        assert_eq!(&crop[..4], &[255; 4]);
        Ok(())
    }

    #[test]
    fn crop_rejects_reversed_bounds_but_pads_zero_area() -> Result<()> {
        assert!(crop_rgba(&[0; 3], 1, 1, [1, 0, 0, 1]).is_err());
        assert_eq!(crop_rgba(&[0; 3], 1, 1, [0, 0, 0, 0])?.0, vec![255; 10000]);
        Ok(())
    }

    #[test]
    fn image_budget_rejects_invalid_dimensions_and_large_pixels() {
        assert!(byte_count(0, 1, 3).is_err());
        assert!(byte_count(10000, 10000, 4).is_err());
        assert!(byte_count(usize::MAX, 2, 3).is_err());
    }

    #[test]
    fn missing_runtime_fails_before_starting_worker() {
        assert!(validate_runtime(Path::new(env!("CARGO_MANIFEST_DIR"))).is_err());
    }
}
