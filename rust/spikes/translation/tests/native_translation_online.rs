#![expect(
    clippy::unwrap_used,
    reason = "Offline fixture setup and assertions fail loudly"
)]
use moxzk_translation_spike::{providers::*, service::*, *};
use serde_json::{Value, json};
use std::{
    io::{Read, Write},
    net::TcpListener,
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    thread,
    time::Duration,
};

fn request() -> TranslationRequest {
    TranslationRequest {
        page_id: "synthetic-page".into(),
        revision: 4,
        source_lang: "English".into(),
        target_lang: "English".into(),
        blocks: vec![
            TextBlock {
                block_id: "a".into(),
                source: "Hello.".into(),
                translation: String::new(),
                story_generated_translation: None,
            },
            TextBlock {
                block_id: "manual".into(),
                source: "Protected dialogue".into(),
                translation: "Owner correction".into(),
                story_generated_translation: Some("Old AI".into()),
            },
            TextBlock {
                block_id: "empty".into(),
                source: String::new(),
                translation: String::new(),
                story_generated_translation: None,
            },
        ],
    }
}
fn drafts() -> Value {
    json!({"translations":[{"block_id":"a","text":"Translated hello"}]})
}
fn gemini(text: &str) -> Value {
    json!({"candidates":[{"finishReason":"STOP","content":{"parts":[{"thought":true,"text":"ignored synthetic thought"},{"text":text}]}}]})
}
fn custom(text: &str) -> Value {
    json!({"choices":[{"finish_reason":"stop","message":{"content":text}}]})
}
fn config_gemini(origin: Option<String>) -> GeminiConfig {
    GeminiConfig {
        model: "Gemini-3.8-Flash".into(),
        api_key: "synthetic-secret".into(),
        timeout_seconds: 2,
        loopback_origin: origin,
    }
}
fn config_custom(origin: &str) -> CustomConfig {
    CustomConfig {
        model: "custom-model".into(),
        api_key: "synthetic-secret".into(),
        timeout_seconds: 2,
        api_url: format!("{origin}/owner/path/v1/"),
    }
}

struct Server {
    origin: String,
    requests: Arc<Mutex<Vec<(String, Value)>>>,
    task: Option<thread::JoinHandle<()>>,
    stop: Arc<AtomicBool>,
}
impl Server {
    fn new(
        replies: Vec<(u16, String, String)>,
        cancel: Option<Arc<AtomicBool>>,
        delay: Duration,
    ) -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let origin = format!("http://{}", listener.local_addr().unwrap());
        listener.set_nonblocking(true).unwrap();
        let requests = Arc::new(Mutex::new(Vec::new()));
        let captured = requests.clone();
        let stop = Arc::new(AtomicBool::new(false));
        let stopped = stop.clone();
        let task = thread::spawn(move || {
            for (status, headers, body) in replies {
                let mut stream = loop {
                    if stopped.load(Ordering::Acquire) {
                        return;
                    }
                    if let Ok((s, _)) = listener.accept() {
                        break s;
                    }
                    thread::sleep(Duration::from_millis(5));
                };
                stream.set_nonblocking(false).unwrap();
                stream
                    .set_read_timeout(Some(Duration::from_secs(3)))
                    .unwrap();
                let mut data = Vec::new();
                let mut buf = [0; 4096];
                let offset = loop {
                    let n = stream.read(&mut buf).unwrap();
                    if n == 0 {
                        return;
                    }
                    data.extend_from_slice(&buf[..n]);
                    if let Some(end) = data.windows(4).position(|w| w == b"\r\n\r\n") {
                        let header = String::from_utf8_lossy(&data[..end]);
                        let len = header
                            .lines()
                            .find_map(|l| {
                                l.to_ascii_lowercase()
                                    .strip_prefix("content-length: ")
                                    .and_then(|v| v.parse::<usize>().ok())
                            })
                            .unwrap();
                        if data.len() >= end + 4 + len {
                            break end + 4;
                        }
                    }
                };
                captured.lock().unwrap().push((
                    String::from_utf8_lossy(&data[..offset]).into(),
                    serde_json::from_slice(&data[offset..]).unwrap(),
                ));
                if let Some(c) = &cancel {
                    c.store(true, Ordering::Release);
                }
                thread::sleep(delay);
                let reply = format!(
                    "HTTP/1.1 {status} Test\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n{headers}\r\n{body}",
                    body.len()
                );
                // Timeouts deliberately close the client before this synthetic response.
                let _ = stream.write_all(reply.as_bytes());
            }
        });
        Self {
            origin,
            requests,
            task: Some(task),
            stop,
        }
    }
    fn success(provider: &str, count: usize) -> Self {
        let body = if provider == "gemini" {
            gemini(&drafts().to_string())
        } else {
            custom(&drafts().to_string())
        };
        Self::new(
            (0..count)
                .map(|_| (200, String::new(), body.to_string()))
                .collect(),
            None,
            Duration::ZERO,
        )
    }
}
impl Drop for Server {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        if let Some(t) = self.task.take() {
            let joined = t.join();
            if !thread::panicking() {
                assert!(joined.is_ok());
            }
        }
    }
}

