//! Retrospective translation review and missing OCR detection proposals.
//! Proposals are suggestions only; no project or document text is mutated without explicit approval.
use crate::{
    TextBlock, TranslationError, check_cancel, complete_json_content, providers::Provider,
    service::TranslationOptions, transport::TranslationTransport,
};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, HashSet},
    sync::atomic::AtomicBool,
};

fn normalized(text: &str) -> String {
    text.chars()
        .filter(|c| !c.is_whitespace())
        .collect::<String>()
        .to_lowercase()
}

/// A block eligible for retrospective review.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct ReviewBlock {
    /// Stable block identity.
    pub block_id: String,
    /// Original OCR source text.
    pub source: String,
    /// Current translation draft.
    pub translation: String,
    /// Generated translation from AI; absent if manual-only.
    pub story_generated_translation: Option<String>,
}

/// Whether a block is eligible for retrospective review.
/// Manually edited blocks are excluded to protect the user's manual translation.
pub fn is_eligible_for_review(block: &TextBlock) -> bool {
    if block.source.trim().is_empty() {
        return false;
    }
    match &block.story_generated_translation {
        Some(draft) => normalized(&block.translation) == normalized(draft),
        None => false,
    }
}

/// Request to review earlier translations on a single page using accumulated story context.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct ReviewRequest {
    /// Identifier for the page being reviewed.
    pub page_id: String,
    /// All text blocks on the page.
    pub blocks: Vec<TextBlock>,
    /// Accumulated source-backed story memory facts.
    pub story_memory: String,
    /// Context from nearby source pages.
    pub nearby_sources: String,
    /// Target language for translation.
    pub target_lang: String,
}

/// A suggested translation correction for an eligible text block.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct ReviewProposal {
    /// Stable block identifier.
    pub block_id: String,
    /// Original source text.
    pub source: String,
    /// Current translation before review.
    pub original_translation: String,
    /// Proposed corrected translation.
    pub proposed_translation: String,
    /// Optional emotion or tone label.
    pub emotion: Option<String>,
}

/// Proposed missing text with optional detected bounding box.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct MissingTextProposal {
    /// Recognized or proposed text.
    pub text: String,
    /// Retained detector coordinates in `[x1, y1, x2, y2]`; never AI-invented coordinates.
    pub box_xyxy: Option<[i32; 4]>,
}

/// Outcome of OCR review containing updated readings and unmatched/missing text proposals.
#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
pub struct OcrReviewResult {
    /// Suggested readings for existing block IDs.
    pub readings: BTreeMap<String, String>,
    /// Discovered text that does not correspond to an existing block.
    pub missing: Vec<MissingTextProposal>,
    /// Non-fatal diagnostic warnings.
    pub warnings: Vec<String>,
}

/// Check whether two bounding boxes overlap with intersection over smaller >= 0.5.
pub fn box_overlaps(a: [i32; 4], b: [i32; 4]) -> bool {
    let inter_w = (a[2].min(b[2]) - a[0].max(b[0])).max(0) as i64;
    let inter_h = (a[3].min(b[3]) - a[1].max(b[1])).max(0) as i64;
    let intersection = inter_w * inter_h;
    let area_a = (a[2] - a[0]).max(0) as i64 * (a[3] - a[1]).max(0) as i64;
    let area_b = (b[2] - b[0]).max(0) as i64 * (b[3] - b[1]).max(0) as i64;
    let smaller = area_a.min(area_b);
    smaller > 0 && (intersection as f64 / smaller as f64) >= 0.5
}

/// Filter candidate boxes from detection so none overlap existing boxes or earlier candidates.
pub fn filter_missing_candidates(candidates: &[[i32; 4]], existing: &[[i32; 4]]) -> Vec<[i32; 4]> {
    let mut filtered = Vec::new();
    for &box_rect in candidates {
        if box_rect[0] >= box_rect[2] || box_rect[1] >= box_rect[3] {
            continue;
        }
        let overlaps_existing = existing.iter().any(|&other| box_overlaps(box_rect, other));
        let overlaps_accepted = filtered.iter().any(|&other| box_overlaps(box_rect, other));
        if !overlaps_existing && !overlaps_accepted {
            filtered.push(box_rect);
        }
    }
    filtered
}

