//! Owned, cancelable Ollama catalog/download work, independent of project pages.
use anyhow::{Context, Result};
use moxzk_translation_spike::{
    OllamaConfig, TranslationError,
    models::{self, ModelCatalog, PullProgress},
    transport::TranslationTransport,
};
use std::{
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    thread::{self, JoinHandle},
};

pub enum ModelOutput {
    Catalog(ModelCatalog),
    Pulled(ModelCatalog),
}

pub struct ModelJob {
    cancelled: Arc<AtomicBool>,
    progress: Arc<Mutex<Option<PullProgress>>>,
    handle: Option<JoinHandle<Result<ModelOutput>>>,
}

impl ModelJob {
    pub fn spawn(config: OllamaConfig, pull: bool) -> Result<Self> {
        Self::start(move |cancelled, progress| {
            let runtime = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .max_blocking_threads(1)
                .build()
                .map_err(|_| TranslationError::Provider)?;
            runtime.block_on(async {
                let transport = TranslationTransport::new(1)?;
                if pull {
                    models::pull(&config, &transport, &cancelled, |value| {
                        if let Ok(mut latest) = progress.lock() {
                            *latest = Some(value);
                        }
                    })
                    .await?;
                    Ok(ModelOutput::Pulled(
                        models::refresh(&config, &transport, &cancelled).await?,
                    ))
                } else {
                    Ok(ModelOutput::Catalog(
                        models::refresh(&config, &transport, &cancelled).await?,
                    ))
                }
            })
        })
    }

    fn start(
        work: impl FnOnce(Arc<AtomicBool>, Arc<Mutex<Option<PullProgress>>>) -> Result<ModelOutput>
        + Send
        + 'static,
    ) -> Result<Self> {
        let cancelled = Arc::new(AtomicBool::new(false));
        let progress = Arc::new(Mutex::new(None));
        let worker_cancelled = Arc::clone(&cancelled);
        let worker_progress = Arc::clone(&progress);
        let handle = thread::Builder::new()
            .name("ollama-models".into())
            .spawn(move || work(worker_cancelled, worker_progress))
            .context("Could not start Ollama model worker")?;
        Ok(Self {
            cancelled,
            progress,
            handle: Some(handle),
        })
    }

    pub fn cancel(&self) {
        self.cancelled.store(true, Ordering::Release);
    }

    pub fn progress(&self) -> Option<PullProgress> {
        self.progress.lock().ok()?.take()
    }

    pub fn poll(&mut self) -> Option<Result<ModelOutput>> {
        if !self.handle.as_ref()?.is_finished() {
            return None;
        }
        let result = self
            .handle
            .take()?
            .join()
            .unwrap_or_else(|_| Err(anyhow::anyhow!("Ollama model worker failed")));
        Some(if self.cancelled.load(Ordering::Acquire) {
            Err(TranslationError::Cancelled.into())
        } else {
            result
        })
    }
}

impl Drop for ModelJob {
    fn drop(&mut self) {
        self.cancel();
        if let Some(handle) = self.handle.take() {
            let _ = handle.join();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{sync::mpsc, time::Duration};

    fn finish(job: &mut ModelJob) -> Result<ModelOutput> {
        let deadline = std::time::Instant::now() + Duration::from_secs(2);
        loop {
            if let Some(result) = job.poll() {
                return result;
            }
            assert!(std::time::Instant::now() < deadline);
            thread::sleep(Duration::from_millis(1));
        }
    }

    fn empty_catalog() -> ModelCatalog {
        ModelCatalog {
            models: vec![],
            capabilities: vec![],
            selected_model: String::new(),
        }
    }

    #[test]
    fn cancelled_completion_never_publishes_success() -> Result<()> {
        let (release, ready) = mpsc::sync_channel(1);
        let mut job = ModelJob::start(move |_, _| {
            ready.recv()?;
            Ok(ModelOutput::Pulled(empty_catalog()))
        })?;
        job.cancel();
        release.send(())?;
        assert_eq!(
            finish(&mut job)
                .err()
                .and_then(|error| error.downcast::<TranslationError>().ok()),
            Some(TranslationError::Cancelled)
        );
        Ok(())
    }

    #[test]
    fn drop_cancels_and_joins_worker_resources() -> Result<()> {
        let released = Arc::new(AtomicBool::new(false));
        let proof = Arc::clone(&released);
        let job = ModelJob::start(move |cancelled, _| {
            while !cancelled.load(Ordering::Acquire) {
                thread::sleep(Duration::from_millis(1));
            }
            proof.store(true, Ordering::Release);
            Ok(ModelOutput::Pulled(empty_catalog()))
        })?;
        drop(job);
        assert!(released.load(Ordering::Acquire));
        Ok(())
    }

    #[test]
    fn progress_coalesces_without_an_unbounded_queue() -> Result<()> {
        let mut job = ModelJob::start(|_, progress| {
            for completed in 1..=100 {
                *progress.lock().map_err(|_| TranslationError::Provider)? = Some(PullProgress {
                    completed,
                    total: 100,
                });
            }
            Ok(ModelOutput::Pulled(empty_catalog()))
        })?;
        assert!(matches!(finish(&mut job)?, ModelOutput::Pulled(_)));
        assert_eq!(
            job.progress().map(|value| (value.completed, value.total)),
            Some((100, 100))
        );
        assert!(job.progress().is_none());
        Ok(())
    }

    #[test]
    fn panic_is_a_sanitized_terminal_failure() -> Result<()> {
        let mut job = ModelJob::start(|_, _| panic!("synthetic model worker panic"))?;
        assert_eq!(
            finish(&mut job).err().map(|error| error.to_string()),
            Some("Ollama model worker failed".into())
        );
        Ok(())
    }
}
