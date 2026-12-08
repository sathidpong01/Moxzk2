use super::{
    CleanMode, ReplyFiles, Result, hidden_command, read_limited, stage_files, stop_child,
    worker_path,
};
use serde::{Deserialize, Serialize};
use std::{
    fs::File,
    io::{self, Read, Write},
    path::Path,
    process::{Child, ChildStdin, Stdio},
    sync::{
        Arc, Mutex, TryLockError,
        atomic::{AtomicBool, Ordering},
        mpsc::{self, Receiver, RecvTimeoutError},
    },
    thread,
    time::{Duration, Instant},
};
use tempfile::{Builder, TempDir};

#[derive(Clone, Default)]
pub struct CleanWorker {
    prefer_gpu: bool,
    gpu_status: Arc<Mutex<Option<GpuStatus>>>,
    session: Arc<Mutex<Option<Session>>>,
}

#[derive(Clone, Debug, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct GpuStatus {
    pub ready: bool,
    pub installed: bool,
    pub message: String,
    #[serde(skip)]
    pub provider: Option<&'static str>,
}

impl CleanWorker {
    pub fn prefers_gpu(&self) -> bool {
        self.prefer_gpu
    }

    pub fn set_gpu_preference(&mut self, preferred: bool) {
        if self.prefer_gpu != preferred {
            self.release();
            self.prefer_gpu = preferred;
        }
    }

    pub fn gpu_status(&self) -> Option<GpuStatus> {
        self.gpu_status
            .lock()
            .ok()
            .and_then(|status| status.clone())
    }

    pub fn publish_gpu_status(&self, status: GpuStatus) {
        if self.prefer_gpu
            && let Ok(mut current) = self.gpu_status.lock()
        {
            *current = Some(status);
        }
    }

    pub fn run(
        &self,
        mode: CleanMode,
        request: &impl Serialize,
        artwork: &[u8],
        sidecars: &[(&str, &[u8])],
        cancel: &AtomicBool,
    ) -> Result<Option<ReplyFiles>> {
        self.execute(mode, request, JobSource::Bytes(artwork, sidecars), cancel)
    }

    pub fn models(
        &self,
        request: &impl Serialize,
        local_model: Option<&Path>,
        cancel: &AtomicBool,
    ) -> Result<Option<ReplyFiles>> {
        let source = local_model.map_or(JobSource::Bytes(&[], &[]), JobSource::ModelFile);
        self.execute(CleanMode::Models, request, source, cancel)
    }

    fn execute(
        &self,
        mode: CleanMode,
        request: &impl Serialize,
        source: JobSource<'_>,
        cancel: &AtomicBool,
    ) -> Result<Option<ReplyFiles>> {
        let mut session = loop {
            if cancel.load(Ordering::Relaxed) {
                return Ok(None);
            }
            match self.session.try_lock() {
                Ok(session) => break session,
                Err(TryLockError::WouldBlock) => thread::sleep(Duration::from_millis(25)),
                Err(TryLockError::Poisoned(_)) => return Err("ตัวประมวลผล Clean ไม่พร้อม".into()),
            }
        };
        if session.as_mut().is_some_and(|session| {
            session
                .child
                .try_wait()
                .is_ok_and(|status| status.is_some())
        }) {
            *session = None;
        }
        if session.is_none() {
            let Some(launched) = Session::start(self.prefer_gpu, cancel)? else {
                return Ok(None);
            };
            *session = Some(launched);
        }
        let result = session.as_mut().unwrap().run(mode, request, source, cancel);
        if !matches!(result, Ok(Some(_))) {
            // An interrupted exchange may still own native tensors or pipe replies.
            *session = None;
        }
        result
    }

    pub fn release(&mut self) {
        let replacement = Self {
            prefer_gpu: self.prefer_gpu,
            ..Self::default()
        };
        let worker = std::mem::replace(self, replacement);
        if !worker
            .session
            .try_lock()
            .is_ok_and(|session| session.is_none())
        {
            thread::spawn(move || drop(worker));
        }
    }

    #[cfg(test)]
    pub(crate) fn process_id(&self) -> Option<u32> {
        self.session
            .lock()
            .unwrap()
            .as_ref()
            .map(|session| session.child.id())
    }
}

