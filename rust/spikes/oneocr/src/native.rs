//! Private OneOCR FFI boundary. ABI follows installed oneocr 1.0.12 (MIT).
use anyhow::{Context, Result, ensure};
use libloading::Library;
use serde::Serialize;
use std::{
    ffi::{CStr, CString, c_char},
    path::Path,
    ptr,
};

type Create = unsafe extern "system" fn(*mut i64) -> i64;
type Release = unsafe extern "system" fn(i64);
type Count = unsafe extern "system" fn(i64, *mut i64) -> i64;
type LineAt = unsafe extern "system" fn(i64, i64, *mut i64) -> i64;
type Content = unsafe extern "system" fn(i64, *mut *const c_char) -> i64;
type Rect = unsafe extern "system" fn(i64, *mut *const BoundingBox) -> i64;

#[repr(C)]
struct Image {
    kind: i32,
    width: i32,
    height: i32,
    reserved: i32,
    step_size: i64,
    data: *const u8,
}

#[derive(Clone, Copy, Serialize)]
#[repr(C)]
pub struct BoundingBox {
    x1: f32,
    y1: f32,
    x2: f32,
    y2: f32,
    x3: f32,
    y3: f32,
    x4: f32,
    y4: f32,
}

#[derive(Serialize)]
pub struct Line {
    text: String,
    bounding_rect: BoundingBox,
}

#[derive(Serialize)]
pub struct Recognition {
    pub lines: Vec<Line>,
}

impl Recognition {
    pub fn memory_bytes(&self) -> usize {
        self.lines
            .iter()
            .map(|line| std::mem::size_of::<Line>() + line.text.len())
            .sum()
    }
    pub fn reading_order_text(&self) -> String {
        let mut lines: Vec<_> = self.lines.iter().collect();
        lines.sort_by(|a, b| {
            let a = a.bounding_rect;
            let b = b.bounding_rect;
            let ay = a.y1.min(a.y2).min(a.y3).min(a.y4);
            let by = b.y1.min(b.y2).min(b.y3).min(b.y4);
            let ax = a.x1.min(a.x2).min(a.x3).min(a.x4);
            let bx = b.x1.min(b.x2).min(b.x3).min(b.x4);
            ay.total_cmp(&by).then(ax.total_cmp(&bx))
        });
        lines
            .iter()
            .map(|line| {
                let rect = line.bounding_rect;
                if line.text.is_ascii() && rect.x1 > rect.x2 && rect.y1 > rect.y4 {
                    line.text.chars().rev().collect()
                } else {
                    line.text.clone()
                }
            })
            .collect::<Vec<String>>()
            .join("\n")
            .trim()
            .to_owned()
    }
}

struct Handle {
    value: i64,
    release: Release,
}

impl Drop for Handle {
    fn drop(&mut self) {
        if self.value != 0 {
            // SAFETY: the matching release symbol/library outlives this privately owned handle.
            unsafe { (self.release)(self.value) };
        }
    }
}

pub struct Engine {
    process: Handle,
    pipeline: Handle,
    _init: Handle,
    run: unsafe extern "system" fn(i64, *const Image, i64, *mut i64) -> i64,
    release_result: Release,
    line_count: Count,
    line_at: LineAt,
    content: Content,
    rect: Rect,
    // Handles above must drop before the DLL unloads.
    _library: Library,
}

fn check(code: i64, operation: &str) -> Result<()> {
    ensure!(code == 0, "{operation} failed (OneOCR code {code})");
    Ok(())
}

impl Engine {
    pub fn new(runtime: &Path) -> Result<Self> {
        let runtime = std::fs::canonicalize(runtime)?;
        let dll = runtime.join("oneocr.dll");
        // SAFETY: caller explicitly supplies a trusted native runtime; dependency lookup excludes CWD/PATH.
        let library: Library =
            unsafe { libloading::os::windows::Library::load_with_flags(dll, 0x100 | 0x1000)? }
                .into();
        // SAFETY: signatures/layouts match oneocr 1.0.12 and are exercised against pinned x64 artifacts.
        unsafe {
            let create_init: Create = *library.get(b"CreateOcrInitOptions\0")?;
            let release_init: Release = *library.get(b"ReleaseOcrInitOptions\0")?;
            let mut init = Handle {
                value: 0,
                release: release_init,
            };
            check(create_init(&mut init.value), "CreateOcrInitOptions")?;
            ensure!(init.value != 0, "null init options");
            let set_delay: unsafe extern "system" fn(i64, c_char) -> i64 =
                *library.get(b"OcrInitOptionsSetUseModelDelayLoad\0")?;
            check(
                set_delay(init.value, 0),
                "OcrInitOptionsSetUseModelDelayLoad",
            )?;
            let create_pipeline: unsafe extern "system" fn(
                *const c_char,
                *const c_char,
                i64,
                *mut i64,
            ) -> i64 = *library.get(b"CreateOcrPipeline\0")?;
            let release_pipeline: Release = *library.get(b"ReleaseOcrPipeline\0")?;
            let model = runtime.join("oneocr.onemodel");
            let model_path =
                CString::new(model.to_str().context("OneOCR model path is not UTF-8")?)?;
            // Model initialization parameter from the existing SDK; never a provider/API credential.
            let model_key = c"kj)TGtrK>f]b[Piow.gU+nC@s\"\"\"\"\"\"4";
            let mut pipeline = Handle {
                value: 0,
                release: release_pipeline,
            };
            check(
                create_pipeline(
                    model_path.as_ptr(),
                    model_key.as_ptr(),
                    init.value,
                    &mut pipeline.value,
                ),
                "CreateOcrPipeline",
            )?;
            ensure!(pipeline.value != 0, "null pipeline");
            let create_process: Create = *library.get(b"CreateOcrProcessOptions\0")?;
            let release_process: Release = *library.get(b"ReleaseOcrProcessOptions\0")?;
            let mut process = Handle {
                value: 0,
                release: release_process,
            };
            check(
                create_process(&mut process.value),
                "CreateOcrProcessOptions",
            )?;
            ensure!(process.value != 0, "null process options");
            let set_max: unsafe extern "system" fn(i64, i64) -> i64 =
                *library.get(b"OcrProcessOptionsSetMaxRecognitionLineCount\0")?;
            check(
                set_max(process.value, 1000),
                "OcrProcessOptionsSetMaxRecognitionLineCount",
            )?;
            Ok(Self {
                run: *library.get(b"RunOcrPipeline\0")?,
                release_result: *library.get(b"ReleaseOcrResult\0")?,
                line_count: *library.get(b"GetOcrLineCount\0")?,
                line_at: *library.get(b"GetOcrLine\0")?,
                content: *library.get(b"GetOcrLineContent\0")?,
                rect: *library.get(b"GetOcrLineBoundingBox\0")?,
                process,
                pipeline,
                _init: init,
                _library: library,
            })
        }
    }

