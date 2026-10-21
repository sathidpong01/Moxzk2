//! Windows worker ownership: atomic job assignment, suspended startup and bounded cancellation.

use anyhow::{Context, Result, ensure};
use std::{
    ffi::OsStr,
    os::windows::{
        ffi::OsStrExt,
        io::{AsRawHandle, FromRawHandle, OwnedHandle},
    },
    path::Path,
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::{WAIT_OBJECT_0, WAIT_TIMEOUT},
    System::{
        JobObjects::{
            CreateJobObjectW, JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
            JOBOBJECT_EXTENDED_LIMIT_INFORMATION, JobObjectExtendedLimitInformation,
            SetInformationJobObject, TerminateJobObject,
        },
        Threading::{
            CREATE_NO_WINDOW, CREATE_SUSPENDED, CreateProcessW, DeleteProcThreadAttributeList,
            EXTENDED_STARTUPINFO_PRESENT, GetExitCodeProcess, InitializeProcThreadAttributeList,
            PROC_THREAD_ATTRIBUTE_JOB_LIST, PROCESS_INFORMATION, ResumeThread, STARTUPINFOEXW,
            UpdateProcThreadAttribute, WaitForSingleObject,
        },
    },
};

const CLEANUP_MS: u32 = 5000;

fn checked(success: i32, operation: &str) -> Result<()> {
    ensure!(
        success != 0,
        "{operation}: {}",
        std::io::Error::last_os_error()
    );
    Ok(())
}

fn job() -> Result<OwnedHandle> {
    // SAFETY: null security/name creates an unnamed, non-inheritable job.
    let raw = unsafe { CreateJobObjectW(std::ptr::null(), std::ptr::null()) };
    ensure!(
        !raw.is_null(),
        "CreateJobObjectW: {}",
        std::io::Error::last_os_error()
    );
    // SAFETY: successful CreateJobObjectW transfers one valid handle to this owner.
    let job = unsafe { OwnedHandle::from_raw_handle(raw) };
    let mut limits = JOBOBJECT_EXTENDED_LIMIT_INFORMATION::default();
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
    // SAFETY: live owned handle; pointer/size match the SDK structure.
    checked(
        unsafe {
            SetInformationJobObject(
                job.as_raw_handle(),
                JobObjectExtendedLimitInformation,
                (&limits as *const JOBOBJECT_EXTENDED_LIMIT_INFORMATION).cast(),
                std::mem::size_of_val(&limits) as u32,
            )
        },
        "SetInformationJobObject",
    )?;
    Ok(job)
}

// Pointer-aligned backing storage stays allocated until DeleteProcThreadAttributeList.
struct Attributes(Vec<usize>);

impl Attributes {
    fn new() -> Result<Self> {
        let mut bytes = 0;
        // SAFETY: null list queries the required size; failure is expected on this first call.
        unsafe { InitializeProcThreadAttributeList(std::ptr::null_mut(), 1, 0, &mut bytes) };
        ensure!(
            bytes > 0,
            "InitializeProcThreadAttributeList size: {}",
            std::io::Error::last_os_error()
        );
        let mut storage = vec![0usize; bytes.div_ceil(std::mem::size_of::<usize>())];
        // SAFETY: pointer-aligned storage has at least the returned byte count.
        checked(
            unsafe {
                InitializeProcThreadAttributeList(storage.as_mut_ptr().cast(), 1, 0, &mut bytes)
            },
            "InitializeProcThreadAttributeList",
        )?;
        Ok(Self(storage))
    }
    fn pointer(&mut self) -> *mut std::ffi::c_void {
        self.0.as_mut_ptr().cast()
    }
}

impl Drop for Attributes {
    fn drop(&mut self) {
        // SAFETY: initialized list remains in its original allocation until this call completes.
        unsafe { DeleteProcThreadAttributeList(self.pointer()) };
    }
}

