use crate::document::{DetectionInfo, PixelRect, Result};
use serde::{Deserialize, Serialize};
use std::{
    fs::File,
    io::Read,
    path::PathBuf,
    process::{Command, Stdio},
    sync::atomic::{AtomicBool, Ordering},
    thread,
    time::{Duration, Instant},
};

pub const MAX_CANDIDATES: usize = 256;
const VERSION: u32 = 1;
const MAX_REPLY: u64 = 512 * 1024;

#[derive(Serialize)]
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

#[derive(Clone, Copy, Debug, Deserialize)]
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

fn worker_path() -> Result<PathBuf> {
    if let Some(explicit) = std::env::var_os("MOXZK_RUST_DETECT_WORKER") {
        return Ok(PathBuf::from(explicit));
    }
    let binary = std::env::current_exe()?;
    Ok(binary
        .with_file_name("detect-worker")
        .join("Moxzk.DetectWorker.exe"))
}

pub fn run(request: &Request, artwork: &[u8], cancel: &AtomicBool) -> Result<Vec<Candidate>> {
    let worker = worker_path()?;
    if !worker.is_file() {
        return Err("ยังไม่พบ Moxzk.DetectWorker.exe · ดูวิธีเตรียม Detect ใน README".into());
    }
    let temp = tempfile::tempdir()?;
    let input = temp.path().join("request.json");
    let original = temp.path().join("artwork");
    let output = temp.path().join("reply.json");
    std::fs::write(&input, serde_json::to_vec(request)?)?;
    std::fs::write(&original, artwork)?;
    if cancel.load(Ordering::Relaxed) {
        return Ok(Vec::new());
    }

    let mut command = Command::new(worker);
    command
        .args([&input, &original, &output])
        .arg("--watch-parent")
        .stdin(Stdio::piped())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        command.creation_flags(0x08000000); // CREATE_NO_WINDOW
    }
    let mut child = command.spawn()?;
    let parent_signal = child.stdin.take();
    let opened = Instant::now();
    let status = loop {
        if cancel.load(Ordering::Relaxed) || opened.elapsed() >= Duration::from_secs(300) {
            // Closing the pipe lets Avalonia unwind ONNX and its atomic model installation.
            drop(parent_signal);
            let deadline = Instant::now() + Duration::from_secs(2);
            while child.try_wait()?.is_none() {
                if Instant::now() >= deadline {
                    let _ = child.kill();
                    child.wait()?;
                    break;
                }
                thread::sleep(Duration::from_millis(35));
            }
            return if cancel.load(Ordering::Relaxed) {
                Ok(Vec::new())
            } else {
                Err("ตรวจจับเกินเวลาที่กำหนด".into())
            };
        }
        match child.try_wait() {
            Ok(Some(status)) => break status,
            Ok(None) => thread::sleep(Duration::from_millis(35)),
            Err(error) => {
                let _ = child.kill();
                let _ = child.wait();
                return Err(error.into());
            }
        }
    };
    let mut reply = Vec::new();
    File::open(output)
        .map_err(|_| format!("ตัวตรวจจับไม่ส่งผลกลับ · {status}"))?
        .take(MAX_REPLY + 1)
        .read_to_end(&mut reply)?;
    parse_reply(&reply, request, status.success())
}

fn parse_reply(bytes: &[u8], request: &Request, success: bool) -> Result<Vec<Candidate>> {
    if bytes.len() as u64 > MAX_REPLY {
        return Err("ผลตรวจจับมีขนาดเกินที่รองรับ".into());
    }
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
