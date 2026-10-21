use anyhow::{Context, Result, bail, ensure};
use rmpv::Value;
use rusqlite::{Connection, OpenFlags, OptionalExtension, backup::Backup, params};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, HashSet},
    fs::File,
    io::{Cursor, Read},
    path::{Path, PathBuf},
    time::Duration,
};
use tempfile::NamedTempFile;

const MAX_RECORD: usize = 64 * 1024 * 1024;
const MAX_ARCHIVE_ENTRY: u64 = 256 * 1024 * 1024;

#[cfg(test)]
mod raster_import_tests {
    use super::*;

    #[test]
    fn metadata_snapshot_preserves_images_unknowns_and_readonly_source() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let image = directory.path().join("page.png");
        std::fs::write(&image, b"\x89PNG\r\n\x1a\nsource")?;
        let source = directory.path().join("source.mxpr");
        create_project_from_rasters(&source, &[image], "Auto", "Thai", |_| Ok((2, 3)))?;
        let connection = Connection::open(&source)?;
        connection.execute_batch(
            "CREATE TABLE owner_unknown(value BLOB); INSERT INTO owner_unknown VALUES(X'0001FF');",
        )?;
        drop(connection);
        let original = std::fs::read(&source)?;
        let project = Project::open(&source)?;
        let mut manifest = project.manifest().clone();
        put(
            &mut manifest,
            "project_memory",
            "Confirmed owner note".into(),
        )?;
        put(
            &mut manifest,
            "owner_extension",
            Value::Ext(7, vec![0, 255]),
        )?;
        let output = directory.path().join("metadata.mxpr");
        project.save_copy_pages_with_manifest(&output, &[], Some(&manifest))?;
        let reopened = Project::open(&output)?;
        assert_eq!(reopened.manifest(), &manifest);
        assert_eq!(reopened.page(0)?.row, project.page(0)?.row);
        assert_eq!(
            reopened.conn.query_row::<Vec<u8>, _, _>(
                "SELECT value FROM owner_unknown",
                [],
                |row| row.get(0)
            )?,
            vec![0, 1, 255]
        );
        assert_eq!(std::fs::read(&source)?, original);
        put(
            &mut manifest,
            "original_image_files",
            Value::Array(Vec::new()),
        )?;
        let invalid = directory.path().join("invalid.mxpr");
        assert!(
            project
                .save_copy_pages_with_manifest(&invalid, &[], Some(&manifest))
                .is_err()
        );
        assert!(!invalid.exists());
        Ok(())
    }

    #[test]
    fn staged_assets_are_immutable_atomic_deduplicated_and_source_remains_read_only() -> Result<()>
    {
        let directory = tempfile::tempdir()?;
        let image = directory.path().join("page.png");
        std::fs::write(&image, b"\x89PNG\r\n\x1a\nsource")?;
        let source = directory.path().join("source.mxpr");
        create_project_from_rasters(&source, &[image], "Auto", "Thai", |_| Ok((2, 3)))?;
        let original = std::fs::read(&source)?;
        let mut project = Project::open(&source)?;
        assert!(project.stage_patch_blobs(&[b"valid", b""]).is_err());
        assert_eq!(project.staged_blob_bytes(), 0);
        let hashes = project.stage_patch_blobs(&[b"patch", b"patch"])?;
        assert_eq!(hashes[0], hashes[1]);
        assert_eq!(project.staged_blob_bytes(), 5);
        assert_eq!(project.blob_bytes(&hashes[0])?, b"patch");
        assert!(Project::open(&source)?.blob_bytes(&hashes[0]).is_err());
        let copy = directory.path().join("saved.mxpr");
        let mut page = project.page(0)?;
        put(
            &mut page.row,
            "patches",
            Value::Array(vec![Value::Map(vec![(
                "png_hash".into(),
                hashes[0].as_str().into(),
            )])]),
        )?;
        project.save_copy_pages(&copy, &[&page])?;
        assert_eq!(Project::open(&copy)?.blob_bytes(&hashes[0])?, b"patch");
        assert_eq!(std::fs::read(&source)?, original);
        project.retain_patch_blobs(&HashSet::new());
        assert_eq!(project.staged_blob_bytes(), 0);
        assert!(project.blob_bytes(&hashes[0]).is_err());
        Ok(())
    }

    #[test]
    fn imported_duplicate_basenames_keep_order_original_bytes_and_stable_keys() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let mut sources = Vec::new();
        for index in 0..2 {
            let parent = directory.path().join(index.to_string());
            std::fs::create_dir(&parent)?;
            let path = parent.join("หน้า.png");
            std::fs::write(&path, [b"\x89PNG\r\n\x1a\n".as_slice(), &[index]].concat())?;
            sources.push(path);
        }
        let destination = directory.path().join("new.mxpr");
        create_project_from_rasters(&destination, &sources, "Auto", "Thai", |_| Ok((2, 3)))?;
        let project = Project::open(&destination)?;
        assert_eq!(
            project.page_keys()?,
            vec!["imported/000000/หน้า.png", "imported/000001/หน้า.png"]
        );
        for (index, source) in sources.iter().enumerate() {
            assert_eq!(
                project.page_image(&project.page(index)?)?,
                std::fs::read(source)?
            );
        }
        let copy = directory.path().join("copy.mxpr");
        project.save_copy(&copy, None)?;
        assert_eq!(Project::open(&copy)?.page_keys()?, project.page_keys()?);
        Ok(())
    }

    #[test]
    fn malformed_later_raster_never_publishes_or_overwrites() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let good = directory.path().join("good.png");
        let bad = directory.path().join("bad.jpg");
        std::fs::write(&good, b"\x89PNG\r\n\x1a\nfixture")?;
        std::fs::write(&bad, b"\xff\xd8\xffmalformed")?;
        let destination = directory.path().join("new.mxpr");
        let sources = vec![good, bad];
        let mut calls = 0;
        assert!(
            create_project_from_rasters(&destination, &sources, "Auto", "Thai", |_| {
                calls += 1;
                ensure!(calls == 1, "malformed decoder input");
                Ok((1, 1))
            })
            .is_err()
        );
        assert!(!destination.exists());
        assert_eq!(std::fs::read_dir(directory.path())?.count(), 2);
        std::fs::write(&destination, b"last good data")?;
        assert!(
            create_project_from_rasters(&destination, &sources, "Auto", "Thai", |_| Ok((1, 1)))
                .is_err()
        );
        assert_eq!(std::fs::read(destination)?, b"last good data");
        Ok(())
    }

    #[test]
    fn import_rejects_empty_unsupported_and_oversized_dimensions() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let destination = directory.path().join("new.mxpr");
        assert!(
            create_project_from_rasters(&destination, &[], "Auto", "Thai", |_| Ok((1, 1))).is_err()
        );
        let source = directory.path().join("input.png");
        std::fs::write(&source, b"GIF89a")?;
        assert!(
            create_project_from_rasters(
                &destination,
                std::slice::from_ref(&source),
                "Auto",
                "Thai",
                |_| Ok((1, 1))
            )
            .is_err()
        );
        std::fs::write(&source, b"\x89PNG\r\n\x1a\n")?;
        assert!(
            create_project_from_rasters(&destination, &[source], "Auto", "Thai", |_| Ok((
                32768, 32768
            )))
            .is_err()
        );
        assert!(!destination.exists());
        Ok(())
    }
}

