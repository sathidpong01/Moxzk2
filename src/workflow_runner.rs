use crate::workflow::{self, Policy, Recipe, Step, Traversal};
use std::collections::HashSet;
use uuid::Uuid;

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum StageStatus {
    Pending,
    Running,
    NeedsReview,
    Done,
    Failed(String),
    Skipped,
    Stopped,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct WorkflowStageItem {
    pub page_id: Uuid,
    pub step: Step,
    pub status: StageStatus,
    pub attempts: u32,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct FinalReviewNote {
    pub page_id: Uuid,
    pub frame_id: Option<Uuid>,
    pub step: Step,
    pub message: String,
    pub reviewed: bool,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct WorkflowRun {
    pub pages: Vec<Uuid>,
    pub recipe: Recipe,
    pub items: Vec<WorkflowStageItem>,
    pub notes: Vec<FinalReviewNote>,
    stopped: bool,
}

pub fn policy_for(recipe: &Recipe, step: Step) -> Policy {
    match step {
        Step::Detect => recipe.detect,
        Step::Read => recipe.read,
        Step::Translate => recipe.translate,
        Step::Clean => recipe.clean,
        Step::Fit => recipe.fit,
    }
}

fn dependency_for(step: Step) -> Option<Step> {
    match step {
        Step::Detect => None,
        Step::Read => Some(Step::Detect),
        Step::Translate => Some(Step::Read),
        Step::Clean => Some(Step::Detect),
        Step::Fit => Some(Step::Translate),
    }
}

impl WorkflowRun {
    pub fn start(pages: Vec<Uuid>, recipe: Recipe) -> Self {
        let mut seen = HashSet::with_capacity(pages.len());
        let unique_pages: Vec<Uuid> = pages.into_iter().filter(|id| seen.insert(*id)).collect();
        let mut items = Vec::with_capacity(unique_pages.len() * Step::ALL.len());

        let make_item = |page_id: Uuid, step: Step| {
            let status = if policy_for(&recipe, step) == Policy::Skip {
                StageStatus::Skipped
            } else {
                StageStatus::Pending
            };
            WorkflowStageItem {
                page_id,
                step,
                status,
                attempts: 0,
            }
        };

        match recipe.traversal {
            Traversal::ByStage => {
                for step in Step::ALL {
                    for &page_id in &unique_pages {
                        items.push(make_item(page_id, step));
                    }
                }
            }
            Traversal::ByPage => {
                for &page_id in &unique_pages {
                    for step in Step::ALL {
                        items.push(make_item(page_id, step));
                    }
                }
            }
        }

        Self {
            pages: unique_pages,
            recipe,
            items,
            notes: Vec::new(),
            stopped: false,
        }
    }

    pub fn next_actionable(&self) -> Option<(usize, Uuid, Step, Policy)> {
        if self.stopped || self.is_running() {
            return None;
        }

        let mut review_barrier: Option<Step> = None;

        for (index, item) in self.items.iter().enumerate() {
            if let Some(barrier_step) = review_barrier
                && item.step != barrier_step
            {
                return None;
            }

            match item.status {
                StageStatus::NeedsReview => {
                    if self.recipe.traversal == Traversal::ByPage || item.step == Step::Translate {
                        return None;
                    }
                    review_barrier = Some(item.step);
                }
                StageStatus::Pending => {
                    if self.dependencies_satisfied(item.page_id, item.step) {
                        let policy = policy_for(&self.recipe, item.step);
                        return Some((index, item.page_id, item.step, policy));
                    }
                }
                _ => {}
            }
        }

        None
    }

    fn dependencies_satisfied(&self, page_id: Uuid, step: Step) -> bool {
        let Some(prereq) = dependency_for(step) else {
            return true;
        };
        if policy_for(&self.recipe, prereq) == Policy::Skip {
            return true;
        }
        self.items
            .iter()
            .find(|item| item.page_id == page_id && item.step == prereq)
            .is_none_or(|item| matches!(item.status, StageStatus::Done | StageStatus::Skipped))
    }

    pub fn mark_running(&mut self, index: usize) {
        if let Some(item) = self.items.get_mut(index) {
            item.status = StageStatus::Running;
            item.attempts = item.attempts.saturating_add(1);
            self.stopped = false;
        }
    }

    pub fn complete_stage(&mut self, index: usize, needs_review: bool) {
        if let Some(item) = self.items.get_mut(index) {
            let policy = policy_for(&self.recipe, item.step);
            item.status = match policy {
                Policy::Skip => StageStatus::Skipped,
                Policy::Review => StageStatus::NeedsReview,
                Policy::Automatic => {
                    if needs_review {
                        StageStatus::NeedsReview
                    } else {
                        StageStatus::Done
                    }
                }
            };
        }
    }

    pub fn accept_review(&mut self, index: usize) {
        if let Some(item) = self.items.get_mut(index)
            && item.status == StageStatus::NeedsReview
        {
            item.status = StageStatus::Done;
        }
    }

    pub fn skip_review(&mut self, index: usize) {
        if let Some(item) = self.items.get_mut(index)
            && item.status == StageStatus::NeedsReview
        {
            item.status = StageStatus::Skipped;
        }
    }

    pub fn fail_stage(&mut self, index: usize, error: impl Into<String>) {
        if let Some(item) = self.items.get_mut(index) {
            item.status = StageStatus::Failed(error.into());
        }
    }

    pub fn stop(&mut self) {
        self.stopped = true;
        for item in &mut self.items {
            if item.status == StageStatus::Running {
                item.status = StageStatus::Stopped;
            }
        }
    }

    pub fn continue_run(&mut self) {
        self.stopped = false;
        for item in &mut self.items {
            if item.status == StageStatus::Stopped {
                item.status = StageStatus::Pending;
            }
        }
    }

    pub fn retry_failed(&mut self) {
        self.stopped = false;
        for item in &mut self.items {
            if matches!(item.status, StageStatus::Failed(_)) {
                item.status = StageStatus::Pending;
            }
        }
    }

    pub fn is_running(&self) -> bool {
        self.items
            .iter()
            .any(|item| item.status == StageStatus::Running)
    }

    pub fn is_waiting_review(&self) -> bool {
        self.items
            .iter()
            .any(|item| item.status == StageStatus::NeedsReview)
    }

    pub fn is_stopped(&self) -> bool {
        self.stopped
            || self
                .items
                .iter()
                .any(|item| item.status == StageStatus::Stopped)
    }

    pub fn has_failed(&self) -> bool {
        self.items
            .iter()
            .any(|item| matches!(item.status, StageStatus::Failed(_)))
    }

    pub fn is_finished(&self) -> bool {
        self.items
            .iter()
            .all(|item| matches!(item.status, StageStatus::Done | StageStatus::Skipped))
    }

    pub fn primary_label(&self) -> &'static str {
        if self.is_running() {
            "หยุด"
        } else if self.is_waiting_review()
            || (self.is_finished() && !self.unreviewed_notes().is_empty())
        {
            "ตรวจผล"
        } else if self.is_stopped() {
            "ทำต่อ"
        } else if self.has_failed() {
            "ลองใหม่"
        } else if !self.is_finished() && self.completed_active_count() > 0 {
            "ทำต่อ"
        } else {
            "เริ่มงาน"
        }
    }

    pub fn progress_summary(&self) -> String {
        let total = self.active_stage_count();
        let done = self.completed_active_count();
        let failed = self
            .items
            .iter()
            .filter(|item| matches!(item.status, StageStatus::Failed(_)))
            .count();
        let unreviewed = self.unreviewed_notes().len();

        if let Some(running) = self
            .items
            .iter()
            .find(|item| item.status == StageStatus::Running)
        {
            format!("กำลังทำ{} · {done}/{total} ขั้น", running.step.label())
        } else if let Some(review) = self
            .items
            .iter()
            .find(|item| item.status == StageStatus::NeedsReview)
        {
            format!("รอตรวจผล{} · {done}/{total} ขั้น", review.step.label())
        } else if self.is_finished() {
            if unreviewed > 0 {
                format!("เสร็จแล้ว {done}/{total} ขั้น · รอตรวจ {unreviewed} รายการ")
            } else {
                format!("เสร็จแล้ว {done}/{total} ขั้น")
            }
        } else if self.is_stopped() {
            format!("หยุดชั่วคราว · เสร็จ {done}/{total} ขั้น")
        } else if failed > 0 {
            format!("ล้มเหลว {failed} ขั้น · เสร็จ {done}/{total} ขั้น")
        } else if done > 0 {
            format!("ทำต่อได้ · เสร็จ {done}/{total} ขั้น")
        } else {
            format!("พร้อมเริ่มงาน · {total} ขั้น ({} หน้า)", self.pages.len())
        }
    }

    pub fn add_note(
        &mut self,
        page_id: Uuid,
        frame_id: Option<Uuid>,
        step: workflow::Step,
        message: impl Into<String>,
    ) {
        let message = message.into();
        let duplicate = self.notes.iter().any(|note| {
            note.page_id == page_id
                && note.frame_id == frame_id
                && note.step == step
                && note.message == message
        });
        if !duplicate {
            self.notes.push(FinalReviewNote {
                page_id,
                frame_id,
                step,
                message,
                reviewed: false,
            });
        }
    }

    pub fn mark_note_reviewed(&mut self, index: usize) -> bool {
        if let Some(note) = self.notes.get_mut(index) {
            note.reviewed = true;
            true
        } else {
            false
        }
    }

    pub fn unreviewed_notes(&self) -> Vec<(usize, &FinalReviewNote)> {
        self.notes
            .iter()
            .enumerate()
            .filter(|(_, note)| !note.reviewed)
            .collect()
    }

    pub fn page_ready(&self, page_id: Uuid) -> bool {
        if !self.pages.contains(&page_id) {
            return false;
        }
        let stages_ok = self
            .items
            .iter()
            .filter(|item| item.page_id == page_id)
            .all(|item| matches!(item.status, StageStatus::Done | StageStatus::Skipped));
        let notes_ok = !self
            .notes
            .iter()
            .any(|note| note.page_id == page_id && !note.reviewed);
        stages_ok && notes_ok
    }

    fn active_stage_count(&self) -> usize {
        self.items
            .iter()
            .filter(|item| policy_for(&self.recipe, item.step) != Policy::Skip)
            .count()
    }

    fn completed_active_count(&self) -> usize {
        self.items
            .iter()
            .filter(|item| {
                policy_for(&self.recipe, item.step) != Policy::Skip
                    && matches!(item.status, StageStatus::Done | StageStatus::Skipped)
            })
            .count()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn page(n: u128) -> Uuid {
        Uuid::from_u128(n)
    }

    #[test]
    fn expands_items_in_by_stage_and_by_page_order() {
        let p1 = page(1);
        let p2 = page(2);

        let by_stage = WorkflowRun::start(
            vec![p1, p2],
            Recipe {
                traversal: Traversal::ByStage,
                ..Default::default()
            },
        );
        let stage_order: Vec<(Uuid, Step)> = by_stage
            .items
            .iter()
            .map(|item| (item.page_id, item.step))
            .collect();
        assert_eq!(
            stage_order,
            vec![
                (p1, Step::Detect),
                (p2, Step::Detect),
                (p1, Step::Read),
                (p2, Step::Read),
                (p1, Step::Translate),
                (p2, Step::Translate),
                (p1, Step::Clean),
                (p2, Step::Clean),
                (p1, Step::Fit),
                (p2, Step::Fit),
            ]
        );

        let by_page = WorkflowRun::start(
            vec![p1, p2],
            Recipe {
                traversal: Traversal::ByPage,
                ..Default::default()
            },
        );
        let page_order: Vec<(Uuid, Step)> = by_page
            .items
            .iter()
            .map(|item| (item.page_id, item.step))
            .collect();
        assert_eq!(
            page_order,
            vec![
                (p1, Step::Detect),
                (p1, Step::Read),
                (p1, Step::Translate),
                (p1, Step::Clean),
                (p1, Step::Fit),
                (p2, Step::Detect),
                (p2, Step::Read),
                (p2, Step::Translate),
                (p2, Step::Clean),
                (p2, Step::Fit),
            ]
        );
    }

    #[test]
    fn respects_skip_review_and_automatic_policies() {
        let p1 = page(1);
        let recipe = Recipe {
            detect: Policy::Skip,
            read: Policy::Review,
            translate: Policy::Automatic,
            clean: Policy::Skip,
            fit: Policy::Automatic,
            traversal: Traversal::ByPage,
            ..Default::default()
        };
        let mut run = WorkflowRun::start(vec![p1], recipe);

        assert_eq!(run.items[0].status, StageStatus::Skipped);
        assert_eq!(run.items[3].status, StageStatus::Skipped);
        assert_eq!(run.primary_label(), "เริ่มงาน");

        // Detect is skipped, so Read is immediately actionable.
        let (idx, pid, step, policy) = run.next_actionable().expect("read should be actionable");
        assert_eq!((idx, pid, step, policy), (1, p1, Step::Read, Policy::Review));

        run.mark_running(idx);
        assert!(run.is_running());
        assert_eq!(run.primary_label(), "หยุด");
        assert!(run.next_actionable().is_none());

        // Policy::Review always transitions to NeedsReview even when needs_review == false.
        run.complete_stage(idx, false);
        assert!(!run.is_running());
        assert!(run.is_waiting_review());
        assert_eq!(run.primary_label(), "ตรวจผล");
        assert!(run.next_actionable().is_none());

        run.accept_review(idx);
        assert!(!run.is_waiting_review());
        assert_eq!(run.items[idx].status, StageStatus::Done);

        // Translate is Automatic -> completes straight to Done.
        let (t_idx, _, t_step, t_policy) = run.next_actionable().expect("translate actionable");
        assert_eq!((t_step, t_policy), (Step::Translate, Policy::Automatic));
        run.mark_running(t_idx);
        run.complete_stage(t_idx, false);
        assert_eq!(run.items[t_idx].status, StageStatus::Done);

        // Automatic stage with needs_review == true escalates to NeedsReview.
        let (f_idx, _, f_step, _) = run.next_actionable().expect("fit actionable");
        assert_eq!(f_step, Step::Fit);
        run.mark_running(f_idx);
        run.complete_stage(f_idx, true);
        assert_eq!(run.items[f_idx].status, StageStatus::NeedsReview);
        run.accept_review(f_idx);

        assert!(run.is_finished());
        assert!(run.page_ready(p1));
        assert!(run.next_actionable().is_none());
    }

    #[test]
    fn enforces_stage_dependencies_and_review_barriers() {
        let p1 = page(1);
        let p2 = page(2);
        let recipe = Recipe {
            detect: Policy::Review,
            read: Policy::Automatic,
            translate: Policy::Automatic,
            clean: Policy::Automatic,
            fit: Policy::Automatic,
            traversal: Traversal::ByStage,
            ..Default::default()
        };
        let mut run = WorkflowRun::start(vec![p1, p2], recipe);

        // p1 Detect -> NeedsReview. In ByStage, p2 Detect is still actionable,
        // but Read/Clean must wait.
        let (d1, _, _, _) = run.next_actionable().unwrap();
        run.mark_running(d1);
        run.complete_stage(d1, false);
        assert_eq!(run.items[d1].status, StageStatus::NeedsReview);

        let (d2, pid2, step2, _) = run.next_actionable().unwrap();
        assert_eq!((pid2, step2), (p2, Step::Detect));
        run.mark_running(d2);
        run.complete_stage(d2, false);

        // Both Detect items are NeedsReview; Read cannot start yet.
        assert!(run.next_actionable().is_none());

        // Accept p1 Detect; p2 Detect is still NeedsReview so ByStage barrier holds.
        run.accept_review(d1);
        assert!(run.next_actionable().is_none());

        // Skip p2 Detect review; now Read on p1 is actionable.
        run.skip_review(d2);
        assert_eq!(run.items[d2].status, StageStatus::Skipped);
        let (_, next_pid, next_step, _) = run.next_actionable().unwrap();
        assert_eq!((next_pid, next_step), (p1, Step::Read));
    }

    #[test]
    fn stop_and_continue_preserves_completed_stages() {
        let p1 = page(1);
        let mut run = WorkflowRun::start(
            vec![p1],
            Recipe {
                traversal: Traversal::ByPage,
                ..Default::default()
            },
        );

        let (d_idx, _, _, _) = run.next_actionable().unwrap();
        run.mark_running(d_idx);
        run.complete_stage(d_idx, false);
        assert_eq!(run.items[d_idx].status, StageStatus::Done);

        let (r_idx, _, _, _) = run.next_actionable().unwrap();
        run.mark_running(r_idx);
        assert_eq!(run.items[r_idx].attempts, 1);

        run.stop();
        assert!(!run.is_running());
        assert!(run.is_stopped());
        assert_eq!(run.items[d_idx].status, StageStatus::Done);
        assert_eq!(run.items[r_idx].status, StageStatus::Stopped);
        assert_eq!(run.primary_label(), "ทำต่อ");
        assert!(run.progress_summary().contains("หยุดชั่วคราว"));
        assert!(run.next_actionable().is_none());

        run.continue_run();
        assert!(!run.is_stopped());
        assert_eq!(run.items[d_idx].status, StageStatus::Done);
        assert_eq!(run.items[r_idx].status, StageStatus::Pending);

        let (resumed_idx, _, resumed_step, _) = run.next_actionable().unwrap();
        assert_eq!((resumed_idx, resumed_step), (r_idx, Step::Read));
        run.mark_running(resumed_idx);
        assert_eq!(run.items[resumed_idx].attempts, 2);
    }

    #[test]
    fn fail_and_retry_retries_only_failed_items() {
        let p1 = page(1);
        let p2 = page(2);
        let mut run = WorkflowRun::start(
            vec![p1, p2],
            Recipe {
                traversal: Traversal::ByStage,
                ..Default::default()
            },
        );

        // Fail p1 Detect, succeed p2 Detect.
        let (d1, _, _, _) = run.next_actionable().unwrap();
        run.mark_running(d1);
        run.fail_stage(d1, "model missing");
        assert_eq!(
            run.items[d1].status,
            StageStatus::Failed("model missing".into())
        );

        let (d2, pid2, step2, _) = run.next_actionable().unwrap();
        assert_eq!((pid2, step2), (p2, Step::Detect));
        run.mark_running(d2);
        run.complete_stage(d2, false);

        // p1 Read and p1 Clean are blocked by failed p1 Detect, so p2 Read runs next.
        let (r2, r2_pid, r2_step, _) = run.next_actionable().unwrap();
        assert_eq!((r2_pid, r2_step), (p2, Step::Read));
        run.mark_running(r2);
        run.complete_stage(r2, false);

        // Complete rest of p2 (Translate, Clean, Fit).
        while let Some((idx, pid, _, _)) = run.next_actionable() {
            assert_eq!(pid, p2);
            run.mark_running(idx);
            run.complete_stage(idx, false);
        }

        assert!(run.page_ready(p2));
        assert!(!run.page_ready(p1));
        assert!(run.has_failed());
        assert_eq!(run.primary_label(), "ลองใหม่");
        assert!(run.progress_summary().contains("ล้มเหลว 1 ขั้น"));

        // Retry resets only p1 Detect; p2's completed stages stay Done.
        run.retry_failed();
        assert!(!run.has_failed());
        assert_eq!(run.items[d1].status, StageStatus::Pending);
        assert_eq!(run.items[d2].status, StageStatus::Done);
        assert_eq!(run.items[r2].status, StageStatus::Done);

        let (retry_idx, retry_pid, retry_step, _) = run.next_actionable().unwrap();
        assert_eq!((retry_idx, retry_pid, retry_step), (d1, p1, Step::Detect));
    }

    #[test]
    fn review_notes_and_page_readiness_tracking() {
        let p1 = page(1);
        let frame_a = page(101);
        let mut run = WorkflowRun::start(
            vec![p1],
            Recipe {
                detect: Policy::Skip,
                read: Policy::Skip,
                translate: Policy::Automatic,
                clean: Policy::Skip,
                fit: Policy::Automatic,
                traversal: Traversal::ByPage,
                ..Default::default()
            },
        );

        while let Some((idx, _, _, _)) = run.next_actionable() {
            run.mark_running(idx);
            run.complete_stage(idx, false);
        }
        assert!(run.is_finished());
        assert!(run.page_ready(p1));

        // Adding an unreviewed note marks the page as not ready and updates primary label.
        run.add_note(p1, Some(frame_a), Step::Fit, "ข้อความล้นกรอบ");
        // Duplicate note is ignored.
        run.add_note(p1, Some(frame_a), Step::Fit, "ข้อความล้นกรอบ");
        assert_eq!(run.notes.len(), 1);
        assert_eq!(run.unreviewed_notes().len(), 1);
        assert!(!run.page_ready(p1));
        assert_eq!(run.primary_label(), "ตรวจผล");
        assert!(run.progress_summary().contains("รอตรวจ 1 รายการ"));

        let (note_idx, note) = run.unreviewed_notes()[0];
        assert_eq!(note.frame_id, Some(frame_a));
        assert!(run.mark_note_reviewed(note_idx));
        assert!(!run.mark_note_reviewed(99));
        assert!(run.unreviewed_notes().is_empty());
        assert!(run.page_ready(p1));
        assert_eq!(run.primary_label(), "เริ่มงาน");
    }

    #[test]
    fn by_page_review_and_translate_barriers_hold_later_pages() {
        let p1 = page(1);
        let p2 = page(2);

        // ByPage: review on p1 Detect pauses p2 Detect.
        let mut by_page = WorkflowRun::start(
            vec![p1, p2],
            Recipe {
                detect: Policy::Review,
                traversal: Traversal::ByPage,
                ..Default::default()
            },
        );
        let (d1, _, _, _) = by_page.next_actionable().unwrap();
        by_page.mark_running(d1);
        by_page.complete_stage(d1, false);
        assert!(by_page.next_actionable().is_none());

        // ByStage: Translate review on p1 pauses p2 Translate (story continuity).
        let mut by_stage = WorkflowRun::start(
            vec![p1, p2],
            Recipe {
                detect: Policy::Skip,
                read: Policy::Skip,
                translate: Policy::Review,
                clean: Policy::Skip,
                fit: Policy::Automatic,
                traversal: Traversal::ByStage,
                ..Default::default()
            },
        );
        let (t1, pid1, step1, _) = by_stage.next_actionable().unwrap();
        assert_eq!((pid1, step1), (p1, Step::Translate));
        by_stage.mark_running(t1);
        by_stage.complete_stage(t1, false);
        assert!(by_stage.next_actionable().is_none());
        by_stage.accept_review(t1);
        let (_, pid2, step2, _) = by_stage.next_actionable().unwrap();
        assert_eq!((pid2, step2), (p2, Step::Translate));
    }

    #[test]
    fn clean_waits_for_detect_and_fit_waits_for_translate() {
        let p1 = page(1);
        let mut run = WorkflowRun::start(
            vec![p1],
            Recipe {
                detect: Policy::Automatic,
                read: Policy::Skip,
                translate: Policy::Automatic,
                clean: Policy::Automatic,
                fit: Policy::Automatic,
                traversal: Traversal::ByPage,
                ..Default::default()
            },
        );

        // Fail Detect: Clean must stay blocked, while Translate (whose prereq Read is Skip) can still run.
        let (d_idx, _, _, _) = run.next_actionable().unwrap();
        run.mark_running(d_idx);
        run.fail_stage(d_idx, "detect error");

        let (t_idx, _, t_step, _) = run.next_actionable().unwrap();
        assert_eq!(t_step, Step::Translate);
        run.mark_running(t_idx);
        run.fail_stage(t_idx, "translate error");

        // Now Detect and Translate are both Failed -> Clean and Fit must both be blocked.
        assert!(run.next_actionable().is_none());
    }
}
