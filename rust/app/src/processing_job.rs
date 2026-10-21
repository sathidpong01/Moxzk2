//! One owned processing worker; the UI remains responsible for stale-result rejection.
use crate::translation_image::VisualInput;
use crate::translation_job::{Config, TranslationService};
use anyhow::{Context, Result};
use image::RgbImage;
use moxzk_ocr_spike::{Block, OcrEngine, OcrResult};
use moxzk_pipeline_spike::{TextBlock, detection::detect_page};
use moxzk_pipeline_spike::{
    clean::{CleanPage, clean_page},
    masks::generate_mask,
};
use moxzk_translation_spike::{
    TranslationRequest,
    service::{TranslationOptions, TranslationOutcome},
};
use moxzk_vision_spike::images::HDConfig;
use moxzk_vision_spike::{Cancelled, JobCancellation, images::VisionSession};
use std::{
    any::Any,
    panic::{AssertUnwindSafe, catch_unwind},
    path::PathBuf,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::{Receiver, SyncSender, sync_channel},
    },
    thread::{self, JoinHandle},
};

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ProcessingStamp {
    pub project_epoch: u64,
    pub page_key: String,
    pub revision: u64,
}

pub enum Operation {
    Detect {
        model: PathBuf,
    },
    Ocr {
        engine: String,
        models: PathBuf,
        blocks: Vec<Block>,
        lapack_dll: Option<PathBuf>,
    },
    Clean {
        engine: String,
        model: PathBuf,
        blocks: Vec<TextBlock>,
        config: HDConfig,
    },
}

pub struct ProcessingInput {
    pub stamp: ProcessingStamp,
    pub image: RgbImage,
    pub dll: PathBuf,
    pub operation: Operation,
    pub use_gpu: bool,
}

pub enum ProcessingOutput {
    Detected(Vec<TextBlock>),
    Recognized(OcrResult),
    OneOcrRecognized(Vec<crate::oneocr_job::BlockResult>),
    Cleaned(CleanPage),
    Translated(TranslationOutcome),
    StoryRebuilt(moxzk_translation_spike::story::StoryRebuildResult),
    StoryCheckpoint(Vec<(String, moxzk_translation_spike::context::StoryRecord)>),
    CorrectionSuggested(moxzk_translation_spike::context::CorrectionSuggestion),
    ReviewSuggested(Vec<moxzk_translation_spike::review::ReviewProposal>),
}

pub struct ProcessingCompletion {
    pub stamp: ProcessingStamp,
    pub result: Result<ProcessingOutput>,
    pub cancelled: bool,
    pub cancellation_error: Option<String>,
    pub retry_input: Option<ProcessingInput>,
}

enum Event {
    Ready(JobCancellation),
    Done,
}

pub struct ProcessingJob {
    stamp: ProcessingStamp,
    cancelled: Arc<AtomicBool>,
    token: Option<JobCancellation>,
    events: Receiver<Event>,
    handle: Option<JoinHandle<ProcessingCompletion>>,
    cancellation_error: Option<String>,
    cancel_attempted: bool,
}

impl ProcessingJob {
    pub fn spawn_story_checkpoint(
        stamp: ProcessingStamp,
        group: moxzk_translation_spike::story::StoryGroup,
        target_lang: String,
        notes: String,
        config: Config,
        options: TranslationOptions,
        service: TranslationService,
    ) -> Result<Self> {
        Self::spawn_with(stamp, move |cancelled, _| {
            check(cancelled)?;
            let records = service.extract_story_checkpoint(
                &group,
                &target_lang,
                &notes,
                &config,
                &options,
                cancelled,
            )?;
            check(cancelled)?;
            Ok(ProcessingOutput::StoryCheckpoint(records))
        })
    }

    pub fn spawn_correction(
        stamp: ProcessingStamp,
        request: moxzk_translation_spike::correction::CorrectionRequest,
        config: Config,
        options: TranslationOptions,
        service: TranslationService,
    ) -> Result<Self> {
        Self::spawn_with(stamp, move |cancelled, _| {
            check(cancelled)?;
            let suggestion = service.suggest_correction(&request, &config, &options, cancelled)?;
            check(cancelled)?;
            Ok(ProcessingOutput::CorrectionSuggested(suggestion))
        })
    }

    pub fn spawn_review(
        stamp: ProcessingStamp,
        request: moxzk_translation_spike::review::ReviewRequest,
        config: Config,
        options: TranslationOptions,
        service: TranslationService,
    ) -> Result<Self> {
        Self::spawn_with(stamp, move |cancelled, _| {
            check(cancelled)?;
            let proposals = service.review_translations(&request, &config, &options, cancelled)?;
            check(cancelled)?;
            Ok(ProcessingOutput::ReviewSuggested(proposals))
        })
    }

