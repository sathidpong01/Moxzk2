use anyhow::{Context, Result, bail, ensure};
use moxzk_storage_spike::{PageSnapshot, Project};
use moxzk_translation_spike::{
    PageState, TextBlock, TranslationRequest, TranslationResult, apply_result,
};
use rmpv::Value;
use serde_json::Value as Json;
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, HashSet},
    path::Path,
    sync::atomic::{AtomicBool, Ordering},
};

const MAX_HISTORY: usize = 256;
const MAX_HISTORY_BYTES: usize = 1024 * 1024;
const MAX_DETECTED_BLOCKS: usize = 4096;

/// Owned processing view; malformed or unknown stored entries retain their index and error.
#[derive(serde::Serialize)]
pub struct BlockView {
    pub index: usize,
    pub object_id: String,
    pub xyxy: Option<[f64; 4]>,
    pub text_class: String,
    pub text: String,
    pub translation: String,
    pub direction: String,
    pub source_lang: String,
    pub script: String,
    pub lines: Option<Vec<TextLine>>,
    pub angle: f64,
    pub bubble_xyxy: Option<[f64; 4]>,
    pub font_color: Option<[u8; 3]>,
    pub error: Option<String>,
}

/// Owned processing geometry; normalization never changes stored neutral values.
#[derive(Debug, PartialEq, serde::Serialize)]
#[serde(untagged)]
pub enum TextLine {
    Rectangle([f64; 4]),
    Quad([[f64; 2]; 4]),
}

/// Canonical Python-compatible neutral TextBlock defaults; the caller supplies its stable ID.
pub fn new_text_block(
    object_id: &str,
    xyxy: [i32; 4],
    source_lang: &str,
    target_lang: &str,
) -> Result<Value> {
    ensure!(
        !object_id.is_empty() && object_id.len() <= 256,
        "Invalid TextBlock identity"
    );
    ensure!(
        xyxy[0] < xyxy[2] && xyxy[1] < xyxy[3],
        "Invalid TextBlock bounds"
    );
    let mut data = vec![
        (
            "xyxy".into(),
            Value::Map(vec![
                ("type".into(), "numpy.ndarray".into()),
                ("dtype".into(), "int32".into()),
                ("shape".into(), Value::Array(vec![4.into()])),
                (
                    "data".into(),
                    Value::Binary(xyxy.iter().flat_map(|v| v.to_le_bytes()).collect()),
                ),
            ]),
        ),
        ("object_id".into(), object_id.into()),
        ("source_lang".into(), source_lang.into()),
        ("target_lang".into(), target_lang.into()),
    ];
    for name in [
        "segm_pts",
        "bubble_xyxy",
        "lines",
        "story_generated_translation",
        "story_previous_translation",
    ] {
        data.push((name.into(), Value::Nil));
    }
    for name in [
        "text_class",
        "text",
        "translation",
        "alignment",
        "script",
        "direction",
    ] {
        data.push((name.into(), "".into()));
    }
    for name in ["texts", "skipped_small_texts"] {
        data.push((name.into(), Value::Array(Vec::new())));
    }
    for name in ["tr_origin_point", "font_color"] {
        data.push((name.into(), tagged("tuple", Value::Array(Vec::new()))));
    }
    for name in ["angle", "min_font_size", "max_font_size"] {
        data.push((name.into(), 0.into()));
    }
    data.extend([
        ("emotion".into(), "normal".into()),
        ("line_spacing".into(), 1.into()),
        ("layout_overflow".into(), false.into()),
    ]);
    Ok(tagged("textblock", Value::Map(data)))
}

fn bounds(value: &Value) -> Result<[f64; 4]> {
    let values = coordinates(value, 4)?;
    let bounds = [values[0], values[1], values[2], values[3]];
    ensure!(
        bounds
            .iter()
            .all(|v| *v >= i32::MIN as f64 && *v <= i32::MAX as f64)
            && bounds[0] < bounds[2]
            && bounds[1] < bounds[3],
        "Invalid TextBlock bounds"
    );
    Ok(bounds)
}

fn block_view(index: usize, block: &Value) -> BlockView {
    let mut view = BlockView {
        index,
        object_id: String::new(),
        xyxy: None,
        text_class: String::new(),
        text: String::new(),
        translation: String::new(),
        direction: String::new(),
        source_lang: String::new(),
        script: String::new(),
        lines: None,
        angle: 0.,
        bubble_xyxy: None,
        font_color: None,
        error: None,
    };
    let mut read = || -> Result<()> {
        ensure!(
            field(block, "type")?.as_str() == Some("textblock"),
            "Unknown block tag"
        );
        let data = field(block, "data")?;
        let text = |name| {
            field(data, name)
                .ok()
                .and_then(Value::as_str)
                .unwrap_or("")
                .to_owned()
        };
        view.object_id = text("object_id");
        view.text_class = text("text_class");
        view.text = match field(data, "text").ok() {
            None | Some(Value::Nil) => String::new(),
            Some(value) => value.as_str().context("Invalid source text")?.to_owned(),
        };
        view.translation = text("translation");
        view.direction = text("direction");
        view.source_lang = text("source_lang");
        view.script = text("script");
        let xyxy = bounds(field(data, "xyxy")?)?;
        let angle = match field(data, "angle").ok() {
            Some(v) => v.as_f64().context("Invalid block angle")?,
            None => 0.,
        };
        ensure!(angle.is_finite(), "Invalid block angle");
        let bubble = field(data, "bubble_xyxy")
            .ok()
            .filter(|v| !v.is_nil())
            .map(bounds)
            .transpose()?;
        let color = field(data, "font_color")
            .ok()
            .filter(|v| !v.is_nil())
            .and_then(|v| {
                let v = coordinates(v, 3).ok()?;
                if v.iter()
                    .all(|n| (0. ..=255.).contains(n) && n.fract() == 0.)
                {
                    Some([v[0] as u8, v[1] as u8, v[2] as u8])
                } else {
                    None
                }
            });
        view.xyxy = Some(xyxy);
        view.angle = angle;
        view.bubble_xyxy = bubble;
        view.font_color = color;
        view.lines = field(data, "lines")
            .ok()
            .filter(|v| !v.is_nil())
            .map(text_lines)
            .transpose()?;
        Ok(())
    };
    if let Err(error) = read() {
        view.error = Some(error.to_string());
    }
    view
}

fn field<'a>(value: &'a Value, key: &str) -> Result<&'a Value> {
    value
        .as_map()
        .context("Expected map")?
        .iter()
        .find(|(k, _)| k.as_str() == Some(key))
        .map(|(_, v)| v)
        .with_context(|| format!("Missing {key}"))
}
fn field_mut<'a>(value: &'a mut Value, key: &str) -> Result<&'a mut Value> {
    match value {
        Value::Map(entries) => entries
            .iter_mut()
            .find(|(k, _)| k.as_str() == Some(key))
            .map(|(_, v)| v)
            .with_context(|| format!("Missing {key}")),
        _ => bail!("Expected map"),
    }
}
fn unique_field<'a>(value: &'a Value, name: &str) -> Result<Option<&'a Value>> {
    let mut matches = value
        .as_map()
        .context("Expected map")?
        .iter()
        .filter(|(key, _)| key.as_str() == Some(name));
    let found = matches.next().map(|(_, value)| value);
    ensure!(matches.next().is_none(), "Duplicate field {name}");
    Ok(found)
}
fn items(row: &Value) -> Result<&Vec<Value>> {
    field(
        field(field(row, "image_state")?, "viewer_state")?,
        "text_items_state",
    )?
    .as_array()
    .context("text_items_state must be an array")
}
fn items_mut(row: &mut Value) -> Result<&mut Vec<Value>> {
    match field_mut(
        field_mut(field_mut(row, "image_state")?, "viewer_state")?,
        "text_items_state",
    )? {
        Value::Array(items) => Ok(items),
        _ => bail!("text_items_state must be an array"),
    }
}
fn index(row: &Value, id: &str) -> Result<usize> {
    ensure!(!id.is_empty(), "Empty text object identity");
    let mut ids = HashSet::new();
    let mut found = None;
    for (i, item) in items(row)?.iter().enumerate() {
        let current = field(item, "object_id")?
            .as_str()
            .context("object_id must be text")?;
        ensure!(
            !current.is_empty() && ids.insert(current),
            "Missing or duplicate text object identity"
        );
        if current == id {
            found = Some(i);
        }
    }
    found.context("Text object does not exist")
}
fn tagged(kind: &str, data: Value) -> Value {
    Value::Map(vec![("type".into(), kind.into()), ("data".into(), data)])
}
fn validate_neutral(value: &Value, depth: usize) -> Result<()> {
    ensure!(depth <= 128, "Neutral record nesting exceeds 128");
    match value {
        Value::Map(entries) => {
            let mut keys = HashSet::new();
            for (key, child) in entries {
                let key = key.as_str().context("Neutral map key must be text")?;
                ensure!(keys.insert(key), "Duplicate neutral map key");
                validate_neutral(child, depth + 1)?;
            }
        }
        Value::Array(values) => {
            for child in values {
                validate_neutral(child, depth + 1)?;
            }
        }
        Value::String(value) => {
            ensure!(value.as_str().is_some(), "Invalid neutral UTF-8");
        }
        _ => {}
    }
    Ok(())
}
fn blocks(row: &Value) -> Result<&Vec<Value>> {
    field(field(row, "image_state")?, "blk_list")?
        .as_array()
        .context("blk_list must be an array")
}
fn blocks_mut(row: &mut Value) -> Result<&mut Vec<Value>> {
    match field_mut(field_mut(row, "image_state")?, "blk_list")? {
        Value::Array(blocks) => Ok(blocks),
        _ => bail!("blk_list must be an array"),
    }
}
fn linked_index(row: &Value, id: &str) -> Result<Option<usize>> {
    let state = field(row, "image_state")?;
    if field(state, "blk_list").is_err() {
        return Ok(None);
    }
    let mut found = None;
    for (i, block) in blocks(row)?.iter().enumerate() {
        if field(block, "type").ok().and_then(Value::as_str) == Some("textblock")
            && field(field(block, "data")?, "object_id")
                .ok()
                .and_then(Value::as_str)
                == Some(id)
        {
            ensure!(found.is_none(), "Ambiguous linked TextBlock identity");
            found = Some(i);
        }
    }
    Ok(found)
}
fn validate_content_block(block: &Value) -> Result<()> {
    let envelope = block.as_map().context("Region must be a map")?;
    for (entries, names) in [
        (envelope, &["type", "data"][..]),
        (
            field(block, "data")?
                .as_map()
                .context("Region data must be a map")?,
            &["object_id", "text", "translation"][..],
        ),
    ] {
        for name in names {
            ensure!(
                entries
                    .iter()
                    .filter(|(key, _)| key.as_str() == Some(*name))
                    .count()
                    <= 1,
                "Duplicate region field {name}"
            );
        }
    }
    ensure!(
        field(block, "type")?.as_str() == Some("textblock"),
        "Unknown region tag"
    );
    Ok(())
}
fn coordinates(value: &Value, count: usize) -> Result<Vec<f64>> {
    let values = if let Some(values) = value.as_array() {
        ensure!(values.len() == count, "Invalid geometry dimensions");
        values
            .iter()
            .map(|v| v.as_f64().context("Invalid geometry number"))
            .collect::<Result<Vec<_>>>()?
    } else if field(value, "type")?.as_str() == Some("tuple") {
        return coordinates(field(value, "data")?, count);
    } else {
        ndarray_coordinates(value, &[count])?
    };
    ensure!(
        values.len() == count && values.iter().all(|v| v.is_finite()),
        "Invalid legacy geometry dimensions"
    );
    Ok(values)
}
fn ndarray_coordinates(value: &Value, shape: &[usize]) -> Result<Vec<f64>> {
    let count = shape.iter().product::<usize>();
    ensure!(
        field(value, "type")?.as_str() == Some("numpy.ndarray"),
        "Unsupported legacy geometry"
    );
    ensure!(
        coordinates(field(value, "shape")?, shape.len())?
            == shape.iter().map(|n| *n as f64).collect::<Vec<_>>(),
        "Invalid legacy geometry shape"
    );
    let bytes = field(value, "data")?
        .as_slice()
        .context("Invalid legacy geometry bytes")?;
    let dtype = field(value, "dtype")?
        .as_str()
        .context("Missing geometry dtype")?;
    let width = match dtype {
        "int32" | "float32" => 4,
        "int64" | "float64" => 8,
        _ => bail!("Unsupported legacy geometry dtype"),
    };
    ensure!(
        bytes.len() == count * width,
        "Invalid legacy geometry byte length"
    );
    Ok(match dtype {
        "int32" => bytes
            .as_chunks::<4>()
            .0
            .iter()
            .map(|b| f64::from(i32::from_le_bytes(*b)))
            .collect(),
        "int64" => bytes
            .as_chunks::<8>()
            .0
            .iter()
            .map(|b| i64::from_le_bytes(*b) as f64)
            .collect(),
        "float32" => bytes
            .as_chunks::<4>()
            .0
            .iter()
            .map(|b| f64::from(f32::from_le_bytes(*b)))
            .collect(),
        "float64" => bytes
            .as_chunks::<8>()
            .0
            .iter()
            .map(|b| f64::from_le_bytes(*b))
            .collect(),
        _ => bail!("Unsupported legacy geometry dtype"),
    })
}
fn text_lines(value: &Value) -> Result<Vec<TextLine>> {
    fn from_numbers(values: &[f64]) -> Result<TextLine> {
        ensure!(
            values.iter().all(|v| v.is_finite()),
            "Invalid OCR line number"
        );
        Ok(match values {
            [a, b, c, d] => TextLine::Rectangle([*a, *b, *c, *d]),
            [a, b, c, d, e, f, g, h] => TextLine::Quad([[*a, *b], [*c, *d], [*e, *f], [*g, *h]]),
            _ => bail!("Invalid OCR line dimensions"),
        })
    }
    fn line(value: &Value) -> Result<TextLine> {
        if field(value, "type").ok().and_then(Value::as_str) == Some("tuple") {
            return line(field(value, "data")?);
        }
        let values = if let Some(values) = value.as_array() {
            if values.len() == 4 && values.iter().all(|v| v.as_f64().is_some()) {
                coordinates(value, 4)?
            } else {
                ensure!(values.len() == 4, "Invalid OCR line geometry");
                values
                    .iter()
                    .map(|v| coordinates(v, 2))
                    .collect::<Result<Vec<_>>>()?
                    .into_iter()
                    .flatten()
                    .collect()
            }
        } else {
            let shape = field(value, "shape")?
                .as_array()
                .context("Invalid OCR line shape")?;
            if shape == &[Value::from(4)] {
                ndarray_coordinates(value, &[4])?
            } else {
                ndarray_coordinates(value, &[4, 2])?
            }
        };
        from_numbers(&values)
    }
    if field(value, "type").ok().and_then(Value::as_str) == Some("tuple") {
        return text_lines(field(value, "data")?);
    }
    if let Some(values) = value.as_array() {
        ensure!(values.len() <= 128, "Too many OCR lines");
        return values.iter().map(line).collect();
    }
    let shape = field(value, "shape")?
        .as_array()
        .context("Invalid OCR lines shape")?;
    let dims = shape
        .iter()
        .map(|v| v.as_u64().context("Invalid OCR lines dimension"))
        .collect::<Result<Vec<_>>>()?;
    let (count, width) = match dims.as_slice() {
        [n, 4] if *n <= 128 => (*n as usize, 4),
        [n, 4, 2] if *n <= 128 => (*n as usize, 8),
        _ => bail!("Unsupported OCR lines shape"),
    };
    let shape = dims.iter().map(|n| *n as usize).collect::<Vec<_>>();
    let values = ndarray_coordinates(value, &shape)?;
    ensure!(
        values.len() == count * width && values.iter().all(|v| v.is_finite()),
        "Invalid OCR line numbers"
    );
    values.chunks_exact(width).map(from_numbers).collect()
}

fn normalized_text(text: &str) -> String {
    text.chars()
        .filter(|c| !c.is_whitespace() && !('\u{1c}'..='\u{1f}').contains(c))
        .collect()
}
fn legacy_index(row: &Value, id: &str, plain: &str) -> Result<Option<usize>> {
    let item = &items(row)?[index(row, id)?];
    let p = coordinates(field(item, "position")?, 2)?;
    let (x, y) = (p[0].trunc(), p[1].trunc());
    let rotation = field(item, "rotation")
        .ok()
        .and_then(Value::as_f64)
        .unwrap_or(0.);
    ensure!(rotation.is_finite(), "Invalid legacy rotation");
    let plain = normalized_text(plain);
    let mut rotated_text_matches = Vec::new();
    let mut candidates = Vec::new();
    for (i, block) in blocks(row)?.iter().enumerate() {
        if field(block, "type").ok().and_then(Value::as_str) != Some("textblock") {
            continue;
        }
        let data = field(block, "data")?;
        if field(data, "object_id")
            .ok()
            .is_some_and(|v| !v.is_nil() && v.as_str() != Some(""))
        {
            continue;
        }
        let Some(bounds) = field(data, "xyxy").ok().filter(|v| !v.is_nil()) else {
            continue;
        };
        let angle = field(data, "angle")
            .ok()
            .and_then(Value::as_f64)
            .unwrap_or(0.);
        ensure!(angle.is_finite(), "Invalid legacy block angle");
        let b = coordinates(bounds, 4)?;
        if (angle - rotation).abs() > 1. {
            // Legacy manual rotation changes the item without updating its OCR block angle.
            if !plain.is_empty()
                && field(data, "translation")
                    .ok()
                    .and_then(Value::as_str)
                    .is_some_and(|text| normalized_text(text) == plain)
            {
                rotated_text_matches.push(i);
            }
            continue;
        }
        if (b[0] - x).abs() <= 5. && (b[1] - y).abs() <= 5. {
            return Ok(Some(i));
        }
        let dx = (b[0] - x).max(0.).max(x - b[2]);
        let dy = (b[1] - y).max(0.).max(y - b[3]);
        candidates.push((
            i,
            dx * dx + dy * dy,
            b,
            field(data, "translation")
                .ok()
                .and_then(Value::as_str)
                .unwrap_or(""),
        ));
    }
    let closest = |text_only: bool| {
        candidates
            .iter()
            .filter(|(_, _, b, text)| {
                if text_only {
                    normalized_text(text) == plain
                } else {
                    (b[0] - x).abs() <= 5. && b[1] - 5. <= y && y <= b[3] + 5.
                }
            })
            .min_by(|a, b| a.1.total_cmp(&b.1))
            .map(|v| v.0)
    };
    if !plain.is_empty()
        && let Some(i) = closest(true)
    {
        return Ok(Some(i));
    }
    if let [i] = rotated_text_matches.as_slice() {
        return Ok(Some(*i));
    }
    Ok(closest(false))
}
fn number(value: &Json, min: f64, max: f64) -> Result<Value> {
    let n = value.as_f64().context("Expected number")?;
    ensure!(
        n.is_finite() && (min..=max).contains(&n),
        "Edit number outside supported range"
    );
    Ok(Value::F64(n))
}
fn edit_value(name: &str, value: &Json) -> Result<Value> {
    match name {
        "position" | "transform_origin" => {
            let p = value.as_array().context("Position must be a pair")?;
            ensure!(p.len() == 2, "Position must be a pair");
            Ok(tagged(
                "tuple",
                Value::Array(
                    p.iter()
                        .map(|n| number(n, -1_000_000., 1_000_000.))
                        .collect::<Result<_>>()?,
                ),
            ))
        }
        "rotation" => number(value, -360., 360.),
        "scale" => number(value, 0.01, 100.),
        "width" => number(value, 1., 1_000_000.),
        "font_size" => number(value, 1., 1000.),
        "line_spacing" => number(value, 0.1, 10.),
        "alignment" | "direction" => {
            let n = value.as_u64().context("Expected formatting enum")?;
            let allowed = if name == "alignment" {
                matches!(n, 1 | 2 | 4)
            } else {
                n <= 2
            };
            ensure!(allowed, "Invalid formatting enum");
            Ok(tagged(
                if name == "alignment" {
                    "alignmentflag"
                } else {
                    "layoutflag"
                },
                n.into(),
            ))
        }
        "bold" | "italic" | "underline" | "font_manual" | "outline" => {
            Ok(Value::Boolean(value.as_bool().context("Expected boolean")?))
        }
        "outline_width" => number(value, 0.0, 100.),
        "outline_color" => {
            if value.is_null() {
                Ok(Value::Nil)
            } else {
                let s = value
                    .as_str()
                    .context("Expected #RRGGBB, #AARRGGBB, or null")?;
                ensure!(
                    matches!(s.len(), 7 | 9)
                        && s.starts_with('#')
                        && s[1..].bytes().all(|b| b.is_ascii_hexdigit()),
                    "Invalid color"
                );
                Ok(tagged("qcolor", s.into()))
            }
        }
        "font_family" => {
            let s = value.as_str().context("Expected font family")?;
            ensure!(
                !s.trim().is_empty() && s.len() <= 256 && !s.chars().any(char::is_control),
                "Invalid font family"
            );
            Ok(s.into())
        }
        "text_color" => {
            let s = value.as_str().context("Expected #RRGGBB or #AARRGGBB")?;
            ensure!(
                matches!(s.len(), 7 | 9)
                    && s.starts_with('#')
                    && s[1..].bytes().all(|b| b.is_ascii_hexdigit()),
                "Invalid color"
            );
            Ok(tagged("qcolor", s.into()))
        }
        _ => bail!("Unsupported text field {name}"),
    }
}

struct Delta {
    block: bool,
    target_index: Option<usize>,
    name: String,
    before: Option<Value>,
    after: Value,
}
struct EntryDelta {
    block: bool,
    index: usize,
    value: Value,
    insert: bool,
}
struct CleanDelta {
    before_len: usize,
    had_field: bool,
    patches: Vec<Value>,
}

/// Caller encodes and fully decodes PNG through the shared codec before admission.
/// Cache identity is recomputed from encoded bytes and Python's list-form bbox.
pub struct CleanPatchEdit {
    pub bbox: [i32; 4],
    pub png: Vec<u8>,
}

struct Edit {
    metadata: Vec<MetadataDelta>,
    additional_pages: Vec<Edit>,
    story: Option<StoryDelta>,
    page_key: String,
    ordinal: usize,
    id: String,
    block_index: Option<usize>,
    fields: Vec<Delta>,
    entries: Vec<EntryDelta>,
    clean: Option<CleanDelta>,
    bytes: usize,
}

struct StoryDelta {
    before: Option<(usize, Value)>,
    after: Option<Value>,
}

fn story_record_value(record: &moxzk_translation_spike::context::StoryRecord) -> Value {
    Value::Map(vec![
        ("version".into(), record.version.into()),
        ("digest".into(), record.digest.as_str().into()),
        (
            "facts".into(),
            Value::Array(
                record
                    .facts
                    .iter()
                    .map(|fact| {
                        Value::Map(vec![
                            ("statement".into(), fact.statement.as_str().into()),
                            ("quote".into(), fact.quote.as_str().into()),
                        ])
                    })
                    .collect(),
            ),
        ),
        ("scene".into(), record.scene.as_str().into()),
        (
            "uncertain".into(),
            Value::Array(
                record
                    .uncertain
                    .iter()
                    .map(|value| Value::from(value.as_str()))
                    .collect(),
            ),
        ),
    ])
}

struct MetadataDelta {
    name: String,
    before: Option<Value>,
    after: Value,
}

fn story_source_page(page: &PageSnapshot) -> Result<moxzk_translation_spike::context::ContextPage> {
    use moxzk_translation_spike::context::{ContextBlock, ContextPage};
    let state = unique_field(&page.row, "image_state")?.context("Missing page state")?;
    let mut context = ContextPage {
        page_id: page.key.clone(),
        blocks: Vec::new(),
        story_facts: None,
    };
    if let Some(stored) = unique_field(state, "blk_list")?.filter(|value| !value.is_nil()) {
        for block in stored.as_array().context("Regions must be an array")? {
            validate_content_block(block)?;
            let source = match unique_field(field(block, "data")?, "text")? {
                None | Some(Value::Nil) => String::new(),
                Some(value) => value
                    .as_str()
                    .context("Source text must be text")?
                    .to_owned(),
            };
            context.blocks.push(ContextBlock {
                source,
                translation: String::new(),
                text_class: String::new(),
            });
        }
    }
    Ok(context)
}

