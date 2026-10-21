//! Prepare first lettering for canonical regions without changing existing objects.
use anyhow::{Context, Result, ensure};
use moxzk_document_spike::BlockView;
use serde_json::{Value, json};

pub fn prepare(block: &BlockView, style: &Value, target: &str) -> Result<rmpv::Value> {
    ensure!(block.error.is_none(), "Cannot render invalid region");
    ensure!(
        !block.object_id.is_empty(),
        "Region has no stable lettering identity"
    );
    let [left, top, right, bottom] = block.xyxy.context("Region has no lettering bounds")?;
    ensure!(
        [left, top, right, bottom, block.angle]
            .iter()
            .all(|n| n.is_finite())
            && left >= 0.0
            && top >= 0.0
            && right > left
            && bottom > top,
        "Invalid lettering bounds"
    );
    let language = match target {
        "Thai" | "ไทย" | "ภาษาไทย" => "th",
        "Japanese" => "ja",
        "Chinese" | "Simplified Chinese" | "Traditional Chinese" => "zh",
        language => language,
    };
    let mut item = style
        .as_object()
        .context("Missing batch lettering style")?
        .clone();
    let maximum = item
        .get("font_size")
        .and_then(Value::as_f64)
        .filter(|n| n.is_finite() && *n >= 1.0 && *n <= 1000.0)
        .context("Invalid batch font size")?
        .floor() as u32;
    item.extend(
        json!({"object_id":block.object_id,"text":"", "position":[left,top],
        "width":right-left,"height":bottom-top,"rotation":block.angle,"scale":1,
        "transform_origin":[0,0],"z_value":1,"emotion":"normal","font_manual":false,
        "vertical":block.direction=="vertical" && matches!(language,"ja"|"zh"|"zh-CN"|"zh-TW"),
        "selection_outlines":[],"layout_overflow":false})
        .as_object()
        .context("Invalid lettering defaults")?
        .clone(),
    );
    if let Some([red, green, blue]) = block.font_color {
        item.insert(
            "text_color".into(),
            format!("#ff{red:02x}{green:02x}{blue:02x}").into(),
        );
    }
    let tokens = if language.to_lowercase().starts_with("th") {
        Some(moxzk_qt_text_spike::thai::paragraphs(&block.translation)?)
    } else {
        None
    };
    let mut candidate = Value::Object(item);
    let minimum = maximum.min(10);
    let mut low = minimum;
    let mut high = maximum;
    let mut best = None;
    // Match the retained renderer's bounded search for the largest fitting whole point size.
    while low <= high {
        let size = low + (high - low) / 2;
        candidate["font_size"] = size.into();
        let prepared = moxzk_qt_text_spike::translation::prepare(
            &candidate,
            &block.translation,
            language,
            tokens.as_deref(),
        )?;
        if prepared["layout_overflow"].as_bool() == Some(false) {
            best = Some(prepared);
            low = size + 1;
        } else {
            high = size - 1;
        }
    }
    let mut prepared = if let Some(best) = best {
        best
    } else {
        candidate["font_size"] = minimum.into();
        moxzk_qt_text_spike::translation::prepare(
            &candidate,
            &block.translation,
            language,
            tokens.as_deref(),
        )?
    };
    for (key, tag) in [
        ("position", "tuple"),
        ("transform_origin", "tuple"),
        ("alignment", "alignmentflag"),
        ("direction", "layoutflag"),
        ("text_color", "qcolor"),
    ] {
        let value = prepared[key].take();
        prepared[key] = json!({"type":tag,"data":value});
    }
    if let Some(color) = prepared["outline_color"].as_str() {
        prepared["outline_color"] = json!({"type":"qcolor","data":color});
    }
    let outlines = crate::stored_outlines(&prepared["selection_outlines"])?;
    prepared["selection_outlines"] = Value::Null;
    let mut stored = crate::stored(&prepared)?;
    if let rmpv::Value::Map(fields) = &mut stored {
        let field = fields
            .iter_mut()
            .find(|(key, _)| key.as_str() == Some("selection_outlines"))
            .context("Missing prepared outlines")?;
        field.1 = outlines;
    }
    Ok(stored)
}
