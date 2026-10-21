//! Native raster adapters for detector and retained cleaners.
use crate::resample::Filter;
use anyhow::{Context, Result, bail, ensure};
use image::{GrayImage, ImageReader, RgbImage};
use ort::session::Session;
use ort::value::Tensor;
use serde::{Deserialize, Serialize};
use std::{
    fs,
    io::{BufWriter, Write},
    path::{Path, PathBuf},
    time::Instant,
};

const MAX_PIXELS: u64 = 16 * 1024 * 1024;
const MAX_DIMENSION: u32 = 16384;
const HD_LIMIT: u32 = 960;

#[derive(Clone, Copy, Deserialize, Serialize)]
pub enum HDStrategy {
    Original,
    Resize,
    Crop,
}

#[derive(Clone, Copy, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct HDConfig {
    pub hd_strategy: HDStrategy,
    pub hd_strategy_resize_limit: u32,
    #[serde(default)]
    pub hd_strategy_crop_margin: Option<u32>,
    #[serde(default)]
    pub hd_strategy_crop_trigger_size: Option<u32>,
}

impl Default for HDConfig {
    fn default() -> Self {
        Self {
            hd_strategy: HDStrategy::Resize,
            hd_strategy_resize_limit: HD_LIMIT,
            hd_strategy_crop_margin: None,
            hd_strategy_crop_trigger_size: None,
        }
    }
}

impl HDConfig {
    pub fn read(path: Option<&Path>) -> Result<Self> {
        let config = if let Some(path) = path {
            ensure!(
                fs::metadata(path)?.len() <= 65536,
                "HD configuration exceeds 64 KiB"
            );
            serde_json::from_slice::<Self>(&fs::read(path)?)?
        } else {
            Self::default()
        };
        config.validate()?;
        Ok(config)
    }

    pub fn validate(self) -> Result<()> {
        let config = self;
        ensure!(
            (1..=MAX_DIMENSION).contains(&config.hd_strategy_resize_limit),
            "invalid HD resize limit"
        );
        ensure!(
            config.hd_strategy_crop_margin.unwrap_or(512) <= MAX_DIMENSION,
            "invalid HD crop margin"
        );
        ensure!(
            (1..=MAX_DIMENSION).contains(&config.hd_strategy_crop_trigger_size.unwrap_or(512)),
            "invalid HD crop trigger size"
        );
        Ok(())
    }

    fn size(self, original: (u32, u32)) -> Result<(u32, u32)> {
        if !matches!(self.hd_strategy, HDStrategy::Resize)
            || original.0.max(original.1) <= self.hd_strategy_resize_limit
        {
            return Ok(original);
        }
        let ratio =
            f64::from(self.hd_strategy_resize_limit) / f64::from(original.0.max(original.1));
        let size = (
            (f64::from(original.0) * ratio + 0.5) as u32,
            (f64::from(original.1) * ratio + 0.5) as u32,
        );
        check_dimensions(size.0, size.1)?;
        Ok(size)
    }
}

fn crop_box(size: (u32, u32), bounds: [i32; 4], margin: u32) -> Result<[u32; 4]> {
    let [x1, y1, x2, y2] = bounds.map(i64::from);
    let (width, height) = (i64::from(size.0), i64::from(size.1));
    ensure!(
        x1 >= 0 && y1 >= 0 && x2 <= width && y2 <= height && x2 > x1 && y2 > y1,
        "invalid contour bounds"
    );
    let cx = (x1 + x2) / 2;
    let cy = (y1 + y2) / 2;
    let half_width = (x2 - x1 + 2 * i64::from(margin)) / 2;
    let half_height = (y2 - y1 + 2 * i64::from(margin)) / 2;
    let (raw_l, raw_r, raw_t, raw_b) = (
        cx - half_width,
        cx + half_width,
        cy - half_height,
        cy + half_height,
    );
    let mut l = raw_l.max(0);
    let mut r = raw_r.min(width);
    let mut t = raw_t.max(0);
    let mut b = raw_b.min(height);
    if raw_l < 0 {
        r += -raw_l;
    }
    if raw_r > width {
        l -= raw_r - width;
    }
    if raw_t < 0 {
        b += -raw_t;
    }
    if raw_b > height {
        t -= raw_b - height;
    }
    l = l.max(0);
    r = r.min(width);
    t = t.max(0);
    b = b.min(height);
    ensure!(
        r > l && b > t,
        "HD crop is empty under reference margin policy"
    );
    Ok([l as u32, t as u32, r as u32, b as u32])
}

fn read_image(path: &Path) -> Result<image::DynamicImage> {
    ensure!(
        fs::metadata(path)?.len() <= 128 * 1024 * 1024,
        "compressed raster exceeds budget"
    );
    let mut reader = ImageReader::open(path)?.with_guessed_format()?;
    if reader.format() == Some(image::ImageFormat::Jpeg) {
        return read_jpeg(&fs::read(path)?);
    }
    let mut limits = image::Limits::default();
    limits.max_image_width = Some(MAX_DIMENSION);
    limits.max_image_height = Some(MAX_DIMENSION);
    limits.max_alloc = Some(128 * 1024 * 1024);
    reader.limits(limits);
    let decoded = reader.decode().context("cannot decode image")?;
    check_dimensions(decoded.width(), decoded.height())?;
    Ok(decoded)
}

