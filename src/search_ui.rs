use crate::{
    document::{Lettering, SourceRegion},
    icons::{self, Icon},
    project::ProjectPage,
};
use eframe::egui::{self, Color32, Key, Rect, Sense, Stroke, StrokeKind, Vec2};
use std::collections::HashSet;
use uuid::Uuid;

pub const DISPLAY_LIMIT: usize = 500;
const MAX_REPLACED_TEXT_BYTES: usize = 1_000_000;
const MAX_TOTAL_REPLACED_BYTES: usize = 16_000_000;

const ACCENT_BLUE: Color32 = Color32::from_rgb(78, 161, 255);
const INPUT_BG: Color32 = Color32::from_rgb(67, 68, 74);
const INPUT_BORDER: Color32 = Color32::from_rgb(84, 86, 94);
const BUTTON_BG: Color32 = Color32::from_rgb(67, 68, 74);
const BUTTON_HOVER: Color32 = Color32::from_rgb(79, 81, 89);
const BUTTON_DISABLED_BG: Color32 = Color32::from_rgb(58, 60, 66);
const CARD_BG: Color32 = Color32::from_rgb(60, 62, 69);
const CARD_HOVER_BG: Color32 = Color32::from_rgb(67, 69, 77);
const CARD_SELECTED_BG: Color32 = Color32::from_rgb(47, 74, 114);
const ICON_ENABLED: Color32 = Color32::from_rgb(230, 232, 238);
const ICON_DISABLED: Color32 = Color32::from_rgb(112, 116, 126);
const META_TEXT: Color32 = Color32::from_rgb(154, 160, 174);
const HIT_HIGHLIGHT: Color32 = Color32::from_rgb(245, 184, 77);

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub enum SearchScope {
    #[default]
    Lettering,
    Source,
    All,
}

impl SearchScope {
    pub const ALL_VARIANTS: [Self; 3] = [Self::Lettering, Self::Source, Self::All];

