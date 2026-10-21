#![expect(
    clippy::unwrap_used,
    reason = "Test fixture construction and assertions fail loudly"
)]
use moxzk_translation_spike::*;
use serde_json::json;
use std::sync::atomic::AtomicBool;

fn request() -> TranslationRequest {
    TranslationRequest {
        page_id: "page-stable".into(),
        revision: 7,
        source_lang: "English".into(),
        target_lang: "Thai".into(),
        blocks: vec![
            TextBlock {
                block_id: "a".into(),
                source: "Hello!".into(),
                translation: String::new(),
                story_generated_translation: None,
            },
            TextBlock {
                block_id: "b".into(),
                source: "Wait here.".into(),
                translation: "old draft".into(),
                story_generated_translation: Some("old draft".into()),
            },
            TextBlock {
                block_id: "empty".into(),
                source: "  ".into(),
                translation: String::new(),
                story_generated_translation: None,
            },
            TextBlock {
                block_id: "manual".into(),
                source: "Goodbye.".into(),
                translation: "owner correction".into(),
                story_generated_translation: Some("AI draft".into()),
            },
        ],
    }
}
fn response(values: serde_json::Value) -> String {
    json!({"done":true,"done_reason":"stop","message":{"content":values.to_string()}}).to_string()
}
fn valid() -> String {
    response(
        json!({"translations":[{"block_id":"a","text":"สวัสดี"},{"block_id":"b","text":"รอตรงนี้"}]}),
    )
}
fn page(r: &TranslationRequest) -> PageState {
    PageState {
        page_id: r.page_id.clone(),
        revision: r.revision,
        blocks: r.blocks.clone(),
    }
}
fn config(mode: HostMode, host: &str) -> OllamaConfig {
    OllamaConfig {
        mode,
        host: host.into(),
        model: "gemma4:31b-cloud".into(),
        api_key: None,
        timeout_seconds: 3,
    }
}

