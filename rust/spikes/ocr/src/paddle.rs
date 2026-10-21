//! Retained Paddle recognition for supplied rectangle lines; DB/quad paths fail explicitly.
use crate::{
    Block, Line, Request,
    native_lapack::Lapack,
    resample::{self, Filter},
};
use anyhow::{Result, bail, ensure};
use moxzk_vision_spike::{JobCancellation, ProviderPreference, session_builder_with_provider};
use ort::{session::Session, value::Tensor};
use serde::Serialize;
use std::{
    collections::BTreeMap,
    fs,
    io::Write,
    path::{Path, PathBuf},
    time::Instant,
};

const MAX_BYTES: usize = 64 * 1024 * 1024;
const MAX_WIDTH: usize = 2048;
const MAX_LINES: usize = 128;

struct Route {
    model: &'static str,
    dictionary: &'static str,
    threads: usize,
}
fn route(engine: &str) -> Result<Route> {
    let (model, dictionary, threads) = match engine {
        "paddle-ch" | "paddle-ja" => (
            "ppocr-v6-onnx/PP-OCRv6_small_rec.onnx",
            "ppocr-v6-onnx/PP-OCRv6_small_rec.txt",
            4,
        ),
        "paddle-en" => (
            "ppocr-v5-onnx/en_PP-OCRv5_rec_mobile_infer.onnx",
            "ppocr-v5-onnx/ppocrv5_en_dict.txt",
            4,
        ),
        "paddle-ko" => (
            "ppocr-v5-onnx/korean_PP-OCRv5_rec_mobile_infer.onnx",
            "ppocr-v5-onnx/ppocrv5_korean_dict.txt",
            6,
        ),
        "paddle-latin" => (
            "ppocr-v5-onnx/latin_PP-OCRv5_rec_mobile_infer.onnx",
            "ppocr-v5-onnx/ppocrv5_latin_dict.txt",
            3,
        ),
        "paddle-ru" => (
            "ppocr-v5-onnx/eslav_PP-OCRv5_rec_mobile_infer.onnx",
            "ppocr-v5-onnx/ppocrv5_eslav_dict.txt",
            4,
        ),
        _ => bail!("unsupported retained OCR route: {engine}"),
    };
    Ok(Route {
        model,
        dictionary,
        threads,
    })
}

fn artifact(root: &Path, name: &str) -> Result<PathBuf> {
    let file = root.join(name);
    ensure!(file.is_file(), "missing local Paddle artifact: {name}");
    ensure!(
        fs::metadata(&file)?.len() <= 128 * 1024 * 1024,
        "Paddle artifact exceeds 128 MiB: {name}"
    );
    Ok(file)
}

#[derive(Serialize)]
pub struct LineResult {
    pub line_index: usize,
    pub line: Line,
    pub clipped_xyxy: [u32; 4],
    pub rotated: bool,
    pub target_width: usize,
    pub text: String,
    pub confidence: f64,
    pub preprocessing_file: String,
    pub logits_file: String,
    pub logits_shape: [usize; 2],
}
#[derive(Serialize)]
pub struct Skipped {
    pub line_index: usize,
    pub line: Line,
    pub text: String,
    pub width: f64,
    pub height: f64,
    pub area: f64,
    pub thickness_ratio_to_block_median: f64,
    pub height_ratio_to_block_median: f64,
    pub width_ratio_to_block_median: f64,
    pub area_ratio_to_block_median: f64,
}
#[derive(Serialize)]
pub struct BlockResult {
    pub block_id: String,
    pub xyxy: [i64; 4],
    pub text: String,
    pub texts: Vec<String>,
    pub skipped_small_texts: Vec<Skipped>,
    pub lines: Vec<LineResult>,
}
#[derive(Serialize)]
pub struct Response {
    pub engine: String,
    pub blocks: Vec<BlockResult>,
    pub runtime_info: String,
    pub inference_ms: f64,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub lapack: Option<serde_json::Value>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub detector: Option<serde_json::Value>,
    #[serde(skip_serializing_if = "Vec::is_empty")]
    pub detections: Vec<BlockResult>,
}
struct Prepared {
    block: usize,
    line: usize,
    width: usize,
    tensor: Vec<f32>,
}
struct PreparedLine {
    clipped: [u32; 4],
    width: usize,
    tensor: Vec<f32>,
}