    pub fn spawn_story_rebuild(
        stamp: ProcessingStamp,
        pages: Vec<moxzk_translation_spike::context::ContextPage>,
        target_lang: String,
        notes: String,
        config: Config,
        options: TranslationOptions,
        service: TranslationService,
    ) -> Result<Self> {
        Self::spawn_with(stamp, move |cancelled, _| {
            check(cancelled)?;
            let outcome = service.rebuild_story(
                &pages,
                &target_lang,
                &notes,
                &config,
                &options,
                cancelled,
            )?;
            check(cancelled)?;
            Ok(ProcessingOutput::StoryRebuilt(outcome))
        })
    }

    pub fn spawn_translation(
        stamp: ProcessingStamp,
        request: TranslationRequest,
        config: Config,
        options: TranslationOptions,
        service: TranslationService,
        visual: Option<Result<VisualInput>>,
    ) -> Result<Self> {
        Self::spawn_with(stamp, move |cancelled, _| {
            check(cancelled)?;
            let outcome =
                service.execute(&request, &config, &options, cancelled, visual.as_ref())?;
            check(cancelled)?;
            Ok(ProcessingOutput::Translated(outcome))
        })
    }

    pub fn spawn(input: ProcessingInput) -> Result<Self> {
        Self::spawn_attempt(input, Self::process)
    }

    fn spawn_attempt(
        input: ProcessingInput,
        process: impl FnOnce(
            &ProcessingInput,
            &AtomicBool,
            &SyncSender<Event>,
        ) -> Result<ProcessingOutput>
        + Send
        + 'static,
    ) -> Result<Self> {
        let stamp = input.stamp.clone();
        Self::spawn_with_retry(stamp, move |cancelled, events| {
            let result = process(&input, cancelled, events);
            let retry = input.use_gpu
                && !cancelled.load(Ordering::Acquire)
                && result
                    .as_ref()
                    .err()
                    .is_some_and(moxzk_vision_spike::recoverable_gpu_failure);
            (result, retry.then_some(input))
        })
    }

    fn process(
        input: &ProcessingInput,
        cancelled: &AtomicBool,
        events: &SyncSender<Event>,
    ) -> Result<ProcessingOutput> {
        check(cancelled)?;
        let provider = if input.use_gpu {
            moxzk_vision_spike::ProviderPreference::Auto
        } else {
            moxzk_vision_spike::ProviderPreference::Cpu
        };
        match &input.operation {
            Operation::Detect { model } => {
                let mut session =
                    VisionSession::open_with_device(&input.dll, model, "detector", provider)?;
                let token = publish_token(cancelled, events)?;
                let blocks = detect_page(&mut session, &input.image, &token)?;
                check(cancelled)?;
                token.check()?;
                Ok(ProcessingOutput::Detected(blocks))
            }
            Operation::Ocr {
                engine,
                models,
                blocks,
                lapack_dll,
            } => {
                if engine == "oneocr" {
                    let helper = input
                        .dll
                        .parent()
                        .context("missing runtime directory")?
                        .join("moxzk-oneocr-worker.exe");
                    let result =
                        crate::oneocr_job::recognize(&helper, &input.image, blocks, cancelled)?;
                    check(cancelled)?;
                    return Ok(ProcessingOutput::OneOcrRecognized(result));
                }
                #[cfg(test)]
                let profile_directory =
                    std::env::var_os("MOXZK_OCR_WORKER_PROFILE_DIRECTORY").map(PathBuf::from);
                #[cfg(test)]
                let mut engine = if let Some(directory) = &profile_directory {
                    OcrEngine::open_with_profile(
                        &input.dll,
                        models,
                        engine,
                        lapack_dll.as_deref(),
                        provider,
                        directory,
                    )?
                } else {
                    OcrEngine::open(&input.dll, models, engine, lapack_dll.as_deref(), provider)?
                };
                #[cfg(not(test))]
                let mut engine =
                    OcrEngine::open(&input.dll, models, engine, lapack_dll.as_deref(), provider)?;
                let token = publish_token(cancelled, events)?;
                let result = engine.recognize(&input.image, blocks, &token)?;
                check(cancelled)?;
                token.check()?;
                #[cfg(test)]
                if let Some(directory) = &profile_directory {
                    use std::io::Write;
                    let profiles = engine.end_profiling()?;
                    let evidence = serde_json::json!({
                        "app_provider_policy": provider,
                        "profiles": profiles,
                        "performance_claim": false,
                        "scope": "successful actual ProcessingJob OCR sessions; profiling enabled"
                    });
                    std::fs::OpenOptions::new()
                        .write(true)
                        .create_new(true)
                        .open(directory.join("worker-profile.json"))?
                        .write_all(&serde_json::to_vec_pretty(&evidence)?)?;
                }
                Ok(ProcessingOutput::Recognized(result))
            }
            Operation::Clean {
                engine,
                model,
                blocks,
                config,
            } => {
                moxzk_vision_spike::initialize_runtime(&input.dll)?;
                let token = publish_token(cancelled, events)?;
                let mask = generate_mask(&input.image, blocks, 5, &|| token.is_cancelled())?;
                let mut session = None;
                let result = clean_page(
                    &input.image,
                    &mask,
                    blocks,
                    &mut |image, mask, config, job| {
                        check(cancelled)?;
                        if session.is_none() {
                            session = Some(VisionSession::open_with_device(
                                &input.dll, model, engine, provider,
                            )?);
                        }
                        session
                            .as_mut()
                            .context("cleaner session was not opened")?
                            .process(image, Some(mask), config, job)?
                            .image
                            .context("cleaner returned no RGB image")
                    },
                    *config,
                    &token,
                )?;
                check(cancelled)?;
                token.check()?;
                Ok(ProcessingOutput::Cleaned(result))
            }
        }
    }

