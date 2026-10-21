//! Session baselines and stale-safe review of explicitly requested correction guidelines.
use crate::{
    App, ProcessingJob, ProcessingStamp, ProcessingTargets, page_language, translation_context,
    translation_job,
};
use anyhow::{Context, Result, ensure};
use moxzk_document_spike::{CorrectionTarget, DocumentPage, StoryContext};
use moxzk_qt_text_spike::page::{ProjectRaster, render_project_page};
use moxzk_translation_spike::{
    TextBlock,
    context::{CorrectionSuggestion, accept_correction, build_context},
    correction::CorrectionRequest,
    service::TranslationOptions,
};
use serde::Serialize;
use serde_json::{Value, json};
use std::collections::BTreeMap;

#[derive(Default)]
pub(super) struct State {
    baselines: BTreeMap<(u64, String, String), (String, String)>,
    review: Option<Review>,
    next_token: u64,
}

pub(super) struct Capture {
    target: CorrectionTarget,
    before: String,
    after: String,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
struct Target {
    page_key: String,
    object_id: String,
    block_index: usize,
    source: String,
    before: String,
    after: String,
}

pub(super) struct Job {
    stamp: ProcessingStamp,
    target: Target,
    story: StoryContext,
}

struct Review {
    token: u64,
    job: Job,
    suggestion: CorrectionSuggestion,
}

impl Review {
    fn accept(
        &self,
        document: &mut DocumentPage,
        epoch: u64,
        current: &Target,
        value: &Value,
    ) -> Result<()> {
        ensure!(
            value["token"].as_u64() == Some(self.token)
                && value["epoch"].as_u64() == Some(self.job.stamp.project_epoch)
                && value["revision"].as_u64() == Some(self.job.stamp.revision)
                && value["id"].as_str() == Some(self.job.target.object_id.as_str())
                && value["plain"].as_str() == Some(self.job.target.after.as_str())
                && epoch == self.job.stamp.project_epoch
                && document.page().key == self.job.stamp.page_key
                && document.revision() == self.job.stamp.revision
                && document.story_context()? == self.job.story
                && current == &self.job.target,
            "Correction review is stale"
        );
        let suggestion: CorrectionSuggestion = serde_json::from_value(value["suggestion"].clone())
            .map_err(|_| anyhow::anyhow!("Invalid correction guideline"))?;
        let input = moxzk_translation_spike::context::ContextInput {
            story_rules: self.job.story.rules.clone(),
            glossary: self.job.story.glossary.clone(),
            story_notes: self.job.story.notes.clone(),
            ..Default::default()
        };
        let accepted = accept_correction(&input, &suggestion)?;
        document.edit_story_context(&StoryContext {
            rules: accepted.story_rules,
            glossary: accepted.glossary,
            notes: accepted.story_notes,
        })
    }
}

fn changed(before: &str, after: &str) -> bool {
    !before.trim().is_empty()
        && !after.trim().is_empty()
        && !before
            .chars()
            .filter(|c| !c.is_whitespace())
            .eq(after.chars().filter(|c| !c.is_whitespace()))
}

fn rendered_plain<'a>(raster: &'a ProjectRaster, id: &str) -> Result<&'a str> {
    let items = raster.state["text_items_state"]
        .as_array()
        .context("Missing correction text objects")?;
    let index = items
        .iter()
        .position(|item| item["object_id"].as_str() == Some(id))
        .context("Missing correction text object")?;
    raster.metadata["items"][index]["plain_text"]
        .as_str()
        .context("Missing correction plain text")
}

impl State {
    fn record(&mut self, epoch: u64, target: CorrectionTarget, before: String) {
        let previous = self
            .baselines
            .entry((epoch, target.page_key, target.object_id))
            .or_insert_with(|| (target.source.clone(), before.clone()));
        if previous.0 != target.source {
            *previous = (target.source, before);
        }
    }

    fn target(&self, epoch: u64, target: CorrectionTarget, after: &str) -> Target {
        let before = target.generated.unwrap_or_else(|| {
            self.baselines
                .get(&(epoch, target.page_key.clone(), target.object_id.clone()))
                .filter(|(source, _)| source == &target.source)
                .map(|(_, before)| before.clone())
                .unwrap_or_default()
        });
        Target {
            page_key: target.page_key,
            object_id: target.object_id,
            block_index: target.block_index,
            source: target.source,
            before,
            after: after.into(),
        }
    }
}

