use crate::document::{self, Artwork, Lettering, Result};
use image::{ImageFormat, ImageReader, RgbaImage, codecs::jpeg::JpegEncoder};
use rusqlite::{
    Connection, OpenFlags, OptionalExtension, TransactionBehavior, limits::Limit, params,
};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    io::{self, Cursor, Read},
    path::{Path, PathBuf},
    time::Duration,
};
use tempfile::NamedTempFile;
use uuid::Uuid;

const APPLICATION_ID: i32 = 0x4D5A4B20;
const SCHEMA_VERSION: u32 = 1;
const THUMBNAIL_EDGE: u32 = 320;
const THUMBNAIL_VERSION: u32 = 1;
const MAX_THUMBNAIL_BYTES: usize = 256 * 1024;
const MAX_EDITS_BYTES: usize = 64 * 1024;

const SCHEMA: &str = "
    CREATE TABLE project (
        id INTEGER PRIMARY KEY CHECK (id = 1),
        project_id BLOB NOT NULL CHECK (length(project_id) = 16),
        revision INTEGER NOT NULL CHECK (revision >= 1),
        page_order TEXT NOT NULL,
        story_json TEXT NOT NULL DEFAULT '{}',
        glossary_json TEXT NOT NULL DEFAULT '[]',
        memory_json TEXT NOT NULL DEFAULT '[]',
        workflow_json TEXT NOT NULL DEFAULT '{}'
    ) STRICT;
    CREATE TABLE pages (
        page_id BLOB NOT NULL PRIMARY KEY CHECK (length(page_id) = 16),
        name TEXT NOT NULL,
        width INTEGER NOT NULL CHECK (width > 0),
        height INTEGER NOT NULL CHECK (height > 0),
        edits_json TEXT NOT NULL
    ) STRICT;
    CREATE TABLE artwork (
        page_id BLOB NOT NULL PRIMARY KEY REFERENCES pages(page_id) ON DELETE CASCADE,
        codec TEXT NOT NULL CHECK (codec IN ('png', 'jpeg', 'webp')),
        sha256 BLOB NOT NULL CHECK (length(sha256) = 32),
        original BLOB NOT NULL
    ) STRICT;
    CREATE TABLE page_assets (
        page_id BLOB NOT NULL REFERENCES pages(page_id) ON DELETE CASCADE,
        asset_key TEXT NOT NULL,
        png BLOB NOT NULL,
        PRIMARY KEY (page_id, asset_key)
    ) STRICT;
    CREATE TABLE thumbnails (
        page_id BLOB NOT NULL PRIMARY KEY REFERENCES pages(page_id) ON DELETE CASCADE,
        source_sha256 BLOB NOT NULL CHECK (length(source_sha256) = 32),
        version INTEGER NOT NULL,
        width INTEGER NOT NULL CHECK (width > 0),
        height INTEGER NOT NULL CHECK (height > 0),
        jpeg BLOB NOT NULL
    ) STRICT;";

#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct PageEdits {
    lettering: Vec<Lettering>,
}

struct Thumbnail {
    width: u32,
    height: u32,
    jpeg: Vec<u8>,
}

impl Thumbnail {
    fn create(artwork: &Artwork) -> Result<Self> {
        let scaled = artwork.preview(THUMBNAIL_EDGE);
        let (width, height) = scaled.dimensions();
        let mut rgb = image::RgbImage::new(width, height);
        for (pixel, rgba) in rgb.pixels_mut().zip(scaled.pixels()) {
            let alpha = u16::from(rgba[3]);
            for channel in 0..3 {
                let value = u16::from(rgba[channel]);
                pixel[channel] = ((value * alpha + 255 * (255 - alpha) + 127) / 255) as u8;
            }
        }
        let mut jpeg = Vec::new();
        JpegEncoder::new_with_quality(&mut jpeg, 85).encode_image(&rgb)?;
        Ok(Self {
            jpeg,
            width,
            height,
        })
    }

