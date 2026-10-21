//! Owned provider configuration and reusable worker-only translation resources.
use crate::translation_image::{self, VisualInput};
use anyhow::Result;
use moxzk_translation_spike::{
    OllamaConfig, TranslationError, TranslationRequest,
    providers::{CustomConfig, GeminiConfig, Provider},
    service::{
        TranslationCache, TranslationOptions, TranslationOutcome,
        translate_page_async_with_image_factory,
    },
    transport::TranslationTransport,
};
use serde::Deserialize;
use std::sync::{
    Arc, Mutex, TryLockError,
    atomic::{AtomicBool, Ordering},
};
use tokio::runtime::Runtime;

/// Input-only configuration; credentials are never formatted or serialized.
#[derive(Clone, Deserialize)]
#[serde(tag = "provider", content = "config", deny_unknown_fields)]
pub enum Config {
    Ollama(OllamaConfig),
    Gemini(GeminiConfig),
    Custom(CustomConfig),
}

impl Config {
    fn provider(&self) -> Provider<'_> {
        match self {
            Self::Ollama(config) => Provider::Ollama(config),
            Self::Gemini(config) => Provider::Gemini(config),
            Self::Custom(config) => Provider::Custom(config),
        }
    }
}

/// Cloning retains the runtime, transport and cache; replace on project/config changes.
#[derive(Clone, Default)]
pub struct TranslationService {
    state: Arc<Mutex<Option<Service>>>,
}

struct Service {
    runtime: Runtime,
    transport: TranslationTransport,
    cache: TranslationCache,
}

fn initialize(state: &mut Option<Service>) -> Result<&mut Service> {
    if state.is_none() {
        // HTTP connection tasks must finish cancellation cleanup while the worker is idle.
        let runtime = tokio::runtime::Builder::new_multi_thread()
            .worker_threads(1)
            .enable_all()
            .max_blocking_threads(1)
            .build()
            .map_err(|_| TranslationError::Provider)?;
        let transport = runtime.block_on(async { TranslationTransport::new(1) })?;
        *state = Some(Service {
            runtime,
            transport,
            cache: TranslationCache::new(32, 4 * 1024 * 1024)?,
        });
    }
    state
        .as_mut()
        .ok_or_else(|| TranslationError::Provider.into())
}

impl TranslationService {
    /// Extract one automatic source group without entering the translation cache.
    pub fn extract_story_checkpoint(
        &self,
        group: &moxzk_translation_spike::story::StoryGroup,
        target_lang: &str,
        notes: &str,
        config: &Config,
        options: &TranslationOptions,
        cancelled: &AtomicBool,
    ) -> Result<Vec<(String, moxzk_translation_spike::context::StoryRecord)>> {
        check_cancel(cancelled)?;
        let mut state = self.state.try_lock().map_err(|error| match error {
            TryLockError::WouldBlock => TranslationError::Busy,
            TryLockError::Poisoned(_) => TranslationError::Provider,
        })?;
        let service = initialize(&mut state)?;
        let records = service.runtime.block_on(
            moxzk_translation_spike::story::extract_story_checkpoint_async(
                group,
                target_lang,
                notes,
                config.provider(),
                options,
                &service.transport,
                cancelled,
            ),
        )?;
        check_cancel(cancelled)?;
        Ok(records)
    }

    /// Correction proposals share the transport, without images or translation cache entries.
    pub fn suggest_correction(
        &self,
        request: &moxzk_translation_spike::correction::CorrectionRequest,
        config: &Config,
        options: &TranslationOptions,
        cancelled: &AtomicBool,
    ) -> Result<moxzk_translation_spike::context::CorrectionSuggestion> {
        check_cancel(cancelled)?;
        let mut state = self.state.try_lock().map_err(|error| match error {
            TryLockError::WouldBlock => TranslationError::Busy,
            TryLockError::Poisoned(_) => TranslationError::Provider,
        })?;
        let service = initialize(&mut state)?;
        let suggestion = service.runtime.block_on(
            moxzk_translation_spike::correction::suggest_correction_async(
                request,
                config.provider(),
                options,
                &service.transport,
                cancelled,
            ),
        )?;
        check_cancel(cancelled)?;
        Ok(suggestion)
    }