/// Create a new FORMAT2 project from ordered PNG/JPEG/WebP sources without overwriting files.
/// The caller validates/decompresses each payload with its native decoder (Qt JPEG on
/// the GUI thread) and returns dimensions. Encoded originals remain unchanged and lazy.
pub fn create_project_from_rasters(
    destination: &Path,
    sources: &[PathBuf],
    source_language: &str,
    target_language: &str,
    mut validate: impl FnMut(&[u8]) -> Result<(u32, u32)>,
) -> Result<()> {
    ensure!(
        !sources.is_empty() && sources.len() <= 512,
        "Select 1–512 raster pages"
    );
    ensure!(
        !destination.exists(),
        "Refusing to overwrite existing destination"
    );
    ensure!(
        !source_language.trim().is_empty() && !target_language.trim().is_empty(),
        "Languages must be explicit canonical names"
    );
    let parent = destination
        .parent()
        .filter(|p| !p.as_os_str().is_empty())
        .unwrap_or(Path::new("."));
    ensure!(parent.is_dir(), "Destination parent must exist");
    let temp = NamedTempFile::new_in(parent)?;
    let mut conn = Connection::open(temp.path())?;
    schema(&conn)?;
    let transaction = conn.transaction()?;
    let mut paths = Vec::with_capacity(sources.len());
    let mut catalog = empty_map();
    let mut history = empty_map();
    let mut total_bytes = 0_u64;
    for (index, path) in sources.iter().enumerate() {
        let file = File::open(path).with_context(|| format!("Read raster {}", path.display()))?;
        ensure!(
            file.metadata()?.is_file(),
            "Raster source must be a regular file"
        );
        let mut bytes = Vec::new();
        file.take(128 * 1024 * 1024 + 1).read_to_end(&mut bytes)?;
        ensure!(bytes.len() <= 128 * 1024 * 1024, "Raster exceeds 128 MiB");
        total_bytes += bytes.len() as u64;
        ensure!(
            total_bytes <= 2 * 1024 * 1024 * 1024,
            "Raster input exceeds 2 GiB total"
        );
        let extension = if bytes.starts_with(b"\x89PNG\r\n\x1a\n") {
            ".png"
        } else if bytes.starts_with(b"\xff\xd8\xff") {
            ".jpg"
        } else if bytes.starts_with(b"RIFF") && bytes.get(8..12) == Some(b"WEBP") {
            ".webp"
        } else {
            bail!("Unsupported raster format: {}", path.display());
        };
        let (width, height) =
            validate(&bytes).with_context(|| format!("Decode raster {}", path.display()))?;
        ensure!(
            width > 0
                && height > 0
                && width <= 32768
                && height <= 32768
                && u64::from(width) * u64::from(height) * 4 <= 256 * 1024 * 1024,
            "Raster dimensions exceed decoded pixel budget"
        );
        let name = path
            .file_name()
            .and_then(|n| n.to_str())
            .context("Raster name must be Unicode")?;
        // Identity is independent of basenames/content, including repeated selections.
        let key = format!("imported/{index:06}/{name}");
        let id = Value::from(index as u64);
        let hash = format!("{:x}", Sha256::digest(&bytes));
        transaction.execute(
            "INSERT OR IGNORE INTO blobs VALUES(?1,'image',?2,?3,?4)",
            params![hash, extension, bytes.len() as i64, bytes],
        )?;
        let mut metadata = empty_map();
        put(&mut metadata, "hash", hash.into())?;
        put(&mut metadata, "name", name.into())?;
        put(&mut catalog, &index.to_string(), metadata)?;
        put(&mut history, &key, 0.into())?;
        let mut viewer = empty_map();
        put(&mut viewer, "text_items_state", Value::Array(Vec::new()))?;
        let mut state = empty_map();
        for (field, value) in [
            ("viewer_state", viewer),
            ("source_lang", source_language.into()),
            ("target_lang", target_language.into()),
            ("brush_strokes", Value::Array(Vec::new())),
            ("blk_list", Value::Array(Vec::new())),
            ("skip", false.into()),
            ("export_group_name", "moxzk_export".into()),
        ] {
            put(&mut state, field, value)?;
        }
        let mut row = empty_map();
        for (field, value) in [
            ("image_state", state),
            ("image_file_ref", id.clone()),
            ("image_data_ref", id.clone()),
            ("image_history_refs", Value::Array(vec![id])),
            ("in_memory_history_refs", Value::Array(Vec::new())),
            ("patches", Value::Array(Vec::new())),
        ] {
            put(&mut row, field, value)?;
        }
        transaction.execute(
            "INSERT INTO page_state VALUES(?1,?2)",
            params![key, pack(&row)?],
        )?;
        paths.push(key.into());
    }
    let mut manifest = empty_map();
    for (field, value) in [
        ("original_image_files", Value::Array(paths)),
        ("unique_images", catalog),
        ("current_history_index", history),
        ("current_image_index", 0.into()),
        ("webtoon_mode", false.into()),
        ("webtoon_view_state", empty_map()),
        ("displayed_images", Value::Array(Vec::new())),
        ("loaded_images", Value::Array(Vec::new())),
        ("llm_extra_context", "".into()),
        ("project_glossary", "".into()),
        ("project_memory", "".into()),
        ("auto_story_memory_enabled", false.into()),
        ("auto_story_memory", "".into()),
        ("summarized_story_pages", Value::Array(Vec::new())),
        ("llm_story_continuity", empty_map()),
    ] {
        put(&mut manifest, field, value)?;
    }
    transaction.execute(
        "INSERT INTO project_manifest VALUES(1,?1)",
        [pack(&manifest)?],
    )?;
    transaction.commit()?;
    conn.close().map_err(|(_, error)| error)?;
    drop(Project::open(temp.path())?);
    temp.as_file().sync_all()?;
    temp.persist_noclobber(destination)
        .map_err(|error| error.error)?;
    Ok(())
}