    fn spawn_with(
        stamp: ProcessingStamp,
        process: impl FnOnce(&AtomicBool, &SyncSender<Event>) -> Result<ProcessingOutput>
        + Send
        + 'static,
    ) -> Result<Self> {
        Self::spawn_with_retry(stamp, move |cancelled, events| {
            (process(cancelled, events), None)
        })
    }

    fn spawn_with_retry(
        stamp: ProcessingStamp,
        process: impl FnOnce(
            &AtomicBool,
            &SyncSender<Event>,
        ) -> (Result<ProcessingOutput>, Option<ProcessingInput>)
        + Send
        + 'static,
    ) -> Result<Self> {
        let cancelled = Arc::new(AtomicBool::new(false));
        let worker_cancelled = Arc::clone(&cancelled);
        let worker_stamp = stamp.clone();
        let (sender, events) = sync_channel(2);
        let handle = thread::Builder::new()
            .name("moxzk-processing".into())
            .spawn(move || {
                let (result, retry_input) =
                    catch_unwind(AssertUnwindSafe(|| process(&worker_cancelled, &sender)))
                        .unwrap_or_else(|panic| {
                            (
                                Err(anyhow::anyhow!(
                                    "processing worker panicked: {}",
                                    panic_text(&*panic)
                                )),
                                None,
                            )
                        });
                // Native sessions and scratch buffers are gone; only eligible retry inputs remain.
                let _ = sender.try_send(Event::Done);
                ProcessingCompletion {
                    stamp: worker_stamp,
                    result,
                    cancelled: worker_cancelled.load(Ordering::Acquire),
                    cancellation_error: None,
                    retry_input,
                }
            })
            .context("start processing worker")?;
        Ok(Self {
            stamp,
            cancelled,
            token: None,
            events,
            handle: Some(handle),
            cancellation_error: None,
            cancel_attempted: false,
        })
    }

    /// Records cancellation immediately, even before the native runtime opens.
    pub fn cancel(&mut self) -> Result<()> {
        self.cancelled.store(true, Ordering::Release);
        self.cancel_native()
    }

    fn cancel_native(&mut self) -> Result<()> {
        if let Some(token) = &self.token
            && !self.cancel_attempted
        {
            self.cancel_attempted = true;
            token.cancel().inspect_err(|error| {
                self.cancellation_error
                    .get_or_insert_with(|| format!("{error:#}"));
            })?;
        }
        Ok(())
    }

    /// Returns once, only after the worker thread has finished; never waits for it.
    pub fn poll(&mut self) -> Option<ProcessingCompletion> {
        while let Ok(event) = self.events.try_recv() {
            self.ingest(event);
        }
        if !self.handle.as_ref()?.is_finished() {
            return None;
        }
        self.finish()
    }

    fn ingest(&mut self, event: Event) {
        if let Event::Ready(token) = event {
            self.token = Some(token);
            if self.cancelled.load(Ordering::Acquire) {
                // Failure remains attached to completion even if the caller stops polling.
                let _ = self.cancel_native();
            }
        }
    }

