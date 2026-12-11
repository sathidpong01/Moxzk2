use super::{Editor, InspectorTab, ProjectChange, ViewTool, background, egui, take_result};
use crate::{
    document::{self, Lettering, PixelRect, SourceRegion},
    project,
};
use egui::{Color32, Id, Key, Modifiers, Rect, RichText, Ui};
use std::{
    collections::{HashMap, HashSet},
    ops::Range,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::Receiver,
    },
    time::{Duration, Instant},
};
use uuid::Uuid;

const DISPLAY_LIMIT: usize = 500;
const QUERY_LIMIT: usize = 2_000;
const DEBOUNCE: Duration = Duration::from_millis(180);

#[derive(Clone, Copy, Default, PartialEq, Eq)]
enum Field {
    Source,
    #[default]
    Lettering,
}

impl Field {
    fn label(self) -> &'static str {
        match self {
            Self::Source => "ต้นฉบับ",
            Self::Lettering => "ข้อความบนหน้า",
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Target {
    Region(Uuid),
    Lettering(Uuid),
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct Location {
    page: Uuid,
    target: Target,
}

#[derive(Clone, Default, PartialEq, Eq)]
struct Options {
    text: String,
    field: Field,
    match_case: bool,
}

#[derive(Clone, PartialEq, Eq)]
struct Stamp {
    options: Options,
    history: u64,
    pages: Vec<Uuid>,
}

struct Match {
    location: Location,
    label: String,
    preview: String,
    hit: Range<usize>,
    first_offset: usize,
}

#[derive(Default)]
struct Results {
    frames: usize,
    occurrences: usize,
    rows: Vec<Match>,
}

struct Work<T> {
    cancel: Arc<AtomicBool>,
    rx: Receiver<Result<T, String>>,
}

impl<T> Drop for Work<T> {
    fn drop(&mut self) {
        self.cancel.store(true, Ordering::Relaxed);
    }
}

type Highlights = HashMap<Uuid, Vec<([f32; 4], usize)>>;

#[derive(Default)]
pub(super) struct Search {
    options: Options,
    stamp: Option<Stamp>,
    due: Option<Instant>,
    job: Option<Work<Results>>,
    replacement: String,
    replacing: Option<(Stamp, Work<Replacement>)>,
    continuation: Option<(Options, Continuation)>,
    offset: usize,
    results: Results,
    error: Option<String>,
    selected: Option<Location>,
    pending: Option<Location>,
    pub reveal: Option<(Uuid, PixelRect)>,
    scroll: bool,
    focus: bool,
    highlight_page: Option<Uuid>,
    canvas_targets: Vec<Target>,
    highlights: Highlights,
}

fn fields<'a>(
    field: Field,
    regions: &'a [SourceRegion],
    lettering: &'a [Lettering],
) -> impl Iterator<Item = (Target, usize, &'a str)> {
    let linked: HashSet<_> = if field == Field::Source {
        regions
            .iter()
            .filter_map(|region| region.lettering_id)
            .collect()
    } else {
        HashSet::new()
    };
    regions
        .iter()
        .enumerate()
        .filter_map(move |(index, region)| {
            (field == Field::Source).then_some((
                Target::Region(region.id),
                index,
                region.source.as_str(),
            ))
        })
        .chain(
            lettering
                .iter()
                .enumerate()
                .filter_map(move |(index, frame)| {
                    (!linked.contains(&frame.id)).then_some((
                        Target::Lettering(frame.id),
                        index,
                        if field == Field::Source {
                            frame.source.as_str()
                        } else {
                            frame.text.as_str()
                        },
                    ))
                }),
        )
}

fn ordinal_upper(character: char) -> char {
    let mut upper = character.to_uppercase();
    let first = upper.next().unwrap_or(character);
    if upper.next().is_some() {
        character
    } else {
        first
    }
}

struct Needle {
    folded: String,
    match_case: bool,
}

impl Needle {
    fn new(query: &str, match_case: bool) -> Self {
        Self {
            folded: if match_case {
                query.to_owned()
            } else {
                query.chars().map(ordinal_upper).collect()
            },
            match_case,
        }
    }

    fn matches(&self, text: &str, mut found: impl FnMut(Range<usize>)) {
        if self.folded.is_empty() {
            return;
        }
        if self.match_case {
            for (start, hit) in text.match_indices(&self.folded) {
                found(start..start + hit.len());
            }
            return;
        }
        let mut folded = String::with_capacity(text.len());
        let mut offsets = Vec::new();
        for (original, character) in text.char_indices() {
            let upper = ordinal_upper(character);
            if upper.len_utf8() != character.len_utf8() && offsets.is_empty() {
                offsets.extend(
                    text[..original]
                        .char_indices()
                        .map(|(index, _)| (index, index)),
                );
            }
            if !offsets.is_empty() || upper.len_utf8() != character.len_utf8() {
                offsets.push((folded.len(), original));
            }
            folded.push(upper);
        }
        if !offsets.is_empty() {
            offsets.push((folded.len(), text.len()));
        }
        let original = |offset| {
            if offsets.is_empty() {
                offset
            } else {
                offsets[offsets
                    .binary_search_by_key(&offset, |&(folded, _)| folded)
                    .expect("substring aligns with folded characters")]
                .1
            }
        };
        for (start, hit) in folded.match_indices(&self.folded) {
            found(original(start)..original(start + hit.len()));
        }
    }
}

struct PageText {
    id: Uuid,
    name: String,
    values: Vec<(Target, usize, String)>,
}

fn search(pages: Vec<PageText>, options: &Options, cancel: &AtomicBool) -> Results {
    let needle = Needle::new(&options.text, options.match_case);
    let mut results = Results::default();
    for (page_index, page) in pages.into_iter().enumerate() {
        for (target, index, text) in page.values {
            if cancel.load(Ordering::Relaxed) {
                return Results::default();
            }
            let mut count = 0;
            let mut first = None;
            needle.matches(&text, |range| {
                count += 1;
                if first.is_none() {
                    first = Some(range);
                }
            });
            let Some(first) = first else { continue };
            results.occurrences += count;
            results.frames += 1;
            if results.rows.len() == DISPLAY_LIMIT {
                continue;
            }
            let start = text[..first.start]
                .char_indices()
                .rev()
                .nth(29)
                .map_or(0, |(index, _)| index);
            let end = text[start..]
                .char_indices()
                .nth(160)
                .map_or(text.len(), |(index, _)| start + index);
            let field = if matches!(target, Target::Region(_)) {
                "ต้นฉบับ"
            } else {
                options.field.label()
            };
            results.rows.push(Match {
                location: Location {
                    page: page.id,
                    target,
                },
                label: format!(
                    "หน้า {} · {} · {field} {} · {count} จุด",
                    page_index + 1,
                    page.name,
                    index + 1
                ),
                preview: text[start..end].replace(['\r', '\n'], " "),
                hit: first.start - start..first.end.min(end) - start,
                first_offset: first.start,
            });
        }
    }
    results
}

#[derive(Clone, Copy)]
enum ReplaceMode {
    One(Location, usize),
    Frame(Location),
    All,
}

struct Continuation {
    location: Location,
    row: usize,
    from: usize,
}

struct TextSwap {
    location: Location,
    before: String,
    after: String,
}

pub(super) struct TextChange {
    field: Field,
    values: Vec<TextSwap>,
}

impl TextChange {
    pub fn remove_page(&mut self, page: Uuid) {
        self.values.retain(|value| value.location.page != page);
    }

    pub fn is_empty(&self) -> bool {
        self.values.is_empty()
    }
}

struct Replacement {
    change: TextChange,
    occurrences: usize,
    continuation: Option<Continuation>,
}

fn prepare_replacement(
    pages: Vec<PageText>,
    options: &Options,
    mode: ReplaceMode,
    replacement: &str,
    selected_row: usize,
    cancel: &AtomicBool,
) -> document::Result<Replacement> {
    const MAX_CHANGED_BYTES: usize = 16 * 1024 * 1024;
    let needle = Needle::new(&options.text, options.match_case);
    let mut plan = Replacement {
        change: TextChange {
            field: options.field,
            values: Vec::new(),
        },
        occurrences: 0,
        continuation: None,
    };
    let mut changed_bytes = 0;
    for page in pages {
        for (target, _, text) in page.values {
            if cancel.load(Ordering::Relaxed) {
                return Err("ยกเลิกการแทนที่".into());
            }
            let location = Location {
                page: page.id,
                target,
            };
            if matches!(mode, ReplaceMode::One(wanted, _) | ReplaceMode::Frame(wanted) if wanted != location)
            {
                continue;
            }
            let mut ranges = Vec::new();
            needle.matches(&text, |hit| {
                if !matches!(mode, ReplaceMode::One(_, offset) if hit.start != offset) {
                    ranges.push(hit);
                }
            });
            if ranges.is_empty() {
                continue;
            }
            let length = text.len() - ranges.iter().map(Range::len).sum::<usize>()
                + ranges.len() * replacement.len();
            let field_limit = if options.field == Field::Source {
                document::MAX_SOURCE_TEXT
            } else {
                document::MAX_TEXT
            };
            if length > field_limit * 4 {
                return Err("ข้อความหลังแทนที่ยาวเกินขีดจำกัดของกรอบ".into());
            }
            let mut next = String::with_capacity(length);
            let mut start = 0;
            for hit in &ranges {
                next.push_str(&text[start..hit.start]);
                next.push_str(replacement);
                start = hit.end;
            }
            next.push_str(&text[start..]);
            if let ReplaceMode::One(_, offset) = mode {
                plan.continuation = Some(Continuation {
                    location,
                    row: selected_row,
                    from: offset + replacement.len(),
                });
            }
            if next == text {
                continue;
            }
            let valid = if options.field == Field::Source {
                document::valid_source_text(&next)
            } else {
                next.chars().count() <= document::MAX_TEXT
            };
            changed_bytes += next.len() + text.len();
            if !valid || changed_bytes > MAX_CHANGED_BYTES {
                return Err("ผลแทนที่เกินขีดจำกัด · ลดข้อความแทนที่หรือทำทีละกรอบ".into());
            }
            plan.occurrences += ranges.len();
            plan.change.values.push(TextSwap {
                location,
                before: text,
                after: next,
            });
        }
    }
    Ok(plan)
}

impl Editor {
    pub(super) fn open_search(&mut self) {
        self.cancel_drag();
        self.paint.cancel();
        self.end_edit();
        self.cancel_workflow_issue_reveal();
        self.inspector_tab = InspectorTab::Search;
        self.search.focus = true;
    }

    fn search_is_current(&self) -> bool {
        self.search.stamp.as_ref().is_some_and(|stamp| {
            stamp.options == self.search.options
                && stamp.history == self.history_order
                && stamp
                    .pages
                    .iter()
                    .copied()
                    .eq(self.pages.iter().map(|page| page.id))
        })
    }

    fn search_snapshot(&self, field: Field) -> Vec<PageText> {
        self.pages
            .iter()
            .map(|page| {
                let (regions, lettering) = if Some(page.id) == self.current_page() {
                    (&self.regions, &self.lettering)
                } else {
                    (&page.regions, &page.lettering)
                };
                PageText {
                    id: page.id,
                    name: page.name.clone(),
                    values: fields(field, regions, lettering)
                        .filter(|(_, _, value)| !value.is_empty())
                        .map(|(target, index, value)| (target, index, value.to_owned()))
                        .collect(),
                }
            })
            .collect()
    }

    pub(super) fn refresh_search(&mut self, ctx: &egui::Context) {
        if self.inspector_tab != InspectorTab::Search || self.opening.is_some() {
            self.search.job = None;
            self.search.due = None;
            self.search.pending = None;
            self.search.reveal = None;
            self.search.stamp = None;
            self.search.highlight_page = None;
            self.search.highlights.clear();
            return;
        }
        let now = Instant::now();
        if !self.search_is_current() {
            self.search.stamp = Some(Stamp {
                options: self.search.options.clone(),
                history: self.history_order,
                pages: self.pages.iter().map(|page| page.id).collect(),
            });
            self.search.results = Results::default();
            self.search.error = None;
            self.search.job = None;
            self.search.pending = None;
            self.search.reveal = None;
            self.search.highlight_page = None;
            self.search.highlights.clear();
            self.search.due = (!self.search.options.text.is_empty()).then_some(now + DEBOUNCE);
            if self.search.options.text.is_empty() {
                self.search.selected = None;
            }
        }
        if let Some(due) = self.search.due {
            if now < due {
                ctx.request_repaint_after(due - now);
            } else {
                self.search.due = None;
                let options = self.search.options.clone();
                let pages = self.search_snapshot(options.field);
                let cancel = Arc::new(AtomicBool::new(false));
                let signal = Arc::clone(&cancel);
                self.search.job = Some(Work {
                    cancel,
                    rx: background(ctx, move || Ok(search(pages, &options, &signal))),
                });
            }
        }
        if let Some(result) = self
            .search
            .job
            .as_ref()
            .and_then(|job| take_result(&job.rx))
        {
            self.search.job = None;
            match result {
                Ok(results) => {
                    self.search.selected = self.search.selected.filter(|location| {
                        results.rows.iter().any(|row| row.location == *location)
                    });
                    self.search.scroll = self.search.selected.is_some();
                    self.search.results = results;
                    if let Some((options, continuation)) = self.search.continuation.take()
                        && options == self.search.options
                    {
                        self.continue_replacement(ctx, continuation);
                    } else if let Some(row) = self
                        .search
                        .results
                        .rows
                        .iter()
                        .find(|row| Some(row.location) == self.search.selected)
                    {
                        self.search.offset = row.first_offset;
                    }
                }
                Err(error) => self.search.error = Some(error),
            }
        }
    }

    pub(super) fn search_shortcuts(&mut self, ctx: &egui::Context) -> bool {
        if ctx.input_mut(|input| input.consume_key(Modifiers::CTRL, Key::F)) {
            self.open_search();
            return true;
        }
        if self.inspector_tab == InspectorTab::Search {
            if ctx.input_mut(|input| input.consume_key(Modifiers::SHIFT, Key::F3)) {
                self.step_search(ctx, -1);
                return true;
            }
            if ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::F3)) {
                self.step_search(ctx, 1);
                return true;
            }
        }
        false
    }