enum JobSource<'a> {
    Bytes(&'a [u8], &'a [(&'a str, &'a [u8])]),
    ModelFile(&'a Path),
}

fn stage_model(
    directory: &Path,
    request: &impl Serialize,
    model: &Path,
    cancel: &AtomicBool,
) -> Result<bool> {
    const MAX_MODEL: u64 = 206_291_843;
    let mut input = File::open(model)?;
    let metadata = input.metadata()?;
    if !metadata.is_file() || !(1..=MAX_MODEL).contains(&metadata.len()) {
        return Err("ขนาดไฟล์โมเดลไม่ถูกต้อง".into());
    }
    std::fs::write(directory.join("request.json"), serde_json::to_vec(request)?)?;
    let mut output = File::create(directory.join("artwork"))?;
    let mut buffer = vec![0; 256 * 1024];
    let mut total = 0;
    while !cancel.load(Ordering::Relaxed) {
        let size = input.read(&mut buffer)?;
        if size == 0 {
            return Ok(true);
        }
        total += size as u64;
        if total > MAX_MODEL {
            return Err("ขนาดไฟล์โมเดลเกินขอบเขต".into());
        }
        output.write_all(&buffer[..size])?;
    }
    Ok(false)
}

struct Session {
    root: TempDir,
    child: Child,
    input: Option<ChildStdin>,
    replies: Receiver<io::Result<u8>>,
}

impl Session {
    fn start(prefer_gpu: bool, cancel: &AtomicBool) -> Result<Option<Self>> {
        let root = tempfile::tempdir()?;
        let program = worker_path()?;
        let mut command = hidden_command(program);
        command
            .arg("--clean-session")
            .arg(root.path().canonicalize()?);
        if prefer_gpu {
            command.arg("--gpu");
        }
        let mut child = command
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()?;
        let input = child.stdin.take();
        let mut output = child.stdout.take().expect("configured worker stdout");
        let (send, replies) = mpsc::sync_channel(2);
        thread::spawn(move || {
            let mut magic = [0u8; 4];
            let started = output.read_exact(&mut magic).and_then(|()| {
                if magic == *b"MZC1" {
                    Ok(b'R')
                } else {
                    Err(io::Error::new(
                        io::ErrorKind::InvalidData,
                        "invalid Clean worker version",
                    ))
                }
            });
            let failed = started.is_err();
            if send.send(started).is_err() || failed {
                return;
            }
            loop {
                let mut status = [0u8; 1];
                let result = output.read_exact(&mut status).map(|()| status[0]);
                let stopped = result.is_err();
                if send.send(result).is_err() || stopped {
                    break;
                }
            }
        });
        let session = Self {
            root,
            child,
            input,
            replies,
        };
        match session.wait(Duration::from_secs(10), cancel) {
            Ok(Some(b'R')) => Ok(Some(session)),
            Ok(None) => Ok(None),
            _ => Err("เปิดตัวประมวลผล Clean รุ่นนี้ไม่ได้ · ดูวิธี build ตัวประมวลผลใน README".into()),
        }
    }

