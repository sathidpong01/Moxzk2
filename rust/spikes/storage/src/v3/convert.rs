//! Converter from legacy v1/v2 Moxzk projects to canonical v3.

use super::{
    schema::{
        CleanPatchV3, PageCleanLayer, PageDimensions, PageLanguages, PageRecord, PageTextLayer,
        PreservedLegacyMetadata, PreservedSqliteValue, PreservedTable, ProjectLanguages,
        ProjectManifest, TextBlockV3, TextStyleV3, TranslationContext,
    },
    writer::V3PackageWriter,
};
use crate::storage::{PageSnapshot, Project};
use anyhow::{Context, Result, ensure};
use rmpv::Value;
use std::{
    collections::{BTreeMap, HashSet},
    path::Path,
};

const NATIVE_METADATA: &str = "_moxzk_v3_json";

fn native_metadata(value: &Value) -> Result<serde_json::Value> {
    match get_str(value, NATIVE_METADATA) {
        Some(json) => serde_json::from_str(json).context("Invalid preserved native-v3 metadata"),
        None => Ok(serde_json::Value::Null),
    }
}

fn native_field<T: serde::de::DeserializeOwned + Default>(
    metadata: &serde_json::Value,
    key: &str,
) -> Result<T> {
    match metadata.get(key) {
        Some(value) => Ok(serde_json::from_value(value.clone())?),
        None => Ok(T::default()),
    }
}

fn preserve_native_metadata(value: &mut Value, metadata: serde_json::Value) -> Result<()> {
    // JSON strings avoid interpreting future JSON objects as MessagePack binary/ext markers.
    crate::storage::put(
        value,
        NATIVE_METADATA,
        serde_json::to_string(&metadata)?.into(),
    )
}