fn read_jpeg(data: &[u8]) -> Result<image::DynamicImage> {
    // The image-rs JPEG decoder changed owner pixels and detector boxes; match Pillow's codec.
    let mut decoder = turbojpeg::Decompressor::new()?;
    decoder.set_scan_limit(100)?;
    let header = decoder.read_header(data)?;
    let width = u32::try_from(header.width)?;
    let height = u32::try_from(header.height)?;
    check_dimensions(width, height)?;
    let grayscale = header.colorspace == turbojpeg::Colorspace::Gray;
    let cmyk = matches!(
        header.colorspace,
        turbojpeg::Colorspace::CMYK | turbojpeg::Colorspace::YCCK
    );
    let channels = if grayscale {
        1
    } else if cmyk {
        4
    } else {
        3
    };
    let mut output = turbojpeg::Image {
        pixels: vec![0; header.width * header.height * channels],
        width: header.width,
        height: header.height,
        pitch: header.width * channels,
        format: if grayscale {
            turbojpeg::PixelFormat::GRAY
        } else if cmyk {
            turbojpeg::PixelFormat::CMYK
        } else {
            turbojpeg::PixelFormat::RGB
        },
    };
    decoder.decompress(data, output.as_deref_mut())?;
    if grayscale {
        Ok(image::DynamicImage::ImageLuma8(
            GrayImage::from_raw(width, height, output.pixels)
                .context("invalid JPEG gray output")?,
        ))
    } else {
        if cmyk {
            // Pillow's JPEG CMYK;I Adobe convention followed by its rounded CMYK->RGB conversion.
            output.pixels = output
                .pixels
                .as_chunks::<4>()
                .0
                .iter()
                .flat_map(|p| {
                    (0..3).map(move |channel| {
                        let black = u16::from(p[3]);
                        (black - ((255 - u16::from(p[channel])) * black + 127) / 255) as u8
                    })
                })
                .collect();
        }
        Ok(image::DynamicImage::ImageRgb8(
            RgbImage::from_raw(width, height, output.pixels).context("invalid JPEG RGB output")?,
        ))
    }
}

fn check_dimensions(width: u32, height: u32) -> Result<()> {
    ensure!(
        width > 0
            && height > 0
            && width <= MAX_DIMENSION
            && height <= MAX_DIMENSION
            && u64::from(width) * u64::from(height) <= MAX_PIXELS,
        "image dimensions exceed native adapter budget"
    );
    Ok(())
}

fn resize_bytes(
    data: &[u8],
    from: (u32, u32),
    to: (u32, u32),
    channels: usize,
    filter: Filter,
) -> Result<Vec<u8>> {
    check_dimensions(to.0, to.1)?;
    check_dimensions(from.0, from.1)?;
    check_dimensions(to.0, from.1)?;
    crate::resample::resize(data, from, to, channels, filter)
}

fn resize_rgb(image: &RgbImage, size: (u32, u32), filter: Filter) -> Result<RgbImage> {
    RgbImage::from_raw(
        size.0,
        size.1,
        resize_bytes(image.as_raw(), image.dimensions(), size, 3, filter)?,
    )
    .context("invalid RGB resize buffer")
}

fn resize_mask(mask: &GrayImage, size: (u32, u32), filter: Filter) -> Result<GrayImage> {
    GrayImage::from_raw(
        size.0,
        size.1,
        resize_bytes(mask.as_raw(), mask.dimensions(), size, 1, filter)?,
    )
    .context("invalid mask resize buffer")
}

/// Resize an RGB raster with the retained Pillow-compatible Lanczos sampler.
pub fn resize_lanczos(image: &RgbImage, width: u32, height: u32) -> Result<RgbImage> {
    resize_rgb(image, (width, height), Filter::Lanczos)
}

pub fn resize_file(
    input: &Path,
    width: u32,
    height: u32,
    filter: &str,
    output: &Path,
) -> Result<()> {
    ensure!(!output.exists(), "resize destination already exists");
    let filter = match filter {
        "bicubic" => Filter::Bicubic,
        "bilinear" => Filter::Bilinear,
        "lanczos" => Filter::Lanczos,
        _ => bail!("unsupported resize filter"),
    };
    let image = resize_rgb(&read_image(input)?.to_rgb8(), (width, height), filter)?;
    let file = fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(output)?;
    let mut writer = BufWriter::new(file);
    image.write_to(&mut writer, image::ImageFormat::Png)?;
    writer.flush()?;
    Ok(())
}

fn symmetric_index(position: u32, size: u32) -> u32 {
    let reflected = position % (2 * size);
    if reflected < size {
        reflected
    } else {
        2 * size - 1 - reflected
    }
}

fn pad_rgb(image: &RgbImage, size: (u32, u32)) -> RgbImage {
    RgbImage::from_fn(size.0, size.1, |x, y| {
        *image.get_pixel(
            symmetric_index(x, image.width()),
            symmetric_index(y, image.height()),
        )
    })
}

