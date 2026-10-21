//! Moxzk Project version sniffer.
//! Inspects file magic bytes and internal schema to determine format version.

use anyhow::{Context, Result, ensure};
use rusqlite::{Connection, OpenFlags, OptionalExtension};
use serde::{Deserialize, Serialize};
use std::{fs::File, io::Read, path::Path};

/// Detected project format version.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum ProjectFormatVersion {
    /// v1.0 Legacy Python ZIP archive (`state.msgpack` inside ZIP).
    V1LegacyZip,
    /// v2.0 Interim single-blob SQLite database (`project_state.state_blob`).
    V2InterimSqlite,
    /// v2.0 Multi-table SQLite database (`meta`, `page_state`, `blobs`, etc.).
    V2MultiTableSqlite,
    /// v3.0 Rust native container (`moxzk.json`, layered pages, content-addressed blobs).
    V3RustNative,
    /// Unknown or unsupported file format.
    Unknown,
}

/// Metadata describing the detected container format and migration requirement.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ProjectFormatInfo {
    pub version: ProjectFormatVersion,
    pub container: &'static str,
    pub schema_version: String,
    pub is_legacy: bool,
    pub page_count: Option<usize>,
    pub requires_migration: bool,
}

/// Inspect the container header and internal catalog without full deserialization.
pub fn detect_project_version(path: &Path) -> Result<ProjectFormatInfo> {
    ensure!(
        path.is_file(),
        "Project path does not exist or is not a file"
    );
    let mut file =
        File::open(path).with_context(|| format!("Cannot open project at {:?}", path))?;
    let mut header = [0_u8; 16];
    let read_bytes = file.read(&mut header)?;
    if read_bytes < 4 {
        return Ok(ProjectFormatInfo {
            version: ProjectFormatVersion::Unknown,
            container: "Unknown",
            schema_version: "unknown".to_string(),
            is_legacy: true,
            page_count: None,
            requires_migration: false,
        });
    }

    if &header[..4] == b"PK\x03\x04" {
        return sniff_zip(path);
    }

    if read_bytes >= 16 && &header == b"SQLite format 3\0" {
        return sniff_sqlite(path);
    }

    Ok(ProjectFormatInfo {
        version: ProjectFormatVersion::Unknown,
        container: "Unknown",
        schema_version: "unknown".to_string(),
        is_legacy: true,
        page_count: None,
        requires_migration: false,
    })
}

fn sniff_zip(path: &Path) -> Result<ProjectFormatInfo> {
    let file = File::open(path)?;
    let mut archive = zip::ZipArchive::new(file)?;

    let mut has_moxzk_json = false;
    let mut has_state_msgpack = false;

    for i in 0..archive.len() {
        let entry = archive.by_index(i)?;
        if entry.name().ok().as_deref() == Some("moxzk.json") {
            has_moxzk_json = true;
            break;
        } else if entry.name().ok().as_deref() == Some("state.msgpack") {
            has_state_msgpack = true;
        }
    }

    if has_moxzk_json {
        let mut entry = archive.by_name("moxzk.json")?;
        let mut content = Vec::new();
        entry.read_to_end(&mut content)?;
        let manifest: serde_json::Value =
            serde_json::from_slice(&content).context("Invalid moxzk.json manifest")?;
        let schema_version = manifest
            .get("format_version")
            .and_then(|v| v.as_str())
            .unwrap_or("3.0")
            .to_string();
        let page_count = manifest
            .get("page_order")
            .and_then(|v| v.as_array())
            .map(|a| a.len());

        return Ok(ProjectFormatInfo {
            version: ProjectFormatVersion::V3RustNative,
            container: "ZIP",
            schema_version,
            is_legacy: false,
            page_count,
            requires_migration: false,
        });
    }

    if has_state_msgpack {
        return Ok(ProjectFormatInfo {
            version: ProjectFormatVersion::V1LegacyZip,
            container: "Legacy ZIP",
            schema_version: "1.0".to_string(),
            is_legacy: true,
            page_count: None,
            requires_migration: true,
        });
    }

    Ok(ProjectFormatInfo {
        version: ProjectFormatVersion::Unknown,
        container: "ZIP",
        schema_version: "unknown".to_string(),
        is_legacy: true,
        page_count: None,
        requires_migration: false,
    })
}

