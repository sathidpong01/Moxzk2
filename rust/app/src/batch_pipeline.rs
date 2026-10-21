//! Multi-page batch pipeline orchestration (Workstream W5).
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum BatchStep {
    Detect,
    Ocr,
    Translate,
    Clean,
    Render,
    StoryTail,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct BatchState {
    pub active: bool,
    pub page_ordinals: Vec<usize>,
    pub current_index: usize,
    pub step: BatchStep,
    pub ocr_engine: String,
    pub cleaner_engine: String,
    pub source_lang: String,
    pub target_lang: String,
    pub completed_pages: usize,
    pub skipped_pages: usize,
    pub translation_config: Option<Value>,
    pub translation_options: Option<Value>,
    pub use_gpu: bool,
    pub render_style: Option<Value>,
}

impl BatchState {
    #[allow(clippy::too_many_arguments)]
    pub fn new(
        page_ordinals: Vec<usize>,
        ocr_engine: String,
        cleaner_engine: String,
        source_lang: String,
        target_lang: String,
        translation_config: Option<Value>,
        translation_options: Option<Value>,
        use_gpu: bool,
    ) -> Self {
        Self {
            active: true,
            page_ordinals,
            current_index: 0,
            step: BatchStep::Detect,
            ocr_engine,
            cleaner_engine,
            source_lang,
            target_lang,
            completed_pages: 0,
            skipped_pages: 0,
            translation_config,
            translation_options,
            use_gpu,
            render_style: None,
        }
    }

    pub fn current_ordinal(&self) -> Option<usize> {
        self.page_ordinals.get(self.current_index).copied()
    }

    pub fn total_pages(&self) -> usize {
        self.page_ordinals.len()
    }

    pub fn advance_page(&mut self) -> Option<usize> {
        self.current_index += 1;
        self.step = BatchStep::Detect;
        self.current_ordinal()
    }

    pub fn frame_data(&self) -> Value {
        json!({
            "active": self.active,
            "current_index": self.current_index.min(self.total_pages().saturating_sub(1)),
            "total_pages": self.total_pages(),
            "completed_pages": self.completed_pages,
            "skipped_pages": self.skipped_pages,
            "current_ordinal": self.current_ordinal(),
            "step": match self.step {
                BatchStep::Detect => "detect",
                BatchStep::Ocr => "ocr",
                BatchStep::Translate => "translate",
                BatchStep::Clean => "clean",
                BatchStep::Render => "render",
                BatchStep::StoryTail => "story_tail",
            },
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn batch_state_lifecycle() {
        let mut state = BatchState::new(
            vec![0, 1, 2],
            "manga".into(),
            "lama".into(),
            "Auto".into(),
            "Thai".into(),
            None,
            None,
            true,
        );
        assert!(state.active);
        assert_eq!(state.total_pages(), 3);
        assert_eq!(state.current_ordinal(), Some(0));
        assert_eq!(state.step, BatchStep::Detect);

        state.step = BatchStep::Ocr;
        assert_eq!(state.step, BatchStep::Ocr);

        state.step = BatchStep::Translate;
        assert_eq!(state.step, BatchStep::Translate);

        state.step = BatchStep::Clean;
        assert_eq!(state.step, BatchStep::Clean);

        state.completed_pages += 1;
        assert_eq!(state.advance_page(), Some(1));
        assert_eq!(state.current_ordinal(), Some(1));
        assert_eq!(state.step, BatchStep::Detect);

        state.completed_pages += 1;
        assert_eq!(state.advance_page(), Some(2));
        assert_eq!(state.current_ordinal(), Some(2));

        state.completed_pages += 1;
        assert_eq!(state.advance_page(), None);
        assert_eq!(state.completed_pages, 3);
    }

    #[test]
    fn batch_state_frame_data() {
        let state = BatchState::new(
            vec![5],
            "paddle-en".into(),
            "aot".into(),
            "English".into(),
            "Thai".into(),
            None,
            None,
            true,
        );
        let frame = state.frame_data();
        assert_eq!(frame["active"], true);
        assert_eq!(frame["total_pages"], 1);
        assert_eq!(frame["current_ordinal"], 5);
        assert_eq!(frame["step"], "detect");
    }
}
