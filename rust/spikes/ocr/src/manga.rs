use anyhow::{Context, Result, ensure};
use ort::{
    session::Session,
    value::{DynValue, Tensor},
};
use std::{
    fs,
    path::{Path, PathBuf},
};

const SIDE: usize = 224;
const CACHE_LEN: usize = 256;
const CHANNELS: usize = 4 * 4 * 64;
const CACHE_SHAPE: [usize; 5] = [4, 1, 4, CACHE_LEN, 64];

pub(super) fn preprocess(rgb: &[u8], width: u32, height: u32) -> Result<Vec<f32>> {
    ensure!(
        width > 0
            && height > 0
            && width <= 16384
            && height <= 16384
            && rgb.len() as u64 == u64::from(width) * u64::from(height) * 3,
        "invalid RGB crop"
    );
    let scale = (SIDE as f64 / f64::from(width)).min(SIDE as f64 / f64::from(height));
    let dw = (f64::from(width) * scale) as u32;
    let dh = (f64::from(height) * scale) as u32;
    let dw = dw.max(1);
    let dh = dh.max(1);
    let resized = crate::resample::resize(
        rgb,
        (width, height),
        (dw, dh),
        3,
        crate::resample::Filter::Bilinear,
    )?;
    let mut chw = vec![1.0; 3 * SIDE * SIDE];
    let ox = (SIDE - dw as usize) / 2;
    let oy = (SIDE - dh as usize) / 2;
    for y in 0..dh as usize {
        for x in 0..dw as usize {
            for c in 0..3 {
                chw[c * SIDE * SIDE + (y + oy) * SIDE + x + ox] =
                    f32::from(resized[(y * dw as usize + x) * 3 + c]) / 255.0;
            }
        }
    }
    Ok(chw)
}

fn session(
    model: &Path,
    provider: moxzk_vision_spike::ProviderPreference,
    profile_prefix: Option<&Path>,
) -> Result<Session> {
    ensure!(model.is_file(), "missing local model: {}", model.display());
    let mut builder = moxzk_vision_spike::session_builder_with_provider(provider, 1)?;
    if let Some(prefix) = profile_prefix {
        builder = builder.with_profiling(prefix)?;
    }
    Ok(builder.commit_from_file(model)?)
}

fn argmax(value: &DynValue, vocab: usize) -> Result<i64> {
    let (shape, values) = value.try_extract_tensor::<f32>()?;
    ensure!(
        shape[..] == [1, 9415] && vocab <= values.len(),
        "unexpected logits shape/vocabulary"
    );
    ensure!(values.iter().all(|v| v.is_finite()), "non-finite logits");
    let mut best = 0;
    for i in 1..vocab {
        if values[i] > values[best] {
            best = i;
        }
    }
    Ok(best as i64)
}

fn update_cache(cache: &mut Tensor<f32>, slice: &DynValue, position: usize) -> Result<()> {
    let (shape, data) = slice.try_extract_tensor::<f32>()?;
    ensure!(
        shape[..] == [4, 1, 4, 1, 64] && data.iter().all(|v| v.is_finite()),
        "invalid decoder cache slice"
    );
    ensure!(position < CACHE_LEN, "cache position exceeds bound");
    let (_, values) = cache.try_extract_tensor_mut::<f32>()?;
    for head in 0..16 {
        values[(head * CACHE_LEN + position) * 64..(head * CACHE_LEN + position + 1) * 64]
            .copy_from_slice(&data[head * 64..(head + 1) * 64]);
    }
    Ok(())
}

pub(super) struct Recognition {
    pub text: String,
    pub token_ids: Vec<i64>,
    pub ended: bool,
}
pub(super) struct Engine {
    encoder: Session,
    init: Session,
    step: Session,
    vocab: Vec<String>,
}
impl Engine {
    pub fn new(
        dll: &Path,
        models: &Path,
        provider: moxzk_vision_spike::ProviderPreference,
        profile_directory: Option<&Path>,
    ) -> Result<Self> {
        ensure!(dll.is_file(), "missing ONNX runtime DLL");
        ort::init_from(dll.to_string_lossy()).commit()?;
        ensure!(
            fs::metadata(models.join("vocab.txt"))?.len() <= 1024 * 1024,
            "vocabulary exceeds 1 MiB"
        );
        let vocabulary = fs::read_to_string(models.join("vocab.txt"))?;
        ensure!(vocabulary.len() <= 1024 * 1024, "vocabulary exceeds 1 MiB");
        let vocab: Vec<_> = vocabulary.lines().map(str::to_owned).collect();
        ensure!(
            vocab.len() == 9415,
            "unexpected Manga mobile vocabulary size"
        );
        let engine = Self {
            encoder: session(
                &models.join("encoder.onnx"),
                provider,
                profile_directory.map(|dir| dir.join("encoder")).as_deref(),
            )?,
            init: session(
                &models.join("decoder_init.onnx"),
                provider,
                profile_directory
                    .map(|dir| dir.join("decoder_init"))
                    .as_deref(),
            )?,
            step: session(
                &models.join("decoder_step.onnx"),
                provider,
                profile_directory
                    .map(|dir| dir.join("decoder_step"))
                    .as_deref(),
            )?,
            vocab,
        };
        ensure!(
            engine.encoder.inputs.len() == 1 && engine.encoder.outputs.len() == 1,
            "unsupported encoder contract"
        );
        let init_names: Vec<_> = engine
            .init
            .inputs
            .iter()
            .map(|input| input.name.as_str())
            .collect();
        ensure!(
            init_names == ["encoder_hidden_states", "input_ids"],
            "unsupported decoder init inputs"
        );
        let names: Vec<_> = engine
            .step
            .inputs
            .iter()
            .map(|input| input.name.as_str())
            .collect();
        ensure!(
            names
                == [
                    "encoder_hidden_states",
                    "input_ids",
                    "position_ids",
                    "self_k_cache",
                    "self_v_cache",
                    "cross_k_cache",
                    "cross_v_cache"
                ],
            "unsupported decoder step inputs"
        );
        Ok(engine)
    }
    pub fn end_profiling(&mut self) -> Result<Vec<PathBuf>> {
        Ok(vec![
            self.encoder.end_profiling()?.into(),
            self.init.end_profiling()?.into(),
            self.step.end_profiling()?.into(),
        ])
    }

