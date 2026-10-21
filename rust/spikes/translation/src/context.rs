//! Native policy equivalent of project_context, story_context and story_facts memory assembly.
use crate::{TextBlock, TranslationError};
use icu_casemap::CaseMapper;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::HashSet;

/// A parsed, scoped terminology entry.
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
pub struct GlossaryEntry {
    /// Exact source term.
    pub source: String,
    /// Preferred target term.
    pub target: String,
    /// Optional human note.
    pub note: String,
}

fn folded(s: &str) -> String {
    CaseMapper::new().fold_string(s).into_owned()
}
fn normalized(s: &str) -> String {
    folded(&s.chars().filter(|c| !c.is_whitespace()).collect::<String>())
}

/// Parse Python-compatible tab or `source -> target # note` entries; reject invalid/duplicate terms.
pub fn parse_glossary(text: &str) -> Result<Vec<GlossaryEntry>, TranslationError> {
    let mut entries = Vec::new();
    let mut seen = HashSet::new();
    for raw in text.lines() {
        let line = raw.trim();
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        let parts: Vec<String> = if raw.contains('\t') {
            raw.splitn(3, '\t').map(|p| p.trim().to_owned()).collect()
        } else if let Some((source, rest)) = raw.split_once("->") {
            let (target, note) = rest.split_once(" # ").unwrap_or((rest, ""));
            vec![
                source.trim().into(),
                target.trim().into(),
                note.trim().into(),
            ]
        } else {
            return Err(TranslationError::InvalidRequest);
        };
        if parts.len() < 2
            || parts[0].is_empty()
            || parts[1].is_empty()
            || !seen.insert(folded(&parts[0]))
        {
            return Err(TranslationError::InvalidRequest);
        }
        entries.push(GlossaryEntry {
            source: parts[0].clone(),
            target: parts[1].clone(),
            note: parts.get(2).cloned().unwrap_or_default(),
        });
    }
    Ok(entries)
}

/// Select matching source terms using Unicode casefold substring semantics.
pub fn matching_glossary(entries: &[GlossaryEntry], source: &str) -> String {
    let source = folded(source);
    let mut lines = Vec::new();
    for entry in entries
        .iter()
        .filter(|e| source.contains(&folded(&e.source)))
    {
        if lines.is_empty() {
            lines.push("Project glossary (use these translations for matching terms):".into());
        }
        let mut line = format!("{} → {}", entry.source, entry.target);
        if !entry.note.is_empty() {
            line.push_str(&format!(" ({})", entry.note));
        }
        lines.push(line);
    }
    lines.join("\n")
}

/// Preserve general → scoped notes → highest-priority project rules ordering.
pub fn user_translation_context(general: &str, notes: &str, rules: &str) -> String {
    let mut parts = Vec::new();
    if !general.trim().is_empty() {
        parts.push(format!("General translation preferences (apply across stories; story-specific rules override these):\n{}",general.trim()));
    }
    if !notes.trim().is_empty() {
        parts.push(format!("User story notes (preferred over automatic memory; do not translate them):\nApply each note only to its stated speaker, listener, situation and story period. Uncertain notes are not confirmed facts; later relationships do not apply to earlier scenes.\n{}",notes.trim()));
    }
    if !rules.trim().is_empty() {
        parts.push(format!(
            "User translation rules (highest priority):\n{}",
            rules.trim()
        ));
    }
    parts.join("\n\n")
}

/// Nearby page source data independent of Qt/image arrays.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct ContextBlock {
    /// Original source text.
    pub source: String,
    /// Existing translation, used only on previous pages as a fallible hint.
    pub translation: String,
    /// Existing detector class; `text_free` enables owner-selected likely-SFX filtering.
    pub text_class: String,
}

/// Persisted source-backed AI observation.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct StoryFact {
    /// AI statement; retained in data but never promoted to source evidence.
    pub statement: String,
    /// Exact contiguous source quote.
    pub quote: String,
}

/// Existing story_facts version/digest contract.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct StoryRecord {
    /// Supported persisted version is 1.
    pub version: u32,
    /// SHA256 UTF-8 digest of trimmed newline-joined source blocks.
    pub digest: String,
    /// Fallible statements with source quotes.
    pub facts: Vec<StoryFact>,
    /// Latest automatic scene interpretation.
    pub scene: String,
    /// Unresolved observations; never confirmed facts.
    pub uncertain: Vec<String>,
}

