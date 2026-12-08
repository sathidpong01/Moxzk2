mod clean_session;
pub use clean_session::{CleanWorker, GpuStatus};

use crate::document::Result;
use serde::Serialize;
use std::{
    fs::File,
    io::Read,
    path::{Path, PathBuf},
    process::{Child, Command, Stdio},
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

pub enum CleanMode {
    Models,
    ProbeGpu,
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
        return checked_path(PathBuf::from(explicit));
    }
    let binary = std::env::current_exe()?;
    checked_path(
        binary
            .with_file_name("detect-worker")
            .join("Moxzk.DetectWorker.exe"),
    )
}

fn checked_path(path: PathBuf) -> Result<PathBuf> {
    if !path.is_file() {
        return Err("ยังไม่พบ Moxzk.DetectWorker.exe · ดูวิธีเตรียมตัวประมวลผลใน README".into());
    }
    Ok(path)
}

pub fn run(
    mode: Mode,
    request: &impl Serialize,
    artwork: &[u8],
    cancel: &AtomicBool,
) -> Result<Option<ReplyFiles>> {
    if cancel.load(Ordering::Relaxed) {
        return Ok(None);
    }
    let worker = worker_path()?;
    let temp = tempfile::tempdir()?;
    if !stage_files(temp.path(), request, artwork, &[], cancel)? {
        return Ok(None);
    }
    let input = temp.path().join("request.json");
    let original = temp.path().join("artwork");
    let output = temp.path().join("reply.json");
    let mut command = hidden_command(worker);
    if matches!(mode, Mode::Read) {
        command.arg("--read");
    }
    command
        .args([&input, &original, &output])
        .arg("--watch-parent")
        .stdin(Stdio::piped())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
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
            stop_child(&mut child)?;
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
    if reply.success && matches!(mode, Mode::Read) {
        reply.preview = Some(read_limited(&output.with_extension("png"), MAX_REPLY)?);
    }
    Ok(Some(reply))
}

fn stage_files(
    directory: &Path,
    request: &impl Serialize,
    artwork: &[u8],
    sidecars: &[(&str, &[u8])],
    cancel: &AtomicBool,
) -> Result<bool> {
    if cancel.load(Ordering::Relaxed) {
        return Ok(false);
    }
    let input = directory.join("request.json");
    std::fs::write(&input, serde_json::to_vec(request)?)?;
    std::fs::write(directory.join("artwork"), artwork)?;
    for (extension, bytes) in sidecars {
        if cancel.load(Ordering::Relaxed) {
            return Ok(false);
        }
        std::fs::write(input.with_extension(extension), bytes)?;
    }
    Ok(!cancel.load(Ordering::Relaxed))
}

fn hidden_command(program: PathBuf) -> Command {
    let command = Command::new(program);
    #[cfg(windows)]
    let command = {
        use std::os::windows::process::CommandExt;
        let mut command = command;
        command.creation_flags(0x08000000); // CREATE_NO_WINDOW
        command
    };
    command
}

fn stop_child(child: &mut Child) -> std::io::Result<()> {
    let deadline = Instant::now() + Duration::from_secs(2);
    loop {
        match child.try_wait() {
            Ok(Some(_)) => return Ok(()),
            Ok(None) if Instant::now() < deadline => thread::sleep(Duration::from_millis(35)),
            result => {
                let _ = child.kill();
                child.wait()?;
                return result.map(|_| ());
            }
        }
    }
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
