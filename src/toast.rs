use eframe::egui::{self, Color32, Key, Modifiers, Order, Pos2, Rect, RichText, Stroke, Vec2};
use std::{
    collections::VecDeque,
    time::{Duration, Instant},
};

const HISTORY_LIMIT: usize = 32;
const VISIBLE_LIMIT: usize = 2;
const OVERLAY_MARGIN: f32 = 12.0;
const OVERLAY_TOP_GAP: f32 = 8.0;
const MAX_TOAST_WIDTH: f32 = 420.0;
const HISTORY_WIDTH: f32 = 360.0;
const HISTORY_MAX_HEIGHT: f32 = 360.0;
const DETAILS_WIDTH: f32 = 440.0;
const DETAILS_MAX_HEIGHT: f32 = 220.0;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(super) enum ToastKind {
    Info,
    Success,
    Warning,
    Error,
}

impl ToastKind {
    pub(super) fn label(self) -> &'static str {
        match self {
            Self::Info => "ข้อมูล",
            Self::Success => "สำเร็จ",
            Self::Warning => "คำเตือน",
            Self::Error => "ข้อผิดพลาด",
        }
    }

    pub(super) fn accent_color(self) -> Color32 {
        match self {
            Self::Info => Color32::from_rgb(107, 159, 255),
            Self::Success => Color32::from_rgb(82, 196, 125),
            Self::Warning => Color32::from_rgb(245, 184, 76),
            Self::Error => Color32::from_rgb(238, 102, 102),
        }
    }

    pub(super) fn surface_color(self) -> Color32 {
        match self {
            Self::Info => Color32::from_rgb(33, 44, 62),
            Self::Success => Color32::from_rgb(31, 52, 41),
            Self::Warning => Color32::from_rgb(59, 48, 30),
            Self::Error => Color32::from_rgb(62, 34, 37),
        }
    }

    pub(super) fn default_lifetime(self) -> Option<Duration> {
        match self {
            Self::Info => Some(Duration::from_secs(5)),
            Self::Success => Some(Duration::from_secs(4)),
            Self::Warning | Self::Error => None,
        }
    }

    fn is_urgent(self) -> bool {
        matches!(self, Self::Warning | Self::Error)
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub(super) struct ToastEntry {
    pub(super) id: u64,
    pub(super) kind: ToastKind,
    pub(super) title: String,
    pub(super) detail: Option<String>,
    #[allow(dead_code)]
    pub(super) created_at: Instant,
    pub(super) expires_at: Option<Instant>,
}

impl ToastEntry {
    pub(super) fn has_detail(&self) -> bool {
        self.detail
            .as_deref()
            .is_some_and(|text| !text.trim().is_empty())
    }

    fn is_expired(&self, now: Instant) -> bool {
        self.expires_at.is_some_and(|expires_at| now >= expires_at)
    }
}

pub(super) struct ToastHost {
    next_id: u64,
    active: VecDeque<ToastEntry>,
    history: VecDeque<ToastEntry>,
    history_limit: usize,
    visible_limit: usize,
    suspended: bool,
    history_open: bool,
    detail_toast_id: Option<u64>,
    detail_from_history: bool,
    previous_focus: Option<egui::Id>,
    detail_return_focus: Option<egui::Id>,
    #[allow(dead_code)]
    last_banner_rect: Option<Rect>,
    #[allow(dead_code)]
    last_details_rect: Option<Rect>,
    #[allow(dead_code)]
    last_history_rect: Option<Rect>,
}

impl Default for ToastHost {
    fn default() -> Self {
        Self {
            next_id: 1,
            active: VecDeque::new(),
            history: VecDeque::new(),
            history_limit: HISTORY_LIMIT,
            visible_limit: VISIBLE_LIMIT,
            suspended: false,
            history_open: false,
            detail_toast_id: None,
            detail_from_history: false,
            previous_focus: None,
            detail_return_focus: None,
            last_banner_rect: None,
            last_details_rect: None,
            last_history_rect: None,
        }
    }
}

impl ToastHost {
    pub(super) fn publish(
        &mut self,
        kind: ToastKind,
        title: impl Into<String>,
        detail: Option<String>,
    ) -> u64 {
        self.publish_at(kind, title, detail, Instant::now())
    }

    fn publish_at(
        &mut self,
        kind: ToastKind,
        title: impl Into<String>,
        detail: Option<String>,
        now: Instant,
    ) -> u64 {
        let title = title.into();
        let detail = detail.filter(|text| !text.trim().is_empty());

        if kind.is_urgent()
            && let Some(existing) = self
                .active
                .iter()
                .find(|entry| entry.kind == kind && entry.title == title && entry.detail == detail)
        {
            return existing.id;
        }

        let id = self.next_id;
        self.next_id += 1;
        let entry = ToastEntry {
            id,
            kind,
            title,
            detail,
            created_at: now,
            expires_at: kind.default_lifetime().map(|lifetime| now + lifetime),
        };

        self.history.push_front(entry.clone());
        while self.history.len() > self.history_limit {
            self.history.pop_back();
        }

        if kind.is_urgent() && self.active.len() >= self.visible_limit {
            let insert_at = self
                .active
                .iter()
                .enumerate()
                .skip(self.visible_limit)
                .find(|(_, item)| !item.kind.is_urgent())
                .map(|(index, _)| index)
                .unwrap_or(self.active.len());
            self.active.insert(insert_at, entry);
        } else {
            self.active.push_back(entry);
        }

        while self.active.len() > self.history_limit {
            let drop_at = self
                .active
                .iter()
                .position(|item| !item.kind.is_urgent())
                .unwrap_or(0);
            self.active.remove(drop_at);
        }

        id
    }

    pub(super) fn handle_escape(&mut self, ctx: &egui::Context) -> bool {
        if self.suspended || (!self.history_open && self.detail_toast_id.is_none()) {
            return false;
        }
        if !ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Escape)) {
            return false;
        }

        if self.detail_toast_id.is_some() && self.detail_from_history && self.history_open {
            self.close_details(ctx);
            return true;
        }
        if self.detail_toast_id.is_some() {
            self.close_details(ctx);
            return true;
        }
        if self.history_open {
            self.close_history(ctx);
            return true;
        }
        false
    }

    pub(super) fn history_button(&mut self, ui: &mut egui::Ui) -> egui::Response {
        let prior_focus = ui.ctx().memory(|memory| memory.focused());
        let label = if self.history.is_empty() {
            "แจ้งเตือน".to_string()
        } else {
            format!("แจ้งเตือน ({})", self.history.len())
        };
        let mut text = RichText::new(label);
        if let Some(latest) = self.active.front().or_else(|| self.history.front())
            && latest.kind.is_urgent()
        {
            text = text.color(latest.kind.accent_color());
        }
        let response = ui.add(egui::Button::selectable(self.history_open, text));
        if response.clicked() {
            if self.history_open {
                self.close_history(ui.ctx());
            } else {
                self.open_history_with_focus(ui.ctx(), prior_focus.or(Some(response.id)));
            }
        }
        response
    }

    pub(super) fn show_overlay(&mut self, ctx: &egui::Context, top_anchor: f32, modal_open: bool) {
        self.suspended = modal_open;
        self.last_banner_rect = None;
        self.last_details_rect = None;
        self.last_history_rect = None;
        if self.suspended {
            return;
        }

        let now = Instant::now();
        self.prune_expired(now);

        if self.history_open {
            self.show_history_popup(ctx, top_anchor);
        } else if let Some(detail_id) = self.detail_toast_id {
            self.show_details_popup(ctx, top_anchor, detail_id);
        } else {
            self.show_banners(ctx, top_anchor, now);
        }
    }

    fn prune_expired(&mut self, now: Instant) {
        if self.suspended {
            return;
        }
        let pinned_id = self.detail_toast_id;
        self.active
            .retain(|entry| pinned_id == Some(entry.id) || !entry.is_expired(now));
    }

    fn dismiss(&mut self, id: u64) {
        self.active.retain(|entry| entry.id != id);
    }

    fn find_entry(&self, id: u64) -> Option<&ToastEntry> {
        self.history
            .iter()
            .find(|entry| entry.id == id)
            .or_else(|| self.active.iter().find(|entry| entry.id == id))
    }

    pub(super) fn open_history(&mut self, ctx: &egui::Context) {
        self.open_history_with_focus(ctx, None);
    }

    fn open_history_with_focus(&mut self, ctx: &egui::Context, fallback_focus: Option<egui::Id>) {
        if !self.history_open && self.detail_toast_id.is_none() {
            self.previous_focus = fallback_focus.or_else(|| ctx.memory(|memory| memory.focused()));
        }
        self.history_open = true;
        self.detail_toast_id = None;
        self.detail_from_history = false;
        self.detail_return_focus = None;
    }

    fn close_history(&mut self, ctx: &egui::Context) {
        self.history_open = false;
        self.detail_toast_id = None;
        self.detail_from_history = false;
        self.detail_return_focus = None;
        self.restore_focus(ctx);
    }

    fn open_details(
        &mut self,
        ctx: &egui::Context,
        id: u64,
        from_history: bool,
        return_focus: Option<egui::Id>,
    ) {
        if self.find_entry(id).is_none() {
            return;
        }
        if !self.history_open && self.detail_toast_id.is_none() {
            self.previous_focus = ctx.memory(|memory| memory.focused());
        }
        self.detail_toast_id = Some(id);
        self.detail_from_history = from_history;
        self.detail_return_focus = if from_history { return_focus } else { None };
    }

    fn close_details(&mut self, ctx: &egui::Context) {
        let returning_to_history = self.detail_from_history && self.history_open;
        self.detail_toast_id = None;
        self.detail_from_history = false;
        if returning_to_history {
            if let Some(target) = self.detail_return_focus.take() {
                ctx.memory_mut(|memory| memory.request_focus(target));
            }
        } else {
            self.detail_return_focus = None;
            self.restore_focus(ctx);
        }
    }

    fn restore_focus(&mut self, ctx: &egui::Context) {
        if let Some(id) = self.previous_focus.take() {
            ctx.memory_mut(|memory| memory.request_focus(id));
        }
    }

    fn overlay_origin(ctx: &egui::Context, top_anchor: f32, width: f32) -> Pos2 {
        let screen = ctx.content_rect();
        let x = (screen.right() - width - OVERLAY_MARGIN).max(screen.left() + OVERLAY_MARGIN);
        let y = (top_anchor + OVERLAY_TOP_GAP).max(screen.top() + OVERLAY_TOP_GAP);
        Pos2::new(x, y)
    }

    fn show_banners(&mut self, ctx: &egui::Context, top_anchor: f32, now: Instant) {
        if self.active.is_empty() {
            return;
        }

        let visible: Vec<ToastEntry> = self
            .active
            .iter()
            .take(self.visible_limit)
            .cloned()
            .collect();

        if let Some(soonest) = visible
            .iter()
            .filter_map(|entry| entry.expires_at)
            .filter_map(|expires_at| expires_at.checked_duration_since(now))
            .min()
        {
            ctx.request_repaint_after(soonest);
        }

        let screen = ctx.content_rect();
        let width = (screen.width() - OVERLAY_MARGIN * 2.0).clamp(220.0, MAX_TOAST_WIDTH);
        let pos = Self::overlay_origin(ctx, top_anchor, width);

        let mut open_detail_for = None;
        let mut dismiss_id = None;

        let area = egui::Area::new(egui::Id::unique("toast-banners"))
            .order(Order::Foreground)
            .fixed_pos(pos)
            .show(ctx, |ui| {
                ui.set_width(width);
                ui.spacing_mut().item_spacing = Vec2::new(6.0, 8.0);
                for entry in &visible {
                    let accent = entry.kind.accent_color();
                    egui::Frame::popup(ui.style())
                        .fill(entry.kind.surface_color())
                        .stroke(Stroke::new(1.0, accent))
                        .inner_margin(egui::Margin::symmetric(12, 10))
                        .show(ui, |ui| {
                            ui.set_width((width - 24.0).max(160.0));
                            ui.horizontal(|ui| {
                                ui.label(RichText::new(entry.kind.label()).strong().color(accent));
                                ui.with_layout(
                                    egui::Layout::right_to_left(egui::Align::Center),
                                    |ui| {
                                        if ui.small_button("✕").clicked() {
                                            dismiss_id = Some(entry.id);
                                        }
                                        if entry.has_detail()
                                            && ui.small_button("ดูรายละเอียด").clicked()
                                        {
                                            open_detail_for = Some(entry.id);
                                        }
                                    },
                                );
                            });
                            ui.label(RichText::new(&entry.title).strong());
                        });
                }
            });

        self.last_banner_rect = Some(area.response.rect);

        if let Some(id) = dismiss_id {
            self.dismiss(id);
        }
        if let Some(id) = open_detail_for {
            self.open_details(ctx, id, false, None);
        }
    }

    fn show_history_popup(&mut self, ctx: &egui::Context, top_anchor: f32) {
        let screen = ctx.content_rect();
        let width = (screen.width() - OVERLAY_MARGIN * 2.0).clamp(220.0, HISTORY_WIDTH);
        let max_height = (screen.height() - top_anchor - 48.0).clamp(140.0, HISTORY_MAX_HEIGHT);
        let pos = Self::overlay_origin(ctx, top_anchor, width);

        let mut close_all = false;
        let mut back_to_list = false;
        let mut open_detail: Option<(u64, egui::Id)> = None;

        let active_detail = if self.detail_from_history {
            self.detail_toast_id
                .and_then(|id| self.find_entry(id).cloned())
        } else {
            None
        };
        let entries: Vec<ToastEntry> = self.history.iter().cloned().collect();

        let area = egui::Area::new(egui::Id::unique("toast-history-popup"))
            .order(Order::Foreground)
            .fixed_pos(pos)
            .show(ctx, |ui| {
                egui::Frame::popup(ui.style())
                    .inner_margin(egui::Margin::same(10))
                    .show(ui, |ui| {
                        ui.set_width((width - 20.0).max(180.0));
                        if let Some(entry) = &active_detail {
                            ui.horizontal(|ui| {
                                if ui.small_button("‹ กลับไปที่การแจ้งเตือน").clicked()
                                {
                                    back_to_list = true;
                                }
                                ui.with_layout(
                                    egui::Layout::right_to_left(egui::Align::Center),
                                    |ui| {
                                        if ui.small_button("ปิด").clicked() {
                                            close_all = true;
                                        }
                                    },
                                );
                            });
                            ui.separator();
                            let accent = entry.kind.accent_color();
                            ui.label(RichText::new(entry.kind.label()).strong().color(accent));
                            ui.label(RichText::new(&entry.title).strong());
                            ui.add_space(4.0);
                            egui::ScrollArea::vertical()
                                .id_salt(("toast-history-detail-scroll", entry.id))
                                .max_height((max_height - 90.0).max(80.0))
                                .auto_shrink([false, true])
                                .show(ui, |ui| {
                                    if let Some(detail) = &entry.detail {
                                        ui.label(detail);
                                    }
                                });
                        } else {
                            ui.horizontal(|ui| {
                                ui.label(RichText::new("ประวัติการแจ้งเตือน").strong());
                                ui.with_layout(
                                    egui::Layout::right_to_left(egui::Align::Center),
                                    |ui| {
                                        if ui.small_button("ปิด").clicked() {
                                            close_all = true;
                                        }
                                    },
                                );
                            });
                            ui.separator();
                            egui::ScrollArea::vertical()
                                .id_salt("toast-history-scroll")
                                .max_height(max_height)
                                .auto_shrink([false, true])
                                .show(ui, |ui| {
                                    if entries.is_empty() {
                                        ui.weak("ยังไม่มีการแจ้งเตือน");
                                        return;
                                    }
                                    for entry in &entries {
                                        let accent = entry.kind.accent_color();
                                        egui::Frame::new()
                                            .fill(entry.kind.surface_color())
                                            .stroke(Stroke::new(1.0, accent))
                                            .inner_margin(egui::Margin::symmetric(8, 6))
                                            .show(ui, |ui| {
                                                ui.set_width((width - 44.0).max(150.0));
                                                ui.horizontal(|ui| {
                                                    ui.label(
                                                        RichText::new(entry.kind.label())
                                                            .strong()
                                                            .color(accent),
                                                    );
                                                    ui.with_layout(
                                                        egui::Layout::right_to_left(
                                                            egui::Align::Center,
                                                        ),
                                                        |ui| {
                                                            if entry.has_detail() {
                                                                let btn = ui
                                                                    .push_id(entry.id, |ui| {
                                                                        ui.small_button(
                                                                            "ดูรายละเอียด",
                                                                        )
                                                                    })
                                                                    .inner;
                                                                if btn.clicked() {
                                                                    open_detail =
                                                                        Some((entry.id, btn.id));
                                                                }
                                                            }
                                                        },
                                                    );
                                                });
                                                ui.label(&entry.title);
                                            });
                                        ui.add_space(6.0);
                                    }
                                });
                        }
                    });
            });

        self.last_history_rect = Some(area.response.rect);

        if close_all {
            self.close_history(ctx);
        } else if back_to_list {
            self.close_details(ctx);
        } else if let Some((id, btn_id)) = open_detail {
            self.open_details(ctx, id, true, Some(btn_id));
        }
    }

    fn show_details_popup(&mut self, ctx: &egui::Context, top_anchor: f32, id: u64) {
        let Some(entry) = self.find_entry(id).cloned() else {
            self.close_details(ctx);
            return;
        };

        let screen = ctx.content_rect();
        let width = (screen.width() - OVERLAY_MARGIN * 2.0).clamp(240.0, DETAILS_WIDTH);
        let max_height = (screen.height() - top_anchor - 96.0).clamp(100.0, DETAILS_MAX_HEIGHT);
        let pos = Self::overlay_origin(ctx, top_anchor, width);
        let accent = entry.kind.accent_color();
        let mut close = false;

        let area = egui::Area::new(egui::Id::unique("toast-details-popup"))
            .order(Order::Foreground)
            .fixed_pos(pos)
            .show(ctx, |ui| {
                egui::Frame::popup(ui.style())
                    .fill(entry.kind.surface_color())
                    .stroke(Stroke::new(1.0, accent))
                    .inner_margin(egui::Margin::same(12))
                    .show(ui, |ui| {
                        let inner_width = (width - 26.0).max(180.0);
                        ui.set_min_width(inner_width);
                        ui.set_max_width(inner_width);
                        ui.horizontal(|ui| {
                            ui.label(RichText::new(entry.kind.label()).strong().color(accent));
                            ui.with_layout(
                                egui::Layout::right_to_left(egui::Align::Center),
                                |ui| {
                                    if ui.small_button("ปิด").clicked() {
                                        close = true;
                                    }
                                },
                            );
                        });
                        ui.label(RichText::new(&entry.title).strong());
                        ui.separator();
                        egui::ScrollArea::vertical()
                            .id_salt(("toast-detail-scroll", entry.id))
                            .max_width(inner_width)
                            .max_height(max_height)
                            .auto_shrink([false, true])
                            .show(ui, |ui| {
                                ui.set_max_width(inner_width);
                                if let Some(detail) = &entry.detail {
                                    ui.add(egui::Label::new(detail).wrap());
                                }
                            });
                    });
            });

        self.last_details_rect = Some(area.response.rect);

        if close {
            self.close_details(ctx);
        }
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
    fn toast_kinds_have_distinct_colors_labels_and_lifetimes() {
        let kinds = [
            ToastKind::Info,
            ToastKind::Success,
            ToastKind::Warning,
            ToastKind::Error,
        ];
        for i in 0..kinds.len() {
            assert!(!kinds[i].label().is_empty());
            for j in (i + 1)..kinds.len() {
                assert_ne!(kinds[i].label(), kinds[j].label());
                assert_ne!(kinds[i].accent_color(), kinds[j].accent_color());
                assert_ne!(kinds[i].surface_color(), kinds[j].surface_color());
            }
        }
        assert!(ToastKind::Info.default_lifetime().is_some());
        assert!(ToastKind::Success.default_lifetime().is_some());
        assert!(ToastKind::Warning.default_lifetime().is_none());
        assert!(ToastKind::Error.default_lifetime().is_none());
    }

    #[test]
    fn bounded_history_keeps_recent_entries_and_merges_urgent_duplicates() {
        let mut host = ToastHost::default();
        let start = Instant::now();
        for index in 0..(HISTORY_LIMIT + 10) {
            host.publish_at(
                ToastKind::Info,
                format!("แจ้งเตือนที่ {index}"),
                None,
                start + Duration::from_millis(index as u64),
            );
        }
        assert_eq!(host.history.len(), HISTORY_LIMIT);
        assert_eq!(
            host.history.front().unwrap().title,
            format!("แจ้งเตือนที่ {}", HISTORY_LIMIT + 9)
        );
        assert_eq!(host.history.back().unwrap().title, "แจ้งเตือนที่ 10");

        let warn_id = host.publish_at(
            ToastKind::Warning,
            "บันทึกไม่สำเร็จ",
            Some("เลือกโฟลเดอร์อื่น".into()),
            start,
        );
        let duplicate_id = host.publish_at(
            ToastKind::Warning,
            "บันทึกไม่สำเร็จ",
            Some("เลือกโฟลเดอร์อื่น".into()),
            start,
        );
        assert_eq!(warn_id, duplicate_id);

        host.dismiss(warn_id);
        assert!(!host.active.iter().any(|entry| entry.id == warn_id));
        assert!(host.history.iter().any(|entry| entry.id == warn_id));
    }

    #[test]
    fn info_and_success_expire_while_warning_error_and_open_details_persist() {
        let mut host = ToastHost::default();
        let t0 = Instant::now();
        let info_id = host.publish_at(ToastKind::Info, "ข้อมูล", Some("รายละเอียด".into()), t0);
        let success_id = host.publish_at(ToastKind::Success, "บันทึกแล้ว", None, t0);
        let warn_id = host.publish_at(ToastKind::Warning, "มีจุดต้องตรวจ", None, t0);
        let error_id = host.publish_at(ToastKind::Error, "ล้มเหลว", None, t0);

        host.detail_toast_id = Some(info_id);
        host.prune_expired(t0 + Duration::from_secs(10));
        assert!(host.active.iter().any(|entry| entry.id == info_id));
        assert!(!host.active.iter().any(|entry| entry.id == success_id));
        assert!(host.active.iter().any(|entry| entry.id == warn_id));
        assert!(host.active.iter().any(|entry| entry.id == error_id));

        host.detail_toast_id = None;
        host.prune_expired(t0 + Duration::from_secs(10));
        assert!(!host.active.iter().any(|entry| entry.id == info_id));
        assert_eq!(host.history.len(), 4);
    }

    #[test]
    fn modal_suspension_hides_banners_without_losing_history_or_stealing_escape() {
        let ctx = egui::Context::default();
        let mut host = ToastHost::default();
        host.publish(
            ToastKind::Error,
            "เกิดข้อผิดพลาด",
            Some("รายละเอียดข้อผิดพลาด".into()),
        );
        host.publish(ToastKind::Success, "บันทึกแล้ว", None);

        let mut output = ctx.run_ui(screen_input(Vec2::new(800.0, 520.0), vec![]), |ui| {
            host.show_overlay(ui.ctx(), 32.0, false);
        });
        output.textures_delta.clear();
        assert!(!host.suspended);
        assert!(host.last_banner_rect.is_some());

        let mut modal_escape_handled = false;
        let mut output = ctx.run_ui(
            screen_input(Vec2::new(800.0, 520.0), vec![key_event(Key::Escape)]),
            |ui| {
                host.show_overlay(ui.ctx(), 32.0, true);
                modal_escape_handled = host.handle_escape(ui.ctx());
            },
        );
        output.textures_delta.clear();
        assert!(host.suspended);
        assert!(host.last_banner_rect.is_none());
        assert!(!modal_escape_handled);
        assert_eq!(host.active.len(), 2);
        assert_eq!(host.history.len(), 2);

        let mut output = ctx.run_ui(screen_input(Vec2::new(800.0, 520.0), vec![]), |ui| {
            host.show_overlay(ui.ctx(), 32.0, false);
        });
        output.textures_delta.clear();
        assert!(!host.suspended);
        assert!(host.last_banner_rect.is_some());
        assert_eq!(host.active.len(), 2);
        assert_eq!(host.history.len(), 2);
    }

    #[test]
    fn overlay_does_not_shift_workspace_layout() {
        let ctx = egui::Context::default();
        let mut host = ToastHost::default();

        let mut layout_before = Rect::NOTHING;
        let mut output = ctx.run_ui(screen_input(Vec2::new(900.0, 600.0), vec![]), |ui| {
            let top = egui::Panel::top("test-top").show(ui, |ui| {
                host.history_button(ui);
            });
            let central = egui::CentralPanel::default().show(ui, |ui| {
                ui.label("canvas");
            });
            layout_before = central.response.rect;
            host.show_overlay(ui.ctx(), top.response.rect.bottom(), false);
        });
        output.textures_delta.clear();

        host.publish(
            ToastKind::Warning,
            "นำเข้าได้ 8 จาก 10 ไฟล์",
            Some("page-09.png เปิดอ่านไม่ได้".into()),
        );
        host.publish(ToastKind::Info, "กำลังประมวลผล", None);

        let mut layout_after = Rect::NOTHING;
        let mut output = ctx.run_ui(screen_input(Vec2::new(900.0, 600.0), vec![]), |ui| {
            let top = egui::Panel::top("test-top").show(ui, |ui| {
                host.history_button(ui);
            });
            let central = egui::CentralPanel::default().show(ui, |ui| {
                ui.label("canvas");
            });
            layout_after = central.response.rect;
            host.show_overlay(ui.ctx(), top.response.rect.bottom(), false);
        });
        output.textures_delta.clear();

        assert_eq!(layout_before, layout_after);
        assert!(host.last_banner_rect.is_some());
    }

    #[test]
    fn scrollable_details_stays_bounded_for_long_detail_text() {
        let ctx = egui::Context::default();
        let mut host = ToastHost::default();
        let long_detail = (1..=40)
            .map(|line| format!("รายละเอียดบรรทัดที่ {line}: page-{line:02}.png เปิดอ่านไม่ได้"))
            .collect::<Vec<_>>()
            .join("\n");
        let id = host.publish(ToastKind::Error, "นำเข้าไฟล์ไม่สำเร็จ", Some(long_detail));

        let mut output = ctx.run_ui(screen_input(Vec2::new(800.0, 520.0), vec![]), |ui| {
            host.open_details(ui.ctx(), id, false, None);
            host.show_overlay(ui.ctx(), 32.0, false);
        });
        output.textures_delta.clear();

        let rect = host
            .last_details_rect
            .expect("details popup should be rendered");
        assert!(rect.width() <= DETAILS_WIDTH + 1.0);
        assert!(rect.height() <= DETAILS_MAX_HEIGHT + 120.0);
        assert!(rect.top() >= 32.0);
    }

    #[test]
    fn escape_closes_history_and_details_and_restores_previous_focus() {
        let ctx = egui::Context::default();
        let mut host = ToastHost::default();
        let id = host.publish(
            ToastKind::Warning,
            "บางขั้นตอนไม่สำเร็จ",
            Some("รายละเอียดขั้นตอนที่ 1\nรายละเอียดขั้นตอนที่ 2".into()),
        );

        let anchor_id = egui::Id::unique("test-canvas-focus");
        let row_btn_id = egui::Id::unique("test-history-row-detail-btn");
        let popup_focus_id = egui::Id::unique("test-popup-inner-focus");

        // Establish initial focus on anchor_id.
        let mut output = ctx.run_ui(screen_input(Vec2::new(800.0, 520.0), vec![]), |ui| {
            ui.ctx()
                .memory_mut(|memory| memory.request_focus(anchor_id));
        });
        output.textures_delta.clear();
        assert!(ctx.memory(|memory| memory.has_focus(anchor_id)));

        // Open history from anchor_id, then open details from history.
        host.open_history_with_focus(&ctx, None);
        assert!(host.history_open);
        assert_eq!(host.previous_focus, Some(anchor_id));
        host.open_details(&ctx, id, true, Some(row_btn_id));
        assert_eq!(host.detail_toast_id, Some(id));
        assert!(host.detail_from_history);

        // Move focus inside popup so we verify Escape restores it.
        let mut output = ctx.run_ui(screen_input(Vec2::new(800.0, 520.0), vec![]), |ui| {
            ui.ctx()
                .memory_mut(|memory| memory.request_focus(popup_focus_id));
            host.show_overlay(ui.ctx(), 32.0, false);
        });
        output.textures_delta.clear();
        assert!(ctx.memory(|memory| memory.has_focus(popup_focus_id)));

        // First Escape returns from details to history and restores row button focus.
        let mut consumed = false;
        let mut leaked_escape = true;
        let mut output = ctx.run_ui(
            screen_input(Vec2::new(800.0, 520.0), vec![key_event(Key::Escape)]),
            |ui| {
                consumed = host.handle_escape(ui.ctx());
                leaked_escape = ui.input(|input| input.key_pressed(Key::Escape));
                host.show_overlay(ui.ctx(), 32.0, false);
            },
        );
        output.textures_delta.clear();
        assert!(consumed);
        assert!(!leaked_escape);
        assert!(host.history_open);
        assert!(host.detail_toast_id.is_none());
        assert!(ctx.memory(|memory| memory.has_focus(row_btn_id)));

        // Second Escape closes history and restores original anchor_id focus.
        let mut consumed = false;
        let mut leaked_escape = true;
        let mut output = ctx.run_ui(
            screen_input(Vec2::new(800.0, 520.0), vec![key_event(Key::Escape)]),
            |ui| {
                consumed = host.handle_escape(ui.ctx());
                leaked_escape = ui.input(|input| input.key_pressed(Key::Escape));
                host.show_overlay(ui.ctx(), 32.0, false);
            },
        );
        output.textures_delta.clear();
        assert!(consumed);
        assert!(!leaked_escape);
        assert!(!host.history_open);
        assert!(ctx.memory(|memory| memory.has_focus(anchor_id)));

        // Standalone details popup opened from a banner also restores anchor_id on Escape.
        host.open_details(&ctx, id, false, None);
        assert_eq!(host.previous_focus, Some(anchor_id));
        let mut output = ctx.run_ui(screen_input(Vec2::new(800.0, 520.0), vec![]), |ui| {
            ui.ctx()
                .memory_mut(|memory| memory.request_focus(popup_focus_id));
            host.show_overlay(ui.ctx(), 32.0, false);
        });
        output.textures_delta.clear();
        assert!(ctx.memory(|memory| memory.has_focus(popup_focus_id)));

        let mut consumed = false;
        let mut output = ctx.run_ui(
            screen_input(Vec2::new(800.0, 520.0), vec![key_event(Key::Escape)]),
            |ui| {
                consumed = host.handle_escape(ui.ctx());
                host.show_overlay(ui.ctx(), 32.0, false);
            },
        );
        output.textures_delta.clear();
        assert!(consumed);
        assert!(host.detail_toast_id.is_none());
        assert!(ctx.memory(|memory| memory.has_focus(anchor_id)));
    }
}