fn wide(value: &OsStr) -> Result<Vec<u16>> {
    let mut units: Vec<u16> = value.encode_wide().collect();
    ensure!(!units.contains(&0), "process path/argument contains NUL");
    units.push(0);
    Ok(units)
}

// Windows CRT argument rules, also used by Rust's executable argument reader.
fn quote(value: &OsStr, command: &mut Vec<u16>) -> Result<()> {
    let units = wide(value)?;
    command.push(b'"' as u16);
    let mut slashes = 0;
    for &unit in &units[..units.len() - 1] {
        if unit == b'\\' as u16 {
            slashes += 1;
            continue;
        }
        command.extend(std::iter::repeat_n(
            b'\\' as u16,
            if unit == b'"' as u16 {
                slashes * 2 + 1
            } else {
                slashes
            },
        ));
        slashes = 0;
        command.push(unit);
    }
    command.extend(std::iter::repeat_n(b'\\' as u16, slashes * 2));
    command.push(b'"' as u16);
    Ok(())
}

#[derive(Debug, PartialEq, Eq)]
pub enum Outcome {
    Completed,
    Cancelled,
    TimedOut,
    Failed(u32),
}

/// Owns a process and its non-inheritable kill-on-close job. Drop kills the job and waits.
pub struct Worker {
    process: OwnedHandle,
    job: Option<OwnedHandle>,
}

impl Worker {
    /// Starts hidden and suspended, assigns the job atomically during creation, then resumes.
    /// Requires Windows 10+; failure never falls back to an uncontained process.
    pub fn start(executable: &Path, arguments: &[&OsStr]) -> Result<Self> {
        Self::start_with(executable, arguments, |_, _| Ok(()))
    }

    fn start_with(
        executable: &Path,
        arguments: &[&OsStr],
        before_resume: impl FnOnce(&Self, &OwnedHandle) -> Result<()>,
    ) -> Result<Self> {
        let application = wide(executable.as_os_str())?;
        let mut command = Vec::new();
        quote(executable.as_os_str(), &mut command)?;
        for argument in arguments {
            command.push(b' ' as u16);
            quote(argument, &mut command)?;
        }
        command.push(0);
        ensure!(
            command.len() <= 32767,
            "process command exceeds Windows limit"
        );
        let job = job()?;
        // Attribute values must outlive the list (including its destructor).
        let job_handles = [job.as_raw_handle()];
        let mut attributes = Attributes::new()?;
        // SAFETY: live initialized list and one live job handle, retained through list destruction.
        checked(
            unsafe {
                UpdateProcThreadAttribute(
                    attributes.pointer(),
                    0,
                    PROC_THREAD_ATTRIBUTE_JOB_LIST as usize,
                    job_handles.as_ptr().cast(),
                    std::mem::size_of_val(&job_handles),
                    std::ptr::null_mut(),
                    std::ptr::null(),
                )
            },
            "UpdateProcThreadAttribute job list",
        )?;
        let mut startup = STARTUPINFOEXW::default();
        startup.StartupInfo.cb = std::mem::size_of_val(&startup) as u32;
        startup.lpAttributeList = attributes.pointer();
        let mut information = PROCESS_INFORMATION::default();
        // SAFETY: NUL-terminated application and mutable command, valid extended startup/list,
        // null environment/cwd inherit these only; FALSE prevents inheriting job/process handles.
        checked(
            unsafe {
                CreateProcessW(
                    application.as_ptr(),
                    command.as_mut_ptr(),
                    std::ptr::null(),
                    std::ptr::null(),
                    0,
                    CREATE_SUSPENDED | CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT,
                    std::ptr::null(),
                    std::ptr::null(),
                    &startup.StartupInfo,
                    &mut information,
                )
            },
            "CreateProcessW suspended worker",
        )?;
        drop(attributes);
        // SAFETY: successful creation transfers ownership of both returned handles exactly once.
        let process = unsafe { OwnedHandle::from_raw_handle(information.hProcess) };
        let thread = unsafe { OwnedHandle::from_raw_handle(information.hThread) };
        let worker = Self {
            process,
            job: Some(job),
        };
        before_resume(&worker, &thread)?;
        // SAFETY: live primary-thread handle of our new suspended worker.
        let count = unsafe { ResumeThread(thread.as_raw_handle()) };
        ensure!(
            count != u32::MAX,
            "ResumeThread: {}",
            std::io::Error::last_os_error()
        );
        ensure!(count == 1, "unexpected worker suspend count: {count}");
        Ok(worker)
    }

