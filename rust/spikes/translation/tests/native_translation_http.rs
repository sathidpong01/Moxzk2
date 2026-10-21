#![expect(
    clippy::unwrap_used,
    reason = "Loopback test fixture setup and assertions fail loudly"
)]
use moxzk_translation_spike::*;
use serde_json::{Value, json};
use std::{
    io::{Read, Write},
    net::TcpListener,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread,
    time::Duration,
};

fn request() -> TranslationRequest {
    TranslationRequest {
        page_id: "stable-page".into(),
        revision: 4,
        source_lang: "English".into(),
        target_lang: "Thai".into(),
        blocks: vec![TextBlock {
            block_id: "stable-block".into(),
            source: "Hello!".into(),
            translation: String::new(),
            story_generated_translation: None,
        }],
    }
}
fn config(host: String) -> OllamaConfig {
    OllamaConfig {
        mode: HostMode::Remote,
        host,
        model: "gemma4:31b-cloud".into(),
        api_key: Some("offline-secret".into()),
        timeout_seconds: 1,
    }
}
fn server(
    status: u16,
    body: String,
    delay: Duration,
    cancel: Option<Arc<AtomicBool>>,
) -> (String, thread::JoinHandle<String>) {
    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let address = listener.local_addr().unwrap();
    let task = thread::spawn(move || {
        let (mut stream, _) = listener.accept().unwrap();
        stream
            .set_read_timeout(Some(Duration::from_secs(3)))
            .unwrap();
        let mut data = Vec::new();
        let mut buffer = [0u8; 4096];
        loop {
            let n = stream.read(&mut buffer).unwrap();
            if n == 0 {
                break;
            }
            data.extend_from_slice(&buffer[..n]);
            if let Some(end) = data.windows(4).position(|w| w == b"\r\n\r\n") {
                let headers = String::from_utf8_lossy(&data[..end]);
                let length = headers
                    .lines()
                    .find_map(|line| {
                        line.to_lowercase()
                            .strip_prefix("content-length: ")
                            .and_then(|s| s.parse::<usize>().ok())
                    })
                    .unwrap_or(0);
                if data.len() >= end + 4 + length {
                    break;
                }
            }
        }
        if let Some(cancel) = cancel {
            cancel.store(true, Ordering::Release);
        }
        thread::sleep(delay);
        let response = format!(
            "HTTP/1.1 {status} Test\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{body}",
            body.len()
        );
        let _ = stream.write_all(response.as_bytes());
        String::from_utf8(data).unwrap()
    });
    (format!("http://{address}"), task)
}
fn valid() -> String {
    json!({"done":true,"done_reason":"stop","message":{"content":json!({"translations":[{"block_id":"stable-block","text":"สวัสดี"}]}).to_string()}}).to_string()
}

#[test]
fn native_http_posts_schema_text_only_and_applies_same_stable_ids() {
    let (host, task) = server(200, valid(), Duration::ZERO, None);
    let r = request();
    let result = translate(&r, &config(host), &AtomicBool::new(false)).unwrap();
    let posted = task.join().unwrap();
    assert!(posted.starts_with("POST /api/chat HTTP/1.1"));
    assert!(
        posted
            .to_lowercase()
            .contains("authorization: bearer offline-secret")
    );
    let body: Value = serde_json::from_str(posted.split_once("\r\n\r\n").unwrap().1).unwrap();
    assert_eq!(body["stream"], false);
    assert_eq!(body["think"], false);
    assert!(body["messages"][1].get("images").is_none());
    let mut page = PageState {
        page_id: r.page_id,
        revision: r.revision,
        blocks: r.blocks,
    };
    apply_result(&mut page, &result, &AtomicBool::new(false)).unwrap();
    assert_eq!(page.blocks[0].block_id, "stable-block");
    assert_eq!(page.blocks[0].translation, "สวัสดี");
}
#[test]
fn provider_http_errors_are_sanitized_and_never_retried() {
    for (status, error) in [
        (401, TranslationError::Authentication),
        (403, TranslationError::Authentication),
        (404, TranslationError::ModelMissing),
        (500, TranslationError::Provider),
        (302, TranslationError::Provider),
    ] {
        let (host, task) = server(
            status,
            "secret-owner-source api-key".into(),
            Duration::ZERO,
            None,
        );
        let actual = translate(&request(), &config(host), &AtomicBool::new(false)).unwrap_err();
        assert_eq!(actual, error);
        assert!(!actual.to_string().contains("secret"));
        task.join().unwrap();
    }
}
#[test]
fn timeout_and_inflight_cancellation_discard_late_results() {
    let (host, task) = server(200, valid(), Duration::from_millis(1200), None);
    assert_eq!(
        translate(&request(), &config(host), &AtomicBool::new(false)).unwrap_err(),
        TranslationError::Timeout
    );
    task.join().unwrap();
    let cancel = Arc::new(AtomicBool::new(false));
    let (host, task) = server(
        200,
        valid(),
        Duration::from_millis(40),
        Some(cancel.clone()),
    );
    assert_eq!(
        translate(&request(), &config(host), &cancel).unwrap_err(),
        TranslationError::Cancelled
    );
    task.join().unwrap();
}
