//! P0 native CPU inference probe with raster adapters and prepared-tensor replay.
mod detector_compat;
mod gpu_failure;
pub mod images;
mod resample;
pub use gpu_failure::recoverable_gpu_failure;
use ort::session::run_options::{NoSelectedOutputs, RunOptions};
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
};

/// Fresh per-job cancellation state. Never reuse a cancelled job.
#[derive(Clone)]
pub struct JobCancellation {
    options: Arc<RunOptions<NoSelectedOutputs>>,
    cancelled: Arc<AtomicBool>,
    inferencing: Arc<AtomicBool>,
}

/// A cancellation request was observed; no application result is returned.
#[derive(Debug)]
pub struct Cancelled;
impl std::fmt::Display for Cancelled {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("vision job cancelled")
    }
}
impl std::error::Error for Cancelled {}

impl JobCancellation {
    /// Create after opening a session, so the supplied runtime is initialized first.
    pub fn new() -> Result<Self> {
        Ok(Self {
            options: Arc::new(RunOptions::new()?),
            cancelled: Arc::new(AtomicBool::new(false)),
            inferencing: Arc::new(AtomicBool::new(false)),
        })
    }
    /// Request native termination. Worker completion must still be awaited.
    pub fn cancel(&self) -> Result<()> {
        self.cancelled.store(true, Ordering::Release);
        self.options.terminate()?;
        Ok(())
    }
    /// Whether cancellation has been requested, including between native calls.
    pub fn is_cancelled(&self) -> bool {
        self.cancelled.load(Ordering::Acquire)
    }
    /// Whether the worker is inside the native run call (for cancellation evidence).
    pub fn is_inferencing(&self) -> bool {
        self.inferencing.load(Ordering::Acquire)
    }
    /// Reject work after a cancellation request, including CPU preparation and final apply.
    pub fn check(&self) -> Result<()> {
        if self.is_cancelled() {
            return Err(Cancelled.into());
        }
        Ok(())
    }

    /// Run a native call with this job's exact options and retain outputs' borrowed lifetime.
    /// Completion is the return of this call, never the return of `cancel`.
    pub fn run<'r, 's: 'r, 'i, 'v: 'i, const N: usize>(
        &'r self,
        session: &'s mut ort::session::Session,
        inputs: impl Into<ort::session::SessionInputs<'i, 'v, N>>,
    ) -> Result<ort::session::SessionOutputs<'r>> {
        self.check()?;
        self.inferencing.store(true, Ordering::Release);
        let values = session.run_with_options(inputs, &*self.options);
        self.inferencing.store(false, Ordering::Release);
        let values = values.map_err(|error| {
            let error = anyhow::Error::from(error);
            if self.is_cancelled() {
                error.context(Cancelled)
            } else {
                error
            }
        })?;
        self.check()?;
        Ok(values)
    }
}
use anyhow::{Context, Result, bail, ensure};
use ort::{
    execution_providers::{
        CPUExecutionProvider, CUDAExecutionProvider, DirectMLExecutionProvider, ExecutionProvider,
    },
    session::{
        Session, SessionOutputs,
        builder::{GraphOptimizationLevel, SessionBuilder},
    },
    value::{DynTensor, Tensor},
};
use serde::{Deserialize, Serialize};
use std::{
    collections::HashSet,
    fs,
    path::{Component, Path, PathBuf},
    time::Instant,
};

// shortcut: CPU proof only; complete device/corpus matrix before G4.
const MAX_TENSOR_BYTES: usize = 64 * 1024 * 1024;

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Manifest {
    inputs: Vec<TensorFile>,
}

#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct TensorFile {
    name: String,
    dtype: String,
    shape: Vec<usize>,
    file: String,
}

#[derive(Serialize)]
struct RunResult {
    outputs: Vec<TensorFile>,
    inference_ms: f64,
    runtime_info: String,
}

fn tensor_byte_count(shape: &[usize], item_bytes: usize) -> Result<usize> {
    ensure!(!shape.is_empty() && shape.len() <= 8, "invalid tensor rank");
    shape.iter().try_fold(item_bytes, |bytes, &dimension| {
        ensure!(dimension > 0, "tensor dimensions must be positive");
        let size = bytes
            .checked_mul(dimension)
            .context("tensor size overflow")?;
        ensure!(
            size <= MAX_TENSOR_BYTES,
            "tensor exceeds spike memory limit"
        );
        Ok(size)
    })
}