    pub fn recognize(&mut self, rgba: &[u8], width: usize, height: usize) -> Result<Recognition> {
        ensure!(
            (50..=10000).contains(&width) && (50..=10000).contains(&height),
            "unsupported OCR crop dimensions"
        );
        ensure!(
            rgba.len() == super::byte_count(width, height, 4)?,
            "invalid RGBA byte length"
        );
        let image = Image {
            kind: 3,
            width: width as i32,
            height: height as i32,
            reserved: 0,
            step_size: (width * 4) as i64,
            data: rgba.as_ptr(),
        };
        let mut result = Handle {
            value: 0,
            release: self.release_result,
        };
        // SAFETY: RGBA and image are live for this synchronous call; all native pointers belong to result.
        unsafe {
            check(
                (self.run)(
                    self.pipeline.value,
                    &image,
                    self.process.value,
                    &mut result.value,
                ),
                "RunOcrPipeline",
            )?;
            ensure!(result.value != 0, "null OCR result");
            let mut count = 0;
            check(
                (self.line_count)(result.value, &mut count),
                "GetOcrLineCount",
            )?;
            ensure!((0..=1000).contains(&count), "invalid OCR line count");
            let mut lines = Vec::with_capacity(count as usize);
            let mut result_bytes = 0;
            for index in 0..count {
                let mut line = 0;
                check((self.line_at)(result.value, index, &mut line), "GetOcrLine")?;
                ensure!(line != 0, "null OCR line");
                let mut text = ptr::null();
                check((self.content)(line, &mut text), "GetOcrLineContent")?;
                ensure!(!text.is_null(), "null line text");
                let text = CStr::from_ptr(text)
                    .to_str()
                    .context("native OCR returned invalid UTF-8")?
                    .to_owned();
                ensure!(text.len() <= 65536, "OCR line text exceeds 64 KiB");
                result_bytes += std::mem::size_of::<Line>() + text.len();
                ensure!(
                    result_bytes <= super::MAX_RESULT_BYTES,
                    "OCR result exceeds 8 MiB memory budget"
                );
                let mut rect = ptr::null();
                check((self.rect)(line, &mut rect), "GetOcrLineBoundingBox")?;
                ensure!(!rect.is_null(), "null line rectangle");
                let rect = *rect;
                ensure!(
                    [
                        rect.x1, rect.y1, rect.x2, rect.y2, rect.x3, rect.y3, rect.x4, rect.y4
                    ]
                    .iter()
                    .all(|n| n.is_finite()),
                    "nonfinite line rectangle"
                );
                lines.push(Line {
                    text,
                    bounding_rect: rect,
                });
            }
            Ok(Recognition { lines })
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn native_handle_is_released_on_error_return() {
        use std::sync::atomic::{AtomicI64, Ordering};
        static RELEASED: AtomicI64 = AtomicI64::new(0);
        unsafe extern "system" fn release(value: i64) {
            RELEASED.store(value, Ordering::SeqCst);
        }
        let operation = || -> Result<()> {
            let _handle = Handle { value: 42, release };
            check(7, "fixture failure")
        };
        assert!(operation().is_err());
        assert_eq!(RELEASED.load(Ordering::SeqCst), 42);
    }

    #[test]
    fn ffi_image_layout_matches_installed_x64_sdk() {
        assert_eq!(std::mem::size_of::<Image>(), 32);
        assert_eq!(std::mem::offset_of!(Image, step_size), 16);
        assert_eq!(std::mem::offset_of!(Image, data), 24);
        assert_eq!(std::mem::size_of::<BoundingBox>(), 32);
    }

    #[test]
    fn reading_order_sorts_and_corrects_reversed_ascii() {
        let make = |text: &str, x: f32, y: f32| Line {
            text: text.to_owned(),
            bounding_rect: BoundingBox {
                x1: x,
                y1: y,
                x2: x + 10.0,
                y2: y,
                x3: x + 10.0,
                y3: y + 10.0,
                x4: x,
                y4: y + 10.0,
            },
        };
        let mut reversed = make("cba", 0.0, 30.0);
        reversed.bounding_rect.x2 = -10.0;
        reversed.bounding_rect.y4 = 20.0;
        let result = Recognition {
            lines: vec![make("right", 20.0, 0.0), reversed, make("ไทย", 0.0, 0.0)],
        };
        assert_eq!(result.reading_order_text(), "ไทย\nright\nabc");
    }
}
