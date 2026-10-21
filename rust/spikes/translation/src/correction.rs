//! Text-only, human-reviewed correction guideline suggestions; never applies project edits.
use crate::{
    TranslationError, check_cancel, complete_json_content,
    context::{ContextInput, CorrectionSuggestion, accept_correction},
    providers::Provider,
    service::TranslationOptions,
    transport::TranslationTransport,
};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::sync::atomic::AtomicBool;

/// Immutable corrected dialogue and its scoped context; project/selection revisions stay in the UI.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct CorrectionRequest {
    /// Original source dialogue used to support the correction.
    pub source: String,
    /// Generated or captured translation before the owner's correction.
    pub before: String,
    /// Owner-corrected translation in the selected text object.
    pub after: String,
    /// Current source-backed and explicitly confirmed story context.
    pub context: String,
    /// Language in which the editable suggestion should be written.
    pub target_lang: String,
}

fn validate_request(request: &CorrectionRequest) -> Result<(), TranslationError> {
    let compact = |text: &str| {
        text.chars()
            .filter(|character| !character.is_whitespace())
            .collect::<String>()
    };
    if request.source.trim().is_empty()
        || request.before.trim().is_empty()
        || request.after.trim().is_empty()
        || request.target_lang.trim().is_empty()
        || compact(&request.before) == compact(&request.after)
    {
        return Err(TranslationError::InvalidRequest);
    }
    Ok(())
}

