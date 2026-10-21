use anyhow::{Context, Result};
use moxzk_pipeline_spike::{
    TextBlock,
    masks::{MaskOptions, block_mask, fast_bubble_cleanup, generate_mask},
};
use serde::Deserialize;
use std::{fs, path::PathBuf};
#[derive(Deserialize)]
struct Case {
    blocks: Vec<TextBlock>,
    padding: u32,
    require: bool,
    clip: bool,
}
fn main() -> Result<()> {
    let cancelled = &|| false;
    let args: Vec<_> = std::env::args_os().collect();
    let root = PathBuf::from(args.get(1).context("fixture directory required")?);
    let cases: Vec<String> = serde_json::from_slice(&fs::read(root.join("cases.json"))?)?;
    for name in cases {
        let dir = root.join(&name);
        let image = image::open(dir.join("image.png"))?.to_rgb8();
        let case: Case = serde_json::from_slice(&fs::read(dir.join("input.json"))?)?;
        let mut bounds = Vec::new();
        for (i, b) in case.blocks.iter().enumerate() {
            if let Some(entry) = block_mask(
                &image,
                b,
                MaskOptions {
                    padding: case.padding,
                    require_text_or_translation: case.require,
                    clip_to_bubble: case.clip,
                },
                cancelled,
            )? {
                entry.mask.save(dir.join(format!("native-block-{i}.png")))?;
                bounds.push(Some(entry.bounds));
            } else {
                bounds.push(None);
            }
        }
        fs::write(dir.join("native-bounds.json"), serde_json::to_vec(&bounds)?)?;
        let generated = generate_mask(&image, &case.blocks, case.padding, cancelled)?;
        generated.save(dir.join("native-mask.png"))?;
        let fast_mask = image::open(dir.join("fast-mask.png"))?.to_luma8();
        let fast = fast_bubble_cleanup(&image, &fast_mask, &case.blocks, cancelled)?;
        fast.image.save(dir.join("native-fast.png"))?;
        fast.residual_mask.save(dir.join("native-residual.png"))?;
        fs::write(
            dir.join("native-fast-count.json"),
            fast.cleaned_blocks.to_string(),
        )?;
    }
    Ok(())
}