/// Convert an open `Project` (v1 or v2) and write it as a canonical v3 container.
pub fn export_to_v3(
    project: &Project,
    destination: &Path,
    page_edits: &[&PageSnapshot],
    manifest_override: Option<&Value>,
    backup_legacy: bool,
) -> Result<()> {
    let mut writer = V3PackageWriter::new(destination)?;

    // 1. Build edited page lookup
    let mut edits: BTreeMap<String, &Value> = BTreeMap::new();
    for edit in page_edits {
        ensure!(
            edits.insert(edit.key.clone(), &edit.row).is_none(),
            "Duplicate edited page key: {}",
            edit.key
        );
    }

    // 2. Extract page keys and order
    let manifest_val = manifest_override.unwrap_or_else(|| project.manifest());
    let native_manifest = native_metadata(manifest_val)?;
    let page_paths = get_array(manifest_val, "original_image_files")
        .context("Missing original_image_files in manifest")?;

    let mut page_order = Vec::new();
    for (idx, _) in page_paths.iter().enumerate() {
        page_order.push(format!("page_{:04}", idx));
    }

    // 3. Extract languages
    let default_source = get_str(manifest_val, "source_lang")
        .or_else(|| get_str(manifest_val, "default_source"))
        .unwrap_or("ja")
        .to_string();
    let default_target = get_str(manifest_val, "target_lang")
        .or_else(|| get_str(manifest_val, "default_target"))
        .unwrap_or("th")
        .to_string();

    // 4. Extract translation context
    let translation_ctx = TranslationContext {
        glossary: get_str(manifest_val, "project_glossary")
            .unwrap_or("")
            .to_string(),
        story_memory: get_str(manifest_val, "project_memory")
            .unwrap_or("")
            .to_string(),
        auto_story_memory: get_bool(manifest_val, "auto_story_memory_enabled").unwrap_or(false),
        llm_model: get_str(manifest_val, "llm_model").unwrap_or("").to_string(),
        extra: if native_manifest.is_null() {
            extract_extra(
                manifest_val,
                &[
                    "project_glossary",
                    "project_memory",
                    "auto_story_memory_enabled",
                    "auto_story_memory",
                    "llm_model",
                ],
            )
        } else {
            native_field(&native_manifest, "context_extra")?
        },
    };

    // 5. Construct ProjectManifest
    let v3_manifest = ProjectManifest {
        format_version: "3.0".to_string(),
        generator: "Moxzk Rust Native 3.0".to_string(),
        created_at: get_str(manifest_val, "created_at")
            .unwrap_or("2026-10-18T00:00:00Z")
            .to_string(),
        modified_at: "2026-10-18T00:00:00Z".to_string(),
        project_title: get_str(manifest_val, "project_title")
            .unwrap_or("")
            .to_string(),
        page_order: page_order.clone(),
        languages: ProjectLanguages {
            default_source: default_source.clone(),
            default_target: default_target.clone(),
        },
        translation_context: translation_ctx,
        extra: if native_manifest.is_null() {
            extract_extra(
                manifest_val,
                &[
                    "format_version",
                    "generator",
                    "created_at",
                    "modified_at",
                    "project_title",
                    "original_image_files",
                    "source_lang",
                    "target_lang",
                    "default_source",
                    "default_target",
                ],
            )
        } else {
            native_field(&native_manifest, "extra")?
        },
    };
    writer.write_manifest(&v3_manifest)?;

    // 6. Image catalog lookup
    let unique_images = get_map(manifest_val, "unique_images");

    // 7. Process each page
    let mut referenced_blobs: HashSet<String> = HashSet::new();

    for (idx, page_path_val) in page_paths.iter().enumerate() {
        let page_key = page_path_val.as_str().context("Page path is not string")?;
        let page_id = format!("page_{:04}", idx);

        let row_val = if let Some(edited) = edits.get(page_key) {
            (*edited).clone()
        } else {
            project.page(idx)?.row
        };

        // Determine source image blob hash
        let image_ref = get(&row_val, "image_data_ref")
            .filter(|v| !v.is_nil())
            .or_else(|| get(&row_val, "image_file_ref").filter(|v| !v.is_nil()));

        let mut source_image_hash = String::new();
        let mut original_file_name = format!("{:04}.png", idx + 1);

        if let Some(ref_val) = image_ref {
            let ref_key = match ref_val {
                Value::Integer(i) => i.to_string(),
                Value::String(s) => s.as_str().unwrap_or("").to_string(),
                _ => String::new(),
            };
            if let Some(img_meta) = unique_images.and_then(|images| get_from_map(images, &ref_key))
            {
                if let Some(h) = get_str(img_meta, "hash").or_else(|| img_meta.as_str()) {
                    source_image_hash = h.to_string();
                }
                if let Some(n) = get_str(img_meta, "name") {
                    original_file_name = n.to_string();
                }
            }
        }

        if !source_image_hash.is_empty() {
            referenced_blobs.insert(source_image_hash.clone());
        }

        let state_val = get(&row_val, "image_state");
        let native_page = native_metadata(&row_val)?;

        // Encoded source dimensions are authoritative; legacy metadata may be absent or stale.
        let source_bytes = project.blob_bytes(&source_image_hash)?;
        let (width, height) = image::ImageReader::new(std::io::Cursor::new(&source_bytes))
            .with_guessed_format()?
            .into_dimensions()
            .with_context(|| format!("Read source image dimensions for {page_key}"))?;
        ensure!(
            width > 0
                && height > 0
                && width <= 32768
                && height <= 32768
                && u64::from(width) * u64::from(height) * 4 <= 256 * 1024 * 1024,
            "Source image dimensions exceed decoded pixel budget"
        );

        let page_record = PageRecord {
            page_id: page_id.clone(),
            ordinal: idx,
            original_file_name,
            dimensions: PageDimensions { width, height },
            source_image_blob: source_image_hash,
            languages: Some(PageLanguages {
                source: state_val
                    .and_then(|s| get_str(s, "source_lang"))
                    .unwrap_or(&default_source)
                    .to_string(),
                target: state_val
                    .and_then(|s| get_str(s, "target_lang"))
                    .unwrap_or(&default_target)
                    .to_string(),
            }),
            extra: {
                let mut extra = if native_page.is_null() {
                    extract_extra(
                        &row_val,
                        &["image_data_ref", "image_file_ref", "image_state", "patches"],
                    )
                } else {
                    native_field(&native_page, "extra")?
                };
                extra.insert(
                    "legacy_page_path".to_string(),
                    serde_json::Value::String(page_key.to_string()),
                );
                if let Ok(raw_bytes) = crate::storage::pack(&row_val) {
                    extra.insert(
                        "legacy_raw_row".to_string(),
                        serde_json::Value::String(to_base64(&raw_bytes)),
                    );
                }
                if let Some(state) = state_val {
                    if let Some(viewer) = get(state, "viewer_state") {
                        extra.insert("legacy_viewer_state".to_string(), value_to_json(viewer));
                    }
                    if let Some(facts) = get(state, "story_facts") {
                        extra.insert("story_facts".to_string(), value_to_json(facts));
                    }
                }
                extra
            },
        };

        // Text blocks
        let mut text_blocks = Vec::new();
        if let Some(blks) = state_val.and_then(|state| get_array(state, "blk_list")) {
            let mut block_ids = HashSet::new();
            for blk in blks {
                let data = get(blk, "data").unwrap_or(blk);
                if let Some(id) = get_str(data, "object_id").filter(|id| !id.is_empty()) {
                    ensure!(
                        block_ids.insert(id.to_owned()),
                        "Duplicate text block ID: {id}"
                    );
                }
            }
            for (b_idx, blk) in blks.iter().enumerate() {
                let block_data = if let Some(d) = get(blk, "data") {
                    d
                } else {
                    blk
                };
                let native_block = native_metadata(block_data)?;

                let bounds = extract_f64_quad(block_data, "xyxy")
                    .or_else(|| extract_f64_quad(block_data, "bounds"))
                    .unwrap_or([0.0, 0.0, 100.0, 50.0]);

                let bubble_bounds = extract_f64_quad(block_data, "bubble_xyxy")
                    .or_else(|| extract_f64_quad(block_data, "bubble_bounds"));

                let source_text = get_str(block_data, "source_text")
                    .or_else(|| get_str(block_data, "text"))
                    .unwrap_or("")
                    .to_string();

                let translation = get_str(block_data, "translation").unwrap_or("").to_string();
                let rendered_html = get_str(block_data, "rich_text").map(|s| s.to_string());

                let style = TextStyleV3 {
                    font_family: get_str(block_data, "font_family")
                        .unwrap_or("Tahoma")
                        .to_string(),
                    font_size: get_f64(block_data, "font_size").unwrap_or(24.0),
                    text_color: get_str(block_data, "text_color")
                        .unwrap_or("#000000")
                        .to_string(),
                    bold: get_bool(block_data, "bold").unwrap_or(false),
                    italic: get_bool(block_data, "italic").unwrap_or(false),
                    underline: get_bool(block_data, "underline").unwrap_or(false),
                    alignment: get_i64(block_data, "alignment").unwrap_or(0) as i32,
                    direction: get_i64(block_data, "direction").unwrap_or(0) as i32,
                    line_spacing: get_f64(block_data, "line_spacing").unwrap_or(1.25),
                    rotation: get_f64(block_data, "rotation").unwrap_or(0.0),
                    emotion: get_str(block_data, "emotion")
                        .unwrap_or("normal")
                        .to_string(),
                    extra: native_field(&native_block, "style_extra")?,
                };

                let block_id = if let Some(id) =
                    get_str(block_data, "object_id").filter(|id| !id.is_empty())
                {
                    id.to_owned()
                } else {
                    let base = format!("block_{:03}", b_idx + 1);
                    let mut id = base.clone();
                    let mut suffix = 0;
                    while !block_ids.insert(id.clone()) {
                        suffix += 1;
                        id = format!("{base}_{suffix}");
                    }
                    id
                };

                text_blocks.push(TextBlockV3 {
                    id: block_id,
                    z_order: native_block
                        .get("z_order")
                        .and_then(|v| v.as_u64())
                        .map(|z| z as usize)
                        .unwrap_or(b_idx),
                    bounds,
                    bubble_bounds,
                    source_text,
                    translation,
                    rendered_html,
                    style,
                    outlines: native_field(&native_block, "outlines")?,
                    extra: if native_block.is_null() {
                        extract_extra(
                            block_data,
                            &[
                                "xyxy",
                                "bounds",
                                "bubble_xyxy",
                                "bubble_bounds",
                                "source_text",
                                "text",
                                "translation",
                                "rich_text",
                                "font_family",
                                "font_size",
                                "text_color",
                                "bold",
                                "italic",
                                "underline",
                                "alignment",
                                "direction",
                                "line_spacing",
                                "rotation",
                                "emotion",
                            ],
                        )
                    } else {
                        native_field(&native_block, "extra")?
                    },
                });
            }
        }

        let text_layer = PageTextLayer {
            version: "3.0".to_string(),
            text_blocks,
            extra: native_field(&native_page, "text_extra")?,
        };

        // Clean patches
        let mut patches = Vec::new();
        if let Some(patches_val) = get_array(&row_val, "patches") {
            for (p_idx, patch) in patches_val.iter().enumerate() {
                let native_patch = native_metadata(patch)?;
                let png_hash = get_str(patch, "png_hash")
                    .or_else(|| get_str(patch, "hash"))
                    .unwrap_or("")
                    .to_string();

                if !png_hash.is_empty() {
                    referenced_blobs.insert(png_hash.clone());
                }

                let bounds = extract_f64_quad(patch, "bbox")
                    .or_else(|| extract_f64_quad(patch, "bounds"))
                    .unwrap_or([0.0, 0.0, 50.0, 50.0]);

                patches.push(CleanPatchV3 {
                    id: native_patch
                        .get("id")
                        .and_then(|v| v.as_str())
                        .map(str::to_owned)
                        .unwrap_or_else(|| format!("patch_{:03}", p_idx + 1)),
                    bounds,
                    png_blob_hash: png_hash,
                    extra: if native_patch.is_null() {
                        extract_extra(patch, &["png_hash", "hash", "bbox", "bounds"])
                    } else {
                        native_field(&native_patch, "extra")?
                    },
                });
            }
        }

        let clean_layer = PageCleanLayer {
            version: "3.0".to_string(),
            patches,
            extra: native_field(&native_page, "clean_extra")?,
        };

        writer.write_page(&page_record, &text_layer, &clean_layer)?;
    }

    // Retain history and extension-table assets even when no current layer references them.
    let mut all_blobs = project.conn().prepare("SELECT hash FROM blobs")?;
    for hash in all_blobs.query_map([], |row| row.get::<_, String>(0))? {
        referenced_blobs.insert(hash?);
    }
    // 8. Write all original and newly referenced blobs.
    for hash in &referenced_blobs {
        let bytes = project.blob_bytes(hash)?;
        writer.write_blob(hash, &bytes)?;
    }

    // 9. Write preserved legacy metadata and unknown tables
    let mut preserved_tables = Vec::new();
    let mut stmt = project.conn().prepare(
        "SELECT name, sql FROM sqlite_master WHERE type='table' AND name NOT IN (
            'meta', 'project_manifest', 'page_state', 'project_state',
            'blobs', 'sqlite_sequence'
        ) AND name NOT LIKE 'sqlite_%'",
    )?;
    let table_rows = stmt.query_map([], |row| {
        let name: String = row.get(0)?;
        let sql: String = row.get(1)?;
        Ok((name, sql))
    })?;
    for entry in table_rows {
        let (name, sql) = entry?;
        let mut row_stmt = project
            .conn()
            .prepare(&format!("SELECT * FROM \"{name}\""))?;
        let col_count = row_stmt.column_count();
        let mut rows = Vec::new();
        let mut query = row_stmt.query([])?;
        while let Some(r) = query.next()? {
            let mut cols = Vec::new();
            for i in 0..col_count {
                use rusqlite::types::ValueRef;
                let col_val = match r.get_ref(i)? {
                    ValueRef::Null => PreservedSqliteValue {
                        kind: "null".into(),
                        value: None,
                    },
                    ValueRef::Integer(v) => PreservedSqliteValue {
                        kind: "int".into(),
                        value: Some(v.to_string()),
                    },
                    ValueRef::Real(v) => PreservedSqliteValue {
                        kind: "real".into(),
                        value: Some(v.to_string()),
                    },
                    ValueRef::Text(v) => PreservedSqliteValue {
                        kind: "text".into(),
                        value: Some(String::from_utf8_lossy(v).into_owned()),
                    },
                    ValueRef::Blob(v) => {
                        let hex: String = v.iter().map(|b| format!("{b:02x}")).collect();
                        PreservedSqliteValue {
                            kind: "blob".into(),
                            value: Some(hex),
                        }
                    }
                };
                cols.push(col_val);
            }
            rows.push(cols);
        }
        preserved_tables.push(PreservedTable { name, sql, rows });
    }

    let mut blob_order_list = Vec::new();
    if let Ok(mut blob_stmt) = project
        .conn()
        .prepare("SELECT hash, kind, ext FROM blobs ORDER BY rowid")
        && let Ok(rows) = blob_stmt.query_map([], |row| {
            let hash: String = row.get(0)?;
            let kind: String = row.get(1)?;
            let ext: String = row.get(2)?;
            Ok((hash, kind, ext))
        })
    {
        for r in rows.flatten() {
            blob_order_list.push(serde_json::json!({
                "hash": r.0,
                "kind": r.1,
                "ext": r.2
            }));
        }
    }

    let mut preserved_extra = BTreeMap::new();
    if !blob_order_list.is_empty() {
        preserved_extra.insert(
            "legacy_blob_order".to_string(),
            serde_json::Value::Array(blob_order_list),
        );
    }

    let raw_manifest_bytes = if manifest_override.is_none() {
        project
            .conn()
            .query_row(
                "SELECT manifest_blob FROM project_manifest WHERE id=1",
                [],
                |row| row.get(0),
            )
            .ok()
            .or_else(|| crate::storage::pack(manifest_val).ok())
    } else {
        crate::storage::pack(manifest_val).ok()
    };
    if let Some(raw_bytes) = &raw_manifest_bytes {
        preserved_extra.insert(
            "legacy_raw_manifest".to_string(),
            serde_json::Value::String(to_base64(raw_bytes)),
        );
    }

    let preserved = PreservedLegacyMetadata {
        preserved_tables,
        tables: BTreeMap::new(),
        manifest_raw: Some(value_to_json(manifest_val)),
        extra: preserved_extra,
    };
    writer.write_preserved_metadata(&preserved)?;

    // 10. Persist atomically
    writer.persist_replace(destination, backup_legacy)?;
    Ok(())
}

