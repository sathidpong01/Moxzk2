//! Native text-only Ollama translation proof. The editor owns application and revisions.
#![deny(missing_docs)]
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    collections::HashSet,
    sync::atomic::{AtomicBool, Ordering},
};

/// Shared glossary, notes and source-backed nearby-page context.
pub mod context;
/// Text-only correction guidelines that require explicit human review before saving.
pub mod correction;
/// Ephemeral, bounded caller-encoded visual context.
pub mod image_context;
/// Ollama model discovery and cancelable streaming pulls.
pub mod models;
/// Retained Gemini and Custom text-only transports sharing the strict draft contract.
pub mod providers;
/// Retrospective translation review and missing OCR detection proposals.
pub mod review;
/// Bounded page translation, selection and content cache.
pub mod service;
/// Source-backed story checkpoint extraction and atomic rebuilds.
pub mod story;
/// Cancelable shared asynchronous HTTP client.
pub mod transport;

/// Sanitized errors never include provider bodies, source text, hosts, or credentials.
#[derive(Debug, thiserror::Error, PartialEq, Eq)]
pub enum TranslationError {
    /// Caller must schedule within the configured job admission bound.
    #[error("Translation service is busy; retry when an active job finishes.")]
    Busy,
    /// Sanitized failure category.
    #[error("Invalid translation request or provider configuration.")]
    InvalidRequest,
    /// Sanitized failure category.
    #[error("Ollama authentication failed. Check local sign-in or API key.")]
    Authentication,
    /// Sanitized failure category.
    #[error("The selected Ollama model was not found.")]
    ModelMissing,
    /// Sanitized failure category.
    #[error("Translation provider took too long to respond.")]
    Timeout,
    /// Sanitized failure category.
    #[error("Cannot connect to the translation provider. Check the service and host.")]
    Connection,
    /// Sanitized failure category.
    #[error("Translation provider request failed.")]
    Provider,
    /// Sanitized failure category.
    #[error("Provider returned an invalid or incomplete translation; existing text was kept.")]
    InvalidResponse,
    /// Online HTTP failure; only the numeric code is retained.
    #[error("Online translation API HTTP {0}. Check credentials/model/settings or retry later.")]
    OnlineHttp(u16),
    /// Explicit provider block signal; free-form reason and response content are discarded.
    #[error("Translation provider blocked the request or response; no text was applied.")]
    Blocked,
    /// An absent candidate without an explicit block does not imply a safety block.
    #[error("Provider returned no translation candidates; no block was confirmed.")]
    NoCandidates,
    /// Provider explicitly reports an output limit.
    #[error("Provider reached the output token limit; translate fewer blocks and retry.")]
    OutputLimit,
    /// Sanitized failure category.
    #[error("Translation cancelled; existing text was kept.")]
    Cancelled,
    /// Sanitized failure category.
    #[error("Translation result is stale; existing text was kept.")]
    Stale,
    /// Local service executable could not be found or started.
    #[error("Ollama is not installed or could not be started. Check the local installation.")]
    LocalUnavailable,
    /// A newly started local service did not become available within the bounded startup deadline.
    #[error("Ollama was started but is not responding. Check the local installation.")]
    StartupTimeout,
}

/// Existing persistent TextBlock identity and translation provenance.
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
pub struct TextBlock {
    /// Existing stable block identity, preserved across edits and saves.
    pub block_id: String,
    /// Current OCR/source text; translation never mutates it.
    pub source: String,
    /// Current editable translated text.
    pub translation: String,
    /// Last AI draft; absent for legacy or manual-only text.
    pub story_generated_translation: Option<String>,
}

impl TextBlock {
    fn manual(&self) -> bool {
        match self.story_generated_translation.as_deref() {
            Some(draft) => draft != self.translation,
            None => !self.translation.is_empty(),
        }
    }
}

