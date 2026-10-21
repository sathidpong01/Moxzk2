//! Prepare fixed-size manual translation lettering without mutating the source item.
use anyhow::{Result, ensure};
use serde_json::{Value, json};

unsafe extern "C" {
    fn moxzk_qt_prepare_translation(
        input: *const u8,
        input_length: usize,
        output: *mut u8,
        capacity: usize,
        length: *mut usize,
    ) -> i32;
}

/// Run on the Qt application's thread. `thai_tokens` must be newmm tokens per
/// CRLF/CR-normalized paragraph, preserving whitespace and reproducing each paragraph exactly.
/// Returns the cloned item with literal replacement HTML, retained outlines, overflow,
/// `wrapped_plain`, and `translation_metrics` (unconstrained width/height exclude outlines).
/// Width, height, font size, position and transform origin retain their saved values.
/// Invalid or stale selection outlines fail preparation; no partial result is published.
pub fn prepare(
    item: &Value,
    translation: &str,
    language: &str,
    thai_tokens: Option<&[Vec<String>]>,
) -> Result<Value> {
    ensure!(item.is_object(), "translation item must be an object");
    ensure!(translation.len() <= 16384, "translation exceeds 16 KiB");
    ensure!(
        language.len() <= 64,
        "translation language exceeds 64 bytes"
    );
    if let Some(paragraphs) = thai_tokens {
        ensure!(paragraphs.len() <= 4096, "excessive Thai paragraphs");
        let mut count = 0usize;
        let mut bytes = 0usize;
        for tokens in paragraphs {
            count += tokens.len();
            for token in tokens {
                ensure!(!token.is_empty(), "empty Thai token");
                bytes += token.len();
            }
        }
        ensure!(
            count <= 4096 && bytes <= 16384,
            "excessive Thai token input"
        );
    }
    let input = serde_json::to_vec(&json!({
        "item": item, "translation": translation, "language": language, "thai_tokens": thai_tokens,
    }))?;
    ensure!(
        input.len() <= 8 * 1024 * 1024,
        "translation request exceeds 8 MiB"
    );
    let mut output = vec![0; 16 * 1024 * 1024];
    let mut length = 0;
    // SAFETY: live distinct buffers, exact capacities, synchronous native call retains no pointers.
    let status = unsafe {
        moxzk_qt_prepare_translation(
            input.as_ptr(),
            input.len(),
            output.as_mut_ptr(),
            output.len(),
            &mut length,
        )
    };
    ensure!(
        length <= output.len(),
        "invalid native translation output length"
    );
    output.truncate(length);
    ensure!(
        status == 0,
        "native translation error {status}: {}",
        String::from_utf8_lossy(&output)
    );
    let prepared: Value = serde_json::from_slice(&output)?;
    // Qt JSON stores doubles; preserve unrelated saved integer metadata exactly.
    let mut result = item.clone();
    for field in [
        "text",
        "selection_outlines",
        "layout_overflow",
        "wrapped_plain",
        "translation_metrics",
    ] {
        result[field] = prepared
            .get(field)
            .ok_or_else(|| anyhow::anyhow!("native translation omitted {field}"))?
            .clone();
    }
    Ok(result)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn invalid_inputs_fail_before_entering_qt() {
        assert!(prepare(&Value::Null, "hello", "en", None).is_err());
        assert!(prepare(&json!({}), &"x".repeat(16385), "en", None).is_err());
        assert!(prepare(&json!({}), "hello", "en", Some(&[vec![String::new()]])).is_err());
    }
}