/// Stable stored page key and its complete editable neutral MessagePack record.
pub struct PageSnapshot {
    pub key: String,
    pub row: Value,
}

pub(crate) fn unpack(bytes: &[u8]) -> Result<Value> {
    ensure!(
        bytes.len() <= MAX_RECORD,
        "MessagePack record exceeds 64 MiB"
    );
    let mut cursor = Cursor::new(bytes);
    let value = rmpv::decode::read_value_with_max_depth(&mut cursor, 128)?;
    ensure!(
        cursor.position() == bytes.len() as u64,
        "Trailing MessagePack bytes"
    );
    validate_value(&value)?;
    ensure!(matches!(value, Value::Map(_)), "Record root must be a map");
    Ok(value)
}

fn validate_value(value: &Value) -> Result<()> {
    match value {
        Value::Map(entries) => {
            let mut keys = HashSet::new();
            for (key, child) in entries {
                let key = key
                    .as_str()
                    .context("MessagePack map keys must be Unicode strings")?;
                ensure!(keys.insert(key), "Duplicate MessagePack map key");
                validate_value(child)?;
            }
        }
        Value::Array(items) => {
            for item in items {
                validate_value(item)?;
            }
        }
        Value::String(text) => ensure!(text.as_str().is_some(), "Invalid UTF-8 string"),
        _ => {}
    }
    Ok(())
}

pub(crate) fn pack(value: &Value) -> Result<Vec<u8>> {
    validate_value(value)?;
    let mut bytes = Vec::new();
    rmpv::encode::write_value(&mut bytes, value)?;
    ensure!(
        bytes.len() <= MAX_RECORD,
        "MessagePack record exceeds 64 MiB"
    );
    Ok(bytes)
}

fn get<'a>(value: &'a Value, key: &str) -> Option<&'a Value> {
    value
        .as_map()?
        .iter()
        .find(|(name, _)| name.as_str() == Some(key))
        .map(|(_, value)| value)
}

pub(crate) fn put(value: &mut Value, key: &str, item: Value) -> Result<()> {
    let entries = map_mut(value)?;
    if let Some((_, existing)) = entries
        .iter_mut()
        .find(|(name, _)| name.as_str() == Some(key))
    {
        *existing = item;
    } else {
        entries.push((Value::from(key), item));
    }
    Ok(())
}

pub(crate) fn empty_map() -> Value {
    Value::Map(Vec::new())
}

fn map_mut(value: &mut Value) -> Result<&mut Vec<(Value, Value)>> {
    match value {
        Value::Map(entries) => Ok(entries),
        _ => bail!("Expected a map"),
    }
}

fn array_mut(value: &mut Value) -> Result<&mut Vec<Value>> {
    match value {
        Value::Array(entries) => Ok(entries),
        _ => bail!("Expected an array"),
    }
}

pub(crate) fn schema(conn: &Connection) -> Result<()> {
    conn.execute_batch("PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;
        CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS project_manifest(id INTEGER PRIMARY KEY CHECK(id=1), manifest_blob BLOB NOT NULL);
        CREATE TABLE IF NOT EXISTS page_state(page_path TEXT PRIMARY KEY, row_blob BLOB NOT NULL);
        CREATE TABLE IF NOT EXISTS project_state(id INTEGER PRIMARY KEY CHECK(id=1), state_blob BLOB NOT NULL);
        CREATE TABLE IF NOT EXISTS blobs(hash TEXT PRIMARY KEY, kind TEXT NOT NULL, ext TEXT NOT NULL, size INTEGER NOT NULL, data BLOB NOT NULL);
        CREATE TABLE IF NOT EXISTS source_fingerprints(path TEXT PRIMARY KEY, size INTEGER NOT NULL, mtime_ns INTEGER NOT NULL, hash TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS batch_report(id INTEGER PRIMARY KEY CHECK(id=1), report_blob BLOB);")?;
    conn.execute(
        "INSERT OR REPLACE INTO meta VALUES('project_format_version','2')",
        [],
    )?;
    Ok(())
}

fn has_table(conn: &Connection, name: &str) -> Result<bool> {
    Ok(conn.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name=?1)",
        [name],
        |row| row.get(0),
    )?)
}

/// Read snapshot with lazy image/patch payloads kept in SQLite.
pub struct Project {
    conn: Connection,
    staged: BTreeMap<String, Vec<u8>>,
    manifest: Value,
    interim: bool,
    container: &'static str,
    _legacy_file: Option<NamedTempFile>,
}

#[derive(Serialize)]
pub struct Inspection {
    pub container: &'static str,
    pub pages: usize,
    pub page_rows: usize,
    pub blobs: usize,
    pub blob_bytes: u64,
    pub blocks: usize,
    pub text_items: usize,
    pub patches: usize,
    pub webtoon_mode: bool,
    pub sqlite_integrity: &'static str,
}

impl Project {
    /// Read neutral project metadata, including history selection and preserved unknown fields.
    pub fn manifest(&self) -> &Value {
        &self.manifest
    }

    pub(crate) fn conn(&self) -> &Connection {
        &self.conn
    }

