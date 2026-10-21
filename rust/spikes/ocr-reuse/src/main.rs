//! Isolated development probe; upstream geometry is not adopted by production OCR.
mod config;
#[path = "../../ocr/src/db_score.rs"]
mod db_score;
mod error;
#[path = "../../ocr/src/db_postprocess.rs"]
mod moxzk_db;
#[path = "../../ocr/src/native_lapack.rs"]
mod native_lapack;
#[path = "../../ocr/src/paddle_det.rs"]
mod paddle_det;
mod pure_crop;
#[path = "../../ocr/src/quad_crop.rs"]
mod quad_crop;
#[path = "../../vision/src/resample.rs"]
mod resample;
mod vision;
mod det {
    pub mod postprocess;
    pub mod preprocess;
}
type Quad = [[f32; 2]; 4];
use anyhow::{Context, Result, ensure};
use config::{RecImage, VisionBackend};
use ort::{
    session::{Session, builder::GraphOptimizationLevel},
    value::Tensor,
};
use serde::Deserialize;
use std::{env, fs, path::Path};
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    width: usize,
    height: usize,
    rgb_file: String,
    #[serde(default)]
    candidate: String,
    #[serde(default)]
    quads: Vec<Quad>,
    #[serde(default)]
    probability_file: Option<String>,
    #[serde(default)]
    probability_shape: Option<[usize; 2]>,
    #[serde(default)]
    model: Option<String>,
    #[serde(default)]
    score_boxes: Vec<Quad>,
    #[serde(default)]
    warp_inverse: Option<[[f64; 3]; 3]>,
    #[serde(default)]
    warp_shape: Option<[usize; 2]>,
    #[serde(default)]
    lapack_dll: Option<String>,
}
fn write_f32(path: &Path, values: &[f32]) -> Result<()> {
    fs::write(
        path,
        values
            .iter()
            .flat_map(|v| v.to_le_bytes())
            .collect::<Vec<_>>(),
    )?;
    Ok(())
}
fn run() -> Result<()> {
    let args: Vec<_> = env::args_os().collect();
    ensure!(
        args.len() == 4,
        "usage: probe ONNX_DLL REQUEST_JSON NEW_OUTPUT"
    );
    let request_path = Path::new(&args[2]);
    ensure!(
        fs::metadata(request_path)?.len() <= 65536,
        "request exceeds 64 KiB"
    );
    let request: Request = serde_json::from_slice(&fs::read(request_path)?)?;
    ensure!(
        request.candidate.is_empty()
            || request.candidate == "pure-onnx-crop"
            || request.candidate == "moxzk-quad",
        "unknown probe candidate"
    );
    ensure!(
        request.width > 0 && request.height > 0 && request.width <= 2048 && request.height <= 2048,
        "bounded probe dimensions required"
    );
    ensure!(request.quads.len() <= 16, "at most 16 probe quads");
    ensure!(
        request
            .quads
            .iter()
            .flatten()
            .flatten()
            .all(|v| v.is_finite() && v.abs() < 2048.),
        "invalid quad"
    );
    for quad in &request.quads {
        let distance = |a: [f32; 2], b: [f32; 2]| (a[0] - b[0]).hypot(a[1] - b[1]);
        ensure!(
            distance(quad[0], quad[1]).max(distance(quad[2], quad[3])) <= 2048.
                && distance(quad[0], quad[3]).max(distance(quad[1], quad[2])) <= 2048.,
            "quad exceeds probe crop guard"
        );
    }
    let root = request_path.parent().context("request parent")?;
    ensure!(
        Path::new(&request.rgb_file)
            .components()
            .all(|p| matches!(p, std::path::Component::Normal(_))),
        "relative RGB path required"
    );
    let rgb_path = root.join(&request.rgb_file);
    ensure!(
        fs::metadata(&rgb_path)?.len() == (request.width * request.height * 3) as u64,
        "RGB length mismatch"
    );
    let rgb = fs::read(rgb_path)?;
    let image = RecImage::from_rgb_u8(request.width, request.height, rgb)?;
    let output = Path::new(&args[3]);
    ensure!(!output.exists(), "new output required");
    fs::create_dir(output)?;
    let mut crops = Vec::new();
    for (i, quad) in request.quads.iter().enumerate() {
        let (crop_w, crop_h, pixels) = if request.candidate == "moxzk-quad" {
            let pixels = fs::read(root.join(&request.rgb_file))?;
            if let Some(rows) = request.warp_inverse {
                let [w, h] = request.warp_shape.context("warp_shape required")?;
                let matrix = nalgebra::Matrix3::from_row_slice(
                    &rows.into_iter().flatten().collect::<Vec<_>>(),
                );
                let pixels = quad_crop::warp(&pixels, request.width, request.height, w, h, matrix)?;
                quad_crop::orient(w, h, pixels)
            } else {
                if let Some(path) = &request.lapack_dll {
                    let lapack = native_lapack::Lapack::load(Path::new(path))?;
                    quad_crop::crop_using(&pixels, request.width, request.height, *quad, |a, b| {
                        lapack.inverse(a, b)
                    })?
                    .context("degenerate Moxzk quad")?
                } else {
                    quad_crop::crop(&pixels, request.width, request.height, *quad)?
                        .context("degenerate Moxzk quad")?
                }
            }
        } else if request.candidate == "pure-onnx-crop" {
            let mut pixels = image.as_bgr_cow().into_owned();
            for pixel in pixels.as_chunks_mut::<3>().0 {
                pixel.swap(0, 2);
            }
            let source =
                image::RgbImage::from_raw(request.width as u32, request.height as u32, pixels)
                    .context("RGB image")?;
            let points = quad.map(|p| (f64::from(p[0]), f64::from(p[1])));
            let crop =
                pure_crop::crop_quad(&source, &points).context("degenerate pure-onnx crop")?;
            (
                crop.width() as usize,
                crop.height() as usize,
                crop.into_raw(),
            )
        } else {
            let crop =
                vision::rotate_crop::rotate_crop_image(&image, *quad, VisionBackend::PureRust)?;
            let mut pixels = crop.as_bgr_cow().into_owned();
            for pixel in pixels.as_chunks_mut::<3>().0 {
                pixel.swap(0, 2);
            }
            (crop.width(), crop.height(), pixels)
        };
        let file = format!("crop-{i}.rgb");
        fs::write(output.join(&file), pixels)?;
        crops.push(serde_json::json!({"width":crop_w,"height":crop_h,"file":file}));
    }
    let probabilities = if let Some(model) = request.model {
        ensure!(
            fs::metadata(&model)?.len() <= 128 * 1024 * 1024,
            "model exceeds 128 MiB probe guard"
        );
        ensure!(
            request.width.max(request.height) as f64
                * (960.0 / request.width.min(request.height) as f64).max(1.0)
                <= 2016.,
            "det resize exceeds bounded probe dimensions"
        );
        let pre = det::preprocess::DetPreProcess {
            limit_side_len: 960,
            limit_type: "min".into(),
            ..Default::default()
        };
        let mut input = Vec::new();
        let mut scratch = det::preprocess::DetPreprocessScratch::default();
        let (h, w) = if request.candidate == "moxzk-quad" {
            let (h, w, prepared) = paddle_det::preprocess(
                &fs::read(root.join(&request.rgb_file))?,
                request.width,
                request.height,
            )?;
            input = prepared;
            (h, w)
        } else {
            pre.run_into_buffer_with_scratch(&image, &mut input, &mut scratch, None)?
        };
        ensure!(
            input.len() * 4 <= 64 * 1024 * 1024,
            "detector input exceeds buffer guard"
        );
        write_f32(&output.join("det-input.f32"), &input)?;
        ort::init_from(Path::new(&args[1]).to_string_lossy()).commit()?;
        let mut session = Session::builder()?
            .with_intra_threads(4)?
            .with_inter_threads(1)?
            .with_parallel_execution(false)?
            .with_optimization_level(GraphOptimizationLevel::Level3)?
            .commit_from_file(model)?;
        ensure!(
            session.inputs.len() == 1 && session.outputs.len() == 1,
            "one input/output model required"
        );
        let tensor = Tensor::from_array(([1, 3, h, w], input))?;
        let values = session.run(ort::inputs![tensor])?;
        let (shape, data) = values[0].try_extract_tensor::<f32>()?;
        ensure!(
            shape.len() == 4
                && shape[0] == 1
                && shape[1] == 1
                && data.len() * 4 <= 64 * 1024 * 1024,
            "unexpected DB shape"
        );
        write_f32(&output.join("det-output.f32"), data)?;
        Some((
            [shape[2] as usize, shape[3] as usize],
            data.to_vec(),
            [h, w],
        ))
    } else if let (Some(file), Some(shape)) = (request.probability_file, request.probability_shape)
    {
        ensure!(
            shape[0] > 0 && shape[1] > 0 && shape[0] <= 2048 && shape[1] <= 2048,
            "invalid map shape"
        );
        let file = root.join(file);
        ensure!(
            fs::metadata(&file)?.len() == (shape[0] * shape[1] * 4) as u64,
            "probability length mismatch"
        );
        let raw = fs::read(file)?;
        ensure!(
            raw.len() == shape[0] * shape[1] * 4,
            "probability length mismatch"
        );
        let data = raw
            .as_chunks::<4>()
            .0
            .iter()
            .map(|b| f32::from_le_bytes([b[0], b[1], b[2], b[3]]))
            .collect::<Vec<_>>();
        ensure!(data.iter().all(|v| v.is_finite()), "nonfinite map");
        Some((shape, data, [0, 0]))
    } else {
        None
    };
    let mut result = serde_json::json!({"crops":crops,"vision_backend":"pure_rust"});
    if let Some((shape, data, input_shape)) = probabilities {
        if request.candidate == "moxzk-quad" {
            let (boxes, scores) =
                moxzk_db::boxes(&data, shape[1], shape[0], request.width, request.height)?;
            result["moxzk_boxes"] = serde_json::to_value(boxes)?;
            result["moxzk_db_scores"] = serde_json::to_value(scores)?;
        }
        if !request.score_boxes.is_empty() {
            let scores = request
                .score_boxes
                .iter()
                .map(|q| db_score::score(&data, shape[1], shape[0], *q))
                .collect::<Result<Vec<_>>>()?;
            result["moxzk_scores"] = serde_json::to_value(scores)?;
        }
        let map = ndarray::ArrayView2::from_shape(shape, &data)?;
        let post = det::postprocess::DbPostProcess {
            unclip_ratio: 2.,
            use_dilation: false,
            ..Default::default()
        };
        let (boxes, scores) = post.run_view(map, request.width, request.height);
        result["boxes"] = serde_json::to_value(boxes)?;
        result["scores"] = serde_json::to_value(scores)?;
        result["det_input_shape"] = serde_json::to_value(input_shape)?;
        result["probability_shape"] = serde_json::to_value(shape)?;
    }
    fs::write(
        output.join("result.json"),
        serde_json::to_vec_pretty(&result)?,
    )?;
    Ok(())
}
fn main() -> Result<()> {
    run()
}