    fn finish(&mut self) -> Option<ProcessingCompletion> {
        let mut completion = match self.handle.take()?.join() {
            Ok(completion) => completion,
            Err(panic) => ProcessingCompletion {
                stamp: self.stamp.clone(),
                result: Err(anyhow::anyhow!(
                    "processing thread panicked: {}",
                    panic_text(&*panic)
                )),
                cancelled: false,
                cancellation_error: None,
                retry_input: None,
            },
        };
        completion.cancelled |= self.cancelled.load(Ordering::Acquire);
        if completion.cancelled {
            completion.retry_input = None;
        }
        if completion.cancelled && completion.result.is_ok() {
            completion.result = Err(Cancelled.into());
        }
        completion.cancellation_error = self.cancellation_error.take();
        self.token = None;
        Some(completion)
    }
}

impl Drop for ProcessingJob {
    fn drop(&mut self) {
        if self.handle.is_none() {
            return;
        }
        let _ = self.cancel();
        // Ready may arrive after cancellation; receive it before waiting on native work.
        while let Ok(event) = self.events.recv() {
            self.ingest(event);
        }
        // Shutdown must retain DLL/runtime ownership until the worker exits.
        if let Some(completion) = self.finish() {
            if let Err(error) = completion.result
                && !error.is::<Cancelled>()
            {
                eprintln!("unconsumed processing error: {error:#}");
            }
            if let Some(error) = completion.cancellation_error {
                eprintln!("processing cancellation error: {error}");
            }
        }
    }
}

fn publish_token(cancelled: &AtomicBool, events: &SyncSender<Event>) -> Result<JobCancellation> {
    let token = JobCancellation::new()?;
    // Exactly two events fit even when the UI never polls again.
    let _ = events.try_send(Event::Ready(token.clone()));
    if cancelled.load(Ordering::Acquire) {
        token
            .cancel()
            .context("cancel processing after initialization")?;
    }
    check(cancelled)?;
    token.check()?;
    Ok(token)
}

fn check(cancelled: &AtomicBool) -> Result<()> {
    if cancelled.load(Ordering::Acquire) {
        return Err(Cancelled.into());
    }
    Ok(())
}

fn panic_text(panic: &(dyn Any + Send)) -> &str {
    panic
        .downcast_ref::<String>()
        .map(String::as_str)
        .or_else(|| panic.downcast_ref::<&str>().copied())
        .unwrap_or("non-string panic")
}

#[cfg(test)]
mod tests {
    use super::*;
    use moxzk_translation_spike::{TextBlock as TranslationBlock, providers::CustomConfig};
    use std::sync::mpsc::channel;

    fn stamp() -> ProcessingStamp {
        ProcessingStamp {
            project_epoch: 7,
            page_key: "page-id".into(),
            revision: 19,
        }
    }

    fn completed(job: &mut ProcessingJob) -> ProcessingCompletion {
        let deadline = std::time::Instant::now() + std::time::Duration::from_secs(5);
        loop {
            if let Some(completion) = job.poll() {
                return completion;
            }
            assert!(
                std::time::Instant::now() < deadline,
                "worker did not finish"
            );
            thread::yield_now();
        }
    }

    fn translation_input() -> (TranslationRequest, Config, TranslationOptions) {
        (
            TranslationRequest {
                page_id: "page-id".into(),
                revision: 19,
                source_lang: "English".into(),
                target_lang: "Thai".into(),
                blocks: vec![TranslationBlock {
                    block_id: "block-id".into(),
                    source: "Hello".into(),
                    translation: "Manual text".into(),
                    story_generated_translation: None,
                }],
            },
            Config::Custom(CustomConfig {
                api_url: "http://127.0.0.1:1/v1".into(),
                model: "unused".into(),
                api_key: String::new(),
                timeout_seconds: 1,
            }),
            TranslationOptions {
                start_local_service: false,
                ..Default::default()
            },
        )
    }

    fn retry_fixture(use_gpu: bool) -> ProcessingInput {
        ProcessingInput {
            stamp: stamp(),
            image: RgbImage::from_pixel(2, 3, image::Rgb([17, 29, 43])),
            dll: "fixture-runtime.dll".into(),
            operation: Operation::Detect {
                model: "fixture-detector.onnx".into(),
            },
            use_gpu,
        }
    }

    fn gpu_failure() -> anyhow::Error {
        ort::Error::new_with_code(
            ort::error::ErrorCode::GenericFailure,
            "DML GPU readback failed with HRESULT 0x887A0005: device removed",
        )
        .into()
    }