fn tensor_path(directory: &Path, name: &str) -> Result<PathBuf> {
    let path = Path::new(name);
    ensure!(
        !name.is_empty()
            && path
                .components()
                .all(|part| matches!(part, Component::Normal(_))),
        "tensor file must have a relative path without parent traversal"
    );
    let path = directory
        .join(path)
        .canonicalize()
        .context("missing tensor file")?;
    ensure!(
        path.starts_with(directory),
        "tensor file resolves outside manifest directory"
    );
    Ok(path)
}

fn read_tensor(directory: &Path, entry: &TensorFile) -> Result<DynTensor> {
    let item_bytes = match entry.dtype.as_str() {
        "f32" => 4,
        "i64" => 8,
        _ => bail!("unsupported input tensor type: {}", entry.dtype),
    };
    let size = tensor_byte_count(&entry.shape, item_bytes)?;
    let path = tensor_path(directory, &entry.file)?;
    ensure!(
        fs::metadata(&path)?.len() == size as u64,
        "tensor file size does not match shape"
    );
    let data = fs::read(&path)?;
    ensure!(data.len() == size, "tensor file changed while reading");
    match entry.dtype.as_str() {
        "f32" => {
            let values: Vec<f32> = data
                .as_chunks::<4>()
                .0
                .iter()
                .map(|&chunk| f32::from_le_bytes(chunk))
                .collect();
            ensure!(
                values.iter().all(|value| value.is_finite()),
                "non-finite tensor input"
            );
            Ok(Tensor::from_array((entry.shape.clone(), values))?.upcast())
        }
        "i64" => {
            let values: Vec<i64> = data
                .as_chunks::<8>()
                .0
                .iter()
                .map(|&chunk| i64::from_le_bytes(chunk))
                .collect();
            Ok(Tensor::from_array((entry.shape.clone(), values))?.upcast())
        }
        _ => bail!("unsupported input tensor type"),
    }
}

pub fn run(dll: &Path, model: &Path, manifest_path: &Path, output: &Path) -> Result<()> {
    ensure!(dll.is_file(), "ONNX Runtime DLL is missing");
    ensure!(model.is_file(), "model artifact is missing");
    ensure!(
        !output.exists(),
        "output directory already exists; choose a new directory"
    );
    ensure!(
        fs::metadata(manifest_path)?.len() <= 65536,
        "manifest exceeds 64 KiB"
    );
    let manifest: Manifest = serde_json::from_slice(&fs::read(manifest_path)?)?;
    ensure!(
        !manifest.inputs.is_empty() && manifest.inputs.len() <= 16,
        "invalid input count"
    );
    let directory = manifest_path
        .parent()
        .context("manifest has no parent directory")?
        .canonicalize()?;
    let mut names = HashSet::new();
    let mut total_bytes = 0;
    for entry in &manifest.inputs {
        ensure!(
            !entry.name.is_empty() && names.insert(&entry.name),
            "empty or duplicate input name"
        );
        let item_bytes = match entry.dtype.as_str() {
            "f32" => 4,
            "i64" => 8,
            _ => bail!("unsupported input tensor type: {}", entry.dtype),
        };
        total_bytes += tensor_byte_count(&entry.shape, item_bytes)?;
        ensure!(
            total_bytes <= MAX_TENSOR_BYTES,
            "combined inputs exceed spike memory limit"
        );
    }
    // Tensor allocation also uses ORT: pin the DLL before the first ORT call.
    let mut session = open_session(dll, model)?;
    let tensors = manifest
        .inputs
        .iter()
        .map(|entry| Ok((entry.name.as_str(), read_tensor(&directory, entry)?)))
        .collect::<Result<Vec<_>>>()?;

    let start = Instant::now();
    let values = session.run(tensors)?;
    let inference_ms = start.elapsed().as_secs_f64() * 1000.0;
    write_outputs(&values, output, inference_ms)
}

static RUNTIME_INITIALIZED: std::sync::atomic::AtomicBool =
    std::sync::atomic::AtomicBool::new(false);

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, Default)]
pub enum ProviderPreference {
    #[default]
    Auto,
    Cuda,
    DirectMl,
    Cpu,
    StrictCuda,
    StrictDirectMl,
}

