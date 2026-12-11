use eframe::egui::{self, Color32, Key, Modifiers, Order, Pos2, Rect, RichText, Stroke, Vec2};

const POPUP_WIDTH: f32 = 272.0;
const POPUP_MAX_HEIGHT: f32 = 370.0;
const SCROLL_MAX_HEIGHT: f32 = 316.0;
const POPUP_MARGIN: f32 = 8.0;
const CURRENT_FILL: Color32 = Color32::from_rgb(38, 56, 86);
const CURRENT_STROKE: Color32 = Color32::from_rgb(107, 159, 255);
const SELECTED_FILL: Color32 = Color32::from_rgb(56, 62, 74);
const REDO_TEXT: Color32 = Color32::from_rgb(154, 160, 174);
const META_TEXT: Color32 = Color32::from_rgb(150, 156, 170);

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[allow(dead_code)]
pub(super) enum EditKind {
    Import,
    Insert,
    MovePage,
    RemovePage,
    AddRegion,
    EditRegion,
    RemoveRegion,
    Detect,
    AddText,
    EditText,
    EditSource,
    MoveText,
    ResizeText,
    RemoveText,
    ArrangeText,
    Typography,
    FontSize,
    LineSpacing,
    OutlineWidth,
    TextColor,
    OutlineColor,
    ApplyTypography,
    Fit,
    ReplaceText,
    Read,
    Translate,
    Clean,
    Paint,
    ErasePaint,
    Story,
    Workflow,
    GroupedEdit,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) struct EditAction {
    pub(super) kind: EditKind,
    pub(super) count: usize,
    pub(super) page_scoped: bool,
}

impl EditAction {
    #[allow(dead_code)]
    pub(super) fn new(kind: EditKind) -> Self {
        Self {
            kind,
            count: 1,
            page_scoped: false,
        }
    }

    #[allow(dead_code)]
    pub(super) fn with_count(kind: EditKind, count: usize) -> Self {
        Self {
            kind,
            count,
            page_scoped: false,
        }
    }

    #[allow(dead_code)]
    pub(super) fn page_scoped(kind: EditKind) -> Self {
        Self {
            kind,
            count: 1,
            page_scoped: true,
        }
    }

