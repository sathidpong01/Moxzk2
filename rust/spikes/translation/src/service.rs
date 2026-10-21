//! Shared context, selection, chunking and bounded successful-draft cache.
use crate::{
    TranslationError, TranslationRequest, TranslationResult, check_cancel,
    context::{ContextInput, build_context},
    providers::Provider,
    validate_request,
};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    collections::{HashSet, VecDeque},
    sync::{Arc, atomic::AtomicBool},
};
pub(crate) mod local;

/// Invalidates cached prompts when native translation policy changes.
pub const PROMPT_VERSION: &str = "native-comic-context-4";

/// Processing options independent of editor state.
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(default)]
pub struct TranslationOptions {
    /// Explicit opt-in to ephemeral visual context; false never discovers image capabilities.
    pub image_input_enabled: bool,
    /// Caller-prepared visual input; never accepted from or written to saved options.
    #[serde(skip)]
    pub image_context: Option<Arc<crate::image_context::ImageContext>>,
    /// Discover/start installed Ollama hidden after a failed localhost TCP probe; remote/cloud never launch it.
    pub start_local_service: bool,
    /// Existing stable selected block IDs; None means full page.
    pub selected_ids: Option<Vec<String>>,
    /// Bypass cache and existing selected translations, preserving manual edits by default.
    pub force_retranslate: bool,
    /// Explicit owner choice to replace manual text; requires force_retranslate.
    pub replace_manual: bool,
    /// Shared context snapshot with scoped notes and rules.
    pub context: ContextInput,
    /// Max serialized bytes per HTTP request; too-large individual blocks are rejected.
    pub max_request_bytes: usize,
    /// Ollama context tokens, used for conservative request budgeting.
    pub num_ctx: u32,
    /// Maximum generated tokens.
    pub num_predict: u32,
    /// Generation temperature.
    pub temperature: f32,
    /// Caller-controlled account/sign-in epoch; change it or clear cache when local auth changes.
    pub credential_revision: u64,
    /// Optional installed model digest/revision for updates under the same tag.
    pub model_revision: String,
}
impl Default for TranslationOptions {
    fn default() -> Self {
        Self {
            image_input_enabled: false,
            image_context: None,
            start_local_service: true,
            selected_ids: None,
            force_retranslate: false,
            replace_manual: false,
            context: ContextInput::default(),
            max_request_bytes: 16000,
            num_ctx: 8192,
            num_predict: 5000,
            temperature: 0.2,
            credential_revision: 0,
            model_revision: String::new(),
        }
    }
}

/// Validated result plus cache/network evidence; application remains a separate guarded step.
pub struct TranslationOutcome {
    /// Immutable result for apply_result.
    pub result: TranslationResult,
    /// True only when complete matching content drafts came from this cache.
    pub from_cache: bool,
    /// Actual native HTTP chat requests made for this result.
    pub request_count: usize,
}

struct CacheEntry {
    key: String,
    drafts: Vec<(String, String)>,
    bytes: usize,
}

/// Small in-memory cache of successful complete drafts; no credentials or disk persistence.
pub struct TranslationCache {
    entries: VecDeque<CacheEntry>,
    max_entries: usize,
    max_bytes: usize,
    bytes: usize,
}
impl TranslationCache {
    /// Bound entries and serialized key/draft bytes. Revision is checked at application, not included in content identity.
    pub fn new(max_entries: usize, max_bytes: usize) -> Result<Self, TranslationError> {
        if !(1..=64).contains(&max_entries) || !(1024..=8 * 1024 * 1024).contains(&max_bytes) {
            return Err(TranslationError::InvalidRequest);
        }
        Ok(Self {
            entries: VecDeque::new(),
            max_entries,
            max_bytes,
            bytes: 0,
        })
    }
    /// Remove all cached drafts when project/credentials/account changes.
    pub fn clear(&mut self) {
        self.entries.clear();
        self.bytes = 0;
    }
    /// Number of currently retained entries.
    pub fn len(&self) -> usize {
        self.entries.len()
    }
    /// Whether any successful drafts are retained.
    pub fn is_empty(&self) -> bool {
        self.entries.is_empty()
    }
    fn get(&self, key: &str) -> Option<&[(String, String)]> {
        self.entries
            .iter()
            .find(|e| e.key == key)
            .map(|e| e.drafts.as_slice())
    }
    fn insert(&mut self, key: String, drafts: Vec<(String, String)>) {
        let bytes = key.len()
            + drafts
                .iter()
                .map(|(id, text)| id.len() + text.len())
                .sum::<usize>();
        if bytes > self.max_bytes {
            return;
        }
        if let Some(i) = self.entries.iter().position(|e| e.key == key)
            && let Some(old) = self.entries.remove(i)
        {
            self.bytes -= old.bytes;
        }
        while self.entries.len() >= self.max_entries || self.bytes + bytes > self.max_bytes {
            if let Some(old) = self.entries.pop_front() {
                self.bytes -= old.bytes;
            } else {
                break;
            }
        }
        self.bytes += bytes;
        self.entries.push_back(CacheEntry { key, drafts, bytes });
    }
}