    fn decode(&self) -> Result<RgbaImage> {
        let size = ImageReader::with_format(Cursor::new(&self.jpeg), ImageFormat::Jpeg)
            .into_dimensions()?;
        if size != (self.width, self.height) || size.0.max(size.1) > THUMBNAIL_EDGE {
            return Err("ขนาดรูปย่อไม่ถูกต้อง".into());
        }
        Ok(image::load_from_memory_with_format(&self.jpeg, ImageFormat::Jpeg)?.to_rgba8())
    }
}

pub struct PageSource {
    original: Vec<u8>,
    hash: [u8; 32],
    codec: &'static str,
    thumbnail: Thumbnail,
}

pub struct PreparedArtwork {
    pub artwork: Artwork,
    pub canvas: RgbaImage,
    pub thumbnail: RgbaImage,
    pub source: PageSource,
}

impl PreparedArtwork {
    pub fn import(path: &Path) -> Result<Self> {
        let mut original = Vec::new();
        File::open(path)?
            .take(document::MAX_ENCODED + 1)
            .read_to_end(&mut original)?;
        let name = path
            .file_name()
            .ok_or("ไม่พบชื่อไฟล์ภาพ")?
            .to_string_lossy()
            .into_owned();
        let (artwork, format) = Artwork::decode(name, &original)?;
        let hash = Sha256::digest(&original).into();
        let thumbnail = Thumbnail::create(&artwork)?;
        let pixels = thumbnail.decode()?;
        Self::new(artwork, original, format, hash, thumbnail, pixels)
    }

    fn new(
        artwork: Artwork,
        original: Vec<u8>,
        format: ImageFormat,
        hash: [u8; 32],
        thumbnail: Thumbnail,
        pixels: RgbaImage,
    ) -> Result<Self> {
        let canvas = artwork.preview(2_048);
        let source = PageSource {
            original,
            hash,
            codec: codec(format)?,
            thumbnail,
        };
        Ok(Self {
            artwork,
            canvas,
            thumbnail: pixels,
            source,
        })
    }
}

#[derive(Clone)]
pub struct SavedProject {
    pub path: PathBuf,
    pub lettering: Option<Lettering>,
    pub repair_thumbnail: bool,
    project_id: Uuid,
    page_id: Uuid,
    revision: i64,
}

