//! Development-only native cancellation and exact recovery proof; no downloads.
use anyhow::{Context, Result, ensure};
use image::{GrayImage, Luma, Rgb, RgbImage};
use moxzk_vision_spike::{
    Cancelled, JobCancellation, ProviderPreference,
    images::{HDConfig, HDStrategy, VisionSession},
};
use std::{
    collections::BTreeMap,
    env, fs,
    path::Path,
    thread,
    time::{Duration, Instant},
};

const CANCELLATION_LIMIT_MS: u64 = 200;

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    ensure!(
        matches!(args.len(), 6 | 7),
        "usage: cancel_recovery DLL LAMA_MODEL IMAGE MASK EXPECTED_CLEANED NEW_REPORT [cpu|cuda|directml|auto|strict_cuda|strict_directml]"
    );
    let provider_name = args
        .get(6)
        .map(|value| value.to_str().context("provider must be UTF-8"))
        .transpose()?
        .unwrap_or("cpu");
    let provider = match provider_name {
        "cpu" => ProviderPreference::Cpu,
        "cuda" => ProviderPreference::Cuda,
        "directml" => ProviderPreference::DirectMl,
        "auto" => ProviderPreference::Auto,
        "strict_cuda" => ProviderPreference::StrictCuda,
        "strict_directml" => ProviderPreference::StrictDirectMl,
        _ => anyhow::bail!("unsupported provider: {provider_name}"),
    };
    let report_path = Path::new(&args[5]);
    ensure!(!report_path.exists(), "report already exists");
    let mut report = serde_json::json!({
        "scope": "native LaMa cancellation and same-session exact recovery",
        "requested_provider": provider_name,
        "execution_provider_evidence": {"status":"NOT RUN"},
        "request_to_worker_completion_limit_ms_exclusive": CANCELLATION_LIMIT_MS,
        "passed": false
    });
    let result = prove(&args, provider, &mut report);
    if let Err(error) = &result {
        report["failure"] = format!("{error:#}").into();
    }
    fs::write(report_path, serde_json::to_vec_pretty(&report)?)?;
    result
}

fn prove(
    args: &[std::ffi::OsString],
    provider: ProviderPreference,
    report: &mut serde_json::Value,
) -> Result<()> {
    let profile_directory = Path::new(&args[5]).with_extension("profile");
    fs::create_dir(&profile_directory).context("profile directory must be new")?;
    report["profile_directory"] = serde_json::to_value(&profile_directory)?;
    let mut session = VisionSession::open_profiled_with_device(
        Path::new(&args[0]),
        Path::new(&args[1]),
        "lama",
        provider,
        &profile_directory.join("session"),
    )?;
    report["runtime_info"] = ort::info().into();
    let operation = prove_session(args, &mut session, report);
    let profiling = (|| -> Result<()> {
        let path = session.end_profiling()?;
        report["execution_provider_evidence"] = serde_json::json!({"status":"FAIL","path":path});
        let events = serde_json::from_slice(&fs::read(&path)?)?;
        let kernels = executed_kernels(events)?;
        report["execution_provider_evidence"]["kernel_events"] = serde_json::to_value(&kernels)?;
        validate_execution(provider, &kernels)?;
        report["execution_provider_evidence"]["status"] = "PASS".into();
        Ok(())
    })();
    if let Err(error) = &profiling {
        report["execution_provider_evidence"]["status"] = "FAIL".into();
        report["execution_provider_evidence"]["error"] = format!("{error:#}").into();
    }
    operation?;
    profiling?;
    report["passed"] = true.into();
    Ok(())
}

fn executed_kernels(events: Vec<serde_json::Value>) -> Result<BTreeMap<String, usize>> {
    let mut kernels = BTreeMap::new();
    for event in events {
        if event["cat"] == "Node"
            && event["name"]
                .as_str()
                .is_some_and(|name| name.ends_with("_kernel_time"))
        {
            let provider = event["args"]["provider"]
                .as_str()
                .filter(|provider| !provider.is_empty())
                .context("kernel event missing provider")?;
            *kernels.entry(provider.to_owned()).or_default() += 1;
        }
    }
    ensure!(!kernels.is_empty(), "profile contains no executed kernels");
    Ok(kernels)
}

