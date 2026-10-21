#![expect(
    clippy::unwrap_used,
    reason = "Loopback fixture setup and assertions fail loudly"
)]
use moxzk_translation_spike::{service::*, *};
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

struct Fixture {
    host: String,
    requests: Arc<Mutex<Vec<Value>>>,
    stop: Arc<AtomicBool>,
    task: Option<thread::JoinHandle<()>>,
}
impl Fixture {
    fn new(fail_at: Option<usize>, cancel_at: Option<(usize, Arc<AtomicBool>)>) -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let address = listener.local_addr().unwrap();
        listener.set_nonblocking(true).unwrap();
        let requests = Arc::new(Mutex::new(Vec::new()));
        let captured = requests.clone();
        let stop = Arc::new(AtomicBool::new(false));
        let stopped = stop.clone();
        let task = thread::spawn(move || {
            while !stopped.load(Ordering::Acquire) {
                let Ok((mut stream, _)) = listener.accept() else {
                    thread::sleep(Duration::from_millis(5));
                    continue;
                };
                // Windows accepted sockets inherit the listener's nonblocking mode.
                stream.set_nonblocking(false).unwrap();
                stream
                    .set_read_timeout(Some(Duration::from_secs(3)))
                    .unwrap();
                let mut data = Vec::new();
                let mut buffer = [0; 4096];
                let offset = loop {
                    let n = stream.read(&mut buffer).unwrap();
                    if n == 0 {
                        return;
                    }
                    data.extend_from_slice(&buffer[..n]);
                    if let Some(end) = data.windows(4).position(|w| w == b"\r\n\r\n") {
                        let header = String::from_utf8_lossy(&data[..end]);
                        let len = header
                            .lines()
                            .find_map(|line| {
                                line.to_lowercase()
                                    .strip_prefix("content-length: ")
                                    .and_then(|s| s.parse::<usize>().ok())
                            })
                            .unwrap_or(0);
                        if data.len() >= end + 4 + len {
                            break end + 4;
                        }
                    }
                };
                let body: Value = serde_json::from_slice(&data[offset..]).unwrap();
                let index = {
                    let mut all = captured.lock().unwrap();
                    all.push(body.clone());
                    all.len()
                };
                let source = body["messages"][1]["content"]
                    .as_str()
                    .unwrap()
                    .rsplit_once("Translate only the following requested blocks:\n")
                    .unwrap()
                    .1;
                let blocks: Vec<Value> = serde_json::from_str(source).unwrap();
                let translations:Vec<Value>=blocks.iter().map(|b|json!({"block_id":b["block_id"],"text":format!("Translated: {}",b["source"].as_str().unwrap())})).collect();
                let response=json!({"done":true,"done_reason":"stop","message":{"content":json!({"translations":translations}).to_string()}}).to_string();
                if let Some((cancel_index, cancel)) = &cancel_at
                    && *cancel_index == index
                {
                    cancel.store(true, Ordering::Release);
                }
                let status = if fail_at == Some(index) { 500 } else { 200 };
                let response = format!(
                    "HTTP/1.1 {status} Test\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{response}",
                    response.len()
                );
                stream.write_all(response.as_bytes()).unwrap();
            }
        });
        Self {
            host: format!("http://{address}"),
            requests,
            stop,
            task: Some(task),
        }
    }
    fn config(&self) -> OllamaConfig {
        OllamaConfig {
            mode: HostMode::Remote,
            host: self.host.clone(),
            model: "offline-fixture".into(),
            api_key: None,
            timeout_seconds: 3,
        }
    }
    fn count(&self) -> usize {
        self.requests.lock().unwrap().len()
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        if let Some(task) = self.task.take() {
            let joined = task.join();
            if !thread::panicking() {
                assert!(joined.is_ok(), "Loopback fixture thread failed");
            }
        }
    }
}
fn request() -> TranslationRequest {
    TranslationRequest {
        page_id: "page".into(),
        revision: 1,
        source_lang: "English".into(),
        target_lang: "English".into(),
        blocks: (0..4)
            .map(|i| TextBlock {
                block_id: format!("b{i}"),
                source: format!("Source {i}: {}", "dialogue ".repeat(40)),
                translation: String::new(),
                story_generated_translation: None,
            })
            .collect(),
    }
}
fn cache() -> TranslationCache {
    TranslationCache::new(4, 128 * 1024).unwrap()
}

