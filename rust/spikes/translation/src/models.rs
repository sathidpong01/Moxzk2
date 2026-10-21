//! Bounded Ollama model metadata and numeric-only streaming pull progress.
use crate::{
    HostMode, OllamaConfig, TranslationError, check_cancel,
    transport::{TranslationTransport, interruptible, map_error},
};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{sync::atomic::AtomicBool, time::Duration};
use tokio::time::Instant;

const MAX_BODY: usize = 1024 * 1024;
const MAX_LINE: usize = 65536;
const MAX_EVENTS: usize = 100_000;
const MAX_STREAM: usize = 64 * 1024 * 1024;

/// Installed or hosted model metadata, without server descriptions or credentials.
#[derive(Clone, Debug, Serialize)]
pub struct ModelInfo {
    /// Exact model tag.
    pub name: String,
    /// Model content identity supplied by Ollama.
    pub digest: String,
    /// Model size in bytes.
    pub size: u64,
}

/// Refresh result preserving the owner's typed model selection.
#[derive(Serialize)]
pub struct ModelCatalog {
    /// Ordered models returned by the configured service.
    pub models: Vec<ModelInfo>,
    /// Bounded capability identifiers for the selected model.
    pub capabilities: Vec<String>,
    /// Typed model, or the first available model when the selection was empty.
    pub selected_model: String,
}

/// Numeric download progress; provider status text is never exposed to the UI.
#[derive(Clone, Copy, Serialize)]
pub struct PullProgress {
    /// Completed bytes for the current layer, clamped to total.
    pub completed: u64,
    /// Total bytes for the current layer; zero means indeterminate.
    pub total: u64,
}

fn text_valid(text: &str, max: usize) -> bool {
    text.len() <= max && !text.chars().any(char::is_control)
}

fn model_info(entry: &Value) -> Result<ModelInfo, TranslationError> {
    let object = entry.as_object().ok_or(TranslationError::InvalidResponse)?;
    let name = object
        .get("model")
        .or_else(|| object.get("name"))
        .and_then(Value::as_str)
        .ok_or(TranslationError::InvalidResponse)?;
    if object
        .get("name")
        .is_some_and(|value| value.as_str().is_none_or(|name| !text_valid(name, 512)))
    {
        return Err(TranslationError::InvalidResponse);
    }
    let digest = match object.get("digest") {
        Some(value) => value.as_str().ok_or(TranslationError::InvalidResponse)?,
        None => "",
    };
    let size = match object.get("size") {
        Some(value) => value.as_u64().ok_or(TranslationError::InvalidResponse)?,
        None => 0,
    };
    if name.trim().is_empty() || !text_valid(name, 512) || !text_valid(digest, 256) {
        return Err(TranslationError::InvalidResponse);
    }
    Ok(ModelInfo {
        name: name.to_owned(),
        digest: digest.to_owned(),
        size,
    })
}

fn auth(config: &OllamaConfig) -> Option<String> {
    if matches!(config.mode, HostMode::Local) {
        None
    } else {
        config.api_key.as_ref().map(|key| format!("Bearer {key}"))
    }
}

fn status(response: &reqwest::Response) -> Result<(), TranslationError> {
    match response.status().as_u16() {
        200 => Ok(()),
        401 | 403 => Err(TranslationError::Authentication),
        404 => Err(TranslationError::ModelMissing),
        _ => Err(TranslationError::Provider),
    }
}

async fn prepare(
    config: &OllamaConfig,
    cancel: &AtomicBool,
    deadline: Instant,
) -> Result<String, TranslationError> {
    check_cancel(cancel)?;
    let origin = config.origin()?;
    if !text_valid(&config.model, 512) {
        return Err(TranslationError::InvalidRequest);
    }
    if matches!(config.mode, HostMode::Local) {
        interruptible(
            crate::service::local::ensure_local_service(cancel),
            deadline,
            cancel,
        )
        .await?;
    }
    Ok(origin)
}

