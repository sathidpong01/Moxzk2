//! Pure source-backed story rebuild planning and checkpoint validation.
use crate::{
    TranslationError, check_cancel, complete_json_content,
    context::{ContextPage, StoryFact, StoryRecord, source_digest, story_memory},
    providers::Provider,
    service::TranslationOptions,
    transport::TranslationTransport,
};
use icu_casemap::CaseMapper;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{collections::HashSet, sync::atomic::AtomicBool};

fn extraction_schema() -> Value {
    json!({"type":"object","properties":{
        "facts":{"type":"array","items":{"type":"object","properties":{
            "page":{"type":"integer"},"statement":{"type":"string"},"quote":{"type":"string"}},
            "required":["page","statement","quote"],"additionalProperties":false}},
        "scene":{"type":"string"},"uncertain":{"type":"array","items":{"type":"string"}}},
        "required":["facts","scene","uncertain"],"additionalProperties":false})
}

fn checkpoint_body(
    group: &StoryGroup,
    target_lang: &str,
    notes: &str,
    provider: Provider<'_>,
    options: &TranslationOptions,
) -> Result<Value, TranslationError> {
    let tokens = options.num_predict.min(1600);
    let mut body = json!({"messages":[
        {"role":"system","content":"Return JSON with facts [{page, statement, quote}], scene (string), uncertain (string array)."},
        {"role":"user","content":extraction_prompt(group, target_lang, notes)?}],
        "format":extraction_schema()});
    if let Provider::Ollama(config) = provider {
        body["model"] = json!(config.model);
        body["stream"] = json!(false);
        body["think"] = json!(false);
        body["keep_alive"] = json!("5m");
        body["options"] = json!({"temperature":0.2,"num_ctx":options.num_ctx,"num_predict":tokens});
    }
    // Gemini and Custom retain their existing prompt-schema request policy.
    let body = provider.finish_body(body, 0.2, tokens)?;
    let bytes = serde_json::to_vec(&body)
        .map_err(|_| TranslationError::InvalidRequest)?
        .len();
    let budget = options.max_request_bytes.min(options.num_ctx as usize * 3);
    if bytes > budget {
        return Err(TranslationError::InvalidRequest);
    }
    Ok(body)
}

fn validate_extraction_options(
    target_lang: &str,
    options: &TranslationOptions,
) -> Result<(), TranslationError> {
    if !(2048..=65536).contains(&options.max_request_bytes)
        || !(512..=1_048_576).contains(&options.num_ctx)
        || !(1..=1_048_576).contains(&options.num_predict)
        || target_lang.trim().is_empty()
    {
        return Err(TranslationError::InvalidRequest);
    }
    Ok(())
}

/// Rebuild all source-backed observations on a caller-owned transport/runtime.
/// Images and translation-cache state are never inspected. The caller applies the complete
/// result only after checking its project revision and the shared cancellation token again.
pub async fn rebuild_story_memory_async<'a>(
    pages: &[ContextPage],
    target_lang: &str,
    notes: &str,
    config: impl Into<Provider<'a>>,
    options: &TranslationOptions,
    transport: &TranslationTransport,
    cancel: &AtomicBool,
) -> Result<StoryRebuildResult, TranslationError> {
    check_cancel(cancel)?;
    let provider = config.into();
    provider.endpoint()?;
    validate_extraction_options(target_lang, options)?;
    let plan = prepare_rebuild(pages)?;
    // Validate all request budgets before performing any provider I/O.
    let bodies = plan
        .groups()
        .iter()
        .map(|group| checkpoint_body(group, target_lang, notes, provider, options))
        .collect::<Result<Vec<_>, _>>()?;
    check_cancel(cancel)?;
    if bodies.is_empty() {
        return assemble_rebuild(&plan, &[]);
    }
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
    let mut responses = Vec::with_capacity(bodies.len());
    for (group, body) in plan.groups().iter().zip(&bodies) {
        responses.push(
            complete_checkpoint(group, body, provider, options, transport, deadline, cancel)
                .await?,
        );
    }
    check_cancel(cancel)?;
    let result = assemble_rebuild(&plan, &responses)?;
    check_cancel(cancel)?;
    Ok(result)
}

