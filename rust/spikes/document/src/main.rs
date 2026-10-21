use anyhow::{Context, Result, ensure};
use moxzk_document_spike::{CleanPatchEdit, DocumentPage, OcrBlockEdit, TextContentEdit};
use serde::Deserialize;
use serde_json::Value;
use std::{collections::BTreeMap, env, fs, path::Path};

#[derive(Deserialize)]
#[serde(tag = "action", rename_all = "snake_case", deny_unknown_fields)]
enum Action {
    ApplyCleanPatches {
        patches: Vec<CleanPatchInput>,
    },
    ApplyOcr {
        edits: Vec<OcrEdit>,
    },
    AddDetectedBlocks {
        blocks_msgpack: String,
    },
    AddManualText {
        item_msgpack: String,
        block_msgpack: String,
    },
    RemoveText {
        object_id: String,
        #[serde(default)]
        previous_plain_text: Option<String>,
    },
    EditText {
        object_id: String,
        #[serde(default)]
        fields: BTreeMap<String, Value>,
        html: String,
        plain_text: Option<String>,
        source_text: Option<String>,
        #[serde(default)]
        previous_plain_text: Option<String>,
    },
    EditRegionText {
        index: usize,
        expected_object_id: String,
        source_text: Option<String>,
        translation: Option<String>,
    },
    Edit {
        object_id: String,
        fields: BTreeMap<String, Value>,
        #[serde(default)]
        previous_plain_text: Option<String>,
    },
    Undo,
    Redo,
    Navigate {
        ordinal: usize,
    },
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct CleanPatchInput {
    bbox: [i32; 4],
    png_file: String,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct OcrEdit {
    index: usize,
    expected_object_id: String,
    text: String,
    texts: Option<Vec<String>>,
    skipped_small_texts_msgpack: Option<String>,
}
fn neutral_record(path: &str) -> Result<rmpv::Value> {
    use std::io::{Cursor, Read};
    let mut bytes = Vec::new();
    fs::File::open(path)?
        .take(1024 * 1024 + 1)
        .read_to_end(&mut bytes)?;
    ensure!(bytes.len() <= 1024 * 1024, "Neutral record exceeds 1 MiB");
    let mut cursor = Cursor::new(&bytes);
    let value = rmpv::decode::read_value_with_max_depth(&mut cursor, 128)?;
    ensure!(
        cursor.position() == bytes.len() as u64,
        "Trailing neutral bytes"
    );
    Ok(value)
}
fn run() -> Result<()> {
    let args: Vec<String> = env::args().collect();
    ensure!(
        args.len() == 5,
        "Usage: document SOURCE NEW_COPY PAGE_ORDINAL ACTIONS_JSON"
    );
    let bytes = fs::read(&args[4])?;
    ensure!(bytes.len() <= 1024 * 1024, "Action file exceeds 1 MiB");
    let actions: Vec<Action> = serde_json::from_slice(&bytes)?;
    ensure!(actions.len() <= 1024, "Too many actions");
    let mut page = DocumentPage::open(
        Path::new(&args[1]),
        args[3].parse().context("Invalid page ordinal")?,
    )?;
    for action in actions {
        match action {
            Action::ApplyCleanPatches { patches } => {
                use std::io::Read;
                ensure!(patches.len() <= 4096, "Too many clean patches");
                let mut total = 0;
                let patches = patches
                    .into_iter()
                    .map(|patch| {
                        let mut png = Vec::new();
                        fs::File::open(&patch.png_file)?
                            .take(256 * 1024 * 1024 + 1)
                            .read_to_end(&mut png)?;
                        total += png.len();
                        ensure!(total <= 256 * 1024 * 1024, "Clean input exceeds 256 MiB");
                        Ok(CleanPatchEdit {
                            bbox: patch.bbox,
                            png,
                        })
                    })
                    .collect::<Result<Vec<_>>>()?;
                page.apply_clean_patches(patches)?;
            }
            Action::ApplyOcr { edits } => {
                let edits = edits
                    .into_iter()
                    .map(|edit| {
                        Ok(OcrBlockEdit {
                            index: edit.index,
                            expected_object_id: edit.expected_object_id,
                            text: edit.text,
                            texts: edit.texts,
                            skipped_small_texts: edit
                                .skipped_small_texts_msgpack
                                .as_deref()
                                .map(neutral_record)
                                .transpose()?,
                        })
                    })
                    .collect::<Result<Vec<_>>>()?;
                page.apply_ocr(edits)?;
            }
            Action::AddDetectedBlocks { blocks_msgpack } => {
                let blocks = neutral_record(&blocks_msgpack)?;
                let rmpv::Value::Array(blocks) = blocks else {
                    anyhow::bail!("Detected blocks must be an array")
                };
                page.add_detected_blocks(blocks)?;
            }
            Action::AddManualText {
                item_msgpack,
                block_msgpack,
            } => page.add_manual_text(
                neutral_record(&item_msgpack)?,
                neutral_record(&block_msgpack)?,
            )?,
            Action::RemoveText {
                object_id,
                previous_plain_text,
            } => page.remove_text(&object_id, previous_plain_text.as_deref())?,
            Action::EditText {
                object_id,
                fields,
                html,
                plain_text,
                source_text,
                previous_plain_text,
            } => page.edit_text(
                &object_id,
                &fields,
                TextContentEdit {
                    html: &html,
                    plain_text: plain_text.as_deref(),
                    source_text: source_text.as_deref(),
                    selection_outlines: rmpv::Value::Array(vec![]),
                },
                previous_plain_text.as_deref(),
            )?,
            Action::EditRegionText {
                index,
                expected_object_id,
                source_text,
                translation,
            } => page.edit_region_text(
                index,
                &expected_object_id,
                source_text.as_deref(),
                translation.as_deref(),
            )?,
            Action::Edit {
                object_id,
                fields,
                previous_plain_text,
            } => page.edit(&object_id, &fields, previous_plain_text.as_deref())?,
            Action::Undo => page.undo()?,
            Action::Redo => page.redo()?,
            Action::Navigate { ordinal } => page.navigate(ordinal)?,
        }
    }
    page.save_copy(Path::new(&args[2]))?;
    println!(
        "{}",
        serde_json::json!({"saved":true,"revision":page.revision(),"ordinal":page.ordinal(),"history":page.history_status(),"undo_limit":256,"history_byte_limit":1048576})
    );
    Ok(())
}
fn main() {
    if let Err(error) = run() {
        eprintln!("{error}");
        std::process::exit(1);
    }
}