fn stored_story_record(value: &Value) -> Result<moxzk_translation_spike::context::StoryRecord> {
    use moxzk_translation_spike::context::{StoryFact, StoryRecord};
    let required = |name| unique_field(value, name)?.context("Missing story record field");
    let text = |name| -> Result<String> {
        Ok(required(name)?
            .as_str()
            .context("Story record field must be text")?
            .into())
    };
    Ok(StoryRecord {
        version: u32::try_from(
            required("version")?
                .as_u64()
                .context("Invalid story version")?,
        )?,
        digest: text("digest")?,
        facts: required("facts")?
            .as_array()
            .context("Invalid story facts")?
            .iter()
            .map(|fact| {
                Ok(StoryFact {
                    statement: unique_field(fact, "statement")?
                        .and_then(Value::as_str)
                        .context("Invalid story statement")?
                        .into(),
                    quote: unique_field(fact, "quote")?
                        .and_then(Value::as_str)
                        .context("Invalid story quote")?
                        .into(),
                })
            })
            .collect::<Result<_>>()?,
        scene: text("scene")?,
        uncertain: required("uncertain")?
            .as_array()
            .context("Invalid unresolved story references")?
            .iter()
            .map(|item| {
                Ok(item
                    .as_str()
                    .context("Invalid unresolved story reference")?
                    .into())
            })
            .collect::<Result<_>>()?,
    })
}

/// Owner-authored translation context, distinct from generated story memory.
#[derive(Clone, Debug, PartialEq, serde::Serialize, serde::Deserialize)]
#[serde(deny_unknown_fields)]
pub struct StoryContext {
    pub rules: String,
    pub glossary: String,
    pub notes: String,
}

#[derive(serde::Serialize)]
pub struct HistoryStatus {
    pub undo: usize,
    pub redo: usize,
    pub bytes: usize,
    pub evicted: usize,
    pub dirty_pages: usize,
}

/// OCR-owned source changes for a captured stored block; absent metadata is preserved.
#[derive(Clone)]
pub struct OcrBlockEdit {
    pub index: usize,
    pub expected_object_id: String,
    pub text: String,
    pub texts: Option<Vec<String>>,
    pub skipped_small_texts: Option<Value>,
}

/// Canonical content supplied by the UI; absent plain/source text preserves that field.
pub struct TextContentEdit<'a> {
    pub html: &'a str,
    pub plain_text: Option<&'a str>,
    pub source_text: Option<&'a str>,
    pub selection_outlines: Value,
}

/// Read-only canonical source and optional AI baseline for a selected rendered object.
/// Legacy manual baselines belong to the application session, not persisted project data.
#[derive(Clone, Debug, PartialEq, serde::Serialize)]
pub struct CorrectionTarget {
    /// Stored page identity containing the selected rendered object.
    pub page_key: String,
    pub object_id: String,
    /// Existing stable or legacy TextBlock index; reading never assigns its identity.
    pub block_index: usize,
    pub source: String,
    /// Persisted AI baseline; absent/nil differs from an explicitly empty string.
    pub generated: Option<String>,
}

/// Prepared Qt lettering for an existing rendered item in a translation command.
pub struct TranslationTextEdit {
    pub id: String,
    pub block_index: usize,
    pub previous_plain_text: String,
    pub html: String,
    pub selection_outlines: Value,
    pub layout_overflow: bool,
}

/// An approved retrospective review proposal to update a text block translation.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ReviewProposalEdit {
    /// Stable block identity.
    pub block_id: String,
    /// Expected original translation before applying the proposal.
    pub expected_translation: String,
    /// New translation proposed by review.
    pub proposed_translation: String,
}

/// A captured canonical search target; absent replacements preserve their fields.
pub struct SearchTextEdit {
    pub ordinal: usize,
    pub block_index: usize,
    pub expected_object_id: String,
    pub expected_source: String,
    pub expected_translation: String,
    pub source: Option<String>,
    pub translation: Option<String>,
    pub rendered: Option<SearchRenderedEdit>,
}

/// Qt-prepared lettering for the existing item associated with a search target.
pub struct SearchRenderedEdit {
    pub id: String,
    pub previous_plain_text: String,
    pub html: String,
    pub selection_outlines: Value,
}