    /// Review earlier translations using source-backed story evidence without mutating project state.
    pub fn review_translations(
        &self,
        request: &moxzk_translation_spike::review::ReviewRequest,
        config: &Config,
        options: &TranslationOptions,
        cancelled: &AtomicBool,
    ) -> Result<Vec<moxzk_translation_spike::review::ReviewProposal>> {
        check_cancel(cancelled)?;
        let mut state = self.state.try_lock().map_err(|error| match error {
            TryLockError::WouldBlock => TranslationError::Busy,
            TryLockError::Poisoned(_) => TranslationError::Provider,
        })?;
        let service = initialize(&mut state)?;
        let proposals =
            service
                .runtime
                .block_on(moxzk_translation_spike::review::execute_review_async(
                    request,
                    config.provider(),
                    options,
                    &service.transport,
                    cancelled,
                ))?;
        check_cancel(cancelled)?;
        Ok(proposals)
    }

    /// Explicit rebuild shares transport resources but never enters the translation cache.
    pub fn rebuild_story(
        &self,
        pages: &[moxzk_translation_spike::context::ContextPage],
        target_lang: &str,
        notes: &str,
        config: &Config,
        options: &TranslationOptions,
        cancelled: &AtomicBool,
    ) -> Result<moxzk_translation_spike::story::StoryRebuildResult> {
        check_cancel(cancelled)?;
        let mut state = self.state.try_lock().map_err(|error| match error {
            TryLockError::WouldBlock => TranslationError::Busy,
            TryLockError::Poisoned(_) => TranslationError::Provider,
        })?;
        let service = initialize(&mut state)?;
        let result = service.runtime.block_on(
            moxzk_translation_spike::story::rebuild_story_memory_async(
                pages,
                target_lang,
                notes,
                config.provider(),
                options,
                &service.transport,
                cancelled,
            ),
        )?;
        check_cancel(cancelled)?;
        Ok(result)
    }
    /// Only the processing worker calls this; the UI never locks or opens a runtime.
    pub fn execute(
        &self,
        request: &TranslationRequest,
        config: &Config,
        options: &TranslationOptions,
        cancelled: &AtomicBool,
        visual: Option<&Result<VisualInput>>,
    ) -> Result<TranslationOutcome> {
        check_cancel(cancelled)?;
        let mut state = self.state.try_lock().map_err(|error| match error {
            TryLockError::WouldBlock => TranslationError::Busy,
            TryLockError::Poisoned(_) => TranslationError::Provider,
        })?;
        let service = initialize(&mut state)?;
        check_cancel(cancelled)?;
        let mut image_error = None;
        let outcome = service
            .runtime
            .block_on(translate_page_async_with_image_factory(
                request,
                config.provider(),
                options,
                &mut service.cache,
                &service.transport,
                cancelled,
                || {
                    let prepared = (|| -> Result<_> {
                        let visual = visual
                            .ok_or_else(|| {
                                anyhow::anyhow!("translation source image is unavailable")
                            })?
                            .as_ref()
                            .map_err(|error| anyhow::anyhow!("{error:#}"))?;
                        translation_image::prepare(
                            &visual.image,
                            &visual.blocks,
                            matches!(config, Config::Ollama(_)),
                        )
                    })();
                    prepared.map(Arc::new).map_err(|error| {
                        image_error = Some(error);
                        TranslationError::InvalidRequest
                    })
                },
            ));
        if let Some(error) = image_error {
            return Err(error.context("Could not prepare translation image"));
        }
        let outcome = outcome?;
        check_cancel(cancelled)?;
        Ok(outcome)
    }
}