fn pad_mask(mask: &GrayImage, size: (u32, u32)) -> GrayImage {
    GrayImage::from_fn(size.0, size.1, |x, y| {
        *mask.get_pixel(
            symmetric_index(x, mask.width()),
            symmetric_index(y, mask.height()),
        )
    })
}

fn normalize(
    image: &RgbImage,
    mask: Option<&GrayImage>,
    kind: &str,
) -> Result<(Vec<f32>, Vec<f32>)> {
    let pixels = image.width() as usize * image.height() as usize;
    crate::tensor_byte_count(
        &[
            1,
            if mask.is_some() { 4 } else { 3 },
            image.height() as usize,
            image.width() as usize,
        ],
        4,
    )?;
    if let Some(mask) = mask {
        ensure!(
            mask.dimensions() == image.dimensions(),
            "image and mask dimensions differ"
        );
    }
    let mask_data: Vec<f32> = mask
        .map(|mask| {
            mask.as_raw()
                .iter()
                .map(|&v| {
                    if (kind == "aot" && v >= 128) || (kind == "lama" && v > 0) {
                        1.0
                    } else {
                        0.0
                    }
                })
                .collect()
        })
        .unwrap_or_default();
    let mut values = vec![0.0; pixels * 3];
    for (index, pixel) in image.pixels().enumerate() {
        for channel in 0..3 {
            let value = f32::from(pixel[channel]);
            values[channel * pixels + index] = if kind == "aot" {
                (value / 127.5 - 1.0) * (1.0 - mask_data[index])
            } else {
                value / 255.0
            };
        }
    }
    Ok((values, mask_data))
}

fn decode_cleaner(data: &[f32], shape: &[i64], kind: &str) -> Result<RgbImage> {
    ensure!(
        shape.len() == 4 && shape[0] == 1 && shape[1] == 3 && shape[2] > 0 && shape[3] > 0,
        "invalid cleaner output shape"
    );
    let width = u32::try_from(shape[3])?;
    let height = u32::try_from(shape[2])?;
    check_dimensions(width, height)?;
    let pixels = width as usize * height as usize;
    ensure!(
        data.len() == pixels * 3 && data.iter().all(|v| v.is_finite()),
        "invalid cleaner output values"
    );
    Ok(RgbImage::from_fn(width, height, |x, y| {
        let index = y as usize * width as usize + x as usize;
        image::Rgb(std::array::from_fn(|channel| {
            let value = data[channel * pixels + index];
            let value = if kind == "aot" {
                ((value + 1.0) * 127.5).round_ties_even()
            } else {
                value * 255.0
            };
            value.clamp(0.0, 255.0) as u8
        }))
    }))
}

#[derive(Serialize)]
pub struct ImageResult {
    pub kind: String,
    pub original_size: (u32, u32),
    pub padded_size: (u32, u32),
    pub inference_size: (u32, u32),
    pub hd_strategy: HDStrategy,
    pub hd_resize_limit: u32,
    pub bubble_boxes: Vec<[i32; 4]>,
    pub text_boxes: Vec<[i32; 4]>,
    pub inference_ms: f64,
    pub runtime_info: String,
}

/// Owned native result; application callers receive no intermediate crop results.
pub struct VisionOutput {
    pub image: Option<RgbImage>,
    pub report: ImageResult,
}

/// Keep this session in one worker; call jobs sequentially with fresh cancellation state.
pub struct VisionSession {
    session: Session,
    kind: String,
}

impl VisionSession {
    /// Open only supplied local artifacts using the existing pinned runtime.
    pub fn open(dll: &Path, model: &Path, kind: &str) -> Result<Self> {
        Self::open_with_device(dll, model, kind, crate::ProviderPreference::Auto)
    }

    /// Open supplied local artifacts with an explicit provider preference.
    pub fn open_with_device(
        dll: &Path,
        model: &Path,
        kind: &str,
        provider: crate::ProviderPreference,
    ) -> Result<Self> {
        Self::open_with_profile(dll, model, kind, provider, None)
    }

    /// Open a diagnostic session which records native provider execution events.
    pub fn open_profiled_with_device(
        dll: &Path,
        model: &Path,
        kind: &str,
        provider: crate::ProviderPreference,
        prefix: &Path,
    ) -> Result<Self> {
        Self::open_with_profile(dll, model, kind, provider, Some(prefix))
    }

    fn open_with_profile(
        dll: &Path,
        model: &Path,
        kind: &str,
        provider: crate::ProviderPreference,
        prefix: Option<&Path>,
    ) -> Result<Self> {
        ensure!(
            matches!(kind, "detector" | "lama" | "aot"),
            "unsupported vision engine"
        );
        Ok(Self {
            session: crate::open_session_with_profile(dll, model, provider, prefix)?,
            kind: kind.to_owned(),
        })
    }

    /// Flush profiling and return the exact native filename as an absolute path.
    pub fn end_profiling(&mut self) -> Result<PathBuf> {
        end_session_profiling(&mut self.session)
    }