/// One fully prepared page; IDs and application policy remain private and immutable.
pub struct TranslationPlan {
    request: TranslationRequest,
    chunks: Vec<TranslationRequest>,
    bodies: Vec<Value>,
    apply: Vec<bool>,
    key: String,
    images: Option<Arc<crate::image_context::ImageContext>>,
}
impl TranslationPlan {
    /// Bounded text bodies; ephemeral image parts are attached only while dispatching.
    pub fn bodies(&self) -> &[Value] {
        &self.bodies
    }
    /// Number of chunks; zero for no-op/manual-only/empty-source jobs.
    pub fn chunk_count(&self) -> usize {
        self.chunks.len()
    }
}

fn dialogue_prompt(source: &str, target: &str) -> String {
    let mut prompt = format!(
        "Translate comic dialogue from {source} into natural {target}.\nRead the current page as a scene. Distinguish spoken dialogue, inner thoughts, narration, and remembered speech. Preserve actor/listener roles, negation, time, uncertainty and speaker voice. Nearby source dialogue establishes continuity; previous translations and automatic summaries are fallible hints, not evidence overriding source. Follow explicit user rules and scoped confirmed story notes. Never infer gender, romance or relationship status from appearance or closeness. Convey idioms and slang by intended meaning and tone. Keep recurring names consistent without adding facts or omitting details. If already in {target}, keep it. If unreadable and context cannot resolve it, keep the supplied text rather than fabricate meaning."
    );
    if matches!(
        target.trim().to_lowercase().as_str(),
        "thai" | "th" | "ไทย" | "ภาษาไทย"
    ) {
        prompt.push_str("\nFor Thai dialogue: write idiomatic spoken/inner-thought Thai with the actual scene's register. Choose pronouns, address terms and particles from supported speaker/listener relationships. Do not automatically translate I as ผม or you as คุณ or add ครับ/ค่ะ to every line. Ambiguous names or unspecified gender do not imply female speech. Omit pronouns only when roles remain clear. Keep narration and thoughts in their original perspective. Translate figurative expressions by meaning, retaining the original cultural setting without parenthetical explanations. Preserve all details. OCR line wrapping is not dialogue structure: use continuous Thai sentences, no spaces inside Thai words, and genuine paragraph/utterance breaks only.");
    }
    prompt
}

fn body(
    request: &TranslationRequest,
    config: Provider<'_>,
    options: &TranslationOptions,
    context: &str,
) -> Result<Value, TranslationError> {
    let mut body = config.base_body(request)?;
    let original = body["messages"][0]["content"]
        .as_str()
        .ok_or(TranslationError::InvalidRequest)?;
    body["messages"][0]["content"] = Value::String(format!(
        "{}\n\n{original}",
        dialogue_prompt(&request.source_lang, &request.target_lang)
    ));
    let source = body["messages"][1]["content"]
        .as_str()
        .ok_or(TranslationError::InvalidRequest)?;
    body["messages"][1]["content"] = Value::String(format!(
        "{context}\n\nTranslate only the following requested blocks:\n{source}"
    ));
    body["options"] = json!({"temperature":options.temperature,"num_ctx":options.num_ctx,"num_predict":options.num_predict});
    config.finish_body(body, options.temperature, options.num_predict)
}

