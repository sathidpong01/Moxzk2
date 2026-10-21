use anyhow::Result;
use moxzk_storage_spike::{Project, V3PackageWriter};
use sha2::{Digest, Sha256};
use std::{fs::File, io::Write, path::Path};
use zip::{ZipWriter, write::SimpleFileOptions};

fn container(path: &Path, entries: &[(&str, &[u8])]) -> Result<()> {
    let mut archive = ZipWriter::new(File::create(path)?);
    archive.start_file("moxzk.json", SimpleFileOptions::default())?;
    archive.write_all(
        br#"{"format_version":"3.0","created_at":"2026-10-19","modified_at":"2026-10-19","page_order":[]}"#,
    )?;
    for (name, bytes) in entries {
        archive.start_file(*name, SimpleFileOptions::default())?;
        archive.write_all(bytes)?;
    }
    archive.finish()?;
    Ok(())
}

#[test]
fn malformed_preserved_metadata_is_an_error_instead_of_silent_data_loss() -> Result<()> {
    let directory = tempfile::tempdir()?;
    let path = directory.path().join("malformed.mxpr");
    container(&path, &[("meta/preserved_tags.json", b"{invalid-json")])?;
    let before = std::fs::read(&path)?;
    assert!(Project::open(&path).is_err());
    assert_eq!(std::fs::read(&path)?, before);
    Ok(())
}

#[test]
fn valid_zip_crc_does_not_hide_a_corrupt_content_addressed_blob() -> Result<()> {
    let directory = tempfile::tempdir()?;
    let path = directory.path().join("corrupt-blob.mxpr");
    let name = format!("blobs/{:x}", Sha256::digest(b"original blob"));
    container(&path, &[(&name, b"changed blob")])?;
    let before = std::fs::read(&path)?;
    assert!(Project::open(&path).is_err());
    assert_eq!(std::fs::read(&path)?, before);
    Ok(())
}

#[test]
fn malformed_preserved_values_are_not_coerced_or_partially_decoded() -> Result<()> {
    let directory = tempfile::tempdir()?;
    for (index, value) in [
        serde_json::json!({"t":"int","v":"not-an-integer"}),
        serde_json::json!({"t":"blob","v":"a0zz"}),
        serde_json::json!({"t":"blob","v":"abc"}),
        serde_json::json!({"t":"future-type","v":"must-not-be-discarded"}),
    ]
    .into_iter()
    .enumerate()
    {
        let metadata = serde_json::to_vec(&serde_json::json!({
            "preserved_tables": [{
                "name":"future_values", "sql":"CREATE TABLE future_values(value)",
                "rows":[[value]]
            }]
        }))?;
        let path = directory.path().join(format!("bad-value-{index}.mxpr"));
        container(&path, &[("meta/preserved_tags.json", &metadata)])?;
        assert!(
            Project::open(&path).is_err(),
            "invalid value {index} accepted"
        );
    }
    Ok(())
}

#[test]
fn replacing_a_legacy_project_never_clobbers_an_existing_backup() -> Result<()> {
    let directory = tempfile::tempdir()?;
    let path = directory.path().join("legacy.mxpr");
    let backup = path.with_extension("mxpr.bak");
    std::fs::write(&path, b"current project")?;
    std::fs::write(&backup, b"previous backup must survive")?;
    let mut writer = V3PackageWriter::new(&path)?;
    let manifest = serde_json::from_value(serde_json::json!({
        "format_version":"3.0", "created_at":"2026-10-19",
        "modified_at":"2026-10-19", "page_order":[]
    }))?;
    writer.write_manifest(&manifest)?;
    assert!(writer.persist_replace(&path, true).is_err());
    assert_eq!(std::fs::read(&path)?, b"current project");
    assert_eq!(std::fs::read(&backup)?, b"previous backup must survive");
    Ok(())
}