#[test]
fn retained_ollama_timeout_range_accepts_ui_edges_and_keeps_api_minimum() {
    let mut config = OllamaConfig {
        mode: HostMode::Local,
        host: String::new(),
        model: "offline-fixture".into(),
        api_key: Some("fixture-key".into()),
        timeout_seconds: 300,
    };
    for mode in [HostMode::Local, HostMode::Cloud, HostMode::Remote] {
        config.mode = mode;
        config.host = "http://127.0.0.1:1".into();
        for timeout in [1, 10, 300, 301, 3600] {
            config.timeout_seconds = timeout;
            assert!(config.endpoint().is_ok(), "timeout {timeout}");
        }
        for timeout in [0, 3601, u64::MAX] {
            config.timeout_seconds = timeout;
            assert_eq!(config.endpoint(), Err(TranslationError::InvalidRequest));
        }
    }
}

#[test]
fn retained_online_timeouts_keep_their_existing_range() {
    use moxzk_translation_spike::providers::{CustomConfig, GeminiConfig};
    let mut gemini = GeminiConfig {
        model: "gemini-2.5-pro".into(),
        api_key: "fixture-key".into(),
        timeout_seconds: 30,
        loopback_origin: None,
    };
    let mut custom = CustomConfig {
        api_url: "http://127.0.0.1:1/v1".into(),
        model: "offline-fixture".into(),
        api_key: String::new(),
        timeout_seconds: 120,
    };
    assert!(gemini.endpoint().is_ok());
    assert!(custom.endpoint().is_ok());
    for timeout in [0, 301, 3600] {
        gemini.timeout_seconds = timeout;
        custom.timeout_seconds = timeout;
        assert_eq!(gemini.endpoint(), Err(TranslationError::InvalidRequest));
        assert_eq!(custom.endpoint(), Err(TranslationError::InvalidRequest));
    }
}

#[test]
fn retained_generation_ranges_validate_before_io() {
    let config = OllamaConfig {
        mode: HostMode::Local,
        host: String::new(),
        model: "offline-fixture".into(),
        api_key: None,
        timeout_seconds: 3600,
    };
    let mut empty = request();
    empty.blocks.clear();
    for (num_ctx, num_predict, temperature) in [
        (512, 128, 0.0),
        (8192, 5000, 0.2),
        (1_048_576, 1_048_576, 2.0),
        (8192, 1, 1.0),
    ] {
        let options = TranslationOptions {
            num_ctx,
            num_predict,
            temperature,
            ..TranslationOptions::default()
        };
        assert!(prepare_translation(&empty, &config, &options).is_ok());
    }
    for (num_ctx, num_predict, temperature) in [
        (511, 5000, 0.2),
        (1_048_577, 5000, 0.2),
        (8192, 0, 0.2),
        (8192, 1_048_577, 0.2),
        (8192, 5000, -0.1),
        (8192, 5000, 2.1),
        (8192, 5000, f32::NAN),
        (8192, 5000, f32::INFINITY),
    ] {
        let options = TranslationOptions {
            num_ctx,
            num_predict,
            temperature,
            ..TranslationOptions::default()
        };
        assert!(matches!(
            prepare_translation(&empty, &config, &options),
            Err(TranslationError::InvalidRequest)
        ));
    }
}

#[test]
fn retained_nondefault_generation_values_reach_ollama_http_body() {
    let fixture = Fixture::new(None, None);
    let mut config = fixture.config();
    config.timeout_seconds = 3600;
    let mut r = request();
    r.blocks.truncate(1);
    r.blocks[0].source = "Hello.".into();
    for (num_ctx, num_predict, temperature) in [
        (512, 128, 0.0),
        (4096, 128, 0.75),
        (1_048_576, 1_048_576, 2.0),
    ] {
        let options = TranslationOptions {
            num_ctx,
            num_predict,
            temperature,
            ..TranslationOptions::default()
        };
        let outcome =
            translate_page(&r, &config, &options, &mut cache(), &AtomicBool::new(false)).unwrap();
        assert_eq!(outcome.request_count, 1);
        let captured = fixture.requests.lock().unwrap();
        let body = captured.last().unwrap();
        assert_eq!(
            body["options"],
            json!({"num_ctx":num_ctx,"num_predict":num_predict,"temperature":temperature})
        );
        assert_eq!(body["keep_alive"], "5m");
    }
}

