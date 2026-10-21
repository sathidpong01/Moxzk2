//! Keep Snipping Tool's distinct ONNX Runtime inside the owned native worker.
use anyhow::{Context, Result, bail, ensure};
use image::RgbImage;
use moxzk_ocr_spike::Block;
use moxzk_oneocr_spike::process::{Outcome, Worker};
use serde::Deserialize;
use std::{
    ffi::OsStr,
    fs,
    path::Path,
    sync::atomic::{AtomicBool, Ordering},
    time::Duration,
};

pub struct BlockResult {
    pub block_id: String,
    pub xyxy: [i64; 4],
    pub text: String,
}

#[derive(Deserialize)]
struct Response {
    texts: Vec<String>,
}

pub fn recognize(
    helper: &Path,
    image: &RgbImage,
    blocks: &[Block],
    cancelled: &AtomicBool,
) -> Result<Vec<BlockResult>> {
    ensure!(
        helper.is_file(),
        "native OneOCR worker is missing beside the application"
    );
    ensure!(
        image.as_raw().len() <= 64 * 1024 * 1024 && blocks.len() <= 128,
        "OneOCR request exceeds image/region limits"
    );
    let runtime =
        moxzk_oneocr_spike::runtime::discover_cancellable(|| cancelled.load(Ordering::Acquire))
            .map_err(|error| {
                if error
                    .downcast_ref::<std::io::Error>()
                    .is_some_and(|error| error.kind() == std::io::ErrorKind::Interrupted)
                {
                    anyhow::Error::from(moxzk_vision_spike::Cancelled)
                } else {
                    error
                }
            })?;
    if cancelled.load(Ordering::Acquire) {
        return Err(moxzk_vision_spike::Cancelled.into());
    }
    let directory = tempfile::Builder::new()
        .prefix("moxzk-oneocr-job-")
        .tempdir()?;
    let request = directory.path().join("request.json");
    let output = directory.path().join("result.json");
    fs::write(directory.path().join("image.rgb"), image.as_raw())?;
    fs::write(
        &request,
        serde_json::to_vec(&serde_json::json!({
            "width":image.width(),"height":image.height(),"rgb_file":"image.rgb",
            "boxes":blocks.iter().map(|block| block.xyxy).collect::<Vec<_>>()
        }))?,
    )?;
    let child = Worker::start(
        helper,
        &[
            OsStr::new("--worker"),
            runtime.directory.as_os_str(),
            request.as_os_str(),
            output.as_os_str(),
        ],
    )?;
    match child.wait(Duration::from_secs(120), || {
        cancelled.load(Ordering::Acquire)
    })? {
        Outcome::Completed => {}
        Outcome::Failed(code) => bail!("native OneOCR worker exited: 0x{code:08x}"),
        Outcome::Cancelled => return Err(moxzk_vision_spike::Cancelled.into()),
        Outcome::TimedOut => bail!("OneOCR timed out; native worker terminated"),
    }
    if cancelled.load(Ordering::Acquire) {
        return Err(moxzk_vision_spike::Cancelled.into());
    }
    ensure!(
        fs::metadata(&output)
            .context("OneOCR worker produced no result")?
            .len()
            <= 8 * 1024 * 1024,
        "OneOCR result exceeds 8 MiB"
    );
    let response: Response = serde_json::from_slice(&fs::read(&output)?)?;
    map_results(blocks, response)
}

fn map_results(blocks: &[Block], response: Response) -> Result<Vec<BlockResult>> {
    ensure!(
        response.texts.len() == blocks.len(),
        "OneOCR result count differs from requested regions"
    );
    Ok(blocks
        .iter()
        .zip(response.texts)
        .map(|(block, text)| BlockResult {
            block_id: block.block_id.clone(),
            xyxy: block.xyxy,
            text,
        })
        .collect())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn result_preserves_request_identity_order_geometry_and_unicode() -> Result<()> {
        let blocks = vec![Block {
            block_id: "block-7".into(),
            xyxy: [1, 2, 31, 42],
            lines: None,
            direction: "horizontal".into(),
            source_lang: "Thai".into(),
            script: "thai".into(),
        }];
        let result = map_results(
            &blocks,
            Response {
                texts: vec!["สวัสดี <tag>& 😀".into()],
            },
        )?;
        assert_eq!(result[0].block_id, "block-7");
        assert_eq!(result[0].xyxy, [1, 2, 31, 42]);
        assert_eq!(result[0].text, "สวัสดี <tag>& 😀");
        assert!(map_results(&blocks, Response { texts: vec![] }).is_err());
        Ok(())
    }
}
