use crate::{
    document::{self, PixelRect, RegionKind, Result, SourceRegion, TextPoint},
    worker::{self, VERSION},
};
use image::{ImageFormat, ImageReader, RgbaImage};
use serde::{Deserialize, Serialize};
use std::{io::Cursor, sync::atomic::AtomicBool};

#[derive(Serialize)]
struct Request {
    version: u32,
    width: u32,
    height: u32,
    region: PixelRect,
    kind: RegionKind,
    text_shape: Option<[TextPoint; 4]>,
    reader: Reader,
}

#[derive(Clone, Copy, Debug, Default, Deserialize, PartialEq, Eq, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum Reader {
    #[default]
    Local,
    Japanese,
    Chinese,
    English,
    OneOcr,
    Google,
}

impl Reader {
    pub const ALL: [Self; 6] = [
        Self::Local,
        Self::Japanese,
        Self::Chinese,
        Self::English,
        Self::OneOcr,
        Self::Google,
    ];

    pub fn label(self) -> &'static str {
        match self {
            Self::Local => "Auto · ตรวจภาษาอัตโนมัติ",
            Self::Japanese => "ญี่ปุ่น",
            Self::Chinese => "จีน",
            Self::English => "อังกฤษ",
            Self::OneOcr => "Windows OneOCR",
            Self::Google => "Google Gemini",
        }
    }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Reply {
    version: u32,
    text: Option<String>,
    status: Option<ReadStatus>,
    language: Option<String>,
    script: Option<String>,
    error: Option<String>,
    error_code: Option<ReadErrorCode>,
}

#[derive(Deserialize)]
#[serde(rename_all = "snake_case")]
enum ReadErrorCode {
    OneOcrSetupRequired,
}

#[derive(Deserialize)]
#[serde(rename_all = "snake_case")]
enum ReadStatus {
    Readable,
    Empty,
}

pub struct Draft {
    pub text: String,
    pub language: String,
    pub preview: RgbaImage,
}

pub enum Outcome {
    Draft(Draft),
    OneOcrSetupRequired(String),
}

pub fn run(
    width: u32,
    height: u32,
    region: &SourceRegion,
    reader: Reader,
    artwork: &[u8],
    cancel: &AtomicBool,
) -> Result<Option<Outcome>> {
    if reader == Reader::Google {
        return Err("ตัวอ่านในเครื่องไม่สามารถส่งภาพไป Google".into());
    }
    let request = Request {
        version: VERSION,
        width,
        height,
        region: region.bounds(),
        kind: region
            .detection
            .map_or(RegionKind::Unknown, |info| info.kind),
        text_shape: region.detection.and_then(|info| info.text_shape),
        reader,
    };
    worker::run(worker::Mode::Read, &request, artwork, cancel)?
        .map(|files| parse(files, reader))
        .transpose()
}