pub fn initialize_runtime(dll: &Path) -> Result<()> {
    ensure!(dll.is_file(), "ONNX Runtime DLL is missing");
    if !RUNTIME_INITIALIZED.load(std::sync::atomic::Ordering::Acquire) {
        ort::init_from(dll.to_string_lossy())
            .with_execution_providers([
                CUDAExecutionProvider::default().build(),
                DirectMLExecutionProvider::default().build(),
                CPUExecutionProvider::default().build(),
            ])
            .commit()?;
        RUNTIME_INITIALIZED.store(true, std::sync::atomic::Ordering::Release);
    }
    Ok(())
}

/// Apply a per-session device policy without inheriting process initialization order.
pub fn session_builder_with_provider(
    provider: ProviderPreference,
    intra_threads: usize,
) -> Result<SessionBuilder> {
    match provider {
        ProviderPreference::StrictCuda => ensure!(
            CUDAExecutionProvider::default().is_available()?,
            "strict CUDA unavailable in the loaded ONNX Runtime"
        ),
        ProviderPreference::StrictDirectMl => ensure!(
            DirectMLExecutionProvider::default().is_available()?,
            "strict DirectML unavailable in the loaded ONNX Runtime"
        ),
        _ => {}
    }
    let mut builder = Session::builder()?
        .with_no_environment_execution_providers()?
        .with_intra_threads(intra_threads)?
        .with_inter_threads(1)?
        .with_parallel_execution(false)?
        .with_optimization_level(GraphOptimizationLevel::Level3)?;

    if matches!(
        provider,
        ProviderPreference::Auto
            | ProviderPreference::DirectMl
            | ProviderPreference::StrictDirectMl
    ) {
        builder = builder.with_memory_pattern(false)?;
    }
    if matches!(
        provider,
        ProviderPreference::StrictCuda | ProviderPreference::StrictDirectMl
    ) {
        builder = builder.with_config_entry("session.disable_cpu_ep_fallback", "1")?;
    }

    // Keep provider options aligned with the legacy Python device selection.
    builder = match provider {
        ProviderPreference::Cpu => {
            builder.with_execution_providers([CPUExecutionProvider::default().build()])?
        }
        ProviderPreference::Cuda => builder.with_execution_providers([
            CUDAExecutionProvider::default().build(),
            CPUExecutionProvider::default().build(),
        ])?,
        ProviderPreference::DirectMl => builder.with_execution_providers([
            DirectMLExecutionProvider::default().build(),
            CPUExecutionProvider::default().build(),
        ])?,
        ProviderPreference::Auto => builder.with_execution_providers([
            CUDAExecutionProvider::default().build(),
            DirectMLExecutionProvider::default().build(),
            CPUExecutionProvider::default().build(),
        ])?,
        ProviderPreference::StrictCuda => {
            builder.with_execution_providers([CUDAExecutionProvider::default()
                .build()
                .error_on_failure()])?
        }
        ProviderPreference::StrictDirectMl => {
            builder.with_execution_providers([DirectMLExecutionProvider::default()
                .build()
                .error_on_failure()])?
        }
    };

    Ok(builder)
}

pub fn open_session(dll: &Path, model: &Path) -> Result<Session> {
    open_session_with_provider(dll, model, ProviderPreference::Auto)
}

pub fn open_session_with_provider(
    dll: &Path,
    model: &Path,
    provider: ProviderPreference,
) -> Result<Session> {
    open_session_with_profile(dll, model, provider, None)
}

fn open_session_with_profile(
    dll: &Path,
    model: &Path,
    provider: ProviderPreference,
    profile_prefix: Option<&Path>,
) -> Result<Session> {
    ensure!(model.is_file(), "model artifact is missing");
    initialize_runtime(dll)?;
    let mut builder = session_builder_with_provider(provider, 4)?;
    if let Some(prefix) = profile_prefix {
        builder = builder.with_profiling(prefix)?;
    }

    let directml_compatible = matches!(
        provider,
        ProviderPreference::DirectMl
            | ProviderPreference::StrictDirectMl
            | ProviderPreference::Auto
    ) && DirectMLExecutionProvider::default().is_available()?;
    let derived_model = if directml_compatible {
        detector_compat::prepare_directml_model(model)?
    } else {
        None
    };
    let session_model = derived_model.as_deref().unwrap_or(model);
    Ok(builder.commit_from_file(session_model)?)
}