    fn step_search(&mut self, ctx: &egui::Context, direction: isize) {
        let rows = &self.search.results.rows;
        let count = rows.len();
        if count == 0 {
            return;
        }
        let index = match rows
            .iter()
            .position(|row| Some(row.location) == self.search.selected)
        {
            Some(index) => (index as isize + direction).rem_euclid(count as isize) as usize,
            None if direction < 0 => count - 1,
            None => 0,
        };
        self.reveal_search_result(ctx, rows[index].location);
    }

    fn reveal_search_result(&mut self, ctx: &egui::Context, location: Location) {
        self.cancel_drag();
        self.paint.cancel();
        self.end_edit();
        if self.search.replacing.is_some()
            || self.opening.is_some()
            || self.saving.is_some()
            || self.exporting.is_some()
            || !self.search_is_current()
        {
            return;
        }
        self.cancel_workflow_issue_reveal();
        self.search.selected = Some(location);
        if let Some(row) = self
            .search
            .results
            .rows
            .iter()
            .find(|row| row.location == location)
        {
            self.search.offset = row.first_offset;
        }
        self.search.scroll = true;
        self.search.pending = Some(location);
        self.wanted_page = (self.current_page() != Some(location.page)).then_some(location.page);
        if self.wanted_page.is_some() {
            self.start_page_load(ctx);
        } else {
            self.focus_search_result(location.page);
        }
    }

