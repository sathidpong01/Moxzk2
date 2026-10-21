//! Native MangaOCR Mobile CPU spike: decoded RGB8 crops through autoregressive OCR.
mod db_postprocess;
mod db_score;
mod manga;
#[allow(
    unsafe_code,
    reason = "bounded, explicitly pinned OpenBLAS ILP64 C ABI"
)]
mod native_lapack;
pub mod paddle;
mod paddle_det;
mod postprocess;
mod quad_crop;
#[path = "../../vision/src/resample.rs"]
#[allow(
    dead_code,
    reason = "shared resampler also supplies filters used by the vision spike"
)]
mod resample;

use anyhow::{Context, Result, ensure};
use moxzk_vision_spike::{JobCancellation, ProviderPreference};

/// Complete owned OCR outcome; variants retain the existing engines' distinct metadata.
#[derive(Serialize)]
#[serde(untagged)]
pub enum OcrResult {
    Manga(Response),
    Paddle(paddle::Response),
}

enum EngineKind {
    Manga(Box<manga::Engine>),
    Paddle(Box<paddle::Engine>),
}

/// Caller-owned sequential OCR engine; open it inside the processing worker.
pub struct OcrEngine {
    engine: EngineKind,
    route: String,
}

impl OcrEngine {
    /// Load only supplied trusted cached artifacts and the existing pinned LAPACK when needed.
    pub fn open(
        dll: &Path,
        models: &Path,
        route: &str,
        lapack_dll: Option<&Path>,
        provider: ProviderPreference,
    ) -> Result<Self> {
        Self::open_inner(dll, models, route, lapack_dll, provider, None)
    }

    /// Collect actual session kernel evidence in a new directory; profiling changes timing.
    pub fn open_with_profile(
        dll: &Path,
        models: &Path,
        route: &str,
        lapack_dll: Option<&Path>,
        provider: ProviderPreference,
        profile_directory: &Path,
    ) -> Result<Self> {
        fs::create_dir(profile_directory).context("create new OCR profile directory")?;
        Self::open_inner(
            dll,
            models,
            route,
            lapack_dll,
            provider,
            Some(profile_directory),
        )
    }

    fn open_inner(
        dll: &Path,
        models: &Path,
        route: &str,
        lapack_dll: Option<&Path>,
        provider: ProviderPreference,
        profile_directory: Option<&Path>,
    ) -> Result<Self> {
        let engine = if route == "manga" {
            EngineKind::Manga(Box::new(manga::Engine::new(
                dll,
                models,
                provider,
                profile_directory,
            )?))
        } else {
            EngineKind::Paddle(Box::new(paddle::Engine::new(
                dll,
                models,
                route,
                lapack_dll,
                provider,
                profile_directory,
            )?))
        };
        Ok(Self {
            engine,
            route: route.to_owned(),
        })
    }

    /// Finish profiling opened OCR sessions and return their actual runtime profile paths.
    pub fn end_profiling(&mut self) -> Result<Vec<PathBuf>> {
        match &mut self.engine {
            EngineKind::Manga(engine) => engine.end_profiling(),
            EngineKind::Paddle(engine) => engine.end_profiling(),
        }
    }

    /// Recognize borrowed RGB8 and plain blocks, returning IDs/order unchanged; no file writes.
    /// Use a fresh job after opening the engine and await worker completion after cancelling.
    pub fn recognize(
        &mut self,
        image: &image::RgbImage,
        blocks: &[Block],
        job: &JobCancellation,
    ) -> Result<OcrResult> {
        job.check()?;
        let request = Request {
            engine: self.route.clone(),
            width: image.width(),
            height: image.height(),
            rgb_file: String::new(),
            blocks: blocks.to_vec(),
            lapack_dll: None,
        };
        validate_request(&request)?;
        ensure!(
            serde_json::to_vec(&request)?.len() <= 65536,
            "request exceeds 64 KiB"
        );
        let result = match &mut self.engine {
            EngineKind::Manga(engine) => OcrResult::Manga(recognize_manga(
                engine,
                &request,
                image.as_raw(),
                None,
                job,
            )?),
            EngineKind::Paddle(engine) => {
                let mut result = engine.recognize(&request, image.as_raw(), None, job)?;
                for block in result.blocks.iter_mut().chain(&mut result.detections) {
                    for line in &mut block.lines {
                        line.preprocessing_file.clear();
                        line.logits_file.clear();
                    }
                }
                if let Some(detector) = result
                    .detector
                    .as_mut()
                    .and_then(serde_json::Value::as_object_mut)
                {
                    detector.remove("preprocessing_file");
                    detector.remove("probability_file");
                }
                OcrResult::Paddle(result)
            }
        };
        job.check()?;
        Ok(result)
    }
}
use serde::{Deserialize, Serialize};
use std::{
    collections::HashSet,
    fs,
    io::Write,
    path::{Component, Path, PathBuf},
    time::Instant,
};