fn get<'a>(val: &'a Value, key: &str) -> Option<&'a Value> {
    val.as_map()?
        .iter()
        .find(|(k, _)| k.as_str() == Some(key))
        .map(|(_, v)| v)
}

fn get_mut<'a>(val: &'a mut Value, key: &str) -> Option<&'a mut Value> {
    match val {
        Value::Map(entries) => entries
            .iter_mut()
            .find(|(k, _)| k.as_str() == Some(key))
            .map(|(_, v)| v),
        _ => None,
    }
}

fn remove_key(val: &mut Value, key: &str) {
    if let Value::Map(entries) = val {
        entries.retain(|(k, _)| k.as_str() != Some(key));
    }
}

const BASE64_ALPHABET: &[u8; 64] =
    b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

pub(crate) fn to_base64(data: &[u8]) -> String {
    let mut out = String::with_capacity(data.len().div_ceil(3) * 4);
    for chunk in data.chunks(3) {
        let b0 = chunk[0];
        let b1 = chunk.get(1).copied().unwrap_or(0);
        let b2 = chunk.get(2).copied().unwrap_or(0);
        out.push(BASE64_ALPHABET[(b0 >> 2) as usize] as char);
        out.push(BASE64_ALPHABET[(((b0 & 3) << 4) | (b1 >> 4)) as usize] as char);
        if chunk.len() > 1 {
            out.push(BASE64_ALPHABET[(((b1 & 15) << 2) | (b2 >> 6)) as usize] as char);
        } else {
            out.push('=');
        }
        if chunk.len() > 2 {
            out.push(BASE64_ALPHABET[(b2 & 63) as usize] as char);
        } else {
            out.push('=');
        }
    }
    out
}