/// Build the structured prompt for reviewing earlier translations.
pub fn review_prompt(request: &ReviewRequest) -> Result<String, TranslationError> {
    let eligible: Vec<_> = request
        .blocks
        .iter()
        .filter(|b| is_eligible_for_review(b))
        .collect();
    if eligible.is_empty() {
        return Err(TranslationError::InvalidRequest);
    }
    let draft_items: Vec<_> = eligible
        .iter()
        .map(|b| {
            json!({
                "id": b.block_id,
                "source": b.source,
                "draft": b.translation,
            })
        })
        .collect();
    let draft_json =
        serde_json::to_string(&draft_items).map_err(|_| TranslationError::InvalidRequest)?;

    Ok(format!(
        "Review these earlier translations using the source-backed story evidence below. \
Keep a draft exactly unchanged when already correct. Correct wrong gender particles, \
pronouns, speaker/listener roles, negation, names or relationship facts only when source \
evidence supports the correction. Do not restyle or invent information. \
Uncertain evidence is not a confirmed identity. Return translations for requested blocks only.\n\
For Thai, a female particle in the draft is not evidence of a female speaker. \
If later source establishes that the same scene's speakers are men, correct ค่ะ/ครับ. \
If speaker gender remains unresolved, use natural neutral phrasing without gendered particles \
rather than retaining a guessed gender. Confirmed user story notes override these defaults.\n\
{}\n{}\nCurrent page draft (reference):\n{}\n\
Return JSON format: {{\"proposals\": [{{\"id\": \"block_id\", \"translation\": \"new translation\"}}]}}",
        request.story_memory, request.nearby_sources, draft_json
    ))
}

#[derive(Deserialize)]
struct RawProposal {
    id: String,
    translation: String,
    #[serde(default)]
    emotion: Option<String>,
}

#[derive(Deserialize)]
struct RawReviewEnvelope {
    #[serde(default)]
    proposals: Vec<RawProposal>,
}

/// Decode completed review response text into structured proposals.
/// Blocks that were manually edited or whose proposed translation matches the current draft are rejected.
pub fn decode_review_proposals(
    request: &ReviewRequest,
    response: &str,
) -> Result<Vec<ReviewProposal>, TranslationError> {
    let content = complete_json_content(response);
    let parsed: RawReviewEnvelope = serde_json::from_str(content)
        .or_else(|_| {
            let list: Vec<RawProposal> = serde_json::from_str(content)?;
            Ok::<RawReviewEnvelope, serde_json::Error>(RawReviewEnvelope { proposals: list })
        })
        .map_err(|_| TranslationError::InvalidResponse)?;

    let mut proposals = Vec::new();
    let mut seen_ids = HashSet::new();

    for raw in parsed.proposals {
        let block_id = raw.id.trim();
        if block_id.is_empty() || !seen_ids.insert(block_id.to_string()) {
            continue;
        }
        let Some(block) = request.blocks.iter().find(|b| b.block_id == block_id) else {
            continue;
        };
        // Strict safety rule: manually edited blocks can never be changed by retrospective review.
        if !is_eligible_for_review(block) {
            continue;
        }
        let proposed = raw.translation.trim();
        if proposed.is_empty() || normalized(proposed) == normalized(&block.translation) {
            continue;
        }
        proposals.push(ReviewProposal {
            block_id: block.block_id.clone(),
            source: block.source.clone(),
            original_translation: block.translation.clone(),
            proposed_translation: proposed.to_string(),
            emotion: raw.emotion,
        });
    }

    Ok(proposals)
}

#[derive(Deserialize)]
struct RawMissingItem {
    text: String,
    #[serde(default)]
    #[expect(
        dead_code,
        reason = "AI coordinates parsed only to safely discard hallucinated boxes"
    )]
    box_xyxy: Option<[i32; 4]>,
}

