//! Development oracle entry point, never a shipping subprocess worker.
use anyhow::{Result, ensure};
use moxzk_pipeline_spike::detection;
use moxzk_vision_spike::{JobCancellation, images::VisionSession};
use std::{env, fs, path::Path};

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    ensure!(
        args.len() == 4,
        "usage: detect IMAGE BOX_FIXTURE_OR_DASH DLL MODEL"
    );
    let image = image::open(Path::new(&args[0]))?.to_rgb8();
    let mut raw_slices = vec![];
    let blocks = if args[1] == "-" {
        let mut session =
            VisionSession::open(Path::new(&args[2]), Path::new(&args[3]), "detector")?;
        for [start, end] in detection::slice_ranges(image.width(), image.height())? {
            let slice =
                image::imageops::crop_imm(&image, 0, start, image.width(), end - start).to_image();
            let result = session.process(
                &slice,
                None,
                moxzk_vision_spike::images::HDConfig::default(),
                &JobCancellation::new()?,
            )?;
            raw_slices.push(serde_json::json!({"bubble_boxes":result.report.bubble_boxes,"text_boxes":result.report.text_boxes}));
        }
        detection::detect_page(&mut session, &image, &JobCancellation::new()?)?
    } else {
        #[derive(serde::Deserialize)]
        struct Fixture {
            texts: Vec<[i32; 4]>,
            bubbles: Vec<[i32; 4]>,
        }
        let fixture: Fixture = serde_json::from_slice(&fs::read(Path::new(&args[1]))?)?;
        raw_slices.push(serde_json::json!({"merged_texts":detection::merge_slice_boxes(fixture.texts.clone(),image.height()),"merged_bubbles":detection::merge_slice_boxes(fixture.bubbles.clone(),image.height())}));
        detection::create_text_blocks(&image, &fixture.texts, &fixture.bubbles)?
    };
    println!(
        "{}",
        serde_json::to_string(
            &serde_json::json!({"blocks":blocks,"raw_slices":raw_slices,"slice_ranges":detection::slice_ranges(image.width(),image.height())?})
        )?
    );
    Ok(())
}