pub(crate) fn from_base64(s: &str) -> Option<Vec<u8>> {
    let s = s.trim();
    let mut out = Vec::with_capacity(s.len() * 3 / 4);
    let mut buf = 0u32;
    let mut bits = 0;
    for &byte in s.as_bytes() {
        let val = match byte {
            b'A'..=b'Z' => byte - b'A',
            b'a'..=b'z' => byte - b'a' + 26,
            b'0'..=b'9' => byte - b'0' + 52,
            b'+' => 62,
            b'/' => 63,
            b'=' => break,
            b' ' | b'\r' | b'\n' | b'\t' => continue,
            _ => return None,
        };
        buf = (buf << 6) | (val as u32);
        bits += 6;
        if bits >= 8 {
            bits -= 8;
            out.push((buf >> bits) as u8);
        }
    }
    Some(out)
}

fn get_from_map<'a>(entries: &'a [(Value, Value)], key: &str) -> Option<&'a Value> {
    entries
        .iter()
        .find(|(k, _)| k.as_str() == Some(key))
        .map(|(_, v)| v)
}

fn get_str<'a>(val: &'a Value, key: &str) -> Option<&'a str> {
    get(val, key).and_then(Value::as_str)
}

fn get_bool(val: &Value, key: &str) -> Option<bool> {
    get(val, key).and_then(Value::as_bool)
}

fn get_i64(val: &Value, key: &str) -> Option<i64> {
    get(val, key).and_then(Value::as_i64)
}

fn get_f64(val: &Value, key: &str) -> Option<f64> {
    get(val, key).and_then(|v| v.as_f64().or_else(|| v.as_i64().map(|i| i as f64)))
}

fn get_array<'a>(val: &'a Value, key: &str) -> Option<&'a [Value]> {
    get(val, key)
        .and_then(Value::as_array)
        .map(|a| a.as_slice())
}

fn get_map<'a>(val: &'a Value, key: &str) -> Option<&'a [(Value, Value)]> {
    get(val, key).and_then(Value::as_map).map(|m| m.as_slice())
}

fn extract_f64_quad(val: &Value, key: &str) -> Option<[f64; 4]> {
    let raw = get(val, key)?;
    extract_f64_quad_from_value(raw)
}

fn extract_f64_quad_from_value(val: &Value) -> Option<[f64; 4]> {
    if let Some(arr) = val.as_array()
        && arr.len() == 4
    {
        return Some([
            arr[0]
                .as_f64()
                .or_else(|| arr[0].as_i64().map(|i| i as f64))?,
            arr[1]
                .as_f64()
                .or_else(|| arr[1].as_i64().map(|i| i as f64))?,
            arr[2]
                .as_f64()
                .or_else(|| arr[2].as_i64().map(|i| i as f64))?,
            arr[3]
                .as_f64()
                .or_else(|| arr[3].as_i64().map(|i| i as f64))?,
        ]);
    }
    if let Some(type_str) = get_str(val, "type") {
        if type_str == "tuple" {
            if let Some(data) = get(val, "data") {
                return extract_f64_quad_from_value(data);
            }
        } else if type_str == "numpy.ndarray" {
            let bytes = get(val, "data")?.as_slice()?;
            let dtype = get_str(val, "dtype")?;
            match dtype {
                "int32" if bytes.len() >= 16 => {
                    let c0 = i32::from_le_bytes(bytes[0..4].try_into().ok()?) as f64;
                    let c1 = i32::from_le_bytes(bytes[4..8].try_into().ok()?) as f64;
                    let c2 = i32::from_le_bytes(bytes[8..12].try_into().ok()?) as f64;
                    let c3 = i32::from_le_bytes(bytes[12..16].try_into().ok()?) as f64;
                    return Some([c0, c1, c2, c3]);
                }
                "int64" if bytes.len() >= 32 => {
                    let c0 = i64::from_le_bytes(bytes[0..8].try_into().ok()?) as f64;
                    let c1 = i64::from_le_bytes(bytes[8..16].try_into().ok()?) as f64;
                    let c2 = i64::from_le_bytes(bytes[16..24].try_into().ok()?) as f64;
                    let c3 = i64::from_le_bytes(bytes[24..32].try_into().ok()?) as f64;
                    return Some([c0, c1, c2, c3]);
                }
                "float32" if bytes.len() >= 16 => {
                    let c0 = f32::from_le_bytes(bytes[0..4].try_into().ok()?) as f64;
                    let c1 = f32::from_le_bytes(bytes[4..8].try_into().ok()?) as f64;
                    let c2 = f32::from_le_bytes(bytes[8..12].try_into().ok()?) as f64;
                    let c3 = f32::from_le_bytes(bytes[12..16].try_into().ok()?) as f64;
                    return Some([c0, c1, c2, c3]);
                }
                "float64" if bytes.len() >= 32 => {
                    let c0 = f64::from_le_bytes(bytes[0..8].try_into().ok()?);
                    let c1 = f64::from_le_bytes(bytes[8..16].try_into().ok()?);
                    let c2 = f64::from_le_bytes(bytes[16..24].try_into().ok()?);
                    let c3 = f64::from_le_bytes(bytes[24..32].try_into().ok()?);
                    return Some([c0, c1, c2, c3]);
                }
                _ => {}
            }
        }
    }
    None
}

