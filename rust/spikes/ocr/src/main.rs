//! Native OCR evidence CLI; implementation lives in the reusable library.
use anyhow::{Result, ensure};
use moxzk_ocr_spike::run;
use std::{env, path::Path};
fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    ensure!(
        args.len() == 4,
        "usage: moxzk-ocr-spike ONNX_DLL MANGA_MODEL_DIRECTORY RGB_REQUEST_JSON NEW_OUTPUT_DIRECTORY"
    );
    run(
        Path::new(&args[0]),
        Path::new(&args[1]),
        Path::new(&args[2]),
        Path::new(&args[3]),
    )
}
