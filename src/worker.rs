use crate::document::Result;
use serde::Serialize;
use std::{
    fs::File,
    io::Read,
    path::{Path, PathBuf},
    process::{Command, Stdio},
    sync::atomic::{AtomicBool, Ordering},
    thread,
    time::{Duration, Instant},
};

pub const VERSION: u32 = 1;
const MAX_REPLY: u64 = 512 * 1024;

pub enum Mode {
    Detect,
    Read,
    Clean(CleanMode),
}

pub enum CleanMode {
    Prepare,
    Suggest,
    Generate,
}

#[derive(Default)]
pub struct ReplyFiles {
    pub json: Vec<u8>,
    pub preview: Option<Vec<u8>>,
    pub success: bool,
    pub patch: Option<Vec<u8>>,
    pub mask: Option<Vec<u8>>,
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

pub fn run(
    mode: Mode,
    request: &impl Serialize,
    artwork: &[u8],
    cancel: &AtomicBool,
) -> Result<Option<ReplyFiles>> {
    run_with_files(mode, request, artwork, &[], cancel)
}

pub fn run_with_files(
    mode: Mode,
    request: &impl Serialize,
    artwork: &[u8],
    sidecars: &[(&str, &[u8])],
    cancel: &AtomicBool,
) -> Result<Option<ReplyFiles>> {
    if cancel.load(Ordering::Relaxed) {
        return Ok(None);
    }
    let worker = worker_path()?;
    if !worker.is_file() {
        return Err("ยังไม่พบ Moxzk.DetectWorker.exe · ดูวิธีเตรียมตัวประมวลผล ใน README".into());
    }
    let temp = tempfile::tempdir()?;
    let input = temp.path().join("request.json");
    let original = temp.path().join("artwork");
    let output = temp.path().join("reply.json");
    std::fs::write(&input, serde_json::to_vec(request)?)?;
    std::fs::write(&original, artwork)?;
    for (extension, bytes) in sidecars {
        if cancel.load(Ordering::Relaxed) {
            return Ok(None);
        }
        std::fs::write(input.with_extension(extension), bytes)?;
    }
    if cancel.load(Ordering::Relaxed) {
        return Ok(None);
    }

    let mut command = Command::new(worker);
    match mode {
        Mode::Detect => {}
        Mode::Read => {
            command.arg("--read");
        }
        Mode::Clean(_) => {
            command.arg("--clean");
        }
    }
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
    let timeout = Duration::from_secs(match mode {
        Mode::Detect => 300,
        Mode::Read | Mode::Clean(CleanMode::Suggest) => 120,
        Mode::Clean(CleanMode::Prepare) => 300,
        Mode::Clean(CleanMode::Generate) => 900,
    });
    let status = loop {
        if cancel.load(Ordering::Relaxed) || opened.elapsed() >= timeout {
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
                Ok(None)
            } else {
                Err("ประมวลผลเกินเวลาที่กำหนด".into())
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
    let json = read_limited(&output, MAX_REPLY)
        .map_err(|error| format!("ตัวประมวลผลไม่ส่งผลกลับ · {status} · {error}"))?;
    let mut reply = ReplyFiles {
        json,
        success: status.success(),
        ..Default::default()
    };
    if reply.success {
        match mode {
            Mode::Detect => {}
            Mode::Read => {
                reply.preview = Some(read_limited(&output.with_extension("png"), MAX_REPLY)?)
            }
            Mode::Clean(CleanMode::Prepare) => {
                reply.preview = Some(read_limited(
                    &output.with_extension("png"),
                    8 * 1024 * 1024,
                )?);
            }
            Mode::Clean(CleanMode::Suggest) => {
                reply.mask = Some(read_limited(&output.with_extension("mask"), 1024 * 1024)?);
            }
            Mode::Clean(CleanMode::Generate) => {
                reply.preview = Some(read_limited(
                    &output.with_extension("png"),
                    8 * 1024 * 1024,
                )?);
                reply.patch = Some(read_limited(
                    &output.with_extension("patch.png"),
                    crate::clean_patch::MAX_PNG_BYTES as u64,
                )?);
            }
        }
    }
    Ok(Some(reply))
}

fn read_limited(path: &Path, max_bytes: u64) -> Result<Vec<u8>> {
    let mut bytes = Vec::new();
    File::open(path)?
        .take(max_bytes + 1)
        .read_to_end(&mut bytes)?;
    if bytes.len() as u64 > max_bytes {
        return Err("ผลประมวลผลมีขนาดเกินที่รองรับ".into());
    }
    Ok(bytes)
}
