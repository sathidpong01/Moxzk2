//! Windows installed-service discovery with no shell, visible window or model call.
use crate::{TranslationError, check_cancel};
#[cfg(test)]
use std::{net::TcpStream, thread, time::Instant};
use std::{
    net::{Ipv4Addr, SocketAddr},
    path::{Path, PathBuf},
    sync::atomic::AtomicBool,
    time::Duration,
};

static START_LOCK: tokio::sync::Mutex<()> = tokio::sync::Mutex::const_new(());
#[cfg(test)]
fn ready(address: SocketAddr) -> bool {
    TcpStream::connect_timeout(&address, Duration::from_millis(100)).is_ok()
}

fn find_executable(local_app_data: Option<&Path>, paths: &[PathBuf]) -> Option<PathBuf> {
    if let Some(base) = local_app_data {
        let installed = base.join("Programs/Ollama/ollama.exe");
        if installed.is_file() {
            return Some(installed);
        }
    }
    paths
        .iter()
        .map(|p| p.join("ollama.exe"))
        .find(|p| p.is_file())
}

#[cfg(test)]
fn wait_for_listener(
    address: SocketAddr,
    deadline: Instant,
    cancel: &AtomicBool,
) -> Result<(), TranslationError> {
    loop {
        check_cancel(cancel)?;
        if ready(address) {
            return Ok(());
        }
        if Instant::now() >= deadline {
            return Err(TranslationError::StartupTimeout);
        }
        thread::sleep(Duration::from_millis(50));
    }
}

pub(crate) async fn ensure_local_service(cancel: &AtomicBool) -> Result<(), TranslationError> {
    let address = SocketAddr::from((Ipv4Addr::LOCALHOST, 11434));
    check_cancel(cancel)?;
    if tokio::time::timeout(
        Duration::from_millis(100),
        tokio::net::TcpStream::connect(address),
    )
    .await
    .is_ok_and(|r| r.is_ok())
    {
        return Ok(());
    }
    let _guard = START_LOCK.lock().await;
    check_cancel(cancel)?;
    if tokio::time::timeout(
        Duration::from_millis(100),
        tokio::net::TcpStream::connect(address),
    )
    .await
    .is_ok_and(|r| r.is_ok())
    {
        return Ok(());
    }
    let local = std::env::var_os("LOCALAPPDATA").map(PathBuf::from);
    let paths = std::env::var_os("PATH")
        .map(|p| std::env::split_paths(&p).collect::<Vec<_>>())
        .unwrap_or_default();
    let executable =
        find_executable(local.as_deref(), &paths).ok_or(TranslationError::LocalUnavailable)?;
    launch(&executable)?;
    let deadline = tokio::time::Instant::now() + Duration::from_secs(10);
    loop {
        check_cancel(cancel)?;
        if tokio::time::timeout(
            Duration::from_millis(100),
            tokio::net::TcpStream::connect(address),
        )
        .await
        .is_ok_and(|r| r.is_ok())
        {
            return Ok(());
        }
        if tokio::time::Instant::now() >= deadline {
            return Err(TranslationError::StartupTimeout);
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
}

#[cfg(windows)]
#[allow(
    unsafe_code,
    reason = "CreateProcessW is required to disable all inherited handles"
)]
fn launch(executable: &Path) -> Result<(), TranslationError> {
    use std::{ffi::OsString, os::windows::ffi::OsStrExt, ptr};
    use windows_sys::Win32::{
        Foundation::CloseHandle,
        Globalization::{CSTR_EQUAL, CompareStringOrdinal},
        System::Threading::{
            CREATE_NO_WINDOW, CREATE_UNICODE_ENVIRONMENT, CreateProcessW, PROCESS_INFORMATION,
            STARTUPINFOW,
        },
    };
    let mut application: Vec<u16> = executable.as_os_str().encode_wide().collect();
    if application.contains(&0) || application.contains(&u16::from(b'"')) {
        return Err(TranslationError::LocalUnavailable);
    }
    let mut command = vec![u16::from(b'"')];
    command.extend_from_slice(&application);
    command.extend("\" serve\0".encode_utf16());
    application.push(0);
    let mut variables: Vec<_> = std::env::vars_os()
        .filter(|(key, _)| !key.to_string_lossy().eq_ignore_ascii_case("OLLAMA_HOST"))
        .collect();
    variables.push((
        OsString::from("OLLAMA_HOST"),
        OsString::from("127.0.0.1:11434"),
    ));
    variables.sort_by(|(left, _), (right, _)| {
        let left: Vec<_> = left.encode_wide().collect();
        let right: Vec<_> = right.encode_wide().collect();
        // SAFETY: borrowed UTF-16 buffers have explicit lengths; OS environment keys fit i32.
        unsafe {
            CompareStringOrdinal(
                left.as_ptr(),
                left.len() as i32,
                right.as_ptr(),
                right.len() as i32,
                1,
            )
        }
        .cmp(&CSTR_EQUAL)
    });
    let mut environment = Vec::<u16>::new();
    for (key, value) in variables {
        environment.extend(key.encode_wide());
        environment.push(u16::from(b'='));
        environment.extend(value.encode_wide());
        environment.push(0);
    }
    environment.push(0);
    let startup = STARTUPINFOW {
        cb: std::mem::size_of::<STARTUPINFOW>() as u32,
        ..Default::default()
    };
    let mut process = PROCESS_INFORMATION::default();
    // SAFETY: NUL-terminated UTF-16 buffers and initialized structs live through the call.
    // No inherited handles or console: a persistent daemon must not hold the app's capture pipes.
    let created = unsafe {
        CreateProcessW(
            application.as_ptr(),
            command.as_mut_ptr(),
            ptr::null(),
            ptr::null(),
            0,
            CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT,
            environment.as_ptr().cast(),
            ptr::null(),
            &startup,
            &mut process,
        )
    };
    if created == 0 {
        return Err(TranslationError::LocalUnavailable);
    }
    // SAFETY: success transfers these two valid handles to us; closing them leaves Ollama running.
    unsafe {
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
    }
    Ok(())
}
#[cfg(not(windows))]
fn launch(_executable: &Path) -> Result<(), TranslationError> {
    Err(TranslationError::LocalUnavailable)
}