/// Build the retained source prompt without adding translations, images, or hidden state.
pub fn correction_prompt(request: &CorrectionRequest) -> Result<String, TranslationError> {
    validate_request(request)?;
    let evidence = json!({"source":request.source,"previous_translation":request.before,
        "corrected_translation":request.after,"context":request.context});
    Ok(format!(
        "Suggest ONE short guideline in {} based on this corrected comic translation. \
Return exactly {{\"kind\":\"note\" or \"glossary\",\"text\":\"editable suggestion\"}}. \
Use kind glossary only for a clear recurring name or term present in SOURCE, \
with exactly one line: source -> translation # optional note. Otherwise use kind note. \
For a note, state the speaker/listener, situation or story period ONLY when supported by the context. \
Do not invent names, gender, personality or relationships. Do not assign a pronoun to all of a character's speech. \
If the scope is unknown, save a conditional correction example with the source and corrected wording; \
say to apply it only in a matching situation, not as a universal replacement. \
Keep uncertainty explicit. A one-scene correction is not a permanent story fact. \
Use at most 1000 characters. The user will review and edit the suggestion before saving.\n{}",
        request.target_lang, evidence
    ))
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Suggestion {
    kind: String,
    text: String,
}

/// Decode one complete JSON object or complete plain/JSON fence, then validate its editable text.
/// The returned value is a proposal; only explicit UI acceptance may change saved project context.
pub fn decode_suggestion(response: &str) -> Result<CorrectionSuggestion, TranslationError> {
    let parsed: Suggestion = serde_json::from_str(complete_json_content(response))
        .map_err(|_| TranslationError::InvalidResponse)?;
    let suggestion = CorrectionSuggestion {
        kind: parsed.kind,
        text: parsed.text.trim().into(),
    };
    // Reuse the acceptance invariant on detached empty data; no live project is passed or mutated.
    accept_correction(&ContextInput::default(), &suggestion)
        .map_err(|_| TranslationError::InvalidResponse)?;
    Ok(suggestion)
}

fn request_body(
    request: &CorrectionRequest,
    provider: Provider<'_>,
    options: &TranslationOptions,
) -> Result<Value, TranslationError> {
    provider.endpoint()?;
    if !(2048..=65536).contains(&options.max_request_bytes)
        || !(512..=1_048_576).contains(&options.num_ctx)
        || !(1..=1_048_576).contains(&options.num_predict)
    {
        return Err(TranslationError::InvalidRequest);
    }
    let tokens = options.num_predict.min(700);
    let mut shared = json!({"messages":[
        {"role":"system","content":"Draft one conditional comic translation guideline for user review. Return JSON with kind and text."},
        {"role":"user","content":correction_prompt(request)?}],
        "format":{"type":"object","properties":{"kind":{"type":"string","enum":["note","glossary"]},
            "text":{"type":"string"}},"required":["kind","text"],"additionalProperties":false}});
    if let Provider::Ollama(config) = provider {
        shared["model"] = json!(config.model);
        shared["stream"] = json!(false);
        shared["think"] = json!(false);
        shared["keep_alive"] = json!("5m");
        shared["options"] =
            json!({"temperature":0.2,"num_ctx":options.num_ctx,"num_predict":tokens});
    }
    // Gemini and Custom retain their existing prompt-schema request policy.
    let body = provider.finish_body(shared, 0.2, tokens)?;
    let bytes = serde_json::to_vec(&body)
        .map_err(|_| TranslationError::InvalidRequest)?
        .len();
    if bytes > options.max_request_bytes.min(options.num_ctx as usize * 3) {
        return Err(TranslationError::InvalidRequest);
    }
    Ok(body)
}

/// Suggest one editable guideline on the caller's shared runtime and transport.
/// Images/cache are ignored; cancellation/deadline/response errors return no proposal.
/// The UI must check the captured selection/project revision before showing and accepting it.
pub async fn suggest_correction_async<'a>(
    request: &CorrectionRequest,
    config: impl Into<Provider<'a>>,
    options: &TranslationOptions,
    transport: &TranslationTransport,
    cancel: &AtomicBool,
) -> Result<CorrectionSuggestion, TranslationError> {
    check_cancel(cancel)?;
    let provider = config.into();
    let body = request_body(request, provider, options)?;
    let _permit = transport.admit()?;
    let deadline = tokio::time::Instant::now() + provider.timeout();
    if options.start_local_service
        && matches!(provider, Provider::Ollama(config) if matches!(config.mode, crate::HostMode::Local))
    {
        crate::transport::interruptible(
            crate::service::local::ensure_local_service(cancel),
            deadline,
            cancel,
        )
        .await?;
    }
    check_cancel(cancel)?;
    let (raw, _) = provider.send(&body, transport, deadline, cancel).await?;
    check_cancel(cancel)?;
    let suggestion = decode_suggestion(&provider.completed_text(&raw)?)?;
    check_cancel(cancel)?;
    Ok(suggestion)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{
        HostMode, OllamaConfig,
        providers::{CustomConfig, GeminiConfig},
    };
    use std::{
        io::{Read, Write},
        net::TcpListener,
        sync::{Arc, atomic::Ordering},
        thread,
        time::{Duration, Instant},
    };

    fn request() -> CorrectionRequest {
        CorrectionRequest {
            source: "Hello, B".into(),
            before: "คุณ".into(),
            after: "นาย".into(),
            context: "A speaks privately with B in this scene.".into(),
            target_lang: "Thai".into(),
        }
    }

    fn options() -> TranslationOptions {
        let mut options = TranslationOptions {
            start_local_service: false,
            image_input_enabled: true,
            selected_ids: Some(vec!["unrelated stale selection".into()]),
            ..TranslationOptions::default()
        };
        options.context.story_notes = "unrelated stale note from translation options".into();
        options
    }

    fn proposal() -> String {
        json!({"kind":"note","text":"Use ฉัน–นาย only when A speaks privately with B."}).to_string()
    }

    fn envelope(kind: usize, text: &str) -> String {
        match kind {
            0 => json!({"done":true,"done_reason":"stop","message":{"content":text}}),
            1 => json!({"choices":[{"finish_reason":"stop","message":{"content":text}}]}),
            _ => json!({"candidates":[{"finishReason":"STOP","content":{"parts":[{"thought":true,"text":"internal reasoning"},{"text":text}]}}]}),
        }.to_string()
    }

    type FixtureWorker = thread::JoinHandle<std::io::Result<Value>>;

    fn server(reply: Option<String>) -> std::io::Result<(String, Arc<AtomicBool>, FixtureWorker)> {
        let listener = TcpListener::bind("127.0.0.1:0")?;
        listener.set_nonblocking(true)?;
        let origin = format!("http://{}", listener.local_addr()?);
        let started = Arc::new(AtomicBool::new(false));
        let observed = Arc::clone(&started);
        let worker = thread::spawn(move || {
            let deadline = Instant::now() + Duration::from_secs(3);
            let (mut socket, _) = loop {
                match listener.accept() {
                    Ok(socket) => break socket,
                    Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                        if Instant::now() >= deadline {
                            return Err(std::io::Error::other("fixture accept deadline expired"));
                        }
                        thread::sleep(Duration::from_millis(2));
                    }
                    Err(error) => return Err(error),
                }
            };
            socket.set_nonblocking(false)?;
            socket.set_read_timeout(Some(Duration::from_secs(3)))?;
            let mut bytes = Vec::new();
            let mut buffer = [0; 4096];
            let body = loop {
                let count = socket.read(&mut buffer)?;
                if count == 0 {
                    return Err(std::io::Error::other("incomplete fixture request"));
                }
                bytes.extend_from_slice(&buffer[..count]);
                if let Some(end) = bytes.windows(4).position(|bytes| bytes == b"\r\n\r\n") {
                    let header = String::from_utf8_lossy(&bytes[..end]);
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
                        .ok_or_else(|| std::io::Error::other("missing request length"))?;
                    if bytes.len() >= end + 4 + length {
                        break serde_json::from_slice(&bytes[end + 4..end + 4 + length])?;
                    }
                }
            };
            observed.store(true, Ordering::Release);
            if let Some(reply) = reply {
                write!(
                    socket,
                    "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{reply}",
                    reply.len()
                )?;
            } else {
                match socket.read(&mut buffer) {
                    Ok(0) => (),
                    Err(error)
                        if matches!(
                            error.kind(),
                            std::io::ErrorKind::ConnectionReset
                                | std::io::ErrorKind::ConnectionAborted
                        ) => {}
                    other => {
                        return Err(std::io::Error::other(format!(
                            "fixture socket did not close: {other:?}"
                        )));
                    }
                }
            }
            Ok(body)
        });
        Ok((origin, started, worker))
    }

    async fn finish(worker: FixtureWorker) -> Result<Value, Box<dyn std::error::Error>> {
        Ok(tokio::task::spawn_blocking(move || {
            worker
                .join()
                .map_err(|_| std::io::Error::other("fixture worker panicked"))?
        })
        .await??)
    }

    fn ollama(origin: &str) -> OllamaConfig {
        OllamaConfig {
            mode: HostMode::Remote,
            host: origin.into(),
            model: "fixture".into(),
            api_key: None,
            timeout_seconds: 1,
        }
    }

    #[test]
    fn prompt_matches_source_scope_and_rejects_nonmeaningful_corrections()
    -> Result<(), TranslationError> {
        let input = request();
        let prompt = correction_prompt(&input)?;
        let evidence: Value = serde_json::from_str(
            prompt
                .rsplit_once('\n')
                .ok_or(TranslationError::InvalidRequest)?
                .1,
        )
        .map_err(|_| TranslationError::InvalidRequest)?;
        assert_eq!(
            evidence,
            json!({"source":input.source,"previous_translation":input.before,"corrected_translation":input.after,"context":input.context})
        );
        assert!(prompt.contains("A one-scene correction is not a permanent story fact"));
        for field in ["source", "before", "after", "target_lang"] {
            let mut empty = input.clone();
            match field {
                "source" => empty.source.clear(),
                "before" => empty.before.clear(),
                "after" => empty.after.clear(),
                _ => empty.target_lang.clear(),
            }
            assert!(correction_prompt(&empty).is_err());
        }
        let mut unchanged = input;
        unchanged.after = format!(" {} \n", unchanged.before);
        assert!(correction_prompt(&unchanged).is_err());
        Ok(())
    }

    #[test]
    fn strict_decoder_validates_scoped_note_or_single_glossary_without_persisting()
    -> Result<(), TranslationError> {
        let note = decode_suggestion(&format!("```json\n{}\n```", proposal()))?;
        assert_eq!(note.kind, "note");
        assert!(
            decode_suggestion(&json!({"kind":"note","text":"ก".repeat(1000)}).to_string()).is_ok()
        );
        assert_eq!(
            decode_suggestion("{\"kind\":\"glossary\",\"text\":\" Sakura -> ซากุระ \"}")?.text,
            "Sakura -> ซากุระ"
        );
        for invalid in [
            "{}".into(),
            "{\"kind\":\"note\",\"text\":null}".into(),
            "{\"kind\":\"note\",\"kind\":\"glossary\",\"text\":\"term -> value\"}".into(),
            json!({"kind":"note","text":"x","extra":true}).to_string(),
            json!({"kind":"other","text":"x"}).to_string(),
            json!({"kind":"note","text":"   "}).to_string(),
            json!({"kind":"note","text":"ก".repeat(1001)}).to_string(),
            json!({"kind":"glossary","text":"A -> เอ\nB -> บี"}).to_string(),
            format!("preamble {}", proposal()),
            format!("{} trailing", proposal()),
            format!("{}{}", proposal(), proposal()),
        ] {
            assert!(
                decode_suggestion(&invalid).is_err(),
                "invalid response was accepted"
            );
        }
        let original = ContextInput::default();
        let accepted = accept_correction(&original, &note)?;
        assert!(original.story_notes.is_empty());
        assert_eq!(accepted.story_notes, note.text);
        Ok(())
    }

    #[tokio::test(flavor = "current_thread")]
    async fn loopback_selected_provider_proposals_are_text_only_and_ignore_unrelated_options()
    -> Result<(), Box<dyn std::error::Error>> {
        for kind in 0..3 {
            let (origin, _, worker) = server(Some(envelope(kind, &proposal())))?;
            let ollama = ollama(&origin);
            let custom = CustomConfig {
                api_url: format!("{origin}/v1"),
                model: "fixture".into(),
                api_key: String::new(),
                timeout_seconds: 1,
            };
            let gemini = GeminiConfig {
                model: "gemini-2.5-flash-lite".into(),
                api_key: "synthetic-fixture-only".into(),
                timeout_seconds: 1,
                loopback_origin: Some(origin),
            };
            let provider = match kind {
                0 => Provider::Ollama(&ollama),
                1 => Provider::Custom(&custom),
                _ => Provider::Gemini(&gemini),
            };
            let suggestion = suggest_correction_async(
                &request(),
                provider,
                &options(),
                &TranslationTransport::new(1)?,
                &AtomicBool::new(false),
            )
            .await?;
            assert_eq!(suggestion.kind, "note");
            let body = finish(worker).await?;
            let serialized = body.to_string();
            assert!(!serialized.contains("images") && !serialized.contains("inlineData"));
            assert!(!serialized.contains("unrelated stale"));
            let prompt = match kind {
                0 => body["messages"][1]["content"].as_str(),
                1 => body["messages"][1]["content"][0]["text"].as_str(),
                _ => body["contents"][0]["parts"][0]["text"].as_str(),
            }
            .ok_or_else(|| std::io::Error::other("missing correction prompt"))?;
            assert_eq!(prompt, correction_prompt(&request())?);
            match kind {
                0 => {
                    assert_eq!(body["format"]["required"], json!(["kind", "text"]));
                    assert_eq!(body["options"]["num_predict"], 700);
                    assert_eq!(body["think"], false);
                }
                1 => assert_eq!(body["max_completion_tokens"], 700),
                _ => assert_eq!(body["generationConfig"]["maxOutputTokens"], 700),
            }
        }
        Ok(())
    }

    #[tokio::test(flavor = "current_thread")]
    async fn loopback_blocked_or_invalid_responses_return_no_proposal()
    -> Result<(), Box<dyn std::error::Error>> {
        for (raw, expected) in [(json!({"choices":[{"finish_reason":"content_filter","message":{"content":proposal()}}]}).to_string(), TranslationError::Blocked),
            (envelope(1, &json!({"kind":"glossary","text":"invalid"}).to_string()), TranslationError::InvalidResponse)] {
            let (origin, _, worker) = server(Some(raw))?;
            let config = CustomConfig { api_url: format!("{origin}/v1"), model: "fixture".into(), api_key: String::new(), timeout_seconds: 1 };
            let result = suggest_correction_async(&request(), &config, &options(), &TranslationTransport::new(1)?, &AtomicBool::new(false)).await;
            assert_eq!(result.as_ref().err(), Some(&expected));
            finish(worker).await?;
        }
        Ok(())
    }

    #[tokio::test(flavor = "current_thread")]
    async fn pre_cancelled_or_oversized_correction_is_rejected_before_provider_io()
    -> Result<(), TranslationError> {
        let config = ollama("http://127.0.0.1:1");
        let result = suggest_correction_async(
            &request(),
            &config,
            &options(),
            &TranslationTransport::new(1)?,
            &AtomicBool::new(true),
        )
        .await;
        assert_eq!(result.as_ref().err(), Some(&TranslationError::Cancelled));
        let mut oversized = request();
        oversized.context = "x".repeat(65536);
        assert_eq!(
            request_body(&oversized, Provider::Ollama(&config), &options()).err(),
            Some(TranslationError::InvalidRequest)
        );
        Ok(())
    }

    #[tokio::test(flavor = "current_thread")]
    async fn loopback_timeout_and_cancel_close_request_and_return_no_proposal()
    -> Result<(), Box<dyn std::error::Error>> {
        for should_cancel in [false, true] {
            let (origin, started, worker) = server(None)?;
            let config = ollama(&origin);
            let cancelled = AtomicBool::new(false);
            let transport = TranslationTransport::new(1)?;
            let input = request();
            let options = options();
            let (result, ready) = tokio::join!(
                suggest_correction_async(&input, &config, &options, &transport, &cancelled),
                async {
                    if !should_cancel {
                        return true;
                    }
                    let deadline = tokio::time::Instant::now() + Duration::from_secs(2);
                    while !started.load(Ordering::Acquire) && tokio::time::Instant::now() < deadline
                    {
                        tokio::time::sleep(Duration::from_millis(2)).await;
                    }
                    cancelled.store(true, Ordering::Release);
                    started.load(Ordering::Acquire)
                }
            );
            finish(worker).await?;
            assert!(
                ready,
                "correction fixture request did not start before readiness deadline"
            );
            assert!(matches!(
                (should_cancel, result),
                (true, Err(TranslationError::Cancelled)) | (false, Err(TranslationError::Timeout))
            ));
        }
        Ok(())
    }
}