async fn complete_checkpoint(
    group: &StoryGroup,
    body: &Value,
    provider: Provider<'_>,
    options: &TranslationOptions,
    transport: &TranslationTransport,
    deadline: tokio::time::Instant,
    cancel: &AtomicBool,
) -> Result<String, TranslationError> {
    check_cancel(cancel)?;
    let mut attempt_body = body.clone();
    for attempt in 0..3 {
        check_cancel(cancel)?;
        let (raw, _) = provider
            .send(&attempt_body, transport, deadline, cancel)
            .await?;
        check_cancel(cancel)?;
        let decoded = provider.completed_text(&raw).and_then(|response| {
            decode_checkpoint(group, &response)?;
            Ok(response)
        });
        match decoded {
            Ok(response) => {
                return Ok(response);
            }
            Err(error)
                if attempt < 2
                    && matches!(
                        error,
                        TranslationError::InvalidResponse | TranslationError::OutputLimit
                    ) =>
            {
                // Retry malformed extraction, but never discard unverified facts on the final attempt.
                let mut retry = body.clone();
                let prompt = match provider {
                    Provider::Ollama(_) => &mut retry["messages"][1]["content"],
                    Provider::Gemini(_) => &mut retry["contents"][0]["parts"][0]["text"],
                    Provider::Custom(_) => &mut retry["messages"][1]["content"][0]["text"],
                };
                *prompt = json!(format!(
                    "{}\nYour response was rejected. Return the exact required JSON schema, supplied page numbers, and exact contiguous source quotes.",
                    prompt.as_str().ok_or(TranslationError::InvalidRequest)?
                ));
                match provider {
                    Provider::Ollama(_) => {
                        retry["options"]["temperature"] = json!(0.0);
                    }
                    Provider::Gemini(_) => {}
                    Provider::Custom(_) => {
                        retry["temperature"] = json!(0.0);
                    }
                }
                if serde_json::to_vec(&retry)
                    .map_err(|_| TranslationError::InvalidRequest)?
                    .len()
                    > options.max_request_bytes.min(options.num_ctx as usize * 3)
                {
                    return Err(TranslationError::InvalidRequest);
                }
                attempt_body = retry;
            }
            Err(error) => return Err(error),
        }
    }
    Err(TranslationError::InvalidResponse)
}

/// Extract one complete source checkpoint without consulting translation cache or images.
/// The caller guards project state and cancellation again before committing these records together.
pub async fn extract_story_checkpoint_async<'a>(
    group: &StoryGroup,
    target_lang: &str,
    notes: &str,
    config: impl Into<Provider<'a>>,
    options: &TranslationOptions,
    transport: &TranslationTransport,
    cancel: &AtomicBool,
) -> Result<Vec<(String, StoryRecord)>, TranslationError> {
    check_cancel(cancel)?;
    let provider = config.into();
    provider.endpoint()?;
    validate_extraction_options(target_lang, options)?;
    let body = checkpoint_body(group, target_lang, notes, provider, options)?;
    check_cancel(cancel)?;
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
    let response =
        complete_checkpoint(group, &body, provider, options, transport, deadline, cancel).await?;
    let records = decode_checkpoint(group, &response)?;
    check_cancel(cancel)?;
    Ok(records)
}

/// Number of meaningful source pages in each extraction checkpoint.
pub const CHECKPOINT_PAGES: usize = 4;

/// An immutable source-only checkpoint. Page numbers refer to original project order.
#[derive(Clone, Debug)]
pub struct StoryGroup {
    pages: Vec<SourcePage>,
}

#[derive(Clone, Debug, Serialize)]
struct SourcePage {
    #[serde(skip)]
    page_id: String,
    page: usize,
    source: String,
}

/// Complete rebuild snapshot; existing observations are ignored until replacement succeeds.
pub struct StoryRebuildPlan {
    pages: Vec<ContextPage>,
    groups: Vec<StoryGroup>,
}

impl StoryRebuildPlan {
    /// Ordered groups, including a final group of fewer than four meaningful pages.
    pub fn groups(&self) -> &[StoryGroup] {
        &self.groups
    }
}

/// Complete replacement, to be applied together after the caller's cancellation/revision checks.
pub struct StoryRebuildResult {
    /// Records in project order, keyed by stable page identity; absent pages must lose old records.
    pub records: Vec<(String, StoryRecord)>,
    /// Source-backed memory assembled using the existing native context policy.
    pub memory: String,
}

/// Prepare a full rebuild, skipping empty pages without renumbering later source evidence.
pub fn prepare_rebuild(pages: &[ContextPage]) -> Result<StoryRebuildPlan, TranslationError> {
    if pages.len() > 10_000 {
        return Err(TranslationError::InvalidRequest);
    }
    let mut ids = HashSet::new();
    let mut meaningful = Vec::new();
    for (index, page) in pages.iter().enumerate() {
        if page.page_id.trim().is_empty() || !ids.insert(page.page_id.as_str()) {
            return Err(TranslationError::InvalidRequest);
        }
        let source = page
            .blocks
            .iter()
            .map(|block| block.source.trim())
            .filter(|source| !source.is_empty())
            .collect::<Vec<_>>()
            .join("\n");
        if !source.is_empty() {
            meaningful.push(SourcePage {
                page_id: page.page_id.clone(),
                page: index + 1,
                source,
            });
        }
    }
    let mut groups = Vec::new();
    let mut pending = meaningful.into_iter();
    loop {
        let group: Vec<_> = pending.by_ref().take(CHECKPOINT_PAGES).collect();
        if group.is_empty() {
            break;
        }
        groups.push(StoryGroup { pages: group });
    }
    let mut pages = pages.to_vec();
    for page in &mut pages {
        page.story_facts = None;
    }
    Ok(StoryRebuildPlan { pages, groups })
}