    pub(super) fn focus_search_result(&mut self, page: Uuid) {
        let Some(location) = self.search.pending.take() else {
            return;
        };
        if location.page != page
            || self.inspector_tab != InspectorTab::Search
            || !self.search_is_current()
        {
            return;
        }
        let bounds = match location.target {
            Target::Region(id) => {
                let Some(index) = self.region_index(id) else {
                    return;
                };
                let bounds = self.regions[index].bounds();
                self.select_region(id, false);
                bounds
            }
            Target::Lettering(id) => {
                let Some(index) = self.lettering_index(id) else {
                    return;
                };
                let frame = &self.lettering[index];
                let bounds = PixelRect {
                    x: frame.x,
                    y: frame.y,
                    width: frame.width,
                    height: frame.height,
                };
                self.tool = ViewTool::Select;
                self.select_lettering(Some(id), false);
                bounds
            }
        };
        self.search.reveal = Some((page, bounds));
    }

    fn text_at(&self, field: Field, location: Location) -> Option<&str> {
        let page = self.pages.iter().find(|page| page.id == location.page)?;
        let (regions, lettering) = if self.current_page() == Some(location.page) {
            (&self.regions, &self.lettering)
        } else {
            (&page.regions, &page.lettering)
        };
        match location.target {
            Target::Region(id) => regions
                .iter()
                .find(|region| region.id == id)
                .map(|region| region.source.as_str()),
            Target::Lettering(id) => {
                let frame = lettering.iter().find(|frame| frame.id == id)?;
                match field {
                    Field::Source
                        if regions.iter().any(|region| region.lettering_id == Some(id)) =>
                    {
                        None
                    }
                    Field::Source => Some(frame.source.as_str()),
                    Field::Lettering => Some(frame.text.as_str()),
                }
            }
        }
    }

