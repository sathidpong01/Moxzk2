use crate::{
    clean_patch::{self, CleanPatch},
    document::{self, Artwork, Lettering, PixelRect, Result, SourceRegion},
    ocr::Reader,
    paint::Tile,
    story::{self, Story},
    workflow::Recipe,
};
use image::{ImageFormat, ImageReader, RgbaImage, codecs::jpeg::JpegEncoder};
use rusqlite::{
    Connection, OpenFlags, OptionalExtension, TransactionBehavior, limits::Limit, params,
};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{HashMap, HashSet},
    fs::{self, File},
    io::{self, Cursor, Read, Write},
    path::{Path, PathBuf},
    sync::Arc,
    time::Duration,
};
use tempfile::NamedTempFile;
use uuid::Uuid;

const APPLICATION_ID: i32 = 0x4D5A4B20;
const SCHEMA_VERSION: u32 = 1;
const THUMBNAIL_EDGE: u32 = 320;
const THUMBNAIL_VERSION: u32 = 1;
const MAX_THUMBNAIL_BYTES: usize = 256 * 1024;
const MAX_EDITS_BYTES: usize = 64 * 1024 * 1024;
const MAX_ORDER_BYTES: usize = 1024 * 1024;
const MAX_WORKFLOW_BYTES: usize = 4096;
const MAX_DOCUMENT_TEXT_BYTES: usize = 64 * 1024 * 1024;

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
struct Workflow {
    #[serde(default, skip_serializing_if = "is_default_reader")]
    reader: Reader,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    recipe: Option<Recipe>,
}

fn is_default_reader(reader: &Reader) -> bool {
    *reader == Reader::default()
}

#[derive(Debug, Deserialize, PartialEq)]
#[serde(deny_unknown_fields)]
struct PageEdits {
    lettering: Vec<Lettering>,
    #[serde(default)]
    regions: Vec<SourceRegion>,
    #[serde(default)]
    clean_patches: Vec<CleanPatch>,
    #[serde(default)]
    paint_tiles: Vec<Tile>,
}

#[derive(Clone, Copy, PartialEq, Serialize)]
pub struct PageEditsRef<'a> {
    pub lettering: &'a [Lettering],
    #[serde(skip_serializing_if = "<[SourceRegion]>::is_empty")]
    pub regions: &'a [SourceRegion],
    #[serde(skip_serializing_if = "<[CleanPatch]>::is_empty")]
    pub clean_patches: &'a [CleanPatch],
    #[serde(skip_serializing_if = "<[Tile]>::is_empty")]
    pub paint_tiles: &'a [Tile],
}

impl PageEdits {
    fn as_ref(&self) -> PageEditsRef<'_> {
        PageEditsRef {
            lettering: &self.lettering,
            regions: &self.regions,
            clean_patches: &self.clean_patches,
            paint_tiles: &self.paint_tiles,
        }
    }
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

#[derive(Clone)]
pub struct ProjectPage {
    pub id: Uuid,
    pub name: String,
    pub lettering: Vec<Lettering>,
    pub regions: Vec<SourceRegion>,
    pub clean_patches: Vec<CleanPatch>,
    pub paint_tiles: Vec<Tile>,
    width: u32,
    height: u32,
    hash: [u8; 32],
    codec: String,
    pending_image: Option<Arc<NamedTempFile>>,
    pending_thumbnail: Option<Arc<Thumbnail>>,
}

impl ProjectPage {
    pub fn dimensions(&self) -> (u32, u32) {
        (self.width, self.height)
    }

    pub fn artwork_identity(&self) -> [u8; 32] {
        self.hash
    }

    pub fn has_artwork_edits(&self) -> bool {
        !self.clean_patches.is_empty() || !self.paint_tiles.is_empty()
    }

    fn needs_asset_source(&self) -> bool {
        self.clean_patches.iter().any(|patch| !patch.is_staged())
            || self.paint_tiles.iter().any(|tile| !tile.is_staged())
    }

    pub fn same_clean_base(&self, other: &Self) -> bool {
        self.id == other.id && self.hash == other.hash && self.clean_patches == other.clean_patches
    }

    pub(super) fn edits(&self) -> PageEditsRef<'_> {
        PageEditsRef {
            lettering: &self.lettering,
            regions: &self.regions,
            clean_patches: &self.clean_patches,
            paint_tiles: &self.paint_tiles,
        }
    }

    pub fn import(path: &Path) -> Result<Self> {
        let original = read_image_bytes(path)?;
        let name = path
            .file_name()
            .ok_or("ไม่พบชื่อไฟล์ภาพ")?
            .to_string_lossy()
            .into_owned();
        let (artwork, format) = Artwork::decode(name.clone(), &original)?;
        let (width, height) = artwork.pixels.dimensions();
        let thumbnail = Thumbnail::create(&artwork)?;
        let codec = codec(format)?.to_owned();
        let hash = Sha256::digest(&original).into();

        // Keep a stable copy of the imported bytes without retaining every decoded page in RAM.
        let mut staged = NamedTempFile::new()?;
        staged.write_all(&original)?;
        Ok(Self {
            id: Uuid::new_v4(),
            name,
            lettering: Vec::new(),
            regions: Vec::new(),
            clean_patches: Vec::new(),
            paint_tiles: Vec::new(),
            width,
            height,
            hash,
            codec,
            pending_image: Some(Arc::new(staged)),
            pending_thumbnail: Some(Arc::new(thumbnail)),
        })
    }

    pub fn mark_saved(&mut self) {
        self.pending_image = None;
        self.pending_thumbnail = None;
    }
}

pub struct PreparedArtwork {
    pub artwork: Artwork,
    pub canvas: RgbaImage,
    pub paint: Vec<(Tile, RgbaImage)>,
    repaired_thumbnail: Option<Arc<Thumbnail>>,
}

impl PreparedArtwork {
    pub fn apply_thumbnail_repair(&mut self, page: &mut ProjectPage) -> bool {
        if let Some(thumbnail) = self.repaired_thumbnail.take() {
            page.pending_thumbnail = Some(thumbnail);
            true
        } else {
            false
        }
    }
}

#[derive(Clone)]
pub struct SavedProject {
    pub path: PathBuf,
    pub reader: Reader,
    pub recipe: Option<Recipe>,
    pub story: Arc<Story>,
    project_id: Uuid,
    revision: i64,
    order: Arc<Vec<Uuid>>,
    edits: Arc<HashMap<Uuid, PageEdits>>,
}

#[derive(Clone, Copy)]
pub struct SaveMetadata<'a> {
    reader: Reader,
    story: Option<&'a Arc<Story>>,
    recipe: Option<Option<Recipe>>,
}

impl From<Reader> for SaveMetadata<'_> {
    fn from(reader: Reader) -> Self {
        Self {
            reader,
            story: None,
            recipe: None,
        }
    }
}

impl<'a> From<(Reader, &'a Arc<Story>)> for SaveMetadata<'a> {
    fn from((reader, story): (Reader, &'a Arc<Story>)) -> Self {
        Self {
            reader,
            story: Some(story),
            recipe: None,
        }
    }
}

impl<'a> From<(Reader, &'a Arc<Story>, Option<Recipe>)> for SaveMetadata<'a> {
    fn from((reader, story, recipe): (Reader, &'a Arc<Story>, Option<Recipe>)) -> Self {
        Self {
            reader,
            story: Some(story),
            recipe: Some(recipe),
        }
    }
}

impl SavedProject {
    pub fn id(&self) -> Uuid {
        self.project_id
    }

    pub fn matches<'a>(
        &self,
        pages: &[ProjectPage],
        metadata: impl Into<SaveMetadata<'a>>,
        current: Option<(Uuid, PageEditsRef<'_>)>,
    ) -> bool {
        let metadata = metadata.into();
        self.reader == metadata.reader
            && metadata.recipe.is_none_or(|recipe| recipe == self.recipe)
            && metadata.story.is_none_or(|story| *story == self.story)
            && self
                .order
                .iter()
                .copied()
                .eq(pages.iter().map(|page| page.id))
            && pages.iter().all(|page| {
                let edits = current
                    .filter(|(id, _)| *id == page.id)
                    .map_or_else(|| page.edits(), |(_, edits)| edits);
                self.edits
                    .get(&page.id)
                    .is_some_and(|saved| saved.as_ref() == edits)
            })
    }