/// Context page identified independently of file order/path.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct ContextPage {
    /// Existing persistent page identity.
    pub page_id: String,
    /// Ordered source blocks.
    pub blocks: Vec<ContextBlock>,
    /// Optional persisted source-backed observations.
    pub story_facts: Option<StoryRecord>,
}

/// The retained nearby-page policy; whole old pages are dropped before trimming complete lines.
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(default)]
pub struct ContinuitySettings {
    /// Owner setting enables continuity.
    pub enabled: bool,
    /// Number of previous meaningful pages.
    pub previous_pages: usize,
    /// Number of future source-only preview pages.
    pub next_pages: usize,
    /// Retained owner empty-page filter.
    pub skip_empty: bool,
    /// Retained owner likely-SFX-only filter.
    pub skip_sfx_only: bool,
    /// Character cap for nearby context.
    pub max_chars: usize,
}
impl Default for ContinuitySettings {
    fn default() -> Self {
        Self {
            enabled: true,
            previous_pages: 2,
            next_pages: 1,
            skip_empty: true,
            skip_sfx_only: true,
            max_chars: 6000,
        }
    }
}

/// Project context snapshot. Human rules are never silently truncated.
#[derive(Clone, Debug, Default, Serialize, Deserialize)]
#[serde(default)]
pub struct ContextInput {
    /// Owner's application-wide preferences.
    pub general_rules: String,
    /// Authoritative scoped human story notes.
    pub story_notes: String,
    /// Highest-priority per-story rules.
    pub story_rules: String,
    /// Existing glossary text.
    pub glossary: String,
    /// Legacy automatic memory, used only when no source-backed records exist.
    pub automatic_memory: String,
    /// Project order for nearby page and source-record assembly.
    pub pages: Vec<ContextPage>,
    /// Owner continuity settings.
    pub continuity: ContinuitySettings,
}

fn source_lines(page: &ContextPage) -> String {
    page.blocks
        .iter()
        .filter_map(|b| {
            let s = b.source.trim();
            if s.is_empty() { None } else { Some(s) }
        })
        .collect::<Vec<_>>()
        .join("\n")
}

/// Compute the existing Python story_facts source digest.
pub fn source_digest(source: &str) -> String {
    format!("{:x}", Sha256::digest(source.as_bytes()))
}

/// Build persisted observations; request assembly strips interpretations through memory_context.
pub fn story_memory(pages: &[ContextPage]) -> String {
    let mut facts = Vec::new();
    let mut unresolved = Vec::new();
    let mut latest = None;
    for (index, page) in pages.iter().enumerate() {
        let Some(record) = &page.story_facts else {
            continue;
        };
        let source = source_lines(page);
        if record.version != 1 || record.digest != source_digest(&source) {
            continue;
        }
        let evidence = normalized(&source);
        for fact in &record.facts {
            if !fact.quote.trim().is_empty() && evidence.contains(&normalized(&fact.quote)) {
                facts.push(format!(
                    "[Page {}] {} | Source: {}",
                    index + 1,
                    fact.statement,
                    fact.quote.split_whitespace().collect::<Vec<_>>().join(" ")
                ));
            }
        }
        unresolved.extend(
            record
                .uncertain
                .iter()
                .map(|s| format!("[Page {}] {s}", index + 1)),
        );
        if !record.scene.is_empty() || !record.uncertain.is_empty() {
            latest = Some(record);
        }
    }
    if facts.is_empty() && latest.is_none() {
        return String::new();
    }
    let mut parts=vec!["Source-backed observations (AI interpretations; source quotes and later explicit evidence override earlier assumptions):".into()];
    parts.extend(facts);
    if let Some(latest) = latest {
        parts.push("Current scene:".into());
        parts.push(latest.scene.clone());
    }
    if !unresolved.is_empty() {
        parts.push("Earlier unresolved references (check later evidence before treating them as still unresolved):".into());
        parts.extend(unresolved);
    }
    parts.join("\n")
}