    pub(super) fn validate_text_change(&self, change: &TextChange) -> document::Result<()> {
        let mut delta = 0isize;
        for edit in &change.values {
            if self.text_at(change.field, edit.location) != Some(edit.before.as_str()) {
                let name = self
                    .pages
                    .iter()
                    .find(|page| page.id == edit.location.page)
                    .map_or("ไม่พบหน้า", |page| page.name.as_str());
                return Err(format!("ข้อความในหน้า {name} เปลี่ยนแล้ว · ตรวจหน้านั้นก่อนลองอีกครั้ง").into());
            }
            delta += edit.after.len() as isize - edit.before.len() as isize;
        }
        let current = self.current_edits();
        let total: usize = self
            .pages
            .iter()
            .map(|page| {
                current
                    .filter(|(id, _)| *id == page.id)
                    .map_or_else(|| page.edits(), |(_, edits)| edits)
                    .text_bytes()
            })
            .sum();
        project::check_text_budget(total.saturating_add_signed(delta))
    }

    pub(super) fn swap_project_text(&mut self, mut change: TextChange) -> TextChange {
        let current = self.current_page();
        for edit in &mut change.values {
            let (regions, lettering) = if Some(edit.location.page) == current {
                (&mut self.regions, &mut self.lettering)
            } else {
                let page = self
                    .pages
                    .iter_mut()
                    .find(|page| page.id == edit.location.page)
                    .expect("validated text page");
                (&mut page.regions, &mut page.lettering)
            };
            let slot = match edit.location.target {
                Target::Region(id) => {
                    &mut regions
                        .iter_mut()
                        .find(|region| region.id == id)
                        .expect("validated region")
                        .source
                }
                Target::Lettering(id) => {
                    let frame = lettering
                        .iter_mut()
                        .find(|frame| frame.id == id)
                        .expect("validated frame");
                    if change.field == Field::Source {
                        &mut frame.source
                    } else {
                        &mut frame.text
                    }
                }
            };
            slot.clone_from(&edit.after);
            std::mem::swap(&mut edit.before, &mut edit.after);
        }
        self.remember_edits();
        self.relayout = true;
        self.invalidate_stale_detection();
        self.invalidate_stale_ocr();
        self.invalidate_batch_detection();
        self.invalidate_ocr_batch();
        self.invalidate_clean_batch();
        change
    }

    fn start_replacement(&mut self, ctx: &egui::Context, mode: ReplaceMode) {
        self.cancel_drag();
        self.paint.cancel();
        self.end_edit();
        if self.file_operation_running()
            || !self.search_is_current()
            || self.search.replacing.is_some()
            || self.search.results.frames == 0
        {
            return;
        }
        let stamp = self
            .search
            .stamp
            .as_ref()
            .expect("search stamp checked")
            .clone();
        let pages = self.search_snapshot(stamp.options.field);
        let row = self
            .search
            .results
            .rows
            .iter()
            .position(|row| Some(row.location) == self.search.selected)
            .unwrap_or(0);
        let options = stamp.options.clone();
        let replacement = self.search.replacement.clone();
        let cancel = Arc::new(AtomicBool::new(false));
        let signal = Arc::clone(&cancel);
        self.search.replacing = Some((
            stamp,
            Work {
                cancel,
                rx: background(ctx, move || {
                    prepare_replacement(pages, &options, mode, &replacement, row, &signal)
                }),
            },
        ));
    }

    fn cancel_replacement(&mut self) {
        self.search.replacing = None;
        self.message("ยกเลิกการแทนที่ข้อความ", false);
    }

    pub(super) fn poll_replacement(&mut self, ctx: &egui::Context) {
        if self.search.replacing.is_none() {
            return;
        }
        if self.inspector_tab != InspectorTab::Search
            || ctx.input_mut(|input| input.consume_key(Modifiers::NONE, Key::Escape))
        {
            self.cancel_replacement();
            return;
        }
        let Some(result) = self
            .search
            .replacing
            .as_ref()
            .and_then(|(_, job)| take_result(&job.rx))
        else {
            return;
        };
        let (stamp, _) = self.search.replacing.take().unwrap();
        if self.file_operation_running()
            || self.drag.is_some()
            || self.paint.active()
            || self.pending_edit.is_some()
            || !self.search_is_current()
            || self.search.stamp.as_ref() != Some(&stamp)
        {
            self.message("ข้อมูลเปลี่ยนระหว่างเตรียมแทนที่ · ค้นหาแล้วลองใหม่", true);
            return;
        }
        let plan = match result {
            Ok(plan) => plan,
            Err(error) => {
                self.message(error, true);
                return;
            }
        };
        if let Err(error) = self.validate_text_change(&plan.change) {
            self.message(error.to_string(), true);
            return;
        }
        if !plan.change.is_empty() {
            let count = plan.change.values.len();
            let inverse = self.swap_project_text(plan.change);
            for history in self.histories.values_mut() {
                history.redo.clear();
            }
            let order = self.next_history_order();
            self.push_project_change(order, ProjectChange::Text(inverse));
            self.message(
                format!(
                    "แทนที่ {} จุดใน {count} กรอบแล้ว · Ctrl+Z ย้อนทั้งชุด",
                    plan.occurrences
                ),
                false,
            );
        } else if plan.continuation.is_none() {
            self.message("ไม่มีข้อความที่ต้องเปลี่ยน", false);
        }
        if let Some(continuation) = plan.continuation {
            self.search.continuation = Some((stamp.options, continuation));
            self.search.stamp = None;
        }
    }