#[test]
fn completed_envelopes_share_strict_ids_and_reject_ambiguous_partial_or_wrong_schema() {
    let r = request();
    for decode in [
        decode_gemini
            as fn(&TranslationRequest, &str) -> Result<TranslationResult, TranslationError>,
        decode_custom,
    ] {
        let wrap = if std::ptr::fn_addr_eq(
            decode,
            decode_gemini
                as fn(&TranslationRequest, &str) -> Result<TranslationResult, TranslationError>,
        ) {
            gemini
        } else {
            custom
        };
        let mut page = PageState {
            page_id: r.page_id.clone(),
            revision: r.revision,
            blocks: r.blocks.clone(),
        };
        let result = decode(&r, &wrap(&drafts().to_string()).to_string()).unwrap();
        apply_result(&mut page, &result, &AtomicBool::new(false)).unwrap();
        assert_eq!(page.blocks[1].translation, "Owner correction");
        assert_eq!(page.blocks[0].translation, "Translated hello");
        for draft in [
            json!({"translations":[]}),
            json!({"translations":[{"block_id":"wrong","text":"X"}]}),
            json!({"translations":[{"block_id":"a","text":""}]}),
            json!({"translations":[{"block_id":"a","text":"X"},{"block_id":"a","text":"Y"}]}),
            json!({"block_0":"positional fallback forbidden"}),
        ] {
            assert_eq!(
                decode(&r, &wrap(&draft.to_string()).to_string()).err(),
                Some(TranslationError::InvalidResponse)
            );
        }
        assert_eq!(
            decode(
                &r,
                &wrap("{\"translations\":[],\"translations\":[]}").to_string()
            )
            .err(),
            Some(TranslationError::InvalidResponse)
        );
        assert_eq!(
            decode(&r, &wrap("```json\n{}\n```").to_string()).err(),
            Some(TranslationError::InvalidResponse)
        );
    }
    assert_eq!(
        decode_gemini(
            &r,
            r#"{"promptFeedback":{"blockReason":"private-body-secret"}}"#
        )
        .err(),
        Some(TranslationError::Blocked)
    );
    assert_eq!(
        decode_gemini(&r, "{}").err(),
        Some(TranslationError::NoCandidates)
    );
    assert_eq!(
        decode_gemini(&r, r#"{"candidates":[{"finishReason":"MAX_TOKENS"}]}"#).err(),
        Some(TranslationError::OutputLimit)
    );
    assert_eq!(
        decode_custom(
            &r,
            r#"{"choices":[{"finish_reason":"length","message":{"content":"partial"}}]}"#
        )
        .err(),
        Some(TranslationError::OutputLimit)
    );
    let mut multiple = gemini(&drafts().to_string());
    let candidate = multiple["candidates"][0].clone();
    multiple["candidates"]
        .as_array_mut()
        .unwrap()
        .push(candidate);
    assert_eq!(
        decode_gemini(&r, &multiple.to_string()).err(),
        Some(TranslationError::InvalidResponse)
    );
    let mut blocked = custom(&drafts().to_string());
    blocked["choices"][0]["message"]["refusal"] = json!("private-secret");
    assert_eq!(
        decode_custom(&r, &blocked.to_string()).err(),
        Some(TranslationError::Blocked)
    );
    let mut tool = gemini(&drafts().to_string());
    tool["candidates"][0]["content"]["parts"][1]["functionCall"] = json!({"name":"unexpected"});
    assert_eq!(
        decode_gemini(&r, &tool.to_string()).err(),
        Some(TranslationError::InvalidResponse)
    );
    let mut tool = custom(&drafts().to_string());
    tool["choices"][0]["message"]["function_call"] = json!({"name":"unexpected"});
    assert_eq!(
        decode_custom(&r, &tool.to_string()).err(),
        Some(TranslationError::InvalidResponse)
    );
    assert_eq!(
        decode_gemini(&r, "{\"candidates\":[").err(),
        Some(TranslationError::InvalidResponse)
    );
    assert_eq!(
        decode_custom(&r, "{\"choices\":[").err(),
        Some(TranslationError::InvalidResponse)
    );
}

#[test]
fn native_http_preserves_provider_shapes_context_ownership_cache_and_revision_guards() {
    for name in ["gemini", "custom"] {
        let server = Server::success(name, 2);
        let g = config_gemini(Some(server.origin.clone()));
        let c = config_custom(&server.origin);
        let provider = if name == "gemini" {
            Provider::Gemini(&g)
        } else {
            Provider::Custom(&c)
        };
        let r = request();
        let mut options = TranslationOptions::default();
        options.context.general_rules = "Synthetic authoritative rule".into();
        let mut cache = TranslationCache::new(4, 128 * 1024).unwrap();
        let output =
            translate_page(&r, provider, &options, &mut cache, &AtomicBool::new(false)).unwrap();
        assert_eq!(output.request_count, 1);
        let mut stale = PageState {
            page_id: r.page_id.clone(),
            revision: r.revision,
            blocks: r.blocks.clone(),
        };
        stale.blocks[0].source.push('!');
        assert_eq!(
            apply_result(&mut stale, &output.result, &AtomicBool::new(false)).err(),
            Some(TranslationError::Stale)
        );
        let mut rebound = r.clone();
        rebound.revision += 1;
        assert!(
            translate_page(
                &rebound,
                provider,
                &options,
                &mut cache,
                &AtomicBool::new(false)
            )
            .unwrap()
            .from_cache
        );
        options.credential_revision += 1;
        assert!(
            !translate_page(&r, provider, &options, &mut cache, &AtomicBool::new(false))
                .unwrap()
                .from_cache
        );
        let requests = server.requests.lock().unwrap();
        let (headers, body) = &requests[0];
        assert!(!body.to_string().contains("synthetic-secret"));
        if name == "gemini" {
            assert!(headers.contains("/v1beta/models/gemini-3.8-flash:generateContent"));
            assert!(
                headers
                    .to_ascii_lowercase()
                    .contains("x-goog-api-key: synthetic-secret")
            );
            assert_eq!(
                body["generationConfig"]["thinkingConfig"]["thinkingLevel"],
                "low"
            );
            assert!(body["generationConfig"].get("temperature").is_none());
            assert!(
                body["contents"][0]["parts"][0]["text"]
                    .as_str()
                    .unwrap()
                    .contains("Synthetic authoritative rule")
            );
        } else {
            assert!(headers.contains("/owner/path/v1/chat/completions"));
            assert!(
                headers
                    .to_ascii_lowercase()
                    .contains("authorization: bearer synthetic-secret")
            );
            assert_eq!(body["model"], "custom-model");
            assert_eq!(body["max_completion_tokens"], 5000);
            assert!(body.get("format").is_none());
        }
    }
}

#[test]
fn online_errors_never_echo_bodies_redirect_or_retry_custom() {
    for status in [302, 400, 401, 403, 404, 429, 500, 503] {
        for name in ["gemini", "custom"] {
            let server = Server::new(
                vec![(
                    status,
                    "Retry-After: 31\r\nLocation: http://example.invalid/secret\r\n".into(),
                    "synthetic-secret body".into(),
                )],
                None,
                Duration::ZERO,
            );
            let g = config_gemini(Some(server.origin.clone()));
            let c = config_custom(&server.origin);
            let provider = if name == "gemini" {
                Provider::Gemini(&g)
            } else {
                Provider::Custom(&c)
            };
            let mut cache = TranslationCache::new(1, 4096).unwrap();
            let error = translate_page(
                &request(),
                provider,
                &TranslationOptions::default(),
                &mut cache,
                &AtomicBool::new(false),
            )
            .err()
            .unwrap();
            assert_eq!(error, TranslationError::OnlineHttp(status));
            assert!(!error.to_string().contains("secret"));
            assert!(cache.is_empty());
            assert_eq!(server.requests.lock().unwrap().len(), 1);
        }
    }
}

#[test]
fn gemini_retries_only_transient_status_with_cancel_and_attempt_count() {
    let valid = gemini(&drafts().to_string()).to_string();
    let server = Server::new(
        vec![
            (429, "Retry-After: 0\r\n".into(), "{}".into()),
            (
                503,
                String::new(),
                r#"{"error":{"details":[{"retryDelay":"0s"}]}}"#.into(),
            ),
            (200, String::new(), valid),
        ],
        None,
        Duration::ZERO,
    );
    let mut cache = TranslationCache::new(1, 4096).unwrap();
    let output = translate_page(
        &request(),
        &config_gemini(Some(server.origin.clone())),
        &TranslationOptions::default(),
        &mut cache,
        &AtomicBool::new(false),
    )
    .unwrap();
    assert_eq!(output.request_count, 3);
    let cancel = Arc::new(AtomicBool::new(false));
    let server = Server::new(
        vec![(429, "Retry-After: 1\r\n".into(), "{}".into())],
        Some(cancel.clone()),
        Duration::ZERO,
    );
    cache.clear();
    assert_eq!(
        translate_page(
            &request(),
            &config_gemini(Some(server.origin.clone())),
            &TranslationOptions::default(),
            &mut cache,
            &cancel
        )
        .err(),
        Some(TranslationError::Cancelled)
    );
    assert!(cache.is_empty());
}

#[test]
fn exhausted_retry_and_cancel_during_retry_wait_have_no_partial_cache() {
    let server = Server::new(
        (0..3)
            .map(|_| (503, "Retry-After: 0\r\n".into(), "{}".into()))
            .collect(),
        None,
        Duration::ZERO,
    );
    let mut cache = TranslationCache::new(1, 4096).unwrap();
    assert_eq!(
        translate_page(
            &request(),
            &config_gemini(Some(server.origin.clone())),
            &TranslationOptions::default(),
            &mut cache,
            &AtomicBool::new(false)
        )
        .err(),
        Some(TranslationError::OnlineHttp(503))
    );
    assert_eq!(server.requests.lock().unwrap().len(), 3);
    assert!(cache.is_empty());
    let server = Server::new(
        vec![(429, "Retry-After: 5\r\n".into(), "{}".into())],
        None,
        Duration::ZERO,
    );
    let cancel = Arc::new(AtomicBool::new(false));
    let signal = cancel.clone();
    let requests = server.requests.clone();
    let trigger = thread::spawn(move || {
        while requests.lock().unwrap().is_empty() {
            thread::sleep(Duration::from_millis(5));
        }
        thread::sleep(Duration::from_millis(100));
        signal.store(true, Ordering::Release);
    });
    let started = std::time::Instant::now();
    assert_eq!(
        translate_page(
            &request(),
            &config_gemini(Some(server.origin.clone())),
            &TranslationOptions::default(),
            &mut cache,
            &cancel
        )
        .err(),
        Some(TranslationError::Cancelled)
    );
    trigger.join().unwrap();
    assert!(started.elapsed() < Duration::from_secs(2));
    assert_eq!(server.requests.lock().unwrap().len(), 1);
    assert!(cache.is_empty());
}

#[test]
fn online_timeout_cancel_and_configuration_bounds_are_truthful() {
    for name in ["gemini", "custom"] {
        let server = Server::new(
            vec![(200, String::new(), "{}".into())],
            None,
            Duration::from_millis(1200),
        );
        let mut g = config_gemini(Some(server.origin.clone()));
        g.timeout_seconds = 1;
        let mut c = config_custom(&server.origin);
        c.timeout_seconds = 1;
        let provider = if name == "gemini" {
            Provider::Gemini(&g)
        } else {
            Provider::Custom(&c)
        };
        let mut cache = TranslationCache::new(1, 4096).unwrap();
        assert_eq!(
            translate_page(
                &request(),
                provider,
                &TranslationOptions::default(),
                &mut cache,
                &AtomicBool::new(false)
            )
            .err(),
            Some(TranslationError::Timeout)
        );
        assert!(cache.is_empty());
    }
    let mut g = config_gemini(Some("http://external.invalid".into()));
    assert!(g.endpoint().is_err());
    g.loopback_origin = None;
    g.model = "Gemini-2.5-Pro".into();
    assert!(g.endpoint().unwrap().contains("gemini-2.5-pro"));
    let plan = prepare_translation(&request(), &g, &TranslationOptions::default()).unwrap();
    assert!(
        plan.bodies()[0]["generationConfig"]
            .get("thinkingConfig")
            .is_none()
    );
    g.model = "Gemini-3.5-Flash-Lite".into();
    let plan = prepare_translation(&request(), &g, &TranslationOptions::default()).unwrap();
    assert_eq!(
        plan.bodies()[0]["generationConfig"]["thinkingConfig"]["thinkingLevel"],
        "minimal"
    );
    for url in [
        "http://secret@localhost/v1",
        "https://localhost/v1?secret=key",
        "https://localhost/v1#secret",
    ] {
        assert!(config_custom(url).endpoint().is_err());
    }
}

#[test]
fn later_online_chunk_failure_cannot_cache_or_apply_a_partial_page() {
    for name in ["gemini", "custom"] {
        let mut r = request();
        r.blocks = vec![r.blocks[0].clone()];
        r.blocks[0].source = "synthetic ".repeat(240);
        let mut second = r.blocks[0].clone();
        second.block_id = "second".into();
        r.blocks.push(second);
        let valid = if name == "gemini" {
            gemini(&drafts().to_string())
        } else {
            custom(&drafts().to_string())
        };
        let server = Server::new(
            vec![
                (200, String::new(), valid.to_string()),
                (500, String::new(), "private".into()),
            ],
            None,
            Duration::ZERO,
        );
        let g = config_gemini(Some(server.origin.clone()));
        let c = config_custom(&server.origin);
        let provider = if name == "gemini" {
            Provider::Gemini(&g)
        } else {
            Provider::Custom(&c)
        };
        let options = TranslationOptions {
            max_request_bytes: 4400,
            ..Default::default()
        };
        assert_eq!(
            prepare_translation(&r, provider, &options)
                .unwrap()
                .chunk_count(),
            2
        );
        let mut cache = TranslationCache::new(1, 16 * 1024).unwrap();
        assert_eq!(
            translate_page(&r, provider, &options, &mut cache, &AtomicBool::new(false)).err(),
            Some(TranslationError::OnlineHttp(500))
        );
        assert!(cache.is_empty());
        assert!(r.blocks.iter().all(|b| b.translation.is_empty()));
    }
}
