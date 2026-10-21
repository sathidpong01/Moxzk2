//! Local-artifact-only harness for the independent retained Python flow oracle.
use anyhow::{Context, Result, ensure};
use moxzk_pipeline_spike::{TextBlock, clean::clean_page};
use moxzk_vision_spike::{
    JobCancellation,
    images::{HDConfig, VisionSession},
};
use serde::Deserialize;
use std::{env, fs, path::PathBuf};

#[derive(Deserialize)]
struct Input {
    blocks: Vec<TextBlock>,
    config: HDConfig,
}

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    ensure!(
        args.len() == 4,
        "usage: clean_oracle ORT_DLL MODEL lama|aot DIRECTORY"
    );
    let directory = PathBuf::from(&args[3]);
    let kind = args[2].to_str().context("invalid engine")?;
    ensure!(matches!(kind, "lama" | "aot"), "expected cleaner");
    let names: Vec<String> = serde_json::from_slice(&fs::read(directory.join("cases.json"))?)?;
    let mut session =
        VisionSession::open(&PathBuf::from(&args[0]), &PathBuf::from(&args[1]), kind)?;
    for name in names {
        ensure!(
            !name.contains(['/', '\\']) && name != "..",
            "invalid fixture name"
        );
        let d = directory.join(name);
        let input: Input = serde_json::from_slice(&fs::read(d.join("input.json"))?)?;
        let image = image::open(d.join("image.png"))?.to_rgb8();
        let mask = image::open(d.join("mask.png"))?.to_luma8();
        let result = clean_page(
            &image,
            &mask,
            &input.blocks,
            &mut |image, mask, config, job| {
                session
                    .process(image, Some(mask), config, job)?
                    .image
                    .context("cleaner returned no RGB image")
            },
            input.config,
            &JobCancellation::new()?,
        )?;
        result.image.save(d.join("native-clean.png"))?;
        fs::write(
            d.join("native-stats.json"),
            serde_json::to_vec_pretty(&result.stats)?,
        )?;
        let bounds: Vec<_> = result.patches.iter().map(|p| p.bounds).collect();
        fs::write(d.join("native-patches.json"), serde_json::to_vec(&bounds)?)?;
        for (i, patch) in result.patches.iter().enumerate() {
            patch.image.save(d.join(format!("native-patch-{i}.png")))?;
        }
    }
    Ok(())
}
