//! Canonical search reads unsaved page snapshots and prepares one atomic document command.
use anyhow::{Context, Result, ensure};
use moxzk_document_spike::{DocumentPage, SearchRenderedEdit, SearchTextEdit};
use moxzk_qt_text_spike::{page::neutral_text_json, search::evaluate};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::collections::BTreeMap;

pub struct Session {
    options: Options,
    hits: Vec<Hit>,
    revision: u64,
    epoch: u64,
}

unsafe extern "C" {
    fn moxzk_editor_search(input: *const u8, length: usize) -> i32;
}

impl crate::App {
    pub fn search_action(&mut self, action: &Value) -> Result<()> {
        let outcome = self.run_search_action(action);
        if let Err(error) = outcome {
            self.search_session = None;
            self.search_notify(
                json!({"status":"error","message":format!("{error:#}"),"matches":[]}),
            )?;
        }
        Ok(())
    }
    fn search_notify(&mut self, mut value: Value) -> Result<()> {
        value["generation"] = self.search_generation.into();
        if !self.test.is_null() {
            self.actions.push(json!({"action":"search_status","status":value["status"],"count":value["matches"].as_array().map_or(0,Vec::len),"message":value["message"]}));
        }
        let bytes = serde_json::to_vec(&value)?;
        // SAFETY: the UI thread copies this bounded JSON and retains no Rust pointer.
        ensure!(
            unsafe { moxzk_editor_search(bytes.as_ptr(), bytes.len()) } == 0,
            "native search status failed"
        );
        Ok(())
    }
    fn run_search_action(&mut self, action: &Value) -> Result<()> {
        let kind = action["action"].as_str().context("missing search action")?;
        if kind == "search_query" {
            let options: Options = serde_json::from_value(action["options"].clone())
                .context("invalid search options")?;
            let hits = scan(self.document()?, &options)?;
            self.search_generation = self
                .search_generation
                .checked_add(1)
                .filter(|n| *n <= 9_007_199_254_740_991)
                .context("search generation exhausted")?;
            self.search_notify(json!({"status":"ready","matches":hits,"message":format!("{} matches / ผลลัพธ์",hits.len())}))?;
            self.search_session = Some(Session {
                options,
                hits,
                revision: self.document()?.revision(),
                epoch: self.project_epoch,
            });
            return Ok(());
        }
        let session = self
            .search_session
            .as_ref()
            .context("Search again before using results")?;
        ensure!(
            action["generation"].as_u64() == Some(self.search_generation)
                && session.epoch == self.project_epoch
                && session.revision == self.document()?.revision(),
            "Search results changed; search again before replacing"
        );
        if kind == "search_navigate" {
            let index = action["hit"].as_u64().context("missing search result")? as usize;
            let hit = session
                .hits
                .get(index)
                .context("search result no longer exists")?
                .clone();
            let mut activation = serde_json::to_value(&hit)?;
            if hit.field == "translation" {
                let blocks = self.document()?.block_views_at(hit.ordinal)?;
                let block = blocks
                    .get(hit.block_index)
                    .context("search block disappeared")?;
                for item in self.document()?.rendered_items_at(hit.ordinal)? {
                    let item = neutral_text_json(&item)?;
                    let id = item["object_id"]
                        .as_str()
                        .context("missing lettering identity")?;
                    let plain = evaluate(&json!({"op":"plain","item":item}))?;
                    let plain = plain["plain_text"]
                        .as_str()
                        .context("missing lettering text")?;
                    if self
                        .document()?
                        .text_region_index_at(hit.ordinal, id, plain)?
                        != Some(hit.block_index)
                    {
                        continue;
                    }
                    let mut input = request(&session.options, &block.translation)?;
                    input
                        .as_object_mut()
                        .context("invalid search")?
                        .remove("text");
                    input["item"] = item;
                    input["canonical_text"] = block.translation.clone().into();
                    let result = evaluate(&input)?;
                    let found = result["matches"]
                        .get(hit.occurrence)
                        .context("rendered search span changed")?;
                    activation["document_start_utf16"] = found["document_start_utf16"].clone();
                    activation["document_end_utf16"] = found["document_end_utf16"].clone();
                }
            }
            self.document_mut()?.navigate(hit.ordinal)?;
            self.update()?;
            return self.search_notify(json!({"status":"activate","hit":activation}));
        }
        ensure!(
            matches!(kind, "search_replace" | "search_replace_all"),
            "invalid search action"
        );
        let mut options = session.options.clone();
        options.replacement = action["replacement"]
            .as_str()
            .context("replacement must be text")?
            .into();
        ensure!(
            options.replacement.len() <= 1024 * 1024,
            "replacement exceeds 1 MiB"
        );
        let only = if kind == "search_replace" {
            Some(action["hit"].as_u64().context("missing search result")? as usize)
        } else {
            None
        };
        let hits = session.hits.clone();
        let previous = only.and_then(|index| hits.get(index)).cloned();
        let previous_length = previous
            .as_ref()
            .map(|hit| -> Result<usize> {
                let blocks = self.document()?.block_views_at(hit.ordinal)?;
                let block = blocks
                    .get(hit.block_index)
                    .context("search block disappeared")?;
                Ok(if hit.field == "source" {
                    &block.text
                } else {
                    &block.translation
                }
                .encode_utf16()
                .count())
            })
            .transpose()?;
        let count = replace(self.document_mut()?, &options, &hits, only)?;
        self.update()?;
        let hits = scan(self.document()?, &options)?;
        let resume = if let (Some(previous), Some(old_length)) = (&previous, previous_length) {
            let blocks = self.document()?.block_views_at(previous.ordinal)?;
            let block = blocks
                .get(previous.block_index)
                .context("search block disappeared")?;
            let new_length = if previous.field == "source" {
                &block.text
            } else {
                &block.translation
            }
            .encode_utf16()
            .count();
            Some(
                (previous.end_utf16 as i64 + new_length as i64 - old_length as i64).max(0) as usize,
            )
        } else {
            None
        };
        let active = previous
            .as_ref()
            .and_then(|previous| {
                hits.iter().position(|hit| {
                    (
                        hit.ordinal,
                        hit.block_index,
                        hit.field.as_str(),
                        hit.start_utf16,
                    ) >= (
                        previous.ordinal,
                        previous.block_index,
                        previous.field.as_str(),
                        resume.unwrap_or(0),
                    )
                })
            })
            .unwrap_or(0);
        self.search_generation = self
            .search_generation
            .checked_add(1)
            .filter(|n| *n <= 9_007_199_254_740_991)
            .context("search generation exhausted")?;
        self.search_notify(json!({"status":"ready","matches":hits,"active_index":active,"message":format!("Replaced {count} occurrences / แทนที่แล้ว")}))?;
        self.search_session = Some(Session {
            options,
            hits,
            revision: self.document()?.revision(),
            epoch: self.project_epoch,
        });
        Ok(())
    }
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Options {
    pub query: String,
    pub replacement: String,
    pub scope: String,
    pub field: String,
    pub match_case: bool,
    pub whole_word: bool,
    pub regex: bool,
    pub preserve_case: bool,
}

#[derive(Clone, Serialize)]
pub struct Hit {
    pub ordinal: usize,
    pub block_index: usize,
    pub object_id: String,
    pub field: String,
    pub occurrence: usize,
    pub start_utf16: usize,
    pub end_utf16: usize,
    pub matched: String,
    pub preview: String,
}

fn request(options: &Options, text: &str) -> Result<Value> {
    let mut request = serde_json::to_value(options)?;
    request
        .as_object_mut()
        .context("invalid search options")?
        .remove("replacement");
    request["text"] = text.into();
    Ok(request)
}

pub fn scan(document: &DocumentPage, options: &Options) -> Result<Vec<Hit>> {
    ensure!(
        matches!(options.scope.as_str(), "page" | "story"),
        "invalid search scope"
    );
    ensure!(
        matches!(options.field.as_str(), "source" | "translation" | "both"),
        "invalid search field"
    );
    ensure!(
        options.query.len() <= 4096 && options.replacement.len() <= 1024 * 1024,
        "search input exceeds limits"
    );
    if options.query.trim().is_empty() {
        return Ok(Vec::new());
    }
    // Validate even an empty project/page rather than treating an invalid pattern as no matches.
    evaluate(&request(options, "")?)?;
    let ordinals = if options.scope == "story" {
        0..document.page_count()
    } else {
        document.ordinal()..document.ordinal() + 1
    };
    let mut hits = Vec::new();
    let mut result_bytes = 0usize;
    for ordinal in ordinals {
        for block in document.block_views_at(ordinal)? {
            if let Some(error) = block.error {
                anyhow::bail!(
                    "Cannot search page {} block {}: {error}",
                    ordinal + 1,
                    block.index + 1
                );
            }
            for (field, text) in [("source", &block.text), ("translation", &block.translation)] {
                if options.field != "both" && options.field != field {
                    continue;
                }
                let result = evaluate(&request(options, text)?)?;
                for (occurrence, found) in result["matches"]
                    .as_array()
                    .context("missing search matches")?
                    .iter()
                    .enumerate()
                {
                    ensure!(
                        hits.len() < 10000,
                        "Search exceeds 10000 matches; narrow the query or scope"
                    );
                    let hit = Hit {
                        ordinal,
                        block_index: block.index,
                        object_id: block.object_id.clone(),
                        field: field.into(),
                        occurrence,
                        start_utf16: found["start_utf16"]
                            .as_u64()
                            .context("missing match start")?
                            as usize,
                        end_utf16: found["end_utf16"].as_u64().context("missing match end")?
                            as usize,
                        matched: found["matched"]
                            .as_str()
                            .context("missing match text")?
                            .into(),
                        preview: text.chars().take(120).collect(),
                    };
                    result_bytes += serde_json::to_vec(&hit)?.len() + 1;
                    ensure!(
                        result_bytes <= 7 * 1024 * 1024,
                        "Search results exceed 7 MiB; narrow the query or scope"
                    );
                    hits.push(hit);
                }
            }
        }
    }
    Ok(hits)
}

pub fn replace(
    document: &mut DocumentPage,
    options: &Options,
    hits: &[Hit],
    only: Option<usize>,
) -> Result<usize> {
    if let Some(index) = only {
        ensure!(index < hits.len(), "search result no longer exists");
    }
    let mut edits: BTreeMap<(usize, usize), SearchTextEdit> = BTreeMap::new();
    let mut fields: BTreeMap<(usize, usize, String), Option<usize>> = BTreeMap::new();
    for (index, hit) in hits.iter().enumerate() {
        if only.is_some_and(|selected| selected != index) {
            continue;
        }
        fields.insert(
            (hit.ordinal, hit.block_index, hit.field.clone()),
            only.map(|_| hit.occurrence),
        );
    }
    let mut count = 0;
    for ((ordinal, index, field), nth) in fields {
        let blocks = document.block_views_at(ordinal)?;
        let block = blocks.get(index).context("search block no longer exists")?;
        let old = if field == "source" {
            &block.text
        } else {
            &block.translation
        };
        let mut input = request(options, old)?;
        input["replacement"] = options.replacement.clone().into();
        if let Some(nth) = nth {
            input["nth"] = nth.into();
        }
        let replaced = evaluate(&input)?;
        let new = replaced["text"]
            .as_str()
            .context("missing replacement text")?;
        if new == old {
            continue;
        }
        count += replaced["count"]
            .as_u64()
            .context("missing replacement count")? as usize;
        let edit = edits
            .entry((ordinal, index))
            .or_insert_with(|| SearchTextEdit {
                ordinal,
                block_index: index,
                expected_object_id: block.object_id.clone(),
                expected_source: block.text.clone(),
                expected_translation: block.translation.clone(),
                source: None,
                translation: None,
                rendered: None,
            });
        if field == "source" {
            edit.source = Some(new.into());
            continue;
        }
        edit.translation = Some(new.into());
        for item in document.rendered_items_at(ordinal)? {
            let item = neutral_text_json(&item)?;
            let id = item["object_id"]
                .as_str()
                .context("missing lettering identity")?;
            let plain = evaluate(&json!({"op":"plain","item":item}))?;
            let plain = plain["plain_text"]
                .as_str()
                .context("missing lettering text")?;
            if document.text_region_index_at(ordinal, id, plain)? != Some(index) {
                continue;
            }
            ensure!(
                edit.rendered.is_none(),
                "Multiple rendered items refer to this search block"
            );
            let mut rich = input.clone();
            rich["item"] = item.clone();
            rich["canonical_text"] = old.clone().into();
            rich.as_object_mut()
                .context("invalid replacement")?
                .remove("text");
            let rich = evaluate(&rich)?;
            edit.rendered = Some(SearchRenderedEdit {
                id: id.into(),
                previous_plain_text: plain.into(),
                html: rich["html"]
                    .as_str()
                    .context("missing replacement lettering")?
                    .into(),
                selection_outlines: super::stored_outlines(&rich["selection_outlines"])?,
            });
        }
    }
    document.apply_search_edits(edits.into_values().collect())?;
    Ok(count)
}