    #[test]
    fn gpu_retry_retains_original_input_after_worker_resources_drop() -> Result<()> {
        struct Owned(std::sync::mpsc::Sender<()>, std::sync::mpsc::Receiver<()>);
        impl Drop for Owned {
            fn drop(&mut self) {
                let _ = self.0.send(());
                let _ = self.1.recv();
            }
        }
        let input = retry_fixture(true);
        let pixels = input.image.as_raw().as_ptr() as usize;
        let (entered, dropping) = channel();
        let (release, wait) = channel();
        let owned = Owned(entered, wait);
        let mut job = ProcessingJob::spawn_attempt(input, move |input, _, _| {
            let _owned = owned;
            assert_eq!(input.image.as_raw().as_ptr() as usize, pixels);
            Err(gpu_failure().context("synthetic detection"))
        })?;
        dropping.recv_timeout(std::time::Duration::from_secs(5))?;
        let pending = job.poll().is_none();
        release.send(())?;
        assert!(pending);
        let done = completed(&mut job);
        assert!(done.result.is_err() && !done.cancelled);
        assert_eq!(done.stamp, stamp());
        let retained = done.retry_input.context("missing eligible retry input")?;
        assert_eq!(retained.image.as_raw().as_ptr() as usize, pixels);
        assert_eq!(retained.image.dimensions(), (2, 3));
        assert!(retained.image.pixels().all(|pixel| pixel.0 == [17, 29, 43]));
        assert_eq!(retained.stamp, stamp());
        assert_eq!(retained.dll, PathBuf::from("fixture-runtime.dll"));
        assert!(retained.use_gpu);
        let Operation::Detect { model } = retained.operation else {
            anyhow::bail!("operation changed");
        };
        assert_eq!(model, PathBuf::from("fixture-detector.onnx"));
        Ok(())
    }

    #[test]
    fn cpu_cancelled_unknown_and_successful_attempts_do_not_retain_retry_input() -> Result<()> {
        for case in 0..5 {
            let mut job =
                ProcessingJob::spawn_attempt(retry_fixture(case != 0), move |_, cancelled, _| {
                    match case {
                        0 => Err(gpu_failure()),
                        1 => Err(gpu_failure().context(Cancelled)),
                        2 => Err(anyhow::anyhow!("unknown inference failure")),
                        3 => Ok(ProcessingOutput::Detected(vec![])),
                        _ => {
                            cancelled.store(true, Ordering::Release);
                            Err(gpu_failure())
                        }
                    }
                })?;
            assert!(completed(&mut job).retry_input.is_none(), "case {case}");
        }
        Ok(())
    }

    #[test]
    fn cancellation_after_gpu_failure_discards_owned_retry_input() -> Result<()> {
        let mut job =
            ProcessingJob::spawn_attempt(retry_fixture(true), |_, _, _| Err(gpu_failure()))?;
        let deadline = std::time::Instant::now() + std::time::Duration::from_secs(5);
        while !job.handle.as_ref().context("missing worker")?.is_finished() {
            anyhow::ensure!(
                std::time::Instant::now() < deadline,
                "worker did not finish"
            );
            thread::yield_now();
        }
        job.cancel()?;
        let done = completed(&mut job);
        assert!(done.cancelled && done.retry_input.is_none());
        assert!(done.result.is_err());
        Ok(())
    }

    #[test]
    fn translation_noop_reuses_service_without_connecting() -> Result<()> {
        let service = TranslationService::default();
        let (request, config, options) = translation_input();
        for from_cache in [false, true] {
            let mut job = ProcessingJob::spawn_translation(
                stamp(),
                request.clone(),
                config.clone(),
                options.clone(),
                service.clone(),
                None,
            )?;
            let completion = completed(&mut job);
            let ProcessingOutput::Translated(outcome) = completion.result? else {
                panic!("translation worker returned another operation");
            };
            assert_eq!(completion.stamp, stamp());
            assert_eq!(outcome.request_count, 0);
            assert_eq!(outcome.from_cache, from_cache);
            assert!(job.poll().is_none());
        }
        Ok(())
    }

    #[test]
    fn translation_immediate_cancel_suppresses_publication() -> Result<()> {
        let (request, config, options) = translation_input();
        let mut job = ProcessingJob::spawn_translation(
            stamp(),
            request,
            config,
            options,
            TranslationService::default(),
            None,
        )?;
        job.cancel()?;
        let completion = completed(&mut job);
        assert!(completion.cancelled && completion.result.is_err() && completion.stamp == stamp());
        Ok(())
    }

