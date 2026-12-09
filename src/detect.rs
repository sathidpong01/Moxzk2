use crate::document::{DetectionInfo, PixelRect, Result};
use crate::worker::{self, VERSION};
use serde::{Deserialize, Serialize};
use std::sync::atomic::AtomicBool;

pub const MAX_CANDIDATES: usize = 256;

#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Request {
    pub version: u32,
    pub width: u32,
    pub height: u32,
    pub regions: Vec<PixelRect>,
}

impl Request {
    pub fn new(width: u32, height: u32, regions: Vec<PixelRect>) -> Self {
        Self {
            version: VERSION,
            width,
            height,
            regions,
        }
    }
}

#[derive(Clone, Copy, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Candidate {
    pub bounds: PixelRect,
    pub detection: DetectionInfo,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Reply {
    version: u32,
    candidates: Option<Vec<Candidate>>,
    error: Option<String>,
}

pub fn run(request: &Request, artwork: &[u8], cancel: &AtomicBool) -> Result<Vec<Candidate>> {
    let Some(reply) = worker::run(worker::Mode::Detect, request, artwork, cancel)? else {
        return Ok(Vec::new());
    };
    parse_reply(&reply.json, request, reply.success)
}

fn parse_reply(bytes: &[u8], request: &Request, success: bool) -> Result<Vec<Candidate>> {
    let reply: Reply = serde_json::from_slice(bytes)?;
    if reply.version != VERSION {
        return Err("เวอร์ชันตัวตรวจจับไม่ตรงกับโปรแกรม".into());
    }
    match (success, reply.candidates, reply.error) {
        (true, Some(candidates), None)
            if candidates.len() <= MAX_CANDIDATES
                && candidates.iter().all(|candidate| {
                    candidate.bounds.within(request.width, request.height)
                        && candidate.detection.valid(
                            candidate.bounds,
                            request.width,
                            request.height,
                        )
                }) =>
        {
            Ok(candidates)
        }
        (false, None, Some(error)) if !error.is_empty() && error.len() <= 4096 => Err(error.into()),
        _ => Err("ผลตรวจจับไม่ถูกต้อง · งานเดิมยังอยู่".into()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reply_checks_version_geometry_metadata_and_worker_status() {
        let request = Request::new(120, 140, vec![]);
        let candidate = serde_json::json!({
            "bounds": {"x": 10, "y": 20, "width": 50, "height": 40},
            "detection": {"kind":"free_text", "confidence":0.48, "balloon":null,
                "text_shape":[{"x":10.0,"y":20.0},{"x":60.0,"y":20.0},{"x":60.0,"y":60.0},{"x":10.0,"y":60.0}]}
        });
        let mut reply = serde_json::json!({"version": VERSION, "candidates": [candidate]});
        let parse =
            |reply: &serde_json::Value| parse_reply(reply.to_string().as_bytes(), &request, true);
        assert_eq!(parse(&reply).unwrap().len(), 1);
        assert!(parse_reply(reply.to_string().as_bytes(), &request, false).is_err());
        reply["version"] = 2.into();
        assert!(parse(&reply).is_err());
        reply["version"] = VERSION.into();
        reply["candidates"][0]["detection"]["text_shape"][0]["x"] = 9.into();
        assert!(parse(&reply).is_err());
        reply["candidates"][0]["bounds"]["width"] = u32::MAX.into();
        assert!(parse(&reply).is_err());
    }
}