/// Plan pending source checkpoints through the selected page, preserving project page numbers.
/// Ordinary updates wait for four pending pages; an explicit flush also includes the final tail.
pub fn prepare_incremental(
    pages: &[ContextPage],
    through_page_id: &str,
    flush: bool,
) -> Result<Vec<StoryGroup>, TranslationError> {
    let plan = prepare_rebuild(pages)?;
    let through = pages
        .iter()
        .position(|page| page.page_id == through_page_id)
        .ok_or(TranslationError::InvalidRequest)?;
    let pending = plan
        .groups
        .into_iter()
        .flat_map(|group| group.pages)
        .filter(|source| {
            source.page <= through + 1
                && pages[source.page - 1]
                    .story_facts
                    .as_ref()
                    .is_none_or(|record| {
                        record.version != 1 || record.digest != source_digest(&source.source)
                    })
        })
        .collect::<Vec<_>>();
    Ok(pending
        .chunks(CHECKPOINT_PAGES)
        .filter(|chunk| flush || chunk.len() == CHECKPOINT_PAGES)
        .map(|chunk| StoryGroup {
            pages: chunk.to_vec(),
        })
        .collect())
}

/// Retained Python extraction instructions; serialized input contains source text only.
pub fn extraction_prompt(
    group: &StoryGroup,
    target_lang: &str,
    notes: &str,
) -> Result<String, TranslationError> {
    if target_lang.trim().is_empty() {
        return Err(TranslationError::InvalidRequest);
    }
    let mut prompt = format!(
        "Extract evidence for future comic translation in {target_lang}. Return exactly one JSON object, no markdown.\n\
Use EXACTLY these keys and shapes: {{\"facts\":[{{\"page\":1,\"statement\":\"fact in the target language\",\"quote\":\"exact SOURCE words\"}}],\"scene\":\"brief scene in the target language\",\"uncertain\":[\"unresolved reference\"]}}. \
Do not output characters, relationships, evidence, source, or fact as alternative keys. \
Use ONLY the supplied SOURCE words as evidence, never infer gender from a translated particle. \
Each fact must cite its page number and an exact nonempty SOURCE quote supporting it. \
Quotes must be contiguous excerpts: do not join distant sentences or insert ellipses, \
and do not correct OCR characters inside a quote (1 is not I). \
Keep names (including uncertain OCR spellings), explicit gender, ages, jobs, ownership, \
relationship status, durations, dates and reasons. Attribute speakers only when the words \
identify them; otherwise put the uncertainty in uncertain. Do not resolve an unclear alias or diagnose personality. \
If a quote only says I/he/she and does not identify that person's name, use 'unidentified speaker/person' in the statement, not a guessed character name. \
Ignore cover credits, ratings, isolated sound effects and noise. \
Do not invent facts to fill the schema: facts may be empty. At most 12 short facts. \
scene is a brief current-scene description; uncertain lists unresolved references. \
Do not retell every action. Preserve 3 years separately from 3 months, and personal \
property separately from shared property. Later explicit source evidence overrides earlier guesses.\n"
    );
    if !notes.is_empty() {
        prompt.push_str("User story notes: ");
        prompt.push_str(notes);
        prompt.push('\n');
    }
    prompt.push_str(
        &serde_json::to_string(&group.pages).map_err(|_| TranslationError::InvalidRequest)?,
    );
    Ok(prompt)
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Extraction {
    facts: Vec<ExtractedFact>,
    scene: String,
    uncertain: Vec<String>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct ExtractedFact {
    page: usize,
    statement: String,
    quote: String,
}

fn normalized(text: &str) -> String {
    let compact: String = text
        .chars()
        .filter(|character| !character.is_whitespace())
        .collect();
    CaseMapper::new().fold_string(&compact).into_owned()
}

/// Validate a persisted checkpoint against its current newline-joined source text before application.
pub fn validate_record(record: &StoryRecord, source: &str) -> Result<(), TranslationError> {
    if record.version != 1
        || record.digest != source_digest(source)
        || record.facts.len() > 12
        || record.scene.chars().count() > 1000
        || record.uncertain.len() > 12
        || record
            .uncertain
            .iter()
            .any(|item| item.chars().count() > 300)
    {
        return Err(TranslationError::InvalidResponse);
    }
    let evidence = normalized(source);
    if record.facts.iter().any(|fact| {
        fact.statement.trim().is_empty()
            || fact.statement.chars().count() > 500
            || fact.quote.trim().is_empty()
            || !evidence.contains(&normalized(&fact.quote))
    }) {
        return Err(TranslationError::InvalidResponse);
    }
    Ok(())
}

/// Decode completed response text, rejecting the whole checkpoint if any evidence is invalid.
/// Provider envelopes, cancellation, and request budgets belong to the task transport caller.
pub fn decode_checkpoint(
    group: &StoryGroup,
    response: &str,
) -> Result<Vec<(String, StoryRecord)>, TranslationError> {
    let extraction: Extraction = serde_json::from_str(complete_json_content(response))
        .map_err(|_| TranslationError::InvalidResponse)?;
    if extraction.facts.len() > 12
        || extraction.scene.chars().count() > 1000
        || extraction.uncertain.len() > 12
        || extraction
            .uncertain
            .iter()
            .any(|item| item.chars().count() > 300)
    {
        return Err(TranslationError::InvalidResponse);
    }
    let mut records: Vec<_> = group
        .pages
        .iter()
        .map(|page| {
            (
                page.page_id.clone(),
                StoryRecord {
                    version: 1,
                    digest: source_digest(&page.source),
                    facts: Vec::new(),
                    scene: String::new(),
                    uncertain: Vec::new(),
                },
            )
        })
        .collect();
    for fact in extraction.facts {
        let index = group
            .pages
            .iter()
            .position(|page| page.page == fact.page)
            .ok_or(TranslationError::InvalidResponse)?;
        if fact.quote.trim().is_empty()
            || fact.statement.trim().is_empty()
            || fact.statement.chars().count() > 500
            || !normalized(&group.pages[index].source).contains(&normalized(&fact.quote))
        {
            return Err(TranslationError::InvalidResponse);
        }
        records[index].1.facts.push(StoryFact {
            statement: fact.statement.trim().into(),
            quote: fact.quote.trim().into(),
        });
    }
    let (_, last) = records.last_mut().ok_or(TranslationError::InvalidRequest)?;
    last.scene = extraction.scene;
    last.uncertain = extraction.uncertain;
    Ok(records)
}

/// Assemble only a complete successful rebuild. Neither the plan nor original pages are mutated.
pub fn assemble_rebuild(
    plan: &StoryRebuildPlan,
    responses: &[String],
) -> Result<StoryRebuildResult, TranslationError> {
    if responses.len() != plan.groups.len() {
        return Err(TranslationError::InvalidResponse);
    }
    let records = plan
        .groups
        .iter()
        .zip(responses)
        .map(|(group, response)| decode_checkpoint(group, response))
        .collect::<Result<Vec<_>, _>>()?
        .into_iter()
        .flatten()
        .collect::<Vec<_>>();
    let mut pages = plan.pages.clone();
    let mut next_record = records.iter().peekable();
    for page in &mut pages {
        if let Some((page_id, record)) = next_record.peek()
            && page_id == &page.page_id
        {
            page.story_facts = Some(record.clone());
            next_record.next();
        }
    }
    Ok(StoryRebuildResult {
        memory: story_memory(&pages),
        records,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::context::ContextBlock;
    use crate::{
        HostMode, OllamaConfig,
        providers::{CustomConfig, GeminiConfig},
    };
    use serde_json::json;
    use std::{
        io::{Read, Write},
        net::TcpListener,
        sync::{Arc, atomic::Ordering},
        thread,
        time::Duration,
    };

    type FixtureWorker = thread::JoinHandle<std::io::Result<Vec<Value>>>;

    fn server(
        replies: Vec<Option<String>>,
    ) -> std::io::Result<(String, FixtureWorker, Arc<AtomicBool>)> {
        let listener = TcpListener::bind("127.0.0.1:0")?;
        listener.set_nonblocking(true)?;
        let host = format!("http://{}", listener.local_addr()?);
        let started = Arc::new(AtomicBool::new(false));
        let observed = started.clone();
        let worker = thread::spawn(move || {
            let mut requests = Vec::new();
            for reply in replies {
                let accept_deadline = std::time::Instant::now() + Duration::from_secs(3);
                let (mut stream, _) = loop {
                    match listener.accept() {
                        Ok(connection) => break connection,
                        Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                            if std::time::Instant::now() >= accept_deadline {
                                return Err(std::io::Error::other(
                                    "fixture received no request before accept deadline",
                                ));
                            }
                            thread::sleep(Duration::from_millis(5));
                        }
                        Err(error) => return Err(error),
                    }
                };
                stream.set_nonblocking(false)?;
                stream.set_read_timeout(Some(Duration::from_secs(3)))?;
                let mut request = Vec::new();
                let mut buffer = [0; 4096];
                let header_end = loop {
                    let read = stream.read(&mut buffer)?;
                    if read == 0 {
                        return Err(std::io::Error::other("request closed before headers"));
                    }
                    request.extend_from_slice(&buffer[..read]);
                    if let Some(end) = request.windows(4).position(|bytes| bytes == b"\r\n\r\n") {
                        break end + 4;
                    }
                };
                let headers = String::from_utf8_lossy(&request[..header_end]);
                let length = headers
                    .lines()
                    .find_map(|line| {
                        let (key, value) = line.split_once(':')?;
                        if key.eq_ignore_ascii_case("content-length") {
                            value.trim().parse::<usize>().ok()
                        } else {
                            None
                        }
                    })
                    .ok_or_else(|| std::io::Error::other("missing request length"))?;
                while request.len() < header_end + length {
                    let read = stream.read(&mut buffer)?;
                    if read == 0 {
                        return Err(std::io::Error::other("request body incomplete"));
                    }
                    request.extend_from_slice(&buffer[..read]);
                }
                requests.push(serde_json::from_slice(
                    &request[header_end..header_end + length],
                )?);
                observed.store(true, Ordering::Release);
                if let Some(reply) = reply {
                    write!(
                        stream,
                        "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
                        reply.len(),
                        reply
                    )?;
                } else if stream.read(&mut buffer)? != 0 {
                    return Err(std::io::Error::other("cancelled socket remained open"));
                }
            }
            Ok(requests)
        });
        Ok((host, worker, started))
    }

    fn ollama(host: String) -> OllamaConfig {
        OllamaConfig {
            mode: HostMode::Remote,
            host,
            model: "fixture".into(),
            api_key: None,
            timeout_seconds: 3,
        }
    }

    fn options() -> TranslationOptions {
        TranslationOptions {
            start_local_service: false,
            ..TranslationOptions::default()
        }
    }

    fn envelope(text: &str) -> String {
        json!({"done":true,"done_reason":"stop","message":{"content":text}}).to_string()
    }

    #[tokio::test(flavor = "current_thread")]
    async fn loopback_rebuild_sends_source_only_schema_groups_and_tail()
    -> Result<(), Box<dyn std::error::Error>> {
        let (host, worker, _) = server(vec![
            Some(envelope(&response(1, "Source 1"))),
            Some(envelope(&response(5, "Source 5"))),
        ])?;
        let pages: Vec<_> = (1..=5)
            .map(|number| page(&number.to_string(), &format!("Source {number}")))
            .collect();
        let transport = TranslationTransport::new(1)?;
        let result = rebuild_story_memory_async(
            &pages,
            "Thai",
            "owner note",
            &ollama(host),
            &options(),
            &transport,
            &AtomicBool::new(false),
        )
        .await?;
        assert_eq!(result.records.len(), 5);
        let requests = worker
            .join()
            .map_err(|_| std::io::Error::other("fixture thread failed"))??;
        assert_eq!(requests.len(), 2);
        assert_eq!(
            requests[0]["format"]["required"],
            json!(["facts", "scene", "uncertain"])
        );
        assert_eq!(requests[0]["options"]["num_predict"], 1600);
        assert_eq!(requests[0]["think"], false);
        assert!(!requests[0].to_string().contains("PRIVATE DRAFT"));
        assert!(!requests[0].to_string().contains("images"));
        Ok(())
    }

    #[tokio::test(flavor = "current_thread")]
    async fn loopback_retries_three_times_but_never_discards_unverified_final_facts()
    -> Result<(), Box<dyn std::error::Error>> {
        let invalid = envelope(&response(5, "invented"));
        let (host, worker, _) = server(vec![
            Some(envelope(&response(1, "Source 1"))),
            Some(invalid.clone()),
            Some(invalid.clone()),
            Some(invalid),
        ])?;
        let pages: Vec<_> = (1..=5)
            .map(|number| page(&number.to_string(), &format!("Source {number}")))
            .collect();
        let result = rebuild_story_memory_async(
            &pages,
            "Thai",
            "",
            &ollama(host),
            &options(),
            &TranslationTransport::new(1)?,
            &AtomicBool::new(false),
        )
        .await;
        assert!(matches!(result, Err(TranslationError::InvalidResponse)));
        let requests = worker
            .join()
            .map_err(|_| std::io::Error::other("fixture thread failed"))??;
        assert_eq!(requests.len(), 4);
        assert_eq!(requests[3]["options"]["temperature"], 0.0);
        assert!(pages.iter().all(|page| page.story_facts.is_none()));
        Ok(())
    }

    #[tokio::test(flavor = "current_thread")]
    async fn loopback_cancel_closes_socket_and_returns_no_rebuild()
    -> Result<(), Box<dyn std::error::Error>> {
        let (host, worker, started) = server(vec![None])?;
        let cancel = Arc::new(AtomicBool::new(false));
        let pages = [page("p", "Source 1")];
        let transport = TranslationTransport::new(1)?;
        let config = ollama(host);
        let options = options();
        let (result, request_started) = tokio::join!(
            rebuild_story_memory_async(&pages, "Thai", "", &config, &options, &transport, &cancel),
            async {
                let deadline = tokio::time::Instant::now() + Duration::from_secs(2);
                while !started.load(Ordering::Acquire) && tokio::time::Instant::now() < deadline {
                    tokio::time::sleep(Duration::from_millis(5)).await;
                }
                cancel.store(true, Ordering::Release);
                started.load(Ordering::Acquire)
            }
        );
        // Let the HTTP connection driver close the cancelled socket while waiting for the fixture.
        tokio::task::spawn_blocking(move || worker.join())
            .await?
            .map_err(|_| std::io::Error::other("fixture thread failed"))??;
        assert!(
            request_started,
            "fixture request did not start before readiness deadline"
        );
        assert!(matches!(result, Err(TranslationError::Cancelled)));
        Ok(())
    }

    #[test]
    fn task_envelopes_preserve_block_truncation_tools_and_thought_controls()
    -> Result<(), TranslationError> {
        let config = GeminiConfig {
            model: "gemini-2.5-flash".into(),
            api_key: "fixture".into(),
            timeout_seconds: 3,
            loopback_origin: None,
        };
        let provider = Provider::Gemini(&config);
        let text = response(1, "source");
        let raw = json!({"candidates":[{"finishReason":"STOP","content":{"parts":[{"thought":true,"text":"hidden reasoning"},{"text":text}]}}]}).to_string();
        assert_eq!(provider.completed_text(&raw)?, text);
        for raw in [
            json!({"promptFeedback":{"blockReason":"SAFETY"}}),
            json!({"candidates":[{"finishReason":"MAX_TOKENS"}]}),
            json!({"candidates":[{"finishReason":"STOP","content":{"parts":[{"functionCall":{"name":"tool"}}]}}]}),
        ] {
            assert!(provider.completed_text(&raw.to_string()).is_err());
        }
        let custom = CustomConfig {
            api_url: "http://127.0.0.1:1/v1".into(),
            model: "fixture".into(),
            api_key: "fixture".into(),
            timeout_seconds: 3,
        };
        for message in [
            json!({"content":text,"tool_calls":[]}),
            json!({"content":text,"refusal":"blocked"}),
            json!({"content":text,"function_call":{}}),
        ] {
            assert!(
                Provider::Custom(&custom)
                    .completed_text(
                        &json!({"choices":[{"finish_reason":"stop","message":message}]})
                            .to_string()
                    )
                    .is_err()
            );
        }
        let config = ollama("http://127.0.0.1:1".into());
        assert!(
            Provider::Ollama(&config)
                .completed_text(&json!({"done":false,"message":{"content":text}}).to_string())
                .is_err()
        );
        Ok(())
    }

    fn page(id: &str, source: &str) -> ContextPage {
        ContextPage {
            page_id: id.into(),
            blocks: vec![ContextBlock {
                source: source.into(),
                translation: "PRIVATE DRAFT ค่ะ".into(),
                text_class: String::new(),
            }],
            story_facts: None,
        }
    }

    fn response(number: usize, quote: &str) -> String {
        json!({"facts":[{"page":number,"statement":"observation","quote":quote}],"scene":"current","uncertain":[]}).to_string()
    }

    #[test]
    fn incremental_waits_for_four_pending_sources_and_flushes_only_selected_prefix()
    -> Result<(), TranslationError> {
        let pages = vec![
            page("cover", " "),
            page("a", " A "),
            page("b", "B"),
            page("c", "C"),
            page("d", "D"),
            page("e", "E"),
        ];
        assert!(prepare_incremental(&pages, "c", false)?.is_empty());
        let groups = prepare_incremental(&pages, "d", false)?;
        assert_eq!(groups.len(), 1);
        assert_eq!(
            groups[0].pages.iter().map(|p| p.page).collect::<Vec<_>>(),
            [2, 3, 4, 5]
        );
        assert_eq!(groups[0].pages[0].source, "A");
        let flush = prepare_incremental(&pages, "e", true)?;
        assert_eq!(
            flush.iter().map(|g| g.pages.len()).collect::<Vec<_>>(),
            [4, 1]
        );
        assert_eq!(prepare_incremental(&pages, "e", false)?.len(), 1);
        let prefix = prepare_incremental(&pages, "b", true)?;
        assert_eq!(
            prefix[0].pages.iter().map(|p| p.page).collect::<Vec<_>>(),
            [2, 3]
        );
        assert!(prepare_incremental(&pages, "cover", true)?.is_empty());
        Ok(())
    }

    #[test]
    fn incremental_skips_current_digests_and_retries_edited_or_old_version_sources()
    -> Result<(), TranslationError> {
        let mut pages = vec![
            page("a", "A"),
            page("b", "B"),
            page("c", "C"),
            page("d", "D"),
        ];
        let plan = prepare_incremental(&pages, "d", false)?;
        let records = decode_checkpoint(&plan[0], r#"{"facts":[],"scene":"","uncertain":[]}"#)?;
        assert_eq!(records.len(), 4);
        for (page, (_, record)) in pages.iter_mut().zip(records) {
            page.story_facts = Some(record);
        }
        assert!(prepare_incremental(&pages, "d", true)?.is_empty());
        pages[0].blocks[0].translation = "Changed private translation only".into();
        assert!(prepare_incremental(&pages, "d", true)?.is_empty());
        pages[0].blocks[0].source = "Changed A".into();
        pages[1]
            .story_facts
            .as_mut()
            .ok_or(TranslationError::InvalidRequest)?
            .version = 2;
        pages[2]
            .story_facts
            .as_mut()
            .ok_or(TranslationError::InvalidRequest)?
            .digest = "stale".into();
        assert!(prepare_incremental(&pages, "d", false)?.is_empty());
        let pending = prepare_incremental(&pages, "d", true)?;
        assert_eq!(
            pending[0]
                .pages
                .iter()
                .map(|p| p.page_id.as_str())
                .collect::<Vec<_>>(),
            ["a", "b", "c"]
        );
        assert_eq!(
            pages[3]
                .story_facts
                .as_ref()
                .ok_or(TranslationError::InvalidRequest)?
                .digest,
            source_digest("D")
        );
        Ok(())
    }

    #[test]
    fn incremental_rejects_invalid_identities_and_project_bounds() {
        assert!(prepare_incremental(&[], "missing", true).is_err());
        assert!(prepare_incremental(&[page("a", "A")], "missing", false).is_err());
        assert!(prepare_incremental(&[page("a", "A"), page("a", "B")], "a", true).is_err());
        assert!(prepare_incremental(&[page(" ", "A")], " ", true).is_err());
        assert!(prepare_incremental(&vec![page("a", "A"); 10_001], "a", true).is_err());
    }

    #[tokio::test(flavor = "current_thread")]
    async fn loopback_incremental_retries_and_marks_empty_results_without_cache_or_images()
    -> Result<(), Box<dyn std::error::Error>> {
        let empty = r#"{"facts":[],"scene":"","uncertain":[]}"#;
        let (host, worker, _) = server(vec![
            Some(envelope("invalid")),
            Some(envelope(empty)),
            Some(envelope(empty)),
        ])?;
        let pages = vec![
            page("cover", ""),
            page("a", "A"),
            page("b", "B"),
            page("c", "C"),
            page("d", "D"),
        ];
        let groups = prepare_incremental(&pages, "d", false)?;
        let mut options = options();
        options.image_input_enabled = true;
        options.image_context = Some(Arc::new(crate::image_context::ImageContext::new(
            vec![0xff, 0xd8, 0xff, 0xd9],
            None,
            "PRIVATE IMAGE LAYOUT".into(),
        )?));
        options.selected_ids = Some(vec!["ignored".into()]);
        options.context.story_notes = "IGNORED OPTION CONTEXT".into();
        let transport = TranslationTransport::new(1)?;
        let config = ollama(host);
        for _ in 0..2 {
            let records = extract_story_checkpoint_async(
                &groups[0],
                "Thai",
                "explicit note",
                &config,
                &options,
                &transport,
                &AtomicBool::new(false),
            )
            .await?;
            assert_eq!(records.len(), 4);
            for ((id, record), page) in records.iter().zip(&pages[1..]) {
                assert_eq!(id, &page.page_id);
                assert_eq!(record.digest, source_digest(&page.blocks[0].source));
                assert_eq!(record.version, 1);
                assert!(
                    record.facts.is_empty()
                        && record.scene.is_empty()
                        && record.uncertain.is_empty()
                );
            }
        }
        let requests = worker
            .join()
            .map_err(|_| std::io::Error::other("fixture thread failed"))??;
        assert_eq!(requests.len(), 3);
        assert_eq!(requests[1]["options"]["temperature"], 0.0);
        for body in requests {
            let text = body.to_string();
            assert!(
                body["messages"][1]["content"]
                    .as_str()
                    .is_some_and(
                        |prompt| prompt.contains("explicit note") && prompt.contains(r#""page":2"#)
                    )
            );
            assert!(
                !text.contains("images") && !text.contains("PRIVATE") && !text.contains("IGNORED")
            );
        }
        assert!(pages.iter().all(|p| p.story_facts.is_none()));
        Ok(())
    }

    #[tokio::test(flavor = "current_thread")]
    async fn incremental_precancel_and_budget_fail_before_provider_io()
    -> Result<(), Box<dyn std::error::Error>> {
        let listener = TcpListener::bind("127.0.0.1:0")?;
        listener.set_nonblocking(true)?;
        let config = ollama(format!("http://{}", listener.local_addr()?));
        let groups = prepare_incremental(&[page("a", "A")], "a", true)?;
        let transport = TranslationTransport::new(1)?;
        let mut options = options();
        let result = extract_story_checkpoint_async(
            &groups[0],
            "Thai",
            "",
            &config,
            &options,
            &transport,
            &AtomicBool::new(true),
        )
        .await;
        assert!(matches!(result, Err(TranslationError::Cancelled)));
        options.max_request_bytes = 2048;
        let result = extract_story_checkpoint_async(
            &groups[0],
            "Thai",
            &"large".repeat(2000),
            &config,
            &options,
            &transport,
            &AtomicBool::new(false),
        )
        .await;
        assert!(matches!(result, Err(TranslationError::InvalidRequest)));
        options.max_request_bytes = 65537;
        let result = extract_story_checkpoint_async(
            &groups[0],
            "Thai",
            "",
            &config,
            &options,
            &transport,
            &AtomicBool::new(false),
        )
        .await;
        assert!(matches!(result, Err(TranslationError::InvalidRequest)));
        assert!(
            matches!(listener.accept(), Err(error) if error.kind() == std::io::ErrorKind::WouldBlock)
        );
        Ok(())
    }

    #[test]
    fn rebuild_keeps_page_numbers_and_partial_tail_without_translation_evidence()
    -> Result<(), TranslationError> {
        let pages = vec![
            page("empty", " "),
            page("a", " Source 1 "),
            page("b", "Source 2"),
            page("c", "Source 3"),
            page("d", "Source 4"),
            page("e", "Source 5"),
        ];
        let plan = prepare_rebuild(&pages)?;
        assert_eq!(
            plan.groups()
                .iter()
                .map(|group| group.pages.len())
                .collect::<Vec<_>>(),
            [4, 1]
        );
        let prompt = extraction_prompt(&plan.groups()[0], "Thai", "confirmed note")?;
        assert!(prompt.contains("\"page\":2"));
        assert!(!prompt.contains("PRIVATE DRAFT"));
        assert!(!prompt.contains("page_id"));
        let result = assemble_rebuild(&plan, &[response(2, "Source 1"), response(6, "Source 5")])?;
        assert_eq!(result.records.len(), 5);
        assert_eq!(result.records[0].1.digest, source_digest("Source 1"));
        assert!(result.records[0].1.scene.is_empty());
        assert_eq!(result.records[3].1.scene, "current");
        assert!(
            result
                .memory
                .contains("[Page 6] observation | Source: Source 5")
        );
        let provider_memory = crate::context::memory_context(&result.memory, &[], 6000);
        assert!(provider_memory.contains("[Page 6] Source: Source 5"));
        assert!(
            !provider_memory
                .lines()
                .filter(|line| line.starts_with("[Page "))
                .any(|line| line.contains("observation"))
        );
        assert!(pages.iter().all(|page| page.story_facts.is_none()));
        Ok(())
    }

    #[test]
    fn invalid_evidence_or_later_group_failure_never_returns_partial_rebuild()
    -> Result<(), TranslationError> {
        let pages: Vec<_> = (1..=5)
            .map(|number| page(&number.to_string(), &format!("Source {number}")))
            .collect();
        let plan = prepare_rebuild(&pages)?;
        for invalid in [
            response(5, "invented"),
            response(1, "Source 1"),
            "{\"facts\":[],\"scene\":\"\",\"uncertain\":[],\"extra\":true}".into(),
        ] {
            assert!(assemble_rebuild(&plan, &[response(1, "Source 1"), invalid]).is_err());
        }
        assert!(assemble_rebuild(&plan, &[response(1, "Source 1")]).is_err());
        Ok(())
    }

    #[test]
    fn quote_validation_matches_python_casefold_whitespace_and_contiguous_evidence()
    -> Result<(), TranslationError> {
        let plan = prepare_rebuild(&[page("p", "Straße 1\nTHREE YEARS")])?;
        assert!(
            decode_checkpoint(&plan.groups()[0], &response(1, "STRASSE 1 three years")).is_ok()
        );
        for quote in ["Straße I", "Straße ... YEARS", "Straße YEARS", " "] {
            assert!(decode_checkpoint(&plan.groups()[0], &response(1, quote)).is_err());
        }
        Ok(())
    }

    #[test]
    fn schemas_reject_wrong_types_excess_counts_and_character_bounds()
    -> Result<(), TranslationError> {
        let plan = prepare_rebuild(&[page("p", "source")])?;
        let group = &plan.groups()[0];
        let base = json!({"facts":[],"scene":"","uncertain":[]});
        let mut cases = Vec::new();
        for (key, value) in [
            ("scene", json!("ก".repeat(1001))),
            ("uncertain", json!(["x".repeat(301)])),
            ("uncertain", json!(vec![""; 13])),
            (
                "facts",
                json!(vec![json!({"page":1,"statement":"s","quote":"source"}); 13]),
            ),
            (
                "facts",
                json!([{"page":true,"statement":"s","quote":"source"}]),
            ),
            (
                "facts",
                json!([{"page":1,"statement":"x".repeat(501),"quote":"source"}]),
            ),
        ] {
            let mut invalid = base.clone();
            invalid[key] = value;
            cases.push(invalid.to_string());
        }
        for invalid in cases {
            assert!(decode_checkpoint(group, &invalid).is_err());
        }
        assert!(decode_checkpoint(group, "{\"facts\":[],\"scene\":\"\",\"uncertain\":[]}").is_ok());
        Ok(())
    }

    #[test]
    fn empty_rebuild_clears_stale_records_and_duplicate_ids_are_rejected()
    -> Result<(), TranslationError> {
        let mut empty = page("empty", " ");
        empty.story_facts = Some(StoryRecord {
            version: 1,
            digest: String::new(),
            facts: vec![],
            scene: "old".into(),
            uncertain: vec![],
        });
        let plan = prepare_rebuild(&[empty.clone()])?;
        let result = assemble_rebuild(&plan, &[])?;
        assert!(result.records.is_empty() && result.memory.is_empty());
        assert_eq!(
            empty
                .story_facts
                .as_ref()
                .map(|record| record.scene.as_str()),
            Some("old")
        );
        assert!(prepare_rebuild(&[page("same", "a"), page("same", "b")]).is_err());
        assert!(prepare_rebuild(&[page(" ", "source")]).is_err());
        Ok(())
    }

    #[test]
    fn scene_only_checkpoint_is_retained_and_complete_json_is_required()
    -> Result<(), TranslationError> {
        let plan = prepare_rebuild(&[page("a", "first"), page("empty", ""), page("b", "last")])?;
        let response =
            json!({"facts":[],"scene":"ก".repeat(1000),"uncertain":["x".repeat(300)]}).to_string();
        let result = assemble_rebuild(&plan, std::slice::from_ref(&response))?;
        assert_eq!(result.records.len(), 2);
        assert!(result.records[0].1.scene.is_empty());
        assert_eq!(result.records[1].0, "b");
        assert_eq!(result.records[1].1.scene.chars().count(), 1000);
        assert!(result.memory.contains("Current scene:"));
        assert!(decode_checkpoint(&plan.groups()[0], &format!("```json\n{response}\n```")).is_ok());
        assert!(decode_checkpoint(&plan.groups()[0], &format!("```\n{response}\n```")).is_ok());
        for invalid in [
            format!("```json\n{response}\n```\nextra"),
            format!("{response} trailing"),
            "{\"facts\":[],\"scene\":\"missing uncertainty\"}".into(),
            "{\"facts\":[],\"facts\":[],\"scene\":\"\",\"uncertain\":[]}".into(),
        ] {
            assert!(decode_checkpoint(&plan.groups()[0], &invalid).is_err());
        }
        Ok(())
    }
}