    fn exited(&self, milliseconds: u32) -> Result<bool> {
        // SAFETY: owned process handle remains live for this wait.
        let status = unsafe { WaitForSingleObject(self.process.as_raw_handle(), milliseconds) };
        ensure!(
            status == WAIT_OBJECT_0 || status == WAIT_TIMEOUT,
            "WaitForSingleObject: {}",
            std::io::Error::last_os_error()
        );
        Ok(status == WAIT_OBJECT_0)
    }

    fn terminate(&self) -> Result<()> {
        let job = self.job.as_ref().context("worker has no job")?;
        // SAFETY: our job handle is valid and has termination rights; terminate descendants too.
        checked(
            unsafe { TerminateJobObject(job.as_raw_handle(), 1) },
            "TerminateJobObject",
        )?;
        ensure!(
            self.exited(CLEANUP_MS)?,
            "terminated worker did not exit within 5 seconds"
        );
        Ok(())
    }

    /// Polls caller cancellation every 25ms; kills/reaps before reporting timeout or cancellation.
    /// Cancellation wins over a simultaneous exit, so callers must not publish that result.
    pub fn wait(&self, deadline: Duration, mut cancelled: impl FnMut() -> bool) -> Result<Outcome> {
        let started = Instant::now();
        loop {
            if cancelled() {
                self.terminate()?;
                return Ok(Outcome::Cancelled);
            }
            if self.exited(0)? {
                let mut code = 0;
                // SAFETY: exited process remains owned; output points to a live u32.
                checked(
                    unsafe { GetExitCodeProcess(self.process.as_raw_handle(), &mut code) },
                    "GetExitCodeProcess",
                )?;
                return Ok(if code == 0 {
                    Outcome::Completed
                } else {
                    Outcome::Failed(code)
                });
            }
            if started.elapsed() >= deadline {
                self.terminate()?;
                return Ok(Outcome::TimedOut);
            }
            self.exited(25)?;
        }
    }
}