    fn run(
        &mut self,
        mode: CleanMode,
        request: &impl Serialize,
        source: JobSource<'_>,
        cancel: &AtomicBool,
    ) -> Result<Option<ReplyFiles>> {
        let directory = Builder::new()
            .prefix("clean-")
            .rand_bytes(16)
            .tempdir_in(self.root.path())?;
        let staged = match source {
            JobSource::Bytes(artwork, sidecars) => {
                stage_files(directory.path(), request, artwork, sidecars, cancel)?
            }
            JobSource::ModelFile(path) => stage_model(directory.path(), request, path, cancel)?,
        };
        if !staged || cancel.load(Ordering::Relaxed) {
            return Ok(None);
        }
        let name = directory
            .path()
            .file_name()
            .and_then(|name| name.to_str())
            .ok_or("ไม่พบชื่อโฟลเดอร์งานลบข้อความ")?;
        writeln!(
            self.input.as_mut().expect("configured worker stdin"),
            "{name}"
        )?;
        let timeout = Duration::from_secs(match mode {
            CleanMode::Models => 3_600,
            CleanMode::ProbeGpu => 65,
            CleanMode::Prepare => 300,
            CleanMode::Suggest => 120,
            CleanMode::Generate => 900,
        });
        let success = match self.wait(timeout, cancel)? {
            Some(b'0') => true,
            Some(b'1') => false,
            None => return Ok(None),
            _ => return Err("สถานะจากตัวประมวลผล Clean ไม่ถูกต้อง".into()),
        };
        let output = directory.path().join("reply.json");
        let mut reply = ReplyFiles {
            json: read_limited(&output, super::MAX_REPLY)?,
            success,
            ..Default::default()
        };
        if success {
            match mode {
                CleanMode::Models | CleanMode::ProbeGpu => {}
                CleanMode::Prepare => {
                    reply.preview = Some(read_limited(
                        &output.with_extension("png"),
                        8 * 1024 * 1024,
                    )?);
                }
                CleanMode::Suggest => {
                    reply.mask = Some(read_limited(&output.with_extension("mask"), 1024 * 1024)?);
                }
                CleanMode::Generate => {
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

    fn wait(&self, timeout: Duration, cancel: &AtomicBool) -> Result<Option<u8>> {
        let start = Instant::now();
        loop {
            if cancel.load(Ordering::Relaxed) {
                return Ok(None);
            }
            let remaining = timeout.saturating_sub(start.elapsed());
            if remaining.is_zero() {
                return Err("ประมวลผลเกินเวลาที่กำหนด".into());
            }
            match self
                .replies
                .recv_timeout(remaining.min(Duration::from_millis(30)))
            {
                Ok(Ok(value)) => return Ok(Some(value)),
                Ok(Err(_)) | Err(RecvTimeoutError::Disconnected) => {
                    return Err("ตัวประมวลผล Clean หยุดทำงาน · ลองใหม่ได้".into());
                }
                Err(RecvTimeoutError::Timeout) => {}
            }
        }
    }
}

impl Drop for Session {
    fn drop(&mut self) {
        drop(self.input.take());
        let _ = stop_child(&mut self.child);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn cancelled_waiter_never_acquires_the_other_requests_session() {
        let worker = CleanWorker::default();
        let held = worker.session.lock().unwrap();
        let cancel = Arc::new(AtomicBool::new(false));
        let waiting = Arc::clone(&cancel);
        let subscriber = worker.clone();
        let (send, receive) = mpsc::channel();
        let (started, ready) = mpsc::channel();
        thread::spawn(move || {
            started.send(()).unwrap();
            let result = subscriber.run(CleanMode::Prepare, &json!({}), b"artwork", &[], &waiting);
            send.send(matches!(result, Ok(None))).unwrap();
        });
        ready.recv_timeout(Duration::from_secs(3)).unwrap();
        assert!(matches!(
            receive.recv_timeout(Duration::from_millis(60)),
            Err(RecvTimeoutError::Timeout)
        ));
        cancel.store(true, Ordering::Relaxed);
        assert!(receive.recv_timeout(Duration::from_secs(3)).unwrap());
        assert!(held.is_none());
    }

    #[test]
    #[ignore = "requires MOXZK_RUST_DETECT_WORKER and MOXZK_TEST_OCR_IMAGE"]
    fn a_closed_worker_is_replaced_on_the_next_request() -> Result<()> {
        use std::path::PathBuf;
        let path =
            PathBuf::from(std::env::var_os("MOXZK_TEST_OCR_IMAGE").ok_or("missing Clean fixture")?);
        let bytes = std::fs::read(path)?;
        let request = json!({
            "version": 1, "operation": "prepare", "width": 600, "height": 400,
            "kind": "unknown", "region": {"x": 20, "y": 40, "width": 550, "height": 100}
        });
        let worker = CleanWorker::default();
        let cancel = AtomicBool::new(false);
        let first = worker
            .run(CleanMode::Prepare, &request, &bytes, &[], &cancel)?
            .unwrap();
        assert!(first.success);
        {
            let mut process = worker.session.lock().unwrap();
            let session = process.as_mut().unwrap();
            drop(session.input.take());
            stop_child(&mut session.child)?;
            assert!(session.child.wait()?.success());
        }
        let recovered = worker
            .run(CleanMode::Prepare, &request, &bytes, &[], &cancel)?
            .unwrap();
        assert!(recovered.success);
        assert_eq!(first.json, recovered.json);
        assert_eq!(first.preview, recovered.preview);
        Ok(())
    }
}
