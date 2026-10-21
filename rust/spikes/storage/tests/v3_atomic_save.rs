#![cfg(windows)]

use anyhow::Result;
use moxzk_storage_spike::{Project, V3PackageWriter};
use std::{
    fs::{self, File, OpenOptions},
    io::{self, Write},
    os::windows::fs::OpenOptionsExt,
    path::Path,
    time::{Duration, Instant},
};

fn writer(destination: &Path) -> Result<V3PackageWriter> {
    let mut writer = V3PackageWriter::new(destination)?;
    writer.write_manifest(&serde_json::from_value(serde_json::json!({
        "format_version": "3.0", "created_at": "2026-10-20",
        "modified_at": "2026-10-20", "page_order": []
    }))?)?;
    Ok(writer)
}

fn lock_replacement(destination: &Path) -> Result<(File, i32)> {
    // Permit the legacy backup to read, while forbidding replacement of this handle's file.
    let lock = OpenOptions::new()
        .read(true)
        .share_mode(1 | 2)
        .open(destination)?;
    let mut probe =
        tempfile::NamedTempFile::new_in(destination.parent().unwrap_or(Path::new(".")))?;
    probe.write_all(b"replacement probe")?;
    let failure = probe.persist(destination).err().ok_or_else(|| {
        anyhow::anyhow!("Windows destination handle unexpectedly permitted replacement")
    })?;
    let code = failure
        .error
        .raw_os_error()
        .ok_or_else(|| anyhow::anyhow!("Windows replacement failure did not retain an OS error"))?;
    assert!(matches!(code, 5 | 32 | 33), "unexpected lock error: {code}");
    Ok((lock, code))
}

#[test]
fn released_windows_lock_allows_atomic_replace_and_preserves_legacy_backup() -> Result<()> {
    let directory = tempfile::tempdir()?;
    let destination = directory.path().join("legacy.mxpr");
    fs::write(&destination, b"original legacy project")?;
    let writer = writer(&destination)?;
    let (lock, _) = lock_replacement(&destination)?;
    let release = std::thread::spawn(move || {
        std::thread::sleep(Duration::from_millis(100));
        drop(lock);
    });
    let result = writer.persist_replace(&destination, true);
    release
        .join()
        .map_err(|_| anyhow::anyhow!("lock release thread panicked"))?;
    result?;
    assert!(Project::open(&destination).is_ok());
    assert_eq!(
        fs::read(destination.with_extension("mxpr.bak"))?,
        b"original legacy project"
    );
    assert_eq!(fs::read_dir(directory.path())?.count(), 2);
    Ok(())
}

#[test]
fn persistent_windows_lock_returns_original_os_error_without_losing_destination() -> Result<()> {
    let directory = tempfile::tempdir()?;
    let destination = directory.path().join("locked.mxpr");
    fs::write(&destination, b"original project")?;
    let writer = writer(&destination)?;
    let (lock, expected_error) = lock_replacement(&destination)?;
    let start = Instant::now();
    let error = writer
        .persist_replace(&destination, true)
        .err()
        .ok_or_else(|| anyhow::anyhow!("Persistent lock unexpectedly allowed replacement"))?;
    let elapsed = start.elapsed();
    drop(lock);
    assert_eq!(
        error
            .downcast_ref::<io::Error>()
            .and_then(io::Error::raw_os_error),
        Some(expected_error)
    );
    assert!(
        elapsed >= Duration::from_millis(375),
        "retry ended after {elapsed:?}"
    );
    assert!(
        elapsed < Duration::from_secs(5),
        "retry exceeded bound: {elapsed:?}"
    );
    assert_eq!(fs::read(&destination)?, b"original project");
    assert_eq!(
        fs::read(destination.with_extension("mxpr.bak"))?,
        b"original project"
    );
    assert_eq!(fs::read_dir(directory.path())?.count(), 2);
    Ok(())
}

#[test]
fn read_only_destination_is_rejected_without_creating_backup_or_changing_bytes() -> Result<()> {
    let directory = tempfile::tempdir()?;
    let destination = directory.path().join("read-only.mxpr");
    fs::write(&destination, b"read-only original")?;
    let writer = writer(&destination)?;
    let original_permissions = destination.metadata()?.permissions();
    let mut permissions = original_permissions.clone();
    permissions.set_readonly(true);
    fs::set_permissions(&destination, permissions)?;
    let result = writer.persist_replace(&destination, true);
    let still_readonly = destination.metadata()?.permissions().readonly();
    fs::set_permissions(&destination, original_permissions)?;
    let error = result
        .err()
        .ok_or_else(|| anyhow::anyhow!("Read-only save unexpectedly succeeded"))?;
    assert_eq!(
        error.downcast_ref::<io::Error>().map(io::Error::kind),
        Some(io::ErrorKind::PermissionDenied)
    );
    assert!(still_readonly);
    assert_eq!(fs::read(&destination)?, b"read-only original");
    assert!(!destination.with_extension("mxpr.bak").exists());
    assert_eq!(fs::read_dir(directory.path())?.count(), 1);
    Ok(())
}