fn check_cancel(cancelled: &AtomicBool) -> Result<(), TranslationError> {
    if cancelled.load(Ordering::Acquire) {
        return Err(TranslationError::Cancelled);
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use moxzk_translation_spike::{HostMode, TextBlock};
    use serde_json::{Value, json};
    use std::{
        io::{Read, Write},
        net::{TcpListener, TcpStream},
        sync::mpsc,
        thread,
        time::{Duration, Instant},
    };

    #[test]
    fn correction_reuses_service_without_images_or_translation_cache() -> Result<()> {
        let listener = TcpListener::bind("127.0.0.1:0")?;
        listener.set_nonblocking(true)?;
        let host = format!("http://{}", listener.local_addr()?);
        let worker = thread::spawn(move || -> Result<Vec<Value>> {
            let mut captured = Vec::new();
            for _ in 0..2 {
                let deadline = Instant::now() + Duration::from_secs(3);
                let (mut socket, _) = loop {
                    match listener.accept() {
                        Ok(connection) => break connection,
                        Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                            anyhow::ensure!(
                                Instant::now() < deadline,
                                "correction fixture timed out"
                            );
                            thread::sleep(Duration::from_millis(2));
                        }
                        Err(error) => return Err(error.into()),
                    }
                };
                captured.push(read_fixture_request(&mut socket)?);
                let response = json!({"done":true,"done_reason":"stop","message":{"content":
                    json!({"kind":"note","text":"Use this wording only in a matching scene."}).to_string()}}).to_string();
                write!(
                    socket,
                    "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{response}",
                    response.len()
                )?;
            }
            Ok(captured)
        });
        let service = TranslationService::default();
        let request = moxzk_translation_spike::correction::CorrectionRequest {
            source: "Hello".into(),
            before: "Previous".into(),
            after: "Corrected".into(),
            context: "Current scene.".into(),
            target_lang: "Thai".into(),
        };
        for _ in 0..2 {
            let suggestion = service.suggest_correction(
                &request,
                &config(host.clone()),
                &options(),
                &AtomicBool::new(false),
            )?;
            assert_eq!(suggestion.kind, "note");
        }
        let captured = worker
            .join()
            .map_err(|_| anyhow::anyhow!("correction fixture panicked"))??;
        assert_eq!(captured.len(), 2);
        assert!(
            captured
                .iter()
                .all(
                    |body| body["messages"].as_array().is_some_and(|messages| messages
                        .iter()
                        .all(|message| message.get("images").is_none()))
                )
        );
        Ok(())
    }

    fn request(manual: bool) -> TranslationRequest {
        TranslationRequest {
            page_id: "image-fallback-page".into(),
            revision: 1,
            source_lang: "English".into(),
            target_lang: "Thai".into(),
            blocks: vec![TextBlock {
                block_id: "block-0".into(),
                source: "Hello".into(),
                translation: if manual {
                    "Owner's text".into()
                } else {
                    String::new()
                },
                story_generated_translation: None,
            }],
        }
    }

    fn config(host: String) -> Config {
        Config::Ollama(OllamaConfig {
            mode: HostMode::Remote,
            host,
            model: "typed-model".into(),
            api_key: None,
            timeout_seconds: 3,
        })
    }

    fn options() -> TranslationOptions {
        TranslationOptions {
            image_input_enabled: true,
            start_local_service: false,
            ..Default::default()
        }
    }

    fn read_fixture_request(socket: &mut TcpStream) -> Result<Value> {
        socket.set_nonblocking(false)?;
        socket.set_read_timeout(Some(Duration::from_secs(2)))?;
        let mut data = Vec::new();
        let mut buffer = [0; 4096];
        loop {
            let count = socket.read(&mut buffer)?;
            anyhow::ensure!(count != 0, "fixture request ended before its complete body");
            data.extend_from_slice(&buffer[..count]);
            if let Some(end) = data.windows(4).position(|bytes| bytes == b"\r\n\r\n") {
                let header = String::from_utf8_lossy(&data[..end]);
                anyhow::ensure!(
                    header.starts_with("POST /api/chat "),
                    "unexpected fixture route"
                );
                let length = header
                    .lines()
                    .find_map(|line| {
                        let (name, value) = line.split_once(':')?;
                        if name.eq_ignore_ascii_case("content-length") {
                            value.trim().parse::<usize>().ok()
                        } else {
                            None
                        }
                    })
                    .ok_or_else(|| anyhow::anyhow!("missing fixture content length"))?;
                if data.len() >= end + 4 + length {
                    return Ok(serde_json::from_slice(&data[end + 4..end + 4 + length])?);
                }
            }
        }
    }

    #[test]
    fn cancelled_execute_closes_peer_while_service_idle_and_preserves_cache() -> Result<()> {
        let listener = TcpListener::bind("127.0.0.1:0")?;
        listener.set_nonblocking(true)?;
        let host = format!("http://{}", listener.local_addr()?);
        let cancelled = Arc::new(AtomicBool::new(false));
        let returned = Arc::new(AtomicBool::new(false));
        let peer_cancelled = Arc::clone(&cancelled);
        let api_returned = Arc::clone(&returned);
        let (closed_tx, closed_rx) = mpsc::channel();
        let worker = thread::spawn(move || -> Result<Vec<Value>> {
            let mut captured = Vec::new();
            for index in 0..3 {
                let deadline = Instant::now() + Duration::from_secs(3);
                let (mut socket, _) = loop {
                    match listener.accept() {
                        Ok(connection) => break connection,
                        Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                            anyhow::ensure!(
                                Instant::now() < deadline,
                                "fixture accept deadline expired"
                            );
                            thread::sleep(Duration::from_millis(2));
                        }
                        Err(error) => return Err(error.into()),
                    }
                };
                captured.push(read_fixture_request(&mut socket)?);
                if index == 1 {
                    peer_cancelled.store(true, Ordering::Release);
                    let deadline = Instant::now() + Duration::from_secs(2);
                    while !api_returned.load(Ordering::Acquire) {
                        anyhow::ensure!(
                            Instant::now() < deadline,
                            "execute did not return after cancellation"
                        );
                        thread::sleep(Duration::from_millis(2));
                    }
                    let mut byte = [0; 1];
                    match socket.read(&mut byte) {
                        Ok(0) => (),
                        Err(error)
                            if matches!(
                                error.kind(),
                                std::io::ErrorKind::ConnectionReset
                                    | std::io::ErrorKind::ConnectionAborted
                            ) => {}
                        other => anyhow::bail!(
                            "cancelled peer did not close while retained service was idle: {other:?}"
                        ),
                    }
                    closed_tx.send(())?;
                } else {
                    let response = json!({"done":true,"done_reason":"stop","message":{"content":json!({"translations":[{"block_id":"block-0","text":"สวัสดี"}]}).to_string()}}).to_string();
                    write!(
                        socket,
                        "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{response}",
                        response.len()
                    )?;
                }
            }
            Ok(captured)
        });
        let service = TranslationService::default();
        let config = config(host);
        let options = TranslationOptions {
            image_input_enabled: false,
            ..options()
        };
        let initial = request(false);
        let first = service.execute(&initial, &config, &options, &cancelled, None)?;
        assert!(!first.from_cache && first.request_count == 1);
        let mut changed = initial.clone();
        changed.blocks[0].source = "Different source for the cancelled request".into();
        let outcome = service.execute(&changed, &config, &options, &cancelled, None);
        returned.store(true, Ordering::Release);
        assert!(matches!(
            outcome
                .as_ref()
                .err()
                .and_then(|error| error.downcast_ref::<TranslationError>()),
            Some(TranslationError::Cancelled)
        ));
        // No runtime/job is entered until the peer has observed closure after execute returned.
        closed_rx.recv_timeout(Duration::from_secs(3))?;
        cancelled.store(false, Ordering::Release);
        let retry = service.execute(&changed, &config, &options, &cancelled, None)?;
        assert!(!retry.from_cache && retry.request_count == 1);
        let cached = service.execute(&initial, &config, &options, &cancelled, None)?;
        assert!(cached.from_cache && cached.request_count == 0);
        let requests = worker
            .join()
            .map_err(|_| anyhow::anyhow!("fixture worker panicked"))??;
        assert_eq!(requests.len(), 3);
        Ok(())
    }

    #[test]
    fn image_enabled_manual_noop_ignores_source_capture_error() -> Result<()> {
        let visual = Err(anyhow::anyhow!("missing source patch blob"));
        let outcome = TranslationService::default().execute(
            &request(true),
            &config("http://127.0.0.1:1".into()),
            &options(),
            &AtomicBool::new(false),
            Some(&visual),
        )?;
        assert_eq!(outcome.request_count, 0);
        assert!(!outcome.from_cache);
        Ok(())
    }

    #[test]
    fn source_capture_error_is_used_only_after_selected_model_confirms_vision() -> Result<()> {
        for vision in [false, true] {
            let listener = TcpListener::bind("127.0.0.1:0")?;
            listener.set_nonblocking(true)?;
            let host = format!("http://{}", listener.local_addr()?);
            let stop = Arc::new(AtomicBool::new(false));
            let stopped = Arc::clone(&stop);
            let worker = thread::spawn(move || -> Result<Vec<(String, Value)>> {
                let deadline = Instant::now() + Duration::from_secs(5);
                let mut captured = Vec::new();
                while !stopped.load(Ordering::Acquire) && Instant::now() < deadline {
                    let (mut socket, _) = match listener.accept() {
                        Ok(connection) => connection,
                        Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                            thread::sleep(Duration::from_millis(2));
                            continue;
                        }
                        Err(error) => return Err(error.into()),
                    };
                    socket.set_nonblocking(false)?;
                    socket.set_read_timeout(Some(Duration::from_secs(3)))?;
                    let mut data = Vec::new();
                    let mut buffer = [0; 4096];
                    let (offset, path) = loop {
                        let count = socket.read(&mut buffer)?;
                        anyhow::ensure!(count != 0, "truncated fixture request");
                        data.extend_from_slice(&buffer[..count]);
                        if let Some(end) = data.windows(4).position(|bytes| bytes == b"\r\n\r\n") {
                            let header = String::from_utf8_lossy(&data[..end]);
                            let length = header
                                .lines()
                                .find_map(|line| {
                                    line.to_ascii_lowercase()
                                        .strip_prefix("content-length: ")?
                                        .parse::<usize>()
                                        .ok()
                                })
                                .ok_or_else(|| anyhow::anyhow!("missing fixture content length"))?;
                            if data.len() >= end + 4 + length {
                                let path = header
                                    .lines()
                                    .next()
                                    .and_then(|line| line.split_whitespace().nth(1))
                                    .ok_or_else(|| anyhow::anyhow!("missing fixture path"))?
                                    .to_owned();
                                break (end + 4, path);
                            }
                        }
                    };
                    let body: Value = serde_json::from_slice(&data[offset..])?;
                    let response = if path == "/api/show" {
                        json!({"capabilities": if vision {vec!["vision"]} else {vec!["completion"]}})
                    } else {
                        json!({"done":true,"done_reason":"stop","message":{"content":json!({"translations":[{"block_id":"block-0","text":"สวัสดี"}]}).to_string()}})
                    }.to_string();
                    captured.push((path, body));
                    write!(
                        socket,
                        "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{response}",
                        response.len()
                    )?;
                }
                Ok(captured)
            });
            let visual = Err(anyhow::anyhow!(
                "missing source patch blob; restore the page image"
            ));
            let outcome = TranslationService::default().execute(
                &request(false),
                &config(host),
                &options(),
                &AtomicBool::new(false),
                Some(&visual),
            );
            stop.store(true, Ordering::Release);
            let captured = worker
                .join()
                .map_err(|_| anyhow::anyhow!("fixture worker panicked"))??;
            assert_eq!(
                captured.first().map(|(path, _)| path.as_str()),
                Some("/api/show")
            );
            assert_eq!(captured[0].1["model"], "typed-model");
            if vision {
                let error = match outcome {
                    Ok(_) => anyhow::bail!("vision translation ignored its source capture failure"),
                    Err(error) => error,
                };
                let message = format!("{error:#}");
                assert!(message.contains("Could not prepare translation image"));
                assert!(message.contains("restore the page image"));
                assert_eq!(
                    captured.len(),
                    1,
                    "failed image preparation must not start chat"
                );
            } else {
                assert_eq!(outcome?.request_count, 1);
                assert_eq!(captured.len(), 2);
                assert_eq!(captured[1].0, "/api/chat");
                let body = &captured[1].1;
                assert!(body["messages"][1].get("images").is_none());
                assert!(!body.to_string().contains("Page image and block layout"));
            }
        }
        Ok(())
    }
}
