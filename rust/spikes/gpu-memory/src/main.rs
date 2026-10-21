//! Development-only in-process DXGI observations; never a memory-budget acceptance test.
#![deny(unsafe_code)]
#[allow(unsafe_code)]
mod dxgi;

use anyhow::{Context, Result, ensure};
use moxzk_vision_spike::{
    JobCancellation, ProviderPreference,
    images::{HDConfig, HDStrategy, VisionSession},
};
use serde::Serialize;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeMap,
    env, fs,
    io::Read,
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, AtomicU8, Ordering},
    },
    thread,
    time::{Duration, Instant},
};

const INTERVAL: Duration = Duration::from_millis(20);
const SETTLE: Duration = Duration::from_millis(100);
const MAX_CYCLES: usize = 6000;
const PHASES: [&str; 5] = ["baseline", "open", "inference", "drop", "postdrop"];

#[derive(Serialize)]
struct Sample {
    timestamp_ms: f64,
    query_duration_ms: f64,
    phase: &'static str,
    phase_after: &'static str,
    luid: dxgi::Luid,
    node: u32,
    segment: &'static str,
    status: &'static str,
    memory: Option<dxgi::Memory>,
    error: Option<String>,
}

#[derive(Serialize)]
struct Cycle {
    timestamp_ms: f64,
    gap_ms: Option<f64>,
    missed_nominal_intervals: u64,
}

#[derive(Default, Serialize)]
struct Observations {
    enumeration_duration_ms: f64,
    descriptors: Vec<dxgi::Descriptor>,
    cycles: Vec<Cycle>,
    samples: Vec<Sample>,
    errors: Vec<String>,
}

fn missed_intervals(gap: Duration) -> u64 {
    (gap.as_nanos() / INTERVAL.as_nanos()).saturating_sub(1) as u64
}

fn sample_loop(clock: Instant, phase: Arc<AtomicU8>, stop: Arc<AtomicBool>) -> Observations {
    let enumeration_start = Instant::now();
    let (adapters, errors) = dxgi::enumerate();
    let mut observations = Observations {
        errors,
        enumeration_duration_ms: enumeration_start.elapsed().as_secs_f64() * 1000.,
        ..Observations::default()
    };
    let mut previous = None;
    while !stop.load(Ordering::Acquire) && observations.cycles.len() < MAX_CYCLES {
        let cycle = Instant::now();
        let gap = previous.map(|previous| cycle.duration_since(previous));
        observations.cycles.push(Cycle {
            timestamp_ms: clock.elapsed().as_secs_f64() * 1000.,
            gap_ms: gap.map(|gap| gap.as_secs_f64() * 1000.),
            missed_nominal_intervals: gap.map(missed_intervals).unwrap_or(0),
        });
        previous = Some(cycle);
        for adapter in &adapters {
            for local in [true, false] {
                let before = phase.load(Ordering::Acquire) as usize;
                let started = Instant::now();
                let result = adapter.query(local);
                let elapsed = started.elapsed();
                let after = phase.load(Ordering::Acquire) as usize;
                let (memory, error) = match result {
                    Ok(memory) => (Some(memory), None),
                    Err(error) => (None, Some(error)),
                };
                observations.samples.push(Sample {
                    timestamp_ms: started.duration_since(clock).as_secs_f64() * 1000.,
                    query_duration_ms: elapsed.as_secs_f64() * 1000.,
                    phase: PHASES[before],
                    phase_after: PHASES[after],
                    luid: adapter.descriptor.luid,
                    node: 0,
                    segment: if local { "local" } else { "non_local" },
                    status: if error.is_some() {
                        "BLOCKED"
                    } else {
                        "OBSERVED"
                    },
                    memory,
                    error,
                });
            }
        }
        thread::sleep(INTERVAL.saturating_sub(cycle.elapsed()));
    }
    if observations.cycles.len() == MAX_CYCLES {
        observations.errors.push("Sampling reached its 6000-cycle storage limit; observations may not cover the complete workload".into());
    }
    observations.descriptors = adapters
        .into_iter()
        .map(|adapter| adapter.descriptor)
        .collect();
    observations
}

fn transition(clock: Instant, phase: &AtomicU8, transitions: &mut Vec<Value>, value: u8) {
    phase.store(value, Ordering::Release);
    transitions.push(
        json!({"phase":PHASES[value as usize],"timestamp_ms":clock.elapsed().as_secs_f64()*1000.}),
    );
}

fn hash(path: &Path) -> Result<String> {
    let mut file = fs::File::open(path)?;
    let mut digest = Sha256::new();
    let mut buffer = [0u8; 32768];
    loop {
        let length = file.read(&mut buffer)?;
        if length == 0 {
            break;
        }
        digest.update(&buffer[..length]);
    }
    Ok(format!("{:x}", digest.finalize()))
}