fn python_trim(value: &str) -> &str {
    value.trim_matches(|c: char| c.is_whitespace() || ('\u{1c}'..='\u{1f}').contains(&c))
}
fn box_from_line(line: &Line) -> Result<[i64; 4]> {
    match line {
        Line::Rectangle(values) => {
            ensure!(
                values.iter().all(|v| v.is_finite() && v.abs() <= 1e9),
                "non-finite or excessive line coordinate"
            );
            Ok(values.map(|v| v.round_ties_even() as i64))
        }
        Line::Quad(points) => {
            ensure!(
                points
                    .iter()
                    .flatten()
                    .all(|v| v.is_finite() && v.abs() < 16384.),
                "invalid quad coordinates"
            );
            Ok([
                points.iter().map(|p| p[0]).fold(f64::INFINITY, f64::min) as i64,
                points.iter().map(|p| p[1]).fold(f64::INFINITY, f64::min) as i64,
                points
                    .iter()
                    .map(|p| p[0])
                    .fold(f64::NEG_INFINITY, f64::max) as i64,
                points
                    .iter()
                    .map(|p| p[1])
                    .fold(f64::NEG_INFINITY, f64::max) as i64,
            ])
        }
    }
}

fn rotate_vertical(block: &Block) -> bool {
    python_trim(&block.direction).eq_ignore_ascii_case("vertical")
        && (block.xyxy[3] as f64 - block.xyxy[1] as f64).max(1.0)
            > (block.xyxy[2] as f64 - block.xyxy[0] as f64).max(1.0) * 1.15
}

fn prepare_line(
    rgb: &[u8],
    width: u32,
    height: u32,
    line: &Line,
    rotate: bool,
    lapack: Option<&Lapack>,
) -> Result<Option<PreparedLine>> {
    if let Line::Quad(points) = line {
        let lapack = lapack.ok_or_else(|| {
            anyhow::anyhow!(
                "explicit pinned LAPACK DLL required for Paddle quadrilateral perspective crop"
            )
        })?;
        let Some((cw, ch, crop)) = crate::quad_crop::crop_using(
            rgb,
            width as usize,
            height as usize,
            points.map(|p| p.map(|v| v as f32)),
            |a, b| lapack.inverse(a, b),
        )?
        else {
            return Ok(None);
        };
        let b = box_from_line(line)?;
        let b = [
            b[0].clamp(0, i64::from(width)) as u32,
            b[1].clamp(0, i64::from(height)) as u32,
            b[2].clamp(0, i64::from(width)) as u32,
            b[3].clamp(0, i64::from(height)) as u32,
        ];
        return prepare_pixels(crop, cw as u32, ch as u32, b);
    }
    let b = box_from_line(line)?;
    let b = [
        b[0].clamp(0, i64::from(width)) as u32,
        b[1].clamp(0, i64::from(height)) as u32,
        b[2].clamp(0, i64::from(width)) as u32,
        b[3].clamp(0, i64::from(height)) as u32,
    ];
    if b[2] <= b[0] || b[3] <= b[1] {
        return Ok(None);
    }
    let cw = b[2] - b[0];
    let ch = b[3] - b[1];
    let mut crop = vec![0; cw as usize * ch as usize * 3];
    for y in 0..ch as usize {
        let start = ((b[1] as usize + y) * width as usize + b[0] as usize) * 3;
        crop[y * cw as usize * 3..(y + 1) * cw as usize * 3]
            .copy_from_slice(&rgb[start..start + cw as usize * 3]);
    }
    let (cw, ch, crop) = if rotate {
        let mut rotated = vec![0; crop.len()];
        for y in 0..ch as usize {
            for x in 0..cw as usize {
                let dest = ((cw as usize - 1 - x) * ch as usize + y) * 3;
                rotated[dest..dest + 3].copy_from_slice(
                    &crop[(y * cw as usize + x) * 3..(y * cw as usize + x + 1) * 3],
                );
            }
        }
        (ch, cw, rotated)
    } else {
        (cw, ch, crop)
    };
    prepare_pixels(crop, cw, ch, b)
}

fn prepare_pixels(crop: Vec<u8>, cw: u32, ch: u32, b: [u32; 4]) -> Result<Option<PreparedLine>> {
    let ratio = f64::from(cw) / f64::from(ch);
    let target = 320usize.max((48.0 * ratio).ceil() as usize);
    ensure!(
        target <= MAX_WIDTH,
        "Paddle recognition width exceeds 2048; request must be split explicitly"
    );
    // Python computes max_wh_ratio from the width bucket and then converts H*ratio to int.
    let target = (48.0 * (target as f64 / 48.0)) as usize;
    let resized_width = target.min((48.0 * ratio).ceil() as usize);
    let resized = resample::resize(
        &crop,
        (cw, ch),
        (resized_width as u32, 48),
        3,
        Filter::Lanczos,
    )?;
    let mut tensor = vec![0.0; 3 * 48 * target];
    for y in 0..48 {
        for x in 0..resized_width {
            for c in 0..3 {
                let value = f32::from(resized[(y * resized_width + x) * 3 + 2 - c]) / 255.0;
                tensor[(c * 48 + y) * target + x] = (value - 0.5) / 0.5;
            }
        }
    }
    Ok(Some(PreparedLine {
        clipped: b,
        width: target,
        tensor,
    }))
}