#[test]
fn small_ollama_context_floor_keeps_payload_and_absolute_body_bounds() {
    let fixture = Fixture::new(None, None);
    let mut r = request();
    r.blocks.truncate(1);
    r.blocks[0].source = "dialogue ".repeat(1000);
    let mut options = TranslationOptions {
        num_ctx: 512,
        max_request_bytes: 4096,
        ..TranslationOptions::default()
    };
    assert!(matches!(
        prepare_translation(&r, &fixture.config(), &options),
        Err(TranslationError::InvalidRequest)
    ));
    r.blocks[0].source = "Hello.".into();
    options.context.story_rules = "context ".repeat(1000);
    assert!(matches!(
        prepare_translation(&r, &fixture.config(), &options),
        Err(TranslationError::InvalidRequest)
    ));
    assert_eq!(fixture.count(), 0);
}
fn page(r: &TranslationRequest) -> PageState {
    PageState {
        page_id: r.page_id.clone(),
        revision: r.revision,
        blocks: r.blocks.clone(),
    }
}

#[test]
fn chunked_page_applies_atomically_and_cache_hit_rebinds_current_revision() {
    let fixture = Fixture::new(None, None);
    let r = request();
    let options = TranslationOptions {
        max_request_bytes: 2500,
        ..TranslationOptions::default()
    };
    let plan = prepare_translation(&r, &fixture.config(), &options).unwrap();
    assert!(plan.chunk_count() > 1);
    assert!(plan.bodies().iter().all(|b| b.to_string().len() <= 2500));
    let mut cache = cache();
    let outcome = translate_page(
        &r,
        &fixture.config(),
        &options,
        &mut cache,
        &AtomicBool::new(false),
    )
    .unwrap();
    assert_eq!(outcome.request_count, plan.chunk_count());
    let mut p = page(&r);
    apply_result(&mut p, &outcome.result, &AtomicBool::new(false)).unwrap();
    assert!(
        p.blocks
            .iter()
            .all(|b| b.translation.starts_with("Translated: Source"))
    );
    let mut next = r.clone();
    next.revision = 10;
    let hit = translate_page(
        &next,
        &fixture.config(),
        &options,
        &mut cache,
        &AtomicBool::new(false),
    )
    .unwrap();
    assert!(hit.from_cache);
    assert_eq!(hit.request_count, 0);
    let mut p = page(&next);
    apply_result(&mut p, &hit.result, &AtomicBool::new(false)).unwrap();
    assert_eq!(p.revision, 11);
    assert_eq!(fixture.count(), plan.chunk_count());
    let mut stale = page(&next);
    stale.blocks[0].translation = "owner edit during cache lookup".into();
    assert_eq!(
        apply_result(&mut stale, &hit.result, &AtomicBool::new(false)),
        Err(TranslationError::Stale)
    );
}

#[test]
fn later_chunk_failure_or_cancel_does_not_cache_partial_page_or_change_snapshot() {
    let r = request();
    let options = TranslationOptions {
        max_request_bytes: 2500,
        ..TranslationOptions::default()
    };
    let fixture = Fixture::new(Some(2), None);
    let mut cache = cache();
    assert_eq!(
        translate_page(
            &r,
            &fixture.config(),
            &options,
            &mut cache,
            &AtomicBool::new(false)
        )
        .err(),
        Some(TranslationError::Provider)
    );
    assert!(cache.is_empty());
    assert!(r.blocks.iter().all(|b| b.translation.is_empty()));
    assert_eq!(fixture.count(), 2);
    let cancel = Arc::new(AtomicBool::new(false));
    let fixture = Fixture::new(None, Some((2, cancel.clone())));
    assert_eq!(
        translate_page(&r, &fixture.config(), &options, &mut cache, &cancel).err(),
        Some(TranslationError::Cancelled)
    );
    assert!(cache.is_empty());
    assert_eq!(fixture.count(), 2);
}

