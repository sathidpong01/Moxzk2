//! Retained REST providers. Credentials have neither Debug nor Serialize implementations.
use crate::{
    OllamaConfig, TranslationError, TranslationRequest, TranslationResult, decode_draft,
    decode_response, draft_body,
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    sync::atomic::AtomicBool,
    time::{Duration, SystemTime},
};

/// Existing Gemini configuration; no model upgrade or credential discovery occurs here.
#[derive(Clone, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct GeminiConfig {
    /// Exact API model identifier, or an existing friendly selection.
    pub model: String,
    /// Explicit caller-provided key; never cached raw or included in diagnostics.
    pub api_key: String,
    /// Per-attempt HTTP deadline, 1–300 seconds (Python default: 30).
    pub timeout_seconds: u64,
    /// Development-only loopback origin; non-loopback overrides are rejected.
    #[serde(default)]
    pub loopback_origin: Option<String>,
}

/// Existing Custom OpenAI-compatible REST configuration.
#[derive(Clone, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct CustomConfig {
    /// Base URL including the owner's path, commonly /v1; /chat/completions is appended.
    pub api_url: String,
    /// Exact caller-provided custom model identifier.
    pub model: String,
    /// Explicit caller-provided bearer key; empty is supported by local endpoints.
    pub api_key: String,
    /// Per-attempt HTTP deadline, 1–300 seconds (Python Custom default: 120).
    pub timeout_seconds: u64,
}

/// Fixed retained provider set. Borrowed credentials stay outside prepared requests and cache.
#[derive(Clone, Copy)]
pub enum Provider<'a> {
    /// Existing local/cloud/remote Ollama adapter.
    Ollama(&'a OllamaConfig),
    /// Google Gemini generateContent adapter.
    Gemini(&'a GeminiConfig),
    /// Owner-configured OpenAI-compatible chat adapter.
    Custom(&'a CustomConfig),
}
impl<'a> From<&'a OllamaConfig> for Provider<'a> {
    fn from(c: &'a OllamaConfig) -> Self {
        Self::Ollama(c)
    }
}
impl<'a> From<&'a GeminiConfig> for Provider<'a> {
    fn from(c: &'a GeminiConfig) -> Self {
        Self::Gemini(c)
    }
}
impl<'a> From<&'a CustomConfig> for Provider<'a> {
    fn from(c: &'a CustomConfig) -> Self {
        Self::Custom(c)
    }
}

fn key_valid(key: &str) -> bool {
    !key.contains(['\r', '\n'])
}
fn valid_timeout(timeout: u64) -> bool {
    (1..=300).contains(&timeout)
}
fn base_url(raw: &str) -> Result<url::Url, TranslationError> {
    let url = url::Url::parse(raw.trim().trim_end_matches('/'))
        .map_err(|_| TranslationError::InvalidRequest)?;
    if !matches!(url.scheme(), "http" | "https")
        || url.host_str().is_none()
        || !url.username().is_empty()
        || url.password().is_some()
        || url.query().is_some()
        || url.fragment().is_some()
    {
        return Err(TranslationError::InvalidRequest);
    }
    Ok(url)
}
impl GeminiConfig {
    /// Resolve the retained friendly names without silently substituting saved models.
    pub fn model_id(&self) -> Result<&str, TranslationError> {
        match self.model.as_str() {
            "Gemini-2.5-Flash-Lite" | "gemini-2.5-flash-lite" => Ok("gemini-2.5-flash-lite"),
            "Gemini-2.5-Pro" | "gemini-2.5-pro" => Ok("gemini-2.5-pro"),
            "Gemini-3.1-Flash-Lite" | "gemini-3.1-flash-lite" => Ok("gemini-3.1-flash-lite"),
            "Gemini-3.5-Flash-Lite" | "gemini-3.5-flash-lite" => Ok("gemini-3.5-flash-lite"),
            "Gemini-3.8-Flash" | "gemini-3.8-flash" => Ok("gemini-3.8-flash"),
            _ => Err(TranslationError::InvalidRequest),
        }
    }
    /// Fixed HTTPS production endpoint, with a restricted loopback development seam.
    pub fn endpoint(&self) -> Result<String, TranslationError> {
        let model = self.model_id()?;
        if self.api_key.trim().is_empty()
            || !key_valid(&self.api_key)
            || !valid_timeout(self.timeout_seconds)
        {
            return Err(TranslationError::InvalidRequest);
        }
        let origin = if let Some(origin) = &self.loopback_origin {
            let url = base_url(origin)?;
            let is_loopback = match url.host() {
                Some(url::Host::Ipv4(ip)) => ip.is_loopback(),
                Some(url::Host::Ipv6(ip)) => ip.is_loopback(),
                _ => false,
            };
            if !is_loopback || url.path() != "/" {
                return Err(TranslationError::InvalidRequest);
            }
            url.as_str().trim_end_matches('/').to_owned()
        } else {
            "https://generativelanguage.googleapis.com".into()
        };
        Ok(format!("{origin}/v1beta/models/{model}:generateContent"))
    }
}
impl CustomConfig {
    /// Preserve custom base paths while rejecting embedded credentials/query/fragment.
    pub fn endpoint(&self) -> Result<String, TranslationError> {
        if self.model.trim().is_empty()
            || !key_valid(&self.api_key)
            || !valid_timeout(self.timeout_seconds)
        {
            return Err(TranslationError::InvalidRequest);
        }
        let url = base_url(&self.api_url)?;
        Ok(format!(
            "{}/chat/completions",
            url.as_str().trim_end_matches('/')
        ))
    }
}

