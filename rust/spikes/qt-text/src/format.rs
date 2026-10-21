//! Retained Qt rich-text formatting; callers publish the returned item atomically.
use anyhow::{Result, ensure};
use serde_json::{Value, json};

/// A retained toolbar setter, applied in order with its original selection behavior.
#[derive(Clone, Debug)]
pub enum FormatChange {
    Font { family: String, size: f64 },
    Size(f64),
    Bold(bool),
    Italic(bool),
    Underline(bool),
    Color(String),
    Alignment(u32),
    LineSpacing(f64),
    Direction(u32),
    Outline(bool),
    OutlineColor(String),
    OutlineWidth(f64),
    FontManual(bool),
}

/// The stored neutral text item and optional UTF-16 selection (end exclusive).
pub struct FormatRequest<'a> {
    pub item: &'a Value,
    pub changes: &'a [FormatChange],
    pub selection_utf16: Option<[u32; 2]>,
}

unsafe extern "C" {
    fn moxzk_qt_format(
        input: *const u8,
        input_length: usize,
        output: *mut u8,
        capacity: usize,
        length: *mut usize,
    ) -> i32;
}

/// Run on the native application's thread. No Qt pointers escape; errors publish no item.
/// The application owner must call native shutdown before its thread exits.
pub fn apply_format(request: &FormatRequest<'_>) -> Result<Value> {
    let changes: Vec<Value> = request
        .changes
        .iter()
        .map(|change| match change {
            FormatChange::Font { family, size } => {
                json!({"kind":"font","family":family,"size":size})
            }
            FormatChange::Size(value) => json!({"kind":"size","value":value}),
            FormatChange::Bold(value) => json!({"kind":"bold","value":value}),
            FormatChange::Italic(value) => json!({"kind":"italic","value":value}),
            FormatChange::Underline(value) => json!({"kind":"underline","value":value}),
            FormatChange::Color(value) => json!({"kind":"color","value":value}),
            FormatChange::Alignment(value) => json!({"kind":"alignment","value":value}),
            FormatChange::LineSpacing(value) => json!({"kind":"line_spacing","value":value}),
            FormatChange::Direction(value) => json!({"kind":"direction","value":value}),
            FormatChange::Outline(value) => json!({"kind":"outline","value":value}),
            FormatChange::OutlineColor(value) => json!({"kind":"outline_color","value":value}),
            FormatChange::OutlineWidth(value) => json!({"kind":"outline_width","value":value}),
            FormatChange::FontManual(value) => json!({"kind":"font_manual","value":value}),
        })
        .collect();
    apply_format_json(
        &json!({"item":request.item,"changes":changes,"selection_utf16":request.selection_utf16}),
    )
}

/// Bounded JSON entry point shared by the CLI oracle and typed API.
pub fn apply_format_json(request: &Value) -> Result<Value> {
    let input = serde_json::to_vec(request)?;
    ensure!(
        input.len() <= 8 * 1024 * 1024,
        "format request exceeds 8 MiB"
    );
    let mut output = vec![0; 16 * 1024 * 1024];
    let mut length = 0;
    // SAFETY: distinct live buffers, exact capacities, synchronous native call retains no pointers.
    let status = unsafe {
        moxzk_qt_format(
            input.as_ptr(),
            input.len(),
            output.as_mut_ptr(),
            output.len(),
            &mut length,
        )
    };
    ensure!(
        length <= output.len(),
        "invalid native format output length"
    );
    output.truncate(length);
    ensure!(
        status == 0,
        "native format error {status}: {}",
        String::from_utf8_lossy(&output)
    );
    let changed: Value = serde_json::from_slice(&output)?;
    // Qt JSON uses doubles; copy only formatted fields so unrelated integer metadata stays exact.
    let mut item = request["item"].clone();
    for field in [
        "text",
        "font_family",
        "font_size",
        "bold",
        "italic",
        "underline",
        "text_color",
        "alignment",
        "line_spacing",
        "direction",
        "outline",
        "outline_color",
        "outline_width",
        "selection_outlines",
        "font_manual",
    ] {
        if let Some(value) = changed.get(field) {
            item[field] = value.clone();
        }
    }
    Ok(item)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn format_change_serializes_outline_and_font_manual() {
        let item = json!({
            "text": "Hello",
            "outline": false,
            "outline_color": null,
            "outline_width": 1.0,
            "font_manual": false
        });
        let changes = [
            FormatChange::Outline(true),
            FormatChange::OutlineColor("#ff0000ff".into()),
            FormatChange::OutlineWidth(2.5),
            FormatChange::FontManual(true),
        ];
        let request = FormatRequest {
            item: &item,
            changes: &changes,
            selection_utf16: None,
        };
        let json_changes: Vec<Value> = request
            .changes
            .iter()
            .map(|change| match change {
                FormatChange::Outline(value) => json!({"kind":"outline","value":value}),
                FormatChange::OutlineColor(value) => json!({"kind":"outline_color","value":value}),
                FormatChange::OutlineWidth(value) => json!({"kind":"outline_width","value":value}),
                FormatChange::FontManual(value) => json!({"kind":"font_manual","value":value}),
                _ => json!({}),
            })
            .collect();
        assert_eq!(json_changes[0], json!({"kind":"outline","value":true}));
        assert_eq!(
            json_changes[1],
            json!({"kind":"outline_color","value":"#ff0000ff"})
        );
        assert_eq!(json_changes[2], json!({"kind":"outline_width","value":2.5}));
        assert_eq!(json_changes[3], json!({"kind":"font_manual","value":true}));
    }
}