/// Editable project with lazy page snapshots and bounded field-only history.
/// Legacy geometry/text association becomes a stable link in the content command.
pub struct DocumentPage {
    manifest_override: Option<Value>,
    project: Project,
    page: PageSnapshot,
    ordinal: usize,
    page_keys: Vec<String>,
    dirty: HashSet<String>,
    snapshots: BTreeMap<String, PageSnapshot>,
    history: Vec<Edit>,
    cursor: usize,
    revision: u64,
    evicted: usize,
}
impl DocumentPage {
    pub fn open(path: &Path, ordinal: usize) -> Result<Self> {
        let project = Project::open(path)?;
        let page = project.page(ordinal)?;
        let page_keys = field(project.manifest(), "original_image_files")?
            .as_array()
            .context("Page order must be an array")?
            .iter()
            .map(|key| {
                key.as_str()
                    .context("Page key must be text")
                    .map(str::to_owned)
            })
            .collect::<Result<Vec<_>>>()?;
        Ok(Self {
            manifest_override: None,
            project,
            page,
            ordinal,
            page_keys,
            dirty: HashSet::new(),
            snapshots: BTreeMap::new(),
            history: vec![],
            cursor: 0,
            revision: 0,
            evicted: 0,
        })
    }
    pub fn page(&self) -> &PageSnapshot {
        &self.page
    }
    /// Read a page including unsaved current/dirty edits, without navigating or mutation.
    pub fn page_snapshot(&self, ordinal: usize) -> Result<PageSnapshot> {
        let key = self
            .page_keys
            .get(ordinal)
            .context("Page index out of range (zero-based)")?;
        let page = if ordinal == self.ordinal {
            Some(&self.page)
        } else {
            self.snapshots.get(key)
        };
        match page {
            Some(page) => Ok(PageSnapshot {
                key: page.key.clone(),
                row: page.row.clone(),
            }),
            None => self.project.page(ordinal),
        }
    }
    pub fn project(&self) -> &Project {
        &self.project
    }
    /// Current project metadata, including unsaved owner context edits.
    pub fn manifest(&self) -> &Value {
        self.manifest_override
            .as_ref()
            .unwrap_or_else(|| self.project.manifest())
    }
    /// Generated memory is separate from the owner's manual context.
    pub fn automatic_story_memory(&self) -> Result<String> {
        match unique_field(self.manifest(), "auto_story_memory")? {
            None | Some(Value::Nil) => Ok(String::new()),
            Some(value) => Ok(value
                .as_str()
                .context("Automatic story memory must be text")?
                .into()),
        }
    }
    /// Missing legacy settings remain off; malformed or duplicate settings are rejected.
    pub fn auto_story_memory_enabled(&self) -> Result<bool> {
        match unique_field(self.manifest(), "auto_story_memory_enabled")? {
            None | Some(Value::Nil) => Ok(false),
            Some(value) => value
                .as_bool()
                .context("Automatic story memory setting must be boolean"),
        }
    }
    /// Change the owner's automatic-memory preference as one global undo command.
    pub fn edit_auto_story_memory_enabled(&mut self, enabled: bool) -> Result<()> {
        if self.auto_story_memory_enabled()? == enabled {
            return Ok(());
        }
        let name = "auto_story_memory_enabled";
        let before = unique_field(self.manifest(), name)?.cloned();
        let after = Value::Boolean(enabled);
        let mut encoded = Vec::new();
        for value in before.iter().chain(std::iter::once(&after)) {
            rmpv::encode::write_value(&mut encoded, value)?;
        }
        self.commit_edit(Edit {
            metadata: vec![MetadataDelta {
                name: name.into(),
                before,
                after,
            }],
            additional_pages: Vec::new(),
            story: None,
            page_key: self.page.key.clone(),
            ordinal: self.ordinal,
            id: String::new(),
            block_index: None,
            fields: Vec::new(),
            entries: Vec::new(),
            clean: None,
            bytes: encoded.len() + name.len(),
        })
    }
    /// Merge one checkpoint without replacing records from earlier or later pages.
    pub fn apply_story_checkpoint(
        &mut self,
        records: &[(String, moxzk_translation_spike::context::StoryRecord)],
    ) -> Result<usize> {
        use moxzk_translation_spike::{context::story_memory, story::validate_record};
        ensure!(
            (1..=4).contains(&records.len()),
            "Story checkpoint must contain 1–4 source pages"
        );
        let mut incoming = BTreeMap::new();
        for (key, record) in records {
            ensure!(
                !key.trim().is_empty() && self.page_keys.contains(key),
                "Unknown story page identity"
            );
            ensure!(
                incoming.insert(key.as_str(), record).is_none(),
                "Duplicate story page identity"
            );
        }
        let mut pages = Vec::new();
        let mut desired = Vec::new();
        for ordinal in 0..self.page_count() {
            let page = self.page_snapshot(ordinal)?;
            let mut context = story_source_page(&page)?;
            let source = context
                .blocks
                .iter()
                .map(|block| block.source.trim())
                .filter(|text| !text.is_empty())
                .collect::<Vec<_>>()
                .join("\n");
            let state = unique_field(&page.row, "image_state")?.context("Missing page state")?;
            let previous = unique_field(state, "story_facts")?;
            if let Some(record) = incoming.get(page.key.as_str()) {
                ensure!(
                    !source.is_empty(),
                    "Story checkpoint page has no source text"
                );
                validate_record(record, &source)?;
                context.story_facts = Some((*record).clone());
                let mut after = story_record_value(record);
                if let (Some(Value::Map(old)), Value::Map(fields)) = (previous, &mut after) {
                    for name in ["version", "digest", "facts", "scene", "uncertain"] {
                        unique_field(previous.context("Missing story record")?, name)?;
                    }
                    let mut merged = old.clone();
                    for (key, value) in fields.drain(..) {
                        if let Some((_, stored)) = merged.iter_mut().find(|(name, _)| name == &key)
                        {
                            *stored = value;
                        } else {
                            merged.push((key, value));
                        }
                    }
                    *fields = merged;
                }
                desired.push((ordinal, page, Some(after)));
            } else {
                if let Some(value) = previous.filter(|value| !value.is_nil()) {
                    for name in ["version", "digest", "facts", "scene", "uncertain"] {
                        unique_field(value, name)?;
                    }
                    let version = unique_field(value, "version")?.and_then(Value::as_u64);
                    let digest = unique_field(value, "digest")?.and_then(Value::as_str);
                    if version == Some(1)
                        && digest
                            == Some(
                                moxzk_translation_spike::context::source_digest(&source).as_str(),
                            )
                    {
                        let record = stored_story_record(value)
                            .context("Invalid stored story checkpoint")?;
                        validate_record(&record, &source)
                            .context("Invalid stored story checkpoint evidence")?;
                        if !source.is_empty() {
                            context.story_facts = Some(record);
                        }
                    }
                }
            }
            pages.push(context);
        }
        let memory = story_memory(&pages);
        let summarized = pages
            .iter()
            .filter(|page| page.story_facts.is_some())
            .map(|page| Value::from(page.page_id.as_str()))
            .collect();
        self.commit_story_memory(desired, &memory, summarized)?;
        Ok(records.len())
    }
    /// Replace source-backed records and generated metadata as one global command.
    /// The caller also checks its job revision/project stamp before application.
    pub fn apply_story_rebuild(
        &mut self,
        result: &moxzk_translation_spike::story::StoryRebuildResult,
    ) -> Result<usize> {
        use moxzk_translation_spike::context::story_memory;
        let mut records = BTreeMap::new();
        for (key, record) in &result.records {
            ensure!(
                !key.trim().is_empty() && self.page_keys.contains(key),
                "Unknown story page identity"
            );
            ensure!(
                records.insert(key.as_str(), record).is_none(),
                "Duplicate story page identity"
            );
        }
        let mut pages = Vec::new();
        let mut desired = Vec::new();
        for ordinal in 0..self.page_count() {
            let page = self.page_snapshot(ordinal)?;
            let mut context = story_source_page(&page)?;
            let source = context
                .blocks
                .iter()
                .map(|block| block.source.trim())
                .filter(|text| !text.is_empty())
                .collect::<Vec<_>>()
                .join("\n");
            let record = records.get(page.key.as_str()).copied();
            ensure!(
                record.is_some() != source.is_empty(),
                "Incomplete story rebuild source coverage"
            );
            if let Some(record) = record {
                moxzk_translation_spike::story::validate_record(record, &source)?;
                context.story_facts = Some(record.clone());
            }
            desired.push((ordinal, page, record.map(story_record_value)));
            pages.push(context);
        }
        ensure!(
            story_memory(&pages) == result.memory,
            "Story memory differs from source-backed records"
        );
        let summarized = pages
            .iter()
            .filter(|page| page.story_facts.is_some())
            .map(|page| Value::from(page.page_id.as_str()))
            .collect();
        self.commit_story_memory(desired, &result.memory, summarized)?;
        Ok(result.records.len())
    }
    /// Remove all generated page observations and memory without changing manual context.
    pub fn clear_story_memory(&mut self) -> Result<usize> {
        let mut desired = Vec::new();
        let mut removed = 0;
        for ordinal in 0..self.page_count() {
            let page = self.page_snapshot(ordinal)?;
            let state = unique_field(&page.row, "image_state")?.context("Missing page state")?;
            removed += usize::from(unique_field(state, "story_facts")?.is_some());
            desired.push((ordinal, page, None));
        }
        self.commit_story_memory(desired, "", Vec::new())?;
        Ok(removed)
    }
    fn commit_story_memory(
        &mut self,
        desired: Vec<(usize, PageSnapshot, Option<Value>)>,
        memory: &str,
        summarized: Vec<Value>,
    ) -> Result<()> {
        let mut commands = Vec::new();
        let mut encoded = Vec::new();
        let mut identities = HashSet::new();
        for (ordinal, page, after) in desired {
            ensure!(
                self.page_keys.get(ordinal) == Some(&page.key)
                    && identities.insert(page.key.clone()),
                "Invalid or duplicate project page identity"
            );
            let state = unique_field(&page.row, "image_state")?.context("Missing page state")?;
            let before = unique_field(state, "story_facts")?.cloned();
            if before == after {
                continue;
            }
            let position = state
                .as_map()
                .context("Page state must be a map")?
                .iter()
                .position(|(key, _)| key.as_str() == Some("story_facts"));
            for value in before.iter().chain(after.iter()) {
                rmpv::encode::write_value(&mut encoded, value)?;
            }
            commands.push(Edit {
                metadata: Vec::new(),
                additional_pages: Vec::new(),
                story: Some(StoryDelta {
                    before: position.zip(before),
                    after,
                }),
                page_key: page.key,
                ordinal,
                id: String::new(),
                block_index: None,
                fields: Vec::new(),
                entries: Vec::new(),
                clean: None,
                bytes: 0,
            });
        }
        let mut metadata = Vec::new();
        let mut changed = !commands.is_empty();
        for (name, after) in [
            ("auto_story_memory", Value::from(memory)),
            ("summarized_story_pages", Value::Array(summarized)),
        ] {
            let before = unique_field(self.manifest(), name)?.cloned();
            changed |= before.as_ref() != Some(&after);
            for value in before.iter().chain(std::iter::once(&after)) {
                rmpv::encode::write_value(&mut encoded, value)?;
            }
            metadata.push(MetadataDelta {
                name: name.into(),
                before,
                after,
            });
        }
        if !changed {
            return Ok(());
        }
        // Retain metadata deltas even when equal: this marks global history so undo never navigates.
        let bytes = encoded.len()
            + metadata.iter().map(|delta| delta.name.len()).sum::<usize>()
            + commands
                .iter()
                .map(|edit| edit.page_key.len() + std::mem::size_of::<StoryDelta>())
                .sum::<usize>();
        self.commit_edit(Edit {
            metadata,
            additional_pages: commands,
            story: None,
            page_key: self.page.key.clone(),
            ordinal: self.ordinal,
            id: String::new(),
            block_index: None,
            fields: Vec::new(),
            entries: Vec::new(),
            clean: None,
            bytes,
        })
    }
    /// Read manual story text without interpreting or modifying automatic memory.
    pub fn story_context(&self) -> Result<StoryContext> {
        let read = |name: &str| -> Result<String> {
            let entries = self
                .manifest()
                .as_map()
                .context("Project metadata must be a map")?;
            let mut matches = entries.iter().filter(|(key, _)| key.as_str() == Some(name));
            let value = matches.next().map(|(_, value)| value);
            ensure!(
                matches.next().is_none(),
                "Duplicate story metadata field {name}"
            );
            match value {
                None | Some(Value::Nil) => Ok(String::new()),
                Some(value) => Ok(value
                    .as_str()
                    .context("Story metadata must be text")?
                    .into()),
            }
        };
        Ok(StoryContext {
            rules: read("llm_extra_context")?,
            glossary: read("project_glossary")?,
            notes: read("project_memory")?,
        })
    }
    /// Apply manual rules/glossary/notes as one undo command and invalidate processing snapshots.
    pub fn edit_story_context(&mut self, context: &StoryContext) -> Result<()> {
        let previous = self.story_context()?;
        for text in [&context.rules, &context.glossary, &context.notes] {
            ensure!(
                text.len() <= MAX_HISTORY_BYTES,
                "Story text exceeds undo budget"
            );
            ensure!(
                !text
                    .chars()
                    .any(|c| c.is_control() && !matches!(c, '\n' | '\r' | '\t')),
                "Story text contains unsupported control characters"
            );
        }
        moxzk_translation_spike::context::parse_glossary(&context.glossary)
            .context("Invalid glossary: use source -> target and unique source terms")?;
        let mut metadata = Vec::new();
        let mut encoded = Vec::new();
        for (name, before, after) in [
            ("llm_extra_context", &previous.rules, &context.rules),
            ("project_glossary", &previous.glossary, &context.glossary),
            ("project_memory", &previous.notes, &context.notes),
        ] {
            if before == after {
                continue;
            }
            let before = field(self.manifest(), name).ok().cloned();
            let after = Value::from(after.as_str());
            if let Some(before) = &before {
                rmpv::encode::write_value(&mut encoded, before)?;
            }
            rmpv::encode::write_value(&mut encoded, &after)?;
            metadata.push(MetadataDelta {
                name: name.into(),
                before,
                after,
            });
        }
        if metadata.is_empty() {
            return Ok(());
        }
        let bytes = encoded.len() + metadata.iter().map(|d| d.name.len()).sum::<usize>();
        self.commit_edit(Edit {
            metadata,
            additional_pages: Vec::new(),
            story: None,
            page_key: self.page.key.clone(),
            ordinal: self.ordinal,
            id: String::new(),
            block_index: None,
            fields: Vec::new(),
            entries: Vec::new(),
            clean: None,
            bytes,
        })
    }
    /// Set current/all page language defaults without changing blocks or undo history.
    /// Returns changed page count; malformed later pages reject the complete batch.
    pub fn set_languages(&mut self, source: &str, target: &str, all_pages: bool) -> Result<usize> {
        for language in [source, target] {
            ensure!(
                !language.trim().is_empty()
                    && language.len() <= 64
                    && !language.chars().any(char::is_control),
                "Language must contain 1–64 UTF-8 bytes without control characters"
            );
        }
        let ordinals = if all_pages {
            0..self.page_count()
        } else {
            self.ordinal..self.ordinal + 1
        };
        let mut changed = Vec::new();
        for ordinal in ordinals {
            let mut page = self.page_snapshot(ordinal)?;
            let row = page.row.as_map().context("Expected page map")?;
            ensure!(
                row.iter()
                    .filter(|(k, _)| k.as_str() == Some("image_state"))
                    .count()
                    == 1,
                "Missing or duplicate image_state"
            );
            let state = field_mut(&mut page.row, "image_state")?;
            let Value::Map(entries) = state else {
                bail!("image_state must be a map");
            };
            let mut differs = false;
            for (name, language) in [("source_lang", source), ("target_lang", target)] {
                ensure!(
                    entries
                        .iter()
                        .filter(|(k, _)| k.as_str() == Some(name))
                        .count()
                        <= 1,
                    "Duplicate page language field {name}"
                );
                if let Some((_, value)) = entries.iter_mut().find(|(k, _)| k.as_str() == Some(name))
                {
                    ensure!(
                        value.is_nil() || value.as_str().is_some(),
                        "Page language {name} must be text or nil"
                    );
                    if value.as_str() != Some(language) {
                        *value = language.into();
                        differs = true;
                    }
                } else {
                    entries.push((name.into(), language.into()));
                    differs = true;
                }
            }
            if differs {
                changed.push((ordinal, page));
            }
        }
        if changed.is_empty() {
            return Ok(0);
        }
        ensure!(self.revision < u64::MAX, "Revision exhausted");
        let count = changed.len();
        for (ordinal, page) in changed {
            self.dirty.insert(page.key.clone());
            if ordinal == self.ordinal {
                self.snapshots.remove(&page.key);
                self.page = page;
            } else {
                self.snapshots.insert(page.key.clone(), page);
            }
        }
        self.revision += 1;
        Ok(count)
    }
    pub fn revision(&self) -> u64 {
        self.revision
    }
    pub fn ordinal(&self) -> usize {
        self.ordinal
    }
    pub fn page_count(&self) -> usize {
        self.page_keys.len()
    }
    pub fn page_image(&self) -> Result<Vec<u8>> {
        self.project.page_image(&self.page)
    }
    pub fn item_state(&self, id: &str) -> Result<&Value> {
        Ok(&items(&self.page.row)?[index(&self.page.row, id)?])
    }
    /// Read current blocks without altering malformed/unknown records or inventing identities.
    pub fn block_views(&self) -> Result<Vec<BlockView>> {
        Ok(blocks(&self.page.row)?
            .iter()
            .enumerate()
            .map(|(i, block)| block_view(i, block))
            .collect())
    }
    /// Read canonical blocks on any page without navigating.
    pub fn block_views_at(&self, ordinal: usize) -> Result<Vec<BlockView>> {
        let page = self.page_snapshot(ordinal)?;
        Ok(blocks(&page.row)?
            .iter()
            .enumerate()
            .map(|(i, b)| block_view(i, b))
            .collect())
    }
    /// Read stored lettering so the caller can decode HTML through Qt.
    pub fn rendered_items_at(&self, ordinal: usize) -> Result<Vec<Value>> {
        Ok(items(&self.page_snapshot(ordinal)?.row)?.clone())
    }
    /// Resolve a stable or legacy association without changing the current page.
    pub fn text_region_index_at(
        &self,
        ordinal: usize,
        id: &str,
        plain: &str,
    ) -> Result<Option<usize>> {
        let page = self.page_snapshot(ordinal)?;
        index(&page.row, id)?;
        if let Some(i) = linked_index(&page.row, id)? {
            return Ok(Some(i));
        }
        legacy_index(&page.row, id, plain)
    }
    /// Validate the whole captured batch, then commit one field-only undo command.
    pub fn apply_search_edits(&mut self, edits: Vec<SearchTextEdit>) -> Result<usize> {
        let mut pages = BTreeMap::new();
        let mut targets = HashSet::new();
        let mut rendered_targets = HashSet::new();
        let mut changed = 0;
        for edit in edits {
            ensure!(
                targets.insert((edit.ordinal, edit.block_index)),
                "Duplicate search target"
            );
            if let std::collections::btree_map::Entry::Vacant(entry) = pages.entry(edit.ordinal) {
                let page = self.page_snapshot(edit.ordinal)?;
                let mut ids = HashSet::new();
                for block in blocks(&page.row)? {
                    if field(block, "type").ok().and_then(Value::as_str) != Some("textblock") {
                        continue;
                    }
                    let data = field(block, "data")?;
                    if let Some(id) = field(data, "object_id")
                        .ok()
                        .and_then(Value::as_str)
                        .filter(|s| !s.is_empty())
                    {
                        ensure!(ids.insert(id.to_owned()), "Duplicate search block identity");
                    }
                }
                entry.insert((page, Vec::new()));
            }
            let (page, fields) = pages
                .get_mut(&edit.ordinal)
                .context("Missing search page")?;
            let block = blocks(&page.row)?
                .get(edit.block_index)
                .context("Search region disappeared")?;
            ensure!(
                field(block, "type")?.as_str() == Some("textblock"),
                "Invalid search region"
            );
            let data = field(block, "data")?;
            let entries = data.as_map().context("Search region must be a map")?;
            for name in ["object_id", "text", "translation"] {
                ensure!(
                    entries
                        .iter()
                        .filter(|(k, _)| k.as_str() == Some(name))
                        .count()
                        <= 1,
                    "Duplicate search field {name}"
                );
            }
            let text = |name| -> Result<&str> {
                match field(data, name).ok() {
                    None | Some(Value::Nil) => Ok(""),
                    Some(value) => value.as_str().context("Invalid search text field"),
                }
            };
            ensure!(
                text("object_id")? == edit.expected_object_id
                    && text("text")? == edit.expected_source
                    && text("translation")? == edit.expected_translation,
                "Search target changed; document unchanged"
            );
            let translation_changed = edit
                .translation
                .as_deref()
                .is_some_and(|s| s != edit.expected_translation);
            let mut differs = false;
            for (name, value) in [
                ("text", edit.source.as_deref()),
                ("translation", edit.translation.as_deref()),
            ] {
                if let Some(value) = value {
                    ensure!(
                        value.len() <= MAX_HISTORY_BYTES,
                        "Search text exceeds undo budget"
                    );
                    if value != text(name)? {
                        fields.push(Delta {
                            block: true,
                            target_index: Some(edit.block_index),
                            name: name.into(),
                            before: field(data, name).ok().cloned(),
                            after: value.into(),
                        });
                        differs = true;
                    }
                }
            }
            if let Some(rendered) = edit.rendered {
                ensure!(
                    translation_changed,
                    "Rendered search target requires a translation change"
                );
                ensure!(
                    rendered_targets.insert((edit.ordinal, rendered.id.clone())),
                    "Duplicate rendered search target"
                );
                let item_index = index(&page.row, &rendered.id)?;
                let association = match linked_index(&page.row, &rendered.id)? {
                    Some(i) => Some(i),
                    None => legacy_index(&page.row, &rendered.id, &rendered.previous_plain_text)?,
                };
                ensure!(
                    association == Some(edit.block_index),
                    "Rendered search association changed"
                );
                ensure!(
                    rendered.html.len() <= MAX_HISTORY_BYTES,
                    "Search HTML exceeds undo budget"
                );
                ensure!(
                    rendered.selection_outlines.as_array().is_some(),
                    "Selection outlines must be an array"
                );
                validate_neutral(&rendered.selection_outlines, 0)?;
                let item = &items(&page.row)?[item_index];
                let item_fields = item
                    .as_map()
                    .context("Rendered search target must be a map")?;
                for (name, after) in [
                    ("text", Value::from(rendered.html)),
                    ("selection_outlines", rendered.selection_outlines),
                ] {
                    ensure!(
                        item_fields
                            .iter()
                            .filter(|(k, _)| k.as_str() == Some(name))
                            .count()
                            <= 1,
                        "Duplicate rendered search field {name}"
                    );
                    let before = field(item, name).ok().cloned();
                    if before.as_ref() != Some(&after) {
                        fields.push(Delta {
                            block: false,
                            target_index: Some(item_index),
                            name: name.into(),
                            before,
                            after,
                        });
                    }
                }
            }
            changed += usize::from(differs);
        }
        let mut commands = Vec::new();
        for (ordinal, (page, fields)) in pages {
            if fields.is_empty() {
                continue;
            }
            let mut encoded = Vec::new();
            for delta in &fields {
                rmpv::encode::write_value(&mut encoded, &delta.after)?;
                if let Some(before) = &delta.before {
                    rmpv::encode::write_value(&mut encoded, before)?;
                }
            }
            let bytes = encoded.len()
                + page.key.len()
                + fields
                    .iter()
                    .map(|d| d.name.len() + std::mem::size_of::<usize>())
                    .sum::<usize>();
            commands.push(Edit {
                metadata: Vec::new(),
                additional_pages: Vec::new(),
                story: None,
                page_key: page.key,
                ordinal,
                id: String::new(),
                block_index: None,
                fields,
                entries: Vec::new(),
                clean: None,
                bytes,
            });
        }
        if !commands.is_empty() {
            let mut command = commands.remove(0);
            command.bytes += commands.iter().map(|e| e.bytes).sum::<usize>();
            command.additional_pages = commands;
            self.commit_edit(command)?;
        }
        Ok(changed)
    }
    /// Capture canonical blocks without changing real identities or rendered lettering.
    /// The caller invalidates jobs when project, languages or provider configuration change.
    pub fn translation_request(
        &self,
        source_lang: &str,
        target_lang: &str,
    ) -> Result<TranslationRequest> {
        ensure!(
            !source_lang.trim().is_empty() && !target_lang.trim().is_empty(),
            "Translation languages must be supplied"
        );
        Ok(TranslationRequest {
            page_id: self.page.key.clone(),
            revision: self.revision,
            source_lang: source_lang.into(),
            target_lang: target_lang.into(),
            blocks: self.translation_blocks()?,
        })
    }
    pub fn translation_blocks(&self) -> Result<Vec<TextBlock>> {
        let stored = blocks(&self.page.row)?;
        ensure!(
            stored.len() <= 256,
            "Translation supports at most 256 page regions"
        );
        stored
            .iter()
            .enumerate()
            .map(|(index, block)| {
                validate_content_block(block)?;
                let data = field(block, "data")?;
                ensure!(
                    data.as_map()
                        .context("Region data must be a map")?
                        .iter()
                        .filter(|(key, _)| key.as_str() == Some("story_generated_translation"))
                        .count()
                        <= 1,
                    "Duplicate region provenance"
                );
                let text = |name| -> Result<Option<String>> {
                    match field(data, name).ok() {
                        None | Some(Value::Nil) => Ok(None),
                        Some(value) => Ok(Some(
                            value
                                .as_str()
                                .context("Invalid translation text or provenance")?
                                .to_owned(),
                        )),
                    }
                };
                Ok(TextBlock {
                    block_id: format!("block-{index}"),
                    source: text("text")?.unwrap_or_default(),
                    translation: text("translation")?.unwrap_or_default(),
                    story_generated_translation: text("story_generated_translation")?,
                })
            })
            .collect()
    }
    /// Apply guarded canonical translations in one bounded undo step without lettering.
    pub fn apply_translation(
        &mut self,
        result: &TranslationResult,
        cancel: &AtomicBool,
    ) -> Result<usize> {
        self.apply_translation_with_text(result, Vec::new(), cancel)
    }
    /// Apply canonical translation and prepared existing lettering in one bounded command.
    /// The caller prepares HTML/outlines through Qt; this never creates or relinks items.
    pub fn apply_translation_with_text(
        &mut self,
        result: &TranslationResult,
        rendered: Vec<TranslationTextEdit>,
        cancel: &AtomicBool,
    ) -> Result<usize> {
        let before = self.translation_blocks()?;
        let mut current = PageState {
            page_id: self.page.key.clone(),
            revision: self.revision,
            blocks: before.clone(),
        };
        let changed = apply_result(&mut current, result, cancel)?;
        let mut fields = Vec::new();
        for (index, (before, after)) in before.iter().zip(&current.blocks).enumerate() {
            if before == after {
                continue;
            }
            let data = field(&blocks(&self.page.row)?[index], "data")?;
            for (name, after) in [
                ("translation", Value::from(after.translation.as_str())),
                (
                    "story_generated_translation",
                    after
                        .story_generated_translation
                        .as_deref()
                        .map(Value::from)
                        .unwrap_or(Value::Nil),
                ),
            ] {
                let before = field(data, name).ok().cloned();
                if before.as_ref() != Some(&after) {
                    fields.push(Delta {
                        block: true,
                        target_index: Some(index),
                        name: name.into(),
                        before,
                        after,
                    });
                }
            }
        }
        let mut ids = HashSet::new();
        for edit in rendered {
            ensure!(
                ids.insert(edit.id.clone()),
                "Duplicate translation rendered item"
            );
            let previous = before
                .get(edit.block_index)
                .context("Translation region index out of range")?;
            let translated = &current.blocks[edit.block_index];
            ensure!(
                previous != translated,
                "Rendered translation target did not change"
            );
            ensure!(
                self.text_region_index(&edit.id, &edit.previous_plain_text)?
                    == Some(edit.block_index),
                "Rendered translation association changed"
            );
            let item_index = index(&self.page.row, &edit.id)?;
            let item = &items(&self.page.row)?[item_index];
            for name in ["object_id", "text", "selection_outlines", "layout_overflow"] {
                ensure!(
                    item.as_map()
                        .context("Rendered item must be a map")?
                        .iter()
                        .filter(|(key, _)| key.as_str() == Some(name))
                        .count()
                        <= 1,
                    "Duplicate rendered translation field {name}"
                );
            }
            let mut lettering = self.rendered_fields(
                &edit.id,
                &BTreeMap::new(),
                &edit.html,
                edit.selection_outlines,
            )?;
            for delta in &mut lettering {
                delta.target_index = Some(item_index);
            }
            let before = field(item, "layout_overflow").ok().cloned();
            let after = Value::from(edit.layout_overflow);
            if before.as_ref() != Some(&after) {
                lettering.push(Delta {
                    block: false,
                    target_index: Some(item_index),
                    name: "layout_overflow".into(),
                    before,
                    after,
                });
            }
            fields.extend(lettering);
        }
        ensure!(
            !cancel.load(Ordering::Acquire),
            "Translation cancelled; document unchanged"
        );
        self.commit("", fields, Vec::new(), None)?;
        Ok(changed)
    }
    /// Apply approved retrospective review proposals with atomic validation and single undo step.
    /// Manually edited blocks or proposals whose expected translation does not match are rejected atomically.
    pub fn apply_review_proposals(&mut self, proposals: &[ReviewProposalEdit]) -> Result<usize> {
        self.apply_review_proposals_with_text(proposals, Vec::new())
    }
    /// Apply approved retrospective review proposals and optional prepared lettering in one atomic command.
    pub fn apply_review_proposals_with_text(
        &mut self,
        proposals: &[ReviewProposalEdit],
        rendered: Vec<TranslationTextEdit>,
    ) -> Result<usize> {
        if proposals.is_empty() && rendered.is_empty() {
            return Ok(0);
        }
        let existing_blocks = blocks(&self.page.row)?;
        let mut fields = Vec::new();
        let mut applied_count = 0;

        for proposal in proposals {
            let mut found = false;
            for (idx, block) in existing_blocks.iter().enumerate() {
                let data = field(block, "data")?;
                let object_id = field(data, "object_id").ok().and_then(Value::as_str);
                let block_idx_id = format!("block-{idx}");
                if object_id == Some(proposal.block_id.as_str())
                    || block_idx_id == proposal.block_id
                {
                    found = true;
                    let current_trans = field(data, "translation")?
                        .as_str()
                        .context("Missing translation")?;
                    ensure!(
                        current_trans == proposal.expected_translation,
                        "Translation changed since review proposal was generated"
                    );
                    let story_gen = field(data, "story_generated_translation")
                        .ok()
                        .and_then(Value::as_str);
                    if let Some(draft) = story_gen {
                        ensure!(
                            draft.trim() == current_trans.trim(),
                            "Cannot overwrite manually edited translation"
                        );
                    }
                    let before_trans = field(data, "translation").ok().cloned();
                    let after_trans = Value::from(proposal.proposed_translation.as_str());
                    if before_trans.as_ref() != Some(&after_trans) {
                        fields.push(Delta {
                            block: true,
                            target_index: Some(idx),
                            name: "translation".into(),
                            before: before_trans,
                            after: after_trans,
                        });
                        let before_draft = field(data, "story_generated_translation").ok().cloned();
                        let after_draft = Value::from(proposal.proposed_translation.as_str());
                        fields.push(Delta {
                            block: true,
                            target_index: Some(idx),
                            name: "story_generated_translation".into(),
                            before: before_draft,
                            after: after_draft,
                        });
                        applied_count += 1;
                    }
                    break;
                }
            }
            ensure!(found, "Block not found for review proposal");
        }

        let mut ids = HashSet::new();
        for edit in rendered {
            ensure!(ids.insert(edit.id.clone()), "Duplicate rendered item");
            let item_index = index(&self.page.row, &edit.id)?;
            let item = &items(&self.page.row)?[item_index];
            let mut lettering = self.rendered_fields(
                &edit.id,
                &BTreeMap::new(),
                &edit.html,
                edit.selection_outlines,
            )?;
            for delta in &mut lettering {
                delta.target_index = Some(item_index);
            }
            let before = field(item, "layout_overflow").ok().cloned();
            let after = Value::from(edit.layout_overflow);
            if before.as_ref() != Some(&after) {
                lettering.push(Delta {
                    block: false,
                    target_index: Some(item_index),
                    name: "layout_overflow".into(),
                    before,
                    after,
                });
            }
            fields.extend(lettering);
        }

        self.commit("", fields, Vec::new(), None)?;
        Ok(applied_count)
    }
    /// Append new detector regions without replacing prior OCR, manual text or unknown data.
    pub fn add_detected_blocks(&mut self, detected: Vec<Value>) -> Result<usize> {
        ensure!(
            detected.len() <= MAX_DETECTED_BLOCKS,
            "At most 4096 detected regions per command"
        );
        let existing = blocks(&self.page.row)?;
        let mut boxes: Vec<[f64; 4]> = existing
            .iter()
            .filter_map(|block| {
                field(block, "data")
                    .ok()
                    .and_then(|data| field(data, "xyxy").ok())
                    .and_then(|value| bounds(value).ok())
            })
            .collect();
        let mut ids: HashSet<String> = existing
            .iter()
            .filter_map(|block| {
                field(block, "data")
                    .ok()
                    .and_then(|data| field(data, "object_id").ok())
                    .and_then(Value::as_str)
                    .filter(|id| !id.is_empty())
                    .map(str::to_owned)
            })
            .collect();
        for item in items(&self.page.row)? {
            if let Some(id) = field(item, "object_id").ok().and_then(Value::as_str) {
                ids.insert(id.to_owned());
            }
        }
        let mut entries = Vec::new();
        for block in detected {
            validate_neutral(&block, 0)?;
            let view = block_view(0, &block);
            ensure!(
                view.error.is_none(),
                "Invalid detected block: {}",
                view.error.as_deref().unwrap_or("")
            );
            ensure!(
                !view.object_id.is_empty() && view.object_id.len() <= 256,
                "Invalid detected block identity"
            );
            let bbox = view.xyxy.context("Missing detected bounds")?;
            if boxes.contains(&bbox) {
                continue;
            }
            ensure!(
                ids.insert(view.object_id),
                "Detected block identity already exists"
            );
            boxes.push(bbox);
            entries.push(EntryDelta {
                block: true,
                index: existing.len() + entries.len(),
                value: block,
                insert: true,
            });
        }
        let added = entries.len();
        self.commit("", Vec::new(), entries, None)?;
        Ok(added)
    }
    /// Apply a complete OCR result in one bounded undo step, without changing rendered text.
    /// The caller checks the captured page/revision before submitting the result.
    pub fn apply_ocr(&mut self, edits: Vec<OcrBlockEdit>) -> Result<usize> {
        ensure!(
            edits.len() <= MAX_DETECTED_BLOCKS,
            "Too many OCR block edits"
        );
        let stored = blocks(&self.page.row)?;
        let mut seen = HashSet::new();
        let mut fields = Vec::new();
        let mut changed = 0;
        for edit in edits {
            ensure!(seen.insert(edit.index), "Duplicate OCR block index");
            let block = stored
                .get(edit.index)
                .context("OCR block index out of range")?;
            ensure!(
                field(block, "type")?.as_str() == Some("textblock"),
                "Unknown OCR block tag"
            );
            let data = field(block, "data")?;
            let entries = data.as_map().context("OCR block data must be a map")?;
            for name in ["object_id", "text", "texts", "skipped_small_texts"] {
                ensure!(
                    entries
                        .iter()
                        .filter(|(key, _)| key.as_str() == Some(name))
                        .count()
                        <= 1,
                    "Duplicate OCR block field {name}"
                );
            }
            let identity = match field(data, "object_id").ok() {
                None | Some(Value::Nil) => "",
                Some(value) => value.as_str().context("OCR block identity must be text")?,
            };
            ensure!(
                identity == edit.expected_object_id,
                "OCR block identity changed"
            );
            ensure!(
                edit.text.len() <= MAX_HISTORY_BYTES,
                "OCR text exceeds undo budget"
            );
            let mut values = vec![("text", Value::from(edit.text))];
            if let Some(texts) = edit.texts {
                ensure!(texts.len() <= 128, "Too many OCR source lines");
                ensure!(
                    texts.iter().map(String::len).sum::<usize>() <= MAX_HISTORY_BYTES,
                    "OCR lines exceed undo budget"
                );
                values.push((
                    "texts",
                    Value::Array(texts.into_iter().map(Value::from).collect()),
                ));
            }
            if let Some(skipped) = edit.skipped_small_texts {
                ensure!(
                    skipped.as_array().is_some_and(|v| v.len() <= 128),
                    "Skipped OCR metadata must be an array of at most 128 entries"
                );
                validate_neutral(&skipped, 0)?;
                values.push(("skipped_small_texts", skipped));
            }
            let before_count = fields.len();
            for (name, after) in values {
                let before = field(data, name).ok().cloned();
                if before.as_ref() != Some(&after) {
                    fields.push(Delta {
                        block: true,
                        target_index: Some(edit.index),
                        name: name.into(),
                        before,
                        after,
                    });
                }
            }
            changed += usize::from(fields.len() != before_count);
        }
        self.commit("", fields, Vec::new(), None)?;
        Ok(changed)
    }
    /// Add prepared lettering and adopt missing legacy identities in one atomic undo step.
    pub fn add_rendered_text(&mut self, rendered: Vec<(usize, Value)>) -> Result<usize> {
        ensure!(
            items(&self.page.row)?.len() + rendered.len() <= MAX_DETECTED_BLOCKS,
            "Page text object limit reached"
        );
        let mut targets = HashSet::new();
        let mut assigned_ids = HashSet::new();
        let mut fields = Vec::new();
        let mut entries = Vec::new();
        for (block_index, item) in rendered {
            validate_neutral(&item, 0)?;
            let id = unique_field(&item, "object_id")?
                .and_then(Value::as_str)
                .context("Lettering requires a stable identity")?;
            ensure!(
                !id.is_empty() && id.len() <= 256,
                "Invalid lettering identity"
            );
            ensure!(
                targets.insert(block_index),
                "Duplicate lettering block target"
            );
            ensure!(
                assigned_ids.insert(id.to_owned()),
                "Duplicate lettering identity"
            );
            let block = blocks(&self.page.row)?
                .get(block_index)
                .context("Lettering region out of range")?;
            let data = field(block, "data")?;
            let before_id = unique_field(data, "object_id")?;
            if before_id.is_none_or(|value| value.is_nil() || value.as_str() == Some("")) {
                ensure!(
                    linked_index(&self.page.row, id)?.is_none(),
                    "Lettering identity already belongs to another block"
                );
                fields.push(Delta {
                    block: true,
                    target_index: Some(block_index),
                    name: "object_id".into(),
                    before: before_id.cloned(),
                    after: id.into(),
                });
            } else {
                ensure!(
                    linked_index(&self.page.row, id)? == Some(block_index),
                    "Lettering and canonical block identities differ"
                );
            }
            ensure!(
                items(&self.page.row)?
                    .iter()
                    .all(
                        |existing| field(existing, "object_id").ok().and_then(Value::as_str)
                            != Some(id)
                    ),
                "Lettering identity is already rendered"
            );
            let translation = field(data, "translation")?
                .as_str()
                .context("Canonical translation must be text")?;
            ensure!(
                !translation.trim().is_empty(),
                "Cannot render an empty translation"
            );
            ensure!(
                unique_field(&item, "text")?
                    .and_then(Value::as_str)
                    .is_some_and(|text| !text.is_empty()),
                "Prepared lettering must contain text"
            );
            entries.push(EntryDelta {
                block: false,
                index: items(&self.page.row)?.len() + entries.len(),
                value: item,
                insert: true,
            });
        }
        let count = entries.len();
        self.commit("", fields, entries, None)?;
        Ok(count)
    }
    /// Insert caller-created neutral Qt item and tagged manual TextBlock as one undo step.
    pub fn add_manual_text(&mut self, item: Value, block: Value) -> Result<()> {
        validate_neutral(&item, 0)?;
        validate_neutral(&block, 0)?;
        let id = field(&item, "object_id")?
            .as_str()
            .context("object_id must be text")?
            .to_owned();
        ensure!(
            !id.is_empty() && id.len() <= 256,
            "Invalid text object identity"
        );
        for existing in items(&self.page.row)? {
            ensure!(
                field(existing, "object_id")?.as_str() != Some(&id),
                "Duplicate text object identity"
            );
        }
        ensure!(
            linked_index(&self.page.row, &id)?.is_none(),
            "TextBlock identity already exists"
        );
        ensure!(
            field(&block, "type")?.as_str() == Some("textblock"),
            "Expected tagged TextBlock"
        );
        let data = field(&block, "data")?;
        ensure!(
            field(data, "object_id")?.as_str() == Some(&id),
            "Item and TextBlock identities differ"
        );
        ensure!(
            field(data, "story_generated_translation")?.is_nil(),
            "Manual TextBlock cannot be an AI draft"
        );
        field(data, "translation")?
            .as_str()
            .context("Block translation must be plain text")?;
        field(&item, "text")?
            .as_str()
            .context("Item text must be text")?;
        let entries = vec![
            EntryDelta {
                block: false,
                index: items(&self.page.row)?.len(),
                value: item,
                insert: true,
            },
            EntryDelta {
                block: true,
                index: blocks(&self.page.row)?.len(),
                value: block,
                insert: true,
            },
        ];
        self.commit(&id, Vec::new(), entries, None)
    }
    /// Remove a rendered object and its uniquely linked TextBlock; unrelated OCR remains.
    pub fn remove_text(&mut self, id: &str, previous_plain_text: Option<&str>) -> Result<()> {
        let i = index(&self.page.row, id)?;
        let mut entries = vec![EntryDelta {
            block: false,
            index: i,
            value: items(&self.page.row)?[i].clone(),
            insert: false,
        }];
        let mut linked = linked_index(&self.page.row, id)?;
        if linked.is_none()
            && let Some(plain) = previous_plain_text
            && field(field(&self.page.row, "image_state")?, "blk_list").is_ok()
        {
            linked = legacy_index(&self.page.row, id, plain)?;
        }
        if let Some(i) = linked {
            entries.push(EntryDelta {
                block: true,
                index: i,
                value: blocks(&self.page.row)?[i].clone(),
                insert: false,
            });
        }
        self.commit(id, Vec::new(), entries, None)
    }
    /// Resolve the existing linked or legacy region without assigning an identity.
    pub fn text_region_index(&self, id: &str, plain: &str) -> Result<Option<usize>> {
        index(&self.page.row, id)?;
        if let Some(i) = linked_index(&self.page.row, id)? {
            return Ok(Some(i));
        }
        if field(field(&self.page.row, "image_state")?, "blk_list").is_err() {
            return Ok(None);
        }
        legacy_index(&self.page.row, id, plain)
    }
    /// Resolve a selected rendered object without creating a legacy association or history.
    /// Missing objects, orphan items and empty source text cannot supply a correction example.
    pub fn correction_target(&self, id: &str, plain: &str) -> Result<Option<CorrectionTarget>> {
        if id.is_empty() {
            return Ok(None);
        }
        let state = unique_field(&self.page.row, "image_state")?.context("Missing page state")?;
        let viewer = unique_field(state, "viewer_state")?.context("Missing viewer state")?;
        let rendered = unique_field(viewer, "text_items_state")?
            .context("Missing rendered items")?
            .as_array()
            .context("Rendered items must be an array")?;
        let mut found = false;
        let mut identities = HashSet::new();
        for item in rendered {
            let identity = unique_field(item, "object_id")?
                .context("Missing text object identity")?
                .as_str()
                .context("Text object identity must be text")?;
            ensure!(
                !identity.is_empty() && identities.insert(identity),
                "Missing or duplicate text object identity"
            );
            found |= identity == id;
        }
        if !found {
            return Ok(None);
        }
        // Validate this collection boundary before the existing stable/legacy resolver reads it.
        if unique_field(state, "blk_list")?.is_none() {
            return Ok(None);
        }
        let Some(block_index) = self.text_region_index(id, plain)? else {
            return Ok(None);
        };
        let block = &blocks(&self.page.row)?[block_index];
        validate_content_block(block)?;
        let data = field(block, "data")?;
        let read = |name| -> Result<Option<String>> {
            match unique_field(data, name)? {
                None | Some(Value::Nil) => Ok(None),
                Some(value) => Ok(Some(
                    value
                        .as_str()
                        .context("Correction text must be text")?
                        .to_owned(),
                )),
            }
        };
        let source = read("text")?.unwrap_or_default();
        let generated = read("story_generated_translation")?;
        if source.trim().is_empty() {
            return Ok(None);
        }
        Ok(Some(CorrectionTarget {
            page_key: self.page.key.clone(),
            object_id: id.into(),
            block_index,
            source,
            generated,
        }))
    }
    /// Apply rendered content and canonical source/translation as one atomic manual edit.
    /// Keep AI baselines and OCR line metadata for their existing ownership comparisons.
    pub fn edit_text(
        &mut self,
        id: &str,
        values: &BTreeMap<String, Json>,
        content: TextContentEdit<'_>,
        previous_plain_text: Option<&str>,
    ) -> Result<()> {
        ensure!(
            [content.plain_text, content.source_text]
                .into_iter()
                .flatten()
                .all(|text| text.len() <= MAX_HISTORY_BYTES),
            "Text exceeds undo budget"
        );
        let mut fields =
            self.rendered_fields(id, values, content.html, content.selection_outlines)?;
        if content.plain_text.is_none() {
            fields.retain(|delta| !matches!(delta.name.as_str(), "text" | "selection_outlines"));
        }
        let linked = self.link_fields(id, previous_plain_text, &mut fields)?;
        if let Some(i) = linked {
            let block = &blocks(&self.page.row)?[i];
            validate_content_block(block)?;
            let data = field(block, "data")?;
            for (name, text) in [
                ("text", content.source_text),
                ("translation", content.plain_text),
            ] {
                if let Some(text) = text {
                    let before = field(data, name).ok().cloned();
                    let after = Value::from(text);
                    if before.as_ref() != Some(&after) {
                        fields.push(Delta {
                            target_index: Some(i),
                            block: true,
                            name: name.into(),
                            before,
                            after,
                        });
                    }
                }
            }
        } else {
            ensure!(
                content.source_text.is_none(),
                "Source edit requires a canonical region"
            );
        }
        self.commit(id, fields, Vec::new(), linked)
    }
    /// Edit an existing canonical region without creating or changing rendered content.
    pub fn edit_region_text(
        &mut self,
        index: usize,
        expected_object_id: &str,
        source_text: Option<&str>,
        translation: Option<&str>,
    ) -> Result<()> {
        let block = blocks(&self.page.row)?
            .get(index)
            .context("Region index out of range")?;
        validate_content_block(block)?;
        let data = field(block, "data")?;
        let identity = match field(data, "object_id").ok() {
            None | Some(Value::Nil) => "",
            Some(value) => value.as_str().context("Region identity must be text")?,
        };
        ensure!(identity == expected_object_id, "Region identity changed");
        let mut fields = Vec::new();
        for (name, text) in [("text", source_text), ("translation", translation)] {
            if let Some(text) = text {
                ensure!(text.len() <= MAX_HISTORY_BYTES, "Text exceeds undo budget");
                let before = field(data, name).ok().cloned();
                let after = Value::from(text);
                if before.as_ref() != Some(&after) {
                    fields.push(Delta {
                        block: true,
                        target_index: Some(index),
                        name: name.into(),
                        before,
                        after,
                    });
                }
            }
        }
        self.commit("", fields, Vec::new(), None)
    }
    fn link_fields(
        &self,
        id: &str,
        previous_plain_text: Option<&str>,
        fields: &mut Vec<Delta>,
    ) -> Result<Option<usize>> {
        let mut linked = linked_index(&self.page.row, id)?;
        if linked.is_none()
            && let Some(plain) = previous_plain_text
            && field(field(&self.page.row, "image_state")?, "blk_list").is_ok()
        {
            linked = legacy_index(&self.page.row, id, plain)?;
        }
        if let Some(i) = linked {
            let data = field(&blocks(&self.page.row)?[i], "data")?;
            let before_id = field(data, "object_id").ok().cloned();
            let after_id = Value::from(id);
            if before_id.as_ref() != Some(&after_id) {
                fields.push(Delta {
                    target_index: None,
                    block: true,
                    name: "object_id".into(),
                    before: before_id,
                    after: after_id,
                });
            }
        }
        Ok(linked)
    }
    /// Append clean output as one bounded undo step, preserving all prior patch records.
    pub fn apply_clean_patches(&mut self, patches: Vec<CleanPatchEdit>) -> Result<usize> {
        ensure!(patches.len() <= 4096, "Too many clean patches");
        ensure!(self.page.row.as_map().is_some(), "Expected page map");
        let existing = field(&self.page.row, "patches").ok();
        let had_field = existing.is_some();
        let empty = Vec::new();
        let previous = match existing {
            Some(value) => value.as_array().context("patches must be an array")?,
            None => &empty,
        };
        let mut identities: HashSet<String> = previous
            .iter()
            .filter_map(|p| field(p, "hash").ok()?.as_str().map(str::to_owned))
            .collect();
        let mut records = Vec::new();
        let mut payloads = Vec::new();
        for patch in patches {
            let [x, y, width, height] = patch.bbox;
            ensure!(
                x >= 0
                    && y >= 0
                    && width > 0
                    && height > 0
                    && x.checked_add(width).is_some()
                    && y.checked_add(height).is_some(),
                "Invalid clean patch bbox"
            );
            ensure!(
                patch.png.len() >= 33 && patch.png.len() <= 256 * 1024 * 1024,
                "Invalid PNG patch size"
            );
            ensure!(
                &patch.png[..8] == b"\x89PNG\r\n\x1a\n" && &patch.png[8..16] == b"\0\0\0\rIHDR",
                "Invalid PNG patch header"
            );
            ensure!(
                patch.png[16..20] == (width as u32).to_be_bytes()
                    && patch.png[20..24] == (height as u32).to_be_bytes(),
                "PNG patch dimensions differ from bbox"
            );
            let mut cache = Sha256::new();
            cache.update(&patch.png);
            cache.update(format!("[{x}, {y}, {width}, {height}]").as_bytes());
            let cache_hash = format!("{:x}", cache.finalize());
            if !identities.insert(cache_hash.clone()) {
                continue;
            }
            let png_hash = format!("{:x}", Sha256::digest(&patch.png));
            records.push(Value::Map(vec![
                (
                    "bbox".into(),
                    Value::Array(patch.bbox.into_iter().map(Value::from).collect()),
                ),
                ("png_hash".into(), png_hash.into()),
                ("hash".into(), cache_hash.into()),
            ]));
            payloads.push(patch.png);
        }
        if records.is_empty() {
            return Ok(0);
        }
        ensure!(
            previous.len() + records.len() <= 4096,
            "Page patch limit exceeded; document unchanged"
        );
        let mut encoded = Vec::new();
        for record in &records {
            rmpv::encode::write_value(&mut encoded, record)?;
        }
        let bytes = encoded.len() + self.page.key.len() + std::mem::size_of::<CleanDelta>();
        ensure!(
            bytes <= MAX_HISTORY_BYTES,
            "Single edit exceeds 1 MiB undo budget; document unchanged"
        );
        ensure!(self.revision < u64::MAX, "Revision exhausted");
        let count = records.len();
        let edit = Edit {
            metadata: Vec::new(),
            additional_pages: Vec::new(),
            story: None,
            page_key: self.page.key.clone(),
            ordinal: self.ordinal,
            id: String::new(),
            block_index: None,
            fields: Vec::new(),
            entries: Vec::new(),
            clean: Some(CleanDelta {
                before_len: previous.len(),
                had_field,
                patches: records,
            }),
            bytes,
        };
        // Storage admission validates the whole batch before inserting any new asset.
        self.project
            .stage_patch_blobs(&payloads.iter().map(Vec::as_slice).collect::<Vec<_>>())?;
        self.commit_edit(edit)?;
        Ok(count)
    }