    pub fn label(self) -> &'static str {
        match self {
            Self::Lettering => "ข้อความบนหน้า",
            Self::Source => "ข้อความต้นฉบับ",
            Self::All => "ทั้งหมด",
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum SearchMatchField {
    LetteringText,
    RegionSource,
    LetteringSource,
}

impl SearchMatchField {
    pub fn is_region(self) -> bool {
        matches!(self, Self::RegionSource)
    }

    fn label_th(self) -> &'static str {
        match self {
            Self::LetteringText => "ข้อความ",
            Self::RegionSource | Self::LetteringSource => "ต้นฉบับ",
        }
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct SearchMatch {
    pub page_id: Uuid,
    pub page_index: usize,
    pub page_name: String,
    pub object_id: Uuid,
    pub is_region: bool,
    pub field: SearchMatchField,
    pub item_index: usize,
    pub label: String,
    pub preview_before: String,
    pub preview_hit: String,
    pub preview_after: String,
    pub first_byte_offset: usize,
    pub occurrences: usize,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct TextChange {
    pub page_id: Uuid,
    pub object_id: Uuid,
    pub field: SearchMatchField,
    pub before: String,
    pub after: String,
    pub occurrences: usize,
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct ReplaceResult {
    pub changes: Vec<TextChange>,
    pub frames_changed: usize,
    pub occurrences_replaced: usize,
}

impl ReplaceResult {
    pub fn is_empty(&self) -> bool {
        self.changes.is_empty()
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum SearchAction {
    SelectMatch(SearchMatch),
    ReplaceNext(ReplaceResult),
    ReplaceOne(ReplaceResult),
    ReplaceAll(ReplaceResult),
}

#[derive(Clone, Debug)]
pub struct SearchState {
    pub query: String,
    pub replace_with: String,
    pub scope: SearchScope,
    pub case_sensitive: bool,
    pub matches: Vec<SearchMatch>,
    pub current_index: Option<usize>,
    pub current_occurrence_offset: usize,
    pub total_frames: usize,
    pub total_occurrences: usize,
    pub status: String,
}

impl Default for SearchState {
    fn default() -> Self {
        Self {
            query: String::new(),
            replace_with: String::new(),
            scope: SearchScope::Lettering,
            case_sensitive: false,
            matches: Vec::new(),
            current_index: None,
            current_occurrence_offset: 0,
            total_frames: 0,
            total_occurrences: 0,
            status: "พิมพ์คำหรือข้อความที่ต้องการค้นหา".to_owned(),
        }
    }
}

impl SearchState {
    #[allow(dead_code)]
    pub fn new() -> Self {
        Self::default()
    }

    pub fn reset(&mut self) {
        *self = Self::default();
    }

    pub fn current_match(&self) -> Option<&SearchMatch> {
        self.current_index.and_then(|idx| self.matches.get(idx))
    }

    pub fn search(&mut self, pages: &[ProjectPage]) {
        let prior = self
            .current_match()
            .map(|m| (m.page_id, m.object_id, m.field));

        self.matches.clear();
        self.total_frames = 0;
        self.total_occurrences = 0;
        self.current_index = None;
        self.current_occurrence_offset = 0;

        if self.query.is_empty() {
            self.status = "พิมพ์คำหรือข้อความที่ต้องการค้นหา".to_owned();
            return;
        }

        for (page_index, page) in pages.iter().enumerate() {
            for entry in collect_page_fields(page, self.scope) {
                let ranges = find_all_ranges(entry.value, &self.query, self.case_sensitive);
                if ranges.is_empty() {
                    continue;
                }
                let count = ranges.len();
                self.total_frames += 1;
                self.total_occurrences += count;

                if self.matches.len() >= DISPLAY_LIMIT {
                    continue;
                }

                let (first_start, first_end) = ranges[0];
                let (preview_before, preview_hit, preview_after) =
                    build_preview(entry.value, first_start, first_end);

                let label = format!(
                    "หน้า {} · {} · {} {} · {} จุด",
                    page_index + 1,
                    page.name,
                    entry.field.label_th(),
                    entry.item_index + 1,
                    count
                );

                self.matches.push(SearchMatch {
                    page_id: page.id,
                    page_index,
                    page_name: page.name.clone(),
                    object_id: entry.object_id,
                    is_region: entry.field.is_region(),
                    field: entry.field,
                    item_index: entry.item_index,
                    label,
                    preview_before,
                    preview_hit,
                    preview_after,
                    first_byte_offset: first_start,
                    occurrences: count,
                });
            }
        }

        if let Some((pid, oid, field)) = prior
            && let Some(idx) = self
                .matches
                .iter()
                .position(|m| m.page_id == pid && m.object_id == oid && m.field == field)
        {
            self.current_index = Some(idx);
            self.current_occurrence_offset = self.matches[idx].first_byte_offset;
        } else if !self.matches.is_empty() {
            self.current_index = Some(0);
            self.current_occurrence_offset = self.matches[0].first_byte_offset;
        }

        self.status = if self.total_occurrences == 0 {
            "ไม่พบข้อความที่ตรงกัน".to_owned()
        } else if self.total_frames > self.matches.len() {
            format!(
                "พบ {} จุด ใน {} กรอบ · แสดง {} รายการแรก",
                self.total_occurrences,
                self.total_frames,
                self.matches.len()
            )
        } else {
            format!(
                "พบ {} จุด ใน {} กรอบ",
                self.total_occurrences, self.total_frames
            )
        };
    }

    pub fn select_index(&mut self, index: usize) -> Option<&SearchMatch> {
        if index >= self.matches.len() {
            return None;
        }
        self.current_index = Some(index);
        self.current_occurrence_offset = self.matches[index].first_byte_offset;
        self.matches.get(index)
    }

    pub fn select_next(&mut self) -> Option<&SearchMatch> {
        if self.matches.is_empty() {
            self.current_index = None;
            return None;
        }
        let next = match self.current_index {
            Some(i) => (i + 1) % self.matches.len(),
            None => 0,
        };
        self.select_index(next)
    }

    pub fn select_prev(&mut self) -> Option<&SearchMatch> {
        if self.matches.is_empty() {
            self.current_index = None;
            return None;
        }
        let prev = match self.current_index {
            Some(i) => (i + self.matches.len() - 1) % self.matches.len(),
            None => self.matches.len() - 1,
        };
        self.select_index(prev)
    }

    pub fn prepare_replace_next(&self, pages: &[ProjectPage]) -> ReplaceResult {
        let Some(selected) = self.current_match() else {
            return ReplaceResult::default();
        };
        if self.query.is_empty() {
            return ReplaceResult::default();
        }
        let Some(page) = pages.iter().find(|p| p.id == selected.page_id) else {
            return ReplaceResult::default();
        };
        let Some(value) = lookup_field_value(page, selected.object_id, selected.field) else {
            return ReplaceResult::default();
        };

        let ranges = find_all_ranges(value, &self.query, self.case_sensitive);
        let Some(&(start, end)) = ranges
            .iter()
            .find(|&&(s, _)| s >= self.current_occurrence_offset)
            .or_else(|| ranges.first())
        else {
            return ReplaceResult::default();
        };

        let mut after = String::with_capacity(
            value.len().saturating_sub(end - start) + self.replace_with.len(),
        );
        after.push_str(&value[..start]);
        after.push_str(&self.replace_with);
        after.push_str(&value[end..]);

        if after == value || after.len() > MAX_REPLACED_TEXT_BYTES {
            return ReplaceResult::default();
        }

        ReplaceResult {
            changes: vec![TextChange {
                page_id: selected.page_id,
                object_id: selected.object_id,
                field: selected.field,
                before: value.to_owned(),
                after,
                occurrences: 1,
            }],
            frames_changed: 1,
            occurrences_replaced: 1,
        }
    }

    pub fn prepare_replace_one(&self, pages: &[ProjectPage]) -> ReplaceResult {
        let Some(selected) = self.current_match() else {
            return ReplaceResult::default();
        };
        if self.query.is_empty() {
            return ReplaceResult::default();
        }
        let Some(page) = pages.iter().find(|p| p.id == selected.page_id) else {
            return ReplaceResult::default();
        };
        let Some(value) = lookup_field_value(page, selected.object_id, selected.field) else {
            return ReplaceResult::default();
        };

        let Some((after, count)) =
            replace_all_in_str(value, &self.query, &self.replace_with, self.case_sensitive)
        else {
            return ReplaceResult::default();
        };
        if after == value || after.len() > MAX_REPLACED_TEXT_BYTES {
            return ReplaceResult::default();
        }

        ReplaceResult {
            changes: vec![TextChange {
                page_id: selected.page_id,
                object_id: selected.object_id,
                field: selected.field,
                before: value.to_owned(),
                after,
                occurrences: count,
            }],
            frames_changed: 1,
            occurrences_replaced: count,
        }
    }

    pub fn prepare_replace_all(&self, pages: &[ProjectPage]) -> ReplaceResult {
        if self.query.is_empty() {
            return ReplaceResult::default();
        }

        let mut result = ReplaceResult::default();
        let mut total_bytes = 0usize;

        for page in pages {
            for entry in collect_page_fields(page, self.scope) {
                let Some((after, count)) = replace_all_in_str(
                    entry.value,
                    &self.query,
                    &self.replace_with,
                    self.case_sensitive,
                ) else {
                    continue;
                };
                if after == entry.value || after.len() > MAX_REPLACED_TEXT_BYTES {
                    continue;
                }
                total_bytes = total_bytes.saturating_add(after.len());
                if total_bytes > MAX_TOTAL_REPLACED_BYTES {
                    break;
                }
                result.frames_changed += 1;
                result.occurrences_replaced += count;
                result.changes.push(TextChange {
                    page_id: page.id,
                    object_id: entry.object_id,
                    field: entry.field,
                    before: entry.value.to_owned(),
                    after,
                    occurrences: count,
                });
            }
        }

        result
    }
}

#[allow(dead_code)]
pub fn apply_changes(pages: &mut [ProjectPage], changes: &[TextChange]) -> usize {
    let mut applied = 0usize;
    for change in changes {
        let Some(page) = pages.iter_mut().find(|p| p.id == change.page_id) else {
            continue;
        };
        if apply_change_to_slices(&mut page.lettering, &mut page.regions, change) {
            applied += 1;
        }
    }
    applied
}

pub fn apply_change_to_slices(
    lettering: &mut [Lettering],
    regions: &mut [SourceRegion],
    change: &TextChange,
) -> bool {
    match change.field {
        SearchMatchField::LetteringText => {
            if let Some(item) = lettering.iter_mut().find(|l| l.id == change.object_id) {
                item.text = change.after.clone();
                return true;
            }
        }
        SearchMatchField::LetteringSource => {
            if let Some(item) = lettering.iter_mut().find(|l| l.id == change.object_id) {
                item.source = change.after.clone();
                return true;
            }
        }
        SearchMatchField::RegionSource => {
            if let Some(region) = regions.iter_mut().find(|r| r.id == change.object_id) {
                region.source = change.after.clone();
                if let Some(linked_id) = region.lettering_id
                    && let Some(item) = lettering.iter_mut().find(|l| l.id == linked_id)
                {
                    item.source = change.after.clone();
                }
                return true;
            }
        }
    }
    false
}

struct PageFieldEntry<'a> {
    object_id: Uuid,
    field: SearchMatchField,
    item_index: usize,
    value: &'a str,
}

fn collect_page_fields<'a>(page: &'a ProjectPage, scope: SearchScope) -> Vec<PageFieldEntry<'a>> {
    let mut entries = Vec::new();
    let include_source = matches!(scope, SearchScope::Source | SearchScope::All);
    let include_lettering = matches!(scope, SearchScope::Lettering | SearchScope::All);

    let mut linked_lettering: HashSet<Uuid> = HashSet::new();
    if include_source {
        for (idx, region) in page.regions.iter().enumerate() {
            if let Some(lid) = region.lettering_id {
                linked_lettering.insert(lid);
            }
            entries.push(PageFieldEntry {
                object_id: region.id,
                field: SearchMatchField::RegionSource,
                item_index: idx,
                value: &region.source,
            });
        }
        for (idx, item) in page.lettering.iter().enumerate() {
            if !linked_lettering.contains(&item.id) {
                entries.push(PageFieldEntry {
                    object_id: item.id,
                    field: SearchMatchField::LetteringSource,
                    item_index: idx,
                    value: &item.source,
                });
            }
        }
    }

    if include_lettering {
        for (idx, item) in page.lettering.iter().enumerate() {
            entries.push(PageFieldEntry {
                object_id: item.id,
                field: SearchMatchField::LetteringText,
                item_index: idx,
                value: &item.text,
            });
        }
    }

    entries
}

fn lookup_field_value(page: &ProjectPage, object_id: Uuid, field: SearchMatchField) -> Option<&str> {
    match field {
        SearchMatchField::LetteringText => page
            .lettering
            .iter()
            .find(|l| l.id == object_id)
            .map(|l| l.text.as_str()),
        SearchMatchField::LetteringSource => page
            .lettering
            .iter()
            .find(|l| l.id == object_id)
            .map(|l| l.source.as_str()),
        SearchMatchField::RegionSource => page
            .regions
            .iter()
            .find(|r| r.id == object_id)
            .map(|r| r.source.as_str()),
    }
}

fn find_all_ranges(haystack: &str, needle: &str, case_sensitive: bool) -> Vec<(usize, usize)> {
    if needle.is_empty() || haystack.is_empty() {
        return Vec::new();
    }
    if case_sensitive {
        return haystack
            .match_indices(needle)
            .map(|(start, slice)| (start, start + slice.len()))
            .collect();
    }

    let needle_lower = needle.to_lowercase();
    if needle_lower.is_empty() {
        return Vec::new();
    }

    // Build a lowercase copy alongside per-byte origin spans so every match maps
    // back to valid UTF-8 char boundaries in the original string.
    let mut lower = String::with_capacity(haystack.len());
    let mut byte_to_orig: Vec<(usize, usize)> = Vec::with_capacity(haystack.len());
    for (orig_start, ch) in haystack.char_indices() {
        let orig_end = orig_start + ch.len_utf8();
        for lower_ch in ch.to_lowercase() {
            let mut buf = [0u8; 4];
            let encoded = lower_ch.encode_utf8(&mut buf);
            lower.push_str(encoded);
            for _ in 0..encoded.len() {
                byte_to_orig.push((orig_start, orig_end));
            }
        }
    }

    let mut ranges = Vec::new();
    let mut cursor = 0usize;
    while cursor < lower.len() {
        let Some(rel) = lower[cursor..].find(&needle_lower) else {
            break;
        };
        let match_start = cursor + rel;
        let match_end = match_start + needle_lower.len();
        if match_start < byte_to_orig.len() && match_end > 0 && match_end <= byte_to_orig.len() {
            let orig_start = byte_to_orig[match_start].0;
            let orig_end = byte_to_orig[match_end - 1].1;
            if haystack.is_char_boundary(orig_start) && haystack.is_char_boundary(orig_end) {
                ranges.push((orig_start, orig_end));
            }
        }
        cursor = match_end;
    }
    ranges
}

fn replace_all_in_str(
    haystack: &str,
    needle: &str,
    replacement: &str,
    case_sensitive: bool,
) -> Option<(String, usize)> {
    let ranges = find_all_ranges(haystack, needle, case_sensitive);
    if ranges.is_empty() {
        return None;
    }
    let mut out = String::with_capacity(haystack.len());
    let mut last = 0usize;
    for &(start, end) in &ranges {
        if start < last {
            continue;
        }
        out.push_str(&haystack[last..start]);
        out.push_str(replacement);
        last = end;
    }
    out.push_str(&haystack[last..]);
    Some((out, ranges.len()))
}

fn build_preview(value: &str, hit_start: usize, hit_end: usize) -> (String, String, String) {
    let chars: Vec<(usize, char)> = value.char_indices().collect();
    let hit_char_start = chars
        .iter()
        .position(|&(b, _)| b >= hit_start)
        .unwrap_or(chars.len());
    let hit_char_end = chars
        .iter()
        .position(|&(b, _)| b >= hit_end)
        .unwrap_or(chars.len());

    let window_start = hit_char_start.saturating_sub(30);
    let window_end = (window_start + 160).min(chars.len()).max(hit_char_end);

    let sanitize = |slice: &[(usize, char)]| -> String {
        slice
            .iter()
            .map(|&(_, c)| if c == '\n' || c == '\r' { ' ' } else { c })
            .collect()
    };

    let before = sanitize(&chars[window_start..hit_char_start]);
    let hit = sanitize(&chars[hit_char_start..hit_char_end]);
    let after = sanitize(&chars[hit_char_end..window_end]);
    (before, hit, after)
}

pub fn search_panel_ui(
    ui: &mut egui::Ui,
    state: &mut SearchState,
    pages: &[ProjectPage],
) -> Option<SearchAction> {
    let mut action: Option<SearchAction> = None;
    let mut needs_search = false;

    // Handle F3 / Shift+F3 shortcuts while the search panel is shown.
    let (f3_pressed, shift_held) = ui.input(|i| (i.key_pressed(Key::F3), i.modifiers.shift));
    if f3_pressed && !state.matches.is_empty() {
        let selected = if shift_held {
            state.select_prev().cloned()
        } else {
            state.select_next().cloned()
        };
        if let Some(m) = selected {
            action = Some(SearchAction::SelectMatch(m));
        }
    }

    ui.vertical(|ui| {
        ui.spacing_mut().item_spacing.y = 8.0;

        ui.label(
            egui::RichText::new("ค้นหาและแทนที่")
                .strong()
                .size(14.0)
                .color(Color32::from_rgb(240, 242, 246)),
        );

        let query_resp = styled_search_input(ui, &mut state.query, "ค้นหาทั้งโปรเจกต์");
        if query_resp.changed() {
            needs_search = true;
        }
        if query_resp.lost_focus()
            && ui.input(|i| i.key_pressed(Key::Enter))
            && !state.matches.is_empty()
            && let Some(m) = state.select_next().cloned()
        {
            action = Some(SearchAction::SelectMatch(m));
        }

        let scope_before = state.scope;
        ui.scope(|ui| {
            apply_search_input_visuals(ui);
            ui.spacing_mut().button_padding = Vec2::new(10.0, 6.0);
            egui::ComboBox::from_id_salt("moxzk_search_scope")
                .width(ui.available_width())
                .height(32.0)
                .selected_text(state.scope.label())
                .show_ui(ui, |ui| {
                    for variant in SearchScope::ALL_VARIANTS {
                        ui.selectable_value(&mut state.scope, variant, variant.label());
                    }
                });
        });
        if state.scope != scope_before {
            needs_search = true;
        }

        ui.scope(|ui| {
            let visuals = &mut ui.visuals_mut().widgets;
            visuals.inactive.bg_fill = INPUT_BG;
            visuals.inactive.weak_bg_fill = INPUT_BG;
            visuals.inactive.bg_stroke = Stroke::new(1.0, INPUT_BORDER);
            visuals.hovered.bg_fill = BUTTON_HOVER;
            visuals.hovered.bg_stroke = Stroke::new(1.0, ACCENT_BLUE);
            visuals.active.bg_fill = ACCENT_BLUE;
            visuals.active.bg_stroke = Stroke::new(1.0, ACCENT_BLUE);
            if ui
                .checkbox(
                    &mut state.case_sensitive,
                    egui::RichText::new("ตรงตัวพิมพ์เล็ก–ใหญ่")
                        .size(13.0)
                        .color(Color32::from_rgb(232, 234, 240)),
                )
                .changed()
            {
                needs_search = true;
            }
        });

        if needs_search {
            state.search(pages);
        }

        styled_search_input(ui, &mut state.replace_with, "แทนที่ด้วย");

        let has_matches = !state.matches.is_empty();
        let has_selected = state.current_match().is_some();
        let can_replace = !state.query.is_empty() && has_matches;

        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
            let enabled = can_replace && has_selected;
            let btn = egui::Button::new(
                egui::RichText::new("แทนที่แล้วไปต่อ")
                    .size(12.5)
                    .color(if enabled {
                        Color32::from_rgb(236, 238, 244)
                    } else {
                        ICON_DISABLED
                    }),
            )
            .fill(if enabled {
                BUTTON_BG
            } else {
                BUTTON_DISABLED_BG
            })
            .stroke(Stroke::new(
                1.0,
                if enabled {
                    INPUT_BORDER
                } else {
                    Color32::from_rgb(66, 68, 75)
                },
            ))
            .corner_radius(6.0)
            .min_size(Vec2::new(112.0, 30.0));

            let replace_next_resp = ui
                .add_enabled(enabled, btn)
                .on_hover_text("แทนที่เฉพาะคำที่เลือก แล้วไปคำถัดไป")
                .on_disabled_hover_text("แทนที่เฉพาะคำที่เลือก แล้วไปคำถัดไป");
            if replace_next_resp.clicked() {
                let res = state.prepare_replace_next(pages);
                if !res.is_empty() {
                    action = Some(SearchAction::ReplaceNext(res));
                }
            }
        });

        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = 4.0;

            if search_icon_button(
                ui,
                can_replace && has_selected,
                "แทนที่ทุกจุดในกรอบที่เลือก · เลิกทำได้ในครั้งเดียว",
                Icon::ArrowRight,
            )
            .clicked()
            {
                let res = state.prepare_replace_one(pages);
                if !res.is_empty() {
                    action = Some(SearchAction::ReplaceOne(res));
                }
            }

            if search_icon_button(
                ui,
                can_replace,
                "แทนที่ทั้งหมดในโปรเจกต์ · รวมผลที่ไม่แสดง · เลิกทำได้ทั้งชุด",
                Icon::Layers,
            )
            .clicked()
            {
                let res = state.prepare_replace_all(pages);
                if !res.is_empty() {
                    action = Some(SearchAction::ReplaceAll(res));
                }
            }

            if search_icon_button(
                ui,
                has_matches,
                "ผลก่อนหน้า · Shift+F3",
                Icon::ArrowUp,
            )
            .clicked()
                && let Some(m) = state.select_prev().cloned()
            {
                action = Some(SearchAction::SelectMatch(m));
            }

            if search_icon_button(
                ui,
                has_matches,
                "ผลถัดไป · F3",
                Icon::ArrowDown,
            )
            .clicked()
                && let Some(m) = state.select_next().cloned()
            {
                action = Some(SearchAction::SelectMatch(m));
            }
        });

        ui.label(
            egui::RichText::new(&state.status)
                .color(META_TEXT)
                .size(12.0),
        );

        let mut clicked_index: Option<usize> = None;
        ui.with_layout(egui::Layout::bottom_up(egui::Align::LEFT), |ui| {
            ui.add_space(2.0);
            ui.label(
                egui::RichText::new(
                    "เลือกผลเพื่อไปยังกรอบ · เปิดคุณสมบัติเพื่อแก้ไข · Ctrl+Z ย้อนการแทนที่",
                )
                .color(META_TEXT)
                .size(11.5),
            );
            ui.add_space(6.0);

            let list_height = ui.available_height().max(80.0);
            ui.with_layout(egui::Layout::top_down(egui::Align::LEFT), |ui| {
                egui::ScrollArea::vertical()
                    .id_salt("moxzk_search_results")
                    .max_height(list_height)
                    .auto_shrink([false, false])
                    .show(ui, |ui| {
                        ui.spacing_mut().item_spacing.y = 6.0;
                        for (idx, item) in state.matches.iter().enumerate() {
                            let selected = state.current_index == Some(idx);
                            let row_resp = search_result_row(ui, item, selected);
                            if row_resp.clicked() {
                                clicked_index = Some(idx);
                            }
                        }
                    });
            });
        });

        if let Some(idx) = clicked_index
            && let Some(m) = state.select_index(idx).cloned()
        {
            action = Some(SearchAction::SelectMatch(m));
        }
    });