/// Immutable request snapshot. Revision covers source, selection, translation and configuration changes.
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
pub struct TranslationRequest {
    /// Persistent page identity independent of order or file path.
    pub page_id: String,
    /// Revision at job submission; superseding/editing invalidates this draft.
    pub revision: u64,
    /// Human-readable source language used in the translation prompt.
    pub source_lang: String,
    /// Human-readable target language; Thai also enables CJK-fragment checks.
    pub target_lang: String,
    /// Ordered block snapshot including AI ownership.
    pub blocks: Vec<TextBlock>,
}

/// Editor page view used only for guarded application; no file I/O occurs here.
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
pub struct PageState {
    /// Current persistent page identity.
    pub page_id: String,
    /// Current editor revision.
    pub revision: u64,
    /// Current ordered blocks against which the snapshot is checked.
    pub blocks: Vec<TextBlock>,
}

/// A validated immutable draft; only this module constructs provider results.
#[derive(Clone, Debug, Serialize)]
pub struct TranslationResult {
    request: TranslationRequest,
    translations: Vec<String>,
    apply: Vec<bool>,
}

/// Local sign-in/cloud tags use the localhost service; direct cloud uses a bearer key.
#[derive(Clone, Copy, Debug, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum HostMode {
    /// Installed localhost service, including signed-in cloud model tags.
    Local,
    /// Direct ollama.com HTTPS API with an explicit bearer key.
    Cloud,
    /// User-configured HTTP/HTTPS Ollama origin.
    Remote,
}

/// Credentials are deliberately excluded from Debug and serialization.
#[derive(Clone, Deserialize)]
pub struct OllamaConfig {
    /// Determines endpoint and authentication routing.
    pub mode: HostMode,
    /// Remote origin; ignored in local and cloud modes.
    pub host: String,
    /// Exact installed/hosted model tag.
    pub model: String,
    /// Optional remote key, required for direct cloud and ignored locally.
    pub api_key: Option<String>,
    /// Whole HTTP request deadline, between 1 and 3600 seconds.
    pub timeout_seconds: u64,
}

impl OllamaConfig {
    /// Resolve fixed local/cloud endpoints and normalized remote /api or /v1 hosts.
    pub fn endpoint(&self) -> Result<String, TranslationError> {
        if self.model.trim().is_empty() {
            return Err(TranslationError::InvalidRequest);
        }
        Ok(format!("{}/api/chat", self.origin()?))
    }

    pub(crate) fn origin(&self) -> Result<String, TranslationError> {
        if !(1..=3600).contains(&self.timeout_seconds) {
            return Err(TranslationError::InvalidRequest);
        }
        let host = match self.mode {
            HostMode::Local => "http://localhost:11434",
            HostMode::Cloud => "https://ollama.com",
            HostMode::Remote => self.host.trim().trim_end_matches('/'),
        };
        let host = host
            .strip_suffix("/api")
            .or_else(|| host.strip_suffix("/v1"))
            .unwrap_or(host);
        let url = url::Url::parse(host).map_err(|_| TranslationError::InvalidRequest)?;
        if !matches!(url.scheme(), "http" | "https")
            || url.host_str().is_none()
            || !url.username().is_empty()
            || url.password().is_some()
            || url.query().is_some()
            || url.fragment().is_some()
            || url.path() != "/"
        {
            return Err(TranslationError::InvalidRequest);
        }
        if matches!(self.mode, HostMode::Cloud)
            && self.api_key.as_deref().is_none_or(|s| s.trim().is_empty())
        {
            return Err(TranslationError::Authentication);
        }
        if self
            .api_key
            .as_deref()
            .is_some_and(|s| s.contains(['\r', '\n']))
        {
            return Err(TranslationError::InvalidRequest);
        }
        Ok(host.to_owned())
    }
}

fn check_cancel(cancel: &AtomicBool) -> Result<(), TranslationError> {
    if cancel.load(Ordering::Acquire) {
        Err(TranslationError::Cancelled)
    } else {
        Ok(())
    }
}

