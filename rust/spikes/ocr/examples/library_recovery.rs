//! Development proof: owned library result parity, real cancellation, same-engine recovery.
use anyhow::{Context, Result, ensure};
use moxzk_ocr_spike::{Block, OcrEngine};
use moxzk_vision_spike::{Cancelled, JobCancellation, ProviderPreference};
use serde::Deserialize;
use std::{
    env, fs,
    path::Path,
    thread,
    time::{Duration, Instant},
};

#[derive(Deserialize)]
struct Request {
    #[serde(default = "manga")]
    engine: String,
    width: u32,
    height: u32,
    rgb_file: String,
    blocks: Vec<Block>,
    lapack_dll: Option<String>,
}
fn manga() -> String {
    "manga".to_owned()
}
fn semantic(value: &mut serde_json::Value) {
    match value {
        serde_json::Value::Object(map) => {
            for key in [
                "inference_ms",
                "preprocessing_file",
                "logits_file",
                "probability_file",
            ] {
                map.remove(key);
            }
            for v in map.values_mut() {
                semantic(v);
            }
        }
        serde_json::Value::Array(values) => {
            for v in values {
                semantic(v);
            }
        }
        _ => {}
    }
}
fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    ensure!(
        args.len() == 5,
        "usage: library_recovery DLL MODELS REQUEST EXPECTED_RESULT NEW_REPORT"
    );
    let report_path = Path::new(&args[4]);
    ensure!(!report_path.exists(), "report exists");
    let mut report = serde_json::json!({"passed":false,"scope":"OCR library owned result/cancellation/recovery"});
    let result = prove(&args, &mut report);
    if let Err(e) = &result {
        report["failure"] = format!("{e:#}").into();
    }
    fs::write(report_path, serde_json::to_vec_pretty(&report)?)?;
    result
}
fn prove(args: &[std::ffi::OsString], report: &mut serde_json::Value) -> Result<()> {
    let request_path = Path::new(&args[2]);
    let request: Request = serde_json::from_slice(&fs::read(request_path)?)?;
    let rgb = fs::read(
        request_path
            .parent()
            .context("request parent")?
            .join(&request.rgb_file),
    )?;
    let image = image::RgbImage::from_raw(request.width, request.height, rgb)
        .context("RGB length mismatch")?;
    let mut expected: serde_json::Value = serde_json::from_slice(&fs::read(Path::new(&args[3]))?)?;
    semantic(&mut expected);
    let mut engine = OcrEngine::open(
        Path::new(&args[0]),
        Path::new(&args[1]),
        &request.engine,
        request.lapack_dll.as_deref().map(Path::new),
        ProviderPreference::Cpu,
    )?;
    let job = JobCancellation::new()?;
    job.cancel()?;
    ensure!(
        matches!(engine.recognize(&image,&request.blocks,&job),Err(ref e) if e.downcast_ref::<Cancelled>().is_some()),
        "pre-cancel did not reject"
    );
    report["before_processing"] = true.into();
    let mut actual = serde_json::to_value(engine.recognize(
        &image,
        &request.blocks,
        &JobCancellation::new()?,
    )?)?;
    semantic(&mut actual);
    if actual != expected {
        report["initial_actual"] = actual.clone();
        report["initial_expected"] = expected.clone();
    }
    ensure!(
        actual == expected,
        "initial owned library result differs from independent oracle"
    );
    report["initial_exact"] = true.into();
    let mut records = vec![];
    for _ in 0..3 {
        let job = JobCancellation::new()?;
        let worker_job = job.clone();
        let image_copy = image.clone();
        let blocks = request.blocks.clone();
        let worker = thread::spawn(move || {
            let result = engine.recognize(&image_copy, &blocks, &worker_job);
            (engine, result)
        });
        let deadline = Instant::now() + Duration::from_secs(30);
        while !job.is_inferencing() && !worker.is_finished() && Instant::now() < deadline {
            thread::sleep(Duration::from_millis(1));
        }
        ensure!(job.is_inferencing(), "native OCR run was not observed");
        let started = Instant::now();
        job.cancel()?;
        let (returned, result) = worker
            .join()
            .map_err(|_| anyhow::anyhow!("OCR worker panicked"))?;
        engine = returned;
        let ms = started.elapsed().as_secs_f64() * 1000.0;
        let error = result
            .err()
            .context("cancelled OCR worker published a partial result")?;
        let message = format!("{error:#}");
        records.push(serde_json::json!({"request_to_worker_completion_ms":ms,"error":message}));
        report["cancellations"] = serde_json::to_value(&records)?;
        ensure!(
            error.downcast_ref::<Cancelled>().is_some() && message.contains("terminate"),
            "actual ORT termination error and typed cancellation required"
        );
        let mut actual = serde_json::to_value(engine.recognize(
            &image,
            &request.blocks,
            &JobCancellation::new()?,
        )?)?;
        semantic(&mut actual);
        ensure!(
            actual == expected,
            "same-engine recovery differs from exact oracle result"
        );
        report["exact_recoveries"] = records.len().into();
    }
    report["passed"] = true.into();
    Ok(())
}