    pub fn open(path: &Path) -> Result<Self> {
        let format_info = crate::sniffer::detect_project_version(path)?;
        let (conn, container, legacy_file) = match format_info.version {
            crate::sniffer::ProjectFormatVersion::V2MultiTableSqlite
            | crate::sniffer::ProjectFormatVersion::V2InterimSqlite => {
                let conn = Connection::open_with_flags(
                    path,
                    OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX,
                )?;
                conn.execute_batch("PRAGMA query_only=ON; PRAGMA trusted_schema=OFF; BEGIN;")?;
                // A private snapshot releases Windows' source-file lock before Save migrates it.
                let temp = NamedTempFile::new()?;
                let mut snapshot = Connection::open(temp.path())?;
                Backup::new(&conn, &mut snapshot)?.run_to_completion(
                    128,
                    Duration::from_millis(1),
                    None,
                )?;
                drop(conn);
                snapshot
                    .execute_batch("PRAGMA query_only=ON; PRAGMA trusted_schema=OFF; BEGIN;")?;
                (snapshot, "SQLite", Some(temp))
            }
            crate::sniffer::ProjectFormatVersion::V3RustNative => {
                let temp = NamedTempFile::new()?;
                let conn = Connection::open(temp.path())?;
                crate::v3::convert::import_v3_to_conn(path, &conn)?;
                (conn, "V3 Native ZIP", Some(temp))
            }
            crate::sniffer::ProjectFormatVersion::V1LegacyZip => {
                let temp = NamedTempFile::new()?;
                let conn = Connection::open(temp.path())?;
                import_zip(path, &conn)?;
                (conn, "Legacy ZIP", Some(temp))
            }
            crate::sniffer::ProjectFormatVersion::Unknown => {
                bail!(
                    "Unsupported or unrecognized project file format at {:?}",
                    path
                );
            }
        };
        let version: Option<String> = if has_table(&conn, "meta")? {
            conn.query_row(
                "SELECT value FROM meta WHERE key='project_format_version'",
                [],
                |row| row.get(0),
            )
            .optional()?
        } else {
            None
        };
        ensure!(
            version
                .as_deref()
                .is_none_or(|version| version == "2" || version == "3"),
            "Unsupported project version"
        );
        let manifest_blob: Option<Vec<u8>> = if has_table(&conn, "project_manifest")? {
            conn.query_row(
                "SELECT manifest_blob FROM project_manifest WHERE id=1",
                [],
                |row| row.get(0),
            )
            .optional()?
        } else {
            None
        };
        let interim = manifest_blob.is_none();
        let manifest = match manifest_blob {
            Some(blob) => unpack(&blob)?,
            None => unpack(&conn.query_row::<Vec<u8>, _, _>(
                "SELECT state_blob FROM project_state WHERE id=1",
                [],
                |row| row.get(0),
            )?)?,
        };
        let project = Self {
            conn,
            staged: BTreeMap::new(),
            manifest,
            interim,
            container,
            _legacy_file: legacy_file,
        };
        project.inspect()?;
        Ok(project)
    }

    fn page_keys(&self) -> Result<Vec<&str>> {
        get(&self.manifest, "original_image_files")
            .context("Missing original_image_files")?
            .as_array()
            .context("Page order must be an array")?
            .iter()
            .map(|value| value.as_str().context("Page key must be text"))
            .collect()
    }

    fn legacy_keys(&self) -> Result<Vec<&str>> {
        legacy_keys(&self.manifest)
    }

    pub fn page(&self, ordinal: usize) -> Result<PageSnapshot> {
        let keys = self.page_keys()?;
        let key = *keys
            .get(ordinal)
            .context("Page index out of range (zero-based)")?;
        Ok(PageSnapshot {
            key: key.to_owned(),
            row: self.page_by_key(key)?,
        })
    }

    /// Read one verified asset on demand; no eager image cache or materialized source path.
    pub fn blob_bytes(&self, hash: &str) -> Result<Vec<u8>> {
        if let Some(bytes) = self.staged.get(hash) {
            return Ok(bytes.clone());
        }
        let size: i64 =
            self.conn
                .query_row("SELECT size FROM blobs WHERE hash=?1", [hash], |row| {
                    row.get(0)
                })?;
        ensure!(
            size >= 0 && size as u64 <= MAX_ARCHIVE_ENTRY,
            "Requested asset exceeds 256 MiB"
        );
        let bytes: Vec<u8> =
            self.conn
                .query_row("SELECT data FROM blobs WHERE hash=?1", [hash], |row| {
                    row.get(0)
                })?;
        ensure!(
            bytes.len() as i64 == size && format!("{:x}", Sha256::digest(&bytes)) == hash,
            "Asset integrity mismatch"
        );
        Ok(bytes)
    }

    /// Stage an immutable batch without touching the source database. Failed admission changes nothing.
    pub fn stage_patch_blobs(&mut self, blobs: &[&[u8]]) -> Result<Vec<String>> {
        let mut pending: BTreeMap<String, Vec<u8>> = BTreeMap::new();
        let mut hashes = Vec::new();
        let mut retained = self.staged_blob_bytes();
        for bytes in blobs {
            ensure!(
                !bytes.is_empty() && bytes.len() as u64 <= MAX_ARCHIVE_ENTRY,
                "Invalid patch blob size"
            );
            let hash = format!("{:x}", Sha256::digest(bytes));
            if let Some(existing) = self.staged.get(&hash) {
                ensure!(existing.as_slice() == *bytes, "Staged blob hash conflict");
            } else if self
                .conn
                .query_row("SELECT 1 FROM blobs WHERE hash=?1", [&hash], |_| Ok(()))
                .optional()?
                .is_some()
            {
                ensure!(
                    self.blob_bytes(&hash)? == *bytes,
                    "Stored blob hash conflict"
                );
            } else {
                match pending.entry(hash.clone()) {
                    std::collections::btree_map::Entry::Vacant(entry) => {
                        retained += bytes.len();
                        ensure!(
                            retained <= MAX_ARCHIVE_ENTRY as usize,
                            "Staged patch blobs exceed 256 MiB budget"
                        );
                        entry.insert(bytes.to_vec());
                    }
                    std::collections::btree_map::Entry::Occupied(entry) => {
                        ensure!(
                            entry.get().as_slice() == *bytes,
                            "Pending blob hash conflict"
                        );
                    }
                }
            }
            hashes.push(hash);
        }
        self.staged.extend(pending);
        Ok(hashes)
    }

    /// Keep only staged blobs reachable from current data or retained undo/redo.
    pub fn retain_patch_blobs(&mut self, referenced: &HashSet<String>) {
        self.staged.retain(|hash, _| referenced.contains(hash));
    }

    pub fn staged_blob_bytes(&self) -> usize {
        self.staged.values().map(Vec::len).sum()
    }