pub fn open(path: &Path) -> Result<(PreparedArtwork, SavedProject)> {
    let path = path.canonicalize()?;
    // Opening read-write lets SQLite recover a hot journal before the first query.
    let mut db = connection(&path, OpenFlags::SQLITE_OPEN_READ_WRITE)
        .or_else(|_| connection(&path, OpenFlags::SQLITE_OPEN_READ_ONLY))?;
    let tx = db.transaction()?;
    check_format(&tx)?;
    let (project_id, revision, order, plain): (Vec<u8>, i64, String, bool) = tx.query_row(
        "SELECT project_id, revision, page_order, story_json = '{}' AND glossary_json = '[]'
         AND memory_json = '[]' AND workflow_json = '{}'
         FROM project WHERE id = 1 AND length(page_order) <= 256",
        [],
        |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?)),
    )?;
    let order: Vec<String> = serde_json::from_str(&order)?;
    let pages: i64 = tx.query_row("SELECT COUNT(*) FROM pages", [], |row| row.get(0))?;
    let has_assets: bool = tx.query_row("SELECT EXISTS(SELECT 1 FROM page_assets)", [], |row| {
        row.get(0)
    })?;
    // shortcut: this editor only handles one page and one text frame, extend loading when those editing features land.
    if order.len() != 1 || pages != 1 || !plain || has_assets {
        return Err("รุ่นนี้เปิดได้เฉพาะโปรเจกต์หน้าเดียวที่ไม่มีข้อมูลประมวลผลเพิ่มเติม".into());
    }
    let page_id = Uuid::parse_str(&order[0])?;
    let (name, width, height, edits): (String, u32, u32, String) = tx.query_row(
        "SELECT name, width, height, edits_json FROM pages
         WHERE page_id = ?1 AND length(CAST(name AS BLOB)) BETWEEN 1 AND 4096
         AND length(CAST(edits_json AS BLOB)) <= ?2",
        params![page_id.as_bytes(), MAX_EDITS_BYTES as i64],
        |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?)),
    )?;
    let edits: PageEdits = serde_json::from_str(&edits)?;
    if edits.lettering.len() > 1 {
        return Err("รุ่นนี้รองรับกล่องข้อความหนึ่งกล่องต่อโปรเจกต์".into());
    }
    let lettering = edits.lettering.into_iter().next();
    validate_lettering(lettering.as_ref(), width, height)?;

    let (declared_codec, declared_hash, original): (String, Vec<u8>, Vec<u8>) = tx.query_row(
        "SELECT codec, sha256, original FROM artwork WHERE page_id = ?1
         AND length(codec) <= 4 AND length(sha256) = 32 AND length(original) BETWEEN 1 AND ?2",
        params![page_id.as_bytes(), document::MAX_ENCODED as i64],
        |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)),
    )?;
    let stored_thumbnail = tx
        .query_row(
            "SELECT width, height, jpeg FROM thumbnails WHERE page_id = ?1 AND source_sha256 = ?2
         AND version = ?3 AND width BETWEEN 1 AND ?4 AND height BETWEEN 1 AND ?4
         AND length(jpeg) BETWEEN 1 AND ?5",
            params![
                page_id.as_bytes(),
                declared_hash,
                THUMBNAIL_VERSION,
                THUMBNAIL_EDGE,
                MAX_THUMBNAIL_BYTES as i64
            ],
            |row| {
                Ok(Thumbnail {
                    width: row.get(0)?,
                    height: row.get(1)?,
                    jpeg: row.get(2)?,
                })
            },
        )
        .optional()?;
    tx.commit()?;
    let hash: [u8; 32] = Sha256::digest(&original).into();
    if declared_hash != hash {
        return Err("ข้อมูลภาพต้นฉบับในโปรเจกต์ไม่ตรงกับ SHA-256".into());
    }

    let (artwork, format) = Artwork::decode(name, &original)?;
    if artwork.pixels.dimensions() != (width, height) || codec(format)? != declared_codec {
        return Err("ชนิดหรือขนาดภาพต้นฉบับไม่ตรงกับข้อมูลหน้า".into());
    }
    let (thumbnail, pixels, repair_thumbnail) = match stored_thumbnail
        .and_then(|thumb| thumb.decode().ok().map(|pixels| (thumb, pixels)))
    {
        Some((thumbnail, pixels)) => (thumbnail, pixels, false),
        None => {
            let thumbnail = Thumbnail::create(&artwork)?;
            let pixels = thumbnail.decode()?;
            (thumbnail, pixels, true)
        }
    };
    let saved = SavedProject {
        path,
        lettering,
        repair_thumbnail,
        project_id: Uuid::from_slice(&project_id)?,
        page_id,
        revision,
    };
    if revision < 1 {
        return Err("revision ของโปรเจกต์ไม่ถูกต้อง".into());
    }
    Ok((
        PreparedArtwork::new(artwork, original, format, hash, thumbnail, pixels)?,
        saved,
    ))
}