/// Decode OCR review response containing updated block readings and missing text.
/// AI-invented coordinates are discarded in favor of trusted detector candidate boxes.
pub fn decode_ocr_review(
    response: &str,
    candidate_boxes: &[[i32; 4]],
) -> Result<OcrReviewResult, TranslationError> {
    let content = complete_json_content(response);
    let value: Value =
        serde_json::from_str(content).map_err(|_| TranslationError::InvalidResponse)?;

    let mut result = OcrReviewResult::default();
    let mut candidate_idx = 0;

    if let Some(obj) = value.as_object() {
        for (key, val) in obj {
            if key == "unmatched" || key == "missing" {
                if let Some(arr) = val.as_array() {
                    for item in arr {
                        if let Some(s) = item.as_str() {
                            let text = s.trim();
                            if !text.is_empty() {
                                let assigned_box = if candidate_idx < candidate_boxes.len() {
                                    let b = candidate_boxes[candidate_idx];
                                    candidate_idx += 1;
                                    Some(b)
                                } else {
                                    None
                                };
                                result.missing.push(MissingTextProposal {
                                    text: text.to_string(),
                                    box_xyxy: assigned_box,
                                });
                            }
                        } else if let Ok(parsed) =
                            serde_json::from_value::<RawMissingItem>(item.clone())
                        {
                            let text = parsed.text.trim();
                            if !text.is_empty() {
                                let assigned_box = if candidate_idx < candidate_boxes.len() {
                                    let b = candidate_boxes[candidate_idx];
                                    candidate_idx += 1;
                                    Some(b)
                                } else {
                                    None
                                };
                                result.missing.push(MissingTextProposal {
                                    text: text.to_string(),
                                    box_xyxy: assigned_box,
                                });
                            }
                        }
                    }
                }
            } else if let Some(text) = val.as_str() {
                let clean = text.trim();
                if !clean.is_empty() {
                    result.readings.insert(key.clone(), clean.to_string());
                }
            }
        }
    }

    Ok(result)
}

fn review_request_body(
    request: &ReviewRequest,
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
    let tokens = options.num_predict.min(4096);
    let prompt = review_prompt(request)?;
    let mut shared = json!({
        "messages": [
            {"role": "system", "content": "Review earlier comic translations using story context. Return JSON proposals."},
            {"role": "user", "content": prompt}
        ],
        "format": "json"
    });
    if let Provider::Ollama(config) = provider {
        shared["model"] = json!(config.model);
        shared["stream"] = json!(false);
        shared["think"] = json!(false);
        shared["keep_alive"] = json!("5m");
        shared["options"] = json!({
            "temperature": 0.2,
            "num_ctx": options.num_ctx,
            "num_predict": tokens
        });
    }
    let body = provider.finish_body(shared, 0.2, tokens)?;
    let bytes = serde_json::to_vec(&body)
        .map_err(|_| TranslationError::InvalidRequest)?
        .len();
    if bytes > options.max_request_bytes.min(options.num_ctx as usize * 3) {
        return Err(TranslationError::InvalidRequest);
    }
    Ok(body)
}

