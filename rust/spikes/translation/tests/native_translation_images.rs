#![expect(
    clippy::unwrap_used,
    reason = "Loopback fixture setup and assertions fail loudly"
)]
use base64::{Engine as _, engine::general_purpose::STANDARD};
use moxzk_translation_spike::{image_context::ImageContext, providers::*, service::*, *};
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
    origin: String,
    bodies: Arc<Mutex<Vec<(String, Value)>>>,
    stop: Arc<AtomicBool>,
    task: Option<thread::JoinHandle<()>>,
}
impl Fixture {
    fn new(
        capabilities: Value,
        show_status: u16,
        fail_at: usize,
        cancel_at: Option<(usize, Arc<AtomicBool>)>,
    ) -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        listener.set_nonblocking(true).unwrap();
        let origin = format!("http://{}", listener.local_addr().unwrap());
        let bodies = Arc::new(Mutex::new(Vec::new()));
        let captured = bodies.clone();
        let stop = Arc::new(AtomicBool::new(false));
        let stopped = stop.clone();
        let task = thread::spawn(move || {
            let mut generation = 0;
            while !stopped.load(Ordering::Acquire) {
                let Ok((mut socket, _)) = listener.accept() else {
                    thread::sleep(Duration::from_millis(2));
                    continue;
                };
                socket.set_nonblocking(false).unwrap();
                socket
                    .set_read_timeout(Some(Duration::from_secs(3)))
                    .unwrap();
                let mut data = Vec::new();
                let mut buffer = [0; 8192];
                let (offset, path) = loop {
                    let n = socket.read(&mut buffer).unwrap();
                    if n == 0 {
                        return;
                    }
                    data.extend_from_slice(&buffer[..n]);
                    if let Some(end) = data.windows(4).position(|w| w == b"\r\n\r\n") {
                        let header = String::from_utf8_lossy(&data[..end]);
                        let len: usize = header
                            .lines()
                            .find_map(|line| {
                                line.to_lowercase()
                                    .strip_prefix("content-length: ")
                                    .and_then(|n| n.parse().ok())
                            })
                            .unwrap();
                        if data.len() >= end + 4 + len {
                            break (
                                end + 4,
                                header
                                    .lines()
                                    .next()
                                    .unwrap()
                                    .split_whitespace()
                                    .nth(1)
                                    .unwrap()
                                    .to_owned(),
                            );
                        }
                    }
                };
                let body: Value = serde_json::from_slice(&data[offset..]).unwrap();
                captured.lock().unwrap().push((path.clone(), body.clone()));
                let (status, response) = if path == "/api/show" {
                    (
                        show_status,
                        json!({"capabilities":capabilities}).to_string(),
                    )
                } else {
                    generation += 1;
                    let text = if path.contains("generateContent") {
                        body["contents"][0]["parts"]
                            .as_array()
                            .unwrap()
                            .iter()
                            .find_map(|p| p["text"].as_str())
                            .unwrap()
                    } else if path.ends_with("completions") {
                        body["messages"][1]["content"][0]["text"].as_str().unwrap()
                    } else {
                        body["messages"][1]["content"].as_str().unwrap()
                    };
                    let blocks: Vec<Value> = serde_json::from_str(
                        text.rsplit_once("Translate only the following requested blocks:\n")
                            .unwrap()
                            .1,
                    )
                    .unwrap();
                    let draft = json!({"translations": blocks.iter().map(|b|json!({"block_id":b["block_id"],"text":"translated"})).collect::<Vec<_>>()}).to_string();
                    let response = if path.contains("generateContent") {
                        json!({"candidates":[{"finishReason":"STOP","content":{"parts":[{"text":draft}]}}]})
                    } else if path.ends_with("completions") {
                        json!({"choices":[{"finish_reason":"stop","message":{"content":draft}}]})
                    } else {
                        json!({"done":true,"done_reason":"stop","message":{"content":draft}})
                    };
                    if let Some((index, cancel)) = &cancel_at
                        && generation == *index
                    {
                        cancel.store(true, Ordering::Release);
                    }
                    (
                        if generation == fail_at { 500 } else { 200 },
                        response.to_string(),
                    )
                };
                let _ = write!(
                    socket,
                    "HTTP/1.1 {status} Test\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{response}",
                    response.len()
                );
            }
        });
        Self {
            origin,
            bodies,
            stop,
            task: Some(task),
        }
    }
    fn ollama(&self) -> OllamaConfig {
        OllamaConfig {
            mode: HostMode::Remote,
            host: self.origin.clone(),
            model: "vision-test".into(),
            api_key: None,
            timeout_seconds: 3,
        }
    }
    fn count(&self) -> usize {
        self.bodies.lock().unwrap().len()
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        if let Some(task) = self.task.take() {
            let joined = task.join();
            if !thread::panicking() {
                assert!(joined.is_ok());
            }
        }
    }
}
fn page() -> TranslationRequest {
    TranslationRequest {
        page_id: "p".into(),
        revision: 1,
        source_lang: "English".into(),
        target_lang: "English".into(),
        blocks: vec![TextBlock {
            block_id: "block-1".into(),
            source: "Hello".into(),
            translation: String::new(),
            story_generated_translation: None,
        }],
    }
}
fn cache() -> TranslationCache {
    TranslationCache::new(8, 128 * 1024).unwrap()
}
// The native image seam validates pixels; these envelope fixtures isolate provider serialization.
fn jpeg(byte: u8) -> Vec<u8> {
    vec![0xff, 0xd8, 0xff, byte, 0xff, 0xd9]
}
fn png() -> Vec<u8> {
    STANDARD.decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=").unwrap()
}
fn options(byte: u8, geometry: &str) -> TranslationOptions {
    TranslationOptions {
        image_input_enabled: true,
        image_context: Some(Arc::new(
            ImageContext::new(jpeg(byte), Some(png()), geometry.into()).unwrap(),
        )),
        start_local_service: false,
        ..Default::default()
    }
}
#[test]
fn image_context_is_bounded_redacted_and_not_saved_or_deserialized() {
    let options = options(1, "block-1 [1,2,3,4]");
    assert_eq!(
        format!("{:?}", options.image_context.unwrap()),
        "ImageContext([redacted])"
    );
    let serialized = serde_json::to_string(&super_options()).unwrap();
    assert!(!serialized.contains("image_context"));
    assert!(!serialized.contains("/9j/"));
    let parsed: TranslationOptions = serde_json::from_value(
        json!({"image_input_enabled":true,"image_context":{"page":"attacker"}}),
    )
    .unwrap();
    assert!(parsed.image_context.is_none());
    assert!(!TranslationOptions::default().image_input_enabled);
    assert!(ImageContext::new(vec![], None, "block-1".into()).is_err());
    assert!(ImageContext::new(jpeg(1), Some(vec![0; 50]), "block-1".into()).is_err());
    assert!(ImageContext::new(jpeg(1), None, "x".repeat(32769)).is_err());
    let mut large = vec![0; 12 * 1024 * 1024 + 1];
    large[..3].copy_from_slice(&[0xff, 0xd8, 0xff]);
    let end = large.len();
    large[end - 2..].copy_from_slice(&[0xff, 0xd9]);
    assert!(ImageContext::new(large, None, "block-1".into()).is_err());
}
fn super_options() -> TranslationOptions {
    options(1, "block-1 [1,2,3,4]")
}
#[test]
fn each_provider_sends_ordered_decodable_images_with_geometry_but_plans_keep_text_only() {
    for kind in ["Ollama", "Gemini", "Custom"] {
        let fixture = Fixture::new(json!(["vision"]), 200, 0, None);
        let ollama = fixture.ollama();
        let gemini = GeminiConfig {
            model: "gemini-3.8-flash".into(),
            api_key: "test".into(),
            timeout_seconds: 3,
            loopback_origin: Some(fixture.origin.clone()),
        };
        let custom = CustomConfig {
            api_url: format!("{}/v1", fixture.origin),
            model: "test".into(),
            api_key: String::new(),
            timeout_seconds: 3,
        };
        let provider = match kind {
            "Ollama" => Provider::Ollama(&ollama),
            "Gemini" => Provider::Gemini(&gemini),
            _ => Provider::Custom(&custom),
        };
        let options = options(8, "block-1 [1,2,3,4]");
        let plan = prepare_translation(&page(), provider, &options).unwrap();
        let planned = serde_json::to_string(plan.bodies()).unwrap();
        assert!(planned.contains("block-1 [1,2,3,4]"));
        assert!(!planned.contains("/9j/"));
        let outcome = translate_page(
            &page(),
            provider,
            &options,
            &mut cache(),
            &AtomicBool::new(false),
        )
        .unwrap();
        assert_eq!(outcome.request_count, 1);
        let bodies = fixture.bodies.lock().unwrap();
        let body = &bodies.last().unwrap().1;
        let encoded = match kind {
            "Ollama" => {
                assert_eq!(body["messages"][1]["images"].as_array().unwrap().len(), 2);
                assert_eq!(
                    STANDARD
                        .decode(body["messages"][1]["images"][1].as_str().unwrap())
                        .unwrap(),
                    png()
                );
                assert!(
                    body["messages"][1]["content"]
                        .as_str()
                        .unwrap()
                        .contains("not another scene")
                );
                body["messages"][1]["images"][0].as_str().unwrap()
            }
            "Gemini" => {
                assert_eq!(body["contents"][0]["parts"].as_array().unwrap().len(), 2);
                assert_eq!(
                    body["contents"][0]["parts"][0]["inline_data"]["mime_type"],
                    "image/jpeg"
                );
                assert!(body["contents"][0]["parts"][1]["text"].is_string());
                body["contents"][0]["parts"][0]["inline_data"]["data"]
                    .as_str()
                    .unwrap()
            }
            _ => {
                assert_eq!(body["messages"][1]["content"].as_array().unwrap().len(), 2);
                assert_eq!(body["messages"][1]["content"][0]["type"], "text");
                body["messages"][1]["content"][1]["image_url"]["url"]
                    .as_str()
                    .unwrap()
                    .strip_prefix("data:image/jpeg;base64,")
                    .unwrap()
            }
        };
        assert_eq!(STANDARD.decode(encoded).unwrap(), jpeg(8));
    }
}
#[test]
fn bytes_geometry_and_mode_change_cache_identity_without_retaining_payload_in_cache() {
    let fixture = Fixture::new(json!(["vision"]), 200, 0, None);
    let config = fixture.ollama();
    let mut cache = cache();
    let cancel = AtomicBool::new(false);
    let mut options = options(1, "block-1 [1,2,3,4]");
    assert!(
        !translate_page(&page(), &config, &options, &mut cache, &cancel)
            .unwrap()
            .from_cache
    );
    assert!(
        translate_page(&page(), &config, &options, &mut cache, &cancel)
            .unwrap()
            .from_cache
    );
    options.image_context = super_options().image_context;
    assert!(
        translate_page(&page(), &config, &options, &mut cache, &cancel)
            .unwrap()
            .from_cache
    );
    options.image_context = Some(Arc::new(
        ImageContext::new(jpeg(2), Some(png()), "block-1 [1,2,3,4]".into()).unwrap(),
    ));
    assert!(
        !translate_page(&page(), &config, &options, &mut cache, &cancel)
            .unwrap()
            .from_cache
    );
    options.image_context = Some(Arc::new(
        ImageContext::new(jpeg(2), Some(png()), "block-1 [2,2,3,4]".into()).unwrap(),
    ));
    assert!(
        !translate_page(&page(), &config, &options, &mut cache, &cancel)
            .unwrap()
            .from_cache
    );
    options.image_input_enabled = false;
    assert!(
        !translate_page(&page(), &config, &options, &mut cache, &cancel)
            .unwrap()
            .from_cache
    );
    let count = fixture.count();
    assert!(
        translate_page(&page(), &config, &options, &mut cache, &cancel)
            .unwrap()
            .from_cache
    );
    assert_eq!(fixture.count(), count);
    assert_eq!(cache.len(), 4);
}
#[test]
fn missing_vision_falls_back_to_exact_text_cache_and_failed_discovery_propagates() {
    for capabilities in [json!([]), json!(["completion"])] {
        let fixture = Fixture::new(capabilities, 200, 0, None);
        let config = fixture.ollama();
        let mut cache = cache();
        let cancel = AtomicBool::new(false);
        let mut options = options(1, "block-1 [1,2,3,4]");
        translate_page(&page(), &config, &options, &mut cache, &cancel).unwrap();
        let bodies = fixture.bodies.lock().unwrap();
        let body = &bodies.last().unwrap().1;
        assert!(body["messages"][1].get("images").is_none());
        assert!(!body.to_string().contains("block-1 [1,2,3,4]"));
        drop(bodies);
        options.image_input_enabled = false;
        let count = fixture.count();
        assert!(
            translate_page(&page(), &config, &options, &mut cache, &cancel)
                .unwrap()
                .from_cache
        );
        assert_eq!(fixture.count(), count);
    }
    for (caps, status, error) in [
        (json!([1]), 200, TranslationError::InvalidResponse),
        (json!(["vision"]), 500, TranslationError::Provider),
    ] {
        let fixture = Fixture::new(caps, status, 0, None);
        let mut cache = cache();
        assert_eq!(
            translate_page(
                &page(),
                &fixture.ollama(),
                &options(1, "block-1"),
                &mut cache,
                &AtomicBool::new(false)
            )
            .err(),
            Some(error)
        );
        assert!(cache.is_empty());
        assert_eq!(fixture.count(), 1);
    }
}
#[test]
fn visual_context_can_exceed_text_transport_bound_and_keeps_atomic_chunk_failure_and_cancel() {
    let fixture = Fixture::new(json!(["vision"]), 200, 0, None);
    let config = fixture.ollama();
    let mut jpeg = vec![7; 70000];
    jpeg[..3].copy_from_slice(&[0xff, 0xd8, 0xff]);
    let len = jpeg.len();
    jpeg[len - 2..].copy_from_slice(&[0xff, 0xd9]);
    let mut options = options(1, "block-1");
    options.image_context = Some(Arc::new(
        ImageContext::new(jpeg, None, "block-1".into()).unwrap(),
    ));
    translate_page(
        &page(),
        &config,
        &options,
        &mut cache(),
        &AtomicBool::new(false),
    )
    .unwrap();
    assert!(
        fixture
            .bodies
            .lock()
            .unwrap()
            .last()
            .unwrap()
            .1
            .to_string()
            .len()
            > 65536
    );
    for cancelling in [false, true] {
        let cancel = Arc::new(AtomicBool::new(false));
        let fixture = Fixture::new(
            json!(["vision"]),
            200,
            if cancelling { 0 } else { 2 },
            if cancelling {
                Some((2, cancel.clone()))
            } else {
                None
            },
        );
        let config = fixture.ollama();
        let mut request = page();
        request.blocks = (0..5)
            .map(|index| TextBlock {
                block_id: format!("block-{index}"),
                source: "dialogue ".repeat(200),
                translation: String::new(),
                story_generated_translation: None,
            })
            .collect();
        let mut options = super_options();
        options.max_request_bytes = 4096;
        assert!(
            prepare_translation(&request, &config, &options)
                .unwrap()
                .chunk_count()
                > 1
        );
        let mut cache = cache();
        assert_eq!(
            translate_page(&request, &config, &options, &mut cache, &cancel).err(),
            Some(if cancelling {
                TranslationError::Cancelled
            } else {
                TranslationError::Provider
            })
        );
        assert!(cache.is_empty());
    }
}
#[test]
fn factory_is_lazy_for_nonvision_and_precancellation_and_rechecks_cancel_after_preparation() {
    let runtime = tokio::runtime::Builder::new_current_thread()
        .enable_all()
        .build()
        .unwrap();
    runtime.block_on(async {
        for vision in [false, true] {
            let fixture = Fixture::new(
                if vision { json!(["vision"]) } else { json!([]) },
                200,
                0,
                None,
            );
            let config = fixture.ollama();
            let options = TranslationOptions {
                image_input_enabled: true,
                start_local_service: false,
                ..Default::default()
            };
            let transport = transport::TranslationTransport::new(1).unwrap();
            let called = AtomicBool::new(false);
            let mut cache = cache();
            let cancel = AtomicBool::new(false);
            let outcome = translate_page_async_with_image_factory(
                &page(),
                &config,
                &options,
                &mut cache,
                &transport,
                &cancel,
                || {
                    called.store(true, Ordering::Release);
                    ImageContext::new(jpeg(1), None, "block-1".into()).map(Arc::new)
                },
            )
            .await
            .unwrap();
            assert!(!outcome.from_cache);
            assert_eq!(called.load(Ordering::Acquire), vision);
        }
        let fixture = Fixture::new(json!(["vision"]), 200, 0, None);
        let config = fixture.ollama();
        let options = super_options();
        let transport = transport::TranslationTransport::new(1).unwrap();
        let mut cache = cache();
        let cancel = AtomicBool::new(true);
        let result = translate_page_async_with_image_factory(
            &page(),
            &config,
            &options,
            &mut cache,
            &transport,
            &cancel,
            || panic!("precancelled factory called"),
        )
        .await;
        assert_eq!(result.err(), Some(TranslationError::Cancelled));
        assert_eq!(fixture.count(), 0);
        cancel.store(false, Ordering::Release);
        let result = translate_page_async_with_image_factory(
            &page(),
            &config,
            &options,
            &mut cache,
            &transport,
            &cancel,
            || {
                cancel.store(true, Ordering::Release);
                ImageContext::new(jpeg(1), None, "block-1".into()).map(Arc::new)
            },
        )
        .await;
        assert_eq!(result.err(), Some(TranslationError::Cancelled));
        assert_eq!(fixture.count(), 1);
        assert!(cache.is_empty());
    });
}