async fn json_response(
    mut response: reqwest::Response,
    deadline: Instant,
    cancel: &AtomicBool,
) -> Result<Value, TranslationError> {
    status(&response)?;
    interruptible(
        async {
            if response
                .content_length()
                .is_some_and(|len| len > MAX_BODY as u64)
            {
                return Err(TranslationError::InvalidResponse);
            }
            let mut bytes = Vec::new();
            while let Some(chunk) = response.chunk().await.map_err(map_error)? {
                if bytes.len() + chunk.len() > MAX_BODY {
                    return Err(TranslationError::InvalidResponse);
                }
                bytes.extend_from_slice(&chunk);
            }
            let value: Value =
                serde_json::from_slice(&bytes).map_err(|_| TranslationError::InvalidResponse)?;
            if !value.is_object() || value.get("error").is_some() {
                return Err(TranslationError::InvalidResponse);
            }
            Ok(value)
        },
        deadline,
        cancel,
    )
    .await
}

/// Inspect the exact selected model; caller owns admission, deadline and local startup.
pub(crate) async fn selected_capabilities(
    config: &OllamaConfig,
    transport: &TranslationTransport,
    deadline: Instant,
    cancel: &AtomicBool,
) -> Result<Vec<String>, TranslationError> {
    check_cancel(cancel)?;
    let origin = config.origin()?;
    if config.model.trim().is_empty() || !text_valid(&config.model, 512) {
        return Err(TranslationError::InvalidRequest);
    }
    let mut capabilities = Vec::new();
    if !config.model.is_empty() {
        let body = json!({"model": config.model});
        let response = transport
            .model_request(
                &format!("{origin}/api/show"),
                auth(config),
                Some(&body),
                deadline,
                cancel,
            )
            .await?;
        let details = json_response(response, deadline, cancel).await?;
        if let Some(items) = details.get("capabilities") {
            let items = items.as_array().ok_or(TranslationError::InvalidResponse)?;
            if items.len() > 32 {
                return Err(TranslationError::InvalidResponse);
            }
            for item in items {
                let capability = item.as_str().ok_or(TranslationError::InvalidResponse)?;
                if capability.is_empty() || !text_valid(capability, 64) {
                    return Err(TranslationError::InvalidResponse);
                }
                capabilities.push(capability.to_owned());
            }
        }
    }
    check_cancel(cancel)?;
    Ok(capabilities)
}

/// List models, then inspect the typed selection or first available model.
/// Empty selections and empty catalogs are valid; no generation request is made.
pub async fn refresh(
    config: &OllamaConfig,
    transport: &TranslationTransport,
    cancel: &AtomicBool,
) -> Result<ModelCatalog, TranslationError> {
    let _permit = transport.admit()?;
    let deadline = Instant::now() + Duration::from_secs(config.timeout_seconds.min(3600));
    let origin = prepare(config, cancel, deadline).await?;
    let response = transport
        .model_request(
            &format!("{origin}/api/tags"),
            auth(config),
            None,
            deadline,
            cancel,
        )
        .await?;
    let tags = json_response(response, deadline, cancel).await?;
    let entries = tags
        .get("models")
        .and_then(Value::as_array)
        .ok_or(TranslationError::InvalidResponse)?;
    if entries.len() > 1024 {
        return Err(TranslationError::InvalidResponse);
    }
    let mut models = Vec::with_capacity(entries.len());
    for entry in entries {
        models.push(model_info(entry)?);
    }
    let selected_model = if config.model.trim().is_empty() {
        models.first().map(|m| m.name.clone()).unwrap_or_default()
    } else {
        config.model.clone()
    };
    let capabilities = if selected_model.is_empty() {
        Vec::new()
    } else {
        let mut selected = config.clone();
        selected.model = selected_model.clone();
        selected_capabilities(&selected, transport, deadline, cancel).await?
    };
    check_cancel(cancel)?;
    Ok(ModelCatalog {
        models,
        capabilities,
        selected_model,
    })
}

#[derive(Deserialize)]
struct PullEvent {
    status: Option<String>,
    error: Option<Value>,
    completed: Option<u64>,
    total: Option<u64>,
}

fn pull_event(
    line: &[u8],
    progress: &mut impl FnMut(PullProgress),
) -> Result<bool, TranslationError> {
    let event: PullEvent =
        serde_json::from_slice(line).map_err(|_| TranslationError::InvalidResponse)?;
    if event.error.is_some() {
        return Err(TranslationError::Provider);
    }
    let status = event.status.ok_or(TranslationError::InvalidResponse)?;
    if status.is_empty() || !text_valid(&status, 512) {
        return Err(TranslationError::InvalidResponse);
    }
    let total = event.total.unwrap_or(0);
    progress(PullProgress {
        completed: event.completed.unwrap_or(0).min(total),
        total,
    });
    Ok(status == "success")
}