#[cfg(test)]
mod tests {
    #![expect(clippy::unwrap_used, reason = "Local readiness fixtures fail loudly")]
    use super::*;
    use std::net::TcpListener;
    #[test]
    fn missing_installation_is_truthful_without_launch() {
        assert!(find_executable(None, &[]).is_none());
    }
    #[cfg(windows)]
    #[test]
    fn detached_launch_fixture() {
        if std::env::var_os("MOXZK_LAUNCH_REPORT").is_some() {
            launch(&std::env::current_exe().unwrap()).unwrap();
        }
    }
    #[cfg(windows)]
    #[test]
    fn serve_fixture() {
        let Some(report) = std::env::var_os("MOXZK_LAUNCH_REPORT") else {
            return;
        };
        assert_eq!(std::env::var("OLLAMA_HOST").unwrap(), "127.0.0.1:11434");
        assert_eq!(
            std::env::var("MOXZK_INHERITED_UNICODE").unwrap(),
            "ไทย proxy auth"
        );
        std::fs::write(report, "daemon running").unwrap();
        thread::sleep(Duration::from_secs(4));
    }
    #[cfg(windows)]
    #[test]
    fn detached_launch_releases_capture_pipes_and_keeps_environment() {
        assert!(
            std::env::var_os("MOXZK_LAUNCH_REPORT").is_none(),
            "never recurse inside the fake daemon"
        );
        let report =
            std::env::temp_dir().join(format!("moxzk launch ไทย {}.txt", std::process::id()));
        let _ = std::fs::remove_file(&report);
        let start = Instant::now();
        let output = std::process::Command::new(std::env::current_exe().unwrap())
            .args([
                "--exact",
                "service::local::tests::detached_launch_fixture",
                "--nocapture",
            ])
            .env("MOXZK_LAUNCH_REPORT", &report)
            .env("MOXZK_INHERITED_UNICODE", "ไทย proxy auth")
            .env("OLLAMA_HOST", "unwanted.example:9999")
            .output()
            .unwrap();
        assert!(output.status.success(), "{output:?}");
        assert!(
            start.elapsed() < Duration::from_secs(2),
            "daemon retained capture pipes"
        );
        while !report.is_file() && start.elapsed() < Duration::from_secs(2) {
            thread::sleep(Duration::from_millis(10));
        }
        assert_eq!(std::fs::read_to_string(&report).unwrap(), "daemon running");
        std::fs::remove_file(report).unwrap();
        assert_eq!(
            launch(Path::new("Z:\\missing-moxzk-ollama.exe")),
            Err(TranslationError::LocalUnavailable)
        );
        assert_eq!(
            launch(Path::new("bad\0path")),
            Err(TranslationError::LocalUnavailable)
        );
    }
    #[test]
    fn listener_readiness_timeout_and_cancellation_are_bounded() {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let address = listener.local_addr().unwrap();
        assert!(
            wait_for_listener(
                address,
                Instant::now() + Duration::from_millis(100),
                &AtomicBool::new(false)
            )
            .is_ok()
        );
        drop(listener);
        assert_eq!(
            wait_for_listener(
                address,
                Instant::now() + Duration::from_millis(100),
                &AtomicBool::new(false)
            ),
            Err(TranslationError::StartupTimeout)
        );
        assert_eq!(
            wait_for_listener(
                address,
                Instant::now() + Duration::from_secs(10),
                &AtomicBool::new(true)
            ),
            Err(TranslationError::Cancelled)
        );
    }
}