    fn collect_patch_blobs(&mut self) {
        if self.project.staged_blob_bytes() == 0 {
            return;
        }
        fn collect(value: &Value, hashes: &mut HashSet<String>) {
            match value {
                Value::String(s) => {
                    if let Some(s) = s.as_str()
                        && s.len() == 64
                        && s.bytes().all(|b| b.is_ascii_hexdigit())
                    {
                        hashes.insert(s.to_owned());
                    }
                }
                Value::Array(values) => {
                    for value in values {
                        collect(value, hashes);
                    }
                }
                Value::Map(values) => {
                    for (key, value) in values {
                        collect(key, hashes);
                        collect(value, hashes);
                    }
                }
                _ => {}
            }
        }
        let mut hashes = HashSet::new();
        collect(&self.page.row, &mut hashes);
        for page in self.snapshots.values() {
            collect(&page.row, &mut hashes);
        }
        for edit in &self.history {
            for page_edit in std::iter::once(edit).chain(edit.additional_pages.iter()) {
                if let Some(clean) = &page_edit.clean {
                    for patch in &clean.patches {
                        collect(patch, &mut hashes);
                    }
                }
            }
        }
        self.project.retain_patch_blobs(&hashes);
    }

    pub fn history_status(&self) -> HistoryStatus {
        HistoryStatus {
            undo: self.cursor,
            redo: self.history.len() - self.cursor,
            bytes: self.history.iter().map(|edit| edit.bytes).sum(),
            evicted: self.evicted,
            dirty_pages: self.dirty.len(),
        }
    }
    pub fn navigate(&mut self, ordinal: usize) -> Result<()> {
        let key = self
            .page_keys
            .get(ordinal)
            .context("Page index out of range (zero-based)")?;
        if ordinal == self.ordinal {
            return Ok(());
        }
        let next = match self.snapshots.remove(key) {
            Some(page) => page,
            None => self.project.page(ordinal)?,
        };
        let previous = std::mem::replace(&mut self.page, next);
        if self.dirty.contains(&previous.key) {
            self.snapshots.insert(previous.key.clone(), previous);
        }
        self.ordinal = ordinal;
        Ok(())
    }
    pub fn edit(
        &mut self,
        id: &str,
        values: &BTreeMap<String, Json>,
        previous_plain_text: Option<&str>,
    ) -> Result<()> {
        ensure!(
            !values.is_empty() && values.len() <= 16,
            "Edit needs 1–16 fields"
        );
        let i = index(&self.page.row, id)?;
        let item = &items(&self.page.row)?[i];
        let rich = field(item, "text")
            .ok()
            .and_then(Value::as_str)
            .is_some_and(|s| {
                let text = s.to_ascii_lowercase();
                ["<html", "<body", "<span", "<div", "<p", "<br", "<style"]
                    .iter()
                    .any(|tag| text.contains(tag))
            });
        let mut fields = Vec::new();
        for (name, input) in values {
            if rich
                && matches!(
                    name.as_str(),
                    "font_family"
                        | "font_size"
                        | "text_color"
                        | "bold"
                        | "italic"
                        | "underline"
                        | "line_spacing"
                        | "alignment"
                        | "direction"
                )
            {
                bail!(
                    "Rich text style requires Qt document formatting; metadata-only edit refused"
                );
            }
            let after = edit_value(name, input)?;
            let before = field(item, name).ok().cloned();
            if before.as_ref() != Some(&after) {
                fields.push(Delta {
                    target_index: None,
                    block: false,
                    name: name.clone(),
                    before,
                    after,
                });
            }
        }
        let linked = self.link_fields(id, previous_plain_text, &mut fields)?;
        self.commit(id, fields, Vec::new(), linked)
    }
    /// Apply canonical Qt document output atomically with validated rendered style fields.
    /// The caller owns formatting and outline generation; OCR TextBlocks stay untouched.
    pub fn edit_formatted(
        &mut self,
        id: &str,
        values: &BTreeMap<String, Json>,
        text: &str,
        selection_outlines: Value,
    ) -> Result<()> {
        let fields = self.rendered_fields(id, values, text, selection_outlines)?;
        self.commit(id, fields, Vec::new(), None)
    }
    fn rendered_fields(
        &self,
        id: &str,
        values: &BTreeMap<String, Json>,
        text: &str,
        selection_outlines: Value,
    ) -> Result<Vec<Delta>> {
        ensure!(
            text.len() <= MAX_HISTORY_BYTES,
            "Formatted text exceeds 1 MiB"
        );
        ensure!(
            selection_outlines.as_array().is_some(),
            "Selection outlines must be an array"
        );
        ensure!(values.len() <= 16, "Too many style fields");
        let i = index(&self.page.row, id)?;
        let item = &items(&self.page.row)?[i];
        let mut fields = Vec::new();
        for (name, input) in values {
            let after = edit_value(name, input)?;
            let before = field(item, name).ok().cloned();
            if before.as_ref() != Some(&after) {
                fields.push(Delta {
                    target_index: None,
                    block: false,
                    name: name.clone(),
                    before,
                    after,
                });
            }
        }
        for (name, after) in [
            ("text", Value::from(text)),
            ("selection_outlines", selection_outlines),
        ] {
            let before = field(item, name).ok().cloned();
            if before.as_ref() != Some(&after) {
                fields.push(Delta {
                    target_index: None,
                    block: false,
                    name: name.into(),
                    before,
                    after,
                });
            }
        }
        Ok(fields)
    }
    fn commit(
        &mut self,
        id: &str,
        fields: Vec<Delta>,
        entries: Vec<EntryDelta>,
        block_index: Option<usize>,
    ) -> Result<()> {
        if fields.is_empty() && entries.is_empty() {
            return Ok(());
        }
        let mut encoded = Vec::new();
        for delta in &fields {
            rmpv::encode::write_value(&mut encoded, &delta.after)?;
            if let Some(v) = &delta.before {
                rmpv::encode::write_value(&mut encoded, v)?;
            }
        }
        for entry in &entries {
            rmpv::encode::write_value(&mut encoded, &entry.value)?;
        }
        let bytes = encoded.len()
            + fields
                .iter()
                .map(|d| d.name.len() + std::mem::size_of::<usize>())
                .sum::<usize>()
            + id.len()
            + self.page.key.len();
        ensure!(
            bytes <= MAX_HISTORY_BYTES,
            "Single edit exceeds 1 MiB undo budget; document unchanged"
        );
        ensure!(self.revision < u64::MAX, "Revision exhausted");
        let edit = Edit {
            metadata: Vec::new(),
            additional_pages: Vec::new(),
            story: None,
            page_key: self.page.key.clone(),
            ordinal: self.ordinal,
            id: id.into(),
            block_index,
            fields,
            entries,
            clean: None,
            bytes,
        };
        self.commit_edit(edit)
    }