/// Pull the exact selected model on local or remote Ollama, with a one-hour deadline.
/// NDJSON is bounded per line, event count and total bytes; cancellation drops the socket.
pub async fn pull(
    config: &OllamaConfig,
    transport: &TranslationTransport,
    cancel: &AtomicBool,
    mut progress: impl FnMut(PullProgress),
) -> Result<(), TranslationError> {
    check_cancel(cancel)?;
    if matches!(config.mode, HostMode::Cloud) || config.model.trim().is_empty() {
        return Err(TranslationError::InvalidRequest);
    }
    let _permit = transport.admit()?;
    let deadline = Instant::now() + Duration::from_secs(3600);
    let origin = prepare(config, cancel, deadline).await?;
    let body = json!({"model": config.model, "stream": true});
    let mut response = transport
        .model_request(
            &format!("{origin}/api/pull"),
            auth(config),
            Some(&body),
            deadline,
            cancel,
        )
        .await?;
    status(&response)?;
    interruptible(
        async {
            if response
                .content_length()
                .is_some_and(|len| len > MAX_STREAM as u64)
            {
                return Err(TranslationError::InvalidResponse);
            }
            let mut line = Vec::new();
            let mut bytes = 0usize;
            let mut events = 0usize;
            let mut success = false;
            while let Some(chunk) = response.chunk().await.map_err(map_error)? {
                bytes += chunk.len();
                if bytes > MAX_STREAM {
                    return Err(TranslationError::InvalidResponse);
                }
                for byte in chunk {
                    if byte == b'\n' {
                        events += 1;
                        check_cancel(cancel)?;
                        if events > MAX_EVENTS || success {
                            return Err(TranslationError::InvalidResponse);
                        }
                        success = pull_event(&line, &mut progress)?;
                        line.clear();
                    } else {
                        if line.len() >= MAX_LINE {
                            return Err(TranslationError::InvalidResponse);
                        }
                        line.push(byte);
                    }
                }
            }
            if !line.is_empty() {
                check_cancel(cancel)?;
                if events >= MAX_EVENTS || success {
                    return Err(TranslationError::InvalidResponse);
                }
                success = pull_event(&line, &mut progress)?;
            }
            if success {
                Ok(())
            } else {
                Err(TranslationError::InvalidResponse)
            }
        },
        deadline,
        cancel,
    )
    .await
}

#[cfg(test)]
#[allow(clippy::unwrap_used, clippy::expect_used)]
mod tests {
    use super::*;
    use std::{
        io::{Read, Write},
        net::{TcpListener, TcpStream},
        sync::{Arc, atomic::Ordering},
        thread,
    };

    fn config(host: String, model: &str) -> OllamaConfig {
        OllamaConfig {
            mode: HostMode::Remote,
            host,
            model: model.into(),
            api_key: Some("test-secret".into()),
            timeout_seconds: 5,
        }
    }

    fn runtime() -> tokio::runtime::Runtime {
        tokio::runtime::Builder::new_current_thread()
            .enable_all()
            .build()
            .unwrap()
    }

    fn request(socket: &mut TcpStream) -> String {
        socket
            .set_read_timeout(Some(Duration::from_secs(3)))
            .unwrap();
        let mut bytes = Vec::new();
        let mut buffer = [0; 1024];
        loop {
            let n = socket.read(&mut buffer).unwrap();
            assert_ne!(n, 0);
            bytes.extend_from_slice(&buffer[..n]);
            if let Some(end) = bytes.windows(4).position(|w| w == b"\r\n\r\n") {
                let headers = String::from_utf8_lossy(&bytes[..end]).to_lowercase();
                let length: usize = headers
                    .lines()
                    .find_map(|l| {
                        l.strip_prefix("content-length:")
                            .map(|n| n.trim().parse().unwrap())
                    })
                    .unwrap_or(0);
                if bytes.len() >= end + 4 + length {
                    break;
                }
            }
        }
        String::from_utf8(bytes).unwrap()
    }