pub fn save_new(
    path: &Path,
    page: &Artwork,
    source: &PageSource,
    lettering: Option<Lettering>,
    previous: Option<&SavedProject>,
) -> Result<SavedProject> {
    let parent = path
        .parent()
        .filter(|part| !part.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    let parent = parent.canonicalize()?;
    let path = parent.join(path.file_name().ok_or("ไม่พบชื่อไฟล์โปรเจกต์")?);
    if let Some(saved) = previous
        && path
            .canonicalize()
            .is_ok_and(|absolute| absolute == saved.path)
    {
        return save(saved.clone(), source, lettering);
    }
    let (width, height) = page.pixels.dimensions();
    validate_lettering(lettering.as_ref(), width, height)?;
    let edits = encode_edits(lettering.as_ref())?;
    check_destination(&path)?;
    let temp = NamedTempFile::new_in(&parent)?;
    let mut db = connection(temp.path(), OpenFlags::SQLITE_OPEN_READ_WRITE)?;
    configure_writes(&db)?;
    let page_id = previous.map_or_else(Uuid::new_v4, |saved| saved.page_id);
    let project_id = Uuid::new_v4();
    let order = serde_json::to_string(&[page_id.to_string()])?;
    let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
    tx.pragma_update(None, "application_id", APPLICATION_ID)?;
    tx.pragma_update(None, "user_version", SCHEMA_VERSION)?;
    tx.execute_batch(SCHEMA)?;
    tx.execute(
        "INSERT INTO project (id, project_id, revision, page_order) VALUES (1, ?1, 1, ?2)",
        params![project_id.as_bytes(), order],
    )?;
    tx.execute(
        "INSERT INTO pages (page_id, name, width, height, edits_json) VALUES (?1, ?2, ?3, ?4, ?5)",
        params![page_id.as_bytes(), page.name, width, height, edits],
    )?;
    tx.execute(
        "INSERT INTO artwork (page_id, codec, sha256, original) VALUES (?1, ?2, ?3, ?4)",
        params![
            page_id.as_bytes(),
            source.codec,
            source.hash,
            source.original
        ],
    )?;
    write_thumbnail(&tx, page_id, source)?;
    tx.commit()?;
    db.close().map_err(|(_, error)| error)?;
    {
        let reopened = connection(temp.path(), OpenFlags::SQLITE_OPEN_READ_ONLY)?;
        check_format(&reopened)?;
        let result: String = reopened.pragma_query_value(None, "quick_check", |row| row.get(0))?;
        if result != "ok" {
            return Err("ตรวจไฟล์โปรเจกต์ก่อนเผยแพร่ไม่ผ่าน".into());
        }
    }
    temp.as_file().sync_all()?;
    check_destination(&path)?;
    temp.persist_noclobber(&path)
        .map_err(|error| publish_error(error.error))?;
    Ok(SavedProject {
        path,
        lettering,
        repair_thumbnail: false,
        project_id,
        page_id,
        revision: 1,
    })
}

pub fn save(
    mut saved: SavedProject,
    source: &PageSource,
    lettering: Option<Lettering>,
) -> Result<SavedProject> {
    let changed = saved.lettering != lettering;
    if !changed && !saved.repair_thumbnail {
        return Ok(saved);
    }
    let mut db = connection(&saved.path, OpenFlags::SQLITE_OPEN_READ_WRITE)?;
    check_format(&db)?;
    configure_writes(&db)?;
    let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
    check_format(&tx)?;
    let revision = saved
        .revision
        .checked_add(1)
        .ok_or("revision ของโปรเจกต์เกินขอบเขต")?;
    let written = tx.execute(
        "UPDATE project SET revision = ?1 WHERE id = 1 AND project_id = ?2 AND revision = ?3",
        params![revision, saved.project_id.as_bytes(), saved.revision],
    )?;
    if written != 1 {
        return Err("ไฟล์ถูกบันทึกจากอีกหน้าต่างแล้ว · ใช้บันทึกเป็นเพื่อเก็บงานของหน้าต่างนี้".into());
    }
    if changed {
        let (width, height) = tx.query_row(
            "SELECT width, height FROM pages WHERE page_id = ?1",
            [saved.page_id.as_bytes()],
            |row| Ok((row.get(0)?, row.get(1)?)),
        )?;
        validate_lettering(lettering.as_ref(), width, height)?;
        tx.execute(
            "UPDATE pages SET edits_json = ?1 WHERE page_id = ?2",
            params![encode_edits(lettering.as_ref())?, saved.page_id.as_bytes()],
        )?;
    }
    if saved.repair_thumbnail {
        write_thumbnail(&tx, saved.page_id, source)?;
    }
    tx.commit()?;
    saved.revision = revision;
    saved.lettering = lettering;
    saved.repair_thumbnail = false;
    Ok(saved)
}

fn connection(path: &Path, flags: OpenFlags) -> Result<Connection> {
    let db = Connection::open_with_flags(path, flags)?;
    db.busy_timeout(Duration::from_millis(800))?;
    db.set_limit(
        Limit::SQLITE_LIMIT_LENGTH,
        (document::MAX_ENCODED + 1024 * 1024) as i32,
    )?;
    db.pragma_update(None, "trusted_schema", false)?;
    Ok(db)
}

fn configure_writes(db: &Connection) -> Result<()> {
    db.pragma_update(None, "foreign_keys", true)?;
    let journal: String =
        db.pragma_update_and_check(None, "journal_mode", "DELETE", |row| row.get(0))?;
    db.pragma_update(None, "synchronous", "EXTRA")?;
    let durability: i32 = db.pragma_query_value(None, "synchronous", |row| row.get(0))?;
    let foreign_keys: bool = db.pragma_query_value(None, "foreign_keys", |row| row.get(0))?;
    if journal != "delete" || durability != 3 || !foreign_keys {
        return Err("เปิดโหมดบันทึกแบบปลอดภัยของ SQLite ไม่สำเร็จ".into());
    }
    Ok(())
}

fn check_format(db: &Connection) -> Result<()> {
    let id: i32 = db.pragma_query_value(None, "application_id", |row| row.get(0))?;
    if id != APPLICATION_ID {
        return Err("ไฟล์นี้ไม่ใช่โปรเจกต์ .mzk".into());
    }
    let version: u32 = db.pragma_query_value(None, "user_version", |row| row.get(0))?;
    if version != SCHEMA_VERSION {
        return Err(format!("รุ่นนี้ไม่รองรับสกุล .mzk schema {version}").into());
    }
    let invalid: bool = db.query_row(
        "SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE type IN ('trigger', 'view')
         OR (type = 'table' AND name NOT IN ('project','pages','artwork','page_assets','thumbnails')))",
        [], |row| row.get(0),
    )?;
    if invalid {
        return Err("โครงสร้างของไฟล์ .mzk ไม่รองรับ".into());
    }
    Ok(())
}