fn ctc(
    dictionary: &[String],
    data: &[f32],
    frames: usize,
    classes: usize,
) -> Result<(String, f64)> {
    ensure!(
        data.len() == frames * classes && classes > 0 && data.iter().all(|v| v.is_finite()),
        "invalid Paddle logits"
    );
    let prepend = classes == dictionary.len();
    let effective = classes + usize::from(prepend);
    let mut vocabulary: Vec<&str> = vec![""];
    let keep = if effective < dictionary.len() + 1 {
        effective.saturating_sub(1)
    } else {
        dictionary.len()
    };
    vocabulary.extend(dictionary[..keep].iter().map(String::as_str));
    if effective >= dictionary.len() + 2 {
        vocabulary.push(" ");
        vocabulary.resize(effective, "");
    }
    ensure!(
        data.iter().all(|&v| (0.0..=1.0).contains(&v)),
        "retained Paddle export did not return probabilities; raw-logit softmax parity is not implemented"
    );
    let mut text = String::new();
    let mut scores = Vec::new();
    let mut last = usize::MAX;
    for frame in data.chunks_exact(classes) {
        let mut best = 0;
        for i in 1..classes {
            if frame[i] > frame[best] {
                best = i;
            }
        }
        let score = frame[best];
        let index = if prepend {
            if score > 0.0 { best + 1 } else { 0 }
        } else {
            best
        };
        if index != 0 && index != last {
            let value = vocabulary.get(index).copied().unwrap_or("");
            if !value.is_empty() && !value.chars().any(|c| (c as u32) < 32) {
                text.push_str(value);
                scores.push(f64::from(score));
            }
        }
        last = index;
    }
    let confidence = if scores.is_empty() {
        0.0
    } else {
        scores.iter().sum::<f64>() / scores.len() as f64
    };
    Ok((text, confidence))
}

fn median(values: &mut [f64]) -> f64 {
    values.sort_by(f64::total_cmp);
    let mid = values.len() / 2;
    if values.len().is_multiple_of(2) {
        (values[mid - 1] + values[mid]) / 2.0
    } else {
        values[mid]
    }
}
fn combine(block: &Block, results: &mut BlockResult) -> Result<()> {
    let clean: Vec<String> = results
        .lines
        .iter()
        .map(|line| python_trim(&line.text).to_owned())
        .filter(|text| !text.is_empty())
        .collect();
    let mut script = block.script.as_str();
    while let Some(base) = script
        .strip_suffix("-dn")
        .or_else(|| script.strip_suffix("_vert"))
    {
        script = base;
    }
    let japanese = block
        .source_lang
        .trim()
        .to_ascii_lowercase()
        .starts_with("ja")
        || script == "Japanese";
    let mut texts = clean;
    if japanese && results.lines.len() >= 2 {
        let dimensions: Vec<_> = results
            .lines
            .iter()
            .map(|line| {
                box_from_line(&line.line)
                    .map(|b| ((b[2] - b[0]).max(1) as f64, (b[3] - b[1]).max(1) as f64))
            })
            .collect::<Result<_>>()?;
        let mw = median(&mut dimensions.iter().map(|d| d.0).collect::<Vec<_>>());
        let mh = median(&mut dimensions.iter().map(|d| d.1).collect::<Vec<_>>());
        let ma = median(&mut dimensions.iter().map(|d| d.0 * d.1).collect::<Vec<_>>());
        let vertical = python_trim(&block.direction).eq_ignore_ascii_case("vertical");
        let mut kept = Vec::new();
        let mut skipped = Vec::new();
        for (index, (line, &(w, h))) in results.lines.iter().zip(&dimensions).enumerate() {
            let thickness = if vertical {
                w / mw.max(1.0)
            } else {
                h / mh.max(1.0)
            };
            let area = w * h / ma.max(1.0);
            let text = python_trim(&line.text).to_owned();
            if thickness < 0.7 && area < 0.75 {
                if !text.is_empty() {
                    skipped.push(Skipped {
                        line_index: index,
                        line: line.line.clone(),
                        text,
                        width: w,
                        height: h,
                        area: w * h,
                        thickness_ratio_to_block_median: thickness,
                        height_ratio_to_block_median: h / mh.max(1.0),
                        width_ratio_to_block_median: w / mw.max(1.0),
                        area_ratio_to_block_median: area,
                    });
                }
            } else {
                kept.push(text);
            }
        }
        if !kept.is_empty() {
            texts = kept.into_iter().filter(|t| !t.is_empty()).collect();
            results.skipped_small_texts = skipped;
        }
    }
    let lang = block.source_lang.to_ascii_lowercase();
    let no_space = ["zh", "ja", "th"].iter().any(|part| lang.contains(part));
    results.text = texts.join(if no_space { "" } else { " " });
    results.texts = texts;
    Ok(())
}

