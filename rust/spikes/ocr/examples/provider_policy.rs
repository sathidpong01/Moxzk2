//! Development evidence for actual OCR kernels and detector initialization order.
//! Profiling changes timing; these runs do not establish performance.
use anyhow::{Context, Result, ensure};
use moxzk_ocr_spike::{Block, OcrEngine};
use moxzk_vision_spike::{JobCancellation, ProviderPreference, open_session};
use serde::Deserialize;
use std::{collections::BTreeMap, env, fs, path::Path};

#[derive(Deserialize)]
struct Request {
    engine: String,
    width: u32,
    height: u32,
    rgb_file: String,
    blocks: Vec<Block>,
    lapack_dll: Option<String>,
}

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    ensure!(
        args.len() == 7,
        "usage: provider_policy DLL MODELS REQUEST NEW_OUTPUT DETECTOR_MODEL before|after cpu|cuda|directml"
    );
    let dll = Path::new(&args[0]);
    let output = Path::new(&args[3]);
    let order = args[5].to_str().context("initialization order")?;
    ensure!(
        matches!(order, "before" | "after"),
        "unknown initialization order"
    );
    let provider = match args[6].to_str().context("provider")? {
        "cpu" => ProviderPreference::Cpu,
        "cuda" => ProviderPreference::Cuda,
        "directml" => ProviderPreference::DirectMl,
        _ => anyhow::bail!("unknown provider"),
    };
    fs::create_dir(output)?;
    let request_path = Path::new(&args[2]);
    let request: Request = serde_json::from_slice(&fs::read(request_path)?)?;
    let rgb = fs::read(
        request_path
            .parent()
            .context("request parent")?
            .join(request.rgb_file),
    )?;
    let image = image::RgbImage::from_raw(request.width, request.height, rgb)
        .context("RGB length mismatch")?;
    let detector_model = Path::new(&args[4]);
    let mut detector = if order == "after" {
        Some(open_session(dll, detector_model)?)
    } else {
        None
    };
    let mut ocr = OcrEngine::open_with_profile(
        dll,
        Path::new(&args[1]),
        &request.engine,
        request.lapack_dll.as_deref().map(Path::new),
        provider,
        &output.join("profiles"),
    )?;
    if order == "before" {
        detector = Some(open_session(dll, detector_model)?);
    }
    let result = ocr.recognize(&image, &request.blocks, &JobCancellation::new()?)?;
    let profiles = ocr.end_profiling()?;
    let mut evidence = Vec::new();
    for path in profiles {
        let events: Vec<serde_json::Value> = serde_json::from_slice(&fs::read(&path)?)?;
        let mut kernels: BTreeMap<String, usize> = BTreeMap::new();
        for event in events {
            if event["name"]
                .as_str()
                .is_some_and(|name| name.ends_with("_kernel_time"))
                && let Some(provider) = event["args"]["provider"].as_str()
            {
                *kernels.entry(provider.to_owned()).or_default() += 1;
            }
        }
        ensure!(
            !kernels.is_empty(),
            "no actual OCR kernels in {}",
            path.display()
        );
        if provider == ProviderPreference::Cpu {
            ensure!(
                kernels.keys().all(|name| name == "CPUExecutionProvider"),
                "CPU OCR used another provider: {kernels:?}"
            );
        }
        evidence.push(serde_json::json!({"profile":path,"kernels":kernels}));
    }
    fs::write(
        output.join("result.json"),
        serde_json::to_vec_pretty(&result)?,
    )?;
    fs::write(
        output.join("evidence.json"),
        serde_json::to_vec_pretty(&serde_json::json!({
            "provider":provider,"ocr_opened_relative_to_detector":order,
            "profiles":evidence,"runtime_info":ort::info(),"performance_claim":false
        }))?,
    )?;
    drop(detector);
    Ok(())
}