impl App {
    /// Capture only a manual translation edit; commit this value after the document edit succeeds.
    pub(super) fn capture_correction_baseline(
        &self,
        raster: &ProjectRaster,
        id: &str,
        after: Option<&str>,
    ) -> Result<Option<Capture>> {
        let Some(after) = after else { return Ok(None) };
        let before = rendered_plain(raster, id)?;
        if before == after {
            return Ok(None);
        }
        // Invalid optional provenance is reported in the frame; it must not prevent editing.
        let Some(target) = self
            .document()?
            .correction_target(id, before)
            .ok()
            .flatten()
        else {
            return Ok(None);
        };
        if target.generated.is_some() {
            return Ok(None);
        }
        Ok(Some(Capture {
            target,
            before: before.into(),
            after: after.into(),
        }))
    }

    pub(super) fn commit_correction_baseline(&mut self, capture: Option<Capture>) -> Result<()> {
        let Some(capture) = capture else {
            return Ok(());
        };
        let Some(document) = self.document.as_ref() else {
            return Ok(());
        };
        let Some(current) = document
            .correction_target(&capture.target.object_id, &capture.after)
            .ok()
            .flatten()
        else {
            return Ok(());
        };
        if current != capture.target {
            return Ok(());
        }
        self.correction
            .record(self.project_epoch, current, capture.before);
        Ok(())
    }

    fn current_correction_target(&self, id: &str, plain: &str) -> Result<Target> {
        let document = self.document()?;
        let raster = render_project_page(document.project(), document.page(), true)?;
        ensure!(
            rendered_plain(&raster, id)? == plain,
            "Correction text changed; select it again"
        );
        let target = document
            .correction_target(id, plain)?
            .context("Selected text has no correction source")?;
        Ok(self.correction.target(self.project_epoch, target, plain))
    }

    fn correction_job_current(&self, job: &Job) -> Result<bool> {
        Ok(self.stamp()? == job.stamp
            && self.document()?.story_context()? == job.story
            && self.current_correction_target(&job.target.object_id, &job.target.after)?
                == job.target)
    }

    pub(super) fn correction_frame(&self, raster: &ProjectRaster) -> Result<Value> {
        let document = self.document()?;
        let mut targets = serde_json::Map::new();
        for item in raster.state["text_items_state"]
            .as_array()
            .context("Missing correction objects")?
        {
            let id = item["object_id"]
                .as_str()
                .context("Missing correction identity")?;
            let plain = rendered_plain(raster, id)?;
            // Malformed legacy provenance disables this optional control without blocking the page.
            let value = match document.correction_target(id, plain) {
                Ok(Some(target)) => {
                    let target = self.correction.target(self.project_epoch, target, plain);
                    let mut value = serde_json::to_value(&target)?;
                    value["eligible"] = changed(&target.before, &target.after).into();
                    value
                }
                Ok(None) => json!({"eligible":false}),
                Err(error) => json!({"eligible":false,"error":format!("{error:#}")}),
            };
            targets.insert(id.into(), value);
        }
        let review = self.correction.review.as_ref().filter(|review| {
            self.correction_job_current(&review.job).unwrap_or(false)
        }).map(|review| json!({"token":review.token,"epoch":review.job.stamp.project_epoch,
            "revision":review.job.stamp.revision,"target":review.job.target,"suggestion":review.suggestion}));
        Ok(json!({"targets":targets,"review":review}))
    }

    pub(super) fn complete_correction(
        &mut self,
        job: Job,
        suggestion: CorrectionSuggestion,
    ) -> Result<()> {
        ensure!(
            self.correction_job_current(&job)?,
            "Correction proposal discarded: source, text or story context changed"
        );
        let token = self
            .correction
            .next_token
            .checked_add(1)
            .context("Correction token exhausted")?;
        ensure!(token < (1u64 << 53), "Correction token exhausted");
        self.correction.next_token = token;
        self.correction.review = Some(Review {
            token: self.correction.next_token,
            job,
            suggestion,
        });
        self.message = "Review correction guideline / ตรวจทานแนวทางจากคำแก้ไข".into();
        Ok(())
    }