    action
}

fn apply_search_input_visuals(ui: &mut egui::Ui) {
    let visuals = ui.visuals_mut();
    visuals.extreme_bg_color = INPUT_BG;
    visuals.selection.stroke = Stroke::new(1.5, ACCENT_BLUE);
    visuals.widgets.inactive.bg_fill = INPUT_BG;
    visuals.widgets.inactive.weak_bg_fill = INPUT_BG;
    visuals.widgets.inactive.bg_stroke = Stroke::new(1.0, INPUT_BORDER);
    visuals.widgets.inactive.corner_radius = egui::CornerRadius::same(6);
    visuals.widgets.hovered.bg_fill = BUTTON_HOVER;
    visuals.widgets.hovered.weak_bg_fill = BUTTON_HOVER;
    visuals.widgets.hovered.bg_stroke = Stroke::new(1.0, ACCENT_BLUE);
    visuals.widgets.hovered.corner_radius = egui::CornerRadius::same(6);
    visuals.widgets.open.bg_fill = INPUT_BG;
    visuals.widgets.open.weak_bg_fill = INPUT_BG;
    visuals.widgets.open.bg_stroke = Stroke::new(1.5, ACCENT_BLUE);
    visuals.widgets.open.corner_radius = egui::CornerRadius::same(6);
}

