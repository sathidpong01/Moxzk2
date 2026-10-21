//! Bounded Unicode search and rich replacement on the native application's thread.
use anyhow::{Result, ensure};
use serde_json::Value;

unsafe extern "C" {
    fn moxzk_qt_search(
        input: *const u8,
        input_length: usize,
        output: *mut u8,
        capacity: usize,
        length: *mut usize,
    ) -> i32;
}

/// Evaluate plain text or a neutral rendered item; all offsets are UTF-16, end exclusive.
pub fn evaluate(request: &Value) -> Result<Value> {
    let input = serde_json::to_vec(request)?;
    ensure!(
        input.len() <= 8 * 1024 * 1024,
        "search request exceeds 8 MiB"
    );
    let mut output = vec![0; 64 * 1024];
    loop {
        let mut length = 0;
        // SAFETY: live distinct buffers; the synchronous call retains no pointers.
        let status = unsafe {
            moxzk_qt_search(
                input.as_ptr(),
                input.len(),
                output.as_mut_ptr(),
                output.len(),
                &mut length,
            )
        };
        if status == 3 {
            ensure!(
                length > output.len() && length <= 16 * 1024 * 1024,
                "search output exceeds 16 MiB"
            );
            output.resize(length, 0);
            continue;
        }
        ensure!(
            length <= output.len(),
            "invalid native search output length"
        );
        output.truncate(length);
        ensure!(
            status == 0,
            "native search error {status}: {}",
            String::from_utf8_lossy(&output)
        );
        return Ok(serde_json::from_slice(&output)?);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rejects_oversized_request_before_native_call() {
        let request = serde_json::json!({"text":"x".repeat(8 * 1024 * 1024)});
        assert!(evaluate(&request).is_err());
    }
}
