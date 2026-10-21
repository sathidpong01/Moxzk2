use anyhow::{Result, ensure};
use image::{Rgb, RgbImage};
use moxzk_pipeline_spike::{
    TextBlock,
    masks::{fast_bubble_cleanup, generate_mask},
};
use moxzk_vision_spike::Cancelled;
use std::{
    sync::{
        atomic::{AtomicBool, AtomicUsize, Ordering},
        mpsc,
    },
    thread,
    time::{Duration, Instant},
};

fn cancel_during<T: Send>(work: impl FnOnce(&dyn Fn() -> bool) -> Result<T> + Send) -> Result<f64> {
    let stop = AtomicBool::new(false);
    let checkpoints = AtomicUsize::new(0);
    let (started_tx, started_rx) = mpsc::channel();
    thread::scope(|scope| -> Result<f64> {
        let worker = scope.spawn(|| {
            work(&|| {
                if checkpoints.fetch_add(1, Ordering::AcqRel) == 127 {
                    let _ = started_tx.send(());
                }
                stop.load(Ordering::Acquire)
            })
        });
        started_rx.recv_timeout(Duration::from_secs(10))?;
        let requested = Instant::now();
        stop.store(true, Ordering::Release);
        let result = worker
            .join()
            .map_err(|_| anyhow::anyhow!("CPU worker panicked"))?;
        let elapsed = requested.elapsed().as_secs_f64() * 1000.0;
        match result {
            Err(error) => ensure!(error.is::<Cancelled>(), "wrong cancellation error: {error}"),
            Ok(_) => anyhow::bail!("cancelled CPU worker returned a partial result"),
        };
        ensure!(
            elapsed < 1000.0,
            "CPU acknowledgement exceeded one second: {elapsed}ms"
        );
        ensure!(
            checkpoints.load(Ordering::Acquire) >= 128,
            "work did not reach cancellation checkpoint"
        );
        Ok(elapsed)
    })
}
fn main() -> Result<()> {
    let image = RgbImage::from_fn(1024, 1024, |x, y| {
        if (300..700).contains(&x) && (400..430).contains(&y) {
            Rgb([20, 20, 20])
        } else {
            Rgb([240, 240, 240])
        }
    });
    let block = TextBlock {
        xyxy: [280, 380, 720, 450],
        bubble_xyxy: Some([40, 40, 980, 980]),
        text_class: "text_bubble".into(),
        font_color: None,
        text: "test".into(),
        translation: String::new(),
    };
    let blocks = [block];
    let immutable = image.clone();
    let mask = generate_mask(&image, &blocks, 5, &|| false)?;
    ensure!(mask.pixels().any(|p| p[0] > 0), "empty recovery fixture");
    let baseline = fast_bubble_cleanup(&image, &mask, &blocks, &|| false)?;
    let mask_immutable = mask.clone();
    let generate_ms = cancel_during(|cancelled| generate_mask(&image, &blocks, 5, cancelled))?;
    let fast_ms =
        cancel_during(|cancelled| fast_bubble_cleanup(&image, &mask, &blocks, cancelled))?;
    ensure!(
        image == immutable && mask == mask_immutable,
        "cancelled worker changed its input"
    );
    ensure!(
        generate_mask(&image, &blocks, 5, &|| false)? == mask,
        "mask recovery changed bytes"
    );
    let recovered = fast_bubble_cleanup(&image, &mask, &blocks, &|| false)?;
    ensure!(
        recovered.image == baseline.image
            && recovered.residual_mask == baseline.residual_mask
            && recovered.cleaned_blocks == baseline.cleaned_blocks,
        "fast recovery changed output"
    );
    println!(
        "{}",
        serde_json::json!({"generate_ack_ms":generate_ms,"fast_ack_ms":fast_ms,"observed_cpu_checkpoints_before_request":128,"typed_cancelled":true,"immutable_inputs":true,"mask_recovery_exact":true,"fast_recovery_exact":true,"cleaned_blocks":baseline.cleaned_blocks})
    );
    Ok(())
}