#[test]
fn applies_by_stable_identity_and_preserves_source_empty_manual() {
    let r = request();
    let result = decode_response(&r, &valid()).unwrap();
    let mut p = page(&r);
    assert_eq!(
        apply_result(&mut p, &result, &AtomicBool::new(false)),
        Ok(3)
    );
    assert_eq!(p.revision, 8);
    assert_eq!(p.blocks[0].source, "Hello!");
    assert_eq!(p.blocks[2].translation, "");
    assert_eq!(p.blocks[3], r.blocks[3]);
    assert_eq!(
        p.blocks[0].story_generated_translation.as_deref(),
        Some("สวัสดี")
    );
}
#[test]
fn rejects_reordered_duplicate_unknown_missing_blank_and_wrong_type_results() {
    for entries in [
        json!([{"block_id":"b","text":"B"},{"block_id":"a","text":"A"}]),
        json!([{"block_id":"a","text":"A"},{"block_id":"a","text":"A"}]),
        json!([{"block_id":"a","text":"A"},{"block_id":"other","text":"B"}]),
        json!([{"block_id":"a","text":"A"}]),
        json!([{"block_id":"a","text":""},{"block_id":"b","text":"B"}]),
        json!([{"block_id":"a","text":12},{"block_id":"b","text":"B"}]),
    ] {
        assert_eq!(
            decode_response(&request(), &response(json!({"translations":entries}))).unwrap_err(),
            TranslationError::InvalidResponse
        );
    }
}
#[test]
fn rejects_truncated_malformed_markdown_and_duplicate_fields() {
    let r = request();
    for raw in [
        "{}".into(),
        "not JSON".into(),
        json!({"done":false,"message":{"content":"{}"}}).to_string(),
        json!({"done":true,"done_reason":"length","message":{"content":"{}"}}).to_string(),
        json!({"done":true,"message":{"content":"{\"translations\":[],\"translations\":[]}"}})
            .to_string(),
    ] {
        assert_eq!(
            decode_response(&r, &raw).unwrap_err(),
            TranslationError::InvalidResponse
        );
    }
}
#[test]
fn stale_page_revision_source_manual_edit_or_reordering_never_partially_applies() {
    let r = request();
    let result = decode_response(&r, &valid()).unwrap();
    for variant in 0..5 {
        let mut p = page(&r);
        match variant {
            0 => p.page_id = "other".into(),
            1 => p.revision += 1,
            2 => p.blocks[1].source = "changed".into(),
            3 => p.blocks[1].translation = "new manual".into(),
            _ => p.blocks.swap(0, 1),
        };
        let before = p.clone();
        assert_eq!(
            apply_result(&mut p, &result, &AtomicBool::new(false)),
            Err(TranslationError::Stale)
        );
        assert_eq!(p, before);
    }
}
#[test]
fn cancelled_result_and_repeated_application_keep_page_unchanged() {
    let r = request();
    let result = decode_response(&r, &valid()).unwrap();
    let mut p = page(&r);
    let before = p.clone();
    assert_eq!(
        apply_result(&mut p, &result, &AtomicBool::new(true)),
        Err(TranslationError::Cancelled)
    );
    assert_eq!(p, before);
    apply_result(&mut p, &result, &AtomicBool::new(false)).unwrap();
    let applied = p.clone();
    assert_eq!(
        apply_result(&mut p, &result, &AtomicBool::new(false)),
        Err(TranslationError::Stale)
    );
    assert_eq!(p, applied);
}
#[test]
fn empty_and_legacy_manual_only_jobs_do_not_connect() {
    let mut r = request();
    r.blocks
        .retain(|b| b.block_id == "empty" || b.block_id == "manual");
    r.blocks[1].story_generated_translation = None;
    assert!(
        translate(
            &r,
            &config(HostMode::Remote, "http://127.0.0.1:1"),
            &AtomicBool::new(false)
        )
        .is_ok()
    );
}
#[test]
fn host_modes_and_credentials_resolve_without_leaking() {
    assert_eq!(
        config(HostMode::Local, "https://ignored")
            .endpoint()
            .unwrap(),
        "http://localhost:11434/api/chat"
    );
    assert_eq!(
        config(HostMode::Remote, "https://example.org/api/")
            .endpoint()
            .unwrap(),
        "https://example.org/api/chat"
    );
    let mut c = config(HostMode::Cloud, "");
    assert_eq!(c.endpoint(), Err(TranslationError::Authentication));
    c.api_key = Some("secret".into());
    assert_eq!(c.endpoint().unwrap(), "https://ollama.com/api/chat");
    for host in [
        "ftp://example.org",
        "https://secret@example.org",
        "https://example.org/?secret=token",
        "http://example.org/path",
    ] {
        assert_eq!(
            config(HostMode::Remote, host).endpoint(),
            Err(TranslationError::InvalidRequest)
        );
    }
}
#[test]
fn snapshot_rejects_duplicate_ids_and_prompt_excludes_manual_and_empty() {
    let mut r = request();
    let body = chat_body(&r, &config(HostMode::Local, "")).unwrap();
    assert!(
        body["messages"][0]["content"]
            .as_str()
            .unwrap()
            .contains("{\"translations\":[{\"block_id\":")
    );
    let text = body["messages"][1]["content"].as_str().unwrap();
    assert!(!text.contains("Goodbye"));
    assert!(!text.contains("empty"));
    r.blocks[1].block_id = "a".into();
    assert_eq!(
        chat_body(&r, &config(HostMode::Local, "")).unwrap_err(),
        TranslationError::InvalidRequest
    );
}

#[test]
fn manually_cleared_ai_draft_is_kept_and_thai_source_fragments_rejected() {
    let mut r = request();
    r.blocks[1].translation.clear();
    let result = decode_response(
        &r,
        &response(json!({"translations":[{"block_id":"a","text":"สวัสดี"}]})),
    )
    .unwrap();
    let mut p = page(&r);
    apply_result(&mut p, &result, &AtomicBool::new(false)).unwrap();
    assert_eq!(p.blocks[1], r.blocks[1]);
    assert_eq!(
        decode_response(
            &r,
            &response(json!({"translations":[{"block_id":"a","text":"你好"}]}))
        )
        .unwrap_err(),
        TranslationError::InvalidResponse
    );
}

#[test]
fn rejects_observed_cloud_response_that_copies_source_shape() {
    let raw = json!({"done":true,"done_reason":"stop","message":{"content":"```json\n[{\"block_id\":\"a\",\"source\":\"Hello!\",\"translation\":\"สวัสดี\"},{\"block_id\":\"b\",\"source\":\"Wait here.\",\"translation\":\"รอตรงนี้\"}]\n```"}}).to_string();
    assert_eq!(
        decode_response(&request(), &raw).unwrap_err(),
        TranslationError::InvalidResponse
    );
}