fn codec(format: ImageFormat) -> Result<&'static str> {
    match format {
        ImageFormat::Png => Ok("png"),
        ImageFormat::Jpeg => Ok("jpeg"),
        ImageFormat::WebP => Ok("webp"),
        _ => Err("รองรับภาพ PNG, JPEG และ WebP".into()),
    }
}

fn write_thumbnail(db: &Connection, page_id: Uuid, source: &PageSource) -> Result<()> {
    let thumb = &source.thumbnail;
    db.execute(
        "INSERT INTO thumbnails (page_id, source_sha256, version, width, height, jpeg)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6)
         ON CONFLICT(page_id) DO UPDATE SET source_sha256 = excluded.source_sha256,
         version = excluded.version, width = excluded.width, height = excluded.height, jpeg = excluded.jpeg",
        params![page_id.as_bytes(), source.hash, THUMBNAIL_VERSION, thumb.width, thumb.height, thumb.jpeg],
    )?;
    Ok(())
}

fn validate_lettering(lettering: Option<&Lettering>, width: u32, height: u32) -> Result<()> {
    if let Some(frame) = lettering
        && (frame.text.chars().count() > document::MAX_TEXT
            || frame.width == 0
            || frame.height == 0
            || frame
                .x
                .checked_add(frame.width)
                .is_none_or(|end| end > width)
            || frame
                .y
                .checked_add(frame.height)
                .is_none_or(|end| end > height)
            || !(document::MIN_FONT..=document::MAX_FONT).contains(&frame.size)
            || frame.outline > document::MAX_OUTLINE)
    {
        return Err("ข้อมูลกรอบข้อความในโปรเจกต์ไม่ถูกต้องหรือเกินขอบเขตของรุ่นนี้".into());
    }
    Ok(())
}