    /// Decode bounded raster input after checking cancellation; never write evidence files.
    pub fn process_file(
        &mut self,
        input: &Path,
        mask: Option<&Path>,
        config: HDConfig,
        job: &crate::JobCancellation,
    ) -> Result<VisionOutput> {
        job.check()?;
        config.validate()?;
        let source = read_image(input)?.to_rgb8();
        job.check()?;
        let mask = mask
            .map(|path| {
                let decoded = read_image(path)?;
                ensure!(
                    decoded.color() == image::ColorType::L8,
                    "mask must be an 8-bit grayscale image"
                );
                Ok::<_, anyhow::Error>(decoded.to_luma8())
            })
            .transpose()?;
        self.process(&source, mask.as_ref(), config, job)
    }

    /// Use exact source preprocessing/HD Crop and return only the complete owned result.
    pub fn process(
        &mut self,
        source: &RgbImage,
        mask: Option<&GrayImage>,
        config: HDConfig,
        job: &crate::JobCancellation,
    ) -> Result<VisionOutput> {
        job.check()?;
        config.validate()?;
        check_dimensions(source.width(), source.height())?;
        if self.kind != "detector" {
            ensure!(
                mask.context("missing clean mask")?.dimensions() == source.dimensions(),
                "image and mask dimensions differ"
            );
        }
        if self.kind != "detector"
            && matches!(config.hd_strategy, HDStrategy::Crop)
            && source.width().max(source.height()).max(3)
                > config.hd_strategy_crop_trigger_size.unwrap_or(512)
        {
            run_crops(
                &self.kind,
                source,
                mask.context("missing clean mask")?,
                None,
                config,
                &mut self.session,
                job,
            )
        } else {
            run_decoded(
                &self.kind,
                source,
                mask,
                None,
                config,
                &mut self.session,
                job,
            )
        }
    }
}

pub fn run_image(
    dll: &Path,
    model: &Path,
    kind: &str,
    input: &Path,
    mask_path: &Path,
    output: &Path,
    config_path: Option<&Path>,
) -> Result<()> {
    let provider = match std::env::var("MOXZK_PROVIDER").as_deref() {
        Ok("cpu") => crate::ProviderPreference::Cpu,
        Ok("cuda") => crate::ProviderPreference::Cuda,
        Ok("directml") => crate::ProviderPreference::DirectMl,
        Ok("strict_cuda") => crate::ProviderPreference::StrictCuda,
        Ok("strict_directml") => crate::ProviderPreference::StrictDirectMl,
        _ => crate::ProviderPreference::Auto,
    };
    let prefix = std::env::var_os("MOXZK_PROFILE_PREFIX").map(PathBuf::from);
    run_image_with_profile(
        dll,
        model,
        kind,
        input,
        mask_path,
        output,
        config_path,
        provider,
        prefix.as_deref(),
    )
}

#[allow(clippy::too_many_arguments)]
pub fn run_image_with_provider(
    dll: &Path,
    model: &Path,
    kind: &str,
    input: &Path,
    mask_path: &Path,
    output: &Path,
    config_path: Option<&Path>,
    provider: crate::ProviderPreference,
) -> Result<()> {
    run_image_with_profile(
        dll,
        model,
        kind,
        input,
        mask_path,
        output,
        config_path,
        provider,
        None,
    )
}

#[derive(Serialize)]
struct ProfileResult {
    requested_provider: &'static str,
    operation_status: &'static str,
    profile_path: Option<PathBuf>,
    error: Option<String>,
    profile_error: Option<String>,
}

fn end_session_profiling(session: &mut Session) -> Result<PathBuf> {
    let path = session.end_profiling()?;
    ensure!(
        !path.is_empty(),
        "ONNX Runtime returned no profile filename"
    );
    Ok(std::path::absolute(path)?)
}

fn profile_result(
    provider: crate::ProviderPreference,
    operation: &Result<()>,
    profile: &Result<Option<PathBuf>>,
) -> ProfileResult {
    use crate::ProviderPreference;
    ProfileResult {
        requested_provider: match provider {
            ProviderPreference::Auto => "auto",
            ProviderPreference::Cpu => "cpu",
            ProviderPreference::Cuda => "cuda",
            ProviderPreference::DirectMl => "directml",
            ProviderPreference::StrictCuda => "strict_cuda",
            ProviderPreference::StrictDirectMl => "strict_directml",
        },
        operation_status: if operation.is_ok() && profile.is_ok() {
            "PASS"
        } else {
            "FAIL"
        },
        profile_path: profile.as_ref().ok().cloned().flatten(),
        error: operation.as_ref().err().map(|error| format!("{error:#}")),
        profile_error: profile.as_ref().err().map(|error| format!("{error:#}")),
    }
}

