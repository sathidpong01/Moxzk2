use crate::{
    clean_patch::{CleanPatch, MAX_EDGE},
    document::{PixelRect, RegionKind, Result, SourceRegion, TextPoint},
    project::{self, ProjectPage, SavedProject},
    worker::{self, CleanMode, CleanWorker, VERSION},
};
use image::{ImageFormat, ImageReader, RgbaImage};
use serde::{Deserialize, Serialize};
use std::{io::Cursor, sync::atomic::AtomicBool};

#[derive(Serialize)]
#[serde(rename_all = "snake_case")]
enum Operation {
    Prepare,
    Suggest,
    Manual,
}

#[derive(Serialize)]
struct Request<'a> {
    version: u32,
    operation: Operation,
    width: u32,
    height: u32,
    region: PixelRect,
    kind: RegionKind,
    balloon: Option<PixelRect>,
    text_shape: Option<[TextPoint; 4]>,
    area: Option<PixelRect>,
    patches: Option<&'a [PixelRect]>,
}

impl Request<'_> {
    fn new(page: &ProjectPage, region: &SourceRegion, operation: Operation) -> Self {
        let (width, height) = page.dimensions();
        Self {
            version: VERSION,
            operation,
            width,
            height,
            region: region.bounds(),
            kind: region
                .detection
                .map_or(RegionKind::Unknown, |info| info.kind),
            balloon: region.detection.and_then(|info| info.balloon),
            text_shape: region.detection.and_then(|info| info.text_shape),
            area: None,
            patches: None,
        }
    }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct ReplyHeader {
    version: u32,
    area: Option<PixelRect>,
    backend: Option<Backend>,
    error: Option<String>,
    error_code: Option<ErrorCode>,
}

#[derive(Deserialize)]
#[serde(rename_all = "snake_case")]
enum ErrorCode {
    CleanSetupRequired,
}

#[derive(Debug)]
pub struct SetupRequired(String);

impl std::fmt::Display for SetupRequired {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(&self.0)
    }
}

impl std::error::Error for SetupRequired {}

#[derive(Clone, Copy, Deserialize, PartialEq)]
#[serde(rename_all = "snake_case")]
enum Backend {
    Cpu,
}

pub struct Area {
    pub bounds: PixelRect,
    pub png: Vec<u8>,
    pub pixels: RgbaImage,
}

pub struct Draft {
    pub patch: CleanPatch,
    pub preview: RgbaImage,
}

pub fn prepare(
    worker: &CleanWorker,
    page: &ProjectPage,
    saved: Option<&SavedProject>,
    region: &SourceRegion,
    cancel: &AtomicBool,
) -> Result<Option<Area>> {
    let mut request = Request::new(page, region, Operation::Prepare);
    let bounds = expected_area(&request)?;
    let patches = project::clean_patch_inputs(page, saved, bounds)?;
    let patch_bounds: Vec<_> = patches.iter().map(|(bounds, _)| *bounds).collect();
    let filenames: Vec<_> = (0..patches.len())
        .map(|i| format!("patch-{i}.png"))
        .collect();
    let files: Vec<_> = filenames
        .iter()
        .zip(&patches)
        .map(|(name, (_, png))| (name.as_str(), png.as_slice()))
        .collect();
    request.patches = (!patch_bounds.is_empty()).then_some(&patch_bounds);
    let Some(reply) = run(
        worker,
        CleanMode::Prepare,
        &request,
        bounds,
        &project::original_bytes(page, saved)?,
        &files,
        cancel,
    )?
    else {
        return Ok(None);
    };
    let png = reply.preview.ok_or("ไม่พบตัวอย่างพื้นที่ลบข้อความ")?;
    let pixels = checked_png(&png, bounds)?;
    Ok(Some(Area {
        bounds,
        png,
        pixels,
    }))
}

pub fn suggest(
    worker: &CleanWorker,
    page: &ProjectPage,
    region: &SourceRegion,
    area: &Area,
    cancel: &AtomicBool,
) -> Result<Option<Vec<u8>>> {
    let mut request = Request::new(page, region, Operation::Suggest);
    request.area = Some(area.bounds);
    let Some(reply) = run(
        worker,
        CleanMode::Suggest,
        &request,
        area.bounds,
        &area.png,
        &[],
        cancel,
    )?
    else {
        return Ok(None);
    };
    let mask = reply.mask.ok_or("ตัวประมวลผลไม่ส่งมาสก์กลับ")?;
    validate_mask(area.bounds, &mask)?;
    Ok(Some(mask))
}