fn validate_request(request: &TranslationRequest) -> Result<(), TranslationError> {
    let mut ids = HashSet::new();
    if request.page_id.trim().is_empty()
        || request.source_lang.trim().is_empty()
        || request.target_lang.trim().is_empty()
        || request.blocks.len() > 256
        || request
            .blocks
            .iter()
            .any(|b| b.block_id.trim().is_empty() || !ids.insert(&b.block_id))
    {
        return Err(TranslationError::InvalidRequest);
    }
    Ok(())
}

fn eligible(request: &TranslationRequest) -> impl Iterator<Item = &TextBlock> {
    request
        .blocks
        .iter()
        .filter(|b| !b.manual() && !b.source.trim().is_empty())
}

/// Build the exact native chat/schema contract without making a network request.
pub fn chat_body(
    request: &TranslationRequest,
    config: &OllamaConfig,
) -> Result<Value, TranslationError> {
    let body = chat_body_unbounded(request, config)?;
    if body.to_string().len() > 16000 {
        return Err(TranslationError::InvalidRequest);
    }
    Ok(body)
}

fn chat_body_unbounded(
    request: &TranslationRequest,
    config: &OllamaConfig,
) -> Result<Value, TranslationError> {
    validate_request(request)?;
    config.endpoint()?;
    let mut body = draft_body(request)?;
    body["model"] = json!(config.model);
    body["stream"] = json!(false);
    body["think"] = json!(false);
    body["keep_alive"] = json!("5m");
    body["options"] = json!({"temperature":0.2,"num_ctx":8192,"num_predict":5000});
    Ok(body)
}