    fn update(&mut self, pages: &[ProjectPage]) {
        self.order = Arc::new(pages.iter().map(|page| page.id).collect());
        self.edits = Arc::new(
            pages
                .iter()
                .map(|page| {
                    (
                        page.id,
                        PageEdits {
                            lettering: page.lettering.clone(),
                            regions: page.regions.clone(),
                            clean_patches: page.clean_patches.clone(),
                            paint_tiles: page.paint_tiles.clone(),
                        },
                    )
                })
                .collect(),
        );
    }
}

pub fn open(path: &Path) -> Result<(Vec<ProjectPage>, SavedProject)> {
    let path = path.canonicalize()?;
    let mut db = open_read(&path)?;
    let tx = db.transaction()?;
    check_format(&tx)?;
    let (project_id, revision, order, memory, workflow, notes, glossary): (
        Vec<u8>,
        i64,
        String,
        String,
        String,
        String,
        String,
    ) = tx.query_row(
        "SELECT project_id, revision, page_order, memory_json, workflow_json,
                story_json, glossary_json
         FROM project WHERE id = 1 AND length(project_id) = 16
         AND length(CAST(page_order AS BLOB)) <= ?1 AND length(CAST(workflow_json AS BLOB)) <= ?2
         AND length(CAST(story_json AS BLOB)) <= ?3 AND length(CAST(glossary_json AS BLOB)) <= ?3
         AND length(CAST(memory_json AS BLOB)) <= ?4",
        params![
            MAX_ORDER_BYTES as i64,
            MAX_WORKFLOW_BYTES as i64,
            story::MAX_JSON_BYTES as i64,
            story::MAX_MEMORY_BYTES as i64,
        ],
        |row| {
            Ok((
                row.get(0)?,
                row.get(1)?,
                row.get(2)?,
                row.get(3)?,
                row.get(4)?,
                row.get(5)?,
                row.get(6)?,
            ))
        },
    )?;
    if revision < 1 {
        return Err("revision ของโปรเจกต์ไม่ถูกต้อง".into());
    }
    let story = Arc::new(
        Story::decode(&notes, &glossary, &memory)
            .map_err(|error| format!("อ่านบริบทเรื่องของโปรเจกต์ไม่สำเร็จ · {error}"))?,
    );
    let Workflow { reader, recipe } = serde_json::from_str(&workflow)
        .map_err(|error| format!("การตั้งค่าวิธีอ่านของโปรเจกต์ไม่รองรับ · {error}"))?;
    let order: Vec<String> = serde_json::from_str(&order)?;
    let count: i64 = tx.query_row("SELECT COUNT(*) FROM pages", [], |row| row.get(0))?;
    if count != order.len() as i64 {
        return Err("จำนวนหน้าในโปรเจกต์ไม่ตรงกับลำดับหน้า".into());
    }

    let mut seen = HashSet::new();
    let mut pages = Vec::with_capacity(order.len());
    let mut text_bytes = 0;
    {
        let mut statement = tx.prepare(
            "SELECT p.name, p.width, p.height, p.edits_json, a.codec, a.sha256
             FROM pages p JOIN artwork a USING (page_id)
             WHERE p.page_id = ?1 AND length(CAST(p.name AS BLOB)) BETWEEN 1 AND 4096
             AND length(CAST(p.edits_json AS BLOB)) <= ?2 AND length(a.codec) <= 4
             AND length(a.sha256) = 32 AND length(a.original) BETWEEN 1 AND ?3",
        )?;
        for key in order {
            let id = Uuid::parse_str(&key)?;
            if !seen.insert(id) {
                return Err("ลำดับในโปรเจกต์มีหน้าเดียวกันซ้ำ".into());
            }
            let (name, width, height, edits, codec, hash) = statement.query_row(
                params![
                    id.as_bytes(),
                    MAX_EDITS_BYTES as i64,
                    document::MAX_ENCODED as i64
                ],
                |row| {
                    Ok((
                        row.get(0)?,
                        row.get(1)?,
                        row.get(2)?,
                        row.get::<_, String>(3)?,
                        row.get::<_, String>(4)?,
                        row.get(5)?,
                    ))
                },
            )?;
            let mut edits: PageEdits = serde_json::from_str(&edits)?;
            // The first v1 writer stored one frame without an ID. Use its page's stable identity.
            if let [frame] = edits.lettering.as_mut_slice()
                && frame.id.is_nil()
            {
                frame.id = id;
            }
            document::validate_dimensions(width, height)?;
            validate_edits(edits.as_ref(), width, height)?;
            text_bytes += edits.as_ref().text_bytes();
            check_text_budget(text_bytes)?;
            if !matches!(codec.as_str(), "png" | "jpeg" | "webp") {
                return Err("ชนิดภาพในโปรเจกต์ไม่รองรับ".into());
            }
            pages.push(ProjectPage {
                id,
                name,
                width,
                height,
                codec,
                hash,
                lettering: edits.lettering,
                regions: edits.regions,
                clean_patches: edits.clean_patches,
                paint_tiles: edits.paint_tiles,
                pending_image: None,
                pending_thumbnail: None,
            });
        }
    }
    if story.memories.keys().any(|id| !seen.contains(id)) {
        return Err("บริบทสะสมอ้างถึงหน้าที่ไม่มีอยู่".into());
    }
    check_asset_index(&tx, &pages)?;
    tx.commit()?;

    let mut saved = SavedProject {
        path,
        reader,
        recipe,
        story,
        project_id: Uuid::from_slice(&project_id)?,
        revision,
        order: Arc::default(),
        edits: Arc::default(),
    };
    saved.update(&pages);
    Ok((pages, saved))
}

pub fn load_page(page: &ProjectPage, saved: Option<&SavedProject>) -> Result<PreparedArtwork> {
    let db = if page.pending_image.is_none() {
        Some(open_saved(saved)?)
    } else {
        None
    };
    let artwork = decode_artwork(page, db.as_ref())?;
    let valid_thumbnail =
        read_thumbnail(page, db.as_ref())?.is_some_and(|thumbnail| thumbnail.decode().is_ok());
    let repaired_thumbnail = if valid_thumbnail {
        None
    } else {
        Some(Arc::new(Thumbnail::create(&artwork)?))
    };
    let canvas = clean_canvas(page, &artwork, db.as_ref())?;
    let paint = page
        .paint_tiles
        .iter()
        .map(|tile| {
            Ok((
                tile.clone(),
                tile.decode(&paint_png(page.id, tile, db.as_ref())?)?,
            ))
        })
        .collect::<Result<_>>()?;
    Ok(PreparedArtwork {
        artwork,
        canvas,
        paint,
        repaired_thumbnail,
    })
}

pub fn render_canvas(
    page: &ProjectPage,
    original: &Artwork,
    saved: Option<&SavedProject>,
) -> Result<RgbaImage> {
    let db = clean_source(page, saved)?;
    clean_canvas(page, original, db.as_ref())
}

fn clean_canvas(
    page: &ProjectPage,
    original: &Artwork,
    db: Option<&Connection>,
) -> Result<RgbaImage> {
    if page.clean_patches.is_empty() {
        return Ok(original.preview(2_048));
    }
    let mut clean = Artwork {
        name: original.name.clone(),
        pixels: original.pixels.clone(),
    };
    composite_layers(page, &mut clean.pixels, page_bounds(page), db, false)?;
    Ok(clean.preview(2_048))
}

pub fn compose_loaded_artwork(
    page: &ProjectPage,
    original: &Artwork,
    saved: Option<&SavedProject>,
) -> Result<Artwork> {
    let db = artwork_asset_source(page, saved)?;
    compose_from_original(page, original, db.as_ref())
}

fn compose_from_original(
    page: &ProjectPage,
    original: &Artwork,
    db: Option<&Connection>,
) -> Result<Artwork> {
    let mut cleaned = Artwork {
        name: original.name.clone(),
        pixels: original.pixels.clone(),
    };
    composite_layers(page, &mut cleaned.pixels, page_bounds(page), db, true)?;
    Ok(cleaned)
}