pub fn generate(
    worker: &CleanWorker,
    page: &ProjectPage,
    region: &SourceRegion,
    area: &Area,
    mask: &[u8],
    cancel: &AtomicBool,
) -> Result<Option<Draft>> {
    validate_mask(area.bounds, mask)?;
    if !mask.contains(&255) {
        return Err("ระบายพื้นที่ที่ต้องการลบก่อนสร้างตัวอย่าง".into());
    }
    let mut request = Request::new(page, region, Operation::Manual);
    request.area = Some(area.bounds);
    let Some(reply) = run(
        worker,
        CleanMode::Generate,
        &request,
        area.bounds,
        &area.png,
        &[("mask", mask)],
        cancel,
    )?
    else {
        return Ok(None);
    };
    let patch_png = reply.patch.ok_or("ตัวประมวลผลไม่ส่งชั้นแก้ภาพกลับ")?;
    let preview = checked_png(&reply.preview.ok_or("ไม่พบภาพตัวอย่าง")?, area.bounds)?;
    let patch = CleanPatch::stage(area.bounds, &patch_png, mask)?;
    Ok(Some(Draft { patch, preview }))
}

fn run(
    worker: &CleanWorker,
    mode: CleanMode,
    request: &Request<'_>,
    area: PixelRect,
    artwork: &[u8],
    sidecars: &[(&str, &[u8])],
    cancel: &AtomicBool,
) -> Result<Option<worker::ReplyFiles>> {
    let generated = matches!(mode, CleanMode::Generate);
    let Some(output) = worker.run(mode, request, artwork, sidecars, cancel)? else {
        return Ok(None);
    };
    let header: ReplyHeader = serde_json::from_slice(&output.json)?;
    if header.version != VERSION {
        return Err("เวอร์ชันตัวลบข้อความไม่ตรงกับโปรแกรม".into());
    }
    if !output.success
        && header.area.is_none()
        && header.backend.is_none()
        && let Some(error) = header
            .error
            .as_ref()
            .filter(|text| !text.is_empty() && text.len() <= 4096)
    {
        match header.error_code {
            Some(ErrorCode::CleanSetupRequired) if generated => {
                return Err(SetupRequired(error.clone()).into());
            }
            None => return Err(error.clone().into()),
            _ => {}
        }
    }
    if !output.success
        || header.area != Some(area)
        || header.error.is_some()
        || header.error_code.is_some()
        || header.backend != generated.then_some(Backend::Cpu)
    {
        return Err("ข้อมูลผลลบข้อความไม่ตรงกับพื้นที่ปัจจุบัน".into());
    }
    Ok(Some(output))
}

fn expected_area(request: &Request<'_>) -> Result<PixelRect> {
    const CONTEXT: u32 = 96;
    let region = request.region;
    if !region.within(request.width, request.height) {
        return Err("ตำแหน่งกรอบต้นฉบับไม่ถูกต้อง".into());
    }
    let x = region.x.saturating_sub(CONTEXT);
    let y = region.y.saturating_sub(CONTEXT);
    let right = (region.x + region.width)
        .saturating_add(CONTEXT)
        .min(request.width);
    let bottom = (region.y + region.height)
        .saturating_add(CONTEXT)
        .min(request.height);
    let (width, height) = (right - x, bottom - y);
    if width > MAX_EDGE || height > MAX_EDGE {
        return Err("พื้นที่ใหญ่เกินไป · แบ่งกรอบต้นฉบับให้เล็กลงก่อนลบข้อความ (รวมบริบทไม่เกิน 1024 px)".into());
    }
    Ok(PixelRect {
        x,
        y,
        width,
        height,
    })
}

fn validate_mask(bounds: PixelRect, mask: &[u8]) -> Result<()> {
    if mask.len() != (bounds.width * bounds.height) as usize
        || mask.iter().any(|&byte| !matches!(byte, 0 | 255))
    {
        return Err("ขนาดหรือข้อมูลมาสก์ไม่ตรงกับพื้นที่ลบข้อความ".into());
    }
    Ok(())
}

fn checked_png(png: &[u8], area: PixelRect) -> Result<RgbaImage> {
    let size = ImageReader::with_format(Cursor::new(png), ImageFormat::Png).into_dimensions()?;
    if size != (area.width, area.height) || size.0.max(size.1) > MAX_EDGE {
        return Err("ขนาดตัวอย่างไม่ตรงกับพื้นที่ลบข้อความ".into());
    }
    Ok(image::load_from_memory_with_format(png, ImageFormat::Png)?.into_rgba8())
}