    /// Resolve the current image baseline (falling back to the original image) by page identity.
    pub fn page_image(&self, page: &PageSnapshot) -> Result<Vec<u8>> {
        let value = get(&page.row, "image_data_ref")
            .filter(|value| !value.is_nil())
            .or_else(|| get(&page.row, "image_file_ref").filter(|value| !value.is_nil()))
            .context("Page has no image baseline")?;
        let key = match value {
            Value::Integer(value) => value.to_string(),
            Value::String(value) => value.as_str().context("Invalid image ref")?.to_owned(),
            _ => bail!("Invalid image reference"),
        };
        let meta = get(&self.manifest, "unique_images")
            .and_then(|images| get(images, &key))
            .context("Missing image catalog entry")?;
        let hash = get(meta, "hash")
            .unwrap_or(meta)
            .as_str()
            .context("Missing image hash")?;
        self.blob_bytes(hash)
    }

    fn page_by_key(&self, key: &str) -> Result<Value> {
        if self.interim {
            return legacy_page(&self.manifest, key);
        }
        let data: Vec<u8> = self.conn.query_row(
            "SELECT row_blob FROM page_state WHERE page_path=?1",
            [key],
            |row| row.get(0),
        )?;
        unpack(&data)
    }

    pub fn inspect(&self) -> Result<Inspection> {
        let integrity: String = self
            .conn
            .query_row("PRAGMA quick_check", [], |row| row.get(0))?;
        ensure!(integrity == "ok", "SQLite integrity check failed");
        let keys = self.page_keys()?;
        ensure!(
            keys.iter().collect::<HashSet<_>>().len() == keys.len(),
            "Duplicate page order keys"
        );
        let mut result = Inspection {
            container: self.container,
            pages: keys.len(),
            page_rows: 0,
            blobs: 0,
            blob_bytes: 0,
            blocks: 0,
            text_items: 0,
            patches: 0,
            webtoon_mode: get(&self.manifest, "webtoon_mode")
                .and_then(Value::as_bool)
                .unwrap_or(false),
            sqlite_integrity: "ok",
        };
        let mut hashes = HashSet::new();
        let mut blobs = self
            .conn
            .prepare("SELECT rowid, hash, size, length(data) FROM blobs")?;
        let mut rows = blobs.query([])?;
        while let Some(row) = rows.next()? {
            let rowid: i64 = row.get(0)?;
            let hash: String = row.get(1)?;
            let size: i64 = row.get(2)?;
            let actual: i64 = row.get(3)?;
            ensure!(size >= 0 && size == actual, "Blob size mismatch");
            let mut blob = self.conn.blob_open("main", "blobs", "data", rowid, true)?;
            let mut digest = Sha256::new();
            let mut buffer = [0_u8; 65536];
            loop {
                let count = blob.read(&mut buffer)?;
                if count == 0 {
                    break;
                }
                digest.update(&buffer[..count]);
            }
            ensure!(
                format!("{:x}", digest.finalize()) == hash,
                "Blob hash mismatch"
            );
            hashes.insert(hash);
            result.blobs += 1;
            result.blob_bytes += size as u64;
        }
        let images = get(&self.manifest, "unique_images")
            .context("Missing image catalog")?
            .as_map()
            .context("Image catalog must be a map")?;
        for (_, meta) in images {
            let hash = get(meta, "hash")
                .or(Some(meta))
                .and_then(Value::as_str)
                .context("Missing image hash")?;
            ensure!(hashes.contains(hash), "Missing catalog image blob");
        }
        let row_keys: Vec<String> = if self.interim {
            self.legacy_keys()?
                .iter()
                .map(|key| (*key).to_owned())
                .collect()
        } else {
            self.conn
                .prepare("SELECT page_path FROM page_state")?
                .query_map([], |row| row.get(0))?
                .collect::<rusqlite::Result<_>>()?
        };
        for key in &keys {
            ensure!(
                row_keys.iter().any(|row| row == key),
                "Missing ordered page row"
            );
        }
        for key in row_keys {
            let row = self.page_by_key(&key)?;
            result.page_rows += 1;
            let state = get(&row, "image_state");
            result.blocks += state
                .and_then(|value| get(value, "blk_list"))
                .and_then(Value::as_array)
                .map_or(0, Vec::len);
            result.text_items += state
                .and_then(|value| get(value, "viewer_state"))
                .and_then(|value| get(value, "text_items_state"))
                .and_then(Value::as_array)
                .map_or(0, Vec::len);
            if let Some(patches) = get(&row, "patches").and_then(Value::as_array) {
                result.patches += patches.len();
                for patch in patches {
                    ensure!(
                        get(patch, "png_hash")
                            .and_then(Value::as_str)
                            .is_some_and(|hash| hashes.contains(hash)),
                        "Missing referenced patch blob"
                    );
                }
            }
            for reference in ["image_file_ref", "image_data_ref"] {
                if let Some(value) = get(&row, reference).filter(|value| !value.is_nil()) {
                    validate_image_reference(value, images)?;
                }
            }
            for reference in ["image_history_refs", "in_memory_history_refs"] {
                if let Some(values) = get(&row, reference).and_then(Value::as_array) {
                    for value in values {
                        validate_image_reference(value, images)?;
                    }
                }
            }
        }
        if has_table(&self.conn, "batch_report")? {
            let report: Option<Vec<u8>> = self
                .conn
                .query_row(
                    "SELECT report_blob FROM batch_report WHERE id=1",
                    [],
                    |row| row.get(0),
                )
                .optional()?
                .flatten();
            if let Some(report) = report {
                unpack(&report)?;
            }
        }
        Ok(result)
    }

    pub fn save_copy(&self, destination: &Path, page_edit: Option<&PageSnapshot>) -> Result<()> {
        self.save_copy_pages(destination, &page_edit.into_iter().collect::<Vec<_>>())
    }

    /// Publish one snapshot with all edited page rows in a single transaction.
    pub fn save_copy_pages(&self, destination: &Path, page_edits: &[&PageSnapshot]) -> Result<()> {
        self.save_copy_pages_with_manifest(destination, page_edits, None)
    }

