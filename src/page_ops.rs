use crate::project::ProjectPage;
use eframe::egui::{self, Id, Key, Modifiers, Rect};
use std::{
    cmp::Ordering,
    collections::HashMap,
    path::{Path, PathBuf},
};
use uuid::Uuid;

const SUPPORTED_IMAGE_EXTENSIONS: [&str; 7] = ["png", "jpg", "jpeg", "jfif", "webp", "bmp", "gif"];

pub(super) fn unsaved_prompt_id() -> Id {
    Id::unique("workspace-unsaved-prompt")
}

pub(super) fn unsaved_save_button_id() -> Id {
    Id::unique("workspace-unsaved-save")
}

/// Checks whether `path` has a supported page image extension (case-insensitive),
/// matching Avalonia `ImageImport.Extensions` and excluding non-image archives/docs.
pub(super) fn is_supported_page_image(path: &Path) -> bool {
    path.extension()
        .and_then(|ext| ext.to_str())
        .is_some_and(|ext| {
            SUPPORTED_IMAGE_EXTENSIONS
                .iter()
                .any(|allowed| ext.eq_ignore_ascii_case(allowed))
        })
}

/// Case-insensitive natural numeric string comparison matching Avalonia's
/// `StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase)`.
pub(super) fn natural_cmp(a: &str, b: &str) -> Ordering {
    let mut ai = a.char_indices().peekable();
    let mut bi = b.char_indices().peekable();

    while let (Some(&(a_idx, ac)), Some(&(b_idx, bc))) = (ai.peek(), bi.peek()) {
        if ac.is_ascii_digit() && bc.is_ascii_digit() {
            let a_end = consume_digits(a, &mut ai);
            let b_end = consume_digits(b, &mut bi);
            let a_digits = &a[a_idx..a_end];
            let b_digits = &b[b_idx..b_end];

            let a_trimmed = a_digits.trim_start_matches('0');
            let b_trimmed = b_digits.trim_start_matches('0');
            let ord = a_trimmed
                .len()
                .cmp(&b_trimmed.len())
                .then_with(|| a_trimmed.cmp(b_trimmed));
            if ord != Ordering::Equal {
                return ord;
            }
            // Numerically equal (e.g. "02" vs "2"): tie-break deterministically by length.
            let len_ord = a_digits.len().cmp(&b_digits.len());
            if len_ord != Ordering::Equal {
                return len_ord;
            }
        } else {
            ai.next();
            bi.next();
            let ord = compare_char_ci(ac, bc);
            if ord != Ordering::Equal {
                return ord;
            }
        }
    }

    ai.peek().is_some().cmp(&bi.peek().is_some())
}

fn consume_digits(s: &str, iter: &mut std::iter::Peekable<std::str::CharIndices<'_>>) -> usize {
    let mut end = s.len();
    while let Some(&(idx, ch)) = iter.peek() {
        if ch.is_ascii_digit() {
            iter.next();
            end = idx + ch.len_utf8();
        } else {
            break;
        }
    }
    end
}

fn compare_char_ci(a: char, b: char) -> Ordering {
    if a.is_ascii() && b.is_ascii() {
        a.to_ascii_lowercase().cmp(&b.to_ascii_lowercase())
    } else {
        a.to_lowercase().cmp(b.to_lowercase())
    }
}

/// Sorts dropped/imported file paths in natural numeric filename order while preserving
/// duplicate filenames in their original relative order (stable sort).
pub(super) fn natural_sort_paths(paths: &mut [PathBuf]) {
    paths.sort_by(|left, right| {
        let left_name = left
            .file_name()
            .map(|name| name.to_string_lossy())
            .unwrap_or_default();
        let right_name = right
            .file_name()
            .map(|name| name.to_string_lossy())
            .unwrap_or_default();
        natural_cmp(&left_name, &right_name)
    });
}

