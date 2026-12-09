use crate::{
    clean_patch::CleanPatch,
    detect,
    document::{Lettering, PixelRect, RegionKind, Result, SourceRegion},
    google_preferences::Preferences,
    ocr::Reader,
    story::{self, Memory, Term},
    workflow::{self, Recipe, ResultState as Outcome, Step},
};
use image::{ExtendedColorType, ImageEncoder, ImageFormat, RgbaImage, codecs::png::PngEncoder};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{HashMap, HashSet},
    env,
    fs::{self, File},
    io::{self, Read, Write},
    path::{Path, PathBuf},
};
use tempfile::NamedTempFile;
use uuid::Uuid;

pub const VERSION: u32 = 1;
pub const MAX_REVIEWED_ISSUES: usize = 20_000;
const RUN_FILE: &str = "run.json";
const MAX_RUN_BYTES: usize = 16 * 1024 * 1024;
const MAX_BLOB_BYTES: usize = 16 * 1024 * 1024;
const MAX_DIR_BYTES: u64 = 1024 * 1024 * 1024;
const MAX_ERROR_LEN: usize = 20_000;

pub fn root() -> Option<PathBuf> {
    if let Some(override_path) =
        env::var_os("MOXZK_RUST_WORKFLOW_CACHE_DIR").filter(|path| !path.is_empty())
    {
        return Some(override_path.into());
    }
    env::var_os("LOCALAPPDATA")
        .filter(|path| !path.is_empty())
        .map(|base| {
            PathBuf::from(base)
                .join("Moxzk")
                .join("Rust")
                .join("workflows")
        })
}

pub struct Cache {
    directory: PathBuf,
}

impl Cache {
    pub fn for_project(root: &Path, project_id: Uuid) -> Self {
        Self {
            directory: root.join(project_id.simple().to_string()),
        }
    }

    pub fn put_blob(&self, bytes: &[u8]) -> Result<String> {
        if bytes.len() > MAX_BLOB_BYTES {
            return Err("ร่างงานอัตโนมัติใหญ่เกิน 16 MiB ต่อชิ้น".into());
        }
        let hash = hex_sha256(bytes);
        fs::create_dir_all(&self.directory)?;
        let path = self.directory.join(format!("{hash}.blob"));
        if !path.try_exists()? {
            let current = dir_blob_bytes(&self.directory)?;
            if current.saturating_add(bytes.len() as u64) > MAX_DIR_BYTES {
                return Err("พื้นที่ร่างงานอัตโนมัติครบ 1 GiB · บันทึกหรือรับงานก่อนเริ่มรอบใหม่".into());
            }
            write_atomic(&self.directory, &path, bytes)?;
        }
        Ok(hash)
    }

    pub fn read_blob(&self, hash: &str) -> Result<Vec<u8>> {
        if !valid_hash(hash) {
            return Err("รหัสร่างงานอัตโนมัติไม่ถูกต้อง".into());
        }
        let path = self.directory.join(format!("{hash}.blob"));
        let file = File::open(&path).map_err(|_| "ไม่พบร่างงานอัตโนมัติในเครื่อง")?;
        let mut bytes = Vec::new();
        file.take(MAX_BLOB_BYTES as u64 + 1)
            .read_to_end(&mut bytes)?;
        if bytes.len() > MAX_BLOB_BYTES {
            return Err("ร่างงานอัตโนมัติมีขนาดเกินกำหนด".into());
        }
        if hex_sha256(&bytes) != hash {
            return Err("ร่างงานอัตโนมัติเสียหาย · งานในโปรเจกต์ยังอยู่".into());
        }
        Ok(bytes)
    }

    pub fn put_rgba_png(&self, image: &RgbaImage) -> Result<String> {
        let mut png = Vec::new();
        PngEncoder::new(&mut png).write_image(
            image.as_raw(),
            image.width(),
            image.height(),
            ExtendedColorType::Rgba8,
        )?;
        self.put_blob(&png)
    }