#[allow(clippy::too_many_arguments)]
fn run_image_with_profile(
    dll: &Path,
    model: &Path,
    kind: &str,
    input: &Path,
    mask_path: &Path,
    output: &Path,
    config_path: Option<&Path>,
    provider: crate::ProviderPreference,
    prefix: Option<&Path>,
) -> Result<()> {
    let mut evidence = prefix
        .map(|prefix| {
            let mut name = prefix.as_os_str().to_owned();
            name.push(".result.json");
            fs::OpenOptions::new()
                .write(true)
                .create_new(true)
                .open(PathBuf::from(name))
                .context("cannot create new profile result sidecar")
        })
        .transpose()?;
    let mut opened_session = None;
    let operation = (|| -> Result<()> {
        ensure!(
            matches!(kind, "detector" | "lama" | "aot"),
            "unsupported vision engine"
        );
        ensure!(!output.exists(), "output directory already exists");
        ensure!(
            kind != "detector" || config_path.is_none(),
            "HD settings apply only to cleaners"
        );
        let config = HDConfig::read(config_path)?;
        let source = read_image(input)?.to_rgb8();
        let original_size = source.dimensions();
        let original_mask = if kind == "detector" {
            None
        } else {
            let mask = read_image(mask_path)?;
            ensure!(
                matches!(mask.color(), image::ColorType::L8),
                "mask must be an 8-bit grayscale image"
            );
            let mask = mask.to_luma8();
            ensure!(
                mask.dimensions() == original_size,
                "image and mask dimensions differ"
            );
            Some(mask)
        };
        opened_session = Some(crate::open_session_with_profile(
            dll, model, provider, prefix,
        )?);
        let session = opened_session.as_mut().context("missing vision session")?;
        let job = crate::JobCancellation::new()?;
        if matches!(config.hd_strategy, HDStrategy::Crop)
            && original_size.0.max(original_size.1).max(3)
                > config.hd_strategy_crop_trigger_size.unwrap_or(512)
        {
            run_crops(
                kind,
                &source,
                original_mask.as_ref().context("missing clean mask")?,
                Some(output),
                config,
                session,
                &job,
            )?;
            return Ok(());
        }
        run_decoded(
            kind,
            &source,
            original_mask.as_ref(),
            Some(output),
            config,
            session,
            &job,
        )?;
        Ok(())
    })();
    if let Some(evidence) = evidence.as_mut() {
        let profile = opened_session
            .as_mut()
            .map(end_session_profiling)
            .transpose();
        let result = profile_result(provider, &operation, &profile);
        serde_json::to_writer_pretty(&mut *evidence, &result)?;
        evidence.flush()?;
        evidence.sync_all()?;
        if let Err(error) = operation {
            return Err(match result.profile_error {
                Some(profile_error) => {
                    error.context(format!("profile finalization failed: {profile_error}"))
                }
                None => error,
            });
        }
        profile?;
        return Ok(());
    }
    operation
}