fn write_f32(output: &Path, file: &str, data: &[f32]) -> Result<()> {
    fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(output.join(file))?
        .write_all(
            &data
                .iter()
                .flat_map(|v| v.to_le_bytes())
                .collect::<Vec<_>>(),
        )?;
    Ok(())
}

struct Detection {
    lines: Vec<Line>,
    input: Vec<f32>,
    input_shape: [usize; 4],
    probability: Vec<f32>,
    probability_shape: [usize; 4],
}
fn open_detector(
    dll: &Path,
    models: &Path,
    provider: ProviderPreference,
    profile_directory: Option<&Path>,
) -> Result<Session> {
    let model = artifact(models, "ppocr-v5-onnx/ch_PP-OCRv5_mobile_det.onnx")?;
    use sha2::{Digest, Sha256};
    let digest = format!("{:x}", Sha256::digest(fs::read(&model)?));
    ensure!(
        digest == "4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae",
        "unverified retained DB model hash"
    );
    ensure!(dll.is_file(), "missing ONNX DLL");
    ort::init_from(dll.to_string_lossy()).commit()?;
    let mut builder = session_builder_with_provider(provider, 4)?;
    if let Some(directory) = profile_directory {
        builder = builder.with_profiling(directory.join("paddle-detector"))?;
    }
    let session = builder.commit_from_file(model)?;
    ensure!(
        session.inputs.len() == 1 && session.outputs.len() == 1,
        "unsupported DB ONNX contract"
    );
    Ok(session)
}

fn detect(
    session: &mut Session,
    request: &Request,
    rgb: &[u8],
    job: &JobCancellation,
) -> Result<Detection> {
    job.check()?;
    let (h, w, input) =
        crate::paddle_det::preprocess(rgb, request.width as usize, request.height as usize)?;
    let tensor = Tensor::from_array(([1, 3, h, w], input.clone()))?;
    let outputs = job.run(session, ort::inputs![&tensor])?;
    let (shape, data) = outputs[0].try_extract_tensor::<f32>()?;
    validate_probability(shape, data.len(), h, w)?;
    let probability_shape = [1, 1, h, w];
    let (boxes, _scores) = crate::db_postprocess::boxes(
        data,
        probability_shape[3],
        probability_shape[2],
        request.width as usize,
        request.height as usize,
    )?;
    ensure!(boxes.len() <= MAX_LINES, "Paddle line count exceeds 128");
    Ok(Detection {
        lines: boxes
            .into_iter()
            .map(|p| Line::Quad(p.map(|p| p.map(f64::from))))
            .collect(),
        input,
        input_shape: [1, 3, h, w],
        probability: data.to_vec(),
        probability_shape,
    })
}

fn validate_probability(shape: &[i64], length: usize, h: usize, w: usize) -> Result<()> {
    ensure!(
        h > 0
            && w > 0
            && shape.len() == 4
            && shape[0] == 1
            && shape[1] == 1
            && usize::try_from(shape[2]).ok() == Some(h)
            && usize::try_from(shape[3]).ok() == Some(w)
            && h.checked_mul(w) == Some(length)
            && length
                .checked_mul(size_of::<f32>())
                .is_some_and(|bytes| bytes <= MAX_BYTES),
        "DB output shape/budget mismatch"
    );
    Ok(())
}