/// Execute retrospective review request asynchronously via shared transport.
/// Returns proposals without mutating any project state.
pub async fn execute_review_async<'a>(
    request: &ReviewRequest,
    config: impl Into<Provider<'a>>,
    options: &TranslationOptions,
    transport: &TranslationTransport,
    cancel: &AtomicBool,
) -> Result<Vec<ReviewProposal>, TranslationError> {
    check_cancel(cancel)?;
    let provider = config.into();
    let body = review_request_body(request, provider, options)?;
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
    let text = provider.completed_text(&raw)?;
    check_cancel(cancel)?;
    decode_review_proposals(request, &text)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn eligibility_excludes_manual_and_empty_blocks() {
        let manual = TextBlock {
            block_id: "b1".into(),
            source: "Hello".into(),
            translation: "สวัสดีครับ (แก้ไข)".into(),
            story_generated_translation: Some("สวัสดี".into()),
        };
        assert!(!is_eligible_for_review(&manual));

        let untouched = TextBlock {
            block_id: "b2".into(),
            source: "Hello".into(),
            translation: "สวัสดี".into(),
            story_generated_translation: Some("สวัสดี".into()),
        };
        assert!(is_eligible_for_review(&untouched));

        let legacy_no_draft = TextBlock {
            block_id: "b3".into(),
            source: "Hello".into(),
            translation: "สวัสดี".into(),
            story_generated_translation: None,
        };
        assert!(!is_eligible_for_review(&legacy_no_draft));

        let empty_source = TextBlock {
            block_id: "b4".into(),
            source: "".into(),
            translation: "".into(),
            story_generated_translation: Some("".into()),
        };
        assert!(!is_eligible_for_review(&empty_source));
    }

    #[test]
    fn box_overlap_calculates_correctly() {
        let b1 = [10, 10, 60, 60]; // 50x50 = 2500
        let b2 = [10, 10, 60, 60]; // identical -> 100% overlap
        assert!(box_overlaps(b1, b2));

        let b3 = [10, 10, 40, 60]; // 30x50 = 1500; intersection = 1500 / 1500 = 100% of smaller
        assert!(box_overlaps(b1, b3));

        let b4 = [100, 100, 150, 150]; // disjoint -> 0%
        assert!(!box_overlaps(b1, b4));
    }

    #[test]
    fn filter_candidates_rejects_overlapping_existing_boxes() {
        let existing = vec![[10, 10, 60, 60], [70, 10, 120, 60]];
        let candidates = vec![
            [12, 12, 58, 58],       // overlaps existing[0]
            [700, 1200, 950, 1300], // distinct candidate 1
            [710, 1210, 940, 1290], // overlaps candidate 1
            [300, 400, 400, 500],   // distinct candidate 2
        ];
        let filtered = filter_missing_candidates(&candidates, &existing);
        assert_eq!(filtered.len(), 2);
        assert_eq!(filtered[0], [700, 1200, 950, 1300]);
        assert_eq!(filtered[1], [300, 400, 400, 500]);
    }

    #[test]
    fn decode_proposals_rejects_manual_modifications_and_unchanged_drafts()
    -> Result<(), Box<dyn std::error::Error>> {
        let request = ReviewRequest {
            page_id: "p1".into(),
            blocks: vec![
                TextBlock {
                    block_id: "b1".into(),
                    source: "Source 1".into(),
                    translation: "Initial 1".into(),
                    story_generated_translation: Some("Initial 1".into()),
                },
                TextBlock {
                    block_id: "b2".into(),
                    source: "Source 2".into(),
                    translation: "Manual Edit".into(),
                    story_generated_translation: Some("Initial 2".into()),
                },
                TextBlock {
                    block_id: "b3".into(),
                    source: "Source 3".into(),
                    translation: "Initial 3".into(),
                    story_generated_translation: Some("Initial 3".into()),
                },
            ],
            story_memory: "Facts".into(),
            nearby_sources: "Nearby".into(),
            target_lang: "Thai".into(),
        };

        let response = json!({
            "proposals": [
                {"id": "b1", "translation": "Corrected 1"},
                {"id": "b2", "translation": "Should Be Rejected"},
                {"id": "b3", "translation": "Initial 3"}, // unchanged draft
            ]
        })
        .to_string();

        let proposals = decode_review_proposals(&request, &response)?;
        assert_eq!(proposals.len(), 1);
        assert_eq!(proposals[0].block_id, "b1");
        assert_eq!(proposals[0].original_translation, "Initial 1");
        assert_eq!(proposals[0].proposed_translation, "Corrected 1");
        Ok(())
    }

    #[test]
    fn decode_ocr_review_associates_missing_text_with_detector_boxes()
    -> Result<(), Box<dyn std::error::Error>> {
        let candidates = vec![[700, 1200, 950, 1300]];
        let response = json!({
            "block_0": "read text 0",
            "unmatched": [
                {"text": "THRUST", "box_xyxy": [1, 2, 3, 4]}, // AI coords ignored
                "PLAP"
            ]
        })
        .to_string();

        let result = decode_ocr_review(&response, &candidates)?;
        assert_eq!(
            result.readings.get("block_0").map(String::as_str),
            Some("read text 0")
        );
        assert_eq!(result.missing.len(), 2);
        assert_eq!(result.missing[0].text, "THRUST");
        assert_eq!(result.missing[0].box_xyxy, Some([700, 1200, 950, 1300]));
        assert_eq!(result.missing[1].text, "PLAP");
        assert_eq!(result.missing[1].box_xyxy, None);
        Ok(())
    }
}