fn run_decoded(
    kind: &str,
    source: &RgbImage,
    original_mask: Option<&GrayImage>,
    output: Option<&Path>,
    config: HDConfig,
    session: &mut Session,
    job: &crate::JobCancellation,
) -> Result<VisionOutput> {
    job.check()?;
    let original_size = source.dimensions();
    let down_size = if kind == "detector" {
        (640, 640)
    } else {
        config.size(original_size)?
    };
    let resized = resize_rgb(source, down_size, Filter::Bicubic)?;
    let resized_mask = original_mask
        .as_ref()
        .map(|m| resize_mask(m, down_size, Filter::Bicubic))
        .transpose()?;
    let minimum = if kind == "aot" { 128 } else { 1 };
    let padded_size = if kind == "detector" {
        down_size
    } else {
        (
            down_size.0.div_ceil(8).saturating_mul(8).max(minimum),
            down_size.1.div_ceil(8).saturating_mul(8).max(minimum),
        )
    };
    let mut prepared = pad_rgb(&resized, padded_size);
    let mut padded_mask = resized_mask.as_ref().map(|m| pad_mask(m, padded_size));
    // AOT forward downsizes after padding, using Python's ties-to-even rounding.
    if kind == "aot" && padded_size.0.max(padded_size.1) > 1024 {
        let ratio = 1024.0 / f64::from(padded_size.0.max(padded_size.1));
        let size = (
            (f64::from(padded_size.0) * ratio).round_ties_even() as u32,
            (f64::from(padded_size.1) * ratio).round_ties_even() as u32,
        );
        prepared = resize_rgb(&prepared, size, Filter::Bilinear)?;
        padded_mask = padded_mask
            .as_ref()
            .map(|m| resize_mask(m, size, Filter::Bilinear))
            .transpose()?;
    }
    let inference_size = prepared.dimensions();
    let (image_values, mask_values) = normalize(&prepared, padded_mask.as_ref(), kind)?;
    ensure!(session.inputs.len() == 2, "expected two model inputs");
    let dimensions = vec![1, 3, inference_size.1 as usize, inference_size.0 as usize];
    let mut inputs = vec![(
        session.inputs[0].name.clone(),
        Tensor::from_array((dimensions, image_values.clone()))?.upcast(),
    )];
    let second = if kind == "detector" {
        Tensor::from_array((
            vec![1, 2],
            vec![i64::from(source.width()), i64::from(source.height())],
        ))?
        .upcast()
    } else {
        Tensor::from_array((
            vec![1, 1, inference_size.1 as usize, inference_size.0 as usize],
            mask_values.clone(),
        ))?
        .upcast()
    };
    inputs.push((session.inputs[1].name.clone(), second));
    let started = Instant::now();
    let values = job.run(session, inputs)?;
    let inference_ms = started.elapsed().as_secs_f64() * 1000.0;
    crate::validate_outputs(&values)?;
    let mut report = ImageResult {
        kind: kind.to_owned(),
        original_size,
        padded_size,
        inference_size,
        hd_strategy: config.hd_strategy,
        hd_resize_limit: config.hd_strategy_resize_limit,
        bubble_boxes: vec![],
        text_boxes: vec![],
        inference_ms,
        runtime_info: ort::info().to_owned(),
    };
    let result_image = if kind == "detector" {
        ensure!(values.len() == 3, "expected three detector outputs");
        let (_, labels) = values[0].try_extract_tensor::<i64>()?;
        let (_, boxes) = values[1].try_extract_tensor::<f32>()?;
        let (_, scores) = values[2].try_extract_tensor::<f32>()?;
        ensure!(
            labels.len() == scores.len() && boxes.len() == 4 * labels.len(),
            "invalid detector outputs"
        );
        for ((&label, box_values), &score) in labels
            .iter()
            .zip(boxes.as_chunks::<4>().0.iter())
            .zip(scores)
        {
            ensure!(
                score.is_finite() && box_values.iter().all(|v| v.is_finite()),
                "non-finite detector result"
            );
            if f64::from(score) < 0.3 {
                continue;
            }
            let bbox = std::array::from_fn(|i| box_values[i] as i32);
            match label {
                0 => report.bubble_boxes.push(bbox),
                1 | 2 => report.text_boxes.push(bbox),
                _ => {}
            }
        }
        None
    } else {
        ensure!(values.len() == 1, "expected one cleaner output");
        let (shape, data) = values[0].try_extract_tensor::<f32>()?;
        let mut decoded = decode_cleaner(data, shape, kind)?;
        ensure!(
            kind == "aot" || decoded.dimensions() == inference_size,
            "cleaner output dimensions differ"
        );
        if decoded.dimensions() != padded_size {
            decoded = resize_rgb(&decoded, padded_size, Filter::Bilinear)?;
        }
        let mut result =
            image::imageops::crop_imm(&decoded, 0, 0, down_size.0, down_size.1).to_image();
        let mask = resized_mask.as_ref().context("missing clean mask")?;
        for ((pixel, source), mask) in result.pixels_mut().zip(resized.pixels()).zip(mask.pixels())
        {
            let alpha = f64::from(mask[0]) / 255.0;
            for c in 0..3 {
                pixel[c] =
                    (f64::from(pixel[c]) * alpha + f64::from(source[c]) * (1.0 - alpha)) as u8;
            }
        }
        if down_size != original_size {
            result = resize_rgb(&result, original_size, Filter::Bicubic)?;
            for ((pixel, source), mask) in result.pixels_mut().zip(source.pixels()).zip(
                original_mask
                    .as_ref()
                    .context("missing original mask")?
                    .pixels(),
            ) {
                if mask[0] < 127 {
                    *pixel = *source;
                }
            }
        }
        Some(result)
    };
    job.check()?;
    if let Some(output) = output {
        crate::write_outputs(&values, output, inference_ms)?;
        source.save(output.join("decoded.png"))?;
        prepared.save(output.join("prepared.png"))?;
        fs::write(
            output.join("image-input.bin"),
            image_values
                .iter()
                .flat_map(|v| v.to_le_bytes())
                .collect::<Vec<_>>(),
        )?;
        if !mask_values.is_empty() {
            fs::write(
                output.join("mask-input.bin"),
                mask_values
                    .iter()
                    .flat_map(|v| v.to_le_bytes())
                    .collect::<Vec<_>>(),
            )?;
        }
        if let Some(result) = result_image.as_ref() {
            result.save(output.join("cleaned.png"))?;
        }
        fs::write(
            output.join("image-result.json"),
            serde_json::to_vec_pretty(&report)?,
        )?;
    }
    job.check()?;
    Ok(VisionOutput {
        image: result_image,
        report,
    })
}