fn parse(files: worker::ReplyFiles, reader: Reader) -> Result<Outcome> {
    let reply: Reply = serde_json::from_slice(&files.json)?;
    if reply.version != VERSION {
        return Err("เวอร์ชันตัวอ่านต้นฉบับไม่ตรงกับโปรแกรม".into());
    }
    match (
        files.success,
        reply.text,
        reply.status,
        reply.language,
        reply.script,
        reply.error,
        reply.error_code,
        files.preview,
    ) {
        (true, Some(text), Some(status), Some(language), Some(script), None, None, Some(bytes))
            if document::valid_source_text(&text)
                && language.len() <= 128
                && script.len() <= 128
                && (matches!(status, ReadStatus::Empty) == text.trim().is_empty()) =>
        {
            let (w, h) = ImageReader::with_format(Cursor::new(&bytes), ImageFormat::Png)
                .into_dimensions()?;
            if w == 0 || h == 0 || w > 320 || h > 180 {
                return Err("ขนาดตัวอย่างกรอบจากตัวอ่านไม่ถูกต้อง".into());
            }
            let preview =
                image::load_from_memory_with_format(&bytes, ImageFormat::Png)?.into_rgba8();
            Ok(Outcome::Draft(Draft {
                text,
                language,
                preview,
            }))
        }
        (false, None, None, None, None, Some(error), None, None)
            if !error.is_empty() && error.len() <= 4096 =>
        {
            Err(error.into())
        }
        (
            false,
            None,
            None,
            None,
            None,
            Some(error),
            Some(ReadErrorCode::OneOcrSetupRequired),
            None,
        ) if reader == Reader::OneOcr && !error.is_empty() && error.len() <= 4096 => {
            Ok(Outcome::OneOcrSetupRequired(error))
        }
        _ => Err("ผลอ่านต้นฉบับไม่ถูกต้อง · งานเดิมยังอยู่".into()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::DynamicImage;

    #[test]
    fn setup_failure_only_blocks_the_explicit_one_ocr_route() -> Result<()> {
        let files = |code| worker::ReplyFiles {
            json: serde_json::to_vec(&serde_json::json!({
                "version": VERSION, "error": "Install Snipping Tool", "error_code": code
            }))
            .unwrap(),
            success: false,
            preview: None,
            ..Default::default()
        };
        assert!(matches!(
            parse(files(Some("one_ocr_setup_required")), Reader::OneOcr)?,
            Outcome::OneOcrSetupRequired(message) if message == "Install Snipping Tool"
        ));
        assert!(parse(files(Some("one_ocr_setup_required")), Reader::Local).is_err());
        assert_eq!(
            parse(files(None), Reader::OneOcr)
                .err()
                .unwrap()
                .to_string(),
            "Install Snipping Tool"
        );
        Ok(())
    }

    #[test]
    #[ignore = "requires MOXZK_RUST_DETECT_WORKER, MOXZK_TEST_OCR_IMAGE, MOXZK_TEST_AVALONIA_ROOT, OCR models and Windows OneOCR"]
    fn installed_reader_presets_keep_the_reference_text_and_provider() -> Result<()> {
        use crate::document::DetectionInfo;
        use std::path::PathBuf;
        use uuid::Uuid;

        let avalonia = PathBuf::from(
            std::env::var_os("MOXZK_TEST_AVALONIA_ROOT").ok_or("missing reference fixtures")?,
        );
        let english = PathBuf::from(
            std::env::var_os("MOXZK_TEST_OCR_IMAGE").ok_or("missing English fixture")?,
        );
        let check =
            |path: PathBuf, bounds, kind, reader, expected: &str, language: &str| -> Result<()> {
                let (width, height) = image::image_dimensions(&path)?;
                let [x, y, w, h]: [u32; 4] = bounds;
                let region = SourceRegion {
                    id: Uuid::new_v4(),
                    x,
                    y,
                    width: w,
                    height: h,
                    source: String::new(),
                    lettering_id: None,
                    detection: Some(DetectionInfo {
                        kind,
                        confidence: 1.0,
                        balloon: None,
                        text_shape: None,
                    }),
                };
                let artwork = std::fs::read(path)?;
                let draft = match run(
                    width,
                    height,
                    &region,
                    reader,
                    &artwork,
                    &AtomicBool::new(false),
                )? {
                    Some(Outcome::Draft(draft)) => draft,
                    Some(Outcome::OneOcrSetupRequired(error)) => return Err(error.into()),
                    None => return Err("reader cancelled unexpectedly".into()),
                };
                assert_eq!(draft.text, expected, "{reader:?}");
                assert!(
                    draft.language.ends_with(language),
                    "{reader:?}: {}",
                    draft.language
                );
                assert!(draft.preview.width() > 0 && draft.preview.height() > 0);
                Ok(())
            };
        check(
            avalonia.join("tests/fixtures/Image Japan/1.png"),
            [271, 55, 44, 92],
            RegionKind::Balloon,
            Reader::Japanese,
            "うわもう買ったん!?",
            "Japanese",
        )?;
        check(
            avalonia.join("tests/fixtures/Image Chinese/03_2.webp"),
            [617, 156, 123, 174],
            RegionKind::Balloon,
            Reader::Chinese,
            "哇哦",
            "Han",
        )?;
        check(
            english,
            [20, 40, 550, 100],
            RegionKind::Unknown,
            Reader::OneOcr,
            "ARE YOU AWAKE?",
            "OneOCR",
        )?;
        Ok(())
    }

    #[test]
    fn verifies_original_crop_preview_and_keeps_empty_drafts_editable() -> Result<()> {
        let make = |text: &str, status: &str, width| -> Result<worker::ReplyFiles> {
            let mut png = Cursor::new(Vec::new());
            DynamicImage::new_rgba8(width, 20).write_to(&mut png, ImageFormat::Png)?;
            let json = serde_json::json!({
                "version":VERSION, "text":text, "status":status, "language":"Latin", "script":"Latin"
            });
            Ok(worker::ReplyFiles {
                json: json.to_string().into_bytes(),
                success: true,
                preview: Some(png.into_inner()),
                ..Default::default()
            })
        };
        assert!(
            matches!(parse(make("", "empty", 40)?, Reader::Local)?, Outcome::Draft(draft) if draft.text.is_empty())
        );
        assert!(parse(make("", "readable", 40)?, Reader::Local).is_err());
        assert!(parse(make("text", "readable", 321)?, Reader::Local).is_err());
        assert!(parse(make(&"😀".repeat(10001), "readable", 40)?, Reader::Local).is_err());
        Ok(())
    }
}