fn draft_body(request: &TranslationRequest) -> Result<Value, TranslationError> {
    validate_request(request)?;
    let blocks: Vec<Value> = eligible(request)
        .map(|b| json!({"block_id":b.block_id,"source":b.source}))
        .collect();
    let body = json!({
        "messages":[{"role":"system","content":format!("Translate comic dialogue naturally from {} to {}. Preserve block_id and supplied order exactly. Translate only source values, without inventing text. Return exactly one JSON object with this shape: {{\"translations\":[{{\"block_id\":\"exact input block_id\",\"text\":\"translated dialogue\"}}]}}. Include one entry for every input block. Use only block_id and text fields in each entry; do not return source fields, markdown or commentary.", request.source_lang,request.target_lang)},
            {"role":"user","content":serde_json::to_string(&blocks).map_err(|_| TranslationError::InvalidRequest)?}],
        "format":{"type":"object","properties":{"translations":{"type":"array","items":{"type":"object","properties":{"block_id":{"type":"string"},"text":{"type":"string"}},"required":["block_id","text"],"additionalProperties":false}}},"required":["translations"],"additionalProperties":false}
    });
    Ok(body)
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Draft {
    translations: Vec<DraftBlock>,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct DraftBlock {
    block_id: String,
    text: String,
}
#[derive(Deserialize)]
struct Envelope {
    done: bool,
    done_reason: Option<String>,
    message: Message,
}
#[derive(Deserialize)]
struct Message {
    content: String,
}

/// Strict decoder rejects truncation, duplicate/missing/unknown/reordered IDs and blank nonempty translations.
pub fn decode_response(
    request: &TranslationRequest,
    response: &str,
) -> Result<TranslationResult, TranslationError> {
    validate_request(request)?;
    decode_draft(request, &decode_ollama_text(response)?)
}

fn decode_ollama_text(response: &str) -> Result<String, TranslationError> {
    let envelope: Envelope =
        serde_json::from_str(response).map_err(|_| TranslationError::InvalidResponse)?;
    if !envelope.done || envelope.done_reason.as_deref() == Some("length") {
        return Err(TranslationError::InvalidResponse);
    }
    Ok(envelope.message.content)
}

fn complete_json_content(content: &str) -> &str {
    // Some vision models wrap the complete JSON in Markdown despite the response instruction.
    let content = content.trim();
    content
        .strip_prefix("```json")
        .or_else(|| content.strip_prefix("```"))
        .and_then(|fenced| {
            fenced
                .strip_prefix("\r\n")
                .or_else(|| fenced.strip_prefix('\n'))?
                .strip_suffix("```")
        })
        .unwrap_or(content)
}

fn decode_draft(
    request: &TranslationRequest,
    content: &str,
) -> Result<TranslationResult, TranslationError> {
    validate_request(request)?;
    let content = complete_json_content(content);
    let draft: Draft =
        serde_json::from_str(content).map_err(|_| TranslationError::InvalidResponse)?;
    let expected: Vec<_> = eligible(request).collect();
    if draft.translations.len() != expected.len()
        || draft
            .translations
            .iter()
            .zip(&expected)
            .any(|(d, b)| d.block_id != b.block_id || d.text.trim().is_empty()
                || (matches!(request.target_lang.trim().to_lowercase().as_str(), "thai" | "ไทย" | "ภาษาไทย")
                    && d.text.chars().any(|c| matches!(c, '\u{3040}'..='\u{30ff}' | '\u{3400}'..='\u{4dbf}' | '\u{4e00}'..='\u{9fff}'))))
    {
        return Err(TranslationError::InvalidResponse);
    }
    let mut generated = draft.translations.into_iter();
    let translations = request
        .blocks
        .iter()
        .map(|b| {
            if b.manual() {
                b.translation.clone()
            } else if b.source.trim().is_empty() {
                String::new()
            } else {
                generated.next().map(|d| d.text).unwrap_or_default()
            }
        })
        .collect();
    Ok(TranslationResult {
        request: request.clone(),
        translations,
        apply: request.blocks.iter().map(|b| !b.manual()).collect(),
    })
}

/// Synchronous proof entry point. Owns one runtime per whole job; async callers use translate_async.
pub fn translate(
    request: &TranslationRequest,
    config: &OllamaConfig,
    cancel: &AtomicBool,
) -> Result<TranslationResult, TranslationError> {
    transport::blocking(async {
        let transport = transport::TranslationTransport::new(1)?;
        translate_async(request, config, &transport, cancel).await
    })
}
/// One cancelable bounded text-only request on a caller-owned transport/runtime.
pub async fn translate_async(
    request: &TranslationRequest,
    config: &OllamaConfig,
    transport: &transport::TranslationTransport,
    cancel: &AtomicBool,
) -> Result<TranslationResult, TranslationError> {
    check_cancel(cancel)?;
    let _permit = transport.admit()?;
    let body = chat_body(request, config)?;
    if eligible(request).next().is_none() {
        return decode_response(
            request,
            r#"{"done":true,"message":{"content":"{\"translations\":[]}"}}"#,
        );
    }
    let deadline =
        tokio::time::Instant::now() + std::time::Duration::from_secs(config.timeout_seconds);
    let (response, _) = providers::Provider::Ollama(config)
        .send(&body, transport, deadline, cancel)
        .await?;
    decode_response(request, &response)
}

/// Apply all drafts atomically only if page/revision and every source/provenance snapshot still match.
/// The caller holds the document write lock and shares the job cancellation token.
pub fn apply_result(
    page: &mut PageState,
    result: &TranslationResult,
    cancel: &AtomicBool,
) -> Result<usize, TranslationError> {
    check_cancel(cancel)?;
    if page.page_id != result.request.page_id
        || page.revision != result.request.revision
        || page.blocks != result.request.blocks
        || page.revision == u64::MAX
    {
        return Err(TranslationError::Stale);
    }
    let mut changed = 0;
    for ((block, text), apply) in page
        .blocks
        .iter_mut()
        .zip(&result.translations)
        .zip(&result.apply)
    {
        if !apply {
            continue;
        }
        if block.translation != *text || block.story_generated_translation.as_ref() != Some(text) {
            block.translation.clone_from(text);
            block.story_generated_translation = Some(text.clone());
            changed += 1;
        }
    }
    if changed != 0 {
        page.revision += 1;
    }
    Ok(changed)
}