#[test]
fn completed_draft_accepts_bare_json_or_one_whole_plain_or_json_markdown_fence() {
    let draft =
        json!({"translations":[{"block_id":"a","text":"สวัสดี"},{"block_id":"b","text":"รอตรงนี้"}]})
            .to_string();
    let expected = decode_response(&request(), &valid()).unwrap();
    for content in [
        draft.clone(),
        format!("```\n{draft}\n```"),
        format!("```json\n{draft}\n```"),
        format!(" \t\r\n```\r\n{draft}\r\n```\r\n \t"),
        format!(" \t\r\n```json\r\n{draft}\r\n```\r\n \t"),
    ] {
        let envelope =
            json!({"done":true,"done_reason":"stop","message":{"content":content}}).to_string();
        assert_eq!(
            serde_json::to_value(decode_response(&request(), &envelope).unwrap()).unwrap(),
            serde_json::to_value(&expected).unwrap()
        );
    }
}

#[test]
fn completed_draft_rejects_prose_unsupported_nested_and_truncated_markdown_fences() {
    let draft =
        json!({"translations":[{"block_id":"a","text":"สวัสดี"},{"block_id":"b","text":"รอตรงนี้"}]})
            .to_string();
    for content in [
        format!("Here is the translation:\n```json\n{draft}\n```"),
        format!("```json\n{draft}\n```\nTranslation complete."),
        format!("```javascript\n{draft}\n```"),
        format!("```json\n```json\n{draft}\n```\n```"),
        format!("```json\n{draft}"),
        format!("```json\n{draft}\n``"),
        format!("```json\n{draft}\n```\n```json\n{draft}\n```"),
    ] {
        let envelope =
            json!({"done":true,"done_reason":"stop","message":{"content":content}}).to_string();
        assert_eq!(
            decode_response(&request(), &envelope).unwrap_err(),
            TranslationError::InvalidResponse
        );
    }
}

#[test]
fn stripping_one_whole_markdown_fence_preserves_strict_draft_validation() {
    for draft in [
        json!({"translations":[{"block_id":"b","text":"รอตรงนี้"},{"block_id":"a","text":"สวัสดี"}]}).to_string(),
        json!({"translations":[{"block_id":"a","text":"สวัสดี"},{"block_id":"other","text":"รอตรงนี้"}]}).to_string(),
        json!({"translations":[{"block_id":"a","text":"สวัสดี"}]}).to_string(),
        json!({"translations":[{"block_id":"a","text":"สวัสดี"},{"block_id":"a","text":"รอตรงนี้"}]}).to_string(),
        json!({"translations":[{"block_id":"a","text":""},{"block_id":"b","text":"รอตรงนี้"}]}).to_string(),
        json!({"translations":[{"block_id":"a","text":42},{"block_id":"b","text":"รอตรงนี้"}]}).to_string(),
        json!({"translations":[{"block_id":"a","text":"สวัสดี","source":"extra"},{"block_id":"b","text":"รอตรงนี้"}]}).to_string(),
        r#"{"translations":[{"block_id":"a","block_id":"a","text":"hello"},{"block_id":"b","text":"wait"}]}"#.into(),
        r#"{"translations":[],"translations":[]}"#.into(),
    ] {
        let content = format!("```json\n{draft}\n```");
        let envelope = json!({"done":true,"done_reason":"stop","message":{"content":content}}).to_string();
        assert_eq!(decode_response(&request(), &envelope).unwrap_err(), TranslationError::InvalidResponse);
    }
}

#[test]
fn whole_json_fence_does_not_make_an_incomplete_provider_response_complete() {
    let content = format!(
        "```json\n{}\n```",
        json!({"translations":[{"block_id":"a","text":"สวัสดี"},{"block_id":"b","text":"รอตรงนี้"}]})
    );
    for (done, reason) in [(false, "stop"), (true, "length")] {
        let envelope =
            json!({"done":done,"done_reason":reason,"message":{"content":content}}).to_string();
        assert_eq!(
            decode_response(&request(), &envelope).unwrap_err(),
            TranslationError::InvalidResponse
        );
    }
}
