//! Exercise cancellation of the real, job-contained Windows discovery process.
use anyhow::{Context, Result, ensure};
use std::{
    io::ErrorKind,
    time::{Duration, Instant},
};

fn main() -> Result<()> {
    let mut measurements = Vec::new();
    for _ in 0..3 {
        let started = Instant::now();
        let error = moxzk_oneocr_spike::runtime::discover_cancellable(|| {
            started.elapsed() >= Duration::from_millis(25)
        })
        .err()
        .context("discovery completed before cancellation was exercised")?;
        ensure!(
            error
                .downcast_ref::<std::io::Error>()
                .is_some_and(|error| error.kind() == ErrorKind::Interrupted),
            "unexpected discovery error: {error:#}"
        );
        let elapsed = started.elapsed().as_secs_f64() * 1000.0;
        ensure!(
            elapsed < 200.0,
            "discovery cancellation exceeded 200 ms: {elapsed}"
        );
        measurements.push(elapsed);
    }
    println!(
        "{}",
        serde_json::json!({"passed":true,"scope":"actual discovery cancellation and joined Windows job; this host only","elapsed_ms_including_25ms_request_delay":measurements})
    );
    Ok(())
}