fn map_detections(block: &Block, detections: &[BlockResult]) -> BlockResult {
    let outer = block.xyxy.map(|v| v as f64);
    let mut selected: Vec<_> = detections
        .iter()
        .filter(|d| {
            let inner = d.xyxy.map(|v| v as f64);
            let fit = outer[0].min(outer[2]) <= inner[0]
                && outer[0].max(outer[2]) >= inner[2]
                && outer[1].min(outer[3]) <= inner[1]
                && outer[1].max(outer[3]) >= inner[3];
            let area = (inner[2] - inner[0]) * (inner[3] - inner[1]);
            let outer_area = (outer[2] - outer[0]) * (outer[3] - outer[1]);
            let intersection = (inner[2].min(outer[2]) - inner[0].max(outer[0])).max(0.)
                * (inner[3].min(outer[3]) - inner[1].max(outer[1])).max(0.);
            fit || (outer_area >= area && area > 0. && intersection / area >= 0.5)
        })
        .collect();
    let vertical = block.direction == "vertical";
    if !selected.is_empty() {
        let band = 0.5
            * median(
                &mut selected
                    .iter()
                    .map(|d| {
                        if vertical {
                            (d.xyxy[2] - d.xyxy[0]) as f64
                        } else {
                            (d.xyxy[3] - d.xyxy[1]) as f64
                        }
                    })
                    .collect::<Vec<_>>(),
            );
        let mut parent: Vec<_> = (0..selected.len()).collect();
        let root = |parent: &[usize], mut i: usize| {
            while parent[i] != i {
                i = parent[i];
            }
            i
        };
        for i in 0..selected.len() {
            for j in i + 1..selected.len() {
                let axis = if vertical { 0 } else { 1 };
                let a = (selected[i].xyxy[axis] + selected[i].xyxy[axis + 2]) as f64 / 2.;
                let b = (selected[j].xyxy[axis] + selected[j].xyxy[axis + 2]) as f64 / 2.;
                if (a - b).abs() <= band {
                    let ri = root(&parent, i);
                    let rj = root(&parent, j);
                    parent[rj] = ri;
                }
            }
        }
        let mut groups: BTreeMap<usize, Vec<&BlockResult>> = BTreeMap::new();
        for (i, d) in selected.iter().enumerate() {
            groups.entry(root(&parent, i)).or_default().push(d);
        }
        let mut groups: Vec<_> = groups.into_values().collect();
        for group in &mut groups {
            group.sort_by_key(|d| d.xyxy[if vertical { 1 } else { 0 }]);
        }
        groups.sort_by_key(|group| {
            let minimum = group
                .iter()
                .map(|d| d.xyxy[if vertical { 0 } else { 1 }])
                .min()
                .unwrap_or(0);
            if vertical { -minimum } else { minimum }
        });
        selected = groups.into_iter().flatten().collect();
    }
    let lang = block.source_lang.to_ascii_lowercase();
    let no_space = ["zh", "ja", "th"].iter().any(|s| lang.contains(s));
    BlockResult {
        block_id: block.block_id.clone(),
        xyxy: block.xyxy,
        text: selected
            .iter()
            .map(|d| d.text.as_str())
            .collect::<Vec<_>>()
            .join(if no_space { "" } else { " " }),
        texts: Vec::new(),
        skipped_small_texts: Vec::new(),
        lines: Vec::new(),
    }
}

pub(super) fn run(
    dll: &Path,
    models: &Path,
    request: &Request,
    rgb: &[u8],
    output: &Path,
) -> Result<()> {
    let supplied = request
        .blocks
        .iter()
        .any(|b| b.lines.as_ref().is_some_and(|v| !v.is_empty()));
    ensure!(
        supplied || request.lapack_dll.is_some(),
        "Paddle DB detection/contour/unclip/reading-order requires explicit pinned LAPACK DLL"
    );
    let mut engine = Engine::new(
        dll,
        models,
        &request.engine,
        request.lapack_dll.as_deref().map(Path::new),
        ProviderPreference::Cpu,
        None,
    )?;
    let response = engine.recognize(request, rgb, Some(output), &JobCancellation::new()?)?;
    crate::write_response(output, &response)
}

pub(super) struct Engine {
    session: Session,
    detector: Option<Session>,
    dictionary: Vec<String>,
    models: PathBuf,
    dll: PathBuf,
    route: String,
    lapack: Option<Lapack>,
    provider: ProviderPreference,
    profile_directory: Option<PathBuf>,
}
impl Engine {
    pub fn new(
        dll: &Path,
        models: &Path,
        engine: &str,
        lapack_dll: Option<&Path>,
        provider: ProviderPreference,
        profile_directory: Option<&Path>,
    ) -> Result<Self> {
        let selected = route(engine)?;
        let lapack = lapack_dll.map(Lapack::load).transpose()?;
        let model = artifact(models, selected.model)?;
        let dictionary = artifact(models, selected.dictionary)?;
        let (model_hash, dictionary_hash) = match engine {
            "paddle-ch" | "paddle-ja" => (
                "5435fd747c9e0efe15a96d0b378d5bd157e9492ed8fd80edf08f30d02fa24634",
                "b5f2bfe2bdd9448429e3e82b51c789775d9b42f2403d082b00662eb77e401c5d",
            ),
            "paddle-en" => (
                "c3461add59bb4323ecba96a492ab75e06dda42467c9e3d0c18db5d1d21924be8",
                "e025a66d31f327ba0c232e03f407ae8d105e1e709e7ccb3f408aa778c24e70d6",
            ),
            "paddle-ko" => (
                "cd6e2ea50f6943ca7271eb8c56a877a5a90720b7047fe9c41a2e541a25773c9b",
                "a88071c68c01707489baa79ebe0405b7beb5cca229f4fc94cc3ef992328802d7",
            ),
            "paddle-latin" => (
                "b20bd37c168a570f583afbc8cd7925603890efbcdc000a59e22c269d160b5f5a",
                "3c0a8a79b612653c25f765271714f71281e4e955962c153e272b7b8c1d2b13ff",
            ),
            "paddle-ru" => (
                "08705d6721849b1347d26187f15a5e362c431963a2a62bfff4feac578c489aab",
                "3e95f1581557162870cacdba5af91a4c6be2890710d395b0c3c7578e7ee5e6eb",
            ),
            _ => bail!("unsupported retained OCR route"),
        };
        use sha2::{Digest, Sha256};
        ensure!(
            format!("{:x}", Sha256::digest(fs::read(&model)?)) == model_hash,
            "unverified retained recognition model hash"
        );
        ensure!(
            format!("{:x}", Sha256::digest(fs::read(&dictionary)?)) == dictionary_hash,
            "unverified retained recognition dictionary hash"
        );
        ensure!(
            fs::metadata(&dictionary)?.len() <= 1024 * 1024,
            "Paddle dictionary exceeds 1 MiB"
        );
        let dictionary: Vec<String> = fs::read_to_string(dictionary)?
            .lines()
            .map(str::to_owned)
            .collect();
        ensure!(!dictionary.is_empty(), "empty Paddle dictionary");
        ensure!(dll.is_file(), "missing ONNX DLL");
        ort::init_from(dll.to_string_lossy()).commit()?;
        let mut builder = session_builder_with_provider(provider, selected.threads)?;
        if let Some(directory) = profile_directory {
            builder = builder.with_profiling(directory.join("paddle-recognition"))?;
        }
        let session = builder.commit_from_file(model)?;
        ensure!(
            session.inputs.len() == 1
                && session.inputs[0].name == "x"
                && session.outputs.len() == 1,
            "unsupported Paddle ONNX contract"
        );
        Ok(Self {
            session,
            detector: None,
            dictionary,
            models: models.to_owned(),
            dll: dll.to_owned(),
            route: engine.to_owned(),
            lapack,
            provider,
            profile_directory: profile_directory.map(Path::to_owned),
        })
    }
    pub fn end_profiling(&mut self) -> Result<Vec<PathBuf>> {
        let mut profiles = vec![self.session.end_profiling()?.into()];
        if let Some(detector) = &mut self.detector {
            profiles.push(detector.end_profiling()?.into());
        }
        Ok(profiles)
    }