/// Strip AI labels from source facts and select relevant complete lines within the Python cap.
pub fn memory_context(memory: &str, blocks: &[TextBlock], max_chars: usize) -> String {
    let lines: Vec<String> = memory
        .lines()
        .map(|line| {
            if line.starts_with("[Page ")
                && let Some((_, quote)) = line.split_once(" | Source: ")
                && let Some(end) = line.find(']')
            {
                return format!("{} Source: {quote}", &line[..=end]);
            }
            line.into()
        })
        .collect();
    let memory = lines.join("\n");
    if memory.chars().count() <= max_chars {
        return memory;
    }
    let ignored = [
        "the", "and", "that", "this", "you", "your", "with", "have", "for", "but", "was", "not",
        "just",
    ];
    let corpus = folded(
        &blocks
            .iter()
            .map(|b| b.source.as_str())
            .collect::<Vec<_>>()
            .join("\n"),
    );
    let words: HashSet<&str> = corpus
        .split(|c: char| !c.is_ascii_alphabetic())
        .filter(|s| s.len() >= 3 && !ignored.contains(s))
        .collect();
    let mut facts = Vec::new();
    let mut others = Vec::new();
    for line in &lines {
        if line.starts_with("[Page ") {
            facts.push(line.as_str());
        } else {
            others.push(line.as_str());
        }
    }
    let mut selected: String = others.join("\n").chars().take(1200).collect();
    selected.push_str("\n[Relevant source facts; complete evidence is retained in the project]\n");
    let identity = [
        "male",
        "female",
        "guys",
        "men",
        "women",
        "boyfriend",
        "girlfriend",
        "years",
        "months",
        "name",
    ];
    let mut ranked: Vec<_> = facts
        .iter()
        .enumerate()
        .map(|(i, line)| {
            let lower = folded(line);
            let identity_match = lower
                .split(|c: char| !c.is_alphanumeric() && c != '_')
                .any(|s| identity.contains(&s));
            let rank = words.iter().filter(|s| lower.contains(**s)).count()
                + if identity_match { 4 } else { 0 };
            (rank, i, *line)
        })
        .collect();
    ranked.sort_by_key(|(rank, i, _)| std::cmp::Reverse((*rank, *i)));
    let mut chosen = Vec::new();
    let mut size = selected.chars().count();
    for (_, i, line) in ranked {
        let count = line.chars().count() + 1;
        if size + count <= max_chars {
            chosen.push((i, line));
            size += count;
        }
    }
    chosen.sort_by_key(|(i, _)| *i);
    selected.push_str(
        &chosen
            .iter()
            .map(|(_, s)| *s)
            .collect::<Vec<_>>()
            .join("\n"),
    );
    selected
}

fn page_context(
    page: &ContextPage,
    index: usize,
    previous: bool,
    settings: &ContinuitySettings,
) -> Option<String> {
    let blocks: Vec<_> = page
        .blocks
        .iter()
        .filter(|b| b.source.chars().any(char::is_alphanumeric))
        .collect();
    if blocks.is_empty()
        || (settings.skip_sfx_only && blocks.iter().all(|b| b.text_class == "text_free"))
    {
        return None;
    }
    let mut parts = vec![
        format!("[Page {}]", index + 1),
        "Source:".into(),
        blocks
            .iter()
            .map(|b| b.source.trim())
            .collect::<Vec<_>>()
            .join("\n"),
    ];
    let translated: Vec<_> = blocks
        .iter()
        .filter_map(|b| {
            if b.translation.trim().is_empty() {
                None
            } else {
                Some(b.translation.trim())
            }
        })
        .collect();
    if previous && !translated.is_empty() {
        parts.push("Translation:".into());
        parts.push(translated.join("\n"));
    }
    Some(parts.join("\n"))
}

