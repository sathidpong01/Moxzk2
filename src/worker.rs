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
}

pub struct ReplyFiles {
    pub json: Vec<u8>,
    pub preview: Option<Vec<u8>>,
    pub success: bool,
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
    if cancel.load(Ordering::Relaxed) {
        return Ok(None);
    }

    let mut command = Command::new(worker);
    if matches!(mode, Mode::Read) {
        command.arg("--read");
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
        Mode::Read => 120,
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
    let json = read_limited(&output)
        .map_err(|error| format!("ตัวประมวลผลไม่ส่งผลกลับ · {status} · {error}"))?;
    let preview = if status.success() && matches!(mode, Mode::Read) {
        Some(read_limited(&output.with_extension("png"))?)
    } else {
        None
    };
    Ok(Some(ReplyFiles {
        json,
        preview,
        success: status.success(),
    }))
}

fn read_limited(path: &Path) -> Result<Vec<u8>> {
    let mut bytes = Vec::new();
    File::open(path)?
        .take(MAX_REPLY + 1)
        .read_to_end(&mut bytes)?;
    if bytes.len() as u64 > MAX_REPLY {
        return Err("ผลประมวลผลมีขนาดเกินที่รองรับ".into());
    }
    Ok(bytes)
}