fn sniff_sqlite(path: &Path) -> Result<ProjectFormatInfo> {
    let conn = Connection::open_with_flags(
        path,
        OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )?;

    let has_meta: bool = conn.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='meta')",
        [],
        |row| row.get(0),
    )?;

    let has_manifest: bool = conn.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='project_manifest')",
        [],
        |row| row.get(0),
    )?;

    let has_page_state: bool = conn.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='page_state')",
        [],
        |row| row.get(0),
    )?;

    let has_project_state: bool = conn.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='project_state')",
        [],
        |row| row.get(0),
    )?;

    if has_meta || has_manifest || has_page_state {
        let version: Option<String> = if has_meta {
            conn.query_row(
                "SELECT value FROM meta WHERE key='project_format_version'",
                [],
                |row| row.get(0),
            )
            .optional()?
        } else {
            None
        };
        let schema_version = version.unwrap_or_else(|| "2.0".to_string());

        let page_count: Option<usize> = if has_page_state {
            let count: i64 =
                conn.query_row("SELECT count(*) FROM page_state", [], |row| row.get(0))?;
            Some(count.max(0) as usize)
        } else {
            None
        };

        return Ok(ProjectFormatInfo {
            version: ProjectFormatVersion::V2MultiTableSqlite,
            container: "SQLite",
            schema_version,
            is_legacy: true,
            page_count,
            requires_migration: true,
        });
    }

    if has_project_state {
        return Ok(ProjectFormatInfo {
            version: ProjectFormatVersion::V2InterimSqlite,
            container: "SQLite",
            schema_version: "2.0-interim".to_string(),
            is_legacy: true,
            page_count: None,
            requires_migration: true,
        });
    }

    Ok(ProjectFormatInfo {
        version: ProjectFormatVersion::Unknown,
        container: "SQLite",
        schema_version: "unknown".to_string(),
        is_legacy: true,
        page_count: None,
        requires_migration: false,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    #[test]
    fn detects_v2_multitable_from_real_owner_save() -> Result<()> {
        let path = Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("../../../image tester/Kiwi bubble tea.mxpr");
        let info = detect_project_version(&path)?;
        assert_eq!(info.version, ProjectFormatVersion::V2MultiTableSqlite);
        assert_eq!(info.container, "SQLite");
        assert_eq!(info.schema_version, "2");
        assert!(info.is_legacy);
        assert_eq!(info.page_count, Some(33));
        assert!(info.requires_migration);
        Ok(())
    }

    #[test]
    fn detects_synthetic_v1_legacy_zip() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("v1.mxpr");
        let file = File::create(&path)?;
        let mut zip = zip::ZipWriter::new(file);
        zip.start_file("state.msgpack", zip::write::SimpleFileOptions::default())?;
        zip.write_all(b"\x80")?;
        zip.finish()?;

        let info = detect_project_version(&path)?;
        assert_eq!(info.version, ProjectFormatVersion::V1LegacyZip);
        assert_eq!(info.container, "Legacy ZIP");
        assert_eq!(info.schema_version, "1.0");
        assert!(info.is_legacy);
        assert!(info.requires_migration);
        Ok(())
    }

    #[test]
    fn detects_synthetic_v2_interim_sqlite() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("v2_interim.mxpr");
        let conn = Connection::open(&path)?;
        conn.execute_batch(
            "CREATE TABLE project_state(id INTEGER PRIMARY KEY CHECK(id=1), state_blob BLOB NOT NULL);
             INSERT INTO project_state VALUES(1, X'80');",
        )?;
        drop(conn);

        let info = detect_project_version(&path)?;
        assert_eq!(info.version, ProjectFormatVersion::V2InterimSqlite);
        assert_eq!(info.container, "SQLite");
        assert_eq!(info.schema_version, "2.0-interim");
        assert!(info.is_legacy);
        assert!(info.requires_migration);
        Ok(())
    }

    #[test]
    fn detects_synthetic_v3_rust_native() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("v3.mxpr");
        let file = File::create(&path)?;
        let mut zip = zip::ZipWriter::new(file);
        zip.start_file("moxzk.json", zip::write::SimpleFileOptions::default())?;
        zip.write_all(br#"{"format_version":"3.0","page_order":["page_0000","page_0001"]}"#)?;
        zip.finish()?;

        let info = detect_project_version(&path)?;
        assert_eq!(info.version, ProjectFormatVersion::V3RustNative);
        assert_eq!(info.container, "ZIP");
        assert_eq!(info.schema_version, "3.0");
        assert!(!info.is_legacy);
        assert_eq!(info.page_count, Some(2));
        assert!(!info.requires_migration);
        Ok(())
    }

    #[test]
    fn detects_unknown_and_truncated_files() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let empty = dir.path().join("empty.mxpr");
        File::create(&empty)?;
        let info = detect_project_version(&empty)?;
        assert_eq!(info.version, ProjectFormatVersion::Unknown);

        let random = dir.path().join("random.mxpr");
        let mut f = File::create(&random)?;
        f.write_all(b"NOT A VALID HEADER DATA")?;
        let info2 = detect_project_version(&random)?;
        assert_eq!(info2.version, ProjectFormatVersion::Unknown);
        Ok(())
    }
}