#[test]
fn selection_force_and_explicit_manual_replacement_are_distinct() {
    let fixture = Fixture::new(None, None);
    let mut r = request();
    r.blocks[0].translation = "manual correction".into();
    r.blocks[1].translation = "AI draft".into();
    r.blocks[1].story_generated_translation = Some("AI draft".into());
    let mut options = TranslationOptions {
        selected_ids: Some(vec!["b0".into(), "b1".into()]),
        ..TranslationOptions::default()
    };
    let mut cache = cache();
    let skipped = translate_page(
        &r,
        &fixture.config(),
        &options,
        &mut cache,
        &AtomicBool::new(false),
    )
    .unwrap();
    assert_eq!(skipped.request_count, 0);
    options.force_retranslate = true;
    let forced = translate_page(
        &r,
        &fixture.config(),
        &options,
        &mut cache,
        &AtomicBool::new(false),
    )
    .unwrap();
    let mut p = page(&r);
    apply_result(&mut p, &forced.result, &AtomicBool::new(false)).unwrap();
    assert_eq!(p.blocks[0], r.blocks[0]);
    assert_ne!(p.blocks[1].translation, r.blocks[1].translation);
    assert_eq!(p.blocks[2], r.blocks[2]);
    options.replace_manual = true;
    let replaced = translate_page(
        &r,
        &fixture.config(),
        &options,
        &mut cache,
        &AtomicBool::new(false),
    )
    .unwrap();
    let mut p = page(&r);
    apply_result(&mut p, &replaced.result, &AtomicBool::new(false)).unwrap();
    assert!(p.blocks[0].translation.starts_with("Translated:"));
    assert_eq!(
        p.blocks[0].story_generated_translation.as_deref(),
        Some(p.blocks[0].translation.as_str())
    );
    options.force_retranslate = false;
    assert!(prepare_translation(&r, &fixture.config(), &options).is_err());
    options.replace_manual = false;
    options.selected_ids = Some(vec!["missing".into()]);
    assert!(prepare_translation(&r, &fixture.config(), &options).is_err());
}

#[test]
fn cache_invalidates_model_source_languages_context_generation_and_auth_scope() {
    let fixture = Fixture::new(None, None);
    let mut r = request();
    r.blocks.truncate(1);
    let mut config = fixture.config();
    let mut options = TranslationOptions::default();
    let mut cache = TranslationCache::new(32, 512 * 1024).unwrap();
    translate_page(&r, &config, &options, &mut cache, &AtomicBool::new(false)).unwrap();
    for change in 0..9 {
        match change {
            0 => config.model = "changed-model".into(),
            1 => r.blocks[0].source.push_str(" edited"),
            2 => r.target_lang = "French".into(),
            3 => r.source_lang = "Japanese".into(),
            4 => options.context.story_rules = "Use scoped informal phrasing.".into(),
            5 => options.temperature = 0.0,
            6 => options.credential_revision += 1,
            7 => options.model_revision = "different-model-digest".into(),
            _ => config.api_key = Some("offline-not-a-real-key".into()),
        };
        let output =
            translate_page(&r, &config, &options, &mut cache, &AtomicBool::new(false)).unwrap();
        assert!(!output.from_cache);
    }
    assert_eq!(fixture.count(), 10);
    let output =
        translate_page(&r, &config, &options, &mut cache, &AtomicBool::new(false)).unwrap();
    assert!(output.from_cache);
    options.force_retranslate = true;
    assert!(
        !translate_page(&r, &config, &options, &mut cache, &AtomicBool::new(false))
            .unwrap()
            .from_cache
    );
    assert_eq!(fixture.count(), 11);
}

#[test]
fn all_requests_prepare_before_io_and_cache_capacity_is_bounded() {
    let fixture = Fixture::new(None, None);
    let mut r = request();
    r.blocks[3].source = "oversized dialogue ".repeat(5000);
    let options = TranslationOptions {
        max_request_bytes: 2500,
        ..TranslationOptions::default()
    };
    let mut cache = cache();
    assert!(
        translate_page(
            &r,
            &fixture.config(),
            &options,
            &mut cache,
            &AtomicBool::new(false)
        )
        .is_err()
    );
    assert_eq!(fixture.count(), 0);
    let mut r = request();
    r.blocks.truncate(1);
    let mut cache = TranslationCache::new(1, 128 * 1024).unwrap();
    let options = TranslationOptions::default();
    translate_page(
        &r,
        &fixture.config(),
        &options,
        &mut cache,
        &AtomicBool::new(false),
    )
    .unwrap();
    r.blocks[0].source.push_str("different");
    translate_page(
        &r,
        &fixture.config(),
        &options,
        &mut cache,
        &AtomicBool::new(false),
    )
    .unwrap();
    assert_eq!(cache.len(), 1);
    cache.clear();
    assert!(cache.is_empty());
}