pub fn load_composited_artwork(
    page: &ProjectPage,
    saved: Option<&SavedProject>,
) -> Result<Artwork> {
    let db = if page.pending_image.is_none() {
        Some(open_saved(saved)?)
    } else {
        artwork_asset_source(page, saved)?
    };
    let mut artwork = decode_artwork(page, db.as_ref())?;
    composite_layers(
        page,
        &mut artwork.pixels,
        page_bounds(page),
        db.as_ref(),
        true,
    )?;
    Ok(artwork)
}

pub fn sample_area(
    page: &ProjectPage,
    original: &Artwork,
    saved: Option<&SavedProject>,
    area: PixelRect,
    include_paint: bool,
) -> Result<RgbaImage> {
    let (width, height) = original.pixels.dimensions();
    if !area.within(width, height) {
        return Err("ตำแหน่งดูดสีอยู่นอกภาพ".into());
    }
    let db = if include_paint {
        artwork_asset_source(page, saved)?
    } else {
        clean_source(page, saved)?
    };
    let mut sample = RgbaImage::from_pixel(area.width, area.height, image::Rgba([255; 4]));
    let crop = image::imageops::crop_imm(&original.pixels, area.x, area.y, area.width, area.height);
    image::imageops::overlay(&mut sample, &crop.to_image(), 0, 0);
    composite_layers(page, &mut sample, area, db.as_ref(), include_paint)?;
    Ok(sample)
}

fn page_bounds(page: &ProjectPage) -> PixelRect {
    PixelRect {
        x: 0,
        y: 0,
        width: page.width,
        height: page.height,
    }
}

fn composite_layers(
    page: &ProjectPage,
    target: &mut RgbaImage,
    area: PixelRect,
    db: Option<&Connection>,
    include_paint: bool,
) -> Result<()> {
    let mut place = |pixels: &RgbaImage, bounds: PixelRect| {
        image::imageops::overlay(
            target,
            pixels,
            i64::from(bounds.x) - i64::from(area.x),
            i64::from(bounds.y) - i64::from(area.y),
        );
    };
    for patch in page
        .clean_patches
        .iter()
        .filter(|patch| patch.bounds.intersects(area))
    {
        let png = read_clean_png(page.id, patch, db)?;
        let pixels = image::load_from_memory_with_format(&png, ImageFormat::Png)?.into_rgba8();
        place(&pixels, patch.bounds);
    }
    if include_paint {
        for tile in page
            .paint_tiles
            .iter()
            .filter(|tile| tile.bounds.intersects(area))
        {
            let pixels = tile.decode(&paint_png(page.id, tile, db)?)?;
            place(&pixels, tile.bounds);
        }
    }
    Ok(())
}

fn artwork_asset_source(
    page: &ProjectPage,
    saved: Option<&SavedProject>,
) -> Result<Option<Connection>> {
    if page.needs_asset_source() {
        open_saved(saved).map(Some)
    } else {
        Ok(None)
    }
}

fn clean_source(page: &ProjectPage, saved: Option<&SavedProject>) -> Result<Option<Connection>> {
    if page.clean_patches.iter().any(|patch| !patch.is_staged()) {
        return open_saved(saved).map(Some);
    }
    Ok(None)
}

pub fn load_artwork(page: &ProjectPage, saved: Option<&SavedProject>) -> Result<Artwork> {
    let db = if page.pending_image.is_none() {
        Some(open_saved(saved)?)
    } else {
        None
    };
    decode_artwork(page, db.as_ref())
}

pub fn original_bytes(page: &ProjectPage, saved: Option<&SavedProject>) -> Result<Vec<u8>> {
    let db = if page.pending_image.is_none() {
        Some(open_saved(saved)?)
    } else {
        None
    };
    read_original(page, db.as_ref())
}

fn decode_artwork(page: &ProjectPage, db: Option<&Connection>) -> Result<Artwork> {
    let original = read_original(page, db)?;
    let (artwork, format) = Artwork::decode(page.name.clone(), &original)?;
    if artwork.pixels.dimensions() != (page.width, page.height) || codec(format)? != page.codec {
        return Err("ชนิดหรือขนาดภาพต้นฉบับไม่ตรงกับข้อมูลหน้า".into());
    }
    Ok(artwork)
}

pub fn load_thumbnails(
    pages: &[ProjectPage],
    saved: Option<&SavedProject>,
) -> Vec<(Uuid, Option<RgbaImage>)> {
    let db = saved.and_then(|saved| open_saved(Some(saved)).ok());
    pages
        .iter()
        .map(|page| {
            let thumbnail = read_thumbnail(page, db.as_ref())
                .ok()
                .flatten()
                .and_then(|thumbnail| thumbnail.decode().ok());
            (page.id, thumbnail)
        })
        .collect()
}

fn read_image_bytes(path: &Path) -> Result<Vec<u8>> {
    let mut bytes = Vec::new();
    File::open(path)?
        .take(document::MAX_ENCODED + 1)
        .read_to_end(&mut bytes)?;
    if bytes.len() as u64 > document::MAX_ENCODED {
        return Err("ไฟล์ภาพเกิน 64 MiB".into());
    }
    Ok(bytes)
}

fn read_original(page: &ProjectPage, db: Option<&Connection>) -> Result<Vec<u8>> {
    let original: Vec<u8> = if let Some(staged) = &page.pending_image {
        read_image_bytes(staged.path())?
    } else {
        db.ok_or("ไม่พบแหล่งภาพต้นฉบับ")?.query_row(
            "SELECT original FROM artwork WHERE page_id = ?1 AND sha256 = ?2 AND codec = ?3
             AND length(original) BETWEEN 1 AND ?4",
            params![
                page.id.as_bytes(),
                page.hash,
                page.codec,
                document::MAX_ENCODED as i64
            ],
            |row| row.get(0),
        )?
    };
    let hash: [u8; 32] = Sha256::digest(&original).into();
    if page.hash != hash {
        return Err("ข้อมูลภาพต้นฉบับในโปรเจกต์ไม่ตรงกับ SHA-256".into());
    }
    Ok(original)
}

pub fn clean_patch_inputs(
    page: &ProjectPage,
    saved: Option<&SavedProject>,
    area: PixelRect,
) -> Result<Vec<(PixelRect, Vec<u8>)>> {
    let db = clean_source(page, saved)?;
    page.clean_patches
        .iter()
        .filter(|patch| area.intersects(patch.bounds))
        .map(|patch| Ok((patch.bounds, read_clean_png(page.id, patch, db.as_ref())?)))
        .collect()
}

fn read_clean_png(page: Uuid, patch: &CleanPatch, db: Option<&Connection>) -> Result<Vec<u8>> {
    let png = if let Some(png) = patch.staged_png()? {
        png
    } else {
        read_asset_png(page, &patch.asset_key(), patch.png_bytes, db)?
    };
    patch.verify_png(&png)?;
    Ok(png)
}

fn read_asset_png(page: Uuid, key: &str, size: u32, db: Option<&Connection>) -> Result<Vec<u8>> {
    Ok(db.ok_or("ไม่พบไฟล์ต้นทางของชั้นแก้ภาพ")?.query_row(
        "SELECT png FROM page_assets WHERE page_id = ?1 AND asset_key = ?2 AND length(png) = ?3",
        params![page.as_bytes(), key, size],
        |row| row.get(0),
    )?)
}

pub fn read_paint_tile(page: Uuid, tile: &Tile, saved: Option<&SavedProject>) -> Result<Vec<u8>> {
    if let Some(png) = tile.staged_png()? {
        return Ok(png);
    }
    read_asset_png(
        page,
        &tile.asset_key(),
        tile.png_bytes,
        Some(&open_saved(saved)?),
    )
}

fn paint_png(page: Uuid, tile: &Tile, db: Option<&Connection>) -> Result<Vec<u8>> {
    if let Some(png) = tile.staged_png()? {
        Ok(png)
    } else {
        read_asset_png(page, &tile.asset_key(), tile.png_bytes, db)
    }
}