fn styled_search_input(ui: &mut egui::Ui, value: &mut String, hint: &str) -> egui::Response {
    ui.scope(|ui| {
        apply_search_input_visuals(ui);
        ui.add_sized(
            Vec2::new(ui.available_width(), 32.0),
            egui::TextEdit::singleline(value)
                .hint_text(egui::RichText::new(hint).color(META_TEXT))
                .margin(egui::Margin::symmetric(10, 7))
                .char_limit(2000),
        )
    })
    .inner
}

fn search_result_row(ui: &mut egui::Ui, item: &SearchMatch, selected: bool) -> egui::Response {
    let available_w = ui.available_width();
    let card_id = ui.next_auto_id();
    let hovered = ui
        .ctx()
        .read_response(card_id)
        .is_some_and(|r| r.hovered());

    let (fill, stroke) = if selected {
        (CARD_SELECTED_BG, Stroke::new(1.0, ACCENT_BLUE))
    } else if hovered {
        (CARD_HOVER_BG, Stroke::new(1.0, INPUT_BORDER))
    } else {
        (CARD_BG, Stroke::new(1.0, Color32::from_rgb(70, 72, 80)))
    };

    let frame = egui::Frame::NONE
        .inner_margin(egui::Margin::symmetric(10, 7))
        .corner_radius(6.0)
        .fill(fill)
        .stroke(stroke);

    let inner = frame.show(ui, |ui| {
        ui.set_min_width((available_w - 20.0).max(40.0));
        ui.vertical(|ui| {
            ui.spacing_mut().item_spacing.y = 3.0;
            ui.label(
                egui::RichText::new(&item.label)
                    .color(if selected {
                        Color32::from_rgb(218, 232, 252)
                    } else {
                        META_TEXT
                    })
                    .size(11.5),
            );

            let mut job = egui::text::LayoutJob::default();
            let normal_fmt = egui::TextFormat {
                font_id: egui::FontId::proportional(13.0),
                color: Color32::from_rgb(236, 238, 244),
                ..Default::default()
            };
            let hit_fmt = egui::TextFormat {
                font_id: egui::FontId::proportional(13.0),
                color: HIT_HIGHLIGHT,
                background: Color32::from_rgba_unmultiplied(245, 184, 77, 32),
                ..Default::default()
            };
            if !item.preview_before.is_empty() {
                job.append(&item.preview_before, 0.0, normal_fmt.clone());
            }
            if !item.preview_hit.is_empty() {
                job.append(&item.preview_hit, 0.0, hit_fmt);
            }
            if !item.preview_after.is_empty() {
                job.append(&item.preview_after, 0.0, normal_fmt);
            }
            ui.label(job);
        });
    });

    ui.interact(inner.response.rect, card_id, Sense::click())
}