pub fn probe_device(dll: &Path, model: &Path) -> Result<()> {
    initialize_runtime(dll)?;
    let mut report = serde_json::Map::new();

    let providers = [
        ("cpu", ProviderPreference::Cpu),
        ("cuda", ProviderPreference::Cuda),
        ("directml", ProviderPreference::DirectMl),
        ("auto", ProviderPreference::Auto),
        ("strict_cuda", ProviderPreference::StrictCuda),
        ("strict_directml", ProviderPreference::StrictDirectMl),
    ];

    for (name, pref) in providers {
        let start = Instant::now();
        let res = open_session_with_provider(dll, model, pref);
        let elapsed = start.elapsed().as_secs_f64() * 1000.0;
        let runtime_reports_provider = match pref {
            ProviderPreference::Cpu => Some(CPUExecutionProvider::default().is_available()?),
            ProviderPreference::Cuda | ProviderPreference::StrictCuda => {
                Some(CUDAExecutionProvider::default().is_available()?)
            }
            ProviderPreference::DirectMl | ProviderPreference::StrictDirectMl => {
                Some(DirectMLExecutionProvider::default().is_available()?)
            }
            ProviderPreference::Auto => None,
        };
        let mut entry = serde_json::Map::new();
        entry.insert(
            "runtime_reports_provider".into(),
            runtime_reports_provider.into(),
        );
        entry.insert("session_creation_ms".into(), elapsed.into());
        entry.insert("inference_verified".into(), false.into());
        match res {
            Ok(_) => {
                entry.insert("session_created".into(), true.into());
                entry.insert("error".into(), serde_json::Value::Null);
            }
            Err(e) => {
                entry.insert("session_created".into(), false.into());
                entry.insert("error".into(), format!("{e:#}").into());
            }
        }
        report.insert(name.into(), serde_json::Value::Object(entry));
    }

    println!("{}", serde_json::to_string_pretty(&report)?);
    Ok(())
}

fn write_outputs(values: &SessionOutputs<'_>, output: &Path, inference_ms: f64) -> Result<()> {
    // Claim the directory only after successful inference; never overwrite an earlier result.
    fs::create_dir(output).context("cannot create new output directory")?;
    let mut outputs = Vec::new();
    for (index, (name, value)) in values.iter().enumerate() {
        let file = format!("output-{index}.bin");
        let (dtype, shape, bytes) = if let Ok((shape, data)) = value.try_extract_tensor::<f32>() {
            ensure!(
                data.len() <= MAX_TENSOR_BYTES / 4,
                "output exceeds spike memory limit"
            );
            ensure!(
                data.iter().all(|value| value.is_finite()),
                "non-finite tensor output"
            );
            (
                "f32",
                shape,
                data.iter()
                    .flat_map(|value| value.to_le_bytes())
                    .collect::<Vec<_>>(),
            )
        } else if let Ok((shape, data)) = value.try_extract_tensor::<i64>() {
            ensure!(
                data.len() <= MAX_TENSOR_BYTES / 8,
                "output exceeds spike memory limit"
            );
            (
                "i64",
                shape,
                data.iter()
                    .flat_map(|value| value.to_le_bytes())
                    .collect::<Vec<_>>(),
            )
        } else {
            bail!("unsupported output tensor type for {name}");
        };
        let shape = shape
            .iter()
            .map(|&dim| usize::try_from(dim).context("invalid output dimension"))
            .collect::<Result<Vec<_>>>()?;
        let item_bytes = if dtype == "f32" { 4 } else { 8 };
        ensure!(
            tensor_byte_count(&shape, item_bytes)? == bytes.len(),
            "invalid output tensor size"
        );
        fs::write(output.join(&file), bytes)?;
        outputs.push(TensorFile {
            name: name.to_owned(),
            dtype: dtype.to_owned(),
            shape,
            file,
        });
    }
    let result = RunResult {
        outputs,
        inference_ms,
        runtime_info: ort::info().to_owned(),
    };
    fs::write(
        output.join("result.json"),
        serde_json::to_vec_pretty(&result)?,
    )?;
    println!("Native CPU inference completed: {:.3} ms", inference_ms);
    Ok(())
}