impl Drop for Worker {
    fn drop(&mut self) {
        // Close the job first even after normal completion, to terminate any remaining descendants.
        drop(self.job.take());
        let _ = self.exited(CLEANUP_MS);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use anyhow::bail;
    use windows_sys::Win32::System::{JobObjects::IsProcessInJob, Threading::TerminateProcess};

    fn shell(script: &str) -> Result<Worker> {
        let executable = std::env::var_os("SystemRoot").context("SystemRoot")?;
        Worker::start(
            &Path::new(&executable).join("System32/WindowsPowerShell/v1.0/powershell.exe"),
            &[
                OsStr::new("-NoProfile"),
                OsStr::new("-NonInteractive"),
                OsStr::new("-Command"),
                OsStr::new(script),
            ],
        )
    }

    fn stopped(handle: &OwnedHandle) -> bool {
        // SAFETY: independent duplicate remains live after Worker destruction.
        unsafe { WaitForSingleObject(handle.as_raw_handle(), CLEANUP_MS) == WAIT_OBJECT_0 }
    }

    #[test]
    fn timeout_terminates_and_reaps_real_worker() -> Result<()> {
        let worker = shell("Start-Sleep -Seconds 30")?;
        assert_eq!(
            worker.wait(Duration::from_millis(100), || false)?,
            Outcome::TimedOut
        );
        assert!(worker.exited(0)?);
        Ok(())
    }

    #[test]
    fn cancellation_terminates_and_reaps_then_next_job_succeeds() -> Result<()> {
        let worker = shell("Start-Sleep -Seconds 30")?;
        let began = Instant::now();
        assert_eq!(
            worker.wait(Duration::from_secs(5), || began.elapsed()
                >= Duration::from_millis(100))?,
            Outcome::Cancelled
        );
        assert!(worker.exited(0)?);
        assert_eq!(
            shell("exit 0")?.wait(Duration::from_secs(10), || false)?,
            Outcome::Completed
        );
        Ok(())
    }

    #[test]
    fn abrupt_worker_death_is_reported_then_next_job_succeeds() -> Result<()> {
        let worker = shell("Start-Sleep -Seconds 30")?;
        // SAFETY: valid owned process; forced termination exercises abrupt exit without a WER dialog.
        checked(
            unsafe { TerminateProcess(worker.process.as_raw_handle(), 0xc0000005) },
            "terminate fixture",
        )?;
        assert_eq!(
            worker.wait(Duration::from_secs(5), || false)?,
            Outcome::Failed(0xc0000005)
        );
        assert_eq!(
            shell("exit 0")?.wait(Duration::from_secs(10), || false)?,
            Outcome::Completed
        );
        Ok(())
    }

    #[test]
    fn job_is_assigned_while_primary_thread_is_still_suspended() -> Result<()> {
        let executable = std::env::var_os("SystemRoot").context("SystemRoot")?;
        let executable =
            Path::new(&executable).join("System32/WindowsPowerShell/v1.0/powershell.exe");
        let mut duplicate = None;
        let operation = Worker::start_with(
            &executable,
            &[OsStr::new("-Command"), OsStr::new("exit 0")],
            |worker, thread| {
                let mut assigned = 0;
                let job = worker.job.as_ref().context("fixture job")?;
                // SAFETY: both owned handles are valid; assigned points to a live BOOL.
                checked(
                    unsafe {
                        IsProcessInJob(
                            worker.process.as_raw_handle(),
                            job.as_raw_handle(),
                            &mut assigned,
                        )
                    },
                    "IsProcessInJob",
                )?;
                assert_ne!(assigned, 0);
                assert!(!worker.exited(100)?);
                // SAFETY: fresh primary thread is suspended; suspend increments solely to measure count.
                let count = unsafe {
                    windows_sys::Win32::System::Threading::SuspendThread(thread.as_raw_handle())
                };
                assert_eq!(count, 1);
                duplicate = Some(worker.process.try_clone()?);
                bail!("fixture error before resume")
            },
        );
        assert!(operation.is_err());
        assert!(stopped(&duplicate.context("fixture process duplicate")?));
        Ok(())
    }

    #[test]
    fn job_close_and_early_error_terminate_real_processes() -> Result<()> {
        let mut worker = shell("Start-Sleep -Seconds 30")?;
        drop(worker.job.take());
        assert!(worker.exited(CLEANUP_MS)?);
        let worker = shell("Start-Sleep -Seconds 30")?;
        let duplicate = worker.process.try_clone()?;
        let operation = move || -> Result<()> {
            let _worker = worker;
            bail!("fixture error after resume")
        };
        assert!(operation().is_err());
        assert!(stopped(&duplicate));
        Ok(())
    }

    #[test]
    fn missing_executable_returns_creation_error() {
        assert!(Worker::start(Path::new("Z:/nonexistent-oneocr-fixture.exe"), &[]).is_err());
    }

    #[test]
    fn quote_preserves_empty_unicode_quotes_and_trailing_slashes() -> Result<()> {
        let mut command = Vec::new();
        quote(OsStr::new(""), &mut command)?;
        quote(OsStr::new("ไทย a\\\"b\\"), &mut command)?;
        assert_eq!(String::from_utf16(&command)?, "\"\"\"ไทย a\\\\\\\"b\\\\\"");
        assert!(quote(OsStr::new("a\0b"), &mut command).is_err());
        Ok(())
    }
}