    /// Publish editable project metadata and page rows together; original image identity is immutable.
    pub fn save_copy_pages_with_manifest(
        &self,
        destination: &Path,
        page_edits: &[&PageSnapshot],
        manifest: Option<&Value>,
    ) -> Result<()> {
        if let Some(manifest) = manifest {
            ensure!(
                manifest.as_map().is_some(),
                "Project metadata must be a map"
            );
            for name in [
                "original_image_files",
                "unique_images",
                "current_history_index",
            ] {
                ensure!(
                    get(manifest, name) == get(&self.manifest, name),
                    "Metadata edit changed image identity or history"
                );
            }
        }
        let mut keys = HashSet::new();
        for page in page_edits {
            ensure!(keys.insert(&page.key), "Duplicate edited page key");
        }
        ensure!(
            !destination.exists(),
            "Refusing to overwrite existing destination"
        );
        let parent = destination
            .parent()
            .filter(|path| !path.as_os_str().is_empty())
            .unwrap_or(Path::new("."));
        ensure!(parent.is_dir(), "Destination parent must exist");
        let temp = NamedTempFile::new_in(parent)?;
        let mut output = Connection::open(temp.path())?;
        Backup::new(&self.conn, &mut output)?.run_to_completion(
            128,
            Duration::from_millis(1),
            None,
        )?;
        // Unknown tables and untouched blobs survive the snapshot before targeted native edits.
        output.execute_batch("PRAGMA trusted_schema=OFF;")?;
        if self.interim {
            schema(&output)?;
            let transaction = output.transaction()?;
            transaction.execute(
                "INSERT OR REPLACE INTO project_manifest VALUES(1,?1)",
                [pack(&self.manifest)?],
            )?;
            for key in self.legacy_keys()? {
                transaction.execute(
                    "INSERT OR REPLACE INTO page_state VALUES(?1,?2)",
                    params![key, pack(&self.page_by_key(key)?)?],
                )?;
            }
            transaction.commit()?;
        }
        if !page_edits.is_empty() || !self.staged.is_empty() || manifest.is_some() {
            let transaction = output.transaction()?;
            if let Some(manifest) = manifest {
                ensure!(
                    transaction.execute(
                        "UPDATE project_manifest SET manifest_blob=?1 WHERE id=1",
                        [pack(manifest)?]
                    )? == 1,
                    "Missing project metadata"
                );
            }
            fn collect(value: &Value, hashes: &mut HashSet<String>) {
                match value {
                    Value::String(value) => {
                        if let Some(value) = value.as_str().filter(|v| v.len() == 64) {
                            hashes.insert(value.to_owned());
                        }
                    }
                    Value::Array(values) => {
                        for value in values {
                            collect(value, hashes);
                        }
                    }
                    Value::Map(values) => {
                        for (key, value) in values {
                            collect(key, hashes);
                            collect(value, hashes);
                        }
                    }
                    _ => {}
                }
            }
            let mut referenced = HashSet::new();
            for page in page_edits {
                collect(&page.row, &mut referenced);
            }
            for (hash, bytes) in &self.staged {
                if !referenced.contains(hash) {
                    continue;
                }
                let existing: Option<(i64, Vec<u8>)> = transaction
                    .query_row("SELECT size,data FROM blobs WHERE hash=?1", [hash], |row| {
                        Ok((row.get(0)?, row.get(1)?))
                    })
                    .optional()?;
                if let Some((size, data)) = existing {
                    ensure!(
                        size == bytes.len() as i64 && data == *bytes,
                        "Save blob hash conflict"
                    );
                } else {
                    transaction.execute(
                        "INSERT INTO blobs VALUES(?1,'patch','.png',?2,?3)",
                        params![hash, bytes.len() as i64, bytes],
                    )?;
                }
            }
            for page in page_edits {
                ensure!(
                    transaction.execute(
                        "UPDATE page_state SET row_blob=?1 WHERE page_path=?2",
                        params![pack(&page.row)?, &page.key]
                    )? == 1,
                    "Edit references missing page"
                );
            }
            transaction.commit()?;
        }
        output.close().map_err(|(_, error)| error)?;
        let verified = Self::open(temp.path())?;
        drop(verified);
        temp.as_file().sync_all()?;
        temp.persist_noclobber(destination)
            .map_err(|error| error.error)?;
        Ok(())
    }

    /// Export project and any in-memory page edits to canonical v3 format with optional manifest override.
    pub fn save_copy_v3_with_manifest(
        &self,
        destination: &Path,
        page_edits: &[&PageSnapshot],
        manifest: Option<&Value>,
        backup_legacy: bool,
    ) -> Result<()> {
        crate::v3::export_to_v3(self, destination, page_edits, manifest, backup_legacy)
    }

    /// Export project and any in-memory page edits to canonical v3 format.
    pub fn save_copy_v3(
        &self,
        destination: &Path,
        page_edits: &[&PageSnapshot],
        backup_legacy: bool,
    ) -> Result<()> {
        self.save_copy_v3_with_manifest(destination, page_edits, None, backup_legacy)
    }
}

fn validate_image_reference(value: &Value, images: &[(Value, Value)]) -> Result<()> {
    let key = match value {
        Value::Integer(integer) => integer.to_string(),
        Value::String(text) => text.as_str().context("Invalid image ref")?.to_owned(),
        _ => bail!("Invalid image reference"),
    };
    ensure!(
        images
            .iter()
            .any(|(name, _)| name.as_str() == Some(key.as_str())),
        "Missing image reference"
    );
    Ok(())
}

fn legacy_page(state: &Value, key: &str) -> Result<Value> {
    let mut row = empty_map();
    for (field, source, fallback) in [
        ("image_state", "image_states", empty_map()),
        ("image_file_ref", "image_files_references", Value::Nil),
        ("image_data_ref", "image_data_references", Value::Nil),
        (
            "image_history_refs",
            "image_history_references",
            Value::Array(vec![]),
        ),
        (
            "in_memory_history_refs",
            "in_memory_history_references",
            Value::Array(vec![]),
        ),
        ("patches", "image_patches", Value::Array(vec![])),
    ] {
        put(
            &mut row,
            field,
            get(state, source)
                .and_then(|value| get(value, key))
                .cloned()
                .unwrap_or(fallback),
        )?;
    }
    Ok(row)
}