    pub(super) fn label(&self) -> String {
        match self.kind {
            EditKind::Import => format!("นำเข้าภาพ {} หน้า", self.count),
            EditKind::Insert => format!("แทรกภาพ {} หน้า", self.count),
            EditKind::MovePage => "ย้ายหน้า".to_string(),
            EditKind::RemovePage => "ลบหน้า".to_string(),
            EditKind::AddRegion => "เพิ่มกรอบต้นฉบับ".to_string(),
            EditKind::EditRegion => "ปรับกรอบต้นฉบับ".to_string(),
            EditKind::RemoveRegion => "ลบกรอบต้นฉบับ".to_string(),
            EditKind::Detect => "ใช้ผลตรวจกรอบ".to_string(),
            EditKind::AddText => "เพิ่มกรอบข้อความ".to_string(),
            EditKind::EditText => "แก้ข้อความ".to_string(),
            EditKind::EditSource => "แก้ต้นฉบับ".to_string(),
            EditKind::MoveText => "ย้ายกรอบข้อความ".to_string(),
            EditKind::ResizeText => "ปรับขนาดกรอบข้อความ".to_string(),
            EditKind::RemoveText => "ลบกรอบข้อความ".to_string(),
            EditKind::ArrangeText => "จัดลำดับชั้นข้อความ".to_string(),
            EditKind::Typography => "ปรับรูปแบบตัวอักษร".to_string(),
            EditKind::FontSize => "ปรับขนาดตัวอักษร".to_string(),
            EditKind::LineSpacing => "ปรับระยะบรรทัด".to_string(),
            EditKind::OutlineWidth => "ปรับความหนาขอบ".to_string(),
            EditKind::TextColor => "เปลี่ยนสีตัวอักษร".to_string(),
            EditKind::OutlineColor => "เปลี่ยนสีขอบตัวอักษร".to_string(),
            EditKind::ApplyTypography => {
                if self.page_scoped {
                    "ใช้รูปแบบทั้งหน้า".to_string()
                } else {
                    "ใช้รูปแบบทั้งโปรเจกต์".to_string()
                }
            }
            EditKind::Fit => "ปรับข้อความให้พอดี".to_string(),
            EditKind::ReplaceText => format!("แทนที่ข้อความ {} กรอบ", self.count),
            EditKind::Read => "รับผลอ่าน".to_string(),
            EditKind::Translate => "ใช้คำแปล".to_string(),
            EditKind::Clean => "ใช้ผลลบข้อความ".to_string(),
            EditKind::Paint => "ระบายแก้ภาพ".to_string(),
            EditKind::ErasePaint => "ลบรอยแปรง".to_string(),
            EditKind::Story => "แก้บริบทเรื่อง".to_string(),
            EditKind::Workflow => "ปรับขั้นตอนงาน".to_string(),
            EditKind::GroupedEdit => "แก้ไขหลายรายการ".to_string(),
        }
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) struct TimelineItem {
    pub(super) order: u64,
    pub(super) action: EditAction,
    pub(super) page_number: Option<usize>,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) struct HistoryRow {
    pub(super) position: usize,
    pub(super) title: String,
    pub(super) page_label: String,
    pub(super) section: &'static str,
    pub(super) is_current: bool,
    pub(super) is_redo: bool,
}

impl HistoryRow {
    #[allow(dead_code)]
    pub(super) fn accessible_name(&self) -> String {
        let mut parts: Vec<&str> = Vec::with_capacity(3);
        if !self.title.is_empty() {
            parts.push(&self.title);
        }
        if !self.page_label.is_empty() {
            parts.push(&self.page_label);
        }
        if self.is_current {
            parts.push("ปัจจุบัน");
        } else if self.is_redo {
            parts.push("ทำซ้ำได้");
        }
        parts.join(" · ")
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum JumpPlan {
    Noop,
    Undo(usize),
    Redo(usize),
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) struct TimelineSnapshot {
    pub(super) revision: u64,
    pub(super) position: usize,
    pub(super) rows: Vec<HistoryRow>,
}

impl TimelineSnapshot {
    /// Builds a unified newest-first history timeline from separate page and project undo/redo stacks.
    ///
    /// Undo stacks are ordered oldest-to-newest by ascending `order` (matching `Editor::undo`,
    /// which pops whichever stack has the higher `order`). Redo stacks are ordered next-to-redo
    /// first by descending `order` (matching `Editor::redo`, which pops whichever stack has the
    /// higher `order`).
    pub(super) fn from_stacks(
        revision: u64,
        has_project_path: bool,
        page_undo: &[TimelineItem],
        project_undo: &[TimelineItem],
        page_redo: &[TimelineItem],
        project_redo: &[TimelineItem],
    ) -> Self {
        let mut undo_timeline: Vec<&TimelineItem> =
            page_undo.iter().chain(project_undo.iter()).collect();
        undo_timeline.sort_by_key(|item| item.order);

        let mut redo_timeline: Vec<&TimelineItem> =
            page_redo.iter().chain(project_redo.iter()).collect();
        redo_timeline.sort_by_key(|a| std::cmp::Reverse(a.order));

        let position = undo_timeline.len();
        let total = position + redo_timeline.len();
        let mut chronological: Vec<&TimelineItem> = Vec::with_capacity(total);
        chronological.extend(undo_timeline);
        chronological.extend(redo_timeline);

        let mut rows = Vec::with_capacity(total + 1);
        for (i, item) in chronological.iter().rev().enumerate() {
            let row_pos = total - i;
            let section = if i == 0 && row_pos > position {
                "ทำซ้ำได้"
            } else if position > 0 && row_pos == position - 1 {
                "ทำแล้ว"
            } else {
                ""
            };
            let page_label = item
                .page_number
                .filter(|number| *number > 0)
                .map(|number| format!("หน้า {number}"))
                .unwrap_or_default();
            rows.push(HistoryRow {
                position: row_pos,
                title: item.action.label(),
                page_label,
                section,
                is_current: row_pos == position,
                is_redo: row_pos > position,
            });
        }

        rows.push(HistoryRow {
            position: 0,
            title: if has_project_path {
                "ตอนเปิดโปรเจกต์".to_string()
            } else {
                "เริ่มต้นโปรเจกต์".to_string()
            },
            page_label: String::new(),
            section: "",
            is_current: position == 0,
            is_redo: false,
        });

        Self {
            revision,
            position,
            rows,
        }
    }

    pub(super) fn is_empty(&self) -> bool {
        self.rows.len() <= 1
    }

    pub(super) fn total_edits(&self) -> usize {
        self.rows.len().saturating_sub(1)
    }

    pub(super) fn current_row_index(&self) -> usize {
        self.total_edits().saturating_sub(self.position)
    }

    pub(super) fn jump_plan(&self, target_position: usize) -> Option<JumpPlan> {
        if target_position > self.total_edits() {
            return None;
        }
        if target_position == self.position {
            Some(JumpPlan::Noop)
        } else if target_position < self.position {
            Some(JumpPlan::Undo(self.position - target_position))
        } else {
            Some(JumpPlan::Redo(target_position - self.position))
        }
    }
}

#[derive(Default)]
pub(super) struct EditHistoryPopup {
    open: bool,
    snapshot: Option<TimelineSnapshot>,
    selected_index: usize,
    previous_focus: Option<egui::Id>,
    anchor_rect: Option<Rect>,
    #[allow(dead_code)]
    last_popup_rect: Option<Rect>,
    scroll_to_selected: bool,
}

impl EditHistoryPopup {
    pub(super) fn is_open(&self) -> bool {
        self.open
    }

    pub(super) fn open(
        &mut self,
        ctx: &egui::Context,
        snapshot: TimelineSnapshot,
        anchor_rect: Option<Rect>,
        fallback_focus: Option<egui::Id>,
    ) {
        if snapshot.is_empty() {
            self.close(ctx, false);
            return;
        }
        if !self.open {
            self.previous_focus = fallback_focus.or_else(|| ctx.memory(|memory| memory.focused()));
        }
        self.selected_index = snapshot.current_row_index();
        self.snapshot = Some(snapshot);
        self.anchor_rect = anchor_rect;
        self.scroll_to_selected = true;
        self.open = true;
    }

    pub(super) fn close(&mut self, ctx: &egui::Context, restore_focus: bool) {
        self.open = false;
        self.snapshot = None;
        self.scroll_to_selected = false;
        self.last_popup_rect = None;
        if restore_focus {
            if let Some(id) = self.previous_focus.take() {
                ctx.memory_mut(|memory| memory.request_focus(id));
            }
        } else {
            self.previous_focus = None;
        }
    }

    pub(super) fn sync_revision(&mut self, ctx: &egui::Context, current_revision: u64) {
        if self.open
            && self
                .snapshot
                .as_ref()
                .is_some_and(|snapshot| snapshot.revision != current_revision)
        {
            self.close(ctx, true);
        }
    }

    pub(super) fn handle_keys(&mut self, ctx: &egui::Context) -> Option<JumpPlan> {
        if !self.open {
            return None;
        }
        let row_count = self.snapshot.as_ref().map_or(0, |s| s.rows.len());
        if row_count == 0 {
            self.close(ctx, true);
            return None;
        }

        if ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Escape)) {
            self.close(ctx, true);
            return None;
        }
        if ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::ArrowUp)) {
            self.selected_index = self.selected_index.saturating_sub(1);
            self.scroll_to_selected = true;
            return None;
        }
        if ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::ArrowDown)) {
            self.selected_index = (self.selected_index + 1).min(row_count - 1);
            self.scroll_to_selected = true;
            return None;
        }
        if ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Enter)) {
            let plan = self.snapshot.as_ref().and_then(|snapshot| {
                snapshot
                    .rows
                    .get(self.selected_index)
                    .and_then(|row| snapshot.jump_plan(row.position))
            });
            self.close(ctx, true);
            return plan;
        }
        None
    }

    pub(super) fn button(
        &mut self,
        ui: &mut egui::Ui,
        enabled: bool,
        build_snapshot: impl FnOnce() -> TimelineSnapshot,
    ) -> egui::Response {
        let prior_focus = ui.ctx().memory(|memory| memory.focused());
        let response = ui
            .add_enabled(enabled, egui::Button::selectable(self.open, "▾"))
            .on_hover_text("ประวัติการแก้ไข");
        if response.clicked() {
            if self.open {
                self.close(ui.ctx(), true);
            } else {
                let snapshot = build_snapshot();
                self.open(
                    ui.ctx(),
                    snapshot,
                    Some(response.rect),
                    prior_focus.or(Some(response.id)),
                );
            }
        }
        response
    }

    pub(super) fn show(&mut self, ctx: &egui::Context) -> Option<JumpPlan> {
        if !self.open {
            self.last_popup_rect = None;
            return None;
        }
        let Some(snapshot) = self.snapshot.clone() else {
            self.open = false;
            return None;
        };

        let screen = ctx.content_rect();
        let width = (screen.width() - POPUP_MARGIN * 2.0).clamp(180.0, POPUP_WIDTH);
        let max_scroll = (screen.height() - 96.0).clamp(120.0, SCROLL_MAX_HEIGHT);
        let pos = self.popup_origin(screen, width);

        let mut chosen_position: Option<usize> = None;
        let selected_index = self
            .selected_index
            .min(snapshot.rows.len().saturating_sub(1));
        let scroll_to_selected = std::mem::take(&mut self.scroll_to_selected);

        let area = egui::Area::new(egui::Id::unique("edit-history-popup"))
            .order(Order::Foreground)
            .fixed_pos(pos)
            .show(ctx, |ui| {
                egui::Frame::popup(ui.style())
                    .inner_margin(egui::Margin::same(6))
                    .show(ui, |ui| {
                        let inner_width = (width - 14.0).max(168.0);
                        ui.set_min_width(inner_width);
                        ui.set_max_width(inner_width);
                        ui.set_max_height(POPUP_MAX_HEIGHT);
                        ui.label(RichText::new("ประวัติการแก้ไข").strong());
                        ui.separator();
                        egui::ScrollArea::vertical()
                            .id_salt("edit-history-scroll")
                            .max_width(inner_width)
                            .max_height(max_scroll)
                            .auto_shrink([false, true])
                            .show(ui, |ui| {
                                ui.set_max_width(inner_width);
                                ui.spacing_mut().item_spacing = Vec2::new(4.0, 3.0);
                                for (index, row) in snapshot.rows.iter().enumerate() {
                                    if !row.section.is_empty() {
                                        ui.add_space(3.0);
                                        ui.label(
                                            RichText::new(row.section).small().color(META_TEXT),
                                        );
                                    }
                                    let is_selected = index == selected_index;
                                    let fill = if row.is_current {
                                        CURRENT_FILL
                                    } else if is_selected {
                                        SELECTED_FILL
                                    } else {
                                        Color32::TRANSPARENT
                                    };
                                    let stroke = if row.is_current {
                                        Stroke::new(1.0, CURRENT_STROKE)
                                    } else if is_selected {
                                        Stroke::new(1.0, META_TEXT)
                                    } else {
                                        Stroke::NONE
                                    };
                                    let frame = egui::Frame::new()
                                        .fill(fill)
                                        .stroke(stroke)
                                        .inner_margin(egui::Margin::symmetric(7, 4))
                                        .show(ui, |ui| {
                                            ui.set_width((inner_width - 28.0).max(120.0));
                                            ui.horizontal(|ui| {
                                                let mut title = RichText::new(&row.title);
                                                if row.is_redo {
                                                    title = title.color(REDO_TEXT);
                                                }
                                                let title_btn = ui
                                                    .push_id(row.position, |ui| {
                                                        ui.add(
                                                            egui::Label::new(title)
                                                                .truncate()
                                                                .sense(egui::Sense::click()),
                                                        )
                                                    })
                                                    .inner;
                                                if title_btn.clicked() {
                                                    chosen_position = Some(row.position);
                                                }
                                                ui.with_layout(
                                                    egui::Layout::right_to_left(
                                                        egui::Align::Center,
                                                    ),
                                                    |ui| {
                                                        if row.is_current {
                                                            ui.label(
                                                                RichText::new("ปัจจุบัน")
                                                                    .small()
                                                                    .color(CURRENT_STROKE),
                                                            );
                                                        }
                                                        if !row.page_label.is_empty() {
                                                            ui.label(
                                                                RichText::new(&row.page_label)
                                                                    .small()
                                                                    .color(META_TEXT),
                                                            );
                                                        }
                                                    },
                                                );
                                            });
                                        });
                                    let row_click = ui.interact(
                                        frame.response.rect,
                                        ui.scope_id().with(("edit-history-row", row.position)),
                                        egui::Sense::click(),
                                    );
                                    if row_click.clicked() {
                                        chosen_position = Some(row.position);
                                    }
                                    if is_selected && scroll_to_selected {
                                        frame.response.scroll_to_me(Some(egui::Align::Center));
                                    }
                                }
                            });
                    });
            });

        let popup_rect = area.response.rect;
        self.last_popup_rect = Some(popup_rect);

        if let Some(target_pos) = chosen_position {
            let plan = snapshot.jump_plan(target_pos);
            self.close(ctx, true);
            return plan;
        }

        // Light-dismiss when primary pointer clicks outside both the popup and its anchor button.
        let clicked_outside = ctx.input(|input| {
            input.pointer.primary_pressed()
                && input.pointer.interact_pos().is_some_and(|pointer| {
                    !popup_rect.contains(pointer)
                        && !self
                            .anchor_rect
                            .is_some_and(|anchor| anchor.contains(pointer))
                })
        });
        if clicked_outside {
            self.close(ctx, false);
        }

        None
    }

    fn popup_origin(&self, screen: Rect, width: f32) -> Pos2 {
        let (raw_x, raw_y) = if let Some(anchor) = self.anchor_rect {
            (anchor.left(), anchor.bottom() + 5.0)
        } else {
            (screen.left() + POPUP_MARGIN, screen.top() + 46.0)
        };
        let x = raw_x.clamp(
            screen.left() + POPUP_MARGIN,
            (screen.right() - width - POPUP_MARGIN).max(screen.left() + POPUP_MARGIN),
        );
        let y = raw_y.clamp(
            screen.top() + POPUP_MARGIN,
            (screen.bottom() - 120.0).max(screen.top() + POPUP_MARGIN),
        );
        Pos2::new(x, y)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn key_event(key: Key) -> egui::Event {
        egui::Event::Key {
            key,
            physical_key: Some(key),
            pressed: true,
            repeat: false,
            modifiers: Modifiers::NONE,
        }
    }

    fn screen_input(size: Vec2, events: Vec<egui::Event>) -> egui::RawInput {
        egui::RawInput {
            screen_rect: Some(Rect::from_min_size(Pos2::ZERO, size)),
            events,
            ..Default::default()
        }
    }

    #[test]
    fn all_edit_kinds_produce_thai_labels_and_expected_counts() {
        let single_kinds = [
            EditKind::MovePage,
            EditKind::RemovePage,
            EditKind::AddRegion,
            EditKind::EditRegion,
            EditKind::RemoveRegion,
            EditKind::Detect,
            EditKind::AddText,
            EditKind::EditText,
            EditKind::EditSource,
            EditKind::MoveText,
            EditKind::ResizeText,
            EditKind::RemoveText,
            EditKind::ArrangeText,
            EditKind::Typography,
            EditKind::FontSize,
            EditKind::LineSpacing,
            EditKind::OutlineWidth,
            EditKind::TextColor,
            EditKind::OutlineColor,
            EditKind::Fit,
            EditKind::Read,
            EditKind::Translate,
            EditKind::Clean,
            EditKind::Paint,
            EditKind::ErasePaint,
            EditKind::Story,
            EditKind::Workflow,
            EditKind::GroupedEdit,
        ];
        let mut labels = std::collections::HashSet::new();
        for kind in single_kinds {
            let label = EditAction::new(kind).label();
            assert!(!label.is_empty());
            assert!(
                labels.insert(label.clone()),
                "duplicate label for {kind:?}: {label}"
            );
        }

        assert_eq!(
            EditAction::with_count(EditKind::Import, 3).label(),
            "นำเข้าภาพ 3 หน้า"
        );
        assert_eq!(
            EditAction::with_count(EditKind::Insert, 2).label(),
            "แทรกภาพ 2 หน้า"
        );
        assert_eq!(
            EditAction::with_count(EditKind::ReplaceText, 5).label(),
            "แทนที่ข้อความ 5 กรอบ"
        );
        assert_eq!(
            EditAction::page_scoped(EditKind::ApplyTypography).label(),
            "ใช้รูปแบบทั้งหน้า"
        );
        assert_eq!(
            EditAction::new(EditKind::ApplyTypography).label(),
            "ใช้รูปแบบทั้งโปรเจกต์"
        );
    }

    #[test]
    fn unified_timeline_merges_page_and_project_undo_redo_in_exact_order() {
        let page_undo = vec![
            TimelineItem {
                order: 1,
                action: EditAction::new(EditKind::AddText),
                page_number: Some(1),
            },
            TimelineItem {
                order: 3,
                action: EditAction::new(EditKind::MoveText),
                page_number: Some(2),
            },
        ];
        let project_undo = vec![TimelineItem {
            order: 2,
            action: EditAction::new(EditKind::Story),
            page_number: None,
        }];
        // Redo stacks: higher order is next to redo (matching Editor::redo).
        let page_redo = vec![TimelineItem {
            order: 10,
            action: EditAction::new(EditKind::TextColor),
            page_number: Some(2),
        }];
        let project_redo = vec![TimelineItem {
            order: 8,
            action: EditAction::new(EditKind::Workflow),
            page_number: None,
        }];

        let snapshot = TimelineSnapshot::from_stacks(
            42,
            false,
            &page_undo,
            &project_undo,
            &page_redo,
            &project_redo,
        );

        assert_eq!(snapshot.position, 3);
        assert_eq!(snapshot.total_edits(), 5);
        assert_eq!(snapshot.rows.len(), 6);
        assert_eq!(snapshot.current_row_index(), 2);

        // Newest-first: Workflow (pos 5, redo) -> TextColor (pos 4, redo) ->
        // MoveText (pos 3, current) -> Story (pos 2, done) -> AddText (pos 1) -> Baseline (pos 0).
        let titles: Vec<&str> = snapshot.rows.iter().map(|r| r.title.as_str()).collect();
        assert_eq!(
            titles,
            vec![
                "ปรับขั้นตอนงาน",
                "เปลี่ยนสีตัวอักษร",
                "ย้ายกรอบข้อความ",
                "แก้บริบทเรื่อง",
                "เพิ่มกรอบข้อความ",
                "เริ่มต้นโปรเจกต์",
            ]
        );
        assert_eq!(snapshot.rows[0].section, "ทำซ้ำได้");
        assert!(snapshot.rows[0].is_redo);
        assert!(snapshot.rows[1].is_redo);
        assert!(snapshot.rows[2].is_current);
        assert_eq!(snapshot.rows[2].page_label, "หน้า 2");
        assert_eq!(
            snapshot.rows[2].accessible_name(),
            "ย้ายกรอบข้อความ · หน้า 2 · ปัจจุบัน"
        );
        assert_eq!(snapshot.rows[3].section, "ทำแล้ว");
        assert_eq!(snapshot.rows[5].position, 0);

        let opened = TimelineSnapshot::from_stacks(1, true, &[], &[], &[], &[]);
        assert!(opened.is_empty());
        assert_eq!(opened.rows[0].title, "ตอนเปิดโปรเจกต์");
        assert!(opened.rows[0].is_current);
    }

    #[test]
    fn jump_plan_matches_stepwise_undo_redo_across_all_positions() {
        let items: Vec<TimelineItem> = (1..=5)
            .map(|i| TimelineItem {
                order: i as u64,
                action: EditAction::new(EditKind::EditText),
                page_number: Some(1),
            })
            .collect();

        for start in 0..=5 {
            let undo = &items[..start];
            let redo: Vec<TimelineItem> = items[start..]
                .iter()
                .rev()
                .enumerate()
                .map(|(idx, item)| TimelineItem {
                    order: 100 + idx as u64,
                    action: item.action.clone(),
                    page_number: item.page_number,
                })
                .collect();
            let snapshot = TimelineSnapshot::from_stacks(1, false, undo, &[], &redo, &[]);
            assert_eq!(snapshot.position, start);

            for target in 0..=5 {
                let expected = if target == start {
                    JumpPlan::Noop
                } else if target < start {
                    JumpPlan::Undo(start - target)
                } else {
                    JumpPlan::Redo(target - start)
                };
                assert_eq!(snapshot.jump_plan(target), Some(expected));
            }
            assert_eq!(snapshot.jump_plan(6), None);
        }
    }

    #[test]
    fn keyboard_navigation_arrows_enter_escape_and_focus_restore() {
        let ctx = egui::Context::default();
        let mut popup = EditHistoryPopup::default();
        let anchor_id = egui::Id::unique("test-undo-history-anchor");
        let popup_inner_id = egui::Id::unique("test-history-inner");

        let undo = vec![
            TimelineItem {
                order: 1,
                action: EditAction::with_count(EditKind::Import, 2),
                page_number: None,
            },
            TimelineItem {
                order: 2,
                action: EditAction::new(EditKind::Translate),
                page_number: Some(1),
            },
            TimelineItem {
                order: 3,
                action: EditAction::new(EditKind::MoveText),
                page_number: Some(2),
            },
        ];
        let snapshot = TimelineSnapshot::from_stacks(7, false, &undo, &[], &[], &[]);

        // Focus anchor_id initially.
        let mut output = ctx.run_ui(screen_input(Vec2::new(800.0, 520.0), vec![]), |ui| {
            ui.ctx()
                .memory_mut(|memory| memory.request_focus(anchor_id));
        });
        output.textures_delta.clear();
        assert!(ctx.memory(|memory| memory.has_focus(anchor_id)));

        popup.open(&ctx, snapshot.clone(), None, None);
        assert!(popup.is_open());
        assert_eq!(popup.selected_index, 0); // Current is newest (pos 3 -> index 0).

        // Move focus away to verify restore.
        let mut output = ctx.run_ui(screen_input(Vec2::new(800.0, 520.0), vec![]), |ui| {
            ui.ctx()
                .memory_mut(|memory| memory.request_focus(popup_inner_id));
            popup.show(ui.ctx());
        });
        output.textures_delta.clear();
        assert!(ctx.memory(|memory| memory.has_focus(popup_inner_id)));

        // ArrowDown twice selects position 1 (index 2).
        for expected_idx in [1usize, 2usize] {
            let mut output = ctx.run_ui(
                screen_input(Vec2::new(800.0, 520.0), vec![key_event(Key::ArrowDown)]),
                |ui| {
                    assert_eq!(popup.handle_keys(ui.ctx()), None);
                    popup.show(ui.ctx());
                },
            );
            output.textures_delta.clear();
            assert_eq!(popup.selected_index, expected_idx);
        }

        // ArrowUp once moves back to index 1 (position 2).
        let mut output = ctx.run_ui(
            screen_input(Vec2::new(800.0, 520.0), vec![key_event(Key::ArrowUp)]),
            |ui| {
                assert_eq!(popup.handle_keys(ui.ctx()), None);
                popup.show(ui.ctx());
            },
        );
        output.textures_delta.clear();
        assert_eq!(popup.selected_index, 1);

        // Enter commits Undo(1), closes popup, and restores focus to anchor_id.
        let mut result = None;
        let mut output = ctx.run_ui(
            screen_input(Vec2::new(800.0, 520.0), vec![key_event(Key::Enter)]),
            |ui| {
                result = popup.handle_keys(ui.ctx());
                popup.show(ui.ctx());
            },
        );
        output.textures_delta.clear();
        assert_eq!(result, Some(JumpPlan::Undo(1)));
        assert!(!popup.is_open());
        assert!(ctx.memory(|memory| memory.has_focus(anchor_id)));

        // Reopen and press Escape -> closes without jump, consumes Escape, restores anchor_id.
        popup.open(&ctx, snapshot, None, None);
        let mut output = ctx.run_ui(screen_input(Vec2::new(800.0, 520.0), vec![]), |ui| {
            ui.ctx()
                .memory_mut(|memory| memory.request_focus(popup_inner_id));
            popup.show(ui.ctx());
        });
        output.textures_delta.clear();

        let mut leaked_escape = true;
        let mut output = ctx.run_ui(
            screen_input(Vec2::new(800.0, 520.0), vec![key_event(Key::Escape)]),
            |ui| {
                assert_eq!(popup.handle_keys(ui.ctx()), None);
                leaked_escape = ui.input(|input| input.key_pressed(Key::Escape));
                popup.show(ui.ctx());
            },
        );
        output.textures_delta.clear();
        assert!(!leaked_escape);
        assert!(!popup.is_open());
        assert!(ctx.memory(|memory| memory.has_focus(anchor_id)));
    }

    #[test]
    fn revision_mismatch_closes_stale_popup_and_long_list_stays_bounded() {
        let ctx = egui::Context::default();
        let mut popup = EditHistoryPopup::default();
        let undo: Vec<TimelineItem> = (1..=28)
            .map(|i| TimelineItem {
                order: i as u64,
                action: EditAction::new(EditKind::Story),
                page_number: None,
            })
            .collect();
        let snapshot = TimelineSnapshot::from_stacks(10, false, &undo, &[], &[], &[]);

        popup.open(
            &ctx,
            snapshot,
            Some(Rect::from_min_size(
                Pos2::new(40.0, 8.0),
                Vec2::new(24.0, 30.0),
            )),
            None,
        );
        let mut output = ctx.run_ui(screen_input(Vec2::new(1100.0, 650.0), vec![]), |ui| {
            popup.show(ui.ctx());
        });
        output.textures_delta.clear();

        let rect = popup
            .last_popup_rect
            .expect("edit history popup should render");
        assert!(rect.width() <= POPUP_WIDTH + 1.0);
        assert!(rect.height() <= POPUP_MAX_HEIGHT + 24.0);

        // Clicking outside dismisses popup (light dismiss).
        let outside_click = egui::Event::PointerButton {
            pos: Pos2::new(900.0, 500.0),
            button: egui::PointerButton::Primary,
            pressed: true,
            modifiers: Modifiers::NONE,
        };
        let mut output = ctx.run_ui(
            screen_input(Vec2::new(1100.0, 650.0), vec![outside_click]),
            |ui| {
                popup.show(ui.ctx());
            },
        );
        output.textures_delta.clear();
        assert!(!popup.is_open());

        // Background edit changing revision closes an open popup.
        let snapshot = TimelineSnapshot::from_stacks(10, false, &undo, &[], &[], &[]);
        popup.open(&ctx, snapshot, None, None);
        assert!(popup.is_open());
        popup.sync_revision(&ctx, 11);
        assert!(!popup.is_open());
    }
}