    fn commit_edit(&mut self, edit: Edit) -> Result<()> {
        let bytes = edit.bytes;
        ensure!(
            bytes <= MAX_HISTORY_BYTES,
            "Single edit exceeds 1 MiB undo budget; document unchanged"
        );
        ensure!(self.revision < u64::MAX, "Revision exhausted");
        let mut retained = self.history[..self.cursor]
            .iter()
            .map(|h| h.bytes)
            .sum::<usize>();
        let pages = self.prepare_history_pages(&edit, true)?;
        let metadata = self.prepare_metadata(&edit, true)?;
        self.install_history_pages(pages);
        self.install_metadata(metadata);
        self.history.truncate(self.cursor);
        while self.history.len() >= MAX_HISTORY || retained + bytes > MAX_HISTORY_BYTES {
            retained -= self.history.remove(0).bytes;
            self.cursor -= 1;
            self.evicted += 1;
        }
        self.history.push(edit);
        self.cursor += 1;
        self.revision += 1;
        self.collect_patch_blobs();
        Ok(())
    }
    fn prepare_history_pages(
        &self,
        edit: &Edit,
        forward: bool,
    ) -> Result<Vec<(usize, PageSnapshot)>> {
        let mut pages = Vec::new();
        for edit in std::iter::once(edit).chain(edit.additional_pages.iter()) {
            if edit.fields.is_empty()
                && edit.entries.is_empty()
                && edit.clean.is_none()
                && edit.story.is_none()
            {
                continue;
            }
            let mut page = self.page_snapshot(edit.ordinal)?;
            ensure!(page.key == edit.page_key, "Page identity changed");
            apply(&mut page.row, edit, forward)?;
            pages.push((edit.ordinal, page));
        }
        Ok(pages)
    }
    fn prepare_metadata(&self, edit: &Edit, forward: bool) -> Result<Option<Value>> {
        if edit.metadata.is_empty() {
            return Ok(None);
        }
        let mut manifest = self.manifest().clone();
        let Value::Map(entries) = &mut manifest else {
            bail!("Project metadata must be a map");
        };
        for delta in &edit.metadata {
            ensure!(
                entries
                    .iter()
                    .filter(|(key, _)| key.as_str() == Some(&delta.name))
                    .count()
                    <= 1,
                "Duplicate story metadata field"
            );
            let current = entries
                .iter()
                .find(|(key, _)| key.as_str() == Some(&delta.name))
                .map(|(_, value)| value.clone());
            let expected = if forward {
                delta.before.clone()
            } else {
                Some(delta.after.clone())
            };
            ensure!(
                current == expected,
                "Story metadata changed; history left unchanged"
            );
            let desired = if forward {
                Some(delta.after.clone())
            } else {
                delta.before.clone()
            };
            if let Some(value) = desired {
                if let Some((_, stored)) = entries
                    .iter_mut()
                    .find(|(key, _)| key.as_str() == Some(&delta.name))
                {
                    *stored = value;
                } else {
                    entries.push((delta.name.clone().into(), value));
                }
            } else {
                entries.retain(|(key, _)| key.as_str() != Some(&delta.name));
            }
        }
        Ok(Some(manifest))
    }
    fn install_metadata(&mut self, metadata: Option<Value>) {
        if let Some(metadata) = metadata {
            self.manifest_override = if metadata == *self.project.manifest() {
                None
            } else {
                Some(metadata)
            };
        }
    }
    fn install_history_pages(&mut self, pages: Vec<(usize, PageSnapshot)>) {
        for (ordinal, page) in pages {
            self.dirty.insert(page.key.clone());
            if ordinal == self.ordinal {
                self.snapshots.remove(&page.key);
                self.page = page;
            } else {
                self.snapshots.insert(page.key.clone(), page);
            }
        }
    }
    pub fn undo(&mut self) -> Result<()> {
        ensure!(self.cursor > 0, "Nothing to undo");
        ensure!(self.revision < u64::MAX, "Revision exhausted");
        if self.history[self.cursor - 1].metadata.is_empty() {
            self.navigate(self.history[self.cursor - 1].ordinal)?;
            ensure!(
                self.page.key == self.history[self.cursor - 1].page_key,
                "Page identity changed"
            );
        }
        let pages = self.prepare_history_pages(&self.history[self.cursor - 1], false)?;
        let metadata = self.prepare_metadata(&self.history[self.cursor - 1], false)?;
        self.install_history_pages(pages);
        self.install_metadata(metadata);
        self.cursor -= 1;
        self.revision += 1;
        Ok(())
    }
    pub fn redo(&mut self) -> Result<()> {
        ensure!(self.cursor < self.history.len(), "Nothing to redo");
        ensure!(self.revision < u64::MAX, "Revision exhausted");
        if self.history[self.cursor].metadata.is_empty() {
            self.navigate(self.history[self.cursor].ordinal)?;
            ensure!(
                self.page.key == self.history[self.cursor].page_key,
                "Page identity changed"
            );
        }
        let pages = self.prepare_history_pages(&self.history[self.cursor], true)?;
        let metadata = self.prepare_metadata(&self.history[self.cursor], true)?;
        self.install_history_pages(pages);
        self.install_metadata(metadata);
        self.cursor += 1;
        self.revision += 1;
        Ok(())
    }
    pub fn save_copy(&self, path: &Path) -> Result<()> {
        let mut pages: Vec<&PageSnapshot> = self.snapshots.values().collect();
        if self.dirty.contains(&self.page.key) {
            pages.push(&self.page);
        }
        self.project
            .save_copy_pages_with_manifest(path, &pages, self.manifest_override.as_ref())
    }
    pub fn save_copy_v3(&self, path: &Path, backup_legacy: bool) -> Result<()> {
        let mut pages: Vec<&PageSnapshot> = self.snapshots.values().collect();
        if self.dirty.contains(&self.page.key) {
            pages.push(&self.page);
        }
        self.project.save_copy_v3_with_manifest(
            path,
            &pages,
            self.manifest_override.as_ref(),
            backup_legacy,
        )
    }
}
fn apply(row: &mut Value, edit: &Edit, forward: bool) -> Result<()> {
    if let Some(story) = &edit.story {
        let Value::Map(entries) = field_mut(row, "image_state")? else {
            bail!("Page state must be a map");
        };
        let mut matches = entries
            .iter()
            .enumerate()
            .filter(|(_, (key, _))| key.as_str() == Some("story_facts"));
        let current = matches.next().map(|(index, _)| index);
        ensure!(matches.next().is_none(), "Duplicate story facts field");
        let expected = if forward {
            story.before.as_ref().map(|(_, value)| value)
        } else {
            story.after.as_ref()
        };
        ensure!(
            current.map(|index| &entries[index].1) == expected,
            "Story facts changed; history left unchanged"
        );
        let desired = if forward {
            story.after.as_ref()
        } else {
            story.before.as_ref().map(|(_, value)| value)
        };
        match (current, desired) {
            (Some(index), Some(value)) => entries[index].1 = value.clone(),
            (Some(index), None) => {
                entries.remove(index);
            }
            (None, Some(value)) => {
                let index = if forward {
                    entries.len()
                } else {
                    story
                        .before
                        .as_ref()
                        .context("Missing story field position")?
                        .0
                };
                ensure!(index <= entries.len(), "Story field position changed");
                entries.insert(index, ("story_facts".into(), value.clone()));
            }
            (None, None) => {}
        }
        return Ok(());
    }
    if let Some(clean) = &edit.clean {
        let current = field(row, "patches").ok();
        let len = current
            .map(|v| v.as_array().context("patches must be an array"))
            .transpose()?
            .map_or(0, Vec::len);
        ensure!(
            len == clean.before_len + if forward { 0 } else { clean.patches.len() },
            "Clean patch history changed"
        );
        if !forward {
            ensure!(
                current
                    .and_then(Value::as_array)
                    .is_some_and(|p| p[clean.before_len..] == clean.patches),
                "Clean patch history content changed"
            );
        }
        let entries = match row {
            Value::Map(entries) => entries,
            _ => bail!("Expected page map"),
        };
        if forward && !clean.had_field {
            entries.push(("patches".into(), Value::Array(clean.patches.clone())));
        } else if !forward && !clean.had_field {
            entries.retain(|(key, _)| key.as_str() != Some("patches"));
        } else {
            let value = entries
                .iter_mut()
                .find(|(k, _)| k.as_str() == Some("patches"))
                .context("Missing patches")?;
            let Value::Array(patches) = &mut value.1 else {
                bail!("patches must be an array")
            };
            if forward {
                patches.extend(clean.patches.clone());
            } else {
                patches.truncate(clean.before_len);
            }
        }
        return Ok(());
    }
    // Validate every target before mutating either collection.
    let item_index = if !edit
        .fields
        .iter()
        .any(|d| !d.block && d.target_index.is_none())
    {
        None
    } else {
        Some(index(row, &edit.id)?)
    };
    let block_index = if edit
        .fields
        .iter()
        .any(|d| d.block && d.target_index.is_none())
    {
        let i = edit
            .block_index
            .context("Missing linked TextBlock target")?;
        ensure!(i < blocks(row)?.len(), "Linked TextBlock disappeared");
        Some(i)
    } else {
        None
    };
    for delta in &edit.fields {
        let value = if delta.block {
            field(
                blocks(row)?
                    .get(
                        delta
                            .target_index
                            .or(block_index)
                            .context("Missing block target")?,
                    )
                    .context("OCR block disappeared")?,
                "data",
            )?
        } else {
            items(row)?
                .get(
                    delta
                        .target_index
                        .or(item_index)
                        .context("Missing item target")?,
                )
                .context("Rendered item disappeared")?
        };
        ensure!(value.as_map().is_some(), "Field target must be a map");
    }
    let entry_order: Vec<_> = if forward {
        edit.entries.iter().collect()
    } else {
        edit.entries.iter().rev().collect()
    };
    let mut item_preview: Vec<_> = if edit.entries.iter().any(|e| !e.block) {
        items(row)?.iter().collect()
    } else {
        Vec::new()
    };
    let mut block_preview: Vec<_> = if edit.entries.iter().any(|e| e.block) {
        blocks(row)?.iter().collect()
    } else {
        Vec::new()
    };
    for entry in &entry_order {
        let values = if entry.block {
            &mut block_preview
        } else {
            &mut item_preview
        };
        if entry.insert == forward {
            ensure!(entry.index <= values.len(), "Insertion index changed");
            values.insert(entry.index, &entry.value);
        } else {
            ensure!(
                values.get(entry.index).copied() == Some(&entry.value),
                "Removed object changed"
            );
            values.remove(entry.index);
        }
    }
    for delta in &edit.fields {
        let value = if delta.block {
            field_mut(
                &mut blocks_mut(row)?[delta
                    .target_index
                    .or(block_index)
                    .context("Missing block target")?],
                "data",
            )?
        } else {
            &mut items_mut(row)?[delta
                .target_index
                .or(item_index)
                .context("Missing item target")?]
        };
        let Value::Map(entries) = value else {
            bail!("Field target must be a map")
        };
        let next = if forward {
            Some(&delta.after)
        } else {
            delta.before.as_ref()
        };
        let existing = entries
            .iter()
            .position(|(name, _)| name.as_str() == Some(&delta.name));
        match (existing, next) {
            (Some(i), Some(value)) => entries[i].1 = value.clone(),
            (Some(i), None) => {
                entries.remove(i);
            }
            (None, Some(value)) => entries.push((delta.name.as_str().into(), value.clone())),
            (None, None) => {}
        }
    }
    for entry in entry_order {
        let values = if entry.block {
            blocks_mut(row)?
        } else {
            items_mut(row)?
        };
        if entry.insert == forward {
            values.insert(entry.index, entry.value.clone());
        } else {
            values.remove(entry.index);
        }
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    fn clean_patch(marker: u8) -> CleanPatchEdit {
        // Header-only bytes exercise document admission; the codec oracle uses full PNGs.
        let mut png = b"\x89PNG\r\n\x1a\n\0\0\0\rIHDR\0\0\0\x01\0\0\0\x01".to_vec();
        png.resize(33, marker);
        CleanPatchEdit {
            bbox: [2, 3, 1, 1],
            png,
        }
    }

    #[test]
    fn clean_batch_dedup_exact_undo_staged_reads_and_reopen() -> Result<()> {
        let mut document = document()?;
        let original = document.page.row.clone();
        let png = clean_patch(1).png;
        assert_eq!(
            document.apply_clean_patches(vec![clean_patch(1), clean_patch(1), clean_patch(2)])?,
            2
        );
        assert_eq!(document.history_status().undo, 1);
        let applied = document.page.row.clone();
        let hash = format!("{:x}", Sha256::digest(&png));
        assert_eq!(document.project().blob_bytes(&hash)?, png);
        assert!(document.history_status().bytes < 1024);
        assert_eq!(document.apply_clean_patches(vec![clean_patch(1)])?, 0);
        document.undo()?;
        assert_eq!(document.page.row, original);
        assert!(document.project().staged_blob_bytes() > 0);
        let directory = tempfile::tempdir()?;
        let undone = directory.path().join("undone.mxpr");
        document.save_copy(&undone)?;
        let reopened = Project::open(&undone)?;
        assert_eq!(reopened.page(0)?.row, original);
        assert!(reopened.blob_bytes(&hash).is_err());
        document.redo()?;
        assert_eq!(document.page.row, applied);
        let saved = directory.path().join("applied.mxpr");
        document.save_copy(&saved)?;
        let reopened = Project::open(&saved)?;
        assert_eq!(reopened.page(0)?.row, applied);
        assert_eq!(reopened.blob_bytes(&hash)?, png);
        assert!(document.save_copy(&saved).is_err());
        Ok(())
    }

    #[test]
    fn clean_invalid_batch_and_redo_truncation_do_not_leak_assets() -> Result<()> {
        let mut document = document()?;
        let original = document.page.row.clone();
        let mut invalid = clean_patch(2);
        invalid.bbox[2] = 2;
        assert!(
            document
                .apply_clean_patches(vec![clean_patch(1), invalid])
                .is_err()
        );
        assert_eq!(document.page.row, original);
        assert_eq!(document.project().staged_blob_bytes(), 0);
        assert_eq!(document.history_status().undo, 0);
        document.apply_clean_patches(vec![clean_patch(1)])?;
        let abandoned = format!("{:x}", Sha256::digest(clean_patch(1).png));
        document.undo()?;
        document.apply_clean_patches(vec![clean_patch(2)])?;
        assert!(document.project().blob_bytes(&abandoned).is_err());
        assert_eq!(
            document.project().staged_blob_bytes(),
            clean_patch(2).png.len()
        );
        document.undo()?;
        assert_eq!(document.page.row, original);
        let Value::Map(row) = &mut document.page.row else {
            bail!("fixture")
        };
        row.push(("patches".into(), Value::Array(vec![Value::Nil; 4096])));
        let full = document.page.row.clone();
        let revision = document.revision();
        let staged = document.project().staged_blob_bytes();
        assert!(document.apply_clean_patches(vec![clean_patch(3)]).is_err());
        assert_eq!(document.page.row, full);
        assert_eq!(document.revision(), revision);
        assert_eq!(document.project().staged_blob_bytes(), staged);
        Ok(())
    }

    #[test]
    fn clean_preserves_preexisting_unknown_manual_patch_and_collects_evicted_history() -> Result<()>
    {
        let mut document = document()?;
        let Value::Map(row) = &mut document.page.row else {
            bail!("fixture")
        };
        let old = Value::Map(vec![
            ("hash".into(), "manual".into()),
            ("future".into(), Value::Ext(9, vec![1, 2])),
        ]);
        row.push(("patches".into(), Value::Array(vec![old.clone()])));
        let original = document.page.row.clone();
        document.apply_clean_patches(vec![clean_patch(1)])?;
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.redo()?;
        for _ in 0..MAX_HISTORY + 1 {
            document.edit("text", &BTreeMap::from([("width".into(), json!(20))]), None)?;
            document.edit("text", &BTreeMap::from([("width".into(), json!(21))]), None)?;
        }
        assert!(document.evicted > 0);
        assert!(document.project().staged_blob_bytes() > 0);
        assert_eq!(
            field(&document.page.row, "patches")?
                .as_array()
                .context("patches")?[0],
            old
        );
        Ok(())
    }

    #[test]
    fn malformed_source_is_not_mistaken_for_empty_ocr_text() -> Result<()> {
        let mut block = new_text_block("source", [1, 2, 3, 4], "Japanese", "Thai")?;
        for empty in [Value::Nil, Value::from(" \n")] {
            *field_mut(field_mut(&mut block, "data")?, "text")? = empty;
            let view = block_view(0, &block);
            assert!(view.error.is_none() && view.text.trim().is_empty());
        }
        *field_mut(field_mut(&mut block, "data")?, "text")? = Value::Binary(vec![1, 2]);
        let original = block.clone();
        assert_eq!(
            block_view(0, &block).error.as_deref(),
            Some("Invalid source text")
        );
        assert_eq!(block, original);
        Ok(())
    }
    fn ocr_edit(index: usize, id: &str, text: &str) -> OcrBlockEdit {
        OcrBlockEdit {
            index,
            expected_object_id: id.into(),
            text: text.into(),
            texts: None,
            skipped_small_texts: None,
        }
    }
    #[test]
    fn ocr_batch_is_one_undo_and_preserves_manual_legacy_orphan_and_unknown() -> Result<()> {
        let mut document = document()?;
        let (item, mut manual) = manual_pair();
        *field_mut(
            field_mut(&mut manual, "data")?,
            "story_generated_translation",
        )? = "AI baseline".into();
        // A pre-existing AI baseline remains protected even on a manually edited item.
        let block_list = blocks_mut(&mut document.page.row)?;
        block_list.push(manual);
        let mut legacy = new_text_block("temporary", [1, 2, 5, 8], "Japanese", "Thai")?;
        *field_mut(field_mut(&mut legacy, "data")?, "object_id")? = Value::Nil;
        block_list.push(legacy);
        block_list.push(Value::Ext(23, vec![1, 2, 3]));
        items_mut(&mut document.page.row)?.push(item);
        let original = document.page.row.clone();
        let mut edits = vec![
            ocr_edit(0, "ocr-only", "orphan OCR"),
            ocr_edit(1, "manual", "manual source"),
            ocr_edit(2, "", "legacy source"),
        ];
        edits[1].texts = Some(vec!["line one".into(), "line two".into()]);
        edits[1].skipped_small_texts = Some(Value::Array(vec![Value::Map(vec![(
            "unknown".into(),
            Value::Binary(vec![5, 6]),
        )])]));
        assert_eq!(document.apply_ocr(edits.clone())?, 3);
        assert_eq!(document.history_status().undo, 1);
        let mut expected = original.clone();
        for (i, text) in [
            (0, "orphan OCR"),
            (1, "manual source"),
            (2, "legacy source"),
        ] {
            *field_mut(
                field_mut(&mut blocks_mut(&mut expected)?[i], "data")?,
                "text",
            )? = text.into();
        }
        let Value::Map(data) = field_mut(&mut blocks_mut(&mut expected)?[1], "data")? else {
            bail!("fixture")
        };
        data.extend([
            (
                "texts".into(),
                Value::Array(vec!["line one".into(), "line two".into()]),
            ),
            (
                "skipped_small_texts".into(),
                edits[1].skipped_small_texts.clone().context("fixture")?,
            ),
        ]);
        assert_eq!(document.page.row, expected);
        let revision = document.revision();
        assert_eq!(document.apply_ocr(edits)?, 0);
        assert_eq!(document.revision(), revision);
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.redo()?;
        assert_eq!(document.page.row, expected);
        let directory = tempfile::tempdir()?;
        let saved = directory.path().join("ocr.mxpr");
        document.save_copy(&saved)?;
        assert_eq!(Project::open(&saved)?.page(0)?.row, expected);
        Ok(())
    }
    #[test]
    fn ocr_later_target_metadata_count_and_budget_fail_without_mutation() -> Result<()> {
        let mut document = document()?;
        let original = document.page.row.clone();
        let good = ocr_edit(0, "ocr-only", "new source");
        let mut bad_metadata = good.clone();
        bad_metadata.skipped_small_texts = Some(Value::Map(vec![]));
        let mut oversized = good.clone();
        oversized.text = "x".repeat(MAX_HISTORY_BYTES);
        let mut too_many_lines = good.clone();
        too_many_lines.texts = Some(vec![String::new(); 129]);
        for edits in [
            vec![good.clone(), ocr_edit(1, "missing", "later")],
            vec![good.clone(), good.clone()],
            vec![ocr_edit(0, "wrong", "later")],
            vec![bad_metadata],
            vec![oversized],
            vec![too_many_lines],
            vec![good; MAX_DETECTED_BLOCKS + 1],
        ] {
            assert!(document.apply_ocr(edits).is_err());
            assert_eq!(document.page.row, original);
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().undo, 0);
        }
        Ok(())
    }
    #[test]
    fn line_views_decode_plain_tuple_and_ndarray_without_rewriting_tags() -> Result<()> {
        let rectangle = Value::Array(vec![1.into(), 2.into(), 3.into(), 4.into()]);
        let quad = Value::Array(vec![Value::Array(vec![1.into(), 2.into()]); 4]);
        let expected = vec![
            TextLine::Rectangle([1., 2., 3., 4.]),
            TextLine::Quad([[1., 2.]; 4]),
        ];
        assert_eq!(
            text_lines(&tagged(
                "tuple",
                Value::Array(vec![rectangle.clone(), quad])
            ))?,
            expected
        );
        for (shape, numbers) in [
            (vec![1, 4], vec![1_i32, 2, 3, 4]),
            (vec![1, 4, 2], vec![1_i32, 2, 1, 2, 1, 2, 1, 2]),
        ] {
            let value = Value::Map(vec![
                ("type".into(), "numpy.ndarray".into()),
                ("dtype".into(), "int32".into()),
                (
                    "shape".into(),
                    Value::Array(shape.into_iter().map(Value::from).collect()),
                ),
                (
                    "data".into(),
                    Value::Binary(numbers.iter().flat_map(|n| n.to_le_bytes()).collect()),
                ),
            ]);
            let parsed = text_lines(&value)?;
            assert_eq!(
                parsed,
                vec![if numbers.len() == 4 {
                    TextLine::Rectangle([1., 2., 3., 4.])
                } else {
                    TextLine::Quad([[1., 2.]; 4])
                }]
            );
            let mut block = new_text_block("lines", [1, 2, 8, 9], "Japanese", "Thai")?;
            *field_mut(field_mut(&mut block, "data")?, "lines")? = value;
            let original = block.clone();
            let view = block_view(7, &block);
            assert!(view.error.is_none());
            assert_eq!(view.source_lang, "Japanese");
            assert_eq!(view.lines, Some(parsed));
            assert_eq!(block, original);
        }
        for (dtype, bytes) in [
            (
                "int64",
                [1_i64, 2, 3, 4]
                    .iter()
                    .flat_map(|n| n.to_le_bytes())
                    .collect(),
            ),
            (
                "float32",
                [1_f32, 2., 3., 4.]
                    .iter()
                    .flat_map(|n| n.to_le_bytes())
                    .collect(),
            ),
            (
                "float64",
                [1_f64, 2., 3., 4.]
                    .iter()
                    .flat_map(|n| n.to_le_bytes())
                    .collect(),
            ),
        ] {
            let per_line = Value::Map(vec![
                ("type".into(), "numpy.ndarray".into()),
                ("dtype".into(), dtype.into()),
                ("shape".into(), Value::Array(vec![4.into()])),
                ("data".into(), Value::Binary(bytes)),
            ]);
            assert_eq!(
                text_lines(&Value::Array(vec![per_line]))?,
                vec![TextLine::Rectangle([1., 2., 3., 4.])]
            );
        }
        let mut malformed = new_text_block("bad-lines", [1, 2, 8, 9], "Japanese", "Thai")?;
        *field_mut(field_mut(&mut malformed, "data")?, "lines")? = Value::Array(vec![Value::Nil]);
        let view = block_view(9, &malformed);
        assert!(view.error.is_some());
        assert_eq!(view.index, 9);
        assert_eq!(view.xyxy, Some([1., 2., 8., 9.]));
        assert!(text_lines(&Value::Array(vec![rectangle; 129])).is_err());
        assert!(
            text_lines(&Value::Array(vec![Value::Array(vec![
                Value::F64(f64::NAN);
                4
            ])]))
            .is_err()
        );
        assert_eq!(text_lines(&Value::Array(vec![]))?, Vec::new());
        Ok(())
    }
    #[test]
    fn additive_regions_keep_manual_orphan_unknown_and_multi_undo_save_order() -> Result<()> {
        let mut document = document()?;
        blocks_mut(&mut document.page.row)?[0] =
            new_text_block("orphan", [1, 2, 10, 12], "Auto", "Thai")?;
        *field_mut(
            field_mut(&mut blocks_mut(&mut document.page.row)?[0], "data")?,
            "object_id",
        )? = "".into();
        let (item, _) = manual_pair();
        document.add_manual_text(
            item,
            new_text_block("manual", [20, 30, 40, 50], "Auto", "Thai")?,
        )?;
        blocks_mut(&mut document.page.row)?.push(Value::Ext(19, vec![1, 3, 5]));
        let original = document.page.row.clone();
        let history = document.history_status().undo;
        let views = document.block_views()?;
        assert_eq!(views.len(), 3);
        assert_eq!(views[0].object_id, "");
        assert_eq!(views[0].xyxy, Some([1., 2., 10., 12.]));
        assert!(views[2].error.is_some());
        assert_eq!(document.page.row, original);
        let candidates = vec![
            new_text_block("skip-orphan", [1, 2, 10, 12], "Auto", "Thai")?,
            new_text_block("detected-a", [50, 60, 70, 80], "Auto", "Thai")?,
            new_text_block("detected-b", [90, 100, 110, 120], "Auto", "Thai")?,
            new_text_block("skip-manual", [20, 30, 40, 50], "Auto", "Thai")?,
        ];
        assert_eq!(document.add_detected_blocks(candidates.clone())?, 2);
        assert_eq!(document.history_status().undo, history + 1);
        let added = document.page.row.clone();
        assert_eq!(document.add_detected_blocks(candidates)?, 0);
        assert_eq!(document.history_status().undo, history + 1);
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.redo()?;
        assert_eq!(document.page.row, added);
        let directory = tempfile::tempdir()?;
        let destination = directory.path().join("regions.mxpr");
        document.save_copy(&destination)?;
        assert_eq!(Project::open(&destination)?.page(0)?.row, added);
        Ok(())
    }
    #[test]
    fn detected_region_validation_count_identity_and_history_budget_are_atomic() -> Result<()> {
        let mut document = document()?;
        let original = document.page.row.clone();
        let good = new_text_block("new", [0, 0, 5, 5], "Auto", "Thai")?;
        let mut huge = new_text_block("huge", [8, 8, 10, 10], "Auto", "Thai")?;
        let Value::Map(data) = field_mut(&mut huge, "data")? else {
            bail!("Expected data")
        };
        data.push(("unknown".into(), Value::Binary(vec![0; MAX_HISTORY_BYTES])));
        let failures = vec![
            vec![good.clone(), Value::Nil],
            vec![new_text_block("text", [1, 1, 3, 3], "Auto", "Thai")?],
            vec![
                good.clone(),
                new_text_block("new", [6, 6, 7, 7], "Auto", "Thai")?,
            ],
            vec![good; MAX_DETECTED_BLOCKS + 1],
            vec![huge],
        ];
        for candidates in failures {
            assert!(document.add_detected_blocks(candidates).is_err());
            assert_eq!(document.page.row, original);
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().undo, 0);
        }
        assert!(new_text_block("id", [1, 1, 0, 0], "Auto", "Thai").is_err());
        assert!(new_text_block("", [0, 0, 1, 1], "Auto", "Thai").is_err());
        Ok(())
    }
    #[test]
    fn block_views_decode_tagged_geometry_and_keep_malformed_metadata_without_mutation()
    -> Result<()> {
        let mut document = document()?;
        let mut valid = new_text_block("view", [1, 2, 5, 8], "Japanese", "Thai")?;
        let data = field_mut(&mut valid, "data")?;
        *field_mut(data, "bubble_xyxy")? = tagged(
            "tuple",
            Value::Array(vec![0.into(), 0.into(), 10.into(), 10.into()]),
        );
        *field_mut(data, "font_color")? =
            tagged("tuple", Value::Array(vec![12.into(), 34.into(), 56.into()]));
        *field_mut(data, "angle")? = 5.into();
        blocks_mut(&mut document.page.row)?.push(valid.clone());
        *field_mut(field_mut(&mut valid, "data")?, "xyxy")? =
            Value::Array(vec![Value::F64(f64::NAN); 4]);
        blocks_mut(&mut document.page.row)?.push(valid);
        let original = document.page.row.clone();
        let views = document.block_views()?;
        assert_eq!(views[1].xyxy, Some([1., 2., 5., 8.]));
        assert_eq!(views[1].bubble_xyxy, Some([0., 0., 10., 10.]));
        assert_eq!(views[1].font_color, Some([12, 34, 56]));
        assert_eq!(views[1].angle, 5.);
        assert!(views[2].error.is_some());
        assert_eq!(views[2].object_id, "view");
        // NaN cannot use Value equality; encoded bytes prove the read did not rewrite it.
        let mut before = Vec::new();
        let mut after = Vec::new();
        rmpv::encode::write_value(&mut before, &original)?;
        rmpv::encode::write_value(&mut after, &document.page.row)?;
        assert_eq!(before, after);
        Ok(())
    }
    fn document() -> anyhow::Result<super::DocumentPage> {
        use rmpv::Value;
        // A real source image exercises v3's encoded-dimension validation on save.
        let png: &[u8] = &[
            137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 1, 0, 0, 0, 1,
            8, 6, 0, 0, 0, 31, 21, 196, 137, 0, 0, 0, 13, 73, 68, 65, 84, 120, 156, 99, 96, 96, 96,
            96, 0, 0, 0, 5, 0, 1, 165, 246, 69, 64, 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130,
        ];
        let hash = format!("{:x}", Sha256::digest(png));
        let file = tempfile::NamedTempFile::new()?;
        let connection = rusqlite::Connection::open(file.path())?;
        connection.execute_batch("CREATE TABLE project_manifest(id INTEGER PRIMARY KEY,manifest_blob BLOB); CREATE TABLE page_state(page_path TEXT PRIMARY KEY,row_blob BLOB); CREATE TABLE blobs(hash TEXT PRIMARY KEY,kind TEXT,ext TEXT,size INTEGER,data BLOB);")?;
        let manifest = Value::Map(vec![
            (
                "original_image_files".into(),
                Value::Array(vec!["page".into()]),
            ),
            (
                "unique_images".into(),
                Value::Map(vec![(
                    "0".into(),
                    Value::Map(vec![("hash".into(), hash.clone().into())]),
                )]),
            ),
        ]);
        connection.execute(
            "INSERT INTO blobs VALUES(?1,'image','.png',?2,?3)",
            rusqlite::params![hash, i64::try_from(png.len())?, png],
        )?;
        let row = Value::Map(vec![
            ("image_file_ref".into(), 0.into()),
            (
                "image_state".into(),
                Value::Map(vec![
                    (
                        "blk_list".into(),
                        Value::Array(vec![super::tagged(
                            "textblock",
                            Value::Map(vec![
                                ("object_id".into(), "ocr-only".into()),
                                ("text".into(), "unrendered source".into()),
                                ("unknown".into(), Value::Ext(7, vec![1, 2])),
                            ]),
                        )]),
                    ),
                    (
                        "viewer_state".into(),
                        Value::Map(vec![(
                            "text_items_state".into(),
                            Value::Array(vec![Value::Map(vec![
                                ("object_id".into(), "text".into()),
                                ("text".into(), "<p>Before</p>".into()),
                                ("unknown".into(), Value::Binary(vec![0, 255])),
                            ])]),
                        )]),
                    ),
                ]),
            ),
        ]);
        let mut manifest_bytes = Vec::new();
        let mut row_bytes = Vec::new();
        rmpv::encode::write_value(&mut manifest_bytes, &manifest)?;
        rmpv::encode::write_value(&mut row_bytes, &row)?;
        connection.execute(
            "INSERT INTO project_manifest VALUES(1,?1)",
            [manifest_bytes],
        )?;
        connection.execute("INSERT INTO page_state VALUES('page',?1)", [row_bytes])?;
        drop(connection);
        super::DocumentPage::open(file.path(), 0)
    }
    #[test]
    fn new_lettering_preserves_canonical_blocks_and_is_atomic_undoable() -> Result<()> {
        let mut document = document()?;
        document.edit_region_text(0, "ocr-only", None, Some("Translated source"))?;
        let before = document.page.row.clone();
        let canonical = blocks(&before)?.clone();
        let existing = items(&before)?.clone();
        let item = Value::Map(vec![
            ("object_id".into(), "ocr-only".into()),
            ("text".into(), "<p>Translated source</p>".into()),
        ]);
        let revision = document.revision();
        assert!(
            document
                .add_rendered_text(vec![(0, item.clone()), (0, item.clone())])
                .is_err()
        );
        assert_eq!(document.page.row, before);
        assert_eq!(document.revision(), revision);
        let mut invalid = item.clone();
        *field_mut(&mut invalid, "object_id")? = "missing".into();
        assert!(
            document
                .add_rendered_text(vec![(0, item.clone()), (1, invalid)])
                .is_err()
        );
        assert_eq!(document.page.row, before);
        assert_eq!(document.add_rendered_text(vec![(0, item.clone())])?, 1);
        assert_eq!(blocks(&document.page.row)?, &canonical);
        assert_eq!(
            &items(&document.page.row)?[..existing.len()],
            existing.as_slice()
        );
        let after = document.page.row.clone();
        assert!(document.add_rendered_text(vec![(0, item)]).is_err());
        assert_eq!(document.page.row, after);
        document.undo()?;
        assert_eq!(document.page.row, before);
        document.redo()?;
        assert_eq!(document.page.row, after);
        let directory = tempfile::tempdir()?;
        let saved = directory.path().join("lettering.mxpr");
        document.save_copy_v3(&saved, false)?;
        assert_eq!(Project::open(&saved)?.page(0)?.row, after);
        Ok(())
    }
    #[test]
    fn legacy_lettering_assigns_missing_id_atomically_and_undo_restores_original_shape()
    -> Result<()> {
        for before_id in [None, Some(Value::Nil), Some(Value::from(""))] {
            let mut document = document()?;
            document.edit_region_text(0, "ocr-only", None, Some("Kept manual translation"))?;
            let Value::Map(data) = field_mut(&mut blocks_mut(&mut document.page.row)?[0], "data")?
            else {
                anyhow::bail!("Expected block map");
            };
            data.retain(|(key, _)| key.as_str() != Some("object_id"));
            if let Some(id) = before_id {
                data.push(("object_id".into(), id));
            }
            let before = document.page.row.clone();
            let item = Value::Map(vec![
                ("object_id".into(), "adopted".into()),
                ("text".into(), "<p>Kept manual translation</p>".into()),
            ]);
            assert_eq!(document.add_rendered_text(vec![(0, item)])?, 1);
            assert_eq!(linked_index(&document.page.row, "adopted")?, Some(0));
            let after = document.page.row.clone();
            let mut expected = before.clone();
            let Value::Map(data) = field_mut(&mut blocks_mut(&mut expected)?[0], "data")? else {
                anyhow::bail!("Expected block map");
            };
            if let Some((_, value)) = data
                .iter_mut()
                .find(|(key, _)| key.as_str() == Some("object_id"))
            {
                *value = "adopted".into();
            } else {
                data.push(("object_id".into(), "adopted".into()));
            }
            assert_eq!(blocks(&document.page.row)?, blocks(&expected)?);
            document.undo()?;
            assert_eq!(document.page.row, before);
            document.redo()?;
            assert_eq!(document.page.row, after);
        }
        Ok(())
    }
    fn manual_pair() -> (Value, Value) {
        (
            Value::Map(vec![
                ("object_id".into(), "manual".into()),
                ("text".into(), "<p>ก่อน</p>".into()),
                ("unknown".into(), Value::Binary(vec![9, 8])),
            ]),
            tagged(
                "textblock",
                Value::Map(vec![
                    ("object_id".into(), "manual".into()),
                    ("text".into(), "".into()),
                    ("translation".into(), "ก่อน".into()),
                    ("story_generated_translation".into(), Value::Nil),
                    ("unknown".into(), Value::Ext(8, vec![3, 4])),
                ]),
            ),
        )
    }
    #[test]
    fn correction_target_reads_canonical_source_without_changing_document() -> Result<()> {
        let mut document = document()?;
        let (item, block) = manual_pair();
        document.add_manual_text(item, block)?;
        let data = field_mut(&mut blocks_mut(&mut document.page.row)?[1], "data")?;
        *field_mut(data, "text")? = "  canonical source  ".into();
        *field_mut(data, "story_generated_translation")? = "AI baseline".into();
        let row = document.page.row.clone();
        let manifest = document.manifest().clone();
        let revision = document.revision();
        let history = serde_json::to_value(document.history_status())?;
        assert_eq!(
            document.correction_target("manual", "edited displayed text")?,
            Some(CorrectionTarget {
                page_key: "page".into(),
                object_id: "manual".into(),
                block_index: 1,
                source: "  canonical source  ".into(),
                generated: Some("AI baseline".into()),
            })
        );
        assert_eq!(document.page.row, row);
        assert_eq!(document.manifest(), &manifest);
        assert_eq!(document.revision(), revision);
        assert_eq!(serde_json::to_value(document.history_status())?, history);
        Ok(())
    }
    #[test]
    fn correction_target_keeps_legacy_first_geometric_match_without_linking() -> Result<()> {
        let mut document = document()?;
        let (mut item, mut block) = manual_pair();
        let Value::Map(item_fields) = &mut item else {
            bail!("item fixture");
        };
        item_fields.push((
            "position".into(),
            tagged("tuple", Value::Array(vec![20.into(), 20.into()])),
        ));
        let data = field_mut(&mut block, "data")?;
        *field_mut(data, "object_id")? = "".into();
        *field_mut(data, "text")? = "legacy source".into();
        let Value::Map(data) = data else {
            bail!("block fixture");
        };
        data.extend([
            (
                "xyxy".into(),
                Value::Array(vec![20.into(), 20.into(), 100.into(), 70.into()]),
            ),
            ("angle".into(), 0.into()),
        ]);
        items_mut(&mut document.page.row)?.push(item);
        blocks_mut(&mut document.page.row)?.extend([block.clone(), block]);
        let row = document.page.row.clone();
        let manifest = document.manifest().clone();
        let revision = document.revision();
        let history = serde_json::to_value(document.history_status())?;
        let target = document
            .correction_target("manual", "unrelated display text")?
            .context("legacy target")?;
        assert_eq!(target.block_index, 1);
        assert_eq!(target.source, "legacy source");
        assert_eq!(target.generated, None);
        assert_eq!(document.page.row, row);
        assert_eq!(document.manifest(), &manifest);
        assert_eq!(document.revision(), revision);
        assert_eq!(serde_json::to_value(document.history_status())?, history);
        Ok(())
    }
    #[test]
    fn correction_target_distinguishes_absent_nil_and_empty_ai_baselines() -> Result<()> {
        for baseline in [None, Some(Value::Nil), Some("".into())] {
            let mut document = document()?;
            let data = field_mut(&mut blocks_mut(&mut document.page.row)?[0], "data")?;
            *field_mut(data, "object_id")? = "text".into();
            if let Some(value) = &baseline {
                let Value::Map(entries) = data else {
                    bail!("block fixture");
                };
                entries.push(("story_generated_translation".into(), value.clone()));
            }
            let target = document
                .correction_target("text", "Before")?
                .context("stable target")?;
            assert_eq!(
                target.generated.as_deref(),
                baseline.as_ref().and_then(Value::as_str)
            );
        }
        Ok(())
    }
    #[test]
    fn correction_target_returns_none_for_missing_or_orphan_selection_and_source() -> Result<()> {
        let mut document = document()?;
        assert_eq!(document.correction_target("", "Before")?, None);
        assert_eq!(document.correction_target("missing", "Before")?, None);
        let Value::Map(item_fields) = &mut items_mut(&mut document.page.row)?[0] else {
            bail!("item fixture");
        };
        item_fields.push((
            "position".into(),
            tagged("tuple", Value::Array(vec![0.into(), 0.into()])),
        ));
        assert_eq!(document.correction_target("text", "Before")?, None);
        for source in [
            None,
            Some(Value::Nil),
            Some("".into()),
            Some(" \n\t".into()),
        ] {
            let data = field_mut(&mut blocks_mut(&mut document.page.row)?[0], "data")?;
            *field_mut(data, "object_id")? = "text".into();
            let Value::Map(entries) = data else {
                bail!("block fixture");
            };
            entries.retain(|(key, _)| key.as_str() != Some("text"));
            if let Some(value) = source {
                entries.push(("text".into(), value));
            }
            assert_eq!(document.correction_target("text", "Before")?, None);
        }
        let state = field_mut(&mut document.page.row, "image_state")?;
        let Value::Map(entries) = state else {
            bail!("state fixture");
        };
        entries.retain(|(key, _)| key.as_str() != Some("blk_list"));
        assert_eq!(document.correction_target("text", "Before")?, None);
        Ok(())
    }
    #[test]
    fn correction_target_rejects_bad_or_duplicate_source_and_ai_provenance() -> Result<()> {
        for name in ["text", "story_generated_translation"] {
            for duplicate in [false, true] {
                let mut document = document()?;
                let data = field_mut(&mut blocks_mut(&mut document.page.row)?[0], "data")?;
                *field_mut(data, "object_id")? = "text".into();
                let Value::Map(entries) = data else {
                    bail!("block fixture");
                };
                entries.retain(|(key, _)| key.as_str() != Some(name));
                entries.push((
                    name.into(),
                    if duplicate { "valid".into() } else { 7.into() },
                ));
                if duplicate {
                    entries.push((name.into(), "second".into()));
                }
                let row = document.page.row.clone();
                assert!(document.correction_target("text", "Before").is_err());
                assert_eq!(document.page.row, row);
                assert_eq!(document.revision(), 0);
                assert_eq!(document.history_status().undo, 0);
            }
        }
        Ok(())
    }
    #[test]
    fn correction_target_rejects_ambiguous_stable_identity() -> Result<()> {
        let mut document = document()?;
        let data = field_mut(&mut blocks_mut(&mut document.page.row)?[0], "data")?;
        *field_mut(data, "object_id")? = "text".into();
        let block = blocks(&document.page.row)?[0].clone();
        blocks_mut(&mut document.page.row)?.push(block);
        let row = document.page.row.clone();
        assert!(document.correction_target("text", "Before").is_err());
        assert_eq!(document.page.row, row);
        assert_eq!(document.revision(), 0);
        assert_eq!(document.history_status().undo, 0);
        Ok(())
    }
    #[test]
    fn manual_insert_content_remove_undo_redo_save_reopen_preserves_orphan_and_unknown()
    -> Result<()> {
        let mut document = document()?;
        let original = document.page().row.clone();
        let (item, block) = manual_pair();
        document.add_manual_text(item, block)?;
        let inserted = document.page().row.clone();
        document.undo()?;
        assert_eq!(document.page().row, original);
        document.redo()?;
        assert_eq!(document.page().row, inserted);
        document.edit_text(
            "manual",
            &BTreeMap::from([("width".into(), json!(75)), ("bold".into(), json!(true))]),
            TextContentEdit {
                html: "<p>แก้แล้ว</p>",
                plain_text: Some("แก้แล้ว"),
                source_text: None,
                selection_outlines: Value::Array(vec![]),
            },
            None,
        )?;
        let edited = document.page().row.clone();
        assert_eq!(
            field(field(&blocks(&edited)?[1], "data")?, "translation")?.as_str(),
            Some("แก้แล้ว")
        );
        assert!(
            field(
                field(&blocks(&edited)?[1], "data")?,
                "story_generated_translation"
            )?
            .is_nil()
        );
        document.undo()?;
        assert_eq!(document.page().row, inserted);
        document.redo()?;
        assert_eq!(document.page().row, edited);
        document.remove_text("manual", None)?;
        assert_eq!(document.page().row, original);
        document.undo()?;
        assert_eq!(document.page().row, edited);
        document.redo()?;
        document.undo()?;
        let directory = tempfile::tempdir()?;
        let destination = directory.path().join("saved.mxpr");
        document.save_copy(&destination)?;
        assert_eq!(Project::open(&destination)?.page(0)?.row, edited);
        Ok(())
    }
    #[test]
    fn legacy_link_survives_rotation_content_and_remove_with_exact_undo() -> Result<()> {
        let mut document = document()?;
        let (mut item, mut block) = manual_pair();
        let Value::Map(values) = &mut item else {
            bail!("item fixture")
        };
        values.extend([
            (
                "position".into(),
                tagged("tuple", Value::Array(vec![(-20).into(), (-30).into()])),
            ),
            ("rotation".into(), (-10.3181372746173).into()),
        ]);
        let Value::Map(data) = field_mut(&mut block, "data")? else {
            bail!("block fixture")
        };
        data.extend([
            (
                "xyxy".into(),
                Value::Map(vec![
                    ("type".into(), "numpy.ndarray".into()),
                    ("dtype".into(), "int32".into()),
                    ("shape".into(), Value::Array(vec![4.into()])),
                    (
                        "data".into(),
                        Value::Binary(
                            [20i32, 20, 100, 70]
                                .iter()
                                .flat_map(|n| n.to_le_bytes())
                                .collect(),
                        ),
                    ),
                ]),
            ),
            ("angle".into(), 0.into()),
        ]);
        document.add_manual_text(item, block)?;
        *field_mut(
            field_mut(&mut blocks_mut(&mut document.page.row)?[1], "data")?,
            "object_id",
        )? = "".into();
        let temp = tempfile::tempdir()?;
        let source = temp.path().join("legacy.mxpr");
        document.save_copy(&source)?;
        let mut document = DocumentPage::open(&source, 0)?;
        let original = document.page.row.clone();
        let revision = document.revision();
        assert_eq!(document.text_region_index("manual", "ก่อน")?, Some(1));
        assert_eq!(document.text_region_index("manual", "unrelated")?, None);
        let duplicate = blocks(&document.page.row)?[1].clone();
        blocks_mut(&mut document.page.row)?.push(duplicate);
        assert_eq!(document.text_region_index("manual", "ก่อน")?, None);
        let _ = blocks_mut(&mut document.page.row)?.pop();
        assert_eq!(document.page.row, original);
        assert_eq!(document.revision(), revision);
        assert_eq!(document.history_status().undo, 0);
        document.edit_text(
            "manual",
            &BTreeMap::new(),
            TextContentEdit {
                html: "<p>ก่อน</p>",
                plain_text: None,
                source_text: Some("legacy source"),
                selection_outlines: Value::Array(vec![]),
            },
            Some("ก่อน"),
        )?;
        assert_eq!(
            field(field(&blocks(&document.page.row)?[1], "data")?, "object_id")?.as_str(),
            Some("manual")
        );
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.remove_text("manual", Some("ก่อน"))?;
        assert_eq!(items(&document.page.row)?.len(), 1);
        assert_eq!(blocks(&document.page.row)?.len(), 1);
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.edit(
            "manual",
            &BTreeMap::from([("rotation".into(), json!(8))]),
            Some("ก่อ\nน"),
        )?;
        assert_eq!(
            field(field(&blocks(&document.page.row)?[1], "data")?, "object_id")?.as_str(),
            Some("manual")
        );
        document.edit_text(
            "manual",
            &BTreeMap::new(),
            TextContentEdit {
                html: "<p>แก้แล้ว</p>",
                plain_text: Some("แก้แล้ว"),
                source_text: None,
                selection_outlines: Value::Array(vec![]),
            },
            Some("ก่อน"),
        )?;
        let edited = document.page.row.clone();
        assert_eq!(
            field(field(&blocks(&edited)?[1], "data")?, "translation")?.as_str(),
            Some("แก้แล้ว")
        );
        document.undo()?;
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.redo()?;
        document.redo()?;
        assert_eq!(document.page.row, edited);
        document.remove_text("manual", None)?;
        document.undo()?;
        assert_eq!(document.page.row, edited);
        *field_mut(
            field_mut(&mut blocks_mut(&mut document.page.row)?[1], "data")?,
            "object_id",
        )? = 42.into();
        *field_mut(&mut items_mut(&mut document.page.row)?[1], "rotation")? = 0.into();
        assert_eq!(legacy_index(&document.page.row, "manual", "แก้แล้ว")?, None);
        Ok(())
    }
    #[test]
    fn linked_content_keeps_ai_baseline_and_ambiguous_or_oversized_commands_are_atomic()
    -> Result<()> {
        let mut document = document()?;
        let (item, mut block) = manual_pair();
        document.add_manual_text(item, block.clone())?;
        let data = field_mut(&mut blocks_mut(&mut document.page.row)?[1], "data")?;
        *field_mut(data, "story_generated_translation")? = "draft".into();
        document.edit_text(
            "manual",
            &BTreeMap::new(),
            TextContentEdit {
                html: "<p>owner</p>",
                plain_text: Some("owner"),
                source_text: None,
                selection_outlines: Value::Array(vec![]),
            },
            None,
        )?;
        assert_eq!(
            field(
                field(&blocks(&document.page.row)?[1], "data")?,
                "story_generated_translation"
            )?
            .as_str(),
            Some("draft")
        );
        let row = document.page.row.clone();
        let revision = document.revision();
        assert!(
            document
                .edit_text(
                    "manual",
                    &BTreeMap::from([("width".into(), json!(-1))]),
                    TextContentEdit {
                        html: "x",
                        plain_text: Some("y"),
                        source_text: None,
                        selection_outlines: Value::Array(vec![])
                    },
                    None
                )
                .is_err()
        );
        assert_eq!(document.page.row, row);
        assert!(
            document
                .edit_text(
                    "manual",
                    &BTreeMap::new(),
                    TextContentEdit {
                        html: "x",
                        plain_text: Some("y"),
                        source_text: None,
                        selection_outlines: Value::Array(vec![Value::Binary(
                            vec![0; MAX_HISTORY_BYTES]
                        )])
                    },
                    None
                )
                .is_err()
        );
        assert_eq!(document.page.row, row);
        assert_eq!(document.revision(), revision);
        let (item, _) = manual_pair();
        assert!(document.add_manual_text(item, block.clone()).is_err());
        *field_mut(field_mut(&mut block, "data")?, "translation")? = "duplicate".into();
        blocks_mut(&mut document.page.row)?.push(block);
        let row = document.page.row.clone();
        assert!(
            document
                .edit_text(
                    "manual",
                    &BTreeMap::new(),
                    TextContentEdit {
                        html: "x",
                        plain_text: Some("y"),
                        source_text: None,
                        selection_outlines: Value::Array(vec![])
                    },
                    None
                )
                .is_err()
        );
        assert!(document.remove_text("manual", None).is_err());
        assert_eq!(document.page.row, row);
        Ok(())
    }
    #[test]
    fn paired_source_only_preserves_rendered_and_translation_then_combines_one_undo() -> Result<()>
    {
        let mut document = document()?;
        let (mut item, mut block) = manual_pair();
        let Value::Map(entries) = &mut item else {
            bail!("item fixture")
        };
        entries.push(("bold".into(), true.into()));
        let Value::Map(data) = field_mut(&mut block, "data")? else {
            bail!("block fixture")
        };
        data.iter_mut()
            .find(|(key, _)| key.as_str() == Some("translation"))
            .context("translation")?
            .1 = "different canonical translation".into();
        data.extend([
            ("texts".into(), Value::Array(vec!["old OCR line".into()])),
            ("story_previous_translation".into(), "previous".into()),
            ("manual".into(), true.into()),
        ]);
        document.add_manual_text(item, block)?;
        let original = document.page.row.clone();
        let rendered = items(&original)?.clone();
        let history = document.history_status().undo;
        document.edit_text(
            "manual",
            &BTreeMap::new(),
            TextContentEdit {
                html: "<p>ก่อน</p>",
                plain_text: None,
                source_text: Some("new source"),
                selection_outlines: Value::Array(vec![]),
            },
            None,
        )?;
        assert_eq!(items(&document.page.row)?, &rendered);
        let mut expected = original.clone();
        *field_mut(
            field_mut(&mut blocks_mut(&mut expected)?[1], "data")?,
            "text",
        )? = "new source".into();
        assert_eq!(document.page.row, expected);
        assert_eq!(document.history_status().undo, history + 1);
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.edit_text(
            "manual",
            &BTreeMap::new(),
            TextContentEdit {
                html: "<p>translation</p>",
                plain_text: Some("translation"),
                source_text: Some("source"),
                selection_outlines: Value::Array(vec![]),
            },
            None,
        )?;
        let edited = document.page.row.clone();
        assert_eq!(
            field(field(&blocks(&edited)?[1], "data")?, "text")?.as_str(),
            Some("source")
        );
        assert_eq!(
            field(field(&blocks(&edited)?[1], "data")?, "translation")?.as_str(),
            Some("translation")
        );
        assert_eq!(document.history_status().undo, history + 1);
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.redo()?;
        assert_eq!(document.page.row, edited);
        Ok(())
    }
    #[test]
    fn region_content_edits_orphan_without_render_creation_and_reject_atomically() -> Result<()> {
        let mut document = document()?;
        let original = document.page.row.clone();
        let rendered = items(&original)?.clone();
        document.edit_region_text(0, "ocr-only", Some("source"), Some("translation"))?;
        let edited = document.page.row.clone();
        assert_eq!(items(&edited)?, &rendered);
        assert_eq!(blocks(&edited)?.len(), 1);
        assert_eq!(document.history_status().undo, 1);
        document.edit_region_text(0, "ocr-only", Some("source"), Some("translation"))?;
        assert_eq!(document.history_status().undo, 1);
        document.undo()?;
        assert_eq!(document.page.row, original);
        let revision = document.revision();
        let bytes = document.history_status().bytes;
        document.edit_region_text(0, "ocr-only", Some("unrendered source"), None)?;
        assert_eq!(document.page.row, original);
        assert_eq!(document.revision(), revision);
        assert_eq!(document.history_status().redo, 1);
        let oversized = "x".repeat(MAX_HISTORY_BYTES);
        for (index, identity, source) in [
            (9, "ocr-only", "x"),
            (0, "wrong", "x"),
            (0, "ocr-only", oversized.as_str()),
        ] {
            assert!(
                document
                    .edit_region_text(index, identity, Some(source), None)
                    .is_err()
            );
            assert_eq!(document.page.row, original);
            assert_eq!(document.revision(), revision);
            assert_eq!(document.history_status().bytes, bytes);
            assert_eq!(document.history_status().redo, 1);
        }
        document.redo()?;
        assert_eq!(document.page.row, edited);
        let Value::Map(data) = field_mut(&mut blocks_mut(&mut document.page.row)?[0], "data")?
        else {
            bail!("fixture")
        };
        data.push(("translation".into(), "duplicate".into()));
        let invalid = document.page.row.clone();
        assert!(
            document
                .edit_region_text(0, "ocr-only", Some("x"), Some("y"))
                .is_err()
        );
        assert_eq!(document.page.row, invalid);
        let good = blocks(&edited)?[0].clone();
        let mut unknown_tag = good.clone();
        *field_mut(&mut unknown_tag, "type")? = "future-region".into();
        let mut bad_data = good.clone();
        *field_mut(&mut bad_data, "data")? = Value::Nil;
        let mut duplicate_id = good.clone();
        let Value::Map(data) = field_mut(&mut duplicate_id, "data")? else {
            bail!("fixture")
        };
        data.push(("object_id".into(), "ocr-only".into()));
        for bad in [unknown_tag, bad_data, duplicate_id] {
            blocks_mut(&mut document.page.row)?[0] = bad;
            let invalid = document.page.row.clone();
            let revision = document.revision();
            let history = document.history_status().bytes;
            assert!(
                document
                    .edit_region_text(0, "ocr-only", Some("x"), None)
                    .is_err()
            );
            assert_eq!(document.page.row, invalid);
            assert_eq!(document.revision(), revision);
            assert_eq!(document.history_status().bytes, history);
        }
        Ok(())
    }
    fn offline_translation(
        request: &TranslationRequest,
        drafts: &[(&str, &str)],
    ) -> Result<TranslationResult> {
        let content = json!({"translations": drafts.iter().map(|(id, text)| json!({"block_id":id,"text":text})).collect::<Vec<_>>()}).to_string();
        Ok(moxzk_translation_spike::decode_response(
            request,
            &json!({"done":true,"message":{"content":content}}).to_string(),
        )?)
    }
    #[test]
    fn canonical_translation_preserves_manual_legacy_and_rendered_data_with_one_undo() -> Result<()>
    {
        let mut document = document()?;
        let mut ai = new_text_block("ocr-only", [0, 0, 10, 10], "Japanese", "Thai")?;
        let data = field_mut(&mut ai, "data")?;
        *field_mut(data, "text")? = "second source".into();
        *field_mut(data, "translation")? = "old draft".into();
        *field_mut(data, "story_generated_translation")? = "old draft".into();
        *field_mut(data, "story_previous_translation")? = "older draft".into();
        let (_, legacy) = manual_pair();
        let mut manual = legacy.clone();
        *field_mut(field_mut(&mut manual, "data")?, "text")? = "manual source".into();
        *field_mut(
            field_mut(&mut manual, "data")?,
            "story_generated_translation",
        )? = "AI baseline".into();
        blocks_mut(&mut document.page.row)?.extend([ai, legacy, manual]);
        let original = document.page.row.clone();
        let request = document.translation_request("Japanese", "Thai")?;
        assert_eq!(request.page_id, document.page.key);
        assert_eq!(request.revision, document.revision());
        assert_eq!(
            request
                .blocks
                .iter()
                .map(|block| block.block_id.as_str())
                .collect::<Vec<_>>(),
            ["block-0", "block-1", "block-2", "block-3"]
        );
        assert_eq!(document.page.row, original);
        let result = offline_translation(&request, &[("block-0", "หนึ่ง"), ("block-1", "สอง")])?;
        assert_eq!(
            document.apply_translation(&result, &AtomicBool::new(false))?,
            2
        );
        let applied = document.page.row.clone();
        let mut expected = original.clone();
        for (index, text) in [(0, "หนึ่ง"), (1, "สอง")] {
            let Value::Map(data) = field_mut(&mut blocks_mut(&mut expected)?[index], "data")?
            else {
                bail!("fixture")
            };
            for name in ["translation", "story_generated_translation"] {
                if let Some((_, value)) =
                    data.iter_mut().find(|(key, _)| key.as_str() == Some(name))
                {
                    *value = text.into();
                } else {
                    data.push((name.into(), text.into()));
                }
            }
        }
        assert_eq!(applied, expected);
        assert_eq!(document.history_status().undo, 1);
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.redo()?;
        assert_eq!(document.page.row, applied);
        Ok(())
    }
    #[test]
    fn translation_stale_source_provenance_revision_cancel_and_budget_are_atomic() -> Result<()> {
        let mut document = document()?;
        let request = document.translation_request("Japanese", "Thai")?;
        let result = offline_translation(&request, &[("block-0", "translated")])?;
        let original = document.page.row.clone();
        for (name, value) in [
            ("text", "changed source"),
            ("story_generated_translation", "new baseline"),
        ] {
            document.page.row = original.clone();
            let Value::Map(data) = field_mut(&mut blocks_mut(&mut document.page.row)?[0], "data")?
            else {
                bail!("fixture")
            };
            if let Some((_, stored)) = data.iter_mut().find(|(key, _)| key.as_str() == Some(name)) {
                *stored = value.into();
            } else {
                data.push((name.into(), value.into()));
            }
            let stale = document.page.row.clone();
            assert!(
                document
                    .apply_translation(&result, &AtomicBool::new(false))
                    .is_err()
            );
            assert_eq!(document.page.row, stale);
            assert_eq!(document.history_status().undo, 0);
            assert_eq!(document.revision(), 0);
        }
        document.page.row = original.clone();
        assert!(
            document
                .apply_translation(&result, &AtomicBool::new(true))
                .is_err()
        );
        assert_eq!(document.page.row, original);
        let huge = "x".repeat(MAX_HISTORY_BYTES);
        let oversized = offline_translation(&request, &[("block-0", huge.as_str())])?;
        assert!(
            document
                .apply_translation(&oversized, &AtomicBool::new(false))
                .is_err()
        );
        assert_eq!(document.page.row, original);
        assert_eq!(document.history_status().undo, 0);
        assert_eq!(document.revision(), 0);
        document.edit_region_text(0, "ocr-only", Some("changed"), None)?;
        let edited = document.page.row.clone();
        assert!(
            document
                .apply_translation(&result, &AtomicBool::new(false))
                .is_err()
        );
        assert_eq!(document.page.row, edited);
        document.undo()?;
        assert_eq!(document.page.row, original);
        assert!(
            document
                .apply_translation(&result, &AtomicBool::new(false))
                .is_err()
        );
        assert_eq!(document.history_status().redo, 1);
        let fresh = document.translation_request("Japanese", "Thai")?;
        let no_op = offline_translation(&fresh, &[("block-0", "unrendered source")])?;
        // A draft baseline must first exist before the identical draft becomes a no-op.
        document.apply_translation(&no_op, &AtomicBool::new(false))?;
        document.edit_region_text(0, "ocr-only", Some("temporary"), None)?;
        document.undo()?;
        let fresh = document.translation_request("Japanese", "Thai")?;
        let no_op = offline_translation(&fresh, &[("block-0", "unrendered source")])?;
        let revision = document.revision();
        let bytes = document.history_status().bytes;
        assert_eq!(
            document.apply_translation(&no_op, &AtomicBool::new(false))?,
            0
        );
        assert_eq!(document.revision(), revision);
        assert_eq!(document.history_status().bytes, bytes);
        assert_eq!(document.history_status().redo, 1);
        Ok(())
    }
    #[test]
    fn translation_snapshot_rejects_malformed_fields_without_mutation() -> Result<()> {
        let mut document = document()?;
        let request = document.translation_request("Japanese", "Thai")?;
        let result = offline_translation(&request, &[("block-0", "translated")])?;
        let original = blocks(&document.page.row)?[0].clone();
        for name in [
            "object_id",
            "text",
            "translation",
            "story_generated_translation",
        ] {
            let mut bad = original.clone();
            let Value::Map(data) = field_mut(&mut bad, "data")? else {
                bail!("fixture")
            };
            if !data.iter().any(|(key, _)| key.as_str() == Some(name)) {
                data.push((name.into(), Value::Nil));
            }
            data.push((name.into(), Value::Nil));
            blocks_mut(&mut document.page.row)?[0] = bad;
            let before = document.page.row.clone();
            assert!(document.translation_request("Japanese", "Thai").is_err());
            assert!(
                document
                    .apply_translation(&result, &AtomicBool::new(false))
                    .is_err()
            );
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().undo, 0);
            assert_eq!(document.page.row, before);
        }
        for name in ["text", "translation", "story_generated_translation"] {
            let mut bad = original.clone();
            let Value::Map(data) = field_mut(&mut bad, "data")? else {
                bail!("fixture")
            };
            if let Some((_, value)) = data.iter_mut().find(|(key, _)| key.as_str() == Some(name)) {
                *value = false.into();
            } else {
                data.push((name.into(), false.into()));
            }
            blocks_mut(&mut document.page.row)?[0] = bad;
            let before = document.page.row.clone();
            assert!(document.translation_request("Japanese", "Thai").is_err());
            assert!(
                document
                    .apply_translation(&result, &AtomicBool::new(false))
                    .is_err()
            );
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().undo, 0);
            assert_eq!(document.page.row, before);
        }
        let mut duplicate_tag = original.clone();
        let Value::Map(envelope) = &mut duplicate_tag else {
            bail!("fixture")
        };
        envelope.push(("type".into(), "textblock".into()));
        for bad in [
            duplicate_tag,
            tagged("future", Value::Map(vec![])),
            tagged("textblock", Value::Nil),
        ] {
            blocks_mut(&mut document.page.row)?[0] = bad;
            let before = document.page.row.clone();
            assert!(document.translation_request("Japanese", "Thai").is_err());
            assert!(
                document
                    .apply_translation(&result, &AtomicBool::new(false))
                    .is_err()
            );
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().undo, 0);
            assert_eq!(document.page.row, before);
        }
        blocks_mut(&mut document.page.row)?[0] = tagged(
            "textblock",
            Value::Map(vec![
                ("text".into(), Value::Nil),
                ("translation".into(), Value::Nil),
            ]),
        );
        let before = document.page.row.clone();
        let request = document.translation_request("Japanese", "Thai")?;
        assert_eq!(request.blocks[0].source, "");
        assert_eq!(request.blocks[0].translation, "");
        assert_eq!(request.blocks[0].story_generated_translation, None);
        assert_eq!(document.page.row, before);
        assert_eq!(document.revision(), 0);
        assert_eq!(document.history_status().undo, 0);
        Ok(())
    }
    fn lettering_fixture() -> Result<DocumentPage> {
        let mut document = document()?;
        *field_mut(
            field_mut(&mut blocks_mut(&mut document.page.row)?[0], "data")?,
            "object_id",
        )? = "text".into();
        let mut block = new_text_block("second", [20, 30, 40, 50], "Japanese", "Thai")?;
        *field_mut(field_mut(&mut block, "data")?, "text")? = "second source".into();
        *field_mut(field_mut(&mut block, "data")?, "object_id")? = "".into();
        blocks_mut(&mut document.page.row)?.push(block);
        let mut item = items(&document.page.row)?[0].clone();
        *field_mut(&mut item, "object_id")? = "second".into();
        let Value::Map(data) = &mut item else {
            bail!("fixture")
        };
        data.extend([
            ("width".into(), 123.into()),
            ("bold".into(), true.into()),
            (
                "position".into(),
                tagged("tuple", Value::Array(vec![20.into(), 30.into()])),
            ),
            ("rotation".into(), 0.into()),
        ]);
        items_mut(&mut document.page.row)?.push(item);
        Ok(document)
    }
    fn lettering(id: &str, block_index: usize, text: &str) -> TranslationTextEdit {
        TranslationTextEdit {
            id: id.into(),
            block_index,
            previous_plain_text: "Before".into(),
            html: format!("<p>{text}</p>"),
            selection_outlines: Value::Array(vec![Value::Array(vec![
                1.into(),
                2.into(),
                3.into(),
                4.into(),
            ])]),
            layout_overflow: true,
        }
    }
    #[test]
    fn translation_and_two_rendered_items_share_exact_atomic_undo_redo() -> Result<()> {
        let mut document = lettering_fixture()?;
        let original = document.page.row.clone();
        let request = document.translation_request("Japanese", "Thai")?;
        let result = offline_translation(&request, &[("block-0", "หนึ่ง"), ("block-1", "สอง")])?;
        assert_eq!(
            document.apply_translation_with_text(
                &result,
                vec![lettering("text", 0, "หนึ่ง"), lettering("second", 1, "สอง")],
                &AtomicBool::new(false)
            )?,
            2
        );
        let applied = document.page.row.clone();
        let mut expected = original.clone();
        for (index, text) in [(0, "หนึ่ง"), (1, "สอง")] {
            let Value::Map(data) = field_mut(&mut blocks_mut(&mut expected)?[index], "data")?
            else {
                bail!("fixture")
            };
            for name in ["translation", "story_generated_translation"] {
                if let Some((_, value)) =
                    data.iter_mut().find(|(key, _)| key.as_str() == Some(name))
                {
                    *value = text.into();
                } else {
                    data.push((name.into(), text.into()));
                }
            }
            let Value::Map(item) = &mut items_mut(&mut expected)?[index] else {
                bail!("fixture")
            };
            item.iter_mut()
                .find(|(key, _)| key.as_str() == Some("text"))
                .context("text")?
                .1 = format!("<p>{text}</p>").into();
            item.push((
                "selection_outlines".into(),
                lettering("", 0, "").selection_outlines,
            ));
            item.push(("layout_overflow".into(), true.into()));
        }
        assert_eq!(applied, expected);
        assert_eq!(document.history_status().undo, 1);
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.redo()?;
        assert_eq!(document.page.row, applied);
        Ok(())
    }
    #[test]
    fn invalid_later_lettering_or_budget_preserves_all_canonical_and_rendered_data() -> Result<()> {
        let mut document = lettering_fixture()?;
        let original = document.page.row.clone();
        let request = document.translation_request("Japanese", "Thai")?;
        let result = offline_translation(&request, &[("block-0", "หนึ่ง"), ("block-1", "สอง")])?;
        let mut huge = lettering("second", 1, "สอง");
        huge.selection_outlines = Value::Array(vec![Value::Binary(vec![0; MAX_HISTORY_BYTES])]);
        let mut oversized_html = lettering("second", 1, "สอง");
        oversized_html.html = "x".repeat(MAX_HISTORY_BYTES + 1);
        let mut invalid_outlines = lettering("second", 1, "สอง");
        invalid_outlines.selection_outlines = Value::Nil;
        for bad in [
            lettering("missing", 1, "สอง"),
            lettering("second", 0, "สอง"),
            lettering("second", 99, "สอง"),
            lettering("text", 0, "หนึ่ง"),
            huge,
            oversized_html,
            invalid_outlines,
        ] {
            assert!(
                document
                    .apply_translation_with_text(
                        &result,
                        vec![lettering("text", 0, "หนึ่ง"), bad],
                        &AtomicBool::new(false)
                    )
                    .is_err()
            );
            assert_eq!(document.page.row, original);
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().undo, 0);
        }
        let Value::Map(item) = &mut items_mut(&mut document.page.row)?[1] else {
            bail!("fixture")
        };
        item.extend([
            ("selection_outlines".into(), Value::Array(vec![])),
            ("selection_outlines".into(), Value::Array(vec![])),
        ]);
        let duplicate = document.page.row.clone();
        assert!(
            document
                .apply_translation_with_text(
                    &result,
                    vec![lettering("text", 0, "หนึ่ง"), lettering("second", 1, "สอง")],
                    &AtomicBool::new(false)
                )
                .is_err()
        );
        assert_eq!(document.page.row, duplicate);
        assert_eq!(document.revision(), 0);
        assert_eq!(document.history_status().undo, 0);
        document.page.row = original;
        // A manual-protected later block cannot receive lettering even if another draft changes.
        *field_mut(
            field_mut(&mut blocks_mut(&mut document.page.row)?[1], "data")?,
            "translation",
        )? = "owner text".into();
        let manual = document.page.row.clone();
        let request = document.translation_request("Japanese", "Thai")?;
        let result = offline_translation(&request, &[("block-0", "หนึ่ง")])?;
        assert!(
            document
                .apply_translation_with_text(
                    &result,
                    vec![
                        lettering("text", 0, "หนึ่ง"),
                        lettering("second", 1, "owner text")
                    ],
                    &AtomicBool::new(false)
                )
                .is_err()
        );
        assert_eq!(document.page.row, manual);
        assert_eq!(document.revision(), 0);
        assert_eq!(document.history_status().undo, 0);
        Ok(())
    }
    #[test]
    fn page_snapshot_reads_unsaved_current_and_other_pages_without_navigation() -> Result<()> {
        let mut document = document()?;
        let stored = document.page.row.clone();
        document.edit_region_text(0, "ocr-only", Some("unsaved"), None)?;
        let dirty = document.page_snapshot(0)?;
        assert_eq!(document.page_snapshot(0)?.row, dirty.row);
        let mut other = document.page_snapshot(0)?;
        other.key = "other".into();
        document.page_keys.push(other.key.clone());
        let dirty_snapshot = document.page_snapshot(0)?;
        document.snapshots.insert(dirty.key.clone(), dirty_snapshot);
        document.page = other;
        document.ordinal = 1;
        let revision = document.revision();
        let history = document.history_status().bytes;
        assert_eq!(document.page_snapshot(0)?.row, dirty.row);
        assert_eq!(document.page_snapshot(1)?.key, "other");
        assert!(document.page_snapshot(2).is_err());
        assert_eq!(document.ordinal(), 1);
        assert_eq!(document.revision(), revision);
        assert_eq!(document.history_status().bytes, history);
        document.snapshots.remove(&dirty.key);
        assert_eq!(document.page_snapshot(0)?.row, stored);
        Ok(())
    }
    fn language_document() -> Result<DocumentPage> {
        let document = document()?;
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("languages.mxpr");
        document.save_copy(&path)?;
        let connection = rusqlite::Connection::open(&path)?;
        let mut manifest = document.project.manifest().clone();
        *field_mut(&mut manifest, "original_image_files")? =
            Value::Array(vec!["page".into(), "other".into()]);
        let mut bytes = Vec::new();
        rmpv::encode::write_value(&mut bytes, &manifest)?;
        connection.execute("UPDATE project_manifest SET manifest_blob=?1", [bytes])?;
        connection.execute(
            "INSERT INTO page_state SELECT 'other',row_blob FROM page_state WHERE page_path='page'",
            [],
        )?;
        drop(connection);
        DocumentPage::open(&path, 0)
    }
    fn search_edit(ordinal: usize) -> SearchTextEdit {
        SearchTextEdit {
            ordinal,
            block_index: 0,
            expected_object_id: "ocr-only".into(),
            expected_source: "unrendered source".into(),
            expected_translation: String::new(),
            source: Some("replaced source".into()),
            translation: None,
            rendered: None,
        }
    }
    #[test]
    fn search_two_pages_share_one_undo_and_save_preserves_unknowns() -> Result<()> {
        let mut document = language_document()?;
        let original = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        document.navigate(1)?;
        let revision = document.revision();
        assert_eq!(
            document.apply_search_edits(vec![search_edit(0), search_edit(1)])?,
            2
        );
        assert_eq!(document.ordinal(), 1);
        assert_eq!(document.history_status().undo, 1);
        assert_eq!(document.history_status().dirty_pages, 2);
        assert_eq!(document.revision(), revision + 1);
        let edited = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        for (ordinal, mut expected) in original.clone().into_iter().enumerate() {
            *field_mut(
                field_mut(&mut blocks_mut(&mut expected)?[0], "data")?,
                "text",
            )? = "replaced source".into();
            assert_eq!(edited[ordinal], expected);
        }
        document.undo()?;
        assert_eq!(
            [
                document.page_snapshot(0)?.row,
                document.page_snapshot(1)?.row
            ],
            original
        );
        document.redo()?;
        assert_eq!(
            [
                document.page_snapshot(0)?.row,
                document.page_snapshot(1)?.row
            ],
            edited
        );
        let directory = tempfile::tempdir()?;
        let saved = directory.path().join("search.mxpr");
        document.save_copy(&saved)?;
        let reopened = DocumentPage::open(&saved, 0)?;
        assert_eq!(
            [
                reopened.page_snapshot(0)?.row,
                reopened.page_snapshot(1)?.row
            ],
            edited
        );
        Ok(())
    }
    #[test]
    fn story_metadata_undo_save_and_mixed_page_history_preserve_unknowns() -> Result<()> {
        let mut document = language_document()?;
        let original = document.manifest().clone();
        let pages = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        let context = StoryContext {
            rules: "Use concise Thai.".into(),
            glossary: "Sakura -> ซากุระ # character".into(),
            notes: "A and B are friends in chapter 1.".into(),
        };
        document.edit_story_context(&context)?;
        assert_eq!(document.story_context()?, context);
        assert_eq!(document.project().manifest(), &original);
        assert_eq!(document.history_status().undo, 1);
        assert_eq!(document.history_status().dirty_pages, 0);
        document.navigate(1)?;
        document.undo()?;
        assert_eq!(document.ordinal(), 1);
        assert_eq!(document.manifest(), &original);
        assert!(document.manifest_override.is_none());
        let revision = document.revision();
        let unchanged = document.story_context()?;
        document.edit_story_context(&unchanged)?;
        assert_eq!(document.revision(), revision);
        assert_eq!(document.history_status().redo, 1);
        document.redo()?;
        document.edit_region_text(0, "ocr-only", Some("unsaved source"), None)?;
        document.undo()?;
        assert_eq!(document.page_snapshot(1)?.row, pages[1]);
        document.undo()?;
        assert_eq!(document.manifest(), &original);
        document.redo()?;
        document.redo()?;
        let directory = tempfile::tempdir()?;
        let output = directory.path().join("story.mxpr");
        document.save_copy(&output)?;
        let reopened = DocumentPage::open(&output, 0)?;
        assert_eq!(reopened.story_context()?, context);
        assert_eq!(reopened.page_snapshot(0)?.row, pages[0]);
        assert_eq!(
            reopened.page_snapshot(1)?.row,
            document.page_snapshot(1)?.row
        );
        let mut expected = original.as_map().context("manifest")?.clone();
        expected.extend([
            ("llm_extra_context".into(), context.rules.into()),
            ("project_glossary".into(), context.glossary.into()),
            ("project_memory".into(), context.notes.into()),
        ]);
        assert_eq!(reopened.manifest(), &Value::Map(expected));
        Ok(())
    }
    fn rebuilt_story() -> moxzk_translation_spike::story::StoryRebuildResult {
        use moxzk_translation_spike::context::{
            ContextBlock, ContextPage, StoryFact, StoryRecord, source_digest, story_memory,
        };
        let pages: Vec<_> = ["page", "other"]
            .into_iter()
            .map(|key| ContextPage {
                page_id: key.into(),
                blocks: vec![ContextBlock {
                    source: "unrendered source".into(),
                    translation: "untrusted translation".into(),
                    text_class: String::new(),
                }],
                story_facts: Some(StoryRecord {
                    version: 1,
                    digest: source_digest("unrendered source"),
                    facts: vec![StoryFact {
                        statement: "Synthetic scene".into(),
                        quote: "unrendered source".into(),
                    }],
                    scene: "Synthetic scene".into(),
                    uncertain: vec!["Unknown speaker".into()],
                }),
            })
            .collect();
        moxzk_translation_spike::story::StoryRebuildResult {
            memory: story_memory(&pages),
            records: pages
                .into_iter()
                .filter_map(|page| page.story_facts.map(|record| (page.page_id, record)))
                .collect(),
        }
    }
    #[test]
    fn checkpoint_merges_subset_and_preserves_records_unknown_fields_and_saved_undo() -> Result<()>
    {
        let mut document = language_document()?;
        let result = rebuilt_story();
        document.apply_story_rebuild(&result)?;
        let state = field_mut(&mut document.page.row, "image_state")?;
        let Value::Map(fields) = field_mut(state, "story_facts")? else {
            bail!("record")
        };
        fields.push(("future_field".into(), Value::Ext(4, vec![1, 2, 3])));
        let original = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        let manifest = document.manifest().clone();
        let mut checkpoint = vec![result.records[0].clone()];
        checkpoint[0].1.scene = "New scene".into();
        assert_eq!(document.apply_story_checkpoint(&checkpoint)?, 1);
        assert_eq!(document.page_snapshot(1)?.row, original[1]);
        let mut expected = original[0].clone();
        *field_mut(
            field_mut(field_mut(&mut expected, "image_state")?, "story_facts")?,
            "scene",
        )? = "New scene".into();
        assert_eq!(document.page_snapshot(0)?.row, expected);
        assert!(
            document
                .automatic_story_memory()?
                .contains("[Page 2] Synthetic scene")
        );
        let revision = document.revision();
        document.apply_story_checkpoint(&checkpoint)?;
        assert_eq!(document.revision(), revision);
        document.navigate(1)?;
        document.undo()?;
        assert_eq!(document.ordinal(), 1);
        assert_eq!(document.manifest(), &manifest);
        assert_eq!(document.page_snapshot(0)?.row, original[0]);
        document.redo()?;
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("checkpoint.mxpr");
        document.save_copy(&path)?;
        let reopened = DocumentPage::open(&path, 0)?;
        assert_eq!(reopened.page_snapshot(0)?.row, expected);
        assert_eq!(reopened.page_snapshot(1)?.row, original[1]);
        assert_eq!(reopened.manifest(), document.manifest());
        Ok(())
    }
    #[test]
    fn checkpoint_invalid_later_record_rejects_entire_command_without_history() -> Result<()> {
        let mut document = language_document()?;
        let original = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        let manifest = document.manifest().clone();
        for case in 0..7 {
            let mut records = rebuilt_story().records;
            match case {
                0 => records[1].0 = "unknown".into(),
                1 => records[1].0 = records[0].0.clone(),
                2 => records[1].1.digest = "stale".into(),
                3 => records[1].1.facts[0].quote = "unsupported".into(),
                4 => records.clear(),
                5 => records[1].1.version = 2,
                _ => records[1].1.scene = "x".repeat(1001),
            }
            assert!(
                document.apply_story_checkpoint(&records).is_err(),
                "case {case}"
            );
            assert_eq!(document.page_snapshot(0)?.row, original[0]);
            assert_eq!(document.page_snapshot(1)?.row, original[1]);
            assert_eq!(document.manifest(), &manifest);
            assert_eq!(document.history_status().undo, 0);
            assert_eq!(document.revision(), 0);
        }
        Ok(())
    }
    #[test]
    fn checkpoint_empty_facts_marks_source_processed_and_excludes_stale_untouched_record()
    -> Result<()> {
        let mut document = language_document()?;
        let mut result = rebuilt_story();
        document.apply_story_rebuild(&result)?;
        let mut other = document.page_snapshot(1)?;
        *field_mut(
            field_mut(field_mut(&mut other.row, "image_state")?, "story_facts")?,
            "digest",
        )? = "stale".into();
        let untouched = other.row.clone();
        document.snapshots.insert(other.key.clone(), other);
        result.records[0].1.facts.clear();
        result.records[0].1.scene.clear();
        result.records[0].1.uncertain.clear();
        document.apply_story_checkpoint(&result.records[..1])?;
        assert_eq!(document.automatic_story_memory()?, "");
        assert_eq!(
            field(document.manifest(), "summarized_story_pages")?,
            &Value::Array(vec!["page".into()])
        );
        assert_eq!(document.page_snapshot(1)?.row, untouched);
        Ok(())
    }
    #[test]
    fn checkpoint_malformed_current_untouched_record_and_duplicate_fields_are_atomic() -> Result<()>
    {
        for duplicate in [false, true] {
            let mut document = language_document()?;
            let records = rebuilt_story().records;
            document.apply_story_checkpoint(&records[1..])?;
            let mut other = document.page_snapshot(1)?;
            let record = field_mut(field_mut(&mut other.row, "image_state")?, "story_facts")?;
            if duplicate {
                let Value::Map(fields) = record else {
                    bail!("record")
                };
                fields.push(("digest".into(), "duplicate".into()));
            } else {
                *field_mut(record, "facts")? = true.into();
            }
            let untouched = other.row.clone();
            document.snapshots.insert(other.key.clone(), other);
            let manifest = document.manifest().clone();
            let current = document.page_snapshot(0)?.row;
            let revision = document.revision();
            assert!(document.apply_story_checkpoint(&records[..1]).is_err());
            assert_eq!(document.page_snapshot(0)?.row, current);
            assert_eq!(document.page_snapshot(1)?.row, untouched);
            assert_eq!(document.manifest(), &manifest);
            assert_eq!(document.revision(), revision);
        }
        Ok(())
    }
    #[test]
    fn automatic_memory_toggle_is_strict_undoable_and_preserves_explicit_false() -> Result<()> {
        let mut document = language_document()?;
        assert!(!document.auto_story_memory_enabled()?);
        document.edit_auto_story_memory_enabled(false)?;
        assert_eq!(document.history_status().undo, 0);
        let original = document.manifest().clone();
        document.edit_auto_story_memory_enabled(true)?;
        document.navigate(1)?;
        document.undo()?;
        assert_eq!(document.ordinal(), 1);
        assert_eq!(document.manifest(), &original);
        document.redo()?;
        document.edit_auto_story_memory_enabled(false)?;
        let revision = document.revision();
        document.edit_auto_story_memory_enabled(false)?;
        assert_eq!(document.revision(), revision);
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("memory-off.mxpr");
        document.save_copy(&path)?;
        let reopened = DocumentPage::open(&path, 0)?;
        assert!(!reopened.auto_story_memory_enabled()?);
        assert_eq!(
            field(reopened.manifest(), "auto_story_memory_enabled")?,
            &Value::Boolean(false)
        );
        Ok(())
    }
    #[test]
    fn automatic_memory_toggle_rejects_non_boolean_and_duplicate_metadata() -> Result<()> {
        let mut document = language_document()?;
        let original = document.manifest().clone();
        for values in [
            vec![Value::Nil],
            vec![false.into()],
            vec![1.into()],
            vec!["false".into()],
            vec![true.into(), false.into()],
        ] {
            let mut manifest = original.clone();
            let Value::Map(entries) = &mut manifest else {
                bail!("manifest")
            };
            entries.extend(
                values
                    .iter()
                    .cloned()
                    .map(|value| ("auto_story_memory_enabled".into(), value)),
            );
            document.manifest_override = Some(manifest.clone());
            if values.len() == 1 && (values[0].is_nil() || values[0].as_bool() == Some(false)) {
                assert!(!document.auto_story_memory_enabled()?);
                document.edit_auto_story_memory_enabled(false)?;
            } else {
                assert!(document.auto_story_memory_enabled().is_err());
                assert!(document.edit_auto_story_memory_enabled(true).is_err());
            }
            assert_eq!(document.manifest(), &manifest);
            assert_eq!(document.history_status().undo, 0);
        }
        Ok(())
    }
    #[test]
    fn rebuilt_story_two_page_command_preserves_data_and_saved_undo_without_navigation()
    -> Result<()> {
        let mut document = language_document()?;
        let original = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        let manifest = document.manifest().clone();
        let result = rebuilt_story();
        // Incoming order cannot change persisted project order or memory page numbers.
        let mut shuffled = rebuilt_story();
        shuffled.records.reverse();
        assert_eq!(document.apply_story_rebuild(&shuffled)?, 2);
        assert_eq!(document.automatic_story_memory()?, result.memory);
        assert_eq!(
            field(document.manifest(), "summarized_story_pages")?,
            &Value::Array(vec!["page".into(), "other".into()])
        );
        let edited = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        for (ordinal, mut expected) in original.clone().into_iter().enumerate() {
            let Value::Map(entries) = field_mut(&mut expected, "image_state")? else {
                bail!("state");
            };
            entries.push((
                "story_facts".into(),
                story_record_value(&result.records[ordinal].1),
            ));
            assert_eq!(edited[ordinal], expected);
        }
        assert_eq!(document.history_status().undo, 1);
        let revision = document.revision();
        document.apply_story_rebuild(&result)?;
        assert_eq!(document.revision(), revision);
        document.navigate(1)?;
        document.undo()?;
        assert_eq!(document.ordinal(), 1);
        assert_eq!(document.manifest(), &manifest);
        assert_eq!(
            [
                document.page_snapshot(0)?.row,
                document.page_snapshot(1)?.row
            ],
            original
        );
        let directory = tempfile::tempdir()?;
        let undone = directory.path().join("story-undone.mxpr");
        document.save_copy(&undone)?;
        let reopened = DocumentPage::open(&undone, 0)?;
        assert_eq!(reopened.manifest(), &manifest);
        assert_eq!(
            [
                reopened.page_snapshot(0)?.row,
                reopened.page_snapshot(1)?.row
            ],
            original
        );
        document.redo()?;
        assert_eq!(document.ordinal(), 1);
        let saved = directory.path().join("story-rebuilt.mxpr");
        document.save_copy(&saved)?;
        let reopened = DocumentPage::open(&saved, 0)?;
        assert_eq!(reopened.automatic_story_memory()?, result.memory);
        assert_eq!(
            [
                reopened.page_snapshot(0)?.row,
                reopened.page_snapshot(1)?.row
            ],
            edited
        );
        assert_eq!(reopened.manifest(), document.manifest());
        Ok(())
    }
    #[test]
    fn clear_story_removes_all_records_and_undo_restores_nil_absent_unknown_and_field_order()
    -> Result<()> {
        let mut document = language_document()?;
        let Value::Map(entries) = field_mut(&mut document.page.row, "image_state")? else {
            bail!("state");
        };
        entries.insert(0, ("story_facts".into(), Value::Nil));
        let mut other = document.page_snapshot(1)?;
        let Value::Map(entries) = field_mut(&mut other.row, "image_state")? else {
            bail!("state");
        };
        entries.insert(1, ("story_facts".into(), Value::Ext(9, vec![8, 7])));
        document.snapshots.insert(other.key.clone(), other);
        let mut manifest = document.manifest().clone();
        let Value::Map(entries) = &mut manifest else {
            bail!("manifest");
        };
        entries.extend([
            ("auto_story_memory".into(), Value::Nil),
            ("auto_story_memory_enabled".into(), true.into()),
            ("owner_unknown".into(), Value::Ext(8, vec![3, 2, 1])),
        ]);
        document.manifest_override = Some(manifest.clone());
        let original = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        assert_eq!(document.clear_story_memory()?, 2);
        assert_eq!(document.automatic_story_memory()?, "");
        assert_eq!(
            field(document.manifest(), "auto_story_memory_enabled")?.as_bool(),
            Some(true)
        );
        assert_eq!(
            field(document.manifest(), "summarized_story_pages")?,
            &Value::Array(Vec::new())
        );
        for (ordinal, mut expected) in original.clone().into_iter().enumerate() {
            let Value::Map(entries) = field_mut(&mut expected, "image_state")? else {
                bail!("state");
            };
            entries.retain(|(key, _)| key.as_str() != Some("story_facts"));
            assert_eq!(document.page_snapshot(ordinal)?.row, expected);
        }
        document.navigate(1)?;
        document.undo()?;
        assert_eq!(document.ordinal(), 1);
        assert_eq!(document.manifest(), &manifest);
        assert_eq!(
            [
                document.page_snapshot(0)?.row,
                document.page_snapshot(1)?.row
            ],
            original
        );
        document.redo()?;
        let revision = document.revision();
        assert_eq!(document.clear_story_memory()?, 0);
        assert_eq!(document.revision(), revision);
        document.undo()?;
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("clear-undone.mxpr");
        document.save_copy(&path)?;
        let reopened = DocumentPage::open(&path, 0)?;
        assert_eq!(reopened.manifest(), &manifest);
        assert_eq!(
            [
                reopened.page_snapshot(0)?.row,
                reopened.page_snapshot(1)?.row
            ],
            original
        );
        Ok(())
    }
    #[test]
    fn story_rebuild_invalid_later_evidence_stale_sources_and_history_budget_are_atomic()
    -> Result<()> {
        let mut document = language_document()?;
        let original = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        let manifest = document.manifest().clone();
        for case in 0..9 {
            let mut result = rebuilt_story();
            match case {
                0 => result.records[1].0 = "unknown".into(),
                1 => result.records[1].0 = result.records[0].0.clone(),
                2 => result.records[1].1.version = 2,
                3 => result.records[1].1.digest = "stale".into(),
                4 => result.records[1].1.facts[0].quote = "translation-only invention".into(),
                5 => {
                    result.records.pop();
                }
                6 => result.memory.push_str("unbacked memory"),
                7 => result.records[1].1.scene = "x".repeat(1001),
                _ => result.records[1].1.facts[0].statement.clear(),
            }
            assert!(
                document.apply_story_rebuild(&result).is_err(),
                "case {case}"
            );
            assert_eq!(
                [
                    document.page_snapshot(0)?.row,
                    document.page_snapshot(1)?.row
                ],
                original
            );
            assert_eq!(document.manifest(), &manifest);
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().undo, 0);
        }
        let stale = rebuilt_story();
        document.edit_region_text(0, "ocr-only", Some("changed source"), None)?;
        let current = document.page.row.clone();
        assert!(document.apply_story_rebuild(&stale).is_err());
        assert_eq!(document.page.row, current);
        document.undo()?;
        let Value::Map(entries) = field_mut(&mut document.page.row, "image_state")? else {
            bail!("state");
        };
        entries.push((
            "story_facts".into(),
            Value::from("x".repeat(MAX_HISTORY_BYTES)),
        ));
        let oversized = document.page.row.clone();
        let revision = document.revision();
        assert!(document.clear_story_memory().is_err());
        assert!(document.apply_story_rebuild(&rebuilt_story()).is_err());
        assert_eq!(document.page.row, oversized);
        assert_eq!(document.manifest(), &manifest);
        assert_eq!(document.revision(), revision);
        assert_eq!(document.history_status().redo, 1);
        Ok(())
    }
    #[test]
    fn generated_story_duplicate_metadata_or_later_page_fields_reject_before_publication()
    -> Result<()> {
        let mut document = language_document()?;
        assert_eq!(document.automatic_story_memory()?, "");
        let baseline = document.manifest().clone();
        for (case, values) in [
            vec![Value::Nil],
            vec![true.into()],
            vec!["a".into(), "b".into()],
        ]
        .into_iter()
        .enumerate()
        {
            let mut manifest = baseline.clone();
            let Value::Map(entries) = &mut manifest else {
                bail!("manifest");
            };
            entries.extend(
                values
                    .into_iter()
                    .map(|value| ("auto_story_memory".into(), value)),
            );
            document.manifest_override = Some(manifest.clone());
            if case == 0 {
                assert_eq!(document.automatic_story_memory()?, "");
            } else {
                assert!(document.automatic_story_memory().is_err());
            }
        }
        // The duplicate metadata must reject even a fully valid two-page result.
        let original = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        assert!(document.apply_story_rebuild(&rebuilt_story()).is_err());
        assert!(document.clear_story_memory().is_err());
        assert_eq!(
            [
                document.page_snapshot(0)?.row,
                document.page_snapshot(1)?.row
            ],
            original
        );
        document.manifest_override = None;
        let mut other = document.page_snapshot(1)?;
        let Value::Map(entries) = field_mut(&mut other.row, "image_state")? else {
            bail!("state");
        };
        entries.extend([
            ("story_facts".into(), Value::Nil),
            ("story_facts".into(), Value::Nil),
        ]);
        let other_row = other.row.clone();
        document.snapshots.insert(other.key.clone(), other);
        assert!(document.apply_story_rebuild(&rebuilt_story()).is_err());
        assert!(document.clear_story_memory().is_err());
        assert_eq!(document.page_snapshot(0)?.row, original[0]);
        assert_eq!(document.page_snapshot(1)?.row, other_row);
        assert_eq!(document.manifest(), &baseline);
        assert_eq!(document.history_status().undo, 0);
        assert_eq!(document.history_status().dirty_pages, 0);
        assert_eq!(document.revision(), 0);
        Ok(())
    }
    #[test]
    fn story_invalid_inputs_and_duplicate_fields_are_atomic_and_nil_undo_is_exact() -> Result<()> {
        let mut document = document()?;
        let mut original = document.manifest().clone();
        let Value::Map(entries) = &mut original else {
            bail!("manifest must be a map");
        };
        entries.extend([
            ("project_memory".into(), Value::Nil),
            ("owner_story_extension".into(), Value::Ext(9, vec![1, 2, 3])),
        ]);
        document.manifest_override = Some(original.clone());
        let baseline = document.story_context()?;
        for bad in [
            StoryContext {
                glossary: "A -> one\na -> two".into(),
                ..baseline.clone()
            },
            StoryContext {
                rules: "bad\0rule".into(),
                ..baseline.clone()
            },
            StoryContext {
                notes: "x".repeat(MAX_HISTORY_BYTES + 1),
                ..baseline.clone()
            },
        ] {
            assert!(document.edit_story_context(&bad).is_err());
            assert_eq!(document.manifest(), &original);
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().undo, 0);
        }
        document.edit_story_context(&StoryContext {
            notes: "confirmed note".into(),
            ..baseline.clone()
        })?;
        document.undo()?;
        assert_eq!(document.manifest(), &original);
        let directory = tempfile::tempdir()?;
        let output = directory.path().join("nil-story.mxpr");
        document.save_copy(&output)?;
        assert_eq!(Project::open(&output)?.manifest(), &original);
        let Value::Map(entries) = document
            .manifest_override
            .as_mut()
            .context("manifest overlay")?
        else {
            bail!("manifest must be a map");
        };
        entries.push(("project_memory".into(), "duplicate".into()));
        let malformed = document.manifest().clone();
        let revision = document.revision();
        assert!(document.edit_story_context(&baseline).is_err());
        assert_eq!(document.manifest(), &malformed);
        assert_eq!(document.revision(), revision);
        Ok(())
    }
    #[test]
    fn search_invalid_later_target_duplicate_and_budget_reject_whole_batch() -> Result<()> {
        let mut document = language_document()?;
        let original = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        let mut stale = search_edit(1);
        stale.expected_source = "stale".into();
        let mut oversized = search_edit(1);
        oversized.source = Some("x".repeat(MAX_HISTORY_BYTES));
        let mut missing = search_edit(1);
        missing.block_index = 100;
        for edits in [
            vec![search_edit(0), stale],
            vec![search_edit(0), oversized],
            vec![search_edit(0), missing],
            vec![search_edit(0), search_edit(0)],
        ] {
            assert!(document.apply_search_edits(edits).is_err());
            assert_eq!(
                [
                    document.page_snapshot(0)?.row,
                    document.page_snapshot(1)?.row
                ],
                original
            );
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().undo, 0);
            assert_eq!(document.history_status().dirty_pages, 0);
        }
        let malformed = PageSnapshot {
            key: "other".into(),
            row: Value::Nil,
        };
        document.snapshots.insert("other".into(), malformed);
        assert!(
            document
                .apply_search_edits(vec![search_edit(0), search_edit(1)])
                .is_err()
        );
        assert_eq!(document.page.row, original[0]);
        assert_eq!(document.revision(), 0);
        Ok(())
    }
    #[test]
    fn search_translation_lettering_preserves_ai_baseline_and_style() -> Result<()> {
        let mut document = document()?;
        let (item, block) = manual_pair();
        document.add_manual_text(item, block)?;
        *field_mut(
            field_mut(&mut blocks_mut(&mut document.page.row)?[1], "data")?,
            "story_generated_translation",
        )? = "AI baseline".into();
        let original = document.page.row.clone();
        assert_eq!(document.text_region_index_at(0, "manual", "ก่อน")?, Some(1));
        assert_eq!(document.rendered_items_at(0)?.len(), 2);
        assert_eq!(document.block_views_at(0)?.len(), 2);
        let edit = SearchTextEdit {
            ordinal: 0,
            block_index: 1,
            expected_object_id: "manual".into(),
            expected_source: String::new(),
            expected_translation: "ก่อน".into(),
            source: None,
            translation: Some("หลัง".into()),
            rendered: Some(SearchRenderedEdit {
                id: "manual".into(),
                previous_plain_text: "ก่อน".into(),
                html: "<p>หลัง</p>".into(),
                selection_outlines: Value::Array(vec![]),
            }),
        };
        assert_eq!(document.apply_search_edits(vec![edit])?, 1);
        let edited = document.page.row.clone();
        let data = field(&blocks(&edited)?[1], "data")?;
        assert_eq!(
            field(data, "story_generated_translation")?.as_str(),
            Some("AI baseline")
        );
        assert_eq!(field(data, "translation")?.as_str(), Some("หลัง"));
        assert_eq!(
            field(&items(&edited)?[1], "text")?.as_str(),
            Some("<p>หลัง</p>")
        );
        document.undo()?;
        assert_eq!(document.page.row, original);
        document.redo()?;
        assert_eq!(document.page.row, edited);
        Ok(())
    }
    #[test]
    fn page_languages_preserve_current_dirty_rows_history_and_saved_extensions() -> Result<()> {
        let mut document = language_document()?;
        let original = document.page.row.clone();
        let Value::Map(state) = field_mut(&mut document.page.row, "image_state")? else {
            unreachable!();
        };
        state.extend([
            ("source_lang".into(), Value::Nil),
            ("extension".into(), Value::Ext(4, vec![0, 255])),
            ("binary_extension".into(), Value::Binary(vec![7])),
        ]);
        document.edit_region_text(0, "ocr-only", Some("unsaved page zero"), None)?;
        document.navigate(1)?;
        document.edit_region_text(0, "ocr-only", Some("unsaved page one"), None)?;
        document.undo()?;
        // A retained stale current-page snapshot must never override current edits.
        let mut stale = document.page_snapshot(0)?;
        stale.key = "other".into();
        document.snapshots.insert("other".into(), stale);
        let before = [
            document.page_snapshot(0)?.row,
            document.page_snapshot(1)?.row,
        ];
        let history = document.history_status();
        let revision = document.revision();
        assert_eq!(
            document.set_languages("Extension language", "ไทย", true)?,
            2
        );
        assert_eq!(document.ordinal(), 1);
        assert_eq!(document.revision(), revision + 1);
        assert_eq!(document.history_status().undo, history.undo);
        assert_eq!(document.history_status().redo, history.redo);
        assert_eq!(document.history_status().bytes, history.bytes);
        assert_eq!(document.history_status().dirty_pages, 2);
        for (ordinal, mut expected) in before.into_iter().enumerate() {
            let page = document.page_snapshot(ordinal)?;
            let state = field(&page.row, "image_state")?;
            assert_eq!(
                field(state, "source_lang")?.as_str(),
                Some("Extension language")
            );
            assert_eq!(field(state, "target_lang")?.as_str(), Some("ไทย"));
            let Value::Map(state) = field_mut(&mut expected, "image_state")? else {
                unreachable!()
            };
            state.retain(|(key, _)| !matches!(key.as_str(), Some("source_lang" | "target_lang")));
            state.extend([
                ("source_lang".into(), "Extension language".into()),
                ("target_lang".into(), "ไทย".into()),
            ]);
            let mut actual = document.page_snapshot(ordinal)?.row;
            let Value::Map(state) = field_mut(&mut actual, "image_state")? else {
                unreachable!()
            };
            state.retain(|(key, _)| !matches!(key.as_str(), Some("source_lang" | "target_lang")));
            state.extend([
                ("source_lang".into(), "Extension language".into()),
                ("target_lang".into(), "ไทย".into()),
            ]);
            assert_eq!(actual, expected);
        }
        assert_eq!(
            document.set_languages("Extension language", "ไทย", true)?,
            0
        );
        assert_eq!(document.revision(), revision + 1);
        document.redo()?;
        assert_eq!(
            field(field(&document.page.row, "image_state")?, "target_lang")?.as_str(),
            Some("ไทย")
        );
        document.undo()?;
        document.undo()?;
        assert_eq!(blocks(&document.page.row)?, blocks(&original)?);
        assert_eq!(
            field(field(&document.page.row, "image_state")?, "source_lang")?.as_str(),
            Some("Extension language")
        );
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("saved.mxpr");
        document.save_copy(&path)?;
        let mut reopened = DocumentPage::open(&path, 0)?;
        for ordinal in 0..2 {
            reopened.navigate(ordinal)?;
            assert_eq!(reopened.page.row, document.page_snapshot(ordinal)?.row);
        }
        Ok(())
    }
    #[test]
    fn current_page_languages_leave_other_page_and_noop_redo_unchanged() -> Result<()> {
        let mut document = language_document()?;
        let other = document.page_snapshot(1)?.row;
        document.edit_region_text(0, "ocr-only", Some("edited"), None)?;
        document.undo()?;
        assert_eq!(document.set_languages("Auto", "Thai", false)?, 1);
        assert_eq!(document.page_snapshot(1)?.row, other);
        let revision = document.revision();
        let history = document.history_status();
        assert_eq!(document.set_languages("Auto", "Thai", false)?, 0);
        assert_eq!(document.revision(), revision);
        assert_eq!(document.history_status().redo, history.redo);
        document.redo()?;
        assert_eq!(
            field(field(&document.page.row, "image_state")?, "target_lang")?.as_str(),
            Some("Thai")
        );
        Ok(())
    }
    #[test]
    fn page_language_invalid_names_or_later_metadata_are_atomic() -> Result<()> {
        let mut document = language_document()?;
        let original = document.page.row.clone();
        let mut malformed = vec![
            Value::Nil,
            Value::Map(vec![]),
            Value::Map(vec![("image_state".into(), Value::Nil)]),
            Value::Map(vec![(
                "image_state".into(),
                Value::Map(vec![("source_lang".into(), 3.into())]),
            )]),
        ];
        for name in ["source_lang", "target_lang", "image_state"] {
            let mut bad = original.clone();
            let parent = if name == "image_state" {
                &mut bad
            } else {
                field_mut(&mut bad, "image_state")?
            };
            let Value::Map(entries) = parent else {
                unreachable!()
            };
            entries.extend([(name.into(), Value::Nil), (name.into(), Value::Nil)]);
            malformed.push(bad);
        }
        for row in malformed {
            document.snapshots.insert(
                "other".into(),
                PageSnapshot {
                    key: "other".into(),
                    row: row.clone(),
                },
            );
            assert!(document.set_languages("Auto", "Thai", true).is_err());
            assert_eq!(document.page.row, original);
            assert_eq!(document.page_snapshot(1)?.row, row);
            assert_eq!(document.revision(), 0);
            assert_eq!(document.history_status().dirty_pages, 0);
            assert_eq!(document.history_status().undo, 0);
        }
        for name in [
            "".into(),
            " ".into(),
            "x".repeat(65),
            "ไ".repeat(22),
            "bad\0name".into(),
            "bad\nname".into(),
        ] {
            assert!(document.set_languages(&name, "Thai", false).is_err());
            assert!(document.set_languages("Auto", &name, false).is_err());
            assert_eq!(document.page.row, original);
            assert_eq!(document.revision(), 0);
        }
        Ok(())
    }
    #[test]
    fn formatted_document_change_is_one_undo_and_oversized_edit_is_atomic() -> anyhow::Result<()> {
        let mut document = document()?;
        let original = document.page().row.clone();
        document.edit_formatted(
            "text",
            &BTreeMap::from([("bold".into(), json!(true))]),
            "<p><b>After</b></p>",
            Value::Array(vec![]),
        )?;
        let edited = document.page().row.clone();
        assert_eq!(document.history_status().undo, 1);
        document.undo()?;
        assert_eq!(document.page().row, original);
        document.redo()?;
        assert_eq!(document.page().row, edited);
        let revision = document.revision();
        let outlines = Value::Array(vec![Value::Binary(vec![0; MAX_HISTORY_BYTES])]);
        assert!(
            document
                .edit_formatted("text", &BTreeMap::new(), "<p>Too large</p>", outlines)
                .is_err()
        );
        assert_eq!(document.page().row, edited);
        assert_eq!(document.revision(), revision);
        assert_eq!(document.history_status().undo, 1);
        Ok(())
    }
    #[test]
    fn json_coordinates_keep_exact_binary64_values_at_decimal_boundaries() -> anyhow::Result<()> {
        for expected in [105.39148416473317_f64, -0.0, 0.1, f64::MIN_POSITIVE, 1e-300] {
            let encoded = serde_json::to_string(&expected)?;
            let actual: f64 = serde_json::from_str(&encoded)?;
            assert_eq!(actual.to_bits(), expected.to_bits());
        }
        Ok(())
    }
    use super::*;
    use serde_json::json;
    #[test]
    fn geometry_style_validation_keeps_native_types_and_rejects_invalid_values() -> Result<()> {
        assert_eq!(
            edit_value("position", &json!([10, 20]))?,
            tagged(
                "tuple",
                Value::Array(vec![Value::F64(10.), Value::F64(20.)])
            )
        );
        assert_eq!(
            edit_value("text_color", &json!("#ff102030"))?,
            tagged("qcolor", "#ff102030".into())
        );
        assert_eq!(
            edit_value("alignment", &json!(4))?,
            tagged("alignmentflag", 4.into())
        );
        assert_eq!(
            edit_value("direction", &json!(1))?,
            tagged("layoutflag", 1.into())
        );
        assert_eq!(edit_value("outline", &json!(true))?, Value::Boolean(true));
        assert_eq!(edit_value("outline_width", &json!(0.0))?, Value::F64(0.0));
        assert_eq!(edit_value("outline_width", &json!(1.5))?, Value::F64(1.5));
        assert_eq!(edit_value("outline_color", &json!(null))?, Value::Nil);
        assert_eq!(
            edit_value("outline_color", &json!("#ffffff"))?,
            tagged("qcolor", "#ffffff".into())
        );
        for (name, value) in [
            ("scale", json!(0)),
            ("width", json!(-1)),
            ("position", json!([1])),
            ("rotation", json!(361)),
            ("text_color", json!("red")),
            ("bold", json!(1)),
            ("font_family", json!("\n")),
            ("translation", json!("refused")),
            ("alignment", json!(3)),
            ("direction", json!(3)),
            ("outline", json!("true")),
            ("outline_width", json!(-0.01)),
            ("outline_width", json!(101)),
            ("outline_color", json!("white")),
        ] {
            assert!(edit_value(name, &value).is_err());
        }
        Ok(())
    }

    #[test]
    fn review_proposals_apply_atomically_protect_manual_edits_and_support_exact_undo() -> Result<()>
    {
        let mut document = document()?;
        let mut ai = new_text_block("ai-block", [0, 0, 10, 10], "Japanese", "Thai")?;
        {
            let data = field_mut(&mut ai, "data")?;
            *field_mut(data, "text")? = "source text".into();
            *field_mut(data, "translation")? = "old draft".into();
            *field_mut(data, "story_generated_translation")? = "old draft".into();
        }
        let mut manual = new_text_block("manual-block", [0, 0, 10, 10], "Japanese", "Thai")?;
        {
            let data = field_mut(&mut manual, "data")?;
            *field_mut(data, "text")? = "manual source".into();
            *field_mut(data, "translation")? = "user edit".into();
            *field_mut(data, "story_generated_translation")? = "old draft".into();
        }
        blocks_mut(&mut document.page.row)?.extend([ai, manual]);

        // 1. Mismatched expected translation must fail atomically
        let mismatched = vec![ReviewProposalEdit {
            block_id: "ai-block".into(),
            expected_translation: "wrong expected".into(),
            proposed_translation: "corrected".into(),
        }];
        assert!(document.apply_review_proposals(&mismatched).is_err());

        // 2. Proposal on manually edited block must fail atomically to protect user text
        let manual_proposal = vec![ReviewProposalEdit {
            block_id: "manual-block".into(),
            expected_translation: "user edit".into(),
            proposed_translation: "corrected".into(),
        }];
        assert!(document.apply_review_proposals(&manual_proposal).is_err());

        // 3. Valid proposal on eligible AI block succeeds
        let valid = vec![ReviewProposalEdit {
            block_id: "ai-block".into(),
            expected_translation: "old draft".into(),
            proposed_translation: "corrected draft".into(),
        }];
        let applied = document.apply_review_proposals(&valid)?;
        assert_eq!(applied, 1);

        // Verify values
        let blocks = document.translation_blocks()?;
        let ai_block = blocks
            .iter()
            .find(|b| b.block_id == "block-1")
            .context("ai block not found")?;
        assert_eq!(ai_block.translation, "corrected draft");
        assert_eq!(
            ai_block.story_generated_translation.as_deref(),
            Some("corrected draft")
        );

        // 4. Single undo restores original draft
        document.undo()?;
        let undone_blocks = document.translation_blocks()?;
        let undone_ai = undone_blocks
            .iter()
            .find(|b| b.block_id == "block-1")
            .context("ai block not found after undo")?;
        assert_eq!(undone_ai.translation, "old draft");
        assert_eq!(
            undone_ai.story_generated_translation.as_deref(),
            Some("old draft")
        );

        // 5. Redo reapplies proposal
        document.redo()?;
        let redone_blocks = document.translation_blocks()?;
        let redone_ai = redone_blocks
            .iter()
            .find(|b| b.block_id == "block-1")
            .context("ai block not found after redo")?;
        assert_eq!(redone_ai.translation, "corrected draft");

        Ok(())
    }
}