fn sync_paint_tiles(
    db: &Connection,
    page: &ProjectPage,
    before: &[Tile],
    source: Option<&Connection>,
) -> Result<()> {
    let old: HashMap<_, _> = before.iter().map(|tile| (tile.origin(), tile)).collect();
    let current: HashSet<_> = page.paint_tiles.iter().map(Tile::origin).collect();
    for tile in before
        .iter()
        .filter(|tile| !current.contains(&tile.origin()))
    {
        if db.execute(
            "DELETE FROM page_assets WHERE page_id = ?1 AND asset_key = ?2",
            params![page.id.as_bytes(), tile.asset_key()],
        )? != 1
        {
            return Err("ไม่พบ tile Paint ที่ต้องลบ".into());
        }
    }
    for tile in &page.paint_tiles {
        if old
            .get(&tile.origin())
            .is_some_and(|existing| *existing == tile)
        {
            continue;
        }
        let png = paint_png(page.id, tile, source)?;
        tile.verify_png(&png)?;
        db.execute(
            "INSERT INTO page_assets (page_id, asset_key, png) VALUES (?1, ?2, ?3)
                    ON CONFLICT (page_id, asset_key) DO UPDATE SET png = excluded.png",
            params![page.id.as_bytes(), tile.asset_key(), png],
        )?;
    }
    Ok(())
}

fn sync_clean_patches(
    db: &Connection,
    page: &ProjectPage,
    before: &[CleanPatch],
    source: Option<&Connection>,
) -> Result<()> {
    for patch in before {
        if !page.clean_patches.iter().any(|new| new.id == patch.id) {
            let changes = db.execute(
                "DELETE FROM page_assets WHERE page_id = ?1 AND asset_key = ?2",
                params![page.id.as_bytes(), patch.asset_key()],
            )?;
            if changes != 1 {
                return Err("ไม่พบชั้นแก้ภาพที่ต้องนำออก".into());
            }
        }
    }
    for patch in &page.clean_patches {
        if let Some(existing) = before.iter().find(|old| old.id == patch.id) {
            if existing != patch {
                return Err("ชั้นแก้ภาพที่ใช้ ID เดิมมีข้อมูลไม่ตรงกัน".into());
            }
            continue;
        }
        let bytes = read_clean_png(page.id, patch, source)?;
        db.execute(
            "INSERT INTO page_assets (page_id, asset_key, png) VALUES (?1, ?2, ?3)",
            params![page.id.as_bytes(), patch.asset_key(), bytes],
        )?;
    }
    Ok(())
}

pub fn check_clean_budget(pages: &[ProjectPage], added_bytes: impl Fn(Uuid) -> u64) -> Result<()> {
    let mut total = 0;
    for page in pages {
        let page_bytes = added_bytes(page.id)
            + page
                .clean_patches
                .iter()
                .map(|patch| u64::from(patch.png_bytes))
                .chain(
                    page.paint_tiles
                        .iter()
                        .map(|tile| u64::from(tile.png_bytes)),
                )
                .sum::<u64>();
        if page_bytes > clean_patch::MAX_PAGE_BYTES {
            return Err("ชั้นแก้ภาพในหน้ามีขนาดรวมเกิน 64 MiB".into());
        }
        total += page_bytes;
        if total > clean_patch::MAX_PROJECT_BYTES {
            return Err("ชั้นแก้ภาพในโปรเจกต์มีขนาดรวมเกิน 512 MiB".into());
        }
    }
    Ok(())
}

fn check_asset_index(db: &Connection, pages: &[ProjectPage]) -> Result<()> {
    check_clean_budget(pages, |_| 0)?;
    let mut expected: HashMap<_, _> = pages
        .iter()
        .flat_map(|page| {
            page.clean_patches
                .iter()
                .map(move |patch| ((page.id, patch.asset_key()), patch.png_bytes))
                .chain(
                    page.paint_tiles
                        .iter()
                        .map(move |tile| ((page.id, tile.asset_key()), tile.png_bytes)),
                )
        })
        .collect();
    let mut select = db.prepare(
        "SELECT page_id, asset_key, length(png)
        FROM page_assets WHERE length(page_id) = 16 AND length(asset_key) <= 42",
    )?;
    let mut rows = select.query([])?;
    let mut count = 0_i64;
    while let Some(row) = rows.next()? {
        let bytes: Vec<u8> = row.get(0)?;
        let key = (Uuid::from_slice(&bytes)?, row.get::<_, String>(1)?);
        if expected.remove(&key).map(i64::from) != Some(row.get::<_, i64>(2)?) {
            return Err("ชั้นแก้ภาพหรือข้อมูลอ้างอิงในโปรเจกต์ไม่ตรงกัน".into());
        }
        count += 1;
    }
    let actual: i64 = db.query_row("SELECT COUNT(*) FROM page_assets", [], |row| row.get(0))?;
    if !expected.is_empty() || count != actual {
        return Err("ชั้นแก้ภาพหรือข้อมูลอ้างอิงในโปรเจกต์ไม่ครบ".into());
    }
    Ok(())
}