    pub fn read_rgba_png(&self, hash: &str) -> Result<RgbaImage> {
        let png = self.read_blob(hash)?;
        Ok(image::load_from_memory_with_format(&png, ImageFormat::Png)?.into_rgba8())
    }

    pub fn save(&self, snapshot: &RunSnapshot) -> Result<()> {
        let bytes = serde_json::to_vec(snapshot)?;
        if bytes.len() > MAX_RUN_BYTES {
            return Err("ข้อมูลสถานะงานอัตโนมัติใหญ่เกินกำหนด".into());
        }
        fs::create_dir_all(&self.directory)?;
        write_atomic(&self.directory, &self.directory.join(RUN_FILE), &bytes)
    }

    pub fn clear(&self) -> Result<()> {
        match fs::remove_file(self.directory.join(RUN_FILE)) {
            Ok(()) => Ok(()),
            Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(()),
            Err(error) => Err(error.into()),
        }
    }

    pub fn load(&self, expected_project: Uuid) -> Result<Option<RunSnapshot>> {
        let path = self.directory.join(RUN_FILE);
        let file = match File::open(&path) {
            Ok(file) => file,
            Err(error) if error.kind() == io::ErrorKind::NotFound => return Ok(None),
            Err(error) => return Err(error.into()),
        };
        let mut bytes = Vec::new();
        file.take(MAX_RUN_BYTES as u64 + 1)
            .read_to_end(&mut bytes)?;
        if bytes.len() > MAX_RUN_BYTES {
            return Err("ข้อมูลงานอัตโนมัติใหญ่เกินกำหนด".into());
        }
        let mut snapshot: RunSnapshot =
            serde_json::from_slice(&bytes).map_err(|_| "อ่านข้อมูลงานอัตโนมัติไม่ได้")?;
        snapshot.validate(expected_project)?;
        for job in &mut snapshot.jobs {
            if job.state == JobState::Working {
                job.state = JobState::Waiting;
            }
        }
        Ok(Some(snapshot))
    }
}

fn dir_blob_bytes(directory: &Path) -> Result<u64> {
    let mut total = 0u64;
    for entry in fs::read_dir(directory)? {
        let entry = entry?;
        if entry
            .path()
            .extension()
            .is_some_and(|ext| ext.eq_ignore_ascii_case("blob"))
        {
            total = total.saturating_add(entry.metadata()?.len());
        }
    }
    Ok(total)
}

fn write_atomic(directory: &Path, destination: &Path, bytes: &[u8]) -> Result<()> {
    let mut staged = NamedTempFile::new_in(directory)?;
    staged.write_all(bytes)?;
    staged.flush()?;
    staged.as_file().sync_all()?;
    staged.persist(destination).map_err(|error| error.error)?;
    Ok(())
}

pub fn hex_sha256(bytes: &[u8]) -> String {
    let digest = Sha256::digest(bytes);
    let mut text = String::with_capacity(64);
    for byte in digest {
        use std::fmt::Write as _;
        let _ = write!(&mut text, "{byte:02x}");
    }
    text
}