fn extract_extra(val: &Value, exclude: &[&str]) -> BTreeMap<String, serde_json::Value> {
    let mut extra = BTreeMap::new();
    if let Some(map) = val.as_map() {
        for (k, v) in map {
            if let Some(ks) = k
                .as_str()
                .filter(|ks| *ks != NATIVE_METADATA && !exclude.contains(ks))
            {
                extra.insert(ks.to_string(), value_to_json(v));
            }
        }
    }
    extra
}

/// Losslessly convert rmpv::Value to serde_json::Value.
pub fn value_to_json(val: &Value) -> serde_json::Value {
    match val {
        Value::Nil => serde_json::Value::Null,
        Value::Boolean(b) => serde_json::Value::Bool(*b),
        Value::Integer(i) => {
            if let Some(i64_val) = i.as_i64() {
                serde_json::Value::Number(i64_val.into())
            } else if let Some(u64_val) = i.as_u64() {
                serde_json::Value::Number(u64_val.into())
            } else {
                serde_json::Value::Null
            }
        }
        Value::F32(f) => serde_json::Number::from_f64(*f as f64)
            .map(serde_json::Value::Number)
            .unwrap_or(serde_json::Value::Null),
        Value::F64(f) => serde_json::Number::from_f64(*f)
            .map(serde_json::Value::Number)
            .unwrap_or(serde_json::Value::Null),
        Value::String(s) => serde_json::Value::String(s.as_str().unwrap_or("").to_string()),
        Value::Binary(bytes) => {
            // Encode binary data as array of bytes or hex
            let arr: Vec<serde_json::Value> =
                bytes.iter().map(|&b| serde_json::Value::from(b)).collect();
            serde_json::json!({ "type": "binary", "data": arr })
        }
        Value::Array(items) => serde_json::Value::Array(items.iter().map(value_to_json).collect()),
        Value::Map(entries) => {
            let mut map = serde_json::Map::new();
            for (k, v) in entries {
                let key_str = match k {
                    Value::String(s) => s.as_str().unwrap_or("").to_string(),
                    Value::Integer(i) => i.to_string(),
                    _ => format!("{:?}", k),
                };
                map.insert(key_str, value_to_json(v));
            }
            serde_json::Value::Object(map)
        }
        Value::Ext(type_id, data) => {
            let arr: Vec<serde_json::Value> =
                data.iter().map(|&b| serde_json::Value::from(b)).collect();
            serde_json::json!({ "type": "ext", "ext_type": type_id, "data": arr })
        }
    }
}

/// Convert serde_json::Value back to rmpv::Value.
pub fn json_to_value(val: &serde_json::Value) -> Value {
    match val {
        serde_json::Value::Null => Value::Nil,
        serde_json::Value::Bool(b) => Value::Boolean(*b),
        serde_json::Value::Number(n) => {
            if let Some(i) = n.as_i64() {
                Value::from(i)
            } else if let Some(u) = n.as_u64() {
                Value::from(u)
            } else if let Some(f) = n.as_f64() {
                Value::F64(f)
            } else {
                Value::Nil
            }
        }
        serde_json::Value::String(s) => Value::from(s.as_str()),
        serde_json::Value::Array(arr) => Value::Array(arr.iter().map(json_to_value).collect()),
        serde_json::Value::Object(obj) => {
            if obj.get("type").and_then(|v| v.as_str()) == Some("binary")
                && let Some(data) = obj.get("data").and_then(|v| v.as_array())
            {
                let bytes: Vec<u8> = data
                    .iter()
                    .filter_map(|b| b.as_u64().map(|n| n as u8))
                    .collect();
                return Value::Binary(bytes);
            }
            if obj.get("type").and_then(|v| v.as_str()) == Some("ext")
                && let (Some(ext_type), Some(data)) = (
                    obj.get("ext_type").and_then(|v| v.as_i64()),
                    obj.get("data").and_then(|v| v.as_array()),
                )
            {
                let bytes: Vec<u8> = data
                    .iter()
                    .filter_map(|b| b.as_u64().map(|n| n as u8))
                    .collect();
                return Value::Ext(ext_type as i8, bytes);
            }
            let entries = obj
                .iter()
                .map(|(k, v)| (Value::from(k.as_str()), json_to_value(v)))
                .collect();
            Value::Map(entries)
        }
    }
}