    fn server(replies: Vec<(u16, Vec<Vec<u8>>)>) -> (String, thread::JoinHandle<Vec<String>>) {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let origin = format!("http://{}", listener.local_addr().unwrap());
        let worker = thread::spawn(move || {
            let mut requests = Vec::new();
            for (code, chunks) in replies {
                let (mut socket, _) = listener.accept().unwrap();
                requests.push(request(&mut socket));
                let len: usize = chunks.iter().map(Vec::len).sum();
                if write!(
                    socket,
                    "HTTP/1.1 {code} Test\r\nContent-Length: {len}\r\nConnection: close\r\n\r\n"
                )
                .is_err()
                {
                    continue;
                }
                for chunk in chunks {
                    if socket.write_all(&chunk).is_err() {
                        break;
                    }
                    thread::sleep(Duration::from_millis(1));
                }
            }
            requests
        });
        (origin, worker)
    }

    fn reply(code: u16, body: &str) -> (u16, Vec<Vec<u8>>) {
        (code, vec![body.as_bytes().to_vec()])
    }

    #[test]
    fn model_metadata_prefers_model_accepts_missing_fields_and_rejects_bad_types() {
        for (entry, expected) in [
            (json!({"model": "model-only"}), "model-only"),
            (json!({"name": "name-only"}), "name-only"),
            (
                json!({"model": "preferred", "name": "fallback"}),
                "preferred",
            ),
        ] {
            let model = model_info(&entry).unwrap();
            assert_eq!(model.name, expected);
            assert_eq!(model.digest, "");
            assert_eq!(model.size, 0);
        }
        for entry in [
            json!({"model": 42, "name": "valid"}),
            json!({"model": "valid", "name": 42}),
            json!({"name": "valid", "digest": null}),
            json!({"name": "valid", "digest": 42}),
            json!({"name": "valid", "size": null}),
            json!({"name": "valid", "size": "10"}),
            json!({"name": "valid", "size": -1}),
            json!({"model": "valid", "name": "x".repeat(513)}),
            json!({"model": "x".repeat(513)}),
        ] {
            assert_eq!(
                model_info(&entry).err(),
                Some(TranslationError::InvalidResponse)
            );
        }
    }