fn read_thumbnail(page: &ProjectPage, db: Option<&Connection>) -> Result<Option<Arc<Thumbnail>>> {
    if let Some(thumbnail) = &page.pending_thumbnail {
        return Ok(Some(Arc::clone(thumbnail)));
    }
    let Some(db) = db else { return Ok(None) };
    let thumbnail = db
        .query_row(
            "SELECT width, height, jpeg FROM thumbnails WHERE page_id = ?1 AND source_sha256 = ?2
         AND version = ?3 AND width BETWEEN 1 AND ?4 AND height BETWEEN 1 AND ?4
         AND length(jpeg) BETWEEN 1 AND ?5",
            params![
                page.id.as_bytes(),
                page.hash,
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
    Ok(thumbnail.map(Arc::new))
}

pub fn save_new<'a>(
    path: &Path,
    pages: &[ProjectPage],
    metadata: impl Into<SaveMetadata<'a>>,
    previous: Option<&SavedProject>,
) -> Result<SavedProject> {
    let SaveMetadata {
        reader,
        story,
        recipe,
    } = metadata.into();
    let recipe = recipe.unwrap_or_else(|| previous.and_then(|project| project.recipe));
    let story = story
        .or_else(|| previous.map(|project| &project.story))
        .cloned()
        .unwrap_or_default();
    check_story_pages(&story, pages)?;
    let (notes, glossary, memory) = story.encode()?;
    let parent = path
        .parent()
        .filter(|part| !part.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    let parent = parent.canonicalize()?;
    let path = parent.join(path.file_name().ok_or("ไม่พบชื่อไฟล์โปรเจกต์")?);
    check_text_budget(total_text_bytes(pages))?;
    check_clean_budget(pages, |_| 0)?;
    check_destination(&path)?;
    // Each immutable artwork is checked against the snapshot's hash. End reads
    // between pages so the user's project can commit while a draft is copied.
    let source = if pages
        .iter()
        .any(|page| page.pending_image.is_none() || page.needs_asset_source())
    {
        Some(open_saved(previous)?)
    } else {
        None
    };

    let temp = NamedTempFile::new_in(&parent)?;
    let mut db = connection(temp.path(), OpenFlags::SQLITE_OPEN_READ_WRITE)?;
    configure_writes(&db)?;
    let project_id = Uuid::new_v4();
    let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
    tx.pragma_update(None, "application_id", APPLICATION_ID)?;
    tx.pragma_update(None, "user_version", SCHEMA_VERSION)?;
    tx.execute_batch(SCHEMA)?;
    tx.execute(
        "INSERT INTO project (id, project_id, revision, page_order, workflow_json, story_json, glossary_json, memory_json)
         VALUES (1, ?1, 1, ?2, ?3, ?4, ?5, ?6)",
        params![project_id.as_bytes(), encode_order(pages)?, serde_json::to_string(&Workflow { reader, recipe })?, notes, glossary, memory],
    )?;
    for page in pages {
        insert_page(&tx, page, source.as_ref())?;
    }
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
    let mut saved = SavedProject {
        path,
        reader,
        recipe,
        story,
        project_id,
        revision: 1,
        order: Arc::default(),
        edits: Arc::default(),
    };
    saved.update(pages);
    Ok(saved)
}

pub fn save<'a>(
    saved: SavedProject,
    pages: &[ProjectPage],
    metadata: impl Into<SaveMetadata<'a>>,
) -> Result<SavedProject> {
    save_with_source(saved, pages, metadata, None)
}

pub fn save_with_source<'a>(
    mut saved: SavedProject,
    pages: &[ProjectPage],
    metadata: impl Into<SaveMetadata<'a>>,
    source: Option<&SavedProject>,
) -> Result<SavedProject> {
    let metadata = metadata.into();
    let SaveMetadata {
        reader,
        story,
        recipe,
    } = metadata;
    let recipe = recipe.unwrap_or(saved.recipe);
    let story = story.filter(|story| **story != saved.story);
    let structure_changed = !saved
        .order
        .iter()
        .copied()
        .eq(pages.iter().map(|page| page.id));
    if saved.matches(pages, metadata, None)
        && pages.iter().all(|page| page.pending_thumbnail.is_none())
    {
        return Ok(saved);
    }
    check_text_budget(total_text_bytes(pages))?;
    check_clean_budget(pages, |_| 0)?;
    if structure_changed || story.is_some() {
        check_story_pages(story.unwrap_or(&saved.story), pages)?;
    }
    let source = if pages
        .iter()
        .any(|page| page.pending_image.is_none() && !saved.edits.contains_key(&page.id))
    {
        let source = source
            .filter(|source| source.path != saved.path)
            .ok_or("ไม่พบไฟล์ต้นทางของหน้าที่เพิ่ม")?;
        Some(open_saved(Some(source))?)
    } else {
        None
    };
    let mut db = connection(&saved.path, OpenFlags::SQLITE_OPEN_READ_WRITE)?;
    check_format(&db)?;
    configure_writes(&db)?;
    let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
    check_format(&tx)?;
    let revision = saved
        .revision
        .checked_add(1)
        .ok_or("revision ของโปรเจกต์เกินขอบเขต")?;
    let written = if structure_changed {
        tx.execute(
            "UPDATE project SET revision = ?1, page_order = ?4 WHERE id = 1 AND project_id = ?2 AND revision = ?3",
            params![revision, saved.project_id.as_bytes(), saved.revision, encode_order(pages)?],
        )?
    } else {
        tx.execute(
            "UPDATE project SET revision = ?1 WHERE id = 1 AND project_id = ?2 AND revision = ?3",
            params![revision, saved.project_id.as_bytes(), saved.revision],
        )?
    };
    if written != 1 {
        return Err("ไฟล์ถูกบันทึกจากอีกหน้าต่างแล้ว · ใช้บันทึกเป็นเพื่อเก็บงานของหน้าต่างนี้".into());
    }
    if let Some(story) = story {
        let (notes, glossary, memory) = story.encode()?;
        tx.execute(
            "UPDATE project SET story_json = ?1, glossary_json = ?2, memory_json = ?3 WHERE id = 1",
            params![notes, glossary, memory],
        )?;
    }
    if saved.reader != reader || saved.recipe != recipe {
        tx.execute(
            "UPDATE project SET workflow_json = ?1 WHERE id = 1",
            [serde_json::to_string(&Workflow { reader, recipe })?],
        )?;
    }
    if structure_changed {
        let retained: HashSet<_> = pages.iter().map(|page| page.id).collect();
        for removed in saved.order.iter().filter(|id| !retained.contains(id)) {
            tx.execute("DELETE FROM pages WHERE page_id = ?1", [removed.as_bytes()])?;
        }
    }
    for page in pages {
        if let Some(before) = saved.edits.get(&page.id) {
            if before.as_ref() != page.edits() {
                validate_edits(page.edits(), page.width, page.height)?;
                let changed = tx.execute(
                    "UPDATE pages SET edits_json = ?1 WHERE page_id = ?2",
                    params![encode_edits(page.edits())?, page.id.as_bytes()],
                )?;
                if changed != 1 {
                    return Err("ไม่พบหน้าที่ต้องบันทึก".into());
                }
                if before.clean_patches != page.clean_patches {
                    sync_clean_patches(&tx, page, &before.clean_patches, source.as_ref())?;
                }
                if before.paint_tiles != page.paint_tiles {
                    sync_paint_tiles(&tx, page, &before.paint_tiles, source.as_ref())?;
                }
            }
            if let Some(thumbnail) = &page.pending_thumbnail {
                write_thumbnail(&tx, page, thumbnail)?;
            }
        } else {
            insert_page(&tx, page, source.as_ref())?;
        }
    }
    tx.commit()?;
    saved.revision = revision;
    saved.reader = reader;
    saved.recipe = recipe;
    if let Some(story) = story {
        saved.story = Arc::clone(story);
    }
    saved.update(pages);
    Ok(saved)
}

fn check_story_pages(story: &Story, pages: &[ProjectPage]) -> Result<()> {
    if !story.memories.is_empty() {
        let ids: HashSet<_> = pages.iter().map(|page| page.id).collect();
        if story.memories.keys().any(|page| !ids.contains(page)) {
            return Err("บริบทสะสมอ้างถึงหน้าที่ไม่มีอยู่".into());
        }
    }
    Ok(())
}

impl PageEditsRef<'_> {
    pub(super) fn text_bytes(self) -> usize {
        self.lettering
            .iter()
            .map(|frame| frame.text.len() + frame.source.len())
            .chain(self.regions.iter().map(|region| region.source.len()))
            .sum()
    }
}

fn total_text_bytes(pages: &[ProjectPage]) -> usize {
    pages.iter().map(|page| page.edits().text_bytes()).sum()
}

pub(super) fn check_text_budget(bytes: usize) -> Result<()> {
    if bytes > MAX_DOCUMENT_TEXT_BYTES {
        return Err("ข้อความรวมในโปรเจกต์เกิน 64 MiB".into());
    }
    Ok(())
}

fn encode_order(pages: &[ProjectPage]) -> Result<String> {
    let order: Vec<_> = pages.iter().map(|page| page.id.to_string()).collect();
    let order = serde_json::to_string(&order)?;
    if order.len() > MAX_ORDER_BYTES {
        return Err("ข้อมูลลำดับหน้าในโปรเจกต์เกินขอบเขตของรุ่นนี้".into());
    }
    Ok(order)
}

fn insert_page(db: &Connection, page: &ProjectPage, source: Option<&Connection>) -> Result<()> {
    validate_edits(page.edits(), page.width, page.height)?;
    let original = read_original(page, source)?;
    let thumbnail = if let Some(thumbnail) =
        read_thumbnail(page, source)?.filter(|value| value.decode().is_ok())
    {
        thumbnail
    } else {
        let (artwork, format) = Artwork::decode(page.name.clone(), &original)?;
        if artwork.pixels.dimensions() != (page.width, page.height) || codec(format)? != page.codec
        {
            return Err("ชนิดหรือขนาดภาพต้นฉบับไม่ตรงกับข้อมูลหน้า".into());
        }
        Arc::new(Thumbnail::create(&artwork)?)
    };
    db.execute(
        "INSERT INTO pages (page_id, name, width, height, edits_json) VALUES (?1, ?2, ?3, ?4, ?5)",
        params![
            page.id.as_bytes(),
            page.name,
            page.width,
            page.height,
            encode_edits(page.edits())?
        ],
    )?;
    db.execute(
        "INSERT INTO artwork (page_id, codec, sha256, original) VALUES (?1, ?2, ?3, ?4)",
        params![page.id.as_bytes(), page.codec, page.hash, original],
    )?;
    write_thumbnail(db, page, &thumbnail)?;
    sync_clean_patches(db, page, &[], source)?;
    sync_paint_tiles(db, page, &[], source)?;
    Ok(())
}

fn open_read(path: &Path) -> Result<Connection> {
    // Opening read-write lets SQLite recover a hot journal before the first query.
    connection(path, OpenFlags::SQLITE_OPEN_READ_WRITE)
        .or_else(|_| connection(path, OpenFlags::SQLITE_OPEN_READ_ONLY))
}