/// Load a canonical v3 container package into a temporary SQLite connection for Project manipulation.
pub fn import_v3_to_conn(path: &Path, conn: &rusqlite::Connection) -> Result<()> {
    crate::storage::schema(conn)?;
    // Import all rows atomically instead of syncing every restored fingerprint separately.
    let transaction = conn.unchecked_transaction()?;
    conn.execute(
        "INSERT OR REPLACE INTO meta VALUES('project_format_version','2')",
        [],
    )?;

    let mut reader = super::V3Reader::open(path)?;
    let mut zip_file = zip::ZipArchive::new(std::fs::File::open(path)?)?;

    let preserved_meta = reader.read_preserved_metadata()?;

    // Load blobs: if legacy_blob_order is present, restore in exact original rowid order
    let mut inserted_blobs = std::collections::HashSet::new();
    if let Some(blob_list) = preserved_meta
        .as_ref()
        .and_then(|p| p.extra.get("legacy_blob_order"))
        .and_then(|v| v.as_array())
    {
        for entry in blob_list {
            let hash = entry.get("hash").and_then(|v| v.as_str()).unwrap_or("");
            let kind = entry
                .get("kind")
                .and_then(|v| v.as_str())
                .unwrap_or("asset");
            let ext = entry.get("ext").and_then(|v| v.as_str()).unwrap_or("");
            let entry_name = format!("blobs/{}", hash);
            if let Ok(mut zip_entry) = zip_file.by_name(&entry_name) {
                let mut data = Vec::new();
                std::io::Read::read_to_end(&mut zip_entry, &mut data)?;
                conn.execute(
                    "INSERT OR REPLACE INTO blobs VALUES(?1, ?2, ?3, ?4, ?5)",
                    rusqlite::params![hash, kind, ext, data.len() as i64, data],
                )?;
                inserted_blobs.insert(hash.to_string());
            }
        }
    }

    // Load any remaining blobs from blobs/* that weren't in legacy_blob_order
    for i in 0..zip_file.len() {
        let mut entry = zip_file.by_index(i)?;
        let name = entry.name().ok().map(|s| s.to_string()).unwrap_or_default();
        if let Some(hash) = name
            .strip_prefix("blobs/")
            .filter(|h| !h.is_empty() && !entry.is_dir() && !inserted_blobs.contains(*h))
        {
            let mut data = Vec::new();
            std::io::Read::read_to_end(&mut entry, &mut data)?;
            conn.execute(
                "INSERT OR REPLACE INTO blobs VALUES(?1, 'asset', '', ?2, ?3)",
                rusqlite::params![hash, data.len() as i64, data],
            )?;
        }
    }

    // Build manifest
    let manifest = reader.manifest().clone();
    let mut manifest_val = crate::storage::empty_map();

    let mut original_image_files = Vec::new();
    let mut unique_images = Vec::new();
    let mut seen_keys = std::collections::HashSet::new();

    for (idx, page_id) in manifest.page_order.iter().enumerate() {
        let record = reader.read_page_record(page_id)?;
        let key = if let Some(legacy_path) = record
            .extra
            .get("legacy_page_path")
            .and_then(|v| v.as_str())
            .filter(|s| !s.is_empty())
        {
            legacy_path.to_string()
        } else if !seen_keys.contains(&record.original_file_name) {
            record.original_file_name.clone()
        } else {
            format!("{}_{}", idx, record.original_file_name)
        };
        seen_keys.insert(key.clone());
        original_image_files.push(Value::from(key.as_str()));

        let img_ref = idx.to_string();
        let mut img_meta = crate::storage::empty_map();
        crate::storage::put(
            &mut img_meta,
            "hash",
            record.source_image_blob.as_str().into(),
        )?;
        crate::storage::put(
            &mut img_meta,
            "name",
            record.original_file_name.as_str().into(),
        )?;
        unique_images.push((Value::from(img_ref.as_str()), img_meta));

        // Build page row
        let row_val = if let Some(legacy_raw) = record
            .extra
            .get("legacy_raw_row")
            .and_then(|v| v.as_str())
            .and_then(from_base64)
        {
            let mut row = crate::storage::unpack(&legacy_raw)?;
            if let Some(state_val) = get_mut(&mut row, "image_state") {
                if let Some(facts_json) = record.extra.get("story_facts") {
                    if get(state_val, "story_facts").map(value_to_json).as_ref() != Some(facts_json)
                    {
                        crate::storage::put(state_val, "story_facts", json_to_value(facts_json))?;
                    }
                } else {
                    remove_key(state_val, "story_facts");
                }
            }
            row
        } else {
            let text_layer = reader.read_text_layer(page_id)?;
            let clean_layer = reader.read_clean_layer(page_id)?;

            let mut row_val = crate::storage::empty_map();
            let mut state_val = crate::storage::empty_map();
            preserve_native_metadata(
                &mut row_val,
                serde_json::json!({
                    "extra": record.extra,
                    "text_extra": text_layer.extra,
                    "clean_extra": clean_layer.extra,
                }),
            )?;

            crate::storage::put(
                &mut state_val,
                "dimensions",
                Value::Array(vec![
                    (record.dimensions.width as i64).into(),
                    (record.dimensions.height as i64).into(),
                ]),
            )?;

            if let Some(langs) = &record.languages {
                crate::storage::put(&mut state_val, "source_lang", langs.source.as_str().into())?;
                crate::storage::put(&mut state_val, "target_lang", langs.target.as_str().into())?;
            }

            let mut blk_list = Vec::new();
            for tb in &text_layer.text_blocks {
                let mut blk = crate::storage::empty_map();
                crate::storage::put(
                    &mut blk,
                    "xyxy",
                    Value::Array(vec![
                        Value::F64(tb.bounds[0]),
                        Value::F64(tb.bounds[1]),
                        Value::F64(tb.bounds[2]),
                        Value::F64(tb.bounds[3]),
                    ]),
                )?;
                if let Some(bb) = tb.bubble_bounds {
                    crate::storage::put(
                        &mut blk,
                        "bubble_xyxy",
                        Value::Array(vec![
                            Value::F64(bb[0]),
                            Value::F64(bb[1]),
                            Value::F64(bb[2]),
                            Value::F64(bb[3]),
                        ]),
                    )?;
                }
                crate::storage::put(&mut blk, "source_text", tb.source_text.as_str().into())?;
                crate::storage::put(&mut blk, "text", tb.source_text.as_str().into())?;
                crate::storage::put(&mut blk, "translation", tb.translation.as_str().into())?;
                if let Some(html) = &tb.rendered_html {
                    crate::storage::put(&mut blk, "rich_text", html.as_str().into())?;
                }
                crate::storage::put(
                    &mut blk,
                    "font_family",
                    tb.style.font_family.as_str().into(),
                )?;
                crate::storage::put(&mut blk, "font_size", Value::F64(tb.style.font_size))?;
                crate::storage::put(&mut blk, "text_color", tb.style.text_color.as_str().into())?;
                crate::storage::put(&mut blk, "bold", tb.style.bold.into())?;
                crate::storage::put(&mut blk, "italic", tb.style.italic.into())?;
                crate::storage::put(&mut blk, "underline", tb.style.underline.into())?;
                crate::storage::put(&mut blk, "alignment", (tb.style.alignment as i64).into())?;
                crate::storage::put(&mut blk, "direction", (tb.style.direction as i64).into())?;
                crate::storage::put(&mut blk, "line_spacing", Value::F64(tb.style.line_spacing))?;
                crate::storage::put(&mut blk, "rotation", Value::F64(tb.style.rotation))?;
                crate::storage::put(&mut blk, "emotion", tb.style.emotion.as_str().into())?;
                crate::storage::put(&mut blk, "object_id", tb.id.as_str().into())?;
                preserve_native_metadata(
                    &mut blk,
                    serde_json::json!({
                        "extra": tb.extra, "style_extra": tb.style.extra,
                        "outlines": tb.outlines, "z_order": tb.z_order,
                    }),
                )?;

                let mut block_container = crate::storage::empty_map();
                crate::storage::put(&mut block_container, "type", "textblock".into())?;
                crate::storage::put(&mut block_container, "data", blk)?;
                blk_list.push(block_container);
            }
            crate::storage::put(&mut state_val, "blk_list", Value::Array(blk_list))?;

            let mut patches = Vec::new();
            for p in clean_layer.patches {
                let mut patch = crate::storage::empty_map();
                preserve_native_metadata(
                    &mut patch,
                    serde_json::json!({
                        "id": p.id, "extra": p.extra,
                    }),
                )?;
                crate::storage::put(&mut patch, "png_hash", p.png_blob_hash.as_str().into())?;
                crate::storage::put(
                    &mut patch,
                    "bbox",
                    Value::Array(vec![
                        Value::F64(p.bounds[0]),
                        Value::F64(p.bounds[1]),
                        Value::F64(p.bounds[2]),
                        Value::F64(p.bounds[3]),
                    ]),
                )?;
                patches.push(patch);
            }

            let viewer = if let Some(v_json) = record.extra.get("legacy_viewer_state") {
                json_to_value(v_json)
            } else {
                let mut viewer_map = crate::storage::empty_map();
                let mut text_items = Vec::new();
                for tb in &text_layer.text_blocks {
                    let mut item = crate::storage::empty_map();
                    crate::storage::put(&mut item, "object_id", tb.id.as_str().into())?;
                    let text = tb.rendered_html.as_deref().unwrap_or_else(|| {
                        if tb.translation.is_empty() {
                            &tb.source_text
                        } else {
                            &tb.translation
                        }
                    });
                    crate::storage::put(&mut item, "text", text.into())?;
                    crate::storage::put(
                        &mut item,
                        "position",
                        Value::Array(vec![Value::F64(tb.bounds[0]), Value::F64(tb.bounds[1])]),
                    )?;
                    crate::storage::put(
                        &mut item,
                        "font_family",
                        tb.style.font_family.as_str().into(),
                    )?;
                    crate::storage::put(&mut item, "font_size", Value::F64(tb.style.font_size))?;
                    crate::storage::put(
                        &mut item,
                        "text_color",
                        tb.style.text_color.as_str().into(),
                    )?;
                    crate::storage::put(&mut item, "bold", tb.style.bold.into())?;
                    crate::storage::put(&mut item, "italic", tb.style.italic.into())?;
                    crate::storage::put(&mut item, "underline", tb.style.underline.into())?;
                    crate::storage::put(
                        &mut item,
                        "alignment",
                        (tb.style.alignment as i64).into(),
                    )?;
                    crate::storage::put(
                        &mut item,
                        "direction",
                        (tb.style.direction as i64).into(),
                    )?;
                    crate::storage::put(
                        &mut item,
                        "line_spacing",
                        Value::F64(tb.style.line_spacing),
                    )?;
                    crate::storage::put(&mut item, "rotation", Value::F64(tb.style.rotation))?;
                    text_items.push(item);
                }
                crate::storage::put(
                    &mut viewer_map,
                    "text_items_state",
                    Value::Array(text_items),
                )?;
                viewer_map
            };
            crate::storage::put(&mut state_val, "viewer_state", viewer)?;
            if let Some(facts_json) = record.extra.get("story_facts") {
                crate::storage::put(&mut state_val, "story_facts", json_to_value(facts_json))?;
            }
            crate::storage::put(&mut state_val, "brush_strokes", Value::Array(Vec::new()))?;
            crate::storage::put(&mut state_val, "skip", false.into())?;
            crate::storage::put(&mut state_val, "export_group_name", "moxzk_export".into())?;

            crate::storage::put(&mut row_val, "image_state", state_val)?;
            crate::storage::put(&mut row_val, "patches", Value::Array(patches))?;
            crate::storage::put(&mut row_val, "image_file_ref", img_ref.as_str().into())?;
            crate::storage::put(&mut row_val, "image_data_ref", img_ref.as_str().into())?;
            crate::storage::put(
                &mut row_val,
                "image_history_refs",
                Value::Array(vec![img_ref.as_str().into()]),
            )?;
            crate::storage::put(
                &mut row_val,
                "in_memory_history_refs",
                Value::Array(Vec::new()),
            )?;
            row_val
        };

        conn.execute(
            "INSERT INTO page_state VALUES(?1, ?2)",
            rusqlite::params![key, crate::storage::pack(&row_val)?],
        )?;
    }

    let has_legacy_manifest = preserved_meta
        .as_ref()
        .and_then(|p| p.extra.get("legacy_raw_manifest"))
        .and_then(|v| v.as_str())
        .and_then(from_base64);

    let manifest_bytes = if let Some(legacy_bytes) = has_legacy_manifest {
        let mut val = crate::storage::unpack(&legacy_bytes)?;
        let mut modified = false;

        let cur_glossary = get_str(&val, "project_glossary").unwrap_or("");
        if manifest.translation_context.glossary != cur_glossary {
            crate::storage::put(
                &mut val,
                "project_glossary",
                manifest.translation_context.glossary.as_str().into(),
            )?;
            modified = true;
        }

        let cur_memory = get_str(&val, "project_memory").unwrap_or("");
        if manifest.translation_context.story_memory != cur_memory {
            crate::storage::put(
                &mut val,
                "project_memory",
                manifest.translation_context.story_memory.as_str().into(),
            )?;
            modified = true;
        }

        let cur_auto = get_bool(&val, "auto_story_memory_enabled").unwrap_or(false);
        if manifest.translation_context.auto_story_memory != cur_auto {
            crate::storage::put(
                &mut val,
                "auto_story_memory_enabled",
                manifest.translation_context.auto_story_memory.into(),
            )?;
            modified = true;
        }

        for (k, v) in &manifest.translation_context.extra {
            if get(&val, k).map(value_to_json).as_ref() != Some(v) {
                crate::storage::put(&mut val, k, json_to_value(v))?;
                modified = true;
            }
        }

        if modified {
            crate::storage::pack(&val)?
        } else {
            legacy_bytes
        }
    } else {
        preserve_native_metadata(
            &mut manifest_val,
            serde_json::json!({
                "extra": manifest.extra,
                "context_extra": manifest.translation_context.extra,
            }),
        )?;
        crate::storage::put(
            &mut manifest_val,
            "created_at",
            manifest.created_at.as_str().into(),
        )?;
        crate::storage::put(
            &mut manifest_val,
            "project_title",
            manifest.project_title.as_str().into(),
        )?;
        crate::storage::put(
            &mut manifest_val,
            "source_lang",
            manifest.languages.default_source.as_str().into(),
        )?;
        crate::storage::put(
            &mut manifest_val,
            "target_lang",
            manifest.languages.default_target.as_str().into(),
        )?;
        crate::storage::put(
            &mut manifest_val,
            "llm_model",
            manifest.translation_context.llm_model.as_str().into(),
        )?;

        crate::storage::put(
            &mut manifest_val,
            "original_image_files",
            Value::Array(original_image_files),
        )?;
        crate::storage::put(
            &mut manifest_val,
            "unique_images",
            Value::Map(unique_images),
        )?;
        if get(&manifest_val, "current_history_index").is_none() {
            crate::storage::put(
                &mut manifest_val,
                "current_history_index",
                Value::Map(Vec::new()),
            )?;
        }
        if get(&manifest_val, "current_image_index").is_none() {
            crate::storage::put(&mut manifest_val, "current_image_index", 0.into())?;
        }
        if get(&manifest_val, "webtoon_mode").is_none() {
            crate::storage::put(&mut manifest_val, "webtoon_mode", false.into())?;
        }
        if get(&manifest_val, "webtoon_view_state").is_none() {
            crate::storage::put(
                &mut manifest_val,
                "webtoon_view_state",
                crate::storage::empty_map(),
            )?;
        }
        if get(&manifest_val, "displayed_images").is_none() {
            crate::storage::put(
                &mut manifest_val,
                "displayed_images",
                Value::Array(Vec::new()),
            )?;
        }
        if get(&manifest_val, "loaded_images").is_none() {
            crate::storage::put(&mut manifest_val, "loaded_images", Value::Array(Vec::new()))?;
        }
        if get(&manifest_val, "llm_extra_context").is_none() {
            crate::storage::put(&mut manifest_val, "llm_extra_context", "".into())?;
        }
        crate::storage::put(
            &mut manifest_val,
            "project_glossary",
            manifest.translation_context.glossary.as_str().into(),
        )?;
        crate::storage::put(
            &mut manifest_val,
            "project_memory",
            manifest.translation_context.story_memory.as_str().into(),
        )?;
        crate::storage::put(
            &mut manifest_val,
            "auto_story_memory_enabled",
            manifest.translation_context.auto_story_memory.into(),
        )?;
        if get(&manifest_val, "auto_story_memory").is_none() {
            crate::storage::put(&mut manifest_val, "auto_story_memory", "".into())?;
        }
        if get(&manifest_val, "summarized_story_pages").is_none() {
            crate::storage::put(
                &mut manifest_val,
                "summarized_story_pages",
                Value::Array(Vec::new()),
            )?;
        }
        if get(&manifest_val, "llm_story_continuity").is_none() {
            crate::storage::put(
                &mut manifest_val,
                "llm_story_continuity",
                crate::storage::empty_map(),
            )?;
        }
        crate::storage::pack(&manifest_val)?
    };

    conn.execute(
        "INSERT INTO project_manifest VALUES(1, ?1)",
        [&manifest_bytes],
    )?;

    // Restore preserved legacy/unknown tables if present
    if let Some(preserved) = preserved_meta {
        for table in preserved.preserved_tables {
            // Only these empty importer placeholders may be replaced by their original schema.
            let placeholder = match table.name.as_str() {
                "source_fingerprints" => Some("\"source_fingerprints\""),
                "batch_report" => Some("\"batch_report\""),
                _ => None,
            };
            if let Some(name) = placeholder {
                let count: i64 =
                    conn.query_row(&format!("SELECT COUNT(*) FROM {name}"), [], |row| {
                        row.get(0)
                    })?;
                ensure!(
                    count == 0,
                    "Refusing to replace nonempty preserved table {name}"
                );
                conn.execute_batch(&format!("DROP TABLE {name}"))?;
            }
            conn.execute_batch(&table.sql)?;
            if !table.rows.is_empty() {
                let col_count = table.rows[0].len();
                let placeholders = vec!["?"; col_count].join(", ");
                let insert_sql =
                    format!("INSERT INTO \"{}\" VALUES ({})", table.name, placeholders);
                let mut insert_stmt = conn.prepare(&insert_sql)?;
                for row in table.rows {
                    let params_vec = row
                        .into_iter()
                        .map(restore_sqlite_value)
                        .collect::<Result<Vec<_>>>()?;
                    insert_stmt.execute(rusqlite::params_from_iter(params_vec))?;
                }
            }
        }
    }

    transaction.commit()?;
    Ok(())
}

fn restore_sqlite_value(value: PreservedSqliteValue) -> Result<rusqlite::types::Value> {
    use rusqlite::types::Value;
    if value.kind == "null" {
        ensure!(value.value.is_none(), "Preserved NULL has a payload");
        return Ok(Value::Null);
    }
    let payload = value.value.context("Missing preserved SQLite value")?;
    Ok(match value.kind.as_str() {
        "int" => Value::Integer(payload.parse().context("Invalid preserved integer")?),
        "real" => Value::Real(payload.parse().context("Invalid preserved real")?),
        "text" => Value::Text(payload),
        "blob" => {
            ensure!(
                payload.is_ascii() && payload.len().is_multiple_of(2),
                "Invalid preserved blob hex"
            );
            let bytes = payload
                .as_bytes()
                .as_chunks::<2>()
                .0
                .iter()
                .map(|pair| -> Result<u8> {
                    Ok(u8::from_str_radix(std::str::from_utf8(pair)?, 16)?)
                })
                .collect::<Result<Vec<_>>>()?;
            Value::Blob(bytes)
        }
        kind => anyhow::bail!("Unsupported preserved SQLite value type: {kind}"),
    })
}
