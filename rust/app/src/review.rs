//! Retrospective translation review and missing OCR candidate review state.
//! Human-reviewed proposals never mutate the document or project without explicit approval.
use crate::processing_job::ProcessingStamp;
use anyhow::{Context, Result, ensure};
use moxzk_document_spike::{DocumentPage, ReviewProposalEdit};
use moxzk_translation_spike::review::{OcrReviewResult, ReviewProposal};
use serde_json::{Value, json};

/// Retained active translation review proposals and staleness guard.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ActiveReview {
    /// Unique review token.
    pub token: u64,
    /// Stamp captured when the review job started.
    pub stamp: ProcessingStamp,
    /// Generated proposals.
    pub proposals: Vec<ReviewProposal>,
}

/// Retained active OCR review proposals and candidate regions.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ActiveOcrReview {
    /// Unique OCR review token.
    pub token: u64,
    /// Stamp captured when the OCR review job started.
    pub stamp: ProcessingStamp,
    /// Detected candidate boxes that do not overlap existing blocks.
    pub candidate_boxes: Vec<[i32; 4]>,
    /// Suggested readings and missing text proposals.
    pub outcome: OcrReviewResult,
}

/// UI controller state managing active proposals.
#[derive(Default)]
pub struct State {
    token_seed: u64,
    active_translation_review: Option<ActiveReview>,
    active_ocr_review: Option<ActiveOcrReview>,
}

impl State {
    /// Allocate a fresh review token.
    pub fn next_token(&mut self) -> u64 {
        self.token_seed = self.token_seed.wrapping_add(1);
        if self.token_seed == 0 {
            self.token_seed = 1;
        }
        self.token_seed
    }

    /// Set the active retrospective translation review proposals.
    pub fn set_translation_review(
        &mut self,
        stamp: ProcessingStamp,
        proposals: Vec<ReviewProposal>,
    ) -> u64 {
        let token = self.next_token();
        self.active_translation_review = Some(ActiveReview {
            token,
            stamp,
            proposals,
        });
        token
    }

    /// Set the active OCR review outcome.
    pub fn set_ocr_review(
        &mut self,
        stamp: ProcessingStamp,
        candidate_boxes: Vec<[i32; 4]>,
        outcome: OcrReviewResult,
    ) -> u64 {
        let token = self.next_token();
        self.active_ocr_review = Some(ActiveOcrReview {
            token,
            stamp,
            candidate_boxes,
            outcome,
        });
        token
    }

    /// Discard in-flight or accepted translation review proposals.
    pub fn clear_translation_review(&mut self) {
        self.active_translation_review = None;
    }

    /// Discard in-flight or accepted OCR review proposals.
    pub fn clear_ocr_review(&mut self) {
        self.active_ocr_review = None;
    }

    /// Apply approved retrospective review proposals to the document.
    /// Strictly rejects stale reviews if page or revision changed.
    pub fn apply_approved_proposals(
        &mut self,
        document: &mut DocumentPage,
        epoch: u64,
        value: &Value,
    ) -> Result<usize> {
        let active = self
            .active_translation_review
            .as_ref()
            .context("No active translation review")?;
        ensure!(
            value["token"].as_u64() == Some(active.token)
                && value["epoch"].as_u64() == Some(active.stamp.project_epoch)
                && value["revision"].as_u64() == Some(active.stamp.revision)
                && epoch == active.stamp.project_epoch
                && document.page().key == active.stamp.page_key
                && document.revision() == active.stamp.revision,
            "Translation review is stale"
        );
        let approved_ids: Vec<&str> = value["approved_ids"]
            .as_array()
            .context("approved_ids must be an array")?
            .iter()
            .filter_map(Value::as_str)
            .collect();

        let mut edits = Vec::new();
        for id in approved_ids {
            let Some(proposal) = active.proposals.iter().find(|p| p.block_id == id) else {
                continue;
            };
            edits.push(ReviewProposalEdit {
                block_id: proposal.block_id.clone(),
                expected_translation: proposal.original_translation.clone(),
                proposed_translation: proposal.proposed_translation.clone(),
            });
        }
        let applied = document.apply_review_proposals(&edits)?;
        self.active_translation_review = None;
        Ok(applied)
    }

    /// Convert current active state into UI JSON frame data.
    pub fn frame_data(&self) -> Value {
        let translation_review = self
            .active_translation_review
            .as_ref()
            .map(|r| {
                json!({
                    "token": r.token,
                    "proposals": r.proposals.iter().map(|p| {
                        json!({
                            "block_id": p.block_id,
                            "source": p.source,
                            "original_translation": p.original_translation,
                            "proposed_translation": p.proposed_translation,
                            "emotion": p.emotion,
                        })
                    }).collect::<Vec<_>>(),
                })
            })
            .unwrap_or(Value::Null);

        let ocr_review = self
            .active_ocr_review
            .as_ref()
            .map(|r| {
                json!({
                    "token": r.token,
                    "candidate_boxes": r.candidate_boxes,
                    "readings": r.outcome.readings,
                    "missing": r.outcome.missing.iter().map(|m| {
                        json!({
                            "text": m.text,
                            "box_xyxy": m.box_xyxy,
                        })
                    }).collect::<Vec<_>>(),
                    "warnings": r.outcome.warnings,
                })
            })
            .unwrap_or(Value::Null);

        json!({
            "translation_review": translation_review,
            "ocr_review": ocr_review,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn state_manages_tokens_and_clearing() {
        let mut state = State::default();
        let stamp = ProcessingStamp {
            project_epoch: 1,
            page_key: "page-1".into(),
            revision: 5,
        };
        let t1 = state.set_translation_review(stamp.clone(), vec![]);
        assert_eq!(t1, 1);
        assert!(state.active_translation_review.is_some());

        state.clear_translation_review();
        assert!(state.active_translation_review.is_none());
    }

    #[test]
    fn apply_proposals_rejects_stale_stamp() -> std::result::Result<(), Box<dyn std::error::Error>>
    {
        let mut state = State::default();
        let stamp = ProcessingStamp {
            project_epoch: 1,
            page_key: "page-1".into(),
            revision: 5,
        };
        let token = state.set_translation_review(stamp.clone(), vec![]);
        assert_eq!(token, 1);

        let temp_dir = tempfile::tempdir()?;
        let image = temp_dir.path().join("page.png");
        std::fs::write(&image, b"\x89PNG\r\n\x1a\nsource")?;
        let source_path = temp_dir.path().join("test.mxpr");
        moxzk_storage_spike::create_project_from_rasters(
            &source_path,
            &[image],
            "Japanese",
            "English",
            |_| Ok((100, 100)),
        )?;
        let mut doc = DocumentPage::open(&source_path, 0)?;

        let stale_action = json!({
            "token": token,
            "epoch": 2, // mismatch
            "revision": 5,
            "approved_ids": []
        });
        let err = state.apply_approved_proposals(&mut doc, 1, &stale_action);
        assert!(err.is_err());
        Ok(())
    }
}