fn run_crops(
    kind: &str,
    source: &RgbImage,
    mask: &GrayImage,
    output: Option<&Path>,
    config: HDConfig,
    session: &mut Session,
    job: &crate::JobCancellation,
) -> Result<VisionOutput> {
    job.check()?;
    let crop_boxes = moxzk_mask_reuse_spike::boxes(mask, false)?
        .into_iter()
        .map(|b| {
            crop_box(
                source.dimensions(),
                b,
                config.hd_strategy_crop_margin.unwrap_or(512),
            )
        })
        .collect::<Result<Vec<_>>>()?;
    ensure!(
        crop_boxes.len() <= 1024,
        "HD crop count exceeds probe budget"
    );
    let mut evidence_bytes = 0u64;
    for &[l, t, r, b] in &crop_boxes {
        let minimum = if kind == "aot" { 128 } else { 1 };
        let width = (r - l).div_ceil(8) * 8;
        let height = (b - t).div_ceil(8) * 8;
        evidence_bytes += u64::from(width.max(minimum)) * u64::from(height.max(minimum)) * 16;
        ensure!(
            evidence_bytes <= 256 * 1024 * 1024,
            "HD crop evidence exceeds probe budget"
        );
    }
    if let Some(output) = output {
        fs::create_dir(output).context("cannot create new output directory")?;
    }
    let mut result = source.clone();
    let mut inference_ms = 0.0;
    for (index, &[l, t, r, b]) in crop_boxes.iter().enumerate() {
        job.check()?;
        // Every overlapping crop reads the original page, then pastes in reference order.
        let crop_image = image::imageops::crop_imm(source, l, t, r - l, b - t).to_image();
        let crop_mask = image::imageops::crop_imm(mask, l, t, r - l, b - t).to_image();
        let crop_output = output.map(|p| p.join(format!("crop-{index}")));
        let crop = run_decoded(
            kind,
            &crop_image,
            Some(&crop_mask),
            crop_output.as_deref(),
            HDConfig {
                hd_strategy: HDStrategy::Original,
                ..config
            },
            session,
            job,
        )?;
        inference_ms += crop.report.inference_ms;
        let crop = crop.image.context("cleaner produced no crop image")?;
        image::imageops::replace(&mut result, &crop, i64::from(l), i64::from(t));
    }
    job.check()?;
    if let Some(output) = output {
        source.save(output.join("decoded.png"))?;
        result.save(output.join("cleaned.png"))?;
        fs::write(
            output.join("image-result.json"),
            serde_json::to_vec_pretty(&serde_json::json!({
                "kind": kind, "original_size": source.dimensions(), "hd_strategy": config.hd_strategy,
                "hd_crop_margin": config.hd_strategy_crop_margin.unwrap_or(512),
                "hd_crop_trigger_size": config.hd_strategy_crop_trigger_size.unwrap_or(512),
                "crop_boxes": crop_boxes, "runtime_info": ort::info(), "inference_ms": inference_ms
            }))?,
        )?;
    }
    job.check()?;
    Ok(VisionOutput {
        image: Some(result),
        report: ImageResult {
            kind: kind.to_owned(),
            original_size: source.dimensions(),
            padded_size: source.dimensions(),
            inference_size: source.dimensions(),
            hd_strategy: config.hd_strategy,
            hd_resize_limit: config.hd_strategy_resize_limit,
            bubble_boxes: vec![],
            text_boxes: vec![],
            inference_ms,
            runtime_info: ort::info().to_owned(),
        },
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn profile_evidence_keeps_operation_and_profiling_failures_separate() -> Result<()> {
        let path = std::path::absolute("native-returned-profile.json")?;
        let success = profile_result(
            crate::ProviderPreference::Cpu,
            &Ok(()),
            &Ok(Some(path.clone())),
        );
        assert_eq!(success.operation_status, "PASS");
        assert_eq!(success.profile_path, Some(path.clone()));
        assert_eq!(success.requested_provider, "cpu");

        let processing_error = profile_result(
            crate::ProviderPreference::StrictCuda,
            &Err(anyhow::anyhow!("inference failed")),
            &Ok(Some(path)),
        );
        assert_eq!(processing_error.operation_status, "FAIL");
        assert_eq!(processing_error.error.as_deref(), Some("inference failed"));
        assert!(processing_error.profile_path.is_some());
        assert!(processing_error.profile_error.is_none());

        let profiling_error = profile_result(
            crate::ProviderPreference::Auto,
            &Ok(()),
            &Err(anyhow::anyhow!("profiling failed")),
        );
        assert_eq!(profiling_error.operation_status, "FAIL");
        assert!(profiling_error.error.is_none());
        assert!(profiling_error.profile_path.is_none());
        assert_eq!(
            profiling_error.profile_error.as_deref(),
            Some("profiling failed")
        );

        let constructor_error = profile_result(
            crate::ProviderPreference::StrictDirectMl,
            &Err(anyhow::anyhow!("session creation failed")),
            &Ok(None),
        );
        let json = serde_json::to_value(constructor_error)?;
        assert_eq!(json["operation_status"], "FAIL");
        assert_eq!(json["requested_provider"], "strict_directml");
        assert!(json["profile_path"].is_null());
        assert!(json["profile_error"].is_null());
        Ok(())
    }

    #[test]
    fn diagnostic_failure_writes_new_sidecar_and_refuses_overwrite() -> Result<()> {
        let unique = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)?
            .as_nanos();
        let directory = Path::new(env!("CARGO_MANIFEST_DIR")).join(format!(
            "../../../build/vision-profile-test-{}-{unique}",
            std::process::id()
        ));
        fs::create_dir(&directory)?;
        let prefix = directory.join("profile");
        let sidecar = directory.join("profile.result.json");
        let missing = directory.join("missing");
        let output = directory.join("output");
        let invoke = || {
            run_image_with_profile(
                &missing,
                &missing,
                "unsupported",
                &missing,
                &missing,
                &output,
                None,
                crate::ProviderPreference::Cpu,
                Some(&prefix),
            )
        };
        assert!(invoke().is_err());
        let before = fs::read(&sidecar)?;
        let json: serde_json::Value = serde_json::from_slice(&before)?;
        assert_eq!(json["operation_status"], "FAIL");
        assert_eq!(json["error"], "unsupported vision engine");
        assert!(json["profile_path"].is_null());
        assert!(!output.exists());
        let error = invoke().err().context("existing sidecar was overwritten")?;
        assert!(
            error
                .to_string()
                .contains("cannot create new profile result sidecar")
        );
        assert_eq!(fs::read(&sidecar)?, before);
        Ok(())
    }

    #[test]
    fn crop_context_uses_reference_odd_width_and_edge_compensation() -> Result<()> {
        assert_eq!(crop_box((101, 67), [0, 0, 5, 7], 4)?, [0, 0, 12, 14]);
        assert_eq!(
            crop_box((101, 67), [96, 60, 101, 67], 4)?,
            [89, 53, 101, 67]
        );
        assert_eq!(crop_box((101, 67), [10, 20, 15, 27], 0)?, [10, 20, 14, 26]);
        assert!(crop_box((101, 67), [10, 20, 11, 21], 0).is_err());
        Ok(())
    }
    #[test]
    fn hd_original_keeps_dimensions_and_resize_matches_pillow_rounding() -> Result<()> {
        let config = HDConfig {
            hd_strategy: HDStrategy::Resize,
            hd_strategy_resize_limit: 960,
            ..HDConfig::default()
        };
        assert_eq!(config.size((777, 1087))?, (686, 960));
        assert_eq!(config.size((1087, 777))?, (960, 686));
        assert_eq!(config.size((49, 17))?, (49, 17));
        let original = HDConfig {
            hd_strategy: HDStrategy::Original,
            ..config
        };
        assert_eq!(original.size((777, 1087))?, (777, 1087));
        Ok(())
    }
    #[test]
    fn hd_resize_rejects_zero_dimension_from_extreme_aspect_ratio() {
        let config = HDConfig {
            hd_strategy: HDStrategy::Resize,
            hd_strategy_resize_limit: 1,
            ..HDConfig::default()
        };
        assert!(config.size((16384, 1)).is_err());
    }
    #[test]
    fn jpeg_rgb_subsampling_progressive_and_gray_match_independent_pillow_pixels() -> Result<()> {
        // Synthetic 9x5 fixtures and RGB golden files generated independently with Pillow 12.3.
        for (jpeg, golden) in [
            (
                include_bytes!("../tests/fixtures/rgb420.jpg").as_slice(),
                include_bytes!("../tests/fixtures/rgb420.rgb").as_slice(),
            ),
            (
                include_bytes!("../tests/fixtures/rgb444-progressive.jpg").as_slice(),
                include_bytes!("../tests/fixtures/rgb444-progressive.rgb").as_slice(),
            ),
            (
                include_bytes!("../tests/fixtures/gray.jpg").as_slice(),
                include_bytes!("../tests/fixtures/gray.rgb").as_slice(),
            ),
            (
                include_bytes!("../tests/fixtures/cmyk.jpg").as_slice(),
                include_bytes!("../tests/fixtures/cmyk.rgb").as_slice(),
            ),
        ] {
            assert_eq!(read_jpeg(jpeg)?.to_rgb8().as_raw(), golden);
        }
        assert!(read_jpeg(&[0xff, 0xd8, 0xff, 0xd9]).is_err());
        Ok(())
    }
    #[test]
    fn padding_reflects_edge_including_single_pixel() {
        assert_eq!(
            (0..8).map(|x| symmetric_index(x, 3)).collect::<Vec<_>>(),
            vec![0, 1, 2, 2, 1, 0, 0, 1]
        );
        assert!((0..8).all(|x| symmetric_index(x, 1) == 0));
    }
    #[test]
    fn cleaner_normalization_preserves_channels_and_engine_mask_thresholds() -> Result<()> {
        let rgb = RgbImage::from_raw(2, 1, vec![255, 0, 128, 0, 255, 64]).context("fixture")?;
        let mask = GrayImage::from_raw(2, 1, vec![127, 128]).context("fixture")?;
        let (lama, mask_lama) = normalize(&rgb, Some(&mask), "lama")?;
        assert_eq!(mask_lama, vec![1.0, 1.0]);
        assert_eq!(lama[0..4], [1.0, 0.0, 0.0, 1.0]);
        let (aot, mask_aot) = normalize(&rgb, Some(&mask), "aot")?;
        assert_eq!(mask_aot, vec![0.0, 1.0]);
        assert_eq!(aot[0..4], [1.0, 0.0, -1.0, 0.0]);
        Ok(())
    }
    #[test]
    fn malformed_mask_dimensions_and_nonfinite_outputs_are_errors() -> Result<()> {
        assert!(normalize(&RgbImage::new(2, 1), Some(&GrayImage::new(1, 1)), "lama").is_err());
        assert!(decode_cleaner(&[f32::NAN; 3], &[1, 3, 1, 1], "lama").is_err());
        assert!(check_dimensions(0, 1).is_err());
        assert!(check_dimensions(MAX_DIMENSION + 1, 1).is_err());
        Ok(())
    }
    #[test]
    fn aot_quantization_uses_numpy_ties_to_even() -> Result<()> {
        let image = decode_cleaner(&[-1.0, -1.0, 1.0], &[1, 3, 1, 1], "aot")?;
        assert_eq!(image.get_pixel(0, 0).0, [0, 0, 255]);
        Ok(())
    }
}
