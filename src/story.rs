use crate::{Editor, document::Result, google::Language};
use serde::{Deserialize, Serialize};
use serde_json::json;
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, HashSet, VecDeque},
    sync::Arc,
};
use uuid::Uuid;

pub const MAX_TEXT: usize = 8_000;
pub const MAX_JSON_BYTES: usize = 64 * 1024;
pub const MAX_MEMORY_BYTES: usize = 64 * 1024 * 1024;
const MAX_MEMORIES: usize = 1_000;
pub const MAX_SUMMARY: usize = 2_000;
pub const MAX_TERMS: usize = 32;
pub(crate) const MAX_TERM_TEXT: usize = 128;
pub const REFERENCE_SUMMARY: usize = 6_000;
const REFERENCE_DIALOGUE: usize = 4_000;

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Story {
    pub notes: String,
    pub glossary: String,
    pub accumulate: bool,
    pub memories: Arc<BTreeMap<Uuid, Arc<PageMemory>>>,
}

impl Default for Story {
    fn default() -> Self {
        Self {
            notes: String::new(),
            glossary: String::new(),
            accumulate: true,
            memories: Arc::default(),
        }
    }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Notes {
    #[serde(default)]
    notes: String,
    #[serde(default = "enabled")]
    accumulate: bool,
}

fn enabled() -> bool {
    true
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Term {
    pub source: String,
    pub translation: String,
}

impl Term {
    pub fn valid(&self) -> bool {
        [&self.source, &self.translation]
            .into_iter()
            .all(|text| !text.trim().is_empty() && units(text) <= MAX_TERM_TEXT)
    }
}

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Memory {
    pub summary: String,
    pub terms: Vec<Term>,
}

impl Memory {
    fn valid(&self) -> bool {
        let mut seen = HashSet::new();
        units(&self.summary) <= MAX_SUMMARY
            && self.terms.len() <= MAX_TERMS
            && self
                .terms
                .iter()
                .all(|term| term.valid() && seen.insert(term.source.to_lowercase()))
    }
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct PageMemory {
    pub page: Uuid,
    pub source_stamp: String,
    pub prefix_stamp: String,
    pub owner_stamp: String,
    pub memory: Memory,
}

impl PageMemory {
    fn valid(&self) -> bool {
        !self.page.is_nil()
            && self.memory.valid()
            && [&self.source_stamp, &self.prefix_stamp, &self.owner_stamp]
                .into_iter()
                .all(|stamp| stamp.len() == 64 && stamp.bytes().all(|b| b.is_ascii_hexdigit()))
    }
}

impl Story {
    pub fn is_empty(&self) -> bool {
        self.accumulate
            && self.notes.is_empty()
            && self.glossary.is_empty()
            && self.memories.is_empty()
    }

    pub fn validate(&self) -> Result<()> {
        if units(&self.notes) > MAX_TEXT || units(&self.glossary) > MAX_TEXT {
            return Err("บริบทเรื่องและคลังคำศัพท์จำกัดช่องละ 8,000 หน่วยข้อความ".into());
        }
        Ok(())
    }

    pub fn decode(notes: &str, glossary: &str, memories: &str) -> Result<Self> {
        if !notes.trim_start().starts_with('{') {
            return Err("รูปแบบโน้ตบริบทเรื่องไม่ถูกต้อง".into());
        }
        let Notes { notes, accumulate } = serde_json::from_str(notes)?;
        let glossary: Vec<String> = serde_json::from_str(glossary)?;
        if glossary.iter().any(|line| line.contains('\n')) {
            return Err("รูปแบบบรรทัดในคลังคำศัพท์ไม่ถูกต้อง".into());
        }
        let records: Vec<PageMemory> = serde_json::from_str(memories)?;
        if records.len() > MAX_MEMORIES {
            return Err("จำนวนสรุปสะสมเกิน 1,000 หน้า".into());
        }
        let mut memories = BTreeMap::new();
        for record in records {
            if !record.valid() || memories.insert(record.page, Arc::new(record)).is_some() {
                return Err("ข้อมูลสรุปสะสมไม่ถูกต้องหรือมีหน้าซ้ำ".into());
            }
        }
        let story = Self {
            notes,
            glossary: glossary.join("\n"),
            accumulate,
            memories: Arc::new(memories),
        };
        story.validate()?;
        Ok(story)
    }

    pub fn encode(&self) -> Result<(String, String, String)> {
        self.validate()?;
        let mut notes = json!({});
        if !self.notes.is_empty() {
            notes["notes"] = json!(self.notes);
        }
        if !self.accumulate {
            notes["accumulate"] = json!(false);
        }
        let lines: Vec<_> = if self.glossary.is_empty() {
            Vec::new()
        } else {
            self.glossary.split('\n').collect()
        };
        let records: Vec<_> = self.memories.values().map(Arc::as_ref).collect();
        if records.len() > MAX_MEMORIES || records.iter().any(|record| !record.valid()) {
            return Err("ข้อมูลสรุปสะสมไม่ถูกต้องหรือใหญ่เกินกำหนด".into());
        }
        Ok((
            notes.to_string(),
            serde_json::to_string(&lines)?,
            serde_json::to_string(&records)?,
        ))
    }

    pub fn has_room_for(&self, page: Uuid) -> bool {
        self.memories.len() < MAX_MEMORIES || self.memories.contains_key(&page)
    }
}

type Record = Option<Arc<PageMemory>>;

pub struct MemoryEdit {
    pub page: Uuid,
    pub before: Record,
    pub after: Record,
}

impl MemoryEdit {
    pub fn apply(self, story: &mut Arc<Story>) -> Self {
        if self.before == self.after {
            return self;
        }
        if story.memories.get(&self.page) == self.before.as_ref()
            && (self.after.is_none() || story.has_room_for(self.page))
        {
            let records = Arc::make_mut(&mut Arc::make_mut(story).memories);
            if let Some(record) = &self.after {
                records.insert(self.page, Arc::clone(record));
            } else {
                records.remove(&self.page);
            }
            Self {
                page: self.page,
                before: self.after,
                after: self.before,
            }
        } else {
            // A later page-local edit may already have replaced this summary.
            let current = story.memories.get(&self.page).cloned();
            Self {
                page: self.page,
                before: current.clone(),
                after: current,
            }
        }
    }
}

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AutomaticReference {
    pub summary: String,
    pub terms: Vec<Term>,
    pub neighboring_dialogue: String,
}

pub struct Reference {
    pub automatic: AutomaticReference,
    pub owner_stamp: String,
    pub prefix_stamp: String,
}

impl Reference {
    pub fn capture(editor: &Editor, page: Uuid, owner: &Story, language: Language) -> Self {
        let owner_stamp = owner_stamp(owner, language);
        let target_sources: Vec<_> = dialogue(editor, page)
            .into_iter()
            .map(|(source, _)| source.to_lowercase())
            .collect();
        let mut summaries = VecDeque::new();
        let mut neighboring = VecDeque::new();
        let mut terms = Vec::new();
        let mut seen = HashSet::new();
        let prefix_stamp = preceding(editor, page, &owner_stamp, |index, id, name, record| {
            let label = format!("หน้า {} · {name}", index + 1);
            if let Some(record) = record {
                if !record.memory.summary.trim().is_empty() {
                    keep(
                        &mut summaries,
                        format!("{label}\n{}", record.memory.summary),
                        REFERENCE_SUMMARY,
                    );
                }
                for term in &record.memory.terms {
                    let key = term.source.to_lowercase();
                    if terms.len() < MAX_TERMS
                        && target_sources.iter().any(|source| source.contains(&key))
                        && seen.insert(key)
                    {
                        terms.push(term.clone());
                    }
                }
            }
            let mut lines = Vec::new();
            let mut length = units(&label);
            for (source, output) in dialogue(editor, id).into_iter().rev() {
                let line = if output.is_empty() {
                    source.to_owned()
                } else {
                    format!("{source} → {output}")
                };
                length += 1 + units(&line);
                if length > REFERENCE_DIALOGUE {
                    break;
                }
                lines.push(line);
            }
            if !lines.is_empty() {
                lines.reverse();
                keep(
                    &mut neighboring,
                    format!("{label}\n{}", lines.join("\n")),
                    REFERENCE_DIALOGUE,
                );
            }
        });
        Self {
            automatic: AutomaticReference {
                summary: join(summaries),
                terms,
                neighboring_dialogue: join(neighboring),
            },
            owner_stamp,
            prefix_stamp,
        }
    }

    pub fn is_current(&self, editor: &Editor, page: Uuid) -> bool {
        self.prefix_stamp == preceding(editor, page, &self.owner_stamp, |_, _, _, _| {})
    }
}

fn owner_stamp(owner: &Story, language: Language) -> String {
    sha(&(&owner.notes, &owner.glossary, language.name()))
}

fn preceding(
    editor: &Editor,
    page: Uuid,
    owner_stamp: &str,
    mut visit: impl FnMut(usize, Uuid, &str, Option<&Arc<PageMemory>>),
) -> String {
    let mut prefix = owner_stamp.to_owned();
    for (index, entry) in editor
        .pages
        .iter()
        .take_while(|entry| entry.id != page)
        .enumerate()
    {
        let source = source_stamp(editor, entry.id);
        let record = editor.story.memories.get(&entry.id).filter(|record| {
            record.source_stamp == source
                && record.prefix_stamp == prefix
                && record.owner_stamp == owner_stamp
        });
        visit(index, entry.id, &entry.name, record);
        prefix = sha(&(prefix, entry.id, source, record.map(Arc::as_ref)));
    }
    prefix
}

pub fn order_stamp(editor: &Editor, page: Uuid) -> [u8; 32] {
    let mut hash = Sha256::new();
    for entry in editor.pages.iter().take_while(|entry| entry.id != page) {
        hash.update(entry.id.as_bytes());
    }
    hash.finalize().into()
}

pub fn source_stamp(editor: &Editor, page: Uuid) -> String {
    let (regions, standalone) = rows(editor, page);
    sha(&(regions, standalone))
}

type RegionRow<'a> = (Uuid, &'a str, Option<Uuid>, &'a str);
type LetteringRow<'a> = (Uuid, &'a str, &'a str);

fn rows(editor: &Editor, page: Uuid) -> (Vec<RegionRow<'_>>, Vec<LetteringRow<'_>>) {
    let regions = editor.page_regions(page).unwrap_or_default();
    let lettering = editor.page_lettering(page).unwrap_or_default();
    let linked: HashSet<_> = regions
        .iter()
        .filter_map(|region| region.lettering_id)
        .collect();
    let by_id: BTreeMap<_, _> = lettering.iter().map(|frame| (frame.id, frame)).collect();
    let sources = regions
        .iter()
        .filter(|region| !region.source.trim().is_empty())
        .map(|region| {
            let text = region
                .lettering_id
                .and_then(|id| by_id.get(&id))
                .map_or("", |frame| &frame.text);
            (region.id, region.source.as_str(), region.lettering_id, text)
        })
        .collect();
    let mut standalone: Vec<_> = lettering
        .iter()
        .filter(|frame| !linked.contains(&frame.id) && !frame.source.trim().is_empty())
        .map(|frame| (frame.id, frame.source.as_str(), frame.text.as_str()))
        .collect();
    standalone.sort_unstable_by_key(|(id, _, _)| *id);
    (sources, standalone)
}

fn dialogue(editor: &Editor, page: Uuid) -> Vec<(&str, &str)> {
    let (regions, mut standalone) = rows(editor, page);
    let placement: BTreeMap<_, _> = editor
        .page_lettering(page)
        .unwrap_or_default()
        .iter()
        .map(|frame| (frame.id, (frame.y, frame.x, frame.id)))
        .collect();
    standalone.sort_unstable_by_key(|(id, _, _)| placement[id]);
    regions
        .into_iter()
        .map(|(_, source, _, text)| (source, text))
        .chain(
            standalone
                .into_iter()
                .map(|(_, source, text)| (source, text)),
        )
        .collect()
}

fn sha(value: &impl Serialize) -> String {
    struct HashWriter(Sha256);

    impl std::io::Write for HashWriter {
        fn write(&mut self, bytes: &[u8]) -> std::io::Result<usize> {
            self.0.update(bytes);
            Ok(bytes.len())
        }

        fn flush(&mut self) -> std::io::Result<()> {
            Ok(())
        }
    }

    let mut writer = HashWriter(Sha256::new());
    serde_json::to_writer(&mut writer, value).expect("story stamps serialize");
    writer
        .0
        .finalize()
        .iter()
        .map(|byte| format!("{byte:02x}"))
        .collect()
}

fn units(text: &str) -> usize {
    text.encode_utf16().count()
}

fn join(entries: VecDeque<(String, usize)>) -> String {
    entries
        .into_iter()
        .map(|(text, _)| text)
        .collect::<Vec<_>>()
        .join("\n\n")
}

fn keep(entries: &mut VecDeque<(String, usize)>, text: String, maximum: usize) {
    let size = units(&text);
    if text.trim().is_empty() || size > maximum {
        return;
    }
    let mut length = entries.iter().map(|(_, size)| size + 2).sum::<usize>();
    while size + length > maximum {
        let (_, removed) = entries
            .pop_front()
            .expect("a prior block exceeds the window");
        length -= removed + 2;
    }
    entries.push_back((text, size));
}

pub fn summaries<'a>(entries: impl IntoIterator<Item = &'a str>, maximum: usize) -> String {
    let mut result = VecDeque::new();
    for entry in entries {
        keep(&mut result, entry.to_owned(), maximum);
    }
    join(result)
}

pub fn fallback<'a>(sources: impl IntoIterator<Item = &'a str>) -> Memory {
    const LABEL: &str = "อ้างอิงต้นฉบับ · โมเดลไม่ได้ส่งสรุป\n";
    Memory {
        summary: format!("{LABEL}{}", summaries(sources, MAX_SUMMARY - units(LABEL))),
        terms: Vec::new(),
    }
}