const MAX_BYTES: usize = 64 * 1024 * 1024;

#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct Request {
    #[serde(default = "manga_engine")]
    engine: String,
    width: u32,
    height: u32,
    rgb_file: String,
    blocks: Vec<Block>,
    #[serde(default)]
    lapack_dll: Option<String>,
}
#[derive(Clone, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Block {
    pub block_id: String,
    pub xyxy: [i64; 4],
    #[serde(default)]
    pub lines: Option<Vec<Line>>,
    #[serde(default)]
    pub direction: String,
    #[serde(default)]
    pub source_lang: String,
    #[serde(default)]
    pub script: String,
}
#[derive(Clone, Deserialize, Serialize)]
#[serde(untagged)]
pub enum Line {
    Rectangle([f64; 4]),
    Quad([[f64; 2]; 4]),
}
fn manga_engine() -> String {
    "manga".to_owned()
}
#[derive(Serialize)]
pub struct BlockResult {
    pub block_id: String,
    pub xyxy: [i64; 4],
    pub valid_crop: bool,
    pub text: String,
    pub token_ids: Vec<i64>,
    pub ended: bool,
    pub preprocessing_file: Option<String>,
}
#[derive(Serialize)]
pub struct Response {
    pub blocks: Vec<BlockResult>,
    pub runtime_info: String,
    pub inference_ms: f64,
}

fn validate_request(request: &Request) -> Result<()> {
    ensure!(
        request.width > 0
            && request.height > 0
            && request.width <= 16384
            && request.height <= 16384,
        "image dimensions must be positive and at most 16384"
    );
    let size = u64::from(request.width) * u64::from(request.height) * 3;
    ensure!(size <= MAX_BYTES as u64, "RGB image exceeds 64 MiB");
    ensure!(
        request.blocks.len() <= 128,
        "at most 128 blocks per request"
    );
    let mut ids = HashSet::new();
    for block in &request.blocks {
        ensure!(
            !block.block_id.is_empty()
                && block.block_id.len() <= 128
                && ids.insert(&block.block_id),
            "invalid or duplicate block ID"
        );
    }
    Ok(())
}

fn read_request(path: &Path) -> Result<(Request, Vec<u8>)> {
    ensure!(fs::metadata(path)?.len() <= 65536, "request exceeds 64 KiB");
    let request: Request = serde_json::from_slice(&fs::read(path)?)?;
    validate_request(&request)?;
    let size = u64::from(request.width) * u64::from(request.height) * 3;
    let relative = Path::new(&request.rgb_file);
    ensure!(
        !request.rgb_file.is_empty()
            && relative
                .components()
                .all(|part| matches!(part, Component::Normal(_))),
        "RGB path must be relative without traversal"
    );
    let root = path
        .canonicalize()?
        .parent()
        .context("request parent")?
        .to_path_buf();
    let pixels = root.join(relative).canonicalize()?;
    ensure!(
        pixels.starts_with(&root),
        "RGB path escapes request directory"
    );
    ensure!(
        fs::metadata(&pixels)?.len() == size,
        "RGB file length mismatch"
    );
    let rgb = fs::read(pixels)?;
    ensure!(rgb.len() as u64 == size, "RGB file changed during read");
    Ok((request, rgb))
}

fn crop(rgb: &[u8], width: u32, height: u32, xyxy: [i64; 4]) -> Option<(Vec<u8>, u32, u32)> {
    let [x1, y1, x2, y2] = xyxy;
    if !(x1 < x2
        && y1 < y2
        && x1 >= 0
        && y1 >= 0
        && x2 <= i64::from(width)
        && y2 <= i64::from(height))
    {
        return None;
    }
    let cw = (x2 - x1) as u32;
    let ch = (y2 - y1) as u32;
    let mut pixels = Vec::with_capacity(cw as usize * ch as usize * 3);
    for y in y1..y2 {
        let start = (y as usize * width as usize + x1 as usize) * 3;
        pixels.extend_from_slice(&rgb[start..start + cw as usize * 3]);
    }
    Some((pixels, cw, ch))
}

