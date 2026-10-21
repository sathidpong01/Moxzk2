//! Native vision evidence CLI.
use anyhow::{Result, ensure};
use moxzk_vision_spike::{images, run};
use std::{env, path::Path};

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    if args.first().is_some_and(|arg| arg == "resize") {
        ensure!(
            args.len() == 6,
            "usage: moxzk-vision-spike resize IMAGE WIDTH HEIGHT FILTER NEW_PNG"
        );
        return images::resize_file(
            Path::new(&args[1]),
            args[2].to_string_lossy().parse()?,
            args[3].to_string_lossy().parse()?,
            &args[4].to_string_lossy(),
            Path::new(&args[5]),
        );
    }
    if args.first().is_some_and(|arg| arg == "image") {
        ensure!(
            args.len() == 7 || args.len() == 8,
            "usage: moxzk-vision-spike image ORT_DLL MODEL KIND IMAGE MASK_OR_DASH NEW_OUTPUT_DIRECTORY [HD_CONFIG_JSON]"
        );
        return images::run_image(
            Path::new(&args[1]),
            Path::new(&args[2]),
            &args[3].to_string_lossy(),
            Path::new(&args[4]),
            Path::new(&args[5]),
            Path::new(&args[6]),
            args.get(7).map(Path::new),
        );
    }
    if args.first().is_some_and(|arg| arg == "probe-device") {
        ensure!(
            args.len() == 3,
            "usage: moxzk-vision-spike probe-device ORT_DLL MODEL"
        );
        return moxzk_vision_spike::probe_device(Path::new(&args[1]), Path::new(&args[2]));
    }
    ensure!(
        args.len() == 4,
        "usage: moxzk-vision-spike ORT_DLL MODEL MANIFEST NEW_OUTPUT_DIRECTORY"
    );
    run(
        Path::new(&args[0]),
        Path::new(&args[1]),
        Path::new(&args[2]),
        Path::new(&args[3]),
    )
}