    pub fn recognize(
        &mut self,
        request: &Request,
        rgb: &[u8],
        output: Option<&Path>,
        job: &JobCancellation,
    ) -> Result<Response> {
        let started = Instant::now();
        job.check()?;
        ensure!(
            request.engine == self.route,
            "OCR route differs from opened engine"
        );
        let supplied = request
            .blocks
            .iter()
            .any(|b| b.lines.as_ref().is_some_and(|v| !v.is_empty()));
        let lapack = self.lapack.as_ref();
        ensure!(
            supplied || lapack.is_some(),
            "Paddle DB detection/contour/unclip/reading-order requires explicit pinned LAPACK DLL"
        );
        let detection = if supplied {
            None
        } else {
            if self.detector.is_none() {
                self.detector = Some(open_detector(
                    &self.dll,
                    &self.models,
                    self.provider,
                    self.profile_directory.as_deref(),
                )?);
            }
            Some(detect(
                self.detector
                    .as_mut()
                    .ok_or_else(|| anyhow::anyhow!("missing DB session"))?,
                request,
                rgb,
                job,
            )?)
        };
        let detected_blocks: Vec<Block> = detection
            .as_ref()
            .map(|d| {
                d.lines
                    .iter()
                    .enumerate()
                    .map(|(i, line)| {
                        Ok(Block {
                            block_id: format!("detected-{i}"),
                            xyxy: box_from_line(line)?,
                            lines: Some(vec![line.clone()]),
                            direction: String::new(),
                            source_lang: String::new(),
                            script: String::new(),
                        })
                    })
                    .collect::<Result<Vec<_>>>()
            })
            .transpose()?
            .unwrap_or_default();
        let blocks = if supplied {
            &request.blocks
        } else {
            &detected_blocks
        };
        let mut results = Vec::new();
        let mut prepared = Vec::new();
        let mut input_bytes = 0;
        for (block_index, block) in blocks.iter().enumerate() {
            job.check()?;
            let rotate = rotate_vertical(block);
            let fallback = vec![Line::Rectangle(block.xyxy.map(|v| v as f64))];
            let lines = if python_trim(&block.direction).eq_ignore_ascii_case("vertical") && !rotate
            {
                &fallback
            } else {
                block
                    .lines
                    .as_ref()
                    .filter(|v| !v.is_empty())
                    .unwrap_or(&fallback)
            };
            let mut result = BlockResult {
                block_id: block.block_id.clone(),
                xyxy: block.xyxy,
                text: String::new(),
                texts: Vec::new(),
                skipped_small_texts: Vec::new(),
                lines: Vec::new(),
            };
            for (line_index, line) in lines.iter().enumerate() {
                job.check()?;
                if let Some(PreparedLine {
                    clipped,
                    width,
                    tensor,
                }) = prepare_line(rgb, request.width, request.height, line, rotate, lapack)?
                {
                    ensure!(prepared.len() < MAX_LINES, "Paddle line count exceeds 128");
                    input_bytes += tensor.len() * 4;
                    ensure!(
                        input_bytes <= MAX_BYTES,
                        "combined Paddle tensors exceed 64 MiB"
                    );
                    prepared.push(Prepared {
                        block: block_index,
                        line: result.lines.len(),
                        width,
                        tensor,
                    });
                    result.lines.push(LineResult {
                        line_index,
                        line: line.clone(),
                        clipped_xyxy: clipped,
                        rotated: match line {
                            Line::Rectangle(_) => rotate,
                            Line::Quad(points) => {
                                let (w, h) = crate::quad_crop::dimensions(
                                    points.map(|p| p.map(|v| v as f32)),
                                );
                                h as f64 / w as f64 >= 1.5
                            }
                        },
                        target_width: width,
                        text: String::new(),
                        confidence: 0.0,
                        preprocessing_file: format!("block-{block_index}-line-{line_index}.f32"),
                        logits_file: format!("block-{block_index}-line-{line_index}-logits.f32"),
                        logits_shape: [0, 0],
                    });
                }
            }
            results.push(result);
        }
        if let Some(output) = output {
            fs::create_dir(output)?;
        }
        let mut buckets: BTreeMap<usize, Vec<usize>> = BTreeMap::new();
        for (i, crop) in prepared.iter().enumerate() {
            buckets.entry(crop.width).or_default().push(i);
        }
        let dictionary = &self.dictionary;
        for (width, indices) in buckets {
            job.check()?;
            let size = 3 * 48 * width;
            // Match Python's whole width-bucket batch. Oversized buckets fail instead of silently changing kernels.
            // These pinned retained graphs downsample recognition width by eight.
            let predicted = indices.len() * width.div_ceil(8) * (dictionary.len() + 2) * 4;
            ensure!(
                predicted <= MAX_BYTES,
                "Paddle width bucket exceeds conservative output allocation guard"
            );
            let mut data = Vec::with_capacity(indices.len() * size);
            for &i in &indices {
                if let Some(output) = output {
                    write_f32(
                        output,
                        &results[prepared[i].block].lines[prepared[i].line].preprocessing_file,
                        &prepared[i].tensor,
                    )?;
                }
                data.extend_from_slice(&prepared[i].tensor);
            }
            let input = Tensor::from_array(([indices.len(), 3, 48, width], data))?;
            let outputs = job.run(&mut self.session, ort::inputs![&input])?;
            let (shape, logits) = outputs[0].try_extract_tensor::<f32>()?;
            ensure!(
                shape.len() == 3
                    && shape[0] == indices.len() as i64
                    && logits.len() * 4 <= MAX_BYTES,
                "Paddle output shape/budget mismatch"
            );
            let a = shape[1] as usize;
            let b = shape[2] as usize;
            for (batch, &index) in indices.iter().enumerate() {
                let original = &logits[batch * a * b..(batch + 1) * a * b];
                let mut transpose = Vec::new();
                let (frames, classes, data) = if a > b {
                    transpose.resize(a * b, 0.0);
                    for t in 0..b {
                        for c in 0..a {
                            transpose[t * a + c] = original[c * b + t];
                        }
                    }
                    (b, a, transpose.as_slice())
                } else {
                    (a, b, original)
                };
                ensure!(
                    frames <= width.div_ceil(8) && classes <= dictionary.len() + 2,
                    "retained recognition output exceeds verified stride/class contract"
                );
                let (text, confidence) = ctc(dictionary, data, frames, classes)?;
                let result = &mut results[prepared[index].block].lines[prepared[index].line];
                result.text = text;
                result.confidence = confidence;
                result.logits_shape = [frames, classes];
                if let Some(output) = output {
                    write_f32(output, &result.logits_file, data)?;
                }
            }
        }
        for (block, result) in blocks.iter().zip(&mut results) {
            if supplied {
                combine(block, result)?;
            } else {
                result.text = result
                    .lines
                    .first()
                    .map(|line| line.text.clone())
                    .unwrap_or_default();
            }
        }
        let detections = if supplied {
            Vec::new()
        } else {
            std::mem::take(&mut results)
        };
        if !supplied {
            results = request
                .blocks
                .iter()
                .map(|block| map_detections(block, &detections))
                .collect();
        }
        let detector = if let Some(d) = detection {
            if let Some(output) = output {
                write_f32(output, "det-input.f32", &d.input)?;
                write_f32(output, "det-output.f32", &d.probability)?;
            }
            Some(
                serde_json::json!({"input_shape":d.input_shape,"probability_shape":d.probability_shape,"preprocessing_file":"det-input.f32","probability_file":"det-output.f32","boxes":d.lines,"model":"ppocr-v5-onnx/ch_PP-OCRv5_mobile_det.onnx","sha256":"4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae"}),
            )
        } else {
            None
        };
        let response = Response {
            engine: request.engine.clone(),
            blocks: results,
            runtime_info: ort::info().to_owned(),
            inference_ms: started.elapsed().as_secs_f64() * 1000.0,
            lapack: lapack
                .as_ref()
                .map(|l| serde_json::to_value(&l.identity))
                .transpose()?,
            detector,
            detections,
        };
        job.check()?;
        Ok(response)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use anyhow::Context;
    #[test]
    fn db_probability_matches_prepared_wide_shape_and_checked_budget() -> Result<()> {
        validate_probability(&[1, 1, 960, 4800], 960 * 4800, 960, 4800)?;
        assert!(validate_probability(&[1, 1, 960, 4800], 1, 960, 4800).is_err());
        assert!(validate_probability(&[1, 1, 960, 4800], 960 * 4800, 4800, 960).is_err());
        assert!(validate_probability(&[1, 1, -1, 4800], 960 * 4800, 960, 4800).is_err());
        assert!(validate_probability(&[1, 1, 0, 0], 0, 0, 0).is_err());
        assert!(validate_probability(&[1, 1, 8192, 8192], 8192 * 8192, 8192, 8192).is_err());
        assert!(validate_probability(&[1, 1, 1, 1], usize::MAX, usize::MAX, 2).is_err());
        Ok(())
    }
    fn detected(id: &str, bounds: [i64; 4], text: &str) -> BlockResult {
        BlockResult {
            block_id: id.to_owned(),
            xyxy: bounds,
            text: text.to_owned(),
            texts: Vec::new(),
            skipped_small_texts: Vec::new(),
            lines: Vec::new(),
        }
    }
    #[test]
    fn no_lines_mapping_groups_transitive_rows_and_half_containment() {
        let block = Block {
            block_id: "stable".to_owned(),
            xyxy: [0, 0, 100, 100],
            lines: None,
            direction: String::new(),
            source_lang: "en".to_owned(),
            script: String::new(),
        };
        let detections = [
            detected("a", [40, 0, 60, 20], "B"),
            detected("b", [0, 8, 20, 28], "A"),
            detected("c", [70, 16, 90, 36], "C"),
            detected("d", [90, 70, 110, 90], "D"),
            detected("outside", [120, 0, 140, 20], "X"),
        ];
        assert_eq!(map_detections(&block, &detections).text, "A B C D");
    }
    #[test]
    fn no_lines_mapping_orders_vertical_columns_right_to_left() {
        let block = Block {
            block_id: "stable".to_owned(),
            xyxy: [0, 0, 100, 100],
            lines: None,
            direction: "vertical".to_owned(),
            source_lang: "ja".to_owned(),
            script: String::new(),
        };
        let detections = [
            detected("a", [5, 60, 25, 80], "D"),
            detected("b", [65, 30, 85, 50], "B"),
            detected("c", [65, 0, 85, 20], "A"),
            detected("d", [5, 30, 25, 50], "C"),
        ];
        assert_eq!(map_detections(&block, &detections).text, "ABCD");
    }
    #[test]
    fn ctc_blanks_repeats_spaces_and_control_tokens_match() -> Result<()> {
        let dictionary = vec!["A".to_owned(), "B".to_owned(), "\t".to_owned()];
        let mut data = vec![0.0; 7 * 5];
        for (t, c) in [1, 1, 0, 1, 4, 3, 2].into_iter().enumerate() {
            data[t * 5 + c] = 1.0;
        }
        assert_eq!(ctc(&dictionary, &data, 7, 5)?, ("AA B".to_owned(), 1.0));
        Ok(())
    }
    #[test]
    fn rectangle_coordinates_use_python_ties_even_and_quad_rejects() -> Result<()> {
        assert_eq!(
            box_from_line(&Line::Rectangle([0.5, 1.5, 2.5, 3.5]))?,
            [0, 2, 2, 4]
        );
        assert!(prepare_line(&[0; 12], 2, 2, &Line::Quad([[0.; 2]; 4]), false, None).is_err());
        Ok(())
    }
    #[test]
    fn crop_rotation_clips_and_preserves_bgr_normalization() -> Result<()> {
        let crop = prepare_line(
            &[10, 20, 30, 40, 50, 60],
            1,
            2,
            &Line::Rectangle([-1.0, -1.0, 2.0, 3.0]),
            true,
            None,
        )?
        .context("crop")?;
        assert_eq!(crop.clipped, [0, 0, 1, 2]);
        assert_eq!(crop.width, 320);
        // Independent installed Python/Pillow Lanczos golden includes edge overshoot.
        assert_eq!(crop.tensor[0], (22.0 / 255.0 - 0.5) / 0.5);
        assert_eq!(crop.tensor[48 * 320], (12.0 / 255.0 - 0.5) / 0.5);
        Ok(())
    }
}