    #[test]
    fn refresh_accepts_model_field_and_omitted_metadata() {
        runtime().block_on(async {
            let (origin, worker) = server(vec![
                reply(200, r#"{"models":[{"model":"preferred","name":"fallback"},{"model":"only"},{"name":"legacy"}]}"#),
                reply(200, "{}"),
            ]);
            let transport = TranslationTransport::new(1).unwrap();
            let result = refresh(&config(origin, ""), &transport, &AtomicBool::new(false)).await.unwrap();
            assert_eq!(result.selected_model, "preferred");
            assert_eq!(result.models.iter().map(|model| model.name.as_str()).collect::<Vec<_>>(), ["preferred", "only", "legacy"]);
            assert!(result.models.iter().all(|model| model.digest.is_empty() && model.size == 0));
            let requests = worker.join().unwrap();
            assert!(requests[1].contains(r#"{"model":"preferred"}"#));
        });
    }

    #[test]
    fn refresh_lists_models_and_inspects_exact_typed_selection() {
        runtime().block_on(async {
            let (origin, worker) = server(vec![
                reply(
                    200,
                    r#"{"models":[{"name":"installed:1","digest":"abc","size":123}]}"#,
                ),
                reply(200, r#"{"capabilities":["completion","vision"]}"#),
            ]);
            let transport = TranslationTransport::new(1).unwrap();
            let result = refresh(
                &config(format!("{origin}/api"), "typed:cloud"),
                &transport,
                &AtomicBool::new(false),
            )
            .await
            .unwrap();
            assert_eq!(result.selected_model, "typed:cloud");
            assert_eq!(result.models[0].size, 123);
            assert_eq!(result.capabilities, ["completion", "vision"]);
            let requests = worker.join().unwrap();
            assert!(requests[0].starts_with("GET /api/tags "));
            assert!(
                requests[0]
                    .to_lowercase()
                    .contains("authorization: bearer test-secret")
            );
            assert!(requests[1].starts_with("POST /api/show "));
            assert!(requests[1].contains(r#"{"model":"typed:cloud"}"#));
        });
    }

    #[test]
    fn empty_selection_uses_first_model_and_empty_catalog_skips_show() {
        runtime().block_on(async {
            for (tags, show, expected) in [
                (r#"{"models":[]}"#, false, ""),
                (
                    r#"{"models":[{"name":"first","digest":"a","size":0}]}"#,
                    true,
                    "first",
                ),
            ] {
                let mut replies = vec![reply(200, tags)];
                if show {
                    replies.push(reply(200, "{}"));
                }
                let (origin, worker) = server(replies);
                let cfg = config(origin, "");
                assert_eq!(cfg.endpoint(), Err(TranslationError::InvalidRequest));
                let transport = TranslationTransport::new(1).unwrap();
                assert_eq!(
                    refresh(&cfg, &transport, &AtomicBool::new(false))
                        .await
                        .unwrap()
                        .selected_model,
                    expected
                );
                worker.join().unwrap();
            }
        });
    }

    #[test]
    fn refresh_rejects_invalid_metadata_http_failures_and_oversized_body() {
        runtime().block_on(async {
            let oversized = "x".repeat(MAX_BODY + 1);
            for (code, body, expected) in [
                (401, "private error", TranslationError::Authentication),
                (403, "private error", TranslationError::Authentication),
                (404, "private error", TranslationError::ModelMissing),
                (302, "", TranslationError::Provider),
                (200, "{", TranslationError::InvalidResponse),
                (
                    200,
                    r#"{"models":[{"name":"x","digest":"a","size":-1}]}"#,
                    TranslationError::InvalidResponse,
                ),
                (200, oversized.as_str(), TranslationError::InvalidResponse),
            ] {
                let (origin, worker) = server(vec![reply(code, body)]);
                let transport = TranslationTransport::new(1).unwrap();
                assert_eq!(
                    refresh(&config(origin, ""), &transport, &AtomicBool::new(false))
                        .await
                        .err(),
                    Some(expected)
                );
                worker.join().unwrap();
            }
        });
    }

    #[test]
    fn refresh_bounds_models_capabilities_and_handles_missing_typed_model() {
        runtime().block_on(async {
            for details in [
                json!({"capabilities": vec!["vision";33]}),
                json!({"capabilities":["a".repeat(65)]}),
                json!({"capabilities":[42]}),
            ] {
                let (origin, worker) = server(vec![
                    reply(200, r#"{"models":[]}"#),
                    reply(200, &details.to_string()),
                ]);
                let transport = TranslationTransport::new(1).unwrap();
                assert_eq!(
                    refresh(
                        &config(origin, "typed"),
                        &transport,
                        &AtomicBool::new(false)
                    )
                    .await
                    .err(),
                    Some(TranslationError::InvalidResponse)
                );
                worker.join().unwrap();
            }
            let (origin, worker) =
                server(vec![reply(200, r#"{"models":[]}"#), reply(404, "private")]);
            let transport = TranslationTransport::new(1).unwrap();
            assert_eq!(
                refresh(
                    &config(origin, "typed"),
                    &transport,
                    &AtomicBool::new(false)
                )
                .await
                .err(),
                Some(TranslationError::ModelMissing)
            );
            worker.join().unwrap();
            let tags =
                json!({"models": vec![json!({"name":"x","digest":"a","size":0});1025]}).to_string();
            let (origin, worker) = server(vec![reply(200, &tags)]);
            assert_eq!(
                refresh(&config(origin, ""), &transport, &AtomicBool::new(false))
                    .await
                    .err(),
                Some(TranslationError::InvalidResponse)
            );
            worker.join().unwrap();
        });
    }

    #[test]
    fn pull_accepts_split_progress_and_requires_success() {
        runtime().block_on(async {
            let chunks = vec![
                b"{\"status\":\"pull".to_vec(),
                b"ing private\",\"completed\":5,\"total\":10}\n{\"status\":\"success\"}".to_vec(),
            ];
            let (origin, worker) = server(vec![(200, chunks)]);
            let transport = TranslationTransport::new(1).unwrap();
            let mut progress = Vec::new();
            pull(
                &config(origin, "exact:tag"),
                &transport,
                &AtomicBool::new(false),
                |p| progress.push((p.completed, p.total)),
            )
            .await
            .unwrap();
            assert_eq!(progress, [(5, 10), (0, 0)]);
            let requests = worker.join().unwrap();
            assert!(requests[0].starts_with("POST /api/pull "));
            assert!(requests[0].contains(r#""model":"exact:tag""#));
        });
    }

    #[test]
    fn pull_rejects_truncation_error_invalid_numbers_and_line_bounds() {
        runtime().block_on(async {
            let long = "x".repeat(MAX_LINE + 1);
            for (body, error) in [
                (r#"{"status":"pulling"}"#, TranslationError::InvalidResponse),
                (r#"{"status":"success""#, TranslationError::InvalidResponse),
                (
                    r#"{"error":"secret provider response"}"#,
                    TranslationError::Provider,
                ),
                (
                    r#"{"status":"pulling","completed":-1}"#,
                    TranslationError::InvalidResponse,
                ),
                (long.as_str(), TranslationError::InvalidResponse),
            ] {
                let (origin, worker) = server(vec![reply(200, body)]);
                let transport = TranslationTransport::new(1).unwrap();
                assert_eq!(
                    pull(
                        &config(origin, "x"),
                        &transport,
                        &AtomicBool::new(false),
                        |_| {}
                    )
                    .await,
                    Err(error)
                );
                worker.join().unwrap();
            }
        });
    }

    #[test]
    fn pull_allows_more_than_one_megabyte_with_bounded_events() {
        runtime().block_on(async {
            let mut body =
                "{\"status\":\"pulling\",\"total\":100,\"completed\":1}\n".repeat(25_000);
            assert!(body.len() > MAX_BODY);
            body.push_str("{\"status\":\"success\"}\n");
            let (origin, worker) = server(vec![reply(200, &body)]);
            let transport = TranslationTransport::new(1).unwrap();
            pull(
                &config(origin, "x"),
                &transport,
                &AtomicBool::new(false),
                |_| {},
            )
            .await
            .unwrap();
            worker.join().unwrap();
        });
    }

    #[test]
    fn pull_cancellation_closes_socket_and_releases_admission() {
        runtime().block_on(async {
            let listener = TcpListener::bind("127.0.0.1:0").unwrap();
            let origin = format!("http://{}", listener.local_addr().unwrap());
            let cancel = Arc::new(AtomicBool::new(false));
            let server_cancel = cancel.clone();
            let worker = thread::spawn(move || {
                let (mut socket, _) = listener.accept().unwrap();
                request(&mut socket);
                write!(socket, "HTTP/1.1 200 OK\r\nContent-Length: 100000\r\n\r\n{{\"status\":\"pulling\"}}\n").unwrap();
                server_cancel.store(true, Ordering::Release);
                let mut byte = [0];
                assert!(matches!(socket.read(&mut byte), Ok(0) | Err(_)));
                let (mut socket, _) = listener.accept().unwrap();
                request(&mut socket);
                write!(socket, "HTTP/1.1 200 OK\r\nContent-Length: 13\r\nConnection: close\r\n\r\n{{\"models\":[]}}").unwrap();
            });
            let transport = TranslationTransport::new(1).unwrap();
            let cfg = config(origin, "x");
            assert_eq!(pull(&cfg, &transport, &cancel, |_| {}).await, Err(TranslationError::Cancelled));
            let mut cfg = cfg;
            cfg.model.clear();
            assert!(refresh(&cfg, &transport, &AtomicBool::new(false)).await.is_ok());
            worker.join().unwrap();
        });
    }

    #[test]
    fn pull_rejects_cloud_empty_selection_and_precancellation_without_network() {
        runtime().block_on(async {
            let transport = TranslationTransport::new(1).unwrap();
            let mut cfg = config("http://127.0.0.1:1".into(), "");
            assert_eq!(
                pull(&cfg, &transport, &AtomicBool::new(false), |_| {}).await,
                Err(TranslationError::InvalidRequest)
            );
            cfg.model = "x".into();
            cfg.mode = HostMode::Cloud;
            assert_eq!(
                pull(&cfg, &transport, &AtomicBool::new(false), |_| {}).await,
                Err(TranslationError::InvalidRequest)
            );
            assert_eq!(
                refresh(&cfg, &transport, &AtomicBool::new(true))
                    .await
                    .err(),
                Some(TranslationError::Cancelled)
            );
        });
    }
}