fn legacy_keys(state: &Value) -> Result<Vec<&str>> {
    let mut keys: Vec<&str> = get(state, "original_image_files")
        .context("Missing page order")?
        .as_array()
        .context("Invalid page order")?
        .iter()
        .map(|key| key.as_str().context("Invalid page key"))
        .collect::<Result<_>>()?;
    for field in [
        "image_states",
        "image_patches",
        "image_files_references",
        "image_data_references",
        "image_history_references",
        "in_memory_history_references",
    ] {
        if let Some(map) = get(state, field) {
            for (key, _) in map.as_map().context("Invalid legacy reference map")? {
                let key = key.as_str().context("Invalid legacy page key")?;
                if !keys.contains(&key) {
                    keys.push(key);
                }
            }
        }
    }
    Ok(keys)
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Patch {
    path: Vec<serde_json::Value>,
    value: serde_json::Value,
}

pub fn apply_patch(root: &mut Value, patch: &Patch) -> Result<()> {
    ensure!(
        !patch.path.is_empty() && patch.path.len() <= 32,
        "Patch path must contain 1–32 keys/indices"
    );
    let mut selected = root;
    for segment in &patch.path {
        selected = match segment {
            serde_json::Value::String(key) => map_mut(selected)?
                .iter_mut()
                .find(|(name, _)| name.as_str() == Some(key.as_str()))
                .map(|(_, value)| value)
                .context("Patch field does not exist")?,
            serde_json::Value::Number(index) => array_mut(selected)?
                .get_mut(usize::try_from(
                    index
                        .as_u64()
                        .context("Patch index must be nonnegative integer")?,
                )?)
                .context("Patch index out of range")?,
            _ => bail!("Patch segment must be key or integer"),
        };
    }
    // shortcut: developer-only replacement; editor must apply ownership/undo policy before calling storage.
    *selected = json_value(&patch.value)?;
    Ok(())
}

fn json_value(value: &serde_json::Value) -> Result<Value> {
    Ok(match value {
        serde_json::Value::Null => Value::Nil,
        serde_json::Value::Bool(value) => Value::Boolean(*value),
        serde_json::Value::String(value) => Value::from(value.as_str()),
        serde_json::Value::Number(value) => {
            if let Some(number) = value.as_i64() {
                Value::from(number)
            } else if let Some(number) = value.as_u64() {
                Value::from(number)
            } else {
                Value::F64(value.as_f64().context("Invalid number")?)
            }
        }
        serde_json::Value::Array(values) => {
            Value::Array(values.iter().map(json_value).collect::<Result<_>>()?)
        }
        serde_json::Value::Object(values) => Value::Map(
            values
                .iter()
                .map(|(key, value)| Ok((Value::from(key.as_str()), json_value(value)?)))
                .collect::<Result<_>>()?,
        ),
    })
}

fn archive_name(name: &str) -> Result<String> {
    let name = name.replace('\\', "/");
    ensure!(
        !name.is_empty() && !name.starts_with('/') && !name.contains(':') && !name.contains('\0'),
        "Invalid archive path"
    );
    ensure!(
        name.split('/')
            .all(|part| !part.is_empty() && part != "." && part != ".."),
        "Unsafe archive path"
    );
    Ok(name)
}

fn import_zip(path: &Path, conn: &Connection) -> Result<()> {
    schema(conn)?;
    conn.execute_batch(
        "CREATE TABLE legacy_archive_entries(name TEXT PRIMARY KEY, data BLOB NOT NULL); BEGIN;",
    )?;
    let mut archive = zip::ZipArchive::new(File::open(path)?)?;
    ensure!(archive.len() <= 100_000, "Too many archive entries");
    let mut total = 0_u64;
    let mut names = HashSet::new();
    for index in 0..archive.len() {
        let mut entry = archive.by_index(index)?;
        if entry.is_dir() {
            continue;
        }
        let name = archive_name(&entry.name()?)?;
        ensure!(names.insert(name.clone()), "Duplicate archive entry");
        ensure!(
            entry.size() <= MAX_ARCHIVE_ENTRY,
            "Archive entry exceeds 256 MiB"
        );
        total = total
            .checked_add(entry.size())
            .context("Archive length overflow")?;
        ensure!(
            total <= 2 * 1024 * 1024 * 1024,
            "Archive exceeds 2 GiB uncompressed"
        );
        conn.execute(
            "INSERT INTO legacy_archive_entries VALUES(?1,zeroblob(?2))",
            params![name, i64::try_from(entry.size())?],
        )?;
        let rowid = conn.last_insert_rowid();
        let mut blob = conn.blob_open("main", "legacy_archive_entries", "data", rowid, false)?;
        let copied = std::io::copy(&mut entry, &mut blob)?;
        ensure!(copied == entry.size(), "Truncated archive entry");
    }
    let state_bytes: Vec<u8> = conn.query_row(
        "SELECT data FROM legacy_archive_entries WHERE name='state.msgpack'",
        [],
        |row| row.get(0),
    )?;
    let mut state = unpack(&state_bytes)?;
    conn.execute("INSERT INTO project_state VALUES(1,?1)", [&state_bytes])?;
    let mut image_catalog = empty_map();
    for (key, name) in get(&state, "unique_images")
        .context("Missing legacy images")?
        .as_map()
        .context("Invalid legacy image catalog")?
    {
        let name = name.as_str().context("Invalid legacy image filename")?;
        let hash = archive_blob(
            conn,
            &format!("unique_images/{}", archive_name(name)?),
            "image",
        )?;
        put(
            &mut image_catalog,
            key.as_str().context("Invalid legacy image key")?,
            Value::Map(vec![
                (Value::from("hash"), Value::from(hash)),
                (Value::from("name"), Value::from(name)),
            ]),
        )?;
    }
    put(&mut state, "unique_images", image_catalog)?;
    if let Some(pages) = get(&state, "image_patches").cloned() {
        let mut patches = pages;
        for (_, list) in map_mut(&mut patches)? {
            for patch in array_mut(list)? {
                let name = get(patch, "png_path")
                    .and_then(Value::as_str)
                    .context("Missing legacy patch path")?;
                let hash = archive_blob(
                    conn,
                    &format!("unique_patches/{}", archive_name(name)?),
                    "patch",
                )?;
                put(patch, "png_hash", Value::from(hash))?;
            }
        }
        put(&mut state, "image_patches", patches)?;
    }
    conn.execute("INSERT INTO project_manifest VALUES(1,?1)", [pack(&state)?])?;
    for key in legacy_keys(&state)? {
        conn.execute(
            "INSERT INTO page_state VALUES(?1,?2)",
            params![key, pack(&legacy_page(&state, key)?)?],
        )?;
    }
    conn.execute_batch("COMMIT;")?;
    Ok(())
}

fn archive_blob(conn: &Connection, name: &str, kind: &str) -> Result<String> {
    let bytes: Vec<u8> = conn.query_row(
        "SELECT data FROM legacy_archive_entries WHERE name=?1",
        [name],
        |row| row.get(0),
    )?;
    let hash = format!("{:x}", Sha256::digest(&bytes));
    let ext = Path::new(name)
        .extension()
        .and_then(|ext| ext.to_str())
        .map(|ext| format!(".{}", ext.to_lowercase()))
        .unwrap_or_default();
    conn.execute(
        "INSERT OR IGNORE INTO blobs VALUES(?1,?2,?3,?4,?5)",
        params![hash, kind, ext, i64::try_from(bytes.len())?, bytes],
    )?;
    Ok(hash)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn asset_project() -> Result<Project> {
        let conn = Connection::open_in_memory()?;
        schema(&conn)?;
        let original = format!("{:x}", Sha256::digest(b"original pixels"));
        let current = format!("{:x}", Sha256::digest(b"current pixels"));
        for (hash, bytes) in [
            (&original, b"original pixels".as_slice()),
            (&current, b"current pixels".as_slice()),
        ] {
            conn.execute(
                "INSERT INTO blobs VALUES(?1,'image','.png',?2,?3)",
                params![hash, i64::try_from(bytes.len())?, bytes],
            )?;
        }
        Ok(Project {
            conn,
            staged: BTreeMap::new(),
            manifest: Value::Map(vec![(
                Value::from("unique_images"),
                Value::Map(vec![
                    (Value::from("0"), Value::from(original)),
                    (
                        Value::from("1"),
                        Value::Map(vec![(Value::from("hash"), Value::from(current))]),
                    ),
                ]),
            )]),
            interim: false,
            container: "SQLite",
            _legacy_file: None,
        })
    }

    #[test]
    fn page_image_prefers_current_then_falls_back_to_original() -> Result<()> {
        let project = asset_project()?;
        let mut page = PageSnapshot {
            key: "page".to_owned(),
            row: Value::Map(vec![
                (Value::from("image_file_ref"), Value::from(0)),
                (Value::from("image_data_ref"), Value::from("1")),
            ]),
        };
        assert_eq!(project.page_image(&page)?, b"current pixels");
        put(&mut page.row, "image_data_ref", Value::Nil)?;
        assert_eq!(project.page_image(&page)?, b"original pixels");
        Ok(())
    }

    #[test]
    fn page_image_reports_missing_or_invalid_references() -> Result<()> {
        let project = asset_project()?;
        for reference in [Value::from("missing"), Value::Boolean(false), Value::Nil] {
            let page = PageSnapshot {
                key: "page".to_owned(),
                row: Value::Map(vec![(Value::from("image_file_ref"), reference)]),
            };
            assert!(project.page_image(&page).is_err());
        }
        Ok(())
    }

    #[test]
    fn requested_asset_rejects_missing_corrupt_or_oversized_data() -> Result<()> {
        let project = asset_project()?;
        let hash = format!("{:x}", Sha256::digest(b"original pixels"));
        assert_eq!(project.blob_bytes(&hash)?, b"original pixels");
        assert!(project.blob_bytes("missing").is_err());
        project.conn.execute(
            "UPDATE blobs SET data=?1 WHERE hash=?2",
            params![b"corrupted bytes".as_slice(), hash],
        )?;
        assert!(project.blob_bytes(&hash).is_err());
        project.conn.execute(
            "UPDATE blobs SET size=?1 WHERE hash=?2",
            params![i64::try_from(MAX_ARCHIVE_ENTRY + 1)?, hash],
        )?;
        assert!(project.blob_bytes(&hash).is_err());
        Ok(())
    }

    #[test]
    fn neutral_tags_unknown_binary_and_ext_survive_codec() -> Result<()> {
        let value = Value::Map(vec![
            (
                Value::from("Qt"),
                Value::Map(vec![
                    (Value::from("type"), Value::from("qcolor")),
                    (Value::from("data"), Value::from("#ff112233")),
                ]),
            ),
            (Value::from("unknown"), Value::Binary(vec![0, 255, 64])),
            (Value::from("extension"), Value::Ext(42, vec![1, 2])),
        ]);
        assert_eq!(unpack(&pack(&value)?)?, value);
        Ok(())
    }

    #[test]
    fn codec_rejects_duplicate_keys_truncation_and_trailing_bytes() {
        assert!(unpack(&[0x82, 0xa1, b'a', 1, 0xa1, b'a', 2]).is_err());
        assert!(unpack(&[0x81, 0xa1, b'a']).is_err());
        assert!(unpack(&[0x80, 0]).is_err());
    }

    #[test]
    fn native_patch_preserves_unselected_data_and_rejects_invalid_path() -> Result<()> {
        let mut value = Value::Map(vec![
            (Value::from("items"), Value::Array(vec![Value::from("old")])),
            (Value::from("binary"), Value::Binary(vec![2, 3])),
        ]);
        let patch: Patch = serde_json::from_str(r#"{"path":["items",0],"value":"ข้อความใหม่"}"#)?;
        apply_patch(&mut value, &patch)?;
        assert_eq!(
            get(&value, "items"),
            Some(&Value::Array(vec![Value::from("ข้อความใหม่")]))
        );
        assert_eq!(get(&value, "binary"), Some(&Value::Binary(vec![2, 3])));
        let invalid: Patch = serde_json::from_str(r#"{"path":["items",999],"value":"bad"}"#)?;
        assert!(apply_patch(&mut value, &invalid).is_err());
        Ok(())
    }

    #[test]
    fn legacy_paths_reject_traversal_absolute_and_drive_paths() {
        for name in ["../x", "/x", "C:\\x", "x//y", "x/./y"] {
            assert!(archive_name(name).is_err());
        }
        assert_eq!(
            archive_name("page\\patch.png").ok(),
            Some("page/patch.png".to_owned())
        );
    }
}