fn search_icon_button(
    ui: &mut egui::Ui,
    enabled: bool,
    tooltip: &str,
    icon: Icon,
) -> egui::Response {
    let sense = if enabled {
        Sense::click()
    } else {
        Sense::hover()
    };
    let (rect, response) = ui.allocate_exact_size(Vec2::splat(30.0), sense);
    if ui.is_rect_visible(rect) {
        let bg = if enabled && response.hovered() {
            BUTTON_HOVER
        } else {
            Color32::TRANSPARENT
        };
        ui.painter()
            .rect(rect, 6.0, bg, Stroke::NONE, StrokeKind::Inside);
        let fg = if enabled { ICON_ENABLED } else { ICON_DISABLED };
        let icon_rect = Rect::from_center_size(rect.center(), Vec2::splat(16.0));
        icons::sized_image(icon, 16.0)
            .tint(fg)
            .paint_at(ui, icon_rect);
    }
    response
        .on_hover_text(tooltip)
        .on_disabled_hover_text(tooltip)
        .accessible_name(tooltip)
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::{Rgba, RgbaImage};
    use tempfile::NamedTempFile;

    fn make_test_page(name: &str) -> ProjectPage {
        let file = NamedTempFile::with_suffix(".png").expect("temp png");
        let img = RgbaImage::from_pixel(4, 4, Rgba([255, 255, 255, 255]));
        img.save(file.path()).expect("save png");
        let mut page = ProjectPage::import(file.path()).expect("import page");
        page.name = name.to_owned();
        page
    }

    fn make_lettering(text: &str, source: &str) -> Lettering {
        let mut item = Lettering::at(100, 100, 10, 10);
        item.text = text.to_owned();
        item.source = source.to_owned();
        item
    }

    fn make_region(source: &str, lettering_id: Option<Uuid>) -> SourceRegion {
        SourceRegion {
            id: Uuid::new_v4(),
            x: 10,
            y: 10,
            width: 40,
            height: 20,
            source: source.to_owned(),
            lettering_id,
            detection: None,
        }
    }

    #[test]
    fn thai_and_english_search_with_case_sensitivity() {
        let mut page = make_test_page("page-1.png");
        page.lettering.push(make_lettering(
            "สักครู่นะ Hello world, HELLO again!",
            "Wait a moment",
        ));
        page.lettering
            .push(make_lettering("กำลังไปหาสักครู่", "Coming soon"));

        let pages = vec![page];

        // Thai search
        let mut state = SearchState::new();
        state.scope = SearchScope::Lettering;
        state.query = "สักครู่".to_owned();
        state.search(&pages);
        assert_eq!(state.total_frames, 2);
        assert_eq!(state.total_occurrences, 2);
        assert_eq!(state.matches[0].preview_hit, "สักครู่");
        assert_eq!(state.matches[1].preview_hit, "สักครู่");

        // Case-insensitive English search
        state.query = "hello".to_owned();
        state.case_sensitive = false;
        state.search(&pages);
        assert_eq!(state.total_frames, 1);
        assert_eq!(state.total_occurrences, 2);
        assert_eq!(state.matches[0].preview_hit, "Hello");

        // Case-sensitive English search
        state.case_sensitive = true;
        state.search(&pages);
        assert_eq!(state.total_frames, 0);
        assert_eq!(state.total_occurrences, 0);

        state.query = "HELLO".to_owned();
        state.search(&pages);
        assert_eq!(state.total_frames, 1);
        assert_eq!(state.total_occurrences, 1);
        assert_eq!(state.matches[0].preview_hit, "HELLO");

        // Next / prev navigation wraps around
        state.query = "สักครู่".to_owned();
        state.case_sensitive = false;
        state.search(&pages);
        assert_eq!(state.current_index, Some(0));
        state.select_next();
        assert_eq!(state.current_index, Some(1));
        state.select_next();
        assert_eq!(state.current_index, Some(0));
        state.select_prev();
        assert_eq!(state.current_index, Some(1));
    }

    #[test]
    fn linked_source_is_deduplicated_and_counted_once() {
        let mut page = make_test_page("page-linked.png");
        let linked_lettering = make_lettering("รอสักครู่", "Please wait.");
        let linked_region = make_region("Please wait.", Some(linked_lettering.id));
        let unlinked_lettering = make_lettering("ไม่ต้องรอ", "Please wait here.");

        page.lettering.push(linked_lettering);
        page.lettering.push(unlinked_lettering);
        page.regions.push(linked_region.clone());

        let pages = vec![page];

        let mut state = SearchState::new();
        state.scope = SearchScope::Source;
        state.query = "Please wait".to_owned();
        state.search(&pages);

        // Linked region counts once (linked lettering's source is skipped),
        // plus the unlinked lettering's source counts once = 2 total frames, 2 occurrences.
        assert_eq!(state.total_frames, 2);
        assert_eq!(state.total_occurrences, 2);
        assert_eq!(state.matches[0].object_id, linked_region.id);
        assert_eq!(state.matches[0].field, SearchMatchField::RegionSource);
        assert_eq!(state.matches[1].field, SearchMatchField::LetteringSource);
    }

    #[test]
    fn replace_one_and_replace_all_produce_clean_change_descriptors() {
        let mut page1 = make_test_page("p1.png");
        let l1 = make_lettering("cat and CAT", "src cat");
        let r1 = make_region("src cat", Some(l1.id));
        page1.lettering.push(l1);
        page1.regions.push(r1);

        let mut page2 = make_test_page("p2.png");
        page2.lettering.push(make_lettering("one cat", ""));

        let mut pages = vec![page1, page2];

        let mut state = SearchState::new();
        state.scope = SearchScope::Lettering;
        state.query = "cat".to_owned();
        state.replace_with = "dog".to_owned();
        state.case_sensitive = false;
        state.search(&pages);
        assert_eq!(state.total_frames, 2);
        assert_eq!(state.total_occurrences, 3);

        // Replace next replaces only the first occurrence in the selected frame.
        let next_res = state.prepare_replace_next(&pages);
        assert_eq!(next_res.frames_changed, 1);
        assert_eq!(next_res.occurrences_replaced, 1);
        assert_eq!(next_res.changes[0].after, "dog and CAT");

        // Replace one replaces all occurrences in the selected frame only.
        let one_res = state.prepare_replace_one(&pages);
        assert_eq!(one_res.frames_changed, 1);
        assert_eq!(one_res.occurrences_replaced, 2);
        assert_eq!(one_res.changes[0].after, "dog and dog");

        // Replace all across Scope::All replaces lettering + deduplicated source once.
        state.scope = SearchScope::All;
        state.search(&pages);
        let all_res = state.prepare_replace_all(&pages);
        assert_eq!(all_res.frames_changed, 3);
        assert_eq!(all_res.occurrences_replaced, 4);

        let applied = apply_changes(&mut pages, &all_res.changes);
        assert_eq!(applied, 3);
        assert_eq!(pages[0].lettering[0].text, "dog and dog");
        assert_eq!(pages[0].regions[0].source, "src dog");
        assert_eq!(pages[0].lettering[0].source, "src dog");
        assert_eq!(pages[1].lettering[0].text, "one dog");
    }
}