impl Provider<'_> {
    pub(crate) fn endpoint(self) -> Result<String, TranslationError> {
        match self {
            Self::Ollama(c) => c.endpoint(),
            Self::Gemini(c) => c.endpoint(),
            Self::Custom(c) => c.endpoint(),
        }
    }
    pub(crate) fn name(self) -> &'static str {
        match self {
            Self::Ollama(_) => "Ollama",
            Self::Gemini(_) => "Gemini",
            Self::Custom(_) => "Custom",
        }
    }
    pub(crate) fn auth_identity(self) -> String {
        let key = match self {
            Self::Ollama(c) => c.api_key.as_deref().unwrap_or(""),
            Self::Gemini(c) => &c.api_key,
            Self::Custom(c) => &c.api_key,
        };
        crate::context::source_digest(key)
    }
    pub(crate) fn base_body(self, request: &TranslationRequest) -> Result<Value, TranslationError> {
        self.endpoint()?;
        match self {
            Self::Ollama(c) => crate::chat_body_unbounded(request, c),
            _ => draft_body(request),
        }
    }
    pub(crate) fn finish_body(
        self,
        shared: Value,
        temperature: f32,
        max_tokens: u32,
    ) -> Result<Value, TranslationError> {
        let system = shared["messages"][0]["content"]
            .as_str()
            .ok_or(TranslationError::InvalidRequest)?;
        let user = shared["messages"][1]["content"]
            .as_str()
            .ok_or(TranslationError::InvalidRequest)?;
        match self {
            Self::Ollama(_) => Ok(shared),
            Self::Gemini(c) => {
                let model = c.model_id()?;
                let mut generation = json!({"maxOutputTokens":max_tokens});
                if model.starts_with("gemini-2.") {
                    generation["temperature"] = json!(temperature);
                } else {
                    generation["thinkingConfig"] = json!({"thinkingLevel": if matches!(model,"gemini-3.1-flash-lite"|"gemini-3.5-flash-lite") { "minimal" } else { "low" }});
                }
                // Keep the retained Python request policy; strict schema is stated in the shared prompt.
                Ok(
                    json!({"contents":[{"parts":[{"text":user}]}],"systemInstruction":{"parts":[{"text":system}]},"generationConfig":generation,"safetySettings":[
                    {"category":"HARM_CATEGORY_HARASSMENT","threshold":"BLOCK_NONE"},{"category":"HARM_CATEGORY_HATE_SPEECH","threshold":"BLOCK_NONE"},{"category":"HARM_CATEGORY_SEXUALLY_EXPLICIT","threshold":"BLOCK_NONE"},{"category":"HARM_CATEGORY_DANGEROUS_CONTENT","threshold":"BLOCK_NONE"}]}),
                )
            }
            Self::Custom(c) => Ok(
                json!({"model":c.model,"messages":[{"role":"system","content":[{"type":"text","text":system}]},{"role":"user","content":[{"type":"text","text":user}]}],"temperature":temperature,"max_completion_tokens":max_tokens}),
            ),
        }
    }
    pub(crate) fn timeout(self) -> Duration {
        Duration::from_secs(match self {
            Self::Ollama(c) => c.timeout_seconds,
            Self::Gemini(c) => c.timeout_seconds,
            Self::Custom(c) => c.timeout_seconds,
        })
    }
    pub(crate) async fn send(
        self,
        body: &Value,
        transport: &crate::transport::TranslationTransport,
        deadline: tokio::time::Instant,
        cancel: &AtomicBool,
    ) -> Result<(String, usize), TranslationError> {
        self.send_with_images(body, None, transport, deadline, cancel)
            .await
    }
    pub(crate) async fn send_with_images(
        self,
        body: &Value,
        images: Option<&crate::image_context::ImageContext>,
        transport: &crate::transport::TranslationTransport,
        deadline: tokio::time::Instant,
        cancel: &AtomicBool,
    ) -> Result<(String, usize), TranslationError> {
        let endpoint = self.endpoint()?;
        let auth = match self {
            Self::Ollama(c) if !matches!(c.mode, crate::HostMode::Local) => c
                .api_key
                .as_ref()
                .map(|k| ("Authorization", format!("Bearer {k}"))),
            Self::Ollama(_) => None,
            Self::Gemini(c) => Some(("x-goog-api-key", c.api_key.clone())),
            Self::Custom(c) => Some(("Authorization", format!("Bearer {}", c.api_key))),
        };
        for attempt in 0..3 {
            let (status, retry, raw) = if let Some(images) = images {
                let encoded = serde_json::to_vec(&crate::image_context::ImageBody {
                    body,
                    images,
                    provider: self,
                })
                .map_err(|_| TranslationError::InvalidRequest)?;
                transport
                    .post_encoded(
                        &endpoint,
                        auth.clone(),
                        encoded,
                        crate::image_context::MAX_IMAGE_HTTP_BYTES,
                        deadline,
                        cancel,
                    )
                    .await?
            } else {
                transport
                    .post(&endpoint, auth.clone(), body, deadline, cancel)
                    .await?
            };
            if status == 200 {
                return Ok((raw, attempt + 1));
            }
            if matches!(self, Self::Gemini(_)) && matches!(status, 429 | 503) && attempt < 2 {
                let delay = retry_delay(retry.as_deref(), &raw, attempt, SystemTime::now());
                if delay <= Duration::from_secs(30) {
                    crate::transport::interruptible(
                        async {
                            tokio::time::sleep(delay).await;
                            Ok(())
                        },
                        deadline,
                        cancel,
                    )
                    .await?;
                    continue;
                }
            }
            return Err(match self {
                Self::Ollama(_) => match status {
                    401 | 403 => TranslationError::Authentication,
                    404 => TranslationError::ModelMissing,
                    _ => TranslationError::Provider,
                },
                _ => TranslationError::OnlineHttp(status),
            });
        }
        Err(TranslationError::Provider)
    }
    pub(crate) fn decode(
        self,
        request: &TranslationRequest,
        raw: &str,
    ) -> Result<TranslationResult, TranslationError> {
        match self {
            Self::Ollama(_) => decode_response(request, raw),
            Self::Gemini(_) => decode_gemini(request, raw),
            Self::Custom(_) => decode_custom(request, raw),
        }
    }
    pub(crate) fn completed_text(self, raw: &str) -> Result<String, TranslationError> {
        match self {
            Self::Ollama(_) => crate::decode_ollama_text(raw),
            Self::Gemini(_) => decode_gemini_text(raw),
            Self::Custom(_) => decode_custom_text(raw),
        }
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct GeminiEnvelope {
    #[serde(default)]
    candidates: Vec<GeminiCandidate>,
    prompt_feedback: Option<PromptFeedback>,
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct PromptFeedback {
    block_reason: Option<String>,
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct GeminiCandidate {
    finish_reason: String,
    content: Option<GeminiContent>,
}
#[derive(Deserialize)]
struct GeminiContent {
    parts: Vec<GeminiPart>,
}
#[derive(Deserialize)]
struct GeminiPart {
    text: Option<String>,
    #[serde(default)]
    thought: bool,
    #[serde(flatten)]
    extra: serde_json::Map<String, Value>,
}

/// Reject partial/blocked/ambiguous envelopes, ignore thought parts, then enforce complete stable IDs.
pub fn decode_gemini(
    request: &TranslationRequest,
    raw: &str,
) -> Result<TranslationResult, TranslationError> {
    decode_draft(request, &decode_gemini_text(raw)?)
}

fn decode_gemini_text(raw: &str) -> Result<String, TranslationError> {
    let envelope: GeminiEnvelope =
        serde_json::from_str(raw).map_err(|_| TranslationError::InvalidResponse)?;
    if envelope
        .prompt_feedback
        .and_then(|f| f.block_reason)
        .is_some()
    {
        return Err(TranslationError::Blocked);
    }
    if envelope.candidates.is_empty() {
        return Err(TranslationError::NoCandidates);
    }
    if envelope.candidates.len() != 1 {
        return Err(TranslationError::InvalidResponse);
    }
    let candidate = &envelope.candidates[0];
    if candidate.finish_reason == "MAX_TOKENS" {
        return Err(TranslationError::OutputLimit);
    }
    if matches!(
        candidate.finish_reason.as_str(),
        "SAFETY" | "BLOCKLIST" | "PROHIBITED_CONTENT" | "SPII" | "RECITATION"
    ) {
        return Err(TranslationError::Blocked);
    }
    if candidate.finish_reason != "STOP" {
        return Err(TranslationError::InvalidResponse);
    }
    let parts = &candidate
        .content
        .as_ref()
        .ok_or(TranslationError::InvalidResponse)?
        .parts;
    if parts.iter().any(|p| {
        !p.thought
            && (p.text.is_none()
                || p.extra.keys().any(|k| {
                    matches!(
                        k.as_str(),
                        "functionCall"
                            | "inlineData"
                            | "fileData"
                            | "executableCode"
                            | "codeExecutionResult"
                    )
                }))
    }) {
        return Err(TranslationError::InvalidResponse);
    }
    let text: String = parts
        .iter()
        .filter(|p| !p.thought)
        .filter_map(|p| p.text.as_deref())
        .collect();
    Ok(text)
}
#[derive(Deserialize)]
struct CustomEnvelope {
    choices: Vec<CustomChoice>,
}
#[derive(Deserialize)]
struct CustomChoice {
    finish_reason: Option<String>,
    message: CustomMessage,
}
#[derive(Deserialize)]
struct CustomMessage {
    content: Option<String>,
    refusal: Option<String>,
    tool_calls: Option<Value>,
    function_call: Option<Value>,
}
/// Completed text-only Custom chat response; no positional or permissive JSON fallback.
pub fn decode_custom(
    request: &TranslationRequest,
    raw: &str,
) -> Result<TranslationResult, TranslationError> {
    decode_draft(request, &decode_custom_text(raw)?)
}

fn decode_custom_text(raw: &str) -> Result<String, TranslationError> {
    let envelope: CustomEnvelope =
        serde_json::from_str(raw).map_err(|_| TranslationError::InvalidResponse)?;
    if envelope.choices.len() != 1 {
        return Err(TranslationError::InvalidResponse);
    }
    let choice = &envelope.choices[0];
    if choice.finish_reason.as_deref() == Some("length") {
        return Err(TranslationError::OutputLimit);
    }
    if choice.finish_reason.as_deref() == Some("content_filter")
        || choice
            .message
            .refusal
            .as_ref()
            .is_some_and(|r| !r.is_empty())
    {
        return Err(TranslationError::Blocked);
    }
    if choice.finish_reason.as_deref() != Some("stop")
        || choice.message.tool_calls.is_some()
        || choice.message.function_call.is_some()
    {
        return Err(TranslationError::InvalidResponse);
    }
    choice
        .message
        .content
        .clone()
        .ok_or(TranslationError::InvalidResponse)
}
fn retry_delay(header: Option<&str>, raw: &str, attempt: usize, now: SystemTime) -> Duration {
    let data: Value = serde_json::from_str(raw).unwrap_or(Value::Null);
    let details = data["error"]["details"]
        .as_array()
        .and_then(|a| a.iter().find_map(|v| v["retryDelay"].as_str()));
    if let Some(value) = header.or(details) {
        if let Ok(seconds) = value.trim_end_matches('s').parse::<f64>()
            && seconds.is_finite()
        {
            return Duration::from_secs_f64(seconds.clamp(0.0, 86400.0));
        }
        if let Ok(date) = httpdate::parse_http_date(value) {
            return date.duration_since(now).unwrap_or_default();
        }
    }
    Duration::from_secs(2_u64.pow(attempt as u32 + 1))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn retry_delay_honors_seconds_date_details_and_bounded_fallback() {
        let now = SystemTime::UNIX_EPOCH + Duration::from_secs(784111777);
        assert_eq!(
            retry_delay(Some("0.1"), "", 0, now),
            Duration::from_millis(100)
        );
        assert_eq!(
            retry_delay(Some("Sun, 06 Nov 1994 08:49:39 GMT"), "", 0, now),
            Duration::from_secs(2)
        );
        assert_eq!(
            retry_delay(
                None,
                r#"{"error":{"details":[{"retryDelay":"31s"}]}}"#,
                0,
                now
            ),
            Duration::from_secs(31)
        );
        assert_eq!(retry_delay(Some("NaN"), "", 1, now), Duration::from_secs(4));
    }
}