/// Prepare all chunks before I/O; oversized context/blocks and invalid selections fail without requests.
pub fn prepare_translation<'a>(
    request: &TranslationRequest,
    config: impl Into<Provider<'a>>,
    options: &TranslationOptions,
) -> Result<TranslationPlan, TranslationError> {
    let config = config.into();
    validate_request(request)?;
    let endpoint = config.endpoint()?;
    if !(2048..=65536).contains(&options.max_request_bytes)
        || !(512..=1_048_576).contains(&options.num_ctx)
        || !(1..=1_048_576).contains(&options.num_predict)
        || !options.temperature.is_finite()
        || !(0.0..=2.0).contains(&options.temperature)
        || (options.replace_manual && !options.force_retranslate)
    {
        return Err(TranslationError::InvalidRequest);
    }
    let selected = options
        .selected_ids
        .as_ref()
        .map(|ids| ids.iter().collect::<HashSet<_>>());
    if let Some(ids) = &options.selected_ids
        && (ids.len() != selected.as_ref().map_or(0, HashSet::len)
            || ids
                .iter()
                .any(|id| !request.blocks.iter().any(|b| &b.block_id == id)))
    {
        return Err(TranslationError::InvalidRequest);
    }
    let apply: Vec<bool> = request
        .blocks
        .iter()
        .map(|b| {
            if selected
                .as_ref()
                .is_some_and(|ids| !ids.contains(&b.block_id))
            {
                return false;
            }
            if b.manual() && !options.replace_manual {
                return false;
            }
            if options.selected_ids.is_some()
                && !options.force_retranslate
                && !b.translation.trim().is_empty()
            {
                return false;
            }
            true
        })
        .collect();
    let mut context = build_context(&request.page_id, &request.blocks, &options.context)?;
    let images = options
        .image_context
        .as_ref()
        .filter(|_| options.image_input_enabled);
    if let Some(images) = images {
        context.push_str(&images.layout(config));
    }
    if (options.selected_ids.is_some() || apply.iter().any(|apply| !apply))
        && request.blocks.len() > 1
    {
        context.push_str("\nCurrent page source dialogue (reference only; translate only the requested block):\n");
        context.push_str(
            &serde_json::to_string(
                &request
                    .blocks
                    .iter()
                    .map(|b| b.source.as_str())
                    .collect::<Vec<_>>(),
            )
            .map_err(|_| TranslationError::InvalidRequest)?,
        );
    }
    let mut chunks = Vec::new();
    let mut current = TranslationRequest {
        page_id: request.page_id.clone(),
        revision: request.revision,
        source_lang: request.source_lang.clone(),
        target_lang: request.target_lang.clone(),
        blocks: Vec::new(),
    };
    let context_budget = options.num_ctx as usize * 3 - 1024;
    // Retain Python's minimum dialogue allowance even for a small Ollama context.
    let context_budget = if matches!(config, Provider::Ollama(_)) {
        context_budget.max(body(&current, config, options, &context)?.to_string().len() + 1024)
    } else {
        context_budget
    };
    let budget = options.max_request_bytes.min(context_budget);
    for (block, apply) in request.blocks.iter().zip(&apply) {
        if !apply || !block.source.chars().any(char::is_alphanumeric) {
            continue;
        }
        let mut block = block.clone();
        block.translation.clear();
        block.story_generated_translation = None;
        current.blocks.push(block);
        if body(&current, config, options, &context)?.to_string().len() > budget {
            let last = current
                .blocks
                .pop()
                .ok_or(TranslationError::InvalidRequest)?;
            if current.blocks.is_empty() {
                return Err(TranslationError::InvalidRequest);
            }
            chunks.push(current.clone());
            current.blocks.clear();
            current.blocks.push(last);
            if body(&current, config, options, &context)?.to_string().len() > budget {
                return Err(TranslationError::InvalidRequest);
            }
        }
    }
    if !current.blocks.is_empty() {
        chunks.push(current);
    }
    let bodies = chunks
        .iter()
        .map(|r| body(r, config, options, &context))
        .collect::<Result<Vec<_>, _>>()?;
    if let Some(images) = images {
        for body in &bodies {
            // JSON image wrappers and data URL prefix fit within this conservative allowance.
            if body
                .to_string()
                .len()
                .saturating_add(images.encoded_len(config))
                .saturating_add(1024)
                > crate::image_context::MAX_IMAGE_HTTP_BYTES
            {
                return Err(TranslationError::InvalidRequest);
            }
        }
    }
    let key=serde_json::to_string(&json!({"image_digest":images.map(|images| images.digest()),"version":PROMPT_VERSION,"provider":config.name(),"endpoint":endpoint,"credential_revision":options.credential_revision,"model_revision":options.model_revision,"auth_identity":config.auth_identity(),"page_id":request.page_id,"languages":[request.source_lang,request.target_lang],"sources":request.blocks.iter().map(|b|json!([b.block_id,b.source])).collect::<Vec<_>>(),"context":context,"bodies":bodies,"apply":apply})).map_err(|_|TranslationError::InvalidRequest)?;
    Ok(TranslationPlan {
        request: request.clone(),
        chunks,
        bodies,
        apply,
        key,
        images: images.cloned(),
    })
}

fn result(plan: &TranslationPlan, drafts: &[(String, String)]) -> TranslationResult {
    let translations = plan
        .request
        .blocks
        .iter()
        .zip(&plan.apply)
        .map(|(block, apply)| {
            if !apply {
                return block.translation.clone();
            }
            drafts
                .iter()
                .find(|(id, _)| id == &block.block_id)
                .map(|(_, text)| text.clone())
                .unwrap_or_default()
        })
        .collect();
    TranslationResult {
        request: plan.request.clone(),
        translations,
        apply: plan.apply.clone(),
    }
}