fn validate_outputs(values: &SessionOutputs<'_>) -> Result<()> {
    for (name, value) in values.iter() {
        let (shape, len, item_bytes) = if let Ok((shape, data)) = value.try_extract_tensor::<f32>()
        {
            ensure!(
                data.iter().all(|v| v.is_finite()),
                "non-finite tensor output"
            );
            (shape, data.len(), 4)
        } else if let Ok((shape, data)) = value.try_extract_tensor::<i64>() {
            (shape, data.len(), 8)
        } else {
            bail!("unsupported output tensor type for {name}");
        };
        let shape = shape
            .iter()
            .map(|&d| usize::try_from(d).context("invalid output dimension"))
            .collect::<Result<Vec<_>>>()?;
        ensure!(
            tensor_byte_count(&shape, item_bytes)? == len * item_bytes,
            "invalid output tensor size"
        );
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_zero_overflow_and_excessive_tensor_shapes() -> Result<()> {
        assert_eq!(tensor_byte_count(&[1, 3, 640, 640], 4)?, 4_915_200);
        for shape in [
            &[][..],
            &[0][..],
            &[usize::MAX, 2][..],
            &[4096, 4096, 3][..],
        ] {
            assert!(tensor_byte_count(shape, 4).is_err());
        }
        Ok(())
    }

    #[test]
    fn rejects_parent_and_absolute_tensor_paths() -> Result<()> {
        let directory = std::env::current_dir()?;
        assert!(tensor_path(&directory, "../input.bin").is_err());
        assert!(tensor_path(&directory, "").is_err());
        assert!(tensor_path(&directory, &directory.to_string_lossy()).is_err());
        Ok(())
    }

    #[test]
    fn rejects_tensor_file_size_and_unsupported_dtype_before_inference() -> Result<()> {
        let directory = std::env::current_dir()?.canonicalize()?;
        let mut entry = TensorFile {
            name: "images".to_owned(),
            dtype: "f32".to_owned(),
            shape: vec![1],
            file: "Cargo.toml".to_owned(),
        };
        assert!(read_tensor(&directory, &entry).is_err());
        entry.dtype = "f64".to_owned();
        assert!(read_tensor(&directory, &entry).is_err());
        Ok(())
    }

    #[test]
    fn refuses_output_overwrite_before_loading_native_runtime() -> Result<()> {
        let directory = std::env::current_dir()?;
        let file = directory.join("Cargo.toml");
        assert!(matches!(run(&file, &file, &file, &directory),
            Err(error) if error.to_string().contains("output directory already exists")));
        Ok(())
    }

    #[test]
    fn test_device_provider_initialization() -> Result<()> {
        let dll = Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("../../../build/native-editor-story-incremental-stage-01/onnxruntime.dll")
            .canonicalize()
            .context("missing staged onnxruntime.dll")?;
        let local_app_data =
            PathBuf::from(std::env::var_os("LOCALAPPDATA").context("LOCALAPPDATA is unavailable")?);
        let model = local_app_data
            .join("Moxzk/models/detection/detector-v4-s_int8.onnx")
            .canonicalize()
            .context("missing detector model")?;

        let cpu_session = open_session_with_provider(&dll, &model, ProviderPreference::Cpu);
        println!("CPU session: is_ok={}", cpu_session.is_ok());
        assert!(
            cpu_session.is_ok(),
            "CPU session failed: {:?}",
            cpu_session.err()
        );

        let cuda_session = open_session_with_provider(&dll, &model, ProviderPreference::Cuda);
        println!("CUDA session: is_ok={}", cuda_session.is_ok());

        let dml_session = open_session_with_provider(&dll, &model, ProviderPreference::DirectMl);
        println!("DirectML session: is_ok={}", dml_session.is_ok());

        let auto_session = open_session_with_provider(&dll, &model, ProviderPreference::Auto);
        println!("Auto session: is_ok={}", auto_session.is_ok());
        assert!(
            auto_session.is_ok(),
            "Auto session failed: {:?}",
            auto_session.err()
        );

        for (provider, available, name) in [
            (
                ProviderPreference::StrictCuda,
                CUDAExecutionProvider::default().is_available()?,
                "strict CUDA unavailable",
            ),
            (
                ProviderPreference::StrictDirectMl,
                DirectMLExecutionProvider::default().is_available()?,
                "strict DirectML unavailable",
            ),
        ] {
            if !available {
                let error = match open_session_with_provider(&dll, &model, provider) {
                    Ok(_) => bail!("unsupported strict provider silently created a session"),
                    Err(error) => error,
                };
                assert!(
                    error.to_string().contains(name),
                    "unexpected error: {error:#}"
                );
            }
        }

        Ok(())
    }
}