    #[test]
    fn correction_cancelled_before_completion_cannot_publish_review() -> Result<()> {
        let (release, wait) = channel();
        let mut job = ProcessingJob::spawn_with(stamp(), move |_, _| {
            wait.recv()?;
            Ok(ProcessingOutput::CorrectionSuggested(
                moxzk_translation_spike::context::CorrectionSuggestion {
                    kind: "note".into(),
                    text: "A proposed conditional guideline.".into(),
                },
            ))
        })?;
        job.cancel()?;
        release.send(())?;
        let completion = completed(&mut job);
        assert!(completion.cancelled && completion.result.is_err() && completion.stamp == stamp());
        Ok(())
    }

    #[test]
    fn preinitialization_cancel_suppresses_success_and_preserves_stamp() -> Result<()> {
        let (release, wait) = channel();
        let mut job = ProcessingJob::spawn_with(stamp(), move |_, _| {
            wait.recv()?;
            Ok(ProcessingOutput::Detected(vec![]))
        })?;
        job.cancel()?;
        job.cancel()?;
        release.send(())?;
        let completion = completed(&mut job);
        assert!(completion.cancelled && completion.result.is_err() && completion.stamp == stamp());
        assert!(job.poll().is_none());
        Ok(())
    }

    #[test]
    fn panic_is_returned_as_error() -> Result<()> {
        let mut job = ProcessingJob::spawn_with(stamp(), |_, _| panic!("synthetic panic"))?;
        assert!(
            completed(&mut job)
                .result
                .is_err_and(|e| e.to_string().contains("synthetic panic"))
        );
        Ok(())
    }

    #[test]
    fn completion_waits_for_processing_resources_to_drop() -> Result<()> {
        struct Owned(std::sync::mpsc::Sender<()>, Receiver<()>);
        impl Drop for Owned {
            fn drop(&mut self) {
                let _ = self.0.send(());
                let _ = self.1.recv();
            }
        }
        let (entered, dropping) = channel();
        let (release, wait) = channel();
        let owned = Owned(entered, wait);
        let mut job = ProcessingJob::spawn_with(stamp(), move |_, _| {
            let _owned = owned;
            Ok(ProcessingOutput::Detected(vec![]))
        })?;
        dropping.recv_timeout(std::time::Duration::from_secs(5))?;
        let pending = job.poll().is_none();
        release.send(())?;
        assert!(pending && completed(&mut job).result.is_ok());
        Ok(())
    }

    #[test]
    fn drop_waits_for_owned_resources_without_polling() -> Result<()> {
        struct Owned(Arc<AtomicBool>);
        impl Drop for Owned {
            fn drop(&mut self) {
                self.0.store(true, Ordering::Release);
            }
        }
        let dropped = Arc::new(AtomicBool::new(false));
        let owned = Owned(Arc::clone(&dropped));
        let job = ProcessingJob::spawn_with(stamp(), move |cancelled, _| {
            let _owned = owned;
            while !cancelled.load(Ordering::Acquire) {
                thread::yield_now();
            }
            Ok(ProcessingOutput::Detected(vec![]))
        })?;
        drop(job);
        assert!(dropped.load(Ordering::Acquire));
        Ok(())
    }

    #[test]
    #[ignore = "real OCR/runtime/GPU fixture; run alone under an external process timeout"]
    fn real_ocr_worker_cancel_lifecycle() -> Result<()> {
        real_ocr_worker_probe(false)
    }

    #[test]
    #[ignore = "real OCR/runtime/GPU fixture; run alone under an external process timeout"]
    fn real_ocr_worker_provider_profile() -> Result<()> {
        real_ocr_worker_probe(true)
    }