    pub(super) fn correction_action(&mut self, action: &str, value: &Value) -> Result<()> {
        match action {
            "correction_suggest" => {
                ensure!(!self.busy(), "Wait for the current processing job");
                let id = value["id"]
                    .as_str()
                    .context("Missing correction identity")?;
                let plain = value["plain"]
                    .as_str()
                    .context("Missing current correction text")?;
                let target = self.current_correction_target(id, plain)?;
                ensure!(
                    changed(&target.before, &target.after),
                    "No changed translation to remember"
                );
                let config: translation_job::Config =
                    serde_json::from_value(value["config"].clone()).map_err(|_| {
                        anyhow::anyhow!("Invalid correction provider configuration")
                    })?;
                let mut options: TranslationOptions = if value["options"].is_null() {
                    Default::default()
                } else {
                    serde_json::from_value(value["options"].clone())
                        .map_err(|_| anyhow::anyhow!("Invalid correction options"))?
                };
                let document = self.document()?;
                let context = translation_context::snapshot(
                    document,
                    &options.context.general_rules,
                    options.num_ctx,
                    &options.context.continuity,
                )?;
                let blocks = [TextBlock {
                    block_id: target.object_id.clone(),
                    source: target.source.clone(),
                    translation: String::new(),
                    story_generated_translation: None,
                }];
                let mut target_lang = page_language(document.page(), "target_lang");
                if target_lang.is_empty() {
                    target_lang = "Thai".into()
                }
                let request = CorrectionRequest {
                    source: target.source.clone(),
                    before: target.before.clone(),
                    after: target.after.clone(),
                    context: build_context(&target.page_key, &blocks, &context)?,
                    target_lang,
                };
                let job = Job {
                    stamp: self.stamp()?,
                    target,
                    story: document.story_context()?,
                };
                options.image_input_enabled = false;
                options.image_context = None;
                options.selected_ids = None;
                self.processing = Some(ProcessingJob::spawn_correction(
                    job.stamp.clone(),
                    request,
                    config,
                    options,
                    self.translation_service.clone(),
                )?);
                self.processing_targets = Some(ProcessingTargets::Correction(job));
                self.correction.review = None;
                self.detection_outcome = Value::Null;
                self.message = "Suggesting correction guideline / กำลังเสนอแนวทางจากคำแก้ไข".into();
            }
            "correction_accept" => {
                ensure!(!self.busy(), "Wait for the current processing job");
                let review = self
                    .correction
                    .review
                    .as_ref()
                    .context("Correction review expired")?;
                let current = self.current_correction_target(
                    &review.job.target.object_id,
                    &review.job.target.after,
                )?;
                review.accept(
                    self.document.as_mut().context("Open a project first")?,
                    self.project_epoch,
                    &current,
                    value,
                )?;
                self.correction.review = None;
                self.message = "Correction guideline saved / บันทึกแนวทางแล้ว".into();
            }
            "correction_cancel" => {
                if self.correction.review.as_ref().is_some_and(|review| {
                    value["token"].as_u64() == Some(review.token)
                        && value["epoch"].as_u64() == Some(review.job.stamp.project_epoch)
                        && value["revision"].as_u64() == Some(review.job.stamp.revision)
                }) {
                    self.correction.review = None;
                }
            }
            _ => anyhow::bail!("Unknown correction action"),
        }
        self.update()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn review_fixture() -> Result<(tempfile::TempDir, DocumentPage, State, Value)> {
        let directory = tempfile::tempdir()?;
        let image = directory.path().join("page.png");
        std::fs::write(&image, b"\x89PNG\r\n\x1a\nfixture")?;
        let path = directory.path().join("correction.mxpr");
        moxzk_storage_spike::create_project_from_rasters(
            &path,
            &[image],
            "English",
            "Thai",
            |_| Ok((2, 3)),
        )?;
        let mut document = DocumentPage::open(&path, 0)?;
        document.add_manual_text(
            rmpv::Value::Map(vec![
                ("object_id".into(), "text".into()),
                ("text".into(), "<p>Corrected</p>".into()),
            ]),
            rmpv::Value::Map(vec![
                ("type".into(), "textblock".into()),
                (
                    "data".into(),
                    rmpv::Value::Map(vec![
                        ("object_id".into(), "text".into()),
                        ("text".into(), "Hello".into()),
                        ("translation".into(), "Corrected".into()),
                        ("story_generated_translation".into(), rmpv::Value::Nil),
                        (
                            "unknown_provenance".into(),
                            rmpv::Value::Binary(vec![4, 8, 15]),
                        ),
                    ]),
                ),
            ]),
        )?;
        document.edit_story_context(&StoryContext {
            rules: "Preserve the owner's rules.".into(),
            glossary: "Hello -> สวัสดี".into(),
            notes: "Original scene.".into(),
        })?;
        let mut state = State::default();
        let target = document
            .correction_target("text", "Corrected")?
            .context("Missing fixture target")?;
        state.record(42, target.clone(), "Previous".into());
        let target = state.target(42, target, "Corrected");
        state.review = Some(Review {
            token: 7,
            job: Job {
                stamp: ProcessingStamp {
                    project_epoch: 42,
                    page_key: document.page().key.clone(),
                    revision: document.revision(),
                },
                target,
                story: document.story_context()?,
            },
            suggestion: CorrectionSuggestion {
                kind: "note".into(),
                text: "Unedited provider suggestion.".into(),
            },
        });
        let action = json!({"token":7,"epoch":42,"revision":document.revision(),"id":"text","plain":"Corrected",
            "suggestion":{"kind":"note","text":"Owner-edited wording for this scene only."}});
        Ok((directory, document, state, action))
    }

    fn snapshot(document: &DocumentPage) -> Result<(rmpv::Value, rmpv::Value, u64, Value)> {
        Ok((
            document.manifest().clone(),
            document.page().row.clone(),
            document.revision(),
            serde_json::to_value(document.history_status())?,
        ))
    }

    fn target(generated: Option<&str>, source: &str) -> CorrectionTarget {
        CorrectionTarget {
            page_key: "page".into(),
            object_id: "text".into(),
            block_index: 0,
            source: source.into(),
            generated: generated.map(str::to_owned),
        }
    }

    #[test]
    fn generated_baseline_overrides_legacy_even_when_empty() {
        let mut state = State::default();
        state.baselines.insert(
            (1, "page".into(), "text".into()),
            ("source".into(), "legacy".into()),
        );
        assert_eq!(
            state.target(1, target(Some(""), "source"), "edited").before,
            ""
        );
        assert_eq!(
            state
                .target(1, target(Some("AI"), "source"), "edited")
                .before,
            "AI"
        );
    }

    #[test]
    fn legacy_baseline_requires_same_source_page_object_and_project() {
        let mut state = State::default();
        state.baselines.insert(
            (1, "page".into(), "text".into()),
            ("source".into(), "legacy".into()),
        );
        assert_eq!(
            state.target(1, target(None, "source"), "edited").before,
            "legacy"
        );
        assert!(
            state
                .target(2, target(None, "source"), "edited")
                .before
                .is_empty()
        );
        assert!(
            state
                .target(1, target(None, "new source"), "edited")
                .before
                .is_empty()
        );
        let mut other = target(None, "source");
        other.page_key = "other".into();
        assert!(state.target(1, other, "edited").before.is_empty());
    }

    #[test]
    fn correction_eligibility_ignores_whitespace_only_and_blank_edits() {
        assert!(!changed("old", "  \n"));
        assert!(!changed(" a\nb ", "ab"));
        assert!(!changed("", "new"));
        assert!(changed("คุณ", "นาย"));
    }

    #[test]
    fn manual_baseline_keeps_first_edit_for_each_source() {
        let mut state = State::default();
        state.record(1, target(None, "source"), "first".into());
        state.record(1, target(None, "source"), "second".into());
        assert_eq!(
            state.target(1, target(None, "source"), "edited").before,
            "first"
        );
        state.record(1, target(None, "changed source"), "new first".into());
        state.record(1, target(None, "changed source"), "new second".into());
        assert_eq!(
            state
                .target(1, target(None, "changed source"), "edited")
                .before,
            "new first"
        );
    }

    #[test]
    fn review_rejects_changed_action_token_stamp_selection_and_text_without_mutation() -> Result<()>
    {
        let (_directory, mut document, state, action) = review_fixture()?;
        let before = snapshot(&document)?;
        let review = state.review.as_ref().context("Missing fixture review")?;
        for (field, wrong) in [
            ("token", json!(8)),
            ("epoch", json!(43)),
            ("revision", json!(999)),
            ("id", json!("other")),
            ("plain", json!("Other text")),
        ] {
            let mut stale = action.clone();
            stale[field] = wrong;
            assert!(
                review
                    .accept(&mut document, 42, &review.job.target, &stale)
                    .is_err(),
                "accepted stale {field}"
            );
            assert_eq!(snapshot(&document)?, before);
        }
        assert!(state.review.is_some());
        Ok(())
    }

    #[test]
    fn review_rejects_live_project_page_revision_and_story_mismatch() -> Result<()> {
        let (_directory, mut document, mut state, action) = review_fixture()?;
        let before = snapshot(&document)?;
        let review = state.review.as_mut().context("Missing fixture review")?;
        assert!(
            review
                .accept(&mut document, 43, &review.job.target, &action)
                .is_err()
        );
        let page = review.job.stamp.page_key.clone();
        review.job.stamp.page_key = "a different page".into();
        assert!(
            review
                .accept(&mut document, 42, &review.job.target, &action)
                .is_err()
        );
        review.job.stamp.page_key = page;
        review.job.story.notes = "A stale story snapshot".into();
        assert!(
            review
                .accept(&mut document, 42, &review.job.target, &action)
                .is_err()
        );
        assert_eq!(snapshot(&document)?, before);
        review.job.story = document.story_context()?;
        document.edit_story_context(&StoryContext {
            notes: "New manual story edit".into(),
            ..document.story_context()?
        })?;
        let edited = snapshot(&document)?;
        assert!(
            review
                .accept(&mut document, 42, &review.job.target, &action)
                .is_err()
        );
        assert_eq!(snapshot(&document)?, edited);
        Ok(())
    }

    #[test]
    fn review_rejects_changed_canonical_target_tuple() -> Result<()> {
        let (_directory, mut document, state, action) = review_fixture()?;
        let review = state.review.as_ref().context("Missing fixture review")?;
        let before = snapshot(&document)?;
        for field in ["page", "object", "block", "source", "before", "after"] {
            let mut current = review.job.target.clone();
            match field {
                "page" => current.page_key.push('x'),
                "object" => current.object_id.push('x'),
                "block" => current.block_index += 1,
                "source" => current.source.push('x'),
                "before" => current.before.push('x'),
                "after" => current.after.push('x'),
                _ => unreachable!(),
            }
            assert!(
                review.accept(&mut document, 42, &current, &action).is_err(),
                "accepted changed {field}"
            );
            assert_eq!(snapshot(&document)?, before);
        }
        Ok(())
    }

    #[test]
    fn duplicate_glossary_acceptance_preserves_proposal_and_document() -> Result<()> {
        let (_directory, mut document, state, mut action) = review_fixture()?;
        action["suggestion"] = json!({"kind":"glossary","text":"Hello -> Different"});
        let before = snapshot(&document)?;
        let review = state.review.as_ref().context("Missing fixture review")?;
        assert!(
            review
                .accept(&mut document, 42, &review.job.target, &action)
                .is_err()
        );
        assert_eq!(snapshot(&document)?, before);
        assert_eq!(state.review.as_ref().map(|review| review.token), Some(7));
        assert_eq!(review.suggestion.text, "Unedited provider suggestion.");
        Ok(())
    }

    #[test]
    fn reviewed_acceptance_is_one_metadata_undo_preserving_translation_and_provenance() -> Result<()>
    {
        let (_directory, mut document, state, action) = review_fixture()?;
        let before = snapshot(&document)?;
        let undo = document.history_status().undo;
        let review = state.review.as_ref().context("Missing fixture review")?;
        review.accept(&mut document, 42, &review.job.target, &action)?;
        assert_eq!(document.page().row, before.1);
        assert_eq!(document.history_status().undo, undo + 1);
        let accepted = document.story_context()?;
        assert_eq!(accepted.rules, review.job.story.rules);
        assert_eq!(accepted.glossary, review.job.story.glossary);
        assert_eq!(
            accepted.notes,
            "Original scene.\n\nOwner-edited wording for this scene only."
        );
        document.undo()?;
        assert_eq!(document.manifest(), &before.0);
        assert_eq!(document.page().row, before.1);
        assert_eq!(document.story_context()?, review.job.story);
        Ok(())
    }
}