/// Build previous translated hints and future source previews without turning previews into confirmed facts.
pub fn continuity_context(
    current_id: &str,
    pages: &[ContextPage],
    settings: &ContinuitySettings,
) -> Result<String, TranslationError> {
    if settings.previous_pages > 88
        || settings.next_pages > 88
        || !(64..=12000).contains(&settings.max_chars)
    {
        return Err(TranslationError::InvalidRequest);
    }
    if !settings.enabled {
        return Ok(String::new());
    }
    let Some(current) = pages.iter().position(|p| p.page_id == current_id) else {
        return Ok(String::new());
    };
    let mut previous = Vec::new();
    for index in (0..current).rev() {
        if previous.len() >= settings.previous_pages {
            break;
        }
        if let Some(p) = page_context(&pages[index], index, true, settings) {
            previous.push(p);
        }
    }
    previous.reverse();
    let mut following = Vec::new();
    for (index, page) in pages.iter().enumerate().skip(current + 1) {
        if following.len() >= settings.next_pages {
            break;
        }
        if let Some(p) = page_context(page, index, false, settings) {
            following.push(p);
        }
    }
    let sections = |previous: &[String]| {
        let mut s = Vec::new();
        if !previous.is_empty() {
            s.push(format!(
                "Previous story context (for continuity only; do not output it):\n{}",
                previous.join("\n\n")
            ));
        }
        if !following.is_empty() {
            s.push(format!(
                "Upcoming source preview (for continuity only; do not output it):\n{}",
                following.join("\n\n")
            ));
        }
        s.join("\n\n")
    };
    let mut result = sections(&previous);
    while result.chars().count() > settings.max_chars && previous.len() > 1 {
        previous.remove(0);
        result = sections(&previous);
    }
    if result.chars().count() <= settings.max_chars {
        return Ok(result);
    }
    let marker = "[Earlier context omitted]\n";
    let mut kept = Vec::new();
    let mut size = marker.chars().count();
    for line in result.lines().rev() {
        if size + line.chars().count() + 1 > settings.max_chars {
            break;
        }
        kept.push(line);
        size += line.chars().count() + 1;
    }
    kept.reverse();
    Ok(format!("{marker}{}", kept.join("\n")))
}

/// Assemble shared context with automatic evidence first and authoritative human instructions last.
pub fn build_context(
    current_id: &str,
    blocks: &[TextBlock],
    input: &ContextInput,
) -> Result<String, TranslationError> {
    if input.pages.len() > 1000 || input.pages.iter().map(|p| p.blocks.len()).sum::<usize>() > 50000
    {
        return Err(TranslationError::InvalidRequest);
    }
    let mut ids = HashSet::new();
    if input
        .pages
        .iter()
        .any(|p| p.page_id.is_empty() || !ids.insert(&p.page_id))
    {
        return Err(TranslationError::InvalidRequest);
    }
    let memory = if input.pages.iter().any(|p| p.story_facts.is_some()) {
        story_memory(&input.pages)
    } else {
        input.automatic_memory.trim().into()
    };
    let memory = memory_context(&memory, blocks, 6000);
    let story = continuity_context(current_id, &input.pages, &input.continuity)?;
    let terms = matching_glossary(
        &parse_glossary(&input.glossary)?,
        &blocks
            .iter()
            .map(|b| b.source.as_str())
            .collect::<Vec<_>>()
            .join("\n"),
    );
    let user =
        user_translation_context(&input.general_rules, &input.story_notes, &input.story_rules);
    let mut parts = Vec::new();
    if !memory.is_empty() {
        parts.push(format!(
            "Automatic story memory (context only; do not translate it):\n{memory}"
        ));
    }
    for part in [story, terms, user] {
        if !part.is_empty() {
            parts.push(part);
        }
    }
    let result = parts.join("\n\n");
    if result.chars().count() > 16000 {
        return Err(TranslationError::InvalidRequest);
    }
    Ok(result)
}

/// Reviewed correction guideline; construction itself does not change project notes or translations.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct CorrectionSuggestion {
    /// `note` or `glossary`.
    pub kind: String,
    /// Human-editable scoped guideline, max 1000 characters.
    pub text: String,
}

/// Validate and append only an explicitly accepted guideline. Existing translations are not touched.
pub fn accept_correction(
    input: &ContextInput,
    suggestion: &CorrectionSuggestion,
) -> Result<ContextInput, TranslationError> {
    let text = suggestion.text.trim();
    if text.is_empty()
        || text.chars().count() > 1000
        || !matches!(suggestion.kind.as_str(), "note" | "glossary")
    {
        return Err(TranslationError::InvalidRequest);
    }
    let mut next = input.clone();
    let target = if suggestion.kind == "glossary" {
        if parse_glossary(text)?.len() != 1 {
            return Err(TranslationError::InvalidRequest);
        }
        &mut next.glossary
    } else {
        &mut next.story_notes
    };
    if !target.split("\n\n").any(|s| s == text) {
        if !target.trim().is_empty() {
            target.push_str(if suggestion.kind == "glossary" {
                "\n"
            } else {
                "\n\n"
            });
        }
        target.push_str(text);
    }
    parse_glossary(&next.glossary)?;
    Ok(next)
}
