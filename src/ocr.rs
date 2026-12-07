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
    reader: &'static str,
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

pub fn run(
    width: u32,
    height: u32,
    region: &SourceRegion,
    artwork: &[u8],
    cancel: &AtomicBool,
) -> Result<Option<Draft>> {
    let request = Request {
        version: VERSION,
        width,
        height,
        region: region.bounds(),
        kind: region
            .detection
            .map_or(RegionKind::Unknown, |info| info.kind),
        text_shape: region.detection.and_then(|info| info.text_shape),
        reader: "local",
    };
    worker::run(worker::Mode::Read, &request, artwork, cancel)?
        .map(parse)
        .transpose()
}

fn parse(files: worker::ReplyFiles) -> Result<Draft> {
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
        files.preview,
    ) {
        (true, Some(text), Some(status), Some(language), Some(script), None, Some(bytes))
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
            Ok(Draft {
                text,
                language,
                preview,
            })
        }
        (false, None, None, None, None, Some(error), None)
            if !error.is_empty() && error.len() <= 4096 =>
        {
            Err(error.into())
        }
        _ => Err("ผลอ่านต้นฉบับไม่ถูกต้อง · งานเดิมยังอยู่".into()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use image::DynamicImage;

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
            })
        };
        assert!(parse(make("", "empty", 40)?)?.text.is_empty());
        assert!(parse(make("", "readable", 40)?).is_err());
        assert!(parse(make("text", "readable", 321)?).is_err());
        assert!(parse(make(&"😀".repeat(10001), "readable", 40)?).is_err());
        Ok(())
    }
}