    fn continue_replacement(&mut self, ctx: &egui::Context, continuation: Continuation) {
        let options = &self.search.options;
        let matching = self
            .search
            .results
            .rows
            .iter()
            .position(|item| item.location == continuation.location);
        if let Some(index) = matching
            && let Some(text) = self.text_at(options.field, continuation.location)
        {
            let mut next = None;
            Needle::new(&options.text, options.match_case).matches(text, |hit| {
                if hit.start >= continuation.from && next.is_none() {
                    next = Some(hit.start);
                }
            });
            if let Some(offset) = next {
                let location = self.search.results.rows[index].location;
                self.reveal_search_result(ctx, location);
                self.search.offset = offset;
                return;
            }
        }
        let rows = &self.search.results.rows;
        if !rows.is_empty() {
            let next = matching.map_or(continuation.row, |index| index + 1) % rows.len();
            self.reveal_search_result(ctx, rows[next].location);
        }
    }

    pub(super) fn search_panel(&mut self, ui: &mut Ui) {
        ui.heading("ค้นหาและแทนที่");
        let query = ui
            .add(
                egui::TextEdit::singleline(&mut self.search.options.text)
                    .id(Id::unique("search-query"))
                    .hint_text("ค้นหาทั้งโปรเจกต์")
                    .desired_width(f32::INFINITY)
                    .char_limit(QUERY_LIMIT),
            )
            .accessible_name("คำค้นหา");
        if std::mem::take(&mut self.search.focus) {
            query.request_focus();
            if let Some(mut state) = egui::TextEdit::load_state(ui.ctx(), query.id) {
                state
                    .cursor
                    .set_char_range(Some(egui::text::CCursorRange::select_all_str(
                        &self.search.options.text,
                    )));
                egui::TextEdit::store_state(ui.ctx(), query.id, state);
            }
        }
        egui::ComboBox::from_label("ค้นใน")
            .selected_text(self.search.options.field.label())
            .show_ui(ui, |ui| {
                for field in [Field::Source, Field::Lettering] {
                    ui.selectable_value(&mut self.search.options.field, field, field.label());
                }
            });
        ui.checkbox(&mut self.search.options.match_case, "ตรงตัวพิมพ์เล็ก–ใหญ่");
        self.refresh_search(ui.ctx());
        let results = &self.search.results;
        let enabled = self.search.replacing.is_none() && !results.rows.is_empty();
        ui.add_enabled(
            self.search.replacing.is_none(),
            egui::TextEdit::singleline(&mut self.search.replacement)
                .id(Id::unique("search-replacement"))
                .hint_text("แทนที่ด้วย")
                .char_limit(QUERY_LIMIT)
                .desired_width(f32::INFINITY),
        )
        .accessible_name("ข้อความแทนที่");
        let actions = self.search.replacing.is_none()
            && self.search_is_current()
            && !self.file_operation_running();
        let target = self.search.selected;
        if self.search.replacing.is_some() {
            if ui.button("ยกเลิกการแทนที่").clicked() {
                self.cancel_replacement();
            }
        } else {
            if ui
                .add_enabled(
                    actions && target.is_some(),
                    egui::Button::new("แทนที่แล้วไปต่อ"),
                )
                .clicked()
                && let Some(target) = target
            {
                self.start_replacement(ui.ctx(), ReplaceMode::One(target, self.search.offset));
            }
            ui.horizontal(|ui| {
                if ui
                    .add_enabled(actions && target.is_some(), egui::Button::new("แทนที่ในกรอบ"))
                    .clicked()
                    && let Some(target) = target
                {
                    self.start_replacement(ui.ctx(), ReplaceMode::Frame(target));
                }
                if ui
                    .add_enabled(actions && enabled, egui::Button::new("แทนที่ทั้งหมด"))
                    .clicked()
                {
                    self.start_replacement(ui.ctx(), ReplaceMode::All);
                }
            });
        }
        let mut step = 0;
        ui.horizontal(|ui| {
            if ui
                .add_enabled(enabled, egui::Button::new("ก่อนหน้า"))
                .on_hover_text("Shift+F3")
                .clicked()
            {
                step = -1;
            }
            if ui
                .add_enabled(enabled, egui::Button::new("ถัดไป"))
                .on_hover_text("F3")
                .clicked()
            {
                step = 1;
            }
        });
        if step != 0 {
            self.step_search(ui.ctx(), step);
        }
        let results = &self.search.results;
        let status = if self.search.options.text.is_empty() {
            "พิมพ์คำหรือข้อความที่ต้องการค้นหา".into()
        } else if self.search.replacing.is_some() {
            "กำลังเตรียมแทนที่…".into()
        } else if self.search.due.is_some() || self.search.job.is_some() {
            "กำลังค้นหา…".into()
        } else if let Some(error) = &self.search.error {
            format!("ค้นหาไม่สำเร็จ · {error}")
        } else if results.frames > DISPLAY_LIMIT {
            format!(
                "พบ {} จุด ใน {} กรอบ · แสดง {DISPLAY_LIMIT} กรอบแรก",
                results.occurrences, results.frames
            )
        } else {
            format!("พบ {} จุด ใน {} กรอบ", results.occurrences, results.frames)
        };
        ui.label(status);
        let mut picked = None;
        let scroll = std::mem::take(&mut self.search.scroll)
            .then(|| {
                results
                    .rows
                    .iter()
                    .position(|row| Some(row.location) == self.search.selected)
            })
            .flatten();
        let row_height = 68.0;
        egui::ScrollArea::vertical()
            .id_salt("search-results")
            .show_rows(ui, row_height, results.rows.len(), |ui, rows| {
                if let Some(index) = scroll {
                    let stride = row_height + ui.spacing().item_spacing.y;
                    let top = ui.next_widget_position()
                        + egui::vec2(0.0, (index as f32 - rows.start as f32) * stride);
                    ui.scroll_to_rect(
                        Rect::from_min_size(top, egui::vec2(ui.available_width(), row_height)),
                        None,
                    );
                }
                for index in rows {
                    let row = &results.rows[index];
                    ui.allocate_ui(egui::vec2(ui.available_width(), row_height), |ui| {
                        ui.set_min_height(row_height);
                        let selected = self.search.selected == Some(row.location);
                        let item = ui
                            .add(
                                egui::Button::selectable(
                                    selected,
                                    RichText::new(&row.label).small(),
                                )
                                .truncate(),
                            )
                            .on_hover_text(&row.label);
                        let mut preview = egui::text::LayoutJob::default();
                        preview.wrap.max_rows = 2;
                        preview.wrap.max_width = ui.available_width();
                        let normal = egui::TextFormat {
                            font_id: egui::TextStyle::Body.resolve(ui.style()),
                            color: ui.visuals().text_color(),
                            ..Default::default()
                        };
                        let matching = egui::TextFormat {
                            color: super::ORANGE,
                            ..normal.clone()
                        };
                        preview.append(&row.preview[..row.hit.start], 0.0, normal.clone());
                        preview.append(&row.preview[row.hit.clone()], 0.0, matching);
                        preview.append(&row.preview[row.hit.end..], 0.0, normal);
                        let excerpt = ui.fonts_mut(|fonts| fonts.layout_job(preview));
                        let excerpt = ui.add(egui::Label::new(excerpt).sense(egui::Sense::click()));
                        if item.clicked() || excerpt.clicked() {
                            picked = Some(row.location);
                        }
                    });
                }
            });
        if let Some(location) = picked {
            self.reveal_search_result(ui.ctx(), location);
        }
    }