fn valid_hash(value: &str) -> bool {
    value.len() == 64
        && value
            .bytes()
            .all(|byte| matches!(byte, b'0'..=b'9' | b'a'..=b'f'))
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum JobState {
    Waiting,
    Working,
    Review,
    Applied,
    NoInput,
    Stale,
    Failed(String),
    Skipped,
}

impl From<&Outcome> for JobState {
    fn from(state: &Outcome) -> Self {
        match state {
            Outcome::Waiting => Self::Waiting,
            Outcome::Working => Self::Working,
            Outcome::Review => Self::Review,
            Outcome::Applied => Self::Applied,
            Outcome::NoInput => Self::NoInput,
            Outcome::Stale => Self::Stale,
            Outcome::Failed(error) => Self::Failed(error.clone()),
            Outcome::Skipped => Self::Skipped,
        }
    }
}

impl From<JobState> for Outcome {
    fn from(state: JobState) -> Self {
        match state {
            JobState::Waiting | JobState::Working => Self::Waiting,
            JobState::Review => Self::Review,
            JobState::Applied => Self::Applied,
            JobState::NoInput => Self::NoInput,
            JobState::Stale => Self::Stale,
            JobState::Failed(error) => Self::Failed(error),
            JobState::Skipped => Self::Skipped,
        }
    }
}

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct JobSnapshot {
    pub page: Uuid,
    pub label: String,
    pub step: Step,
    pub state: JobState,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct RunSnapshot {
    pub version: u32,
    pub project_id: Uuid,
    pub recipe: Recipe,
    pub pages: Vec<(Uuid, String)>,
    pub artwork: HashMap<Uuid, [u8; 32]>,
    pub jobs: Vec<JobSnapshot>,
    pub active: Option<usize>,
    pub complete: bool,
    pub ended: bool,
    pub owner_notes: String,
    pub owner_glossary: String,
    pub owner_accumulate: bool,
    pub predecessors: HashMap<Uuid, [u8; 32]>,
    pub updated: Vec<Uuid>,
    pub translation_before: Vec<(Uuid, String)>,
    pub read_prefs: Option<Preferences>,
    pub translation_prefs: Option<Preferences>,
    pub drafts: Vec<DraftEntry>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub reviewed: Vec<[u8; 32]>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct DraftEntry {
    pub index: usize,
    pub payload: DraftPayload,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum DraftPayload {
    Detect(DetectDraft),
    Read(ReadDraft),
    Translate(Box<TranslateDraft>),
    Clean(CleanDraft),
    Fit(FitDraft),
}

impl DraftPayload {
    pub fn step(&self) -> Step {
        match self {
            Self::Detect(_) => Step::Detect,
            Self::Read(_) => Step::Read,
            Self::Translate(_) => Step::Translate,
            Self::Clean(_) => Step::Clean,
            Self::Fit(_) => Step::Fit,
        }
    }
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct DetectDraft {
    pub page: Uuid,
    pub label: String,
    pub request: detect::Request,
    pub choices: Vec<DetectChoiceDraft>,
    pub selected: Option<usize>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct DetectChoiceDraft {
    pub candidate: detect::Candidate,
    pub included: bool,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct ReadDraft {
    pub reader: Reader,
    pub automatic: bool,
    pub items: Vec<ReadItemDraft>,
    pub review: usize,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct ReadItemDraft {
    pub page: Uuid,
    pub region: SourceRegion,
    pub label: String,
    pub draft_edited: bool,
    pub state: ReadItemState,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ReadItemState {
    Waiting,
    Review {
        text: String,
        language: String,
        preview_blob: String,
    },
    Applied {
        text: String,
        language: String,
        preview_blob: String,
    },
    Automatic(String),
    Failed(String),
    Stale,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TranslateDraft {
    pub label: String,
    pub review: bool,
    pub target: TranslateTargetDraft,
    pub state: TranslateItemState,
    pub staged: TranslateStagedDraft,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum TranslateScopeDraft {
    Selected(Uuid),
    Page,
    Retranslate,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TranslateFrameDraft {
    pub id: Uuid,
    pub source: String,
    pub existing_translation: String,
    pub translate: bool,
    pub kind: RegionKind,
    pub lettering: Option<Uuid>,
    pub image_bounds: Option<PixelRect>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TranslateTargetDraft {
    pub page: Uuid,
    pub scope: TranslateScopeDraft,
    pub frames: Vec<TranslateFrameDraft>,
    pub image: Option<([u8; 32], (u32, u32))>,
    pub owner_notes: String,
    pub owner_glossary: String,
    pub owner_accumulate: bool,
    pub predecessor_order: Option<[u8; 32]>,
    pub guided: bool,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TranslatedOutputDraft {
    pub id: Uuid,
    pub text: String,
    pub kind: Option<RegionKind>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct AppearanceDraft {
    pub fill_color: [u8; 4],
    pub outline_color: [u8; 4],
    pub outline: u32,
    pub bold: bool,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct ReferenceDraft {
    pub summary: String,
    pub terms: Vec<Term>,
    pub neighboring_dialogue: String,
    pub owner_stamp: String,
    pub prefix_stamp: String,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TranslateStagedDraft {
    pub next_chunk: usize,
    pub outputs: Vec<TranslatedOutputDraft>,
    pub output_size: usize,
    pub reference: Option<ReferenceDraft>,
    pub memory: Option<Memory>,
    pub memory_missing: bool,
    pub collect_memory: bool,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TranslatePreparedDraft {
    pub outputs: Vec<TranslatedOutputDraft>,
    pub appearance: HashMap<Uuid, AppearanceDraft>,
    pub reference: Option<ReferenceDraft>,
    pub memory: Option<Memory>,
    pub collect_memory: bool,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum TranslateItemState {
    Waiting,
    Applied { overflow: bool },
    Review(Box<TranslatePreparedDraft>),
    Failed(String),
    Stale,
    Skipped(String),
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct CleanDraft {
    pub automatic: bool,
    pub items: Vec<CleanItemDraft>,
    pub selected: usize,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct CleanItemDraft {
    pub page: Uuid,
    pub region: SourceRegion,
    pub base_patches: Vec<CleanPatch>,
    pub label: String,
    pub included: bool,
    pub error: String,
    pub state: CleanItemState,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum CleanItemState {
    Waiting,
    Prepared {
        bounds: PixelRect,
        area_png_blob: String,
        mask_blob: String,
        preview: Option<CleanPreviewDraft>,
    },
    Failed,
    Stale,
    Applied,
    Dismissed,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct CleanPreviewDraft {
    pub patch: CleanPatch,
    pub patch_png_blob: String,
    pub preview_png_blob: String,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct FitDraft {
    pub pages: Vec<(Uuid, Vec<(Lettering, u32)>)>,
}

impl RunSnapshot {
    fn validate(&self, expected_project: Uuid) -> Result<()> {
        if self.version != VERSION
            || self.project_id.is_nil()
            || self.project_id != expected_project
        {
            return Err("ข้อมูลงานอัตโนมัติไม่ตรงกับโปรเจกต์นี้".into());
        }
        let expected = workflow::plan(&self.pages, self.recipe)?;
        if self.jobs.len() != expected.len()
            || self.jobs.iter().zip(&expected).any(|(actual, planned)| {
                actual.page != planned.page
                    || actual.step != planned.step
                    || matches!(&actual.state, JobState::Failed(msg) if msg.len() > MAX_ERROR_LEN)
            })
        {
            return Err("ลำดับงานอัตโนมัติไม่ถูกต้อง".into());
        }
        if self.artwork.len() != self.pages.len()
            || self
                .pages
                .iter()
                .any(|(id, _)| !self.artwork.contains_key(id))
        {
            return Err("ข้อมูลภาพอ้างอิงของงานอัตโนมัติไม่ครบ".into());
        }
        if self.reviewed.len() > MAX_REVIEWED_ISSUES {
            return Err("รายการตรวจแล้วในแคชงานอัตโนมัติเกินขอบเขต".into());
        }
        if self.active.is_some_and(|index| index >= self.jobs.len()) {
            return Err("ตำแหน่งงานที่ค้างไม่ถูกต้อง".into());
        }
        if self.owner_notes.encode_utf16().count() > story::MAX_TEXT
            || self.owner_glossary.encode_utf16().count() > story::MAX_TEXT
        {
            return Err("บริบทเรื่องในแคชงานอัตโนมัติเกินขอบเขต".into());
        }
        if let Some(prefs) = &self.read_prefs {
            prefs.check()?;
        }
        if let Some(prefs) = &self.translation_prefs {
            prefs.check()?;
        }
        let mut seen_drafts = HashSet::new();
        for draft in &self.drafts {
            if draft.index >= self.jobs.len()
                || !seen_drafts.insert(draft.index)
                || draft.payload.step() != self.jobs[draft.index].step
            {
                return Err("รายการร่างงานอัตโนมัติไม่ตรงกับขั้นตอน".into());
            }
        }
        Ok(())
    }
}