    fn real_ocr_worker_probe(profile_only: bool) -> Result<()> {
        use serde_json::{Value, json};
        use std::{
            fs,
            io::Write,
            time::{Duration, Instant},
        };

        fn path(name: &str) -> Result<PathBuf> {
            fs::canonicalize(std::env::var_os(name).with_context(|| format!("missing {name}"))?)
                .with_context(|| format!("resolve {name}"))
        }
        fn semantic(value: &mut Value) {
            match value {
                Value::Object(map) => {
                    for key in [
                        "inference_ms",
                        "preprocessing_file",
                        "logits_file",
                        "probability_file",
                    ] {
                        map.remove(key);
                    }
                    for child in map.values_mut() {
                        semantic(child);
                    }
                }
                Value::Array(values) => values.iter_mut().for_each(semantic),
                _ => {}
            }
        }
        fn wait(job: &mut ProcessingJob) -> Result<ProcessingCompletion> {
            let deadline = Instant::now() + Duration::from_secs(120);
            loop {
                if let Some(done) = job.poll() {
                    return Ok(done);
                }
                anyhow::ensure!(
                    Instant::now() < deadline,
                    "worker completion deadline exceeded; external timeout must bound Drop"
                );
                thread::sleep(Duration::from_millis(1));
            }
        }

        let report_path = PathBuf::from(
            std::env::var_os("MOXZK_OCR_LIFECYCLE_REPORT")
                .context("missing MOXZK_OCR_LIFECYCLE_REPORT")?,
        );
        let mut report_file = fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&report_path)?;
        let mut report = json!({"passed": false, "scope": if profile_only {
            "successful actual ProcessingJob provider profile; no cancellation or timing claim"
        } else {
            "actual ProcessingJob cancellation through session teardown and fresh-worker recovery"
        }, "attempts": []});
        let result = (|| -> Result<()> {
            let profile_directory =
                std::env::var_os("MOXZK_OCR_WORKER_PROFILE_DIRECTORY").map(PathBuf::from);
            anyhow::ensure!(
                profile_only == profile_directory.is_some(),
                "profile probe requires MOXZK_OCR_WORKER_PROFILE_DIRECTORY; timed lifecycle requires it unset"
            );
            let request_path = path("MOXZK_OCR_LIFECYCLE_REQUEST")?;
            let dll = path("MOXZK_OCR_LIFECYCLE_DLL")?;
            let models = path("MOXZK_OCR_LIFECYCLE_MODELS")?;
            let expected_path = path("MOXZK_OCR_LIFECYCLE_EXPECTED")?;
            let bindings_path = path("MOXZK_OCR_LIFECYCLE_BINDINGS")?;
            let provider = std::env::var("MOXZK_OCR_LIFECYCLE_PROVIDER")?;
            anyhow::ensure!(
                matches!(provider.as_str(), "cpu" | "auto"),
                "actual app supports only cpu/auto; do not label Auto as a forced GPU provider"
            );
            let request: Value = serde_json::from_slice(&fs::read(&request_path)?)?;
            let engine = request["engine"]
                .as_str()
                .context("missing engine")?
                .to_owned();
            anyhow::ensure!(
                engine == "manga" || engine.starts_with("paddle-"),
                "Manga/Paddle fixture required"
            );
            let parent = request_path.parent().context("request parent")?;
            let rgb_path = fs::canonicalize(
                parent.join(request["rgb_file"].as_str().context("missing rgb_file")?),
            )?;
            let width = u32::try_from(request["width"].as_u64().context("missing width")?)?;
            let height = u32::try_from(request["height"].as_u64().context("missing height")?)?;
            let image = RgbImage::from_raw(width, height, fs::read(&rgb_path)?)
                .context("RGB dimensions mismatch")?;
            let blocks: Vec<Block> = serde_json::from_value(request["blocks"].clone())?;
            let lapack_dll = request["lapack_dll"]
                .as_str()
                .map(|p| fs::canonicalize(parent.join(p)))
                .transpose()?;
            let mut expected: Value = serde_json::from_slice(&fs::read(&expected_path)?)?;
            semantic(&mut expected);
            report["inputs"] = json!({"request": request_path, "rgb": rgb_path, "dll": dll, "models": models,
                "expected": expected_path, "engine": engine, "app_provider_policy": provider, "lapack_dll": lapack_dll,
                "source": concat!(env!("CARGO_MANIFEST_DIR"), "/src/processing_job.rs"),
                "binary": std::env::current_exe()?, "bindings_file": bindings_path});
            report["external_bindings"] = serde_json::from_slice(&fs::read(bindings_path)?)?;
            report["binding_note"] = "External driver must validate before/after hashes and actual provider; this test records app policy only".into();
            let spawn = || {
                ProcessingJob::spawn(ProcessingInput {
                    stamp: stamp(),
                    image: image.clone(),
                    dll: dll.clone(),
                    use_gpu: provider == "auto",
                    operation: Operation::Ocr {
                        engine: engine.clone(),
                        models: models.clone(),
                        blocks: blocks.clone(),
                        lapack_dll: lapack_dll.clone(),
                    },
                })
            };
            if let Some(directory) = profile_directory {
                let mut job = spawn()?;
                let done = wait(&mut job)?;
                anyhow::ensure!(
                    !done.cancelled && done.cancellation_error.is_none(),
                    "profile worker was cancelled"
                );
                let ProcessingOutput::Recognized(output) = done.result? else {
                    anyhow::bail!("profile worker returned non-OCR output");
                };
                let mut actual = serde_json::to_value(output)?;
                semantic(&mut actual);
                report["actual"] = actual.clone();
                report["semantic_exact"] = (actual == expected).into();
                let sidecar = fs::canonicalize(directory.join("worker-profile.json"))?;
                report["profile_sidecar"] = json!(sidecar);
                report["profile_evidence"] = serde_json::from_slice(&fs::read(sidecar)?)?;
                report["performance_claim"] = false.into();
                anyhow::ensure!(
                    actual == expected,
                    "profile worker differs from independent expected result"
                );
                report["passed"] = true.into();
                return Ok(());
            }
            for attempt in 0..3 {
                let mut job = spawn()?;
                let started = Instant::now();
                let deadline = started + Duration::from_secs(120);
                loop {
                    anyhow::ensure!(
                        job.poll().is_none(),
                        "worker completed before in-flight inference was observed"
                    );
                    if job
                        .token
                        .as_ref()
                        .is_some_and(JobCancellation::is_inferencing)
                    {
                        break;
                    }
                    anyhow::ensure!(
                        Instant::now() < deadline,
                        "in-flight observation deadline exceeded; external timeout must bound Drop"
                    );
                    thread::yield_now();
                }
                let cancel_entry = Instant::now();
                let cancel_result = job.cancel();
                let cancel_return_ms = cancel_entry.elapsed().as_secs_f64() * 1000.0;
                let done = wait(&mut job)?;
                let completion_ms = cancel_entry.elapsed().as_secs_f64() * 1000.0;
                let typed_cancelled = done
                    .result
                    .as_ref()
                    .err()
                    .is_some_and(|e| e.is::<Cancelled>());
                let native_termination = done
                    .result
                    .as_ref()
                    .err()
                    .is_some_and(|e| format!("{e:#}").to_lowercase().contains("terminate"));
                let record = json!({"attempt": attempt + 1, "observed_inferencing": true,
                    "spawn_to_cancel_entry_ms": cancel_entry.duration_since(started).as_secs_f64() * 1000.0,
                    "cancel_method_ms": cancel_return_ms,
                    "spawn_to_cancel_return_ms": cancel_entry.duration_since(started).as_secs_f64() * 1000.0 + cancel_return_ms,
                    "cancel_to_poll_completion_ms": completion_ms,
                    "poll_interval_ms": 1, "cancel_error": cancel_result.as_ref().err().map(|e| format!("{e:#}")),
                    "completion_error": done.result.as_ref().err().map(|e| format!("{e:#}")),
                    "cancellation_error": done.cancellation_error, "typed_cancelled": typed_cancelled, "native_termination": native_termination,
                    "cancelled": done.cancelled, "no_output": done.result.is_err(), "within_200ms": completion_ms < 200.0});
                report["attempts"]
                    .as_array_mut()
                    .context("attempts array")?
                    .push(record);
                cancel_result?;
                anyhow::ensure!(
                    typed_cancelled
                        && native_termination
                        && done.cancelled
                        && done.cancellation_error.is_none(),
                    "expected real native termination and typed cancellation without output or cancellation error"
                );
                let recovery_started = Instant::now();
                let mut recovery = spawn()?;
                let recovered = wait(&mut recovery)?;
                let recovery_ms = recovery_started.elapsed().as_secs_f64() * 1000.0;
                anyhow::ensure!(
                    !recovered.cancelled && recovered.cancellation_error.is_none(),
                    "fresh recovery was cancelled"
                );
                let ProcessingOutput::Recognized(output) = recovered.result? else {
                    anyhow::bail!("recovery returned non-OCR output");
                };
                let mut actual = serde_json::to_value(output)?;
                semantic(&mut actual);
                report["attempts"][attempt]["fresh_recovery_ms"] = recovery_ms.into();
                report["attempts"][attempt]["fresh_recovery_actual"] = actual.clone();
                report["attempts"][attempt]["fresh_recovery_exact"] = (actual == expected).into();
                anyhow::ensure!(
                    actual == expected,
                    "fresh-worker recovery differs from independent expected result"
                );
            }
            anyhow::ensure!(
                report["attempts"]
                    .as_array()
                    .context("attempts array")?
                    .iter()
                    .all(|r| r["within_200ms"] == true),
                "whole-worker cancellation exceeded 200ms; raw failures retained"
            );
            report["passed"] = true.into();
            Ok(())
        })();
        if let Err(error) = &result {
            report["failure"] = format!("{error:#}").into();
        }
        report_file.write_all(&serde_json::to_vec_pretty(&report)?)?;
        result
    }
}