    pub(super) fn draw_search_matches(&mut self, painter: &egui::Painter, rect: Rect, scale: f32) {
        if self.inspector_tab != InspectorTab::Search
            || !self.search_is_current()
            || self.search.results.frames == 0
        {
            return;
        }
        let Some(page) = self.current_page() else {
            return;
        };
        if self.search.highlight_page != Some(page) {
            self.search.highlight_page = Some(page);
            self.search.highlights.clear();
            let needle = Needle::new(&self.search.options.text, self.search.options.match_case);
            self.search.canvas_targets =
                fields(self.search.options.field, &self.regions, &self.lettering)
                    .filter_map(|(target, _, text)| {
                        let mut matched = false;
                        needle.matches(text, |_| matched = true);
                        matched.then_some(target)
                    })
                    .collect();
        }
        let clip = painter.clip_rect();
        let mut needle = None;
        for &target in &self.search.canvas_targets {
            let frame = match target {
                Target::Lettering(id) => self.lettering.iter().find(|frame| frame.id == id),
                Target::Region(_) => None,
            };
            let bounds = match target {
                Target::Region(id) => self
                    .region_index(id)
                    .map(|index| super::source_rect(&self.regions[index], rect, scale)),
                Target::Lettering(_) => frame.map(|frame| super::frame_rect(frame, rect, scale)),
            };
            let Some(bounds) = bounds.filter(|bounds| bounds.intersects(clip)) else {
                continue;
            };
            let active = self.search.selected == Some(Location { page, target });
            if let Some(frame) = frame
                .filter(|_| self.search.options.field == Field::Lettering && self.drag.is_none())
            {
                let highlights = self.search.highlights.entry(frame.id).or_insert_with(|| {
                    let needle = needle.get_or_insert_with(|| {
                        Needle::new(&self.search.options.text, self.search.options.match_case)
                    });
                    let mut hits = Vec::new();
                    needle.matches(&frame.text, |range| hits.push(range));
                    self.renderer.search_highlights(frame, &hits)
                });
                if !highlights.is_empty() {
                    for &([x, y, right, bottom], offset) in highlights.iter() {
                        let highlight = Rect::from_min_max(
                            bounds.min + egui::vec2(x, y) * scale,
                            bounds.min + egui::vec2(right, bottom) * scale,
                        );
                        let alpha = if active && offset == self.search.offset {
                            126
                        } else {
                            70
                        };
                        painter.rect_filled(
                            highlight,
                            0.0,
                            Color32::from_rgba_unmultiplied(255, 187, 82, alpha),
                        );
                    }
                    continue;
                }
            }
            let color = if active {
                super::ORANGE
            } else {
                Color32::from_rgb(208, 164, 83)
            };
            painter.rect_stroke(
                bounds,
                1.0,
                (if active { 2.0 } else { 1.0 }, color),
                egui::StrokeKind::Outside,
            );
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{ProjectPage, document::Result, project};
    use std::thread;

    fn refresh(editor: &mut Editor, ctx: &egui::Context) {
        editor.refresh_search(ctx);
        editor.search.due = editor.search.due.map(|_| Instant::now());
        let deadline = Instant::now() + Duration::from_secs(6);
        loop {
            editor.refresh_search(ctx);
            if editor.search.job.is_none() {
                break;
            }
            assert!(Instant::now() < deadline);
            thread::sleep(Duration::from_millis(2));
        }
        assert!(editor.search.error.is_none());
    }

    fn shortcut(editor: &mut Editor, ctx: &egui::Context, key: Key, modifiers: Modifiers) {
        ctx.run_ui(
            egui::RawInput {
                events: vec![
                    egui::Event::ModifiersChanged(modifiers),
                    egui::Event::Key {
                        key,
                        physical_key: Some(key),
                        pressed: true,
                        repeat: false,
                        modifiers,
                    },
                ],
                ..Default::default()
            },
            |_| assert!(editor.search_shortcuts(ctx)),
        )
        .textures_delta
        .clear();
    }

    #[test]
    fn searches_live_thai_and_english_and_navigates_across_pages() -> Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let dir = tempfile::tempdir()?;
        let input = dir.path().join("fixture.png");
        image::RgbaImage::new(300, 240).save(&input)?;
        let mut first = ProjectPage::import(&input)?;
        let mut second = ProjectPage::import(&input)?;
        let mut linked = Lettering::at(300, 240, 20, 20);
        linked.source = "น้ำ HERO".into();
        linked.text = "Hero น้ำ".into();
        let region = SourceRegion {
            id: Uuid::new_v4(),
            x: 5,
            y: 8,
            width: 18,
            height: 12,
            source: "น้ำ Hero น้ำ hero".into(),
            lettering_id: Some(linked.id),
            detection: None,
        };
        let mut standalone = Lettering::at(300, 240, 210, 170);
        standalone.source = "HERO น้ำ".into();
        standalone.text = "น้ำ".into();
        first.regions.push(region.clone());
        first.lettering.push(linked);
        second.lettering.push(standalone.clone());
        let first_id = first.id;
        let second_id = second.id;
        let ready = project::load_page(&first, None)?;
        editor.pages = vec![first, second];
        editor.show_page(&ctx, first_id, ready);

        shortcut(&mut editor, &ctx, Key::F, Modifiers::CTRL);
        assert!(editor.inspector_tab == InspectorTab::Search);
        editor.search.options = Options {
            text: "น้ำ".into(),
            field: Field::Source,
            match_case: false,
        };
        refresh(&mut editor, &ctx);
        assert_eq!(editor.search.results.frames, 2);
        assert_eq!(editor.search.results.occurrences, 3);
        assert_eq!(
            editor.search.results.rows[0].location.target,
            Target::Region(region.id)
        );
        assert_eq!(
            &editor.search.results.rows[0].preview[editor.search.results.rows[0].hit.clone()],
            "น้ำ"
        );

        shortcut(&mut editor, &ctx, Key::F3, Modifiers::NONE);
        assert_eq!(editor.selected_region, Some(region.id));
        assert_eq!(
            editor.search.reveal.take(),
            Some((first_id, region.bounds()))
        );
        shortcut(&mut editor, &ctx, Key::F3, Modifiers::SHIFT);
        assert_eq!(editor.wanted_page, Some(second_id));
        let (id, load) = editor.loading_page.take().unwrap();
        let prepared = load.recv_timeout(Duration::from_secs(5))??;
        editor.wanted_page = None;
        editor.show_page(&ctx, id, prepared);
        assert_eq!(editor.current_page(), Some(second_id));
        assert_eq!(editor.single_selection(), Some(standalone.id));
        assert_eq!(editor.search.reveal.map(|(id, _)| id), Some(second_id));

        editor.search.options.text = "hero".into();
        refresh(&mut editor, &ctx);
        assert_eq!(editor.search.results.occurrences, 3);
        editor.search.options.match_case = true;
        refresh(&mut editor, &ctx);
        assert_eq!(editor.search.results.occurrences, 1);
        editor.search.options.field = Field::Lettering;
        editor.search.options.match_case = false;
        refresh(&mut editor, &ctx);
        assert_eq!(editor.search.results.occurrences, 1);

        editor.lettering[0].text = "hero hero".into();
        editor.record_frame_change(standalone);
        assert!(!editor.search_is_current());
        editor.step_search(&ctx, 1);
        assert!(editor.wanted_page.is_none());
        refresh(&mut editor, &ctx);
        assert_eq!(editor.search.results.occurrences, 3);
        editor.pages.swap(0, 1);
        refresh(&mut editor, &ctx);
        assert_eq!(editor.search.results.rows[0].location.page, second_id);
        assert!(editor.search.results.rows[0].label.starts_with("หน้า 1"));
        Ok(())
    }

    fn wait_replacement(editor: &mut Editor, ctx: &egui::Context) {
        let deadline = Instant::now() + Duration::from_secs(6);
        while editor.search.replacing.is_some() {
            editor.poll_replacement(ctx);
            assert!(Instant::now() < deadline);
            thread::sleep(Duration::from_millis(2));
        }
    }

    #[test]
    fn replacement_selects_one_match_and_undoes_the_entire_project_change() -> Result<()> {
        let ctx = egui::Context::default();
        let mut editor = Editor::new(&ctx);
        let directory = tempfile::tempdir()?;
        let input = directory.path().join("page.png");
        image::RgbaImage::new(300, 240).save(&input)?;
        let mut first = ProjectPage::import(&input)?;
        let mut second = ProjectPage::import(&input)?;
        let mut linked = Lettering::at(300, 240, 20, 20);
        linked.text = "Hero แปล".into();
        let region = SourceRegion {
            id: Uuid::new_v4(),
            x: 10,
            y: 10,
            width: 20,
            height: 20,
            source: "น้ำ HERO hero".into(),
            lettering_id: Some(linked.id),
            detection: None,
        };
        let mut standalone = Lettering::at(300, 240, 15, 15);
        standalone.source = "hero hero".into();
        standalone.text = "Hero เดิม".into();
        first.regions.push(region.clone());
        first.lettering.push(linked.clone());
        second.lettering.push(standalone.clone());
        let ready = project::load_page(&first, None)?;
        let id = first.id;
        editor.pages = vec![first, second];
        editor.show_page(&ctx, id, ready);
        editor.open_search();
        editor.search.options = Options {
            text: "hero".into(),
            field: Field::Source,
            match_case: false,
        };
        editor.search.replacement = "คน".into();
        refresh(&mut editor, &ctx);
        editor.step_search(&ctx, 1);
        let target = editor.search.selected.unwrap();
        editor.start_replacement(&ctx, ReplaceMode::One(target, editor.search.offset));
        wait_replacement(&mut editor, &ctx);
        assert_eq!(editor.regions[0].source, "น้ำ คน hero");
        assert_eq!(editor.pages[1].lettering[0].source, "hero hero");
        refresh(&mut editor, &ctx);
        assert_eq!(editor.search.selected, Some(target));
        assert_eq!(editor.search.offset, "น้ำ คน ".len());
        editor.undo();
        assert_eq!(editor.regions[0], region);

        refresh(&mut editor, &ctx);
        editor.start_replacement(&ctx, ReplaceMode::Frame(target));
        wait_replacement(&mut editor, &ctx);
        assert_eq!(editor.regions[0].source, "น้ำ คน คน");
        assert_eq!(editor.pages[1].lettering[0], standalone);
        editor.undo();
        refresh(&mut editor, &ctx);

        editor.start_replacement(&ctx, ReplaceMode::All);
        wait_replacement(&mut editor, &ctx);
        assert_eq!(editor.regions[0].source, "น้ำ คน คน");
        assert_eq!(editor.lettering[0], linked);
        assert_eq!(editor.pages[1].lettering[0].source, "คน คน");
        let path = directory.path().join("replace.mzk");
        let saved = project::save_new(&path, &editor.pages, crate::ocr::Reader::default(), None)?;
        let (pages, _) = project::open(&path)?;
        assert_eq!(pages[1].lettering[0].source, "คน คน");
        editor.undo();
        assert_eq!(editor.regions[0], region);
        assert_eq!(editor.pages[1].lettering[0], standalone);
        project::save(saved, &editor.pages, crate::ocr::Reader::default())?;
        let (pages, _) = project::open(&path)?;
        assert_eq!(pages[0].regions[0], region);
        assert_eq!(pages[1].lettering[0], standalone);
        editor.redo();
        assert_eq!(editor.regions[0].source, "น้ำ คน คน");
        assert_eq!(editor.pages[1].lettering[0].source, "คน คน");

        refresh(&mut editor, &ctx);
        editor.search.options.text = "คน".into();
        refresh(&mut editor, &ctx);
        editor.start_replacement(&ctx, ReplaceMode::All);
        let previous = editor.regions[0].clone();
        editor.regions[0].source = "แก้ระหว่างรอ คน".into();
        editor.record_region_change(previous);
        wait_replacement(&mut editor, &ctx);
        assert!(editor.problem);
        assert_eq!(editor.regions[0].source, "แก้ระหว่างรอ คน");
        assert_eq!(editor.pages[1].lettering[0].source, "คน คน");

        refresh(&mut editor, &ctx);
        editor.search.replacement = "".into();
        editor.start_replacement(&ctx, ReplaceMode::All);
        assert!(editor.search.replacing.is_some());
        editor.cancel_replacement();
        editor.poll_replacement(&ctx);
        assert_eq!(editor.regions[0].source, "แก้ระหว่างรอ คน");
        assert_eq!(editor.pages[1].lettering[0].source, "คน คน");
        Ok(())
    }

    #[test]
    fn replacing_all_includes_unlisted_results_and_rejects_oversize_output() -> Result<()> {
        let pages = || {
            vec![PageText {
                id: Uuid::new_v4(),
                name: "page".into(),
                values: (0..DISPLAY_LIMIT + 1)
                    .map(|index| (Target::Lettering(Uuid::new_v4()), index, "aa".into()))
                    .collect(),
            }]
        };
        let options = Options {
            text: "a".into(),
            field: Field::Lettering,
            match_case: true,
        };
        let token = AtomicBool::new(false);
        let plan = prepare_replacement(pages(), &options, ReplaceMode::All, "", 0, &token)?;
        assert_eq!(plan.change.values.len(), DISPLAY_LIMIT + 1);
        assert_eq!(plan.occurrences, 2 * (DISPLAY_LIMIT + 1));
        assert!(
            prepare_replacement(
                pages(),
                &options,
                ReplaceMode::All,
                &"ก".repeat(3000),
                0,
                &token
            )
            .is_err()
        );
        Ok(())
    }

    #[test]
    fn glyph_highlights_track_thai_and_original_offsets_after_line_breaks() {
        let mut renderer = crate::document::TextRenderer::new();
        let mut frame = Lettering::at(500, 400, 0, 0);
        frame.height = 300;
        frame.width = 110;
        frame.text = "ก่อนมั้งก่อนมั้ง  \r\nน้ำ\rข้อความน้ำ".into();
        let needle = Needle::new("น้ำ", true);
        let mut hits = Vec::new();
        needle.matches(&frame.text, |hit| hits.push(hit));
        let graphics = renderer.search_highlights(&frame, &hits);
        let first = graphics
            .iter()
            .find(|(_, at)| *at == hits[0].start)
            .unwrap()
            .0;
        let second = graphics
            .iter()
            .find(|(_, at)| *at == hits[1].start)
            .unwrap()
            .0;
        assert!(first[1] >= frame.size as f32);
        assert!(second[1] > first[1]);
        assert!(
            graphics
                .iter()
                .all(|(rect, _)| rect[0] >= 0.0 && rect[2] <= frame.width as f32)
        );
    }

    #[test]
    fn search_counts_hidden_rows_and_keeps_utf8_preview_offsets() {
        let values = (0..DISPLAY_LIMIT + 1)
            .map(|index| {
                (
                    Target::Lettering(Uuid::new_v4()),
                    index,
                    "ตัวอย่าง\nſAMPLE sample".to_owned(),
                )
            })
            .collect();
        let result = search(
            vec![PageText {
                id: Uuid::new_v4(),
                name: "ไทย".into(),
                values,
            }],
            &Options {
                text: "SAMPLE".into(),
                field: Field::Lettering,
                match_case: false,
            },
            &AtomicBool::new(false),
        );
        assert_eq!(result.rows.len(), DISPLAY_LIMIT);
        assert_eq!(result.frames, DISPLAY_LIMIT + 1);
        assert_eq!(result.occurrences, 2 * (DISPLAY_LIMIT + 1));
        assert_eq!(
            &result.rows[0].preview[result.rows[0].hit.clone()],
            "ſAMPLE"
        );
    }
}