fn profile(path: &Path, provider: &str) -> Result<Value> {
    let events: Vec<Value> = serde_json::from_slice(&fs::read(path)?)?;
    let mut kernels: BTreeMap<String, u64> = BTreeMap::new();
    for event in events {
        if event["cat"] == "Node"
            && event["name"]
                .as_str()
                .is_some_and(|name| name.ends_with("_kernel_time"))
        {
            let ep = event["args"]["provider"]
                .as_str()
                .filter(|ep| !ep.is_empty())
                .context("kernel event missing provider")?;
            *kernels.entry(ep.to_owned()).or_default() += 1;
        }
    }
    let expected = match provider {
        "cpu" => "CPUExecutionProvider",
        "cuda" => "CUDAExecutionProvider",
        _ => "DmlExecutionProvider",
    };
    let matching = kernels.get(expected).is_some_and(|count| *count > 0)
        && (provider != "cpu" || kernels.len() == 1);
    Ok(
        json!({"status":if matching {"OBSERVED"} else {"BLOCKED"},"path":path,"sha256":hash(path)?,"executed_kernel_events":kernels,"requested_provider_kernels_observed":matching}),
    )
}

fn run(args: &[std::ffi::OsString], output: &Path, report: &mut Value) -> Result<()> {
    let provider_name = args[5].to_str().context("provider must be UTF-8")?;
    let provider = match provider_name {
        "cpu" => ProviderPreference::Cpu,
        "cuda" => ProviderPreference::Cuda,
        "directml" => ProviderPreference::DirectMl,
        _ => anyhow::bail!("provider must be cpu, cuda or directml"),
    };
    report["requested_provider"] = provider_name.into();
    let inputs: Vec<PathBuf> = args[..4].iter().map(PathBuf::from).collect();
    let executable = env::current_exe()?;
    for path in inputs.iter().chain(std::iter::once(&executable)) {
        report["inputs"]
            .as_array_mut()
            .context("inputs array")?
            .push(json!({"path":path,"sha256_before":hash(path)?}));
    }
    let clock = Instant::now();
    let phase = Arc::new(AtomicU8::new(0));
    let stop = Arc::new(AtomicBool::new(false));
    let thread_phase = phase.clone();
    let thread_stop = stop.clone();
    let sampler = thread::Builder::new()
        .name("dxgi-observations".into())
        .spawn(move || sample_loop(clock, thread_phase, thread_stop))?;
    let mut transitions = vec![];
    transition(clock, &phase, &mut transitions, 0);
    thread::sleep(SETTLE);
    let operation = (|| -> Result<_> {
        transition(clock, &phase, &mut transitions, 1);
        let mut session = VisionSession::open_profiled_with_device(
            &inputs[0],
            &inputs[1],
            "lama",
            provider,
            &output.join("native-profile"),
        )?;
        thread::sleep(SETTLE);
        transition(clock, &phase, &mut transitions, 2);
        let inference = JobCancellation::new().and_then(|job| {
            session.process_file(
                &inputs[2],
                Some(&inputs[3]),
                HDConfig {
                    hd_strategy: HDStrategy::Original,
                    ..HDConfig::default()
                },
                &job,
            )
        });
        let profiling = session.end_profiling();
        match &profiling {
            Ok(path) => report["native_profile_path"] = serde_json::to_value(path)?,
            Err(error) => report["profiling_error"] = format!("{error:#}").into(),
        }
        transition(clock, &phase, &mut transitions, 3);
        drop(session);
        let image = inference?.image.context("LaMa produced no cleaned image")?;
        Ok((image, profiling?))
    })();
    transition(clock, &phase, &mut transitions, 4);
    thread::sleep(SETTLE);
    stop.store(true, Ordering::Release);
    let observations = sampler
        .join()
        .map_err(|_| anyhow::anyhow!("sampler thread panicked"))?;
    report["phase_transitions"] = serde_json::to_value(transitions)?;
    report["observations"] = serde_json::to_value(&observations)?;
    let mut phase_counts: BTreeMap<&str, usize> = PHASES.iter().map(|phase| (*phase, 0)).collect();
    for sample in &observations.samples {
        if sample.phase == sample.phase_after && sample.status == "OBSERVED" {
            *phase_counts.entry(sample.phase).or_default() += 1;
        }
    }
    report["successful_samples_by_phase"] = serde_json::to_value(&phase_counts)?;
    report["unsampled_phases"] = serde_json::to_value(
        phase_counts
            .iter()
            .filter_map(|(phase, count)| (*count == 0).then_some(phase))
            .collect::<Vec<_>>(),
    )?;
    if let Some(path) = report["native_profile_path"].as_str() {
        match profile(Path::new(path), provider_name) {
            Ok(evidence) => report["provider_execution"] = evidence,
            Err(error) => {
                report["provider_execution"] =
                    json!({"status":"BLOCKED","error":format!("{error:#}")})
            }
        }
    }
    for input in report["inputs"].as_array_mut().context("inputs array")? {
        let after = hash(Path::new(input["path"].as_str().context("input path")?))?;
        input["sha256_after"] = after.clone().into();
        ensure!(
            input["sha256_before"] == after,
            "input changed during probe"
        );
    }
    let (image, _) = operation?;
    image.save(output.join("cleaned.png"))?;
    report["status"] = if observations.errors.is_empty()
        && observations
            .samples
            .iter()
            .all(|sample| sample.status == "OBSERVED")
        && !observations.samples.is_empty()
        && report["provider_execution"]["status"] == "OBSERVED"
    {
        "OBSERVED"
    } else {
        "BLOCKED"
    }
    .into();
    Ok(())
}

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    ensure!(
        args.len() == 6,
        "usage: moxzk-gpu-memory-probe DLL MODEL IMAGE MASK NEW_BUILD_OUTPUT cpu|cuda|directml"
    );
    let root = Path::new(env!("CARGO_MANIFEST_DIR"))
        .ancestors()
        .nth(3)
        .context("repository root")?;
    let requested = PathBuf::from(&args[4]);
    let absolute = std::path::absolute(&requested)?;
    let parent = absolute.parent().context("output parent")?.canonicalize()?;
    ensure!(
        parent.starts_with(root.join("build").canonicalize()?),
        "output must be under ignored build"
    );
    let output = parent.join(absolute.file_name().context("output name")?);
    fs::create_dir(&output).context("output directory must be new")?;
    let mut report = json!({"status":"BLOCKED","scope":"In-process OS-reported DXGI usage/budget observations, all enumerated adapters, node zero", "pid":std::process::id(),"command":env::args_os().map(|arg|arg.to_string_lossy().into_owned()).collect::<Vec<_>>(),"inputs":[],"nominal_interval_ms":20,"settle_ms":100,"memory_acceptance":"NOT VERIFIED","physical_peak":"NOT MEASURED","leak_freedom":"NOT VERIFIED","provider_adapter_mapping":"NOT INFERRED"});
    report["memory_units"] = "bytes".into();
    report["sampling_limits"] = "Initial adapter inventory only, node zero; gaps can miss transient usage. LOCAL is not classified as dedicated VRAM. Descriptor capacities never substitute for usage. Profiling and sampling affect timing.".into();
    if let Err(error) = run(&args, &output, &mut report) {
        report["status"] = "FAIL".into();
        report["error"] = format!("{error:#}").into();
    }
    let exit_code = match report["status"].as_str() {
        Some("OBSERVED") => 0,
        Some("BLOCKED") => 2,
        _ => 1,
    };
    report["exit_code"] = exit_code.into();
    fs::write(
        output.join("observations.json"),
        serde_json::to_vec_pretty(&report)?,
    )?;
    println!(
        "{}: {}",
        report["status"],
        output.join("observations.json").display()
    );
    std::process::exit(exit_code);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn serialization_preserves_u64_luid_and_failure_without_zero_substitution() -> Result<()> {
        let sample = Sample {
            timestamp_ms: 0.,
            query_duration_ms: 1.,
            phase: "drop",
            phase_after: "postdrop",
            luid: dxgi::Luid {
                low: u32::MAX,
                high: -1,
            },
            node: 0,
            segment: "non_local",
            status: "BLOCKED",
            memory: None,
            error: Some("HRESULT failure".into()),
        };
        let value = serde_json::to_value(sample)?;
        ensure!(
            value["memory"].is_null()
                && value["luid"]["high"] == -1
                && value["phase"] != value["phase_after"],
            "failure or transition information lost"
        );
        let memory = serde_json::to_value(dxgi::Memory {
            budget: u64::MAX,
            current_usage: u64::MAX - 1,
            available_for_reservation: 7,
            current_reservation: 3,
        })?;
        ensure!(
            memory["budget"].as_u64() == Some(u64::MAX)
                && memory["current_usage"].as_u64() == Some(u64::MAX - 1),
            "byte counts truncated"
        );
        Ok(())
    }

    #[test]
    fn missed_interval_accounting_exposes_long_query_gaps() {
        assert_eq!(missed_intervals(Duration::from_millis(20)), 0);
        assert_eq!(missed_intervals(Duration::from_millis(65)), 2);
    }
}