fn open_saved(saved: Option<&SavedProject>) -> Result<Connection> {
    let saved = saved.ok_or("ไม่พบไฟล์โปรเจกต์ต้นทาง")?;
    let db = open_read(&saved.path)?;
    check_format(&db)?;
    let id: Vec<u8> = db.query_row("SELECT project_id FROM project WHERE id = 1", [], |row| {
        row.get(0)
    })?;
    if id != saved.project_id.as_bytes() {
        return Err("ไฟล์ต้นทางถูกแทนที่ด้วยโปรเจกต์อื่น".into());
    }
    Ok(db)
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

fn write_thumbnail(db: &Connection, page: &ProjectPage, thumb: &Thumbnail) -> Result<()> {
    db.execute(
        "INSERT INTO thumbnails (page_id, source_sha256, version, width, height, jpeg)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6)
         ON CONFLICT(page_id) DO UPDATE SET source_sha256 = excluded.source_sha256,
         version = excluded.version, width = excluded.width, height = excluded.height, jpeg = excluded.jpeg",
        params![page.id.as_bytes(), page.hash, THUMBNAIL_VERSION, thumb.width, thumb.height, thumb.jpeg],
    )?;
    Ok(())
}

fn validate_edits(edits: PageEditsRef<'_>, width: u32, height: u32) -> Result<()> {
    if edits.lettering.len() > document::MAX_LETTERING_PER_PAGE
        || edits.regions.len() > document::MAX_SOURCE_REGIONS_PER_PAGE
    {
        return Err("จำนวนกรอบในหน้ามากเกินขอบเขตของรุ่นนี้".into());
    }
    let inside = |x: u32, y: u32, w: u32, h: u32| {
        w > 0
            && h > 0
            && x.checked_add(w).is_some_and(|end| end <= width)
            && y.checked_add(h).is_some_and(|end| end <= height)
    };
    let mut lettering = HashMap::new();
    for frame in edits.lettering {
        if frame.id.is_nil()
            || lettering
                .insert(frame.id, frame.source.is_empty())
                .is_some()
            || frame.text.chars().count() > document::MAX_TEXT
            || !document::valid_source_text(&frame.source)
            || !inside(frame.x, frame.y, frame.width, frame.height)
            || frame.font_family.trim().is_empty()
            || !(document::MIN_FONT..=document::MAX_FONT).contains(&frame.size)
            || !frame.line_spacing.is_finite()
            || !(document::MIN_LINE_SPACING..=document::MAX_LINE_SPACING)
                .contains(&frame.line_spacing)
            || !frame.outline.is_finite()
            || !(0.0..=document::MAX_OUTLINE).contains(&frame.outline)
        {
            return Err("ข้อมูลกรอบข้อความในโปรเจกต์ไม่ถูกต้องหรือเกินขอบเขตของรุ่นนี้".into());
        }
    }
    let mut region_ids = HashSet::new();
    let mut links = HashSet::new();
    for region in edits.regions {
        if region.id.is_nil()
            || !region_ids.insert(region.id)
            || lettering.contains_key(&region.id)
            || !document::valid_source_text(&region.source)
            || !region.bounds().within(width, height)
            || region
                .detection
                .is_some_and(|info| !info.valid(region.bounds(), width, height))
            || region
                .lettering_id
                .is_some_and(|id| lettering.get(&id) != Some(&true) || !links.insert(id))
        {
            return Err("ข้อมูลกรอบต้นฉบับหรือลิงก์คำแปลในโปรเจกต์ไม่ถูกต้อง".into());
        }
    }
    let mut paint_origins = HashSet::new();
    if edits
        .paint_tiles
        .iter()
        .any(|tile| !tile.valid(width, height) || !paint_origins.insert(tile.origin()))
    {
        return Err("ตำแหน่งหรือขนาด tile Paint ไม่ถูกต้อง".into());
    }
    let mut patch_ids = HashSet::new();
    if edits.clean_patches.len() > clean_patch::MAX_PATCHES_PER_PAGE
        || edits.clean_patches.iter().any(|patch| {
            !patch.valid(width, height)
                || lettering.contains_key(&patch.id)
                || region_ids.contains(&patch.id)
                || !patch_ids.insert(patch.id)
        })
    {
        return Err("ข้อมูลชั้นแก้ภาพไม่ถูกต้องหรือเกินขอบเขตของรุ่นนี้".into());
    }
    Ok(())
}

fn encode_edits(edits: PageEditsRef<'_>) -> Result<String> {
    let value = serde_json::to_string(&edits)?;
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

    #[test]
    fn story_only_save_conflict_save_as_and_invalid_metadata() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let path = dir.path().join("only-story.mzk");
        let copy = dir.path().join("copy.mzk");
        let reader = Reader::default();
        let old = save_new(&path, &[], reader, None)?;
        assert!(open(&path)?.1.story.is_empty());

        let story = Arc::new(Story {
            notes: "โทนอบอุ่น\r\n\nใช้คำว่า ฉัน🦊".into(),
            glossary: " Robin → โรบิน\r\n\nA → B\n".into(),
            ..Default::default()
        });
        let saved = save(old.clone(), &[], (reader, &story))?;
        assert!(!old.matches(&[], (reader, &story), None));
        assert!(saved.matches(&[], (reader, &story), None));
        assert_eq!(saved.revision, old.revision + 1);
        let (pages, opened) = open(&path)?;
        assert!(pages.is_empty());
        assert_eq!(opened.story, story);
        assert!(save(old, &[], (reader, &story)).is_err());
        save_new(&copy, &[], reader, Some(&opened))?;
        assert_eq!(open(&copy)?.1.story, story);

        let oversized = Arc::new(Story {
            notes: "🦊".repeat(4_001),
            ..Default::default()
        });
        assert!(save(saved, &[], (reader, &oversized)).is_err());
        assert_eq!(open(&path)?.1.story, story);
        let db = Connection::open(&copy)?;
        for bad in [r#"[]"#, r#"{"extra":1}"#, r#"{"notes":17}"#] {
            db.execute("UPDATE project SET story_json=?1", [bad])?;
            assert!(open(&copy).is_err());
        }
        db.execute(
            "UPDATE project SET story_json='{}', glossary_json=?1",
            [r#"["a\nb"]"#],
        )?;
        assert!(open(&copy).is_err());
        let stamp = "0".repeat(64);
        let record = story::PageMemory {
            page: Uuid::new_v4(),
            source_stamp: stamp.clone(),
            prefix_stamp: stamp.clone(),
            owner_stamp: stamp,
            memory: story::Memory::default(),
        };
        db.execute(
            "UPDATE project SET glossary_json='[]', memory_json=?1",
            [serde_json::to_string(&[&record])?],
        )?;
        assert!(open(&copy).err().unwrap().to_string().contains("หน้าที่ไม่มีอยู่"));
        Ok(())
    }

    fn import_fixture(directory: &Path, name: &str, tint: u8) -> Result<ProjectPage> {
        let path = directory.join(name);
        let mut pixels = RgbaImage::from_pixel(640, 480, image::Rgba([0, 0, 0, 0]));
        pixels.put_pixel(630, 470, image::Rgba([tint, 110, 90, 255]));
        pixels.save(&path)?;
        ProjectPage::import(&path)
    }

    #[test]
    fn source_links_reject_duplicate_and_missing_targets_without_overwriting() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let mut page = import_fixture(directory.path(), "source.png", 180)?;
        let path = directory.path().join("source.mzk");
        let frame = Lettering::at(640, 480, 10, 20);
        let region = SourceRegion {
            id: Uuid::new_v4(),
            x: 30,
            y: 40,
            width: 61,
            height: 59,
            source: "น้ำ เก้าอี้".into(),
            lettering_id: Some(frame.id),
            detection: None,
        };
        page.lettering.push(frame);
        page.regions.push(region.clone());
        let mut saved = save_new(&path, &[page.clone()], Reader::default(), None)?;
        let duplicate = SourceRegion {
            id: Uuid::new_v4(),
            ..region.clone()
        };
        page.regions.push(duplicate);
        assert!(save(saved.clone(), &[page.clone()], Reader::default()).is_err());
        page.regions.pop();
        page.regions[0].lettering_id = Some(Uuid::new_v4());
        assert!(save(saved.clone(), &[page.clone()], Reader::default()).is_err());
        page.regions[0] = region;
        page.lettering[0].source = "สำเนาที่ขัดแย้ง".into();
        assert!(save(saved.clone(), &[page.clone()], Reader::default()).is_err());
        assert_ne!(
            open(&path)?.0[0].lettering[0].source,
            page.lettering[0].source
        );

        page.lettering[0].source.clear();
        page.regions[0].source.push('ฯ');
        saved = save(saved, &[page.clone()], Reader::default())?;
        assert_eq!(saved.revision, 2);
        assert_eq!(open(&path)?.0[0].regions, page.regions);
        Ok(())
    }

    #[test]
    fn pre_id_frame_can_be_saved_alongside_new_frames_in_order() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let mut page = import_fixture(directory.path(), "fixture.png", 180)?;
        let page_id = page.id;
        let mut first = Lettering::at(640, 480, 80, 50);
        first.text = "กล่องเดิม".into();
        page.lettering.push(first.clone());
        let path = directory.path().join("old.mzk");
        save_new(&path, &[page], Reader::default(), None)?;

        let db = Connection::open(&path)?;
        let mut json = serde_json::to_value(&first)?;
        json.as_object_mut().unwrap().remove("id");
        db.execute(
            "UPDATE pages SET edits_json = ?1",
            [serde_json::json!({ "lettering": [json] }).to_string()],
        )?;
        drop(db);

        let (mut pages, saved) = open(&path)?;
        first.id = page_id;
        assert_eq!(pages[0].lettering, [first.clone()]);
        let mut second = Lettering::at(640, 480, 80, 50);
        second.text = "กล่องใหม่".into();
        pages[0].lettering.push(second.clone());
        let saved = save(saved, &pages, Reader::default())?;
        assert_eq!(open(&path)?.0[0].lettering, [first, second]);
        pages[0].lettering[1].id = pages[0].lettering[0].id;
        assert!(save(saved, &pages, Reader::default()).is_err());
        assert_ne!(open(&path)?.0[0].lettering[1].id, pages[0].lettering[0].id);
        Ok(())
    }

    #[test]
    fn multipage_save_keeps_order_originals_and_other_pages_edits() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let mut first = import_fixture(directory.path(), "ต้นฉบับ 1.png", 180)?;
        let mut second = import_fixture(directory.path(), "ต้นฉบับ 2.png", 70)?;
        let third = import_fixture(directory.path(), "ต้นฉบับ 3.png", 34)?;
        let path = directory.path().join("โครงการ.mzk");
        let mut frame = Lettering::at(640, 480, 80, 50);
        frame.text = "สักสองหรือสามเดือนก่อนมั้ง?\nน้ำ เก้าอี้ 123".into();
        frame.outline_color = [244, 199, 29, 200];
        frame.bold = true;
        frame.underline = true;
        first.lettering.push(frame.clone());
        let mut other = frame.clone();
        other.text = "หน้าที่สอง".into();
        second.lettering.push(other.clone());
        let ids = [first.id, second.id, third.id];
        let saved = save_new(&path, &[first, second, third], Reader::default(), None)?;
        let (mut opened, read) = open(&path)?;
        assert_eq!(opened.iter().map(|page| page.id).collect::<Vec<_>>(), ids);
        assert_eq!(saved.project_id, read.project_id);
        assert_eq!(opened[0].lettering.as_slice(), std::slice::from_ref(&frame));
        assert_eq!(opened[1].lettering.as_slice(), std::slice::from_ref(&other));
        assert!(
            opened
                .iter()
                .all(|page| page.pending_image.is_none() && page.pending_thumbnail.is_none())
        );
        let thumbnail = load_thumbnails(&opened[..1], Some(&read))
            .remove(0)
            .1
            .unwrap();
        assert_eq!(thumbnail.dimensions(), (320, 240));
        assert_eq!(thumbnail.get_pixel(0, 0).0, [255; 4]);
        let db = open_saved(Some(&read))?;
        let before_original = read_original(&opened[1], Some(&db))?;
        let before_thumbnail = read_thumbnail(&opened[1], Some(&db))?.unwrap();
        assert_eq!(
            before_original,
            fs::read(directory.path().join(&opened[1].name))?
        );

        opened[0].lettering.first_mut().unwrap().text = "แก้ใหม่แล้วบันทึก".into();
        let second_revision = save(read, &opened, Reader::default())?;
        assert_eq!(second_revision.revision, 2);
        let (mut opened, current) = open(&path)?;
        assert_eq!(opened[0].lettering.first().unwrap().text, "แก้ใหม่แล้วบันทึก");
        assert_eq!(opened[1].lettering.as_slice(), std::slice::from_ref(&other));
        assert_eq!(read_original(&opened[1], Some(&db))?, before_original);
        assert_eq!(
            read_thumbnail(&opened[1], Some(&db))?.unwrap().jpeg,
            before_thumbnail.jpeg
        );
        assert_eq!(
            save(current.clone(), &opened, Reader::default())?.revision,
            2
        );

        opened.swap(0, 1);
        let removed = opened.remove(2).id;
        let fourth = import_fixture(directory.path(), "ต้นฉบับ 4.png", 9)?;
        let added = fourth.id;
        opened.insert(1, fourth);
        let committed = save(current, &opened, Reader::default())?;
        assert_eq!(committed.revision, 3);
        let (opened, revised) = open(&path)?;
        assert_eq!(
            opened.iter().map(|page| page.id).collect::<Vec<_>>(),
            [ids[1], added, ids[0]]
        );
        assert_eq!(opened[0].lettering.as_slice(), std::slice::from_ref(&other));
        for table in ["pages", "artwork", "thumbnails"] {
            let count: u32 = db.query_row(
                &format!("SELECT COUNT(*) FROM {table} WHERE page_id=?1"),
                [removed.as_bytes()],
                |row| row.get(0),
            )?;
            assert_eq!(count, 0);
        }
        let copy = directory.path().join("สำเนา.mzk");
        let copied = save_new(&copy, &opened, Reader::default(), Some(&revised))?;
        assert_ne!(copied.project_id, revised.project_id);
        assert_eq!(copied.order, revised.order);
        assert_eq!(open(&copy)?.1.edits, revised.edits);
        assert!(save_new(&copy, &opened, Reader::default(), Some(&revised)).is_err());
        assert_eq!(open(&copy)?.1.edits, revised.edits);
        assert_eq!(save(revised, &[], Reader::default())?.revision, 4);
        assert!(open(&path)?.0.is_empty());
        Ok(())
    }

    #[test]
    fn clean_assets_reject_missing_references_and_damaged_png_bytes() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("asset.mzk");
        let mut page = import_fixture(directory.path(), "page.png", 111)?;
        let bounds = PixelRect {
            x: 1,
            y: 2,
            width: 3,
            height: 4,
        };
        let first = RgbaImage::from_pixel(3, 4, image::Rgba([255, 1, 3, 255]));
        let mut png = Cursor::new(Vec::new());
        first.write_to(&mut png, ImageFormat::Png)?;
        let bytes = png.into_inner();
        let patch = CleanPatch::stage(bounds, &bytes, &[255; 12])?;
        page.clean_patches.push(patch.clone());
        let saved = save_new(&path, &[page], Reader::Local, None)?;
        let (opened, _) = open(&path)?;
        assert_eq!(
            load_page(&opened[0], Some(&saved))?.canvas.get_pixel(1, 2),
            first.get_pixel(0, 0)
        );

        let db = connection(&path, OpenFlags::SQLITE_OPEN_READ_WRITE)?;
        let mut corrupted = bytes;
        let last = corrupted.last_mut().unwrap();
        *last ^= 1;
        db.execute(
            "UPDATE page_assets SET png = ?1 WHERE asset_key = ?2",
            params![corrupted, patch.asset_key()],
        )?;
        let (opened, current) = open(&path)?;
        assert!(load_page(&opened[0], Some(&current)).is_err());
        assert!(load_composited_artwork(&opened[0], Some(&current)).is_err());
        db.execute(
            "DELETE FROM page_assets WHERE asset_key = ?1",
            [patch.asset_key()],
        )?;
        assert!(open(&path).is_err());
        Ok(())
    }

    #[test]
    fn paint_tiles_round_trip_and_composite_over_clean() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("paint.mzk");
        let mut page = import_fixture(directory.path(), "source.png", 180)?;
        let original = original_bytes(&page, None)?;
        let red = image::Rgba([255, 0, 0, 255]);
        let green = image::Rgba([0, 255, 0, 255]);
        let blue = image::Rgba([0, 0, 255, 255]);
        let clean_bounds = PixelRect {
            x: 0,
            y: 0,
            width: 2,
            height: 1,
        };
        let mut clean = Cursor::new(Vec::new());
        RgbaImage::from_pixel(2, 1, red).write_to(&mut clean, ImageFormat::Png)?;
        page.clean_patches
            .push(CleanPatch::stage(clean_bounds, clean.get_ref(), &[255; 2])?);

        let bounds = PixelRect {
            x: 0,
            y: 0,
            width: 256,
            height: 256,
        };
        let mut paint = RgbaImage::new(256, 256);
        paint.put_pixel(0, 0, green);
        let edge = PixelRect {
            x: 512,
            y: 256,
            width: 128,
            height: 224,
        };
        page.paint_tiles = vec![
            Tile::stage(bounds, &paint)?,
            Tile::stage(edge, &RgbaImage::from_pixel(128, 224, blue))?,
        ];
        let mut duplicate = page.clone();
        duplicate.paint_tiles.push(page.paint_tiles[0].clone());
        assert!(save_new(&path, &[duplicate], Reader::Local, None).is_err());
        save_new(&path, &[page], Reader::Local, None)?;

        let (mut pages, saved) = open(&path)?;
        assert_eq!(original_bytes(&pages[0], Some(&saved))?, original);
        let artwork = load_composited_artwork(&pages[0], Some(&saved))?;
        assert_eq!(*artwork.pixels.get_pixel(0, 0), green);
        assert_eq!(*artwork.pixels.get_pixel(1, 0), red);
        assert_eq!(*artwork.pixels.get_pixel(639, 479), blue);
        let prepared = load_page(&pages[0], Some(&saved))?;
        let mut layered = prepared.canvas;
        for (tile, pixels) in prepared.paint {
            image::imageops::overlay(
                &mut layered,
                &pixels,
                i64::from(tile.bounds.x),
                i64::from(tile.bounds.y),
            );
        }
        assert_eq!(layered, artwork.pixels);
        let png_path = directory.path().join("paint.png");
        crate::export::export_png(
            &artwork,
            &[],
            &mut crate::document::TextRenderer::new(),
            &png_path,
            &std::sync::atomic::AtomicBool::new(false),
        )?;
        assert_eq!(image::open(&png_path)?.into_rgba8(), artwork.pixels);

        let copy_path = directory.path().join("copy.mzk");
        save_new(&copy_path, &pages, Reader::Local, Some(&saved))?;
        let (copy_pages, copy) = open(&copy_path)?;
        assert_eq!(
            load_composited_artwork(&copy_pages[0], Some(&copy))?.pixels,
            artwork.pixels
        );

        paint.put_pixel(0, 0, blue);
        pages[0].paint_tiles = vec![Tile::stage(bounds, &paint)?];
        save(saved, &pages, Reader::Local)?;
        let (pages, saved) = open(&path)?;
        let updated = load_composited_artwork(&pages[0], Some(&saved))?;
        assert_eq!(*updated.pixels.get_pixel(0, 0), blue);
        assert_eq!(*updated.pixels.get_pixel(639, 479), image::Rgba([0; 4]));

        let db = connection(&path, OpenFlags::SQLITE_OPEN_READ_WRITE)?;
        db.execute(
            "UPDATE page_assets SET png = zeroblob(length(png)) WHERE asset_key = ?1",
            ["paint-0-0"],
        )?;
        let (pages, saved) = open(&path)?;
        assert!(load_composited_artwork(&pages[0], Some(&saved)).is_err());
        assert_eq!(original_bytes(&pages[0], Some(&saved))?, original);
        Ok(())
    }

    #[test]
    fn reader_only_changes_are_transactional_and_old_documents_default_to_auto() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("workflow.mzk");
        let page = import_fixture(directory.path(), "artwork.png", 80)?;
        save_new(&path, &[page], Reader::Local, None)?;
        let (pages, previous) = open(&path)?;
        assert_eq!(previous.reader, Reader::Local);
        assert!(previous.matches(&pages, Reader::Local, None));
        assert!(!previous.matches(&pages, Reader::Japanese, None));

        let japanese = save(previous.clone(), &pages, Reader::Japanese)?;
        assert_eq!(japanese.revision, 2);
        assert!(save(previous, &pages, Reader::English).is_err());
        assert_eq!(open(&path)?.1.reader, Reader::Japanese);
        assert_eq!(
            save(japanese.clone(), &pages, Reader::Japanese)?.revision,
            2
        );
        assert_eq!(save(japanese, &pages, Reader::Local)?.revision, 3);
        assert_eq!(open(&path)?.1.reader, Reader::Local);

        let db = connection(&path, OpenFlags::SQLITE_OPEN_READ_WRITE)?;
        db.execute(
            "UPDATE project SET workflow_json = ?1",
            [r#"{"reader":"unknown_reader"}"#],
        )?;
        assert!(open(&path).is_err());
        Ok(())
    }

    #[test]
    fn stale_and_locked_writes_preserve_the_committed_revision() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("test.mzk");
        let mut fixture = vec![import_fixture(directory.path(), "source.png", 1)?];
        let initial = save_new(&path, &fixture, Reader::default(), None)?;
        fixture[0].mark_saved();
        let (_, stale) = open(&path)?;
        let mut locker = connection(&path, OpenFlags::SQLITE_OPEN_READ_WRITE)?;
        let lock = locker.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let mut frame = Lettering::at(640, 480, 80, 50);
        frame.text = "ฉบับใหม่".into();
        fixture[0].lettering = vec![frame.clone()];
        assert!(save(initial.clone(), &fixture, Reader::default()).is_err());
        lock.rollback()?;
        assert_eq!(open(&path)?.1.revision, 1);

        let committed = save(initial, &fixture, Reader::default())?;
        fixture[0].lettering.first_mut().unwrap().text = "อีกหน้าต่าง".into();
        let conflict = save(stale, &fixture, Reader::default()).err().unwrap();
        assert!(conflict.to_string().contains("อีกหน้าต่าง"));
        fixture[0].lettering.first_mut().unwrap().width = u32::MAX;
        assert!(save(committed, &fixture, Reader::default()).is_err());
        let (pages, current) = open(&path)?;
        assert_eq!(current.revision, 2);
        assert_eq!(pages[0].lettering, [frame]);
        Ok(())
    }

    #[test]
    fn lazy_loading_repairs_thumbnails_and_rejects_damaged_page_data() -> Result<()> {
        let directory = tempfile::tempdir()?;
        let path = directory.path().join("test.mzk");
        let first = import_fixture(directory.path(), "source.png", 2)?;
        let second = import_fixture(directory.path(), "source2.png", 3)?;
        let first_id = first.id;
        let second_id = second.id;
        save_new(&path, &[first, second], Reader::default(), None)?;
        let db = connection(&path, OpenFlags::SQLITE_OPEN_READ_WRITE)?;
        db.execute(
            "UPDATE thumbnails SET jpeg = X'FFD80000' WHERE page_id=?1",
            [first_id.as_bytes()],
        )?;
        db.execute(
            "UPDATE artwork SET original = X'0001' WHERE page_id=?1",
            [second_id.as_bytes()],
        )?;
        let (mut pages, damaged) = open(&path)?;
        let mut artwork = load_page(&pages[0], Some(&damaged))?;
        assert!(artwork.apply_thumbnail_repair(&mut pages[0]));
        assert!(
            load_page(&pages[1], Some(&damaged))
                .err()
                .unwrap()
                .to_string()
                .contains("SHA-256")
        );
        save(damaged, &pages, Reader::default())?;
        let (mut pages, restored) = open(&path)?;
        let mut artwork = load_page(&pages[0], Some(&restored))?;
        assert!(!artwork.apply_thumbnail_repair(&mut pages[0]));

        let repeated = serde_json::to_string(&[first_id.to_string(), first_id.to_string()])?;
        db.execute("UPDATE project SET page_order=?1", [&repeated])?;
        assert!(open(&path).err().unwrap().to_string().contains("ซ้ำ"));
        db.pragma_update(None, "user_version", 2)?;
        assert!(open(&path).err().unwrap().to_string().contains("schema 2"));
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