fn validate_execution(
    provider: ProviderPreference,
    kernels: &BTreeMap<String, usize>,
) -> Result<()> {
    let expected = match provider {
        ProviderPreference::Cpu => Some("CPUExecutionProvider"),
        ProviderPreference::Cuda | ProviderPreference::StrictCuda => Some("CUDAExecutionProvider"),
        ProviderPreference::DirectMl | ProviderPreference::StrictDirectMl => {
            Some("DmlExecutionProvider")
        }
        ProviderPreference::Auto => None,
    };
    ensure!(!kernels.is_empty(), "profile contains no executed kernels");
    if let Some(expected) = expected {
        ensure!(
            kernels.get(expected).is_some_and(|count| *count > 0),
            "requested provider executed no kernels: {expected}"
        );
        if matches!(
            provider,
            ProviderPreference::Cpu
                | ProviderPreference::StrictCuda
                | ProviderPreference::StrictDirectMl
        ) {
            ensure!(
                kernels.len() == 1,
                "strict provider executed other kernels: {kernels:?}"
            );
        }
    }
    Ok(())
}

fn prove_session(
    args: &[std::ffi::OsString],
    session: &mut VisionSession,
    report: &mut serde_json::Value,
) -> Result<()> {
    let original = HDConfig {
        hd_strategy: HDStrategy::Original,
        ..HDConfig::default()
    };
    let cancelled = JobCancellation::new()?;
    cancelled.cancel()?;
    let before_read = session.process_file(
        Path::new("missing-cancelled-image.png"),
        None,
        original,
        &cancelled,
    );
    ensure!(
        matches!(before_read, Err(ref e) if e.downcast_ref::<Cancelled>().is_some()),
        "cancel-before-read was not observed"
    );
    report["before_read"] = true.into();
    let mut timings = vec![];
    for _ in 0..3 {
        let job = JobCancellation::new()?;
        let worker_job = job.clone();
        let (result, elapsed) = thread::scope(|scope| -> Result<_> {
            let worker = scope.spawn(|| {
                let source =
                    RgbImage::from_fn(512, 512, |x, y| Rgb([(x % 256) as u8, (y % 256) as u8, 97]));
                let mask = GrayImage::from_pixel(512, 512, Luma([255]));
                session.process(&source, Some(&mask), original, &worker_job)
            });
            let deadline = Instant::now() + Duration::from_secs(30);
            while !job.is_inferencing() && !worker.is_finished() && Instant::now() < deadline {
                thread::sleep(Duration::from_millis(1));
            }
            ensure!(
                job.is_inferencing(),
                "worker did not enter inference before cancellation"
            );
            thread::sleep(Duration::from_millis(10));
            ensure!(
                job.is_inferencing(),
                "native inference finished before request"
            );
            let requested = Instant::now();
            job.cancel()?;
            let result = worker
                .join()
                .map_err(|_| anyhow::anyhow!("worker panicked"))?;
            let elapsed = requested.elapsed();
            Ok((result, elapsed))
        })?;
        let error = result
            .err()
            .context("cancelled worker published a result")?;
        let message = format!("{error:#}");
        timings.push(serde_json::json!({
            "request_to_worker_completion_ms": elapsed.as_secs_f64() * 1000.0,
            "error": message
        }));
        report["cancellations"] = serde_json::to_value(&timings)?;
        ensure!(
            error.downcast_ref::<Cancelled>().is_some() && message.contains("terminate"),
            "expected actual ORT termination error"
        );
        ensure!(
            elapsed < Duration::from_millis(CANCELLATION_LIMIT_MS),
            "cancellation completion took {:.3}ms; required <{CANCELLATION_LIMIT_MS}ms",
            elapsed.as_secs_f64() * 1000.0
        );
        let recovered = session.process_file(
            Path::new(&args[2]),
            Some(Path::new(&args[3])),
            original,
            &JobCancellation::new()?,
        )?;
        let expected = image::open(Path::new(&args[4]))?.to_rgb8();
        ensure!(
            recovered.image.context("missing recovered image")? == expected,
            "same-session recovery pixels differ from supplied external reference"
        );
        report["exact_recoveries"] = timings.len().into();
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn execution_requires_actual_matching_kernels_and_preserves_fallback_policy() -> Result<()> {
        let cpu = executed_kernels(vec![
            serde_json::json!({"cat":"Node","name":"n_kernel_time","args":{"provider":"CPUExecutionProvider"}}),
        ])?;
        validate_execution(ProviderPreference::Cpu, &cpu)?;
        assert!(validate_execution(ProviderPreference::DirectMl, &cpu).is_err());
        assert!(
            executed_kernels(vec![
                serde_json::json!({"cat":"Session","name":"DmlExecutionProvider"})
            ])
            .is_err()
        );
        assert!(
            executed_kernels(vec![
                serde_json::json!({"cat":"Node","name":"n_kernel_time","args":{}})
            ])
            .is_err()
        );
        let mut mixed = cpu;
        mixed.insert("DmlExecutionProvider".into(), 2);
        validate_execution(ProviderPreference::DirectMl, &mixed)?;
        assert!(validate_execution(ProviderPreference::StrictDirectMl, &mixed).is_err());
        assert!(validate_execution(ProviderPreference::Cpu, &mixed).is_err());
        Ok(())
    }
}