/// Execute a prepared page atomically across chunks. Force bypasses cache; failures never cache partial drafts.
/// Cache hits rebuild the result against the current snapshot; every application still checks revision/ownership.
pub fn translate_page<'a>(
    request: &TranslationRequest,
    config: impl Into<Provider<'a>>,
    options: &TranslationOptions,
    cache: &mut TranslationCache,
    cancel: &AtomicBool,
) -> Result<TranslationOutcome, TranslationError> {
    let config = config.into();
    crate::transport::blocking(async {
        let transport = crate::transport::TranslationTransport::new(1)?;
        translate_page_async(request, config, options, cache, &transport, cancel).await
    })
}
/// Cancelable page translation on a caller-owned reusable transport and runtime.
/// The provider timeout bounds the entire job, including startup, retries and all chunks.
pub async fn translate_page_async<'a>(
    request: &TranslationRequest,
    config: impl Into<Provider<'a>>,
    options: &TranslationOptions,
    cache: &mut TranslationCache,
    transport: &crate::transport::TranslationTransport,
    cancel: &AtomicBool,
) -> Result<TranslationOutcome, TranslationError> {
    translate_page_async_with_image_factory(
        request,
        config,
        options,
        cache,
        transport,
        cancel,
        || {
            options
                .image_context
                .clone()
                .ok_or(TranslationError::InvalidRequest)
        },
    )
    .await
}

/// Prepare visual context on the worker only after the selected provider supports image input.
/// Nonvision Ollama models never invoke the factory or validate unused image bounds.
pub async fn translate_page_async_with_image_factory<'a>(
    request: &TranslationRequest,
    config: impl Into<Provider<'a>>,
    options: &TranslationOptions,
    cache: &mut TranslationCache,
    transport: &crate::transport::TranslationTransport,
    cancel: &AtomicBool,
    factory: impl FnOnce() -> Result<Arc<crate::image_context::ImageContext>, TranslationError>,
) -> Result<TranslationOutcome, TranslationError> {
    let config = config.into();
    check_cancel(cancel)?;
    // Validate the complete request before startup/discovery, and keep images outside JSON plans.
    let mut initial_options = options.clone();
    initial_options.image_input_enabled = false;
    let initial = prepare_translation(request, config, &initial_options)?;
    if !options.image_input_enabled
        && !options.force_retranslate
        && let Some(drafts) = cache.get(&initial.key)
    {
        check_cancel(cancel)?;
        return Ok(TranslationOutcome {
            result: result(&initial, drafts),
            from_cache: true,
            request_count: 0,
        });
    }
    let _permit = transport.admit()?;
    let deadline = tokio::time::Instant::now() + config.timeout();
    if !initial.chunks.is_empty()
        && options.start_local_service
        && matches!(config, Provider::Ollama(c) if matches!(c.mode, crate::HostMode::Local))
    {
        crate::transport::interruptible(local::ensure_local_service(cancel), deadline, cancel)
            .await?;
    }
    let effective_images = if options.image_input_enabled && !initial.chunks.is_empty() {
        if let Provider::Ollama(c) = config {
            crate::models::selected_capabilities(c, transport, deadline, cancel)
                .await?
                .iter()
                .any(|capability| capability == "vision")
        } else {
            true
        }
    } else {
        false
    };
    let plan = if effective_images {
        check_cancel(cancel)?;
        let images = factory()?;
        check_cancel(cancel)?;
        let mut effective_options = options.clone();
        effective_options.image_context = Some(images);
        prepare_translation(request, config, &effective_options)?
    } else {
        initial
    };
    if !options.force_retranslate
        && let Some(drafts) = cache.get(&plan.key)
    {
        check_cancel(cancel)?;
        return Ok(TranslationOutcome {
            result: result(&plan, drafts),
            from_cache: true,
            request_count: 0,
        });
    }
    let mut drafts = Vec::new();
    let mut request_count = 0;
    for (chunk, body) in plan.chunks.iter().zip(&plan.bodies) {
        check_cancel(cancel)?;
        let (response, attempts) = config
            .send_with_images(body, plan.images.as_deref(), transport, deadline, cancel)
            .await?;
        request_count += attempts;
        let decoded = config.decode(chunk, &response)?;
        drafts.extend(
            chunk
                .blocks
                .iter()
                .zip(decoded.translations)
                .map(|(block, text)| (block.block_id.clone(), text)),
        );
    }
    check_cancel(cancel)?;
    let translated = result(&plan, &drafts);
    cache.insert(plan.key, drafts);
    Ok(TranslationOutcome {
        result: translated,
        from_cache: false,
        request_count,
    })
}