pub fn run(dll: &Path, models: &Path, request_path: &Path, output: &Path) -> Result<()> {
    let (request, rgb) = read_request(request_path)?;
    ensure!(!output.exists(), "output directory must be new");
    if request.engine != "manga" {
        return paddle::run(dll, models, &request, &rgb, output);
    }
    let mut engine = manga::Engine::new(dll, models, ProviderPreference::Cpu, None)?;
    let job = JobCancellation::new()?;
    let result = recognize_manga(&mut engine, &request, &rgb, Some(output), &job)?;
    write_response(output, &result)
}

fn write_response(output: &Path, response: &impl Serialize) -> Result<()> {
    fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(output.join("staged-result.json"))?
        .write_all(&serde_json::to_vec_pretty(response)?)?;
    fs::rename(
        output.join("staged-result.json"),
        output.join("result.json"),
    )?;
    Ok(())
}

fn recognize_manga(
    engine: &mut manga::Engine,
    request: &Request,
    rgb: &[u8],
    output: Option<&Path>,
    job: &JobCancellation,
) -> Result<Response> {
    job.check()?;
    if let Some(output) = output {
        fs::create_dir(output)?;
    }
    let start = Instant::now();
    let mut blocks = Vec::new();
    for (index, block) in request.blocks.iter().enumerate() {
        job.check()?;
        let mut result = BlockResult {
            block_id: block.block_id.clone(),
            xyxy: block.xyxy,
            valid_crop: false,
            text: String::new(),
            token_ids: Vec::new(),
            ended: false,
            preprocessing_file: None,
        };
        if let Some((pixels, width, height)) = crop(rgb, request.width, request.height, block.xyxy)
        {
            let preprocessed = manga::preprocess(&pixels, width, height)?;
            if let Some(output) = output {
                let file = format!("preprocessing-{index}.f32");
                let bytes: Vec<u8> = preprocessed
                    .iter()
                    .flat_map(|value| value.to_le_bytes())
                    .collect();
                fs::OpenOptions::new()
                    .write(true)
                    .create_new(true)
                    .open(output.join(&file))?
                    .write_all(&bytes)?;
                result.preprocessing_file = Some(file);
            }
            let recognized = engine.recognize(preprocessed, job)?;
            result.text = recognized.text;
            result.token_ids = recognized.token_ids;
            result.ended = recognized.ended;
            result.valid_crop = true;
        }
        blocks.push(result);
    }
    let result = Response {
        blocks,
        runtime_info: ort::info().to_owned(),
        inference_ms: start.elapsed().as_secs_f64() * 1000.0,
    };
    job.check()?;
    Ok(result)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn evidence_confidence_json_keeps_exact_binary64_value() -> Result<()> {
        let value: serde_json::Value = serde_json::from_str("0.9810541272163391")?;
        assert_eq!(value.as_f64(), Some(0.9810541272163391));
        Ok(())
    }
    #[test]
    fn crops_preserve_rgb_and_reject_invalid_geometry() {
        assert_eq!(
            crop(&[1, 2, 3, 4, 5, 6], 2, 1, [1, 0, 2, 1]),
            Some((vec![4, 5, 6], 1, 1))
        );
        for bounds in [[0, 0, 0, 1], [-1, 0, 1, 1], [0, 0, 3, 1], [1, 0, 0, 1]] {
            assert!(crop(&[0; 6], 2, 1, bounds).is_none());
        }
    }

    #[test]
    fn library_page_validation_preserves_id_and_raster_guards() -> Result<()> {
        let mut request = Request {
            engine: "manga".to_owned(),
            width: 2,
            height: 1,
            rgb_file: String::new(),
            blocks: vec![Block {
                block_id: "a".to_owned(),
                xyxy: [0, 0, 2, 1],
                lines: None,
                direction: String::new(),
                source_lang: String::new(),
                script: String::new(),
            }],
            lapack_dll: None,
        };
        validate_request(&request)?;
        request.blocks.push(request.blocks[0].clone());
        assert!(validate_request(&request).is_err());
        request.blocks.clear();
        request.width = 0;
        assert!(validate_request(&request).is_err());
        request.width = 16384;
        request.height = 16384;
        assert!(validate_request(&request).is_err());
        Ok(())
    }
}