fn encode_edits(lettering: Option<&Lettering>) -> Result<String> {
    let value = serde_json::to_string(&PageEdits {
        lettering: lettering.cloned().into_iter().collect(),
    })?;
    if value.len() > MAX_EDITS_BYTES {
        return Err("ข้อมูลกรอบข้อความเกินขอบเขตของไฟล์".into());
    }
    Ok(value)
}

fn check_destination(path: &Path) -> Result<()> {
    // shortcut: publish to an unused name, enable replacement when existing-file ownership can be checked safely.
    for suffix in ["", "-journal", "-wal", "-shm"] {
        let mut candidate = path.as_os_str().to_os_string();
        candidate.push(suffix);
        match fs::symlink_metadata(candidate) {
            Ok(_) => return Err("ชื่อไฟล์นี้มีไฟล์โปรเจกต์หรือไฟล์กู้คืนอยู่แล้ว · เลือกชื่อใหม่".into()),
            Err(error) if error.kind() == io::ErrorKind::NotFound => {}
            Err(error) => return Err(error.into()),
        }
    }
    Ok(())
}

fn publish_error(error: io::Error) -> Box<dyn std::error::Error> {
    if error.kind() == io::ErrorKind::AlreadyExists {
        "มีไฟล์ชื่อเดียวกันระหว่างบันทึก · เลือกชื่อใหม่".into()
    } else {
        error.into()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn import_fixture(directory: &Path) -> Result<PreparedArtwork> {
        let path = directory.join("ต้นฉบับ.png");
        let mut pixels = RgbaImage::from_pixel(640, 480, image::Rgba([0, 0, 0, 0]));
        pixels.put_pixel(630, 470, image::Rgba([180, 110, 90, 255]));
        pixels.save(&path)?;
        PreparedArtwork::import(&path)
    }

    #[test]
    fn thai_project_round_trips_and_text_save_keeps_artwork_and_thumbnail() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let fixture = import_fixture(directory.path())?;
        let path = directory.path().join("โครงการ.mzk");
        let mut frame = Lettering::at(640, 480, 80, 50);
        frame.text = "สักสองหรือสามเดือนก่อนมั้ง?\nน้ำ เก้าอี้ 123".into();
        frame.outline_color = [244, 199, 29, 200];
        frame.underline = true;
        let first = save_new(
            &path,
            &fixture.artwork,
            &fixture.source,
            Some(frame.clone()),
            None,
        )?;
        let (opened, read) = open(&path)?;
        assert_eq!(read.revision, 1);
        assert_eq!(first.project_id, read.project_id);
        assert_eq!(first.page_id, read.page_id);
        assert_eq!(read.lettering.as_ref(), Some(&frame));
        assert_eq!(opened.artwork.name, "ต้นฉบับ.png");
        assert_eq!(opened.artwork.pixels, fixture.artwork.pixels);
        assert_eq!(opened.thumbnail.dimensions(), (320, 240));
        assert_eq!(opened.thumbnail.get_pixel(0, 0).0, [255; 4]);
        assert_eq!(opened.source.original, fixture.source.original);
        assert_eq!(opened.source.thumbnail.jpeg, fixture.source.thumbnail.jpeg);

        frame.text = "แก้ใหม่แล้วบันทึก".into();
        let second = save(read, &opened.source, Some(frame.clone()))?;
        assert_eq!(second.revision, 2);
        let (again, current) = open(&path)?;
        assert_eq!(current.lettering.as_ref(), Some(&frame));
        assert_eq!(again.source.original, fixture.source.original);
        assert_eq!(again.source.thumbnail.jpeg, fixture.source.thumbnail.jpeg);
        assert_eq!(
            save(current.clone(), &again.source, Some(frame.clone()))?.revision,
            2
        );

        let copy = directory.path().join("สำเนา.mzk");
        let copied = save_new(
            &copy,
            &again.artwork,
            &again.source,
            Some(frame),
            Some(&current),
        )?;
        assert_eq!(copied.page_id, current.page_id);
        assert_ne!(copied.project_id, current.project_id);
        assert_eq!(open(&copy)?.1.lettering, current.lettering);
        assert_eq!(open(&path)?.1.revision, 2);
        assert!(save_new(&copy, &again.artwork, &again.source, None, None).is_err());
        assert_eq!(open(&copy)?.1.lettering, current.lettering);
        Ok(())
    }

    #[test]
    fn stale_and_locked_writes_preserve_the_committed_revision() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let fixture = import_fixture(directory.path())?;
        let path = directory.path().join("test.mzk");
        let mut frame = Lettering::at(640, 480, 80, 50);
        let initial = save_new(&path, &fixture.artwork, &fixture.source, None, None)?;
        let (_, stale) = open(&path)?;
        let mut locker = connection(&path, OpenFlags::SQLITE_OPEN_READ_WRITE)?;
        let lock = locker.transaction_with_behavior(TransactionBehavior::Immediate)?;
        frame.text = "ฉบับใหม่".into();
        assert!(save(initial.clone(), &fixture.source, Some(frame.clone())).is_err());
        lock.rollback()?;
        assert_eq!(open(&path)?.1.revision, 1);

        let committed = save(initial, &fixture.source, Some(frame.clone()))?;
        let mut losing_edit = frame.clone();
        losing_edit.text = "อีกหน้าต่าง".into();
        let conflict = save(stale, &fixture.source, Some(losing_edit))
            .err()
            .unwrap();
        assert!(conflict.to_string().contains("อีกหน้าต่าง"));
        let mut invalid = frame.clone();
        invalid.width = u32::MAX;
        assert!(save(committed, &fixture.source, Some(invalid)).is_err());
        let (_, current) = open(&path)?;
        assert_eq!(current.revision, 2);
        assert_eq!(current.lettering, Some(frame));
        Ok(())
    }

    #[test]
    fn repairs_thumbnail_but_rejects_invalid_project_or_original() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let fixture = import_fixture(directory.path())?;
        let path = directory.path().join("test.mzk");
        save_new(&path, &fixture.artwork, &fixture.source, None, None)?;
        let db = connection(&path, OpenFlags::SQLITE_OPEN_READ_WRITE)?;
        db.execute("UPDATE thumbnails SET jpeg = X'FFD80000'", [])?;
        let (opened, damaged) = open(&path)?;
        assert!(damaged.repair_thumbnail);
        assert_eq!(opened.thumbnail, fixture.thumbnail);
        save(damaged, &opened.source, None)?;
        assert!(!open(&path)?.1.repair_thumbnail);
        db.execute("DELETE FROM thumbnails", [])?;
        assert!(open(&path)?.1.repair_thumbnail);

        db.pragma_update(None, "user_version", 2)?;
        assert!(open(&path).err().unwrap().to_string().contains("schema 2"));
        db.pragma_update(None, "user_version", SCHEMA_VERSION)?;
        db.execute("UPDATE artwork SET original = X'0001'", [])?;
        assert!(open(&path).err().unwrap().to_string().contains("SHA-256"));
        db.pragma_update(None, "application_id", 0)?;
        assert!(
            open(&path)
                .err()
                .unwrap()
                .to_string()
                .contains("ไม่ใช่โปรเจกต์")
        );
        Ok(())
    }
}