/// Computes the insertion index and horizontal marker Y position for a page/file drop
/// over realized page rows, matching Avalonia `MainWindow.PageDrop.cs` `PageDropLocation`.
#[allow(dead_code)]
pub(super) fn drop_insertion_index(
    row_rects: &[(usize, Rect)],
    pointer_y: f32,
    page_count: usize,
    surface_bottom: f32,
) -> (usize, f32) {
    let mut sorted: Vec<(usize, Rect)> = row_rects.to_vec();
    sorted.sort_by_key(|(index, _)| *index);

    let mut after = 0usize;
    let mut marker_y = 0.0f32;
    for (index, rect) in sorted {
        if pointer_y < rect.center().y {
            return (index.min(page_count), rect.top().max(0.0));
        }
        after = (index + 1).min(page_count);
        marker_y = rect.bottom();
    }
    (after, marker_y.clamp(0.0, (surface_bottom - 3.0).max(0.0)))
}

/// Computes the final destination index when moving a page from `from_index` to before
/// `before_index` (matching Avalonia `PageDropped`). Returns `None` if the move is a no-op.
#[allow(dead_code)]
pub(super) fn drop_move_target_index(
    from_index: usize,
    before_index: usize,
    page_count: usize,
) -> Option<usize> {
    if page_count == 0 || from_index >= page_count {
        return None;
    }
    let clamped_before = before_index.min(page_count);
    let target = clamped_before
        .saturating_sub(usize::from(from_index < clamped_before))
        .min(page_count - 1);
    (target != from_index).then_some(target)
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[allow(dead_code)]
pub(super) struct PageCommands {
    pub can_insert: bool,
    pub can_move_up: bool,
    pub can_move_down: bool,
    pub can_remove: bool,
}

/// Computes enabled state for Insert / Move Up / Move Down / Remove page commands,
/// matching Avalonia `RefreshPageCommands()`.
#[allow(dead_code)]
pub(super) fn page_commands(
    can_manage: bool,
    guided_pages_locked: bool,
    selected_index: Option<usize>,
    page_count: usize,
) -> PageCommands {
    let Some(index) = selected_index.filter(|&i| i < page_count) else {
        return PageCommands {
            can_insert: false,
            can_move_up: false,
            can_move_down: false,
            can_remove: false,
        };
    };
    PageCommands {
        can_insert: can_manage && !guided_pages_locked,
        can_move_up: can_manage && index > 0,
        can_move_down: can_manage && index + 1 < page_count,
        can_remove: can_manage,
    }
}

pub(super) trait HasPageId {
    fn page_id(&self) -> Uuid;
}

impl HasPageId for ProjectPage {
    fn page_id(&self) -> Uuid {
        self.id
    }
}

/// Token captured when an asynchronous processing job (Detect, OCR, Translate, Clean, Fit)
/// starts on a page. If that page is removed, `PageLeaseTracker` increments its generation
/// permanently so the token remains invalid even after `Undo` restores the page (W06 ◆).
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
#[allow(dead_code)]
pub(super) struct PageProcessingToken {
    pub page_id: Uuid,
    pub generation: u64,
}

#[derive(Default, Clone, Debug)]
pub(super) struct PageLeaseTracker {
    generations: HashMap<Uuid, u64>,
}

impl PageLeaseTracker {
    #[allow(dead_code)]
    pub(super) fn generation(&self, page_id: Uuid) -> u64 {
        self.generations.get(&page_id).copied().unwrap_or(0)
    }

    #[allow(dead_code)]
    pub(super) fn capture(&self, page_id: Uuid) -> PageProcessingToken {
        PageProcessingToken {
            page_id,
            generation: self.generation(page_id),
        }
    }

    /// Permanently invalidates all processing tokens previously captured for `page_id`.
    /// Undoing a page removal must NEVER decrement this generation.
    pub(super) fn invalidate_removed(&mut self, page_id: Uuid) {
        let entry = self.generations.entry(page_id).or_insert(0);
        *entry = entry.saturating_add(1);
    }

    #[allow(dead_code)]
    pub(super) fn is_valid(&self, token: &PageProcessingToken, page_exists: bool) -> bool {
        page_exists && self.generation(token.page_id) == token.generation
    }

    pub(super) fn clear(&mut self) {
        self.generations.clear();
    }
}

/// Undoable page-structure operations (W05, W06 ◆).
///
/// Applying any variant mutates `pages` and `selected`, updates `leases` when pages are removed,
/// and returns the exact inverse `PageStructureChange` for Undo/Redo.
#[derive(Clone, Debug)]
pub(super) enum PageStructureChange<P> {
    InsertPages {
        index: usize,
        pages: Vec<P>,
        select_after: Option<Uuid>,
        previous_selection: Option<Uuid>,
    },
    MovePage {
        page_id: Uuid,
        from: usize,
        to: usize,
    },
    RemovePage {
        index: usize,
        previous_selection: Option<Uuid>,
    },
    RemoveRange {
        index: usize,
        count: usize,
        select_after: Option<Uuid>,
    },
}

impl<P: HasPageId> PageStructureChange<P> {
    pub(super) fn insert_before(
        pages: &[P],
        before_page: Option<Uuid>,
        new_pages: Vec<P>,
        previous_selection: Option<Uuid>,
    ) -> Self {
        let index = before_page
            .and_then(|id| pages.iter().position(|p| p.page_id() == id))
            .unwrap_or(pages.len());
        let select_after = new_pages.first().map(HasPageId::page_id);
        Self::InsertPages {
            index,
            pages: new_pages,
            select_after,
            previous_selection,
        }
    }

    pub(super) fn move_page(page_id: Uuid, from: usize, to: usize) -> Self {
        Self::MovePage { page_id, from, to }
    }

    pub(super) fn remove_at(index: usize, previous_selection: Option<Uuid>) -> Self {
        Self::RemovePage {
            index,
            previous_selection,
        }
    }

    pub(super) fn apply(
        self,
        pages: &mut Vec<P>,
        selected: &mut Option<Uuid>,
        leases: &mut PageLeaseTracker,
    ) -> Self {
        match self {
            Self::InsertPages {
                index,
                pages: inserted,
                select_after,
                previous_selection,
            } => {
                let at = index.min(pages.len());
                let count = inserted.len();
                let next_selection =
                    select_after.or_else(|| inserted.first().map(HasPageId::page_id));
                for (offset, page) in inserted.into_iter().enumerate() {
                    pages.insert(at + offset, page);
                }
                if next_selection.is_some() {
                    *selected = next_selection;
                }
                Self::RemoveRange {
                    index: at,
                    count,
                    select_after: previous_selection,
                }
            }
            Self::MovePage { page_id, from, to } => {
                let src = pages
                    .iter()
                    .position(|p| p.page_id() == page_id)
                    .unwrap_or(from);
                if src < pages.len() {
                    let dst = to.min(pages.len() - 1);
                    let page = pages.remove(src);
                    pages.insert(dst, page);
                    *selected = Some(page_id);
                    Self::MovePage {
                        page_id,
                        from: dst,
                        to: src,
                    }
                } else {
                    Self::MovePage { page_id, from, to }
                }
            }
            Self::RemovePage {
                index,
                previous_selection,
            } => {
                let removed = pages.remove(index);
                let removed_id = removed.page_id();
                leases.invalidate_removed(removed_id);
                *selected = pages
                    .get(index)
                    .or_else(|| index.checked_sub(1).and_then(|prev| pages.get(prev)))
                    .map(HasPageId::page_id);
                Self::InsertPages {
                    index,
                    pages: vec![removed],
                    select_after: previous_selection.or(Some(removed_id)),
                    previous_selection: *selected,
                }
            }
            Self::RemoveRange {
                index,
                count,
                select_after,
            } => {
                let end = (index + count).min(pages.len());
                let removed: Vec<P> = pages.drain(index..end).collect();
                for page in &removed {
                    leases.invalidate_removed(page.page_id());
                }
                let fallback = pages
                    .get(index)
                    .or_else(|| index.checked_sub(1).and_then(|prev| pages.get(prev)))
                    .map(HasPageId::page_id);
                let restored_selection = select_after
                    .filter(|id| pages.iter().any(|p| p.page_id() == *id))
                    .or(fallback);
                let previous_selection = *selected;
                *selected = restored_selection;
                Self::InsertPages {
                    index,
                    pages: removed,
                    select_after: previous_selection,
                    previous_selection: *selected,
                }
            }
        }
    }
}

/// Pending destructive/replacing file action guarded by `UnsavedPrompt` (W07 ◆).
#[derive(Clone, Debug, PartialEq, Eq)]
#[allow(dead_code)]
pub(super) enum PendingFileAction {
    NewProject,
    OpenProject(Option<PathBuf>),
    CloseApp,
    RecoverProject(Uuid),
}

impl PendingFileAction {
    pub(super) fn prompt_verb(&self) -> &'static str {
        match self {
            Self::NewProject => "สร้างโปรเจกต์ใหม่",
            Self::OpenProject(_) => "เปิดโปรเจกต์อื่น",
            Self::CloseApp => "ปิดแอป",
            Self::RecoverProject(_) => "กู้คืนงาน",
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum UnsavedChoice {
    Save,
    DontSave,
    Cancel,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) enum UnsavedDecision {
    Proceed(PendingFileAction),
    StartSave,
    Aborted { message: &'static str },
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub(super) enum UnsavedPhase {
    #[default]
    Idle,
    Prompting {
        action: PendingFileAction,
        previous_focus: Option<Id>,
    },
    SavingBeforeAction {
        action: PendingFileAction,
        saved_revision: u64,
    },
}

/// 3-way unsaved-changes confirmation state machine (Save / Don't Save / Cancel) for
/// New, Open, Close, and Recover actions (W07 ◆).
///
/// When the user chooses Save, `UnsavedPrompt` tracks `saved_revision` and only permits the
/// pending action to proceed if Save succeeds AND the document is clean at the same revision
/// (no new edits arrived while saving).
#[derive(Default, Clone, Debug)]
pub(super) struct UnsavedPrompt {
    phase: UnsavedPhase,
    focus_save_button: bool,
}

impl UnsavedPrompt {
    #[allow(dead_code)]
    pub(super) fn phase(&self) -> &UnsavedPhase {
        &self.phase
    }

    pub(super) fn is_open(&self) -> bool {
        matches!(self.phase, UnsavedPhase::Prompting { .. })
    }

    #[allow(dead_code)]
    pub(super) fn is_busy(&self) -> bool {
        !matches!(self.phase, UnsavedPhase::Idle)
    }

    #[allow(dead_code)]
    pub(super) fn pending_action(&self) -> Option<&PendingFileAction> {
        match &self.phase {
            UnsavedPhase::Idle => None,
            UnsavedPhase::Prompting { action, .. }
            | UnsavedPhase::SavingBeforeAction { action, .. } => Some(action),
        }
    }

    /// Requests a guarded file action. If `!is_dirty`, returns `Some(action)` immediately.
    /// Otherwise opens the 3-way prompt and returns `None`.
    pub(super) fn request(
        &mut self,
        action: PendingFileAction,
        is_dirty: bool,
        previous_focus: Option<Id>,
    ) -> Option<PendingFileAction> {
        if !is_dirty {
            return Some(action);
        }
        self.phase = UnsavedPhase::Prompting {
            action,
            previous_focus,
        };
        self.focus_save_button = true;
        None
    }

    /// Applies the user's 3-way choice (`Save` / `DontSave` / `Cancel`) and returns the
    /// resulting transition plus any focus `Id` to restore.
    pub(super) fn choose(
        &mut self,
        choice: UnsavedChoice,
        current_revision: u64,
    ) -> (UnsavedDecision, Option<Id>) {
        let prev = std::mem::replace(&mut self.phase, UnsavedPhase::Idle);
        let UnsavedPhase::Prompting {
            action,
            previous_focus,
        } = prev
        else {
            self.phase = prev;
            return (
                UnsavedDecision::Aborted {
                    message: "ไม่มีคำสั่งที่รอยืนยัน",
                },
                None,
            );
        };
        self.focus_save_button = false;

        match choice {
            UnsavedChoice::Cancel => (
                UnsavedDecision::Aborted {
                    message: "ยกเลิก · งานปัจจุบันยังอยู่",
                },
                previous_focus,
            ),
            UnsavedChoice::DontSave => (UnsavedDecision::Proceed(action), previous_focus),
            UnsavedChoice::Save => {
                self.phase = UnsavedPhase::SavingBeforeAction {
                    action,
                    saved_revision: current_revision,
                };
                (UnsavedDecision::StartSave, previous_focus)
            }
        }
    }

    /// Completes the save-then-proceed phase. Aborts if Save failed, if the document is still
    /// dirty, or if `current_revision != saved_revision` (edits arrived during Save).
    pub(super) fn on_save_finished(
        &mut self,
        save_ok: bool,
        is_still_dirty: bool,
        current_revision: u64,
    ) -> Option<UnsavedDecision> {
        let prev = std::mem::replace(&mut self.phase, UnsavedPhase::Idle);
        let UnsavedPhase::SavingBeforeAction {
            action,
            saved_revision,
        } = prev
        else {
            self.phase = prev;
            return None;
        };

        if !save_ok {
            return Some(UnsavedDecision::Aborted {
                message: "บันทึกไม่สำเร็จ · งานปัจจุบันยังเปิดอยู่",
            });
        }
        if is_still_dirty || current_revision != saved_revision {
            return Some(UnsavedDecision::Aborted {
                message: "มีการแก้ไขใหม่ระหว่างบันทึก · งานปัจจุบันยังเปิดอยู่",
            });
        }
        Some(UnsavedDecision::Proceed(action))
    }

    /// Aborts a pending save-then-proceed flow when the Save dialog or I/O was cancelled.
    pub(super) fn on_save_cancelled(&mut self) -> Option<UnsavedDecision> {
        if matches!(self.phase, UnsavedPhase::SavingBeforeAction { .. }) {
            self.phase = UnsavedPhase::Idle;
            Some(UnsavedDecision::Aborted {
                message: "ยกเลิกการบันทึก · งานปัจจุบันยังอยู่",
            })
        } else {
            None
        }
    }

    /// Renders the 3-way confirmation modal when `Prompting`, handling Escape -> Cancel
    /// and restoring focus when dismissed.
    pub(super) fn show_dialog(
        &mut self,
        ctx: &egui::Context,
        current_revision: u64,
    ) -> Option<UnsavedDecision> {
        let verb = match &self.phase {
            UnsavedPhase::Prompting { action, .. } => action.prompt_verb(),
            _ => return None,
        };

        let mut choice = None;
        if ctx.input_mut(|i| i.consume_key(Modifiers::NONE, Key::Escape)) {
            choice = Some(UnsavedChoice::Cancel);
        }

        if choice.is_none() {
            egui::Window::new("บันทึกการแก้ไขก่อนดำเนินการต่อ?")
                .id(unsaved_prompt_id())
                .collapsible(false)
                .resizable(false)
                .anchor(egui::Align2::CENTER_CENTER, egui::Vec2::ZERO)
                .show(ctx, |ui| {
                    ui.label(format!("มีการแก้ไขที่ยังไม่ได้บันทึก ต้องการบันทึกก่อน{verb}หรือไม่?"));
                    ui.add_space(10.0);
                    ui.horizontal(|ui| {
                        let save_btn = ui
                            .push_id(unsaved_save_button_id(), |ui| {
                                ui.button("บันทึก").accessible_name("บันทึกก่อนดำเนินการต่อ")
                            })
                            .inner;
                        if self.focus_save_button {
                            save_btn.request_focus();
                            self.focus_save_button = false;
                        }
                        if save_btn.clicked() {
                            choice = Some(UnsavedChoice::Save);
                        }
                        if ui
                            .button("ไม่บันทึก")
                            .accessible_name("ไม่บันทึกและดำเนินการต่อ")
                            .clicked()
                        {
                            choice = Some(UnsavedChoice::DontSave);
                        }
                        if ui
                            .button("ยกเลิก")
                            .accessible_name("ยกเลิกและกลับไปทำงานเดิม")
                            .clicked()
                        {
                            choice = Some(UnsavedChoice::Cancel);
                        }
                    });
                });
        }

        let choice = choice?;
        let (decision, restore_focus) = self.choose(choice, current_revision);
        if let Some(focus_id) = restore_focus {
            ctx.memory_mut(|m| m.request_focus(focus_id));
        }
        Some(decision)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use egui::{Event, Pos2, RawInput, vec2};

    #[derive(Clone, Debug, PartialEq, Eq)]
    struct StubPage {
        id: Uuid,
        name: String,
    }

    impl StubPage {
        fn new(name: &str) -> Self {
            Self {
                id: Uuid::new_v4(),
                name: name.into(),
            }
        }
    }

    impl HasPageId for StubPage {
        fn page_id(&self) -> Uuid {
            self.id
        }
    }

    #[test]
    fn natural_sort_handles_numbers_case_and_preserves_duplicates() {
        let mut paths = vec![
            PathBuf::from("dir_a/page10.png"),
            PathBuf::from("dir_b/page2.png"),
            PathBuf::from("dir_a/same-name.png"),
            PathBuf::from("dir_c/Page1.PNG"),
            PathBuf::from("dir_b/same-name.png"),
            PathBuf::from("dir_a/page20.png"),
            PathBuf::from("dir_a/page3.png"),
        ];
        natural_sort_paths(&mut paths);
        let ordered: Vec<&str> = paths.iter().map(|p| p.to_str().unwrap()).collect();
        assert_eq!(
            ordered,
            vec![
                "dir_c/Page1.PNG",
                "dir_b/page2.png",
                "dir_a/page3.png",
                "dir_a/page10.png",
                "dir_a/page20.png",
                "dir_a/same-name.png",
                "dir_b/same-name.png",
            ]
        );

        assert!(is_supported_page_image(Path::new("01.PNG")));
        assert!(is_supported_page_image(Path::new("02.webp")));
        assert!(is_supported_page_image(Path::new("03.jfif")));
        assert!(!is_supported_page_image(Path::new("chapter.pdf")));
        assert!(!is_supported_page_image(Path::new("chapter.cbz")));
    }

    #[test]
    fn drop_insertion_and_move_index_calculations() {
        let rows = vec![
            (
                0,
                Rect::from_min_size(Pos2::new(0.0, 0.0), vec2(180.0, 100.0)),
            ),
            (
                1,
                Rect::from_min_size(Pos2::new(0.0, 100.0), vec2(180.0, 100.0)),
            ),
            (
                2,
                Rect::from_min_size(Pos2::new(0.0, 200.0), vec2(180.0, 100.0)),
            ),
        ];
        // Above row 0 midpoint -> insert at 0.
        assert_eq!(drop_insertion_index(&rows, 20.0, 3, 400.0), (0, 0.0));
        // Below row 0 midpoint, above row 1 midpoint -> insert at 1.
        assert_eq!(drop_insertion_index(&rows, 120.0, 3, 400.0), (1, 100.0));
        // Below last row midpoint -> append at 3.
        assert_eq!(drop_insertion_index(&rows, 280.0, 3, 400.0), (3, 300.0));

        // Moving page 0 before index 2 places it at index 1.
        assert_eq!(drop_move_target_index(0, 2, 3), Some(1));
        // Moving page 0 before index 0 or 1 is a no-op.
        assert_eq!(drop_move_target_index(0, 0, 3), None);
        assert_eq!(drop_move_target_index(0, 1, 3), None);
        // Moving page 2 before index 0 places it at index 0.
        assert_eq!(drop_move_target_index(2, 0, 3), Some(0));
    }

    #[test]
    fn insert_move_remove_preserve_ids_and_keep_deleted_page_tokens_stale_after_undo() {
        let p1 = StubPage::new("1.png");
        let p2 = StubPage::new("2.png");
        let p3 = StubPage::new("3.png");
        let inserted = StubPage::new("4.png");
        let (id1, id2, id3, id4) = (p1.id, p2.id, p3.id, inserted.id);

        let mut pages = vec![p1, p2, p3];
        let mut selected = Some(id2);
        let mut leases = PageLeaseTracker::default();

        // Capture in-flight job token on page 2.
        let token_p2 = leases.capture(id2);
        assert!(leases.is_valid(&token_p2, true));

        // Insert page 4 before page 2 -> [1, 4, 2, 3], selection moves to inserted page.
        let insert_cmd =
            PageStructureChange::insert_before(&pages, Some(id2), vec![inserted], selected);
        let undo_insert = insert_cmd.apply(&mut pages, &mut selected, &mut leases);
        assert_eq!(
            pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![id1, id4, id2, id3]
        );
        assert_eq!(selected, Some(id4));
        // Inserting does NOT invalidate page 2's in-flight token.
        assert!(leases.is_valid(&token_p2, true));

        // Move page 4 down to index 2 -> [1, 2, 4, 3], ID preserved.
        let undo_move =
            PageStructureChange::move_page(id4, 1, 2).apply(&mut pages, &mut selected, &mut leases);
        assert_eq!(
            pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![id1, id2, id4, id3]
        );
        assert_eq!(selected, Some(id4));
        assert!(leases.is_valid(&token_p2, true));

        // Undo move -> [1, 4, 2, 3].
        let _redo_move = undo_move.apply(&mut pages, &mut selected, &mut leases);
        assert_eq!(
            pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![id1, id4, id2, id3]
        );

        // Remove page 2 (at index 2) while in-flight job token exists.
        selected = Some(id2);
        let undo_remove = PageStructureChange::remove_at(2, selected).apply(
            &mut pages,
            &mut selected,
            &mut leases,
        );
        assert_eq!(
            pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![id1, id4, id3]
        );
        assert_eq!(selected, Some(id3));
        assert!(!leases.is_valid(&token_p2, false));

        // Undo remove -> page 2 returns with the exact same ID, but prior token stays STALE (W06 ◆)!
        let _redo_remove = undo_remove.apply(&mut pages, &mut selected, &mut leases);
        assert_eq!(
            pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![id1, id4, id2, id3]
        );
        assert_eq!(selected, Some(id2));
        assert!(
            !leases.is_valid(&token_p2, true),
            "undoing page removal must NOT revive stale in-flight processing tokens"
        );
        // New jobs started after Undo get a fresh valid token.
        let fresh_token = leases.capture(id2);
        assert!(leases.is_valid(&fresh_token, true));

        // Undo insert -> back to [1, 2, 3].
        let _redo_insert = undo_insert.apply(&mut pages, &mut selected, &mut leases);
        assert_eq!(
            pages.iter().map(|p| p.id).collect::<Vec<_>>(),
            vec![id1, id2, id3]
        );
    }

    #[test]
    fn page_commands_disable_boundary_moves_and_empty_project() {
        let empty = page_commands(true, false, None, 0);
        assert!(
            !empty.can_insert && !empty.can_remove && !empty.can_move_up && !empty.can_move_down
        );

        let first = page_commands(true, false, Some(0), 3);
        assert!(first.can_insert && first.can_remove && !first.can_move_up && first.can_move_down);

        let last = page_commands(true, false, Some(2), 3);
        assert!(last.can_insert && last.can_remove && last.can_move_up && !last.can_move_down);

        let locked = page_commands(true, true, Some(1), 3);
        assert!(
            !locked.can_insert && locked.can_remove && locked.can_move_up && locked.can_move_down
        );
    }

    #[test]
    fn unsaved_prompt_3way_save_discard_cancel_and_concurrent_edit_abort() {
        let mut prompt = UnsavedPrompt::default();
        let prior = Id::unique("page-canvas");

        // Clean document proceeds immediately without prompting.
        assert_eq!(
            prompt.request(PendingFileAction::NewProject, false, Some(prior)),
            Some(PendingFileAction::NewProject)
        );
        assert!(!prompt.is_open());

        // Dirty document opens prompt; Cancel keeps current work and restores focus.
        assert_eq!(
            prompt.request(PendingFileAction::CloseApp, true, Some(prior)),
            None
        );
        assert!(prompt.is_open());
        let (decision, focus) = prompt.choose(UnsavedChoice::Cancel, 5);
        assert!(matches!(decision, UnsavedDecision::Aborted { .. }));
        assert_eq!(focus, Some(prior));
        assert!(!prompt.is_busy());

        // Don't Save proceeds directly with the pending action.
        let open = PendingFileAction::OpenProject(Some(PathBuf::from("next.mzk")));
        assert_eq!(prompt.request(open.clone(), true, Some(prior)), None);
        let (decision, _) = prompt.choose(UnsavedChoice::DontSave, 5);
        assert_eq!(decision, UnsavedDecision::Proceed(open));
        assert!(!prompt.is_busy());

        // Save -> succeeds cleanly at same revision -> proceeds.
        let recover = PendingFileAction::RecoverProject(Uuid::new_v4());
        assert_eq!(prompt.request(recover.clone(), true, Some(prior)), None);
        let (decision, _) = prompt.choose(UnsavedChoice::Save, 7);
        assert_eq!(decision, UnsavedDecision::StartSave);
        assert!(prompt.is_busy());
        assert_eq!(
            prompt.on_save_finished(true, false, 7),
            Some(UnsavedDecision::Proceed(recover))
        );
        assert!(!prompt.is_busy());

        // Save -> fails -> aborts pending action (current work stays open).
        assert_eq!(
            prompt.request(PendingFileAction::NewProject, true, Some(prior)),
            None
        );
        let _ = prompt.choose(UnsavedChoice::Save, 9);
        assert!(matches!(
            prompt.on_save_finished(false, true, 9),
            Some(UnsavedDecision::Aborted { .. })
        ));

        // Save -> new edit arrived during Save (revision changed / still dirty) -> aborts!
        assert_eq!(
            prompt.request(PendingFileAction::CloseApp, true, Some(prior)),
            None
        );
        let _ = prompt.choose(UnsavedChoice::Save, 10);
        assert!(matches!(
            prompt.on_save_finished(true, true, 11),
            Some(UnsavedDecision::Aborted { .. })
        ));

        // Save dialog cancelled -> aborts!
        assert_eq!(
            prompt.request(PendingFileAction::NewProject, true, Some(prior)),
            None
        );
        let _ = prompt.choose(UnsavedChoice::Save, 12);
        assert!(matches!(
            prompt.on_save_cancelled(),
            Some(UnsavedDecision::Aborted { .. })
        ));
    }

    #[test]
    fn unsaved_prompt_escape_cancels_and_restores_focus() {
        let ctx = egui::Context::default();
        let mut prompt = UnsavedPrompt::default();
        let prior = Id::unique("page-canvas");

        prompt.request(PendingFileAction::CloseApp, true, Some(prior));
        let input = RawInput {
            screen_rect: Some(Rect::from_min_size(Pos2::ZERO, vec2(1000.0, 600.0))),
            events: vec![Event::Key {
                key: Key::Escape,
                physical_key: Some(Key::Escape),
                pressed: true,
                repeat: false,
                modifiers: Modifiers::NONE,
            }],
            ..Default::default()
        };
        let mut decision = None;
        let mut out = ctx.run_ui(input, |ui| {
            let _ = ui.interact(
                Rect::from_min_size(Pos2::ZERO, vec2(20.0, 20.0)),
                prior,
                egui::Sense::click(),
            );
            decision = prompt.show_dialog(ui.ctx(), 3);
        });
        out.textures_delta.clear();
        assert!(matches!(decision, Some(UnsavedDecision::Aborted { .. })));
        assert!(!prompt.is_open());
        assert_eq!(ctx.memory(|m| m.focused()), Some(prior));
    }
}