    pub fn recognize(
        &mut self,
        preprocessed: Vec<f32>,
        job: &moxzk_vision_spike::JobCancellation,
    ) -> Result<Recognition> {
        let image = Tensor::from_array(([1, 3, SIDE, SIDE], preprocessed))?;
        let hidden = job.run(&mut self.encoder, ort::inputs![&image])?;
        let (shape, values) = hidden[0].try_extract_tensor::<f32>()?;
        ensure!(
            shape[..] == [1, 196, 256] && values.iter().all(|v| v.is_finite()),
            "invalid encoder output"
        );
        let mut token = Tensor::from_array(([1, 1], vec![2i64]))?;
        let mut position = Tensor::from_array(([1, 1], vec![0i64]))?;
        let mut keys = Tensor::from_array((CACHE_SHAPE, vec![0.0f32; CHANNELS * CACHE_LEN]))?;
        let mut values = Tensor::from_array((CACHE_SHAPE, vec![0.0f32; CHANNELS * CACHE_LEN]))?;
        let initial = job.run(&mut self.init, ort::inputs![&hidden[0], &token])?;
        ensure!(initial.len() == 5, "unexpected decoder init outputs");
        update_cache(&mut keys, &initial[1], 0)?;
        update_cache(&mut values, &initial[2], 0)?;
        for cross in [&initial[3], &initial[4]] {
            let (shape, data) = cross.try_extract_tensor::<f32>()?;
            ensure!(
                shape[..] == [4, 1, 4, 196, 64] && data.iter().all(|v| v.is_finite()),
                "invalid cross-attention cache"
            );
        }
        let mut tokens = vec![2];
        let mut next = argmax(&initial[0], self.vocab.len())?;
        let mut cache_len = 1;
        if next != 3 {
            tokens.push(next);
        }
        while next != 3 && tokens.len() < CACHE_LEN && cache_len < CACHE_LEN {
            token.try_extract_tensor_mut::<i64>()?.1[0] = next;
            position.try_extract_tensor_mut::<i64>()?.1[0] = (cache_len + 1).min(127) as i64;
            let outputs = job.run(
                &mut self.step,
                ort::inputs![
                    &hidden[0],
                    &token,
                    &position,
                    &keys,
                    &values,
                    &initial[3],
                    &initial[4]
                ],
            )?;
            ensure!(outputs.len() == 3, "unexpected decoder step outputs");
            update_cache(&mut keys, &outputs[1], cache_len)?;
            update_cache(&mut values, &outputs[2], cache_len)?;
            cache_len += 1;
            next = argmax(&outputs[0], self.vocab.len())?;
            if next != 3 {
                tokens.push(next);
            }
        }
        let decoded: String = tokens
            .iter()
            .filter(|&&id| id >= 5)
            .map(|&id| {
                self.vocab
                    .get(id as usize)
                    .context("token outside vocabulary")
            })
            .collect::<Result<Vec<_>>>()?
            .into_iter()
            .map(String::as_str)
            .collect();
        job.check()?;
        Ok(Recognition {
            text: crate::postprocess::process(&decoded),
            token_ids: tokens,
            ended: next == 3,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn letterbox_preserves_channels_white_padding_and_single_pixel() -> Result<()> {
        let values = preprocess(&[0, 127, 255], 1, 1)?;
        assert_eq!(values[0], 0.0);
        assert_eq!(values[SIDE * SIDE], 127.0 / 255.0);
        assert_eq!(values[2 * SIDE * SIDE], 1.0);
        assert!(preprocess(&[], 0, 1).is_err());
        let values = preprocess(&[0; 6], 2, 1)?;
        assert_eq!(values[0], 1.0);
        assert_eq!(values[56 * SIDE], 0.0);
        Ok(())
    }
}
