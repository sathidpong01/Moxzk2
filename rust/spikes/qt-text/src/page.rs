use anyhow::{Context, Result, ensure};
use image::RgbaImage;
use serde_json::{Value, json};

unsafe extern "C" {
    pub(crate) fn moxzk_qt_encode(
        rgba: *const u8,
        rgba_length: usize,
        width: u32,
        height: u32,
        format: *const u8,
        format_length: usize,
        output: *mut u8,
        output_capacity: usize,
        output_length: *mut usize,
        error: *mut u8,
        error_capacity: usize,
    ) -> i32;
    fn moxzk_qt_decode_jpeg(
        encoded: *const u8,
        encoded_length: usize,
        rgba: *mut u8,
        rgba_length: usize,
        width: *mut u32,
        height: *mut u32,
        error: *mut u8,
        error_capacity: usize,
    ) -> i32;
    fn moxzk_qt_compose(
        input: *const u8,
        input_length: usize,
        background: *const u8,
        background_length: usize,
        rgba: *mut u8,
        rgba_length: usize,
        metadata: *mut u8,
        metadata_capacity: usize,
        metadata_length: *mut usize,
    ) -> i32;
    pub fn moxzk_qt_shutdown();
    pub fn moxzk_qt_render(
        input: *const u8,
        input_length: usize,
        rgba: *mut u8,
        rgba_length: usize,
        metadata: *mut u8,
        metadata_capacity: usize,
        metadata_length: *mut usize,
    ) -> i32;
}

pub fn compose(request: &Value, background: &RgbaImage) -> Result<(RgbaImage, Value)> {
    compose_assets(request, background, &[])
}

pub fn compose_assets(
    request: &Value,
    background: &RgbaImage,
    patch_bytes: &[u8],
) -> Result<(RgbaImage, Value)> {
    ensure!(
        background.width() <= 16384
            && background.height() <= 16384
            && u64::from(background.width()) * u64::from(background.height()) <= 64_000_000,
        "page exceeds compositor limits"
    );
    let mut request = request.clone();
    let object = request
        .as_object_mut()
        .context("page state must be an object")?;
    object.insert("width".into(), background.width().into());
    object.insert("height".into(), background.height().into());
    let input = serde_json::to_vec(&request)?;
    ensure!(
        input.len() <= 8 * 1024 * 1024,
        "page state exceeds 8 MiB limit"
    );
    let mut pixels = vec![0; background.as_raw().len()];
    ensure!(
        background.as_raw().len() + patch_bytes.len() <= 512 * 1024 * 1024,
        "page assets exceed 512 MiB"
    );
    let mut assets = background.as_raw().clone();
    assets.extend_from_slice(patch_bytes);
    let mut metadata = vec![0; 1024 * 1024];
    let mut length = 0;
    // SAFETY: separate live buffers with exact capacities; synchronous main-thread call retains no pointers.
    let status = unsafe {
        moxzk_qt_compose(
            input.as_ptr(),
            input.len(),
            assets.as_ptr(),
            assets.len(),
            pixels.as_mut_ptr(),
            pixels.len(),
            metadata.as_mut_ptr(),
            metadata.len(),
            &mut length,
        )
    };
    ensure!(
        length <= metadata.len(),
        "invalid native page metadata length"
    );
    metadata.truncate(length);
    ensure!(
        status == 0,
        "native page error {status}: {}",
        String::from_utf8_lossy(&metadata)
    );
    #[cfg(feature = "compose-trace")]
    trace_composition(&request, &input, &assets, &pixels, &metadata)?;
    let image = RgbaImage::from_raw(background.width(), background.height(), pixels)
        .context("invalid native page buffer")?;
    Ok((image, serde_json::from_slice(&metadata)?))
}

#[cfg(feature = "compose-trace")]
fn trace_composition(
    request: &Value,
    input: &[u8],
    assets: &[u8],
    pixels: &[u8],
    metadata: &[u8],
) -> Result<()> {
    let Some(directory) = std::env::var_os("MOXZK_COMPOSE_TRACE_DIRECTORY") else {
        return Ok(());
    };
    if !request.get("patches").is_some_and(Value::is_array) {
        return Ok(());
    }
    if !request["text_items_state"].as_array().is_some_and(|items| {
        items.iter().any(|item| {
            item["text"]
                .as_str()
                .is_some_and(|text| text.contains("ทดสอบแก้ไขทั้งบท"))
        })
    }) {
        return Ok(());
    }
    let directory = std::path::Path::new(&directory);
    let build = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("../../../build")
        .canonicalize()?;
    let parent = directory
        .parent()
        .context("Trace requires an output parent")?
        .canonicalize()?;
    ensure!(
        directory.is_absolute() && parent.starts_with(build),
        "Trace must stay under build"
    );
    let target = parent.join(directory.file_name().context("Invalid trace directory")?);
    if target.exists() {
        return Ok(());
    }
    std::fs::create_dir(&target)?;
    for (name, bytes) in [
        ("request.json", input),
        ("assets.rgba", assets),
        ("output.rgba", pixels),
        ("metadata.json", metadata),
    ] {
        use std::io::Write;
        std::fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(target.join(name))?
            .write_all(bytes)?;
    }
    Ok(())
}

fn stored_field<'a>(value: &'a rmpv::Value, key: &str) -> Result<&'a rmpv::Value> {
    value
        .as_map()
        .and_then(|entries| entries.iter().find(|(name, _)| name.as_str() == Some(key)))
        .map(|(_, value)| value)
        .with_context(|| format!("missing stored field {key}"))
}

pub fn neutral_text_json(value: &rmpv::Value) -> Result<Value> {
    use rmpv::Value as Stored;
    Ok(match value {
        Stored::Nil => Value::Null,
        Stored::Boolean(value) => (*value).into(),
        Stored::Integer(value) => {
            if let Some(value) = value.as_i64() {
                value.into()
            } else {
                value.as_u64().context("invalid stored integer")?.into()
            }
        }
        Stored::F32(value) => {
            ensure!(value.is_finite(), "non-finite stored text number");
            serde_json::to_value(value)?
        }
        Stored::F64(value) => {
            ensure!(value.is_finite(), "non-finite stored text number");
            serde_json::to_value(value)?
        }
        Stored::String(value) => value.as_str().context("invalid UTF-8")?.into(),
        Stored::Array(items) => {
            Value::Array(items.iter().map(neutral_text_json).collect::<Result<_>>()?)
        }
        Stored::Map(entries) => {
            let tag = stored_field(value, "type").ok().and_then(Stored::as_str);
            if matches!(
                tag,
                Some(
                    "qcolor"
                        | "layoutflag"
                        | "alignmentflag"
                        | "tuple"
                        | "selection_outline_info"
                        | "qpainterpath"
                )
            ) {
                return neutral_text_json(stored_field(value, "data")?);
            }
            let mut object = serde_json::Map::new();
            for (key, child) in entries {
                object.insert(
                    key.as_str().context("invalid stored text key")?.into(),
                    neutral_text_json(child)?,
                );
            }
            Value::Object(object)
        }
        _ => anyhow::bail!("unsupported binary/extension in text state"),
    })
}

pub fn decode_background(bytes: &[u8]) -> Result<RgbaImage> {
    ensure!(
        bytes.len() <= 256 * 1024 * 1024,
        "background exceeds 256 MiB"
    );
    if bytes.starts_with(&[0xff, 0xd8]) {
        let (mut width, mut height) = (0, 0);
        let mut error = vec![0; 4096];
        // SAFETY: live bounded buffers; the null output requests dimensions only, with no retained pointers.
        let status = unsafe {
            moxzk_qt_decode_jpeg(
                bytes.as_ptr(),
                bytes.len(),
                std::ptr::null_mut(),
                0,
                &mut width,
                &mut height,
                error.as_mut_ptr(),
                error.len(),
            )
        };
        ensure!(
            status == 0,
            "native JPEG header error {status}: {}",
            String::from_utf8_lossy(&error)
        );
        ensure!(
            width > 0
                && height > 0
                && width <= 16384
                && height <= 16384
                && u64::from(width) * u64::from(height) <= 64_000_000,
            "invalid native JPEG dimensions"
        );
        let mut pixels = vec![0; width as usize * height as usize * 4];
        // SAFETY: exact dimensions/buffer capacity from checked header; synchronous same-thread call.
        let status = unsafe {
            moxzk_qt_decode_jpeg(
                bytes.as_ptr(),
                bytes.len(),
                pixels.as_mut_ptr(),
                pixels.len(),
                &mut width,
                &mut height,
                error.as_mut_ptr(),
                error.len(),
            )
        };
        ensure!(
            status == 0,
            "native JPEG decode error {status}: {}",
            String::from_utf8_lossy(&error)
        );
        return RgbaImage::from_raw(width, height, pixels).context("invalid native JPEG pixels");
    }
    let mut reader = image::ImageReader::new(std::io::Cursor::new(bytes)).with_guessed_format()?;
    let mut limits = image::Limits::default();
    limits.max_image_width = Some(16384);
    limits.max_image_height = Some(16384);
    limits.max_alloc = Some(256 * 1024 * 1024);
    reader.limits(limits);
    Ok(reader.decode()?.into_rgba8())
}

fn persisted_export_background(
    project: &moxzk_storage_spike::Project,
    page: &moxzk_storage_spike::PageSnapshot,
) -> Result<RgbaImage> {
    let manifest = project.manifest();
    let index = stored_field(manifest, "current_history_index")
        .ok()
        .and_then(|indices| stored_field(indices, &page.key).ok())
        .map_or(Some(0), rmpv::Value::as_u64);
    let selected = stored_field(&page.row, "image_history_refs")
        .ok()
        .and_then(rmpv::Value::as_array)
        .and_then(|history| {
            index
                .and_then(|index| usize::try_from(index).ok())
                .and_then(|index| history.get(index))
        })
        .filter(|value| !value.is_nil());
    // v2 load leaves image_data None: export reads selected disk history, then original, not image_data_ref.
    let decode = |reference: &rmpv::Value| -> Result<RgbaImage> {
        let key = match reference {
            rmpv::Value::Integer(value) => value.to_string(),
            rmpv::Value::String(value) => value
                .as_str()
                .context("invalid image reference")?
                .to_owned(),
            _ => anyhow::bail!("invalid persisted export image reference"),
        };
        let meta = stored_field(stored_field(manifest, "unique_images")?, &key)?;
        let hash = stored_field(meta, "hash")
            .unwrap_or(meta)
            .as_str()
            .context("missing export image hash")?;
        decode_background(&project.blob_bytes(hash)?)
    };
    if let Some(reference) = selected {
        match decode(reference) {
            Ok(image) => return Ok(image),
            Err(error) => {
                eprintln!("Selected history unavailable; using original baseline: {error}")
            }
        }
    }
    decode(stored_field(&page.row, "image_file_ref")?)
}

pub struct ProjectRaster {
    pub image: RgbaImage,
    pub metadata: Value,
    pub background: RgbaImage,
    pub state: Value,
}

pub fn render_project_page(
    project: &moxzk_storage_spike::Project,
    page: &moxzk_storage_spike::PageSnapshot,
    full_page: bool,
) -> Result<ProjectRaster> {
    render_page(project, page, full_page, true, None)
}

/// Persisted page composition with exactly one lettering object omitted for live editing.
pub fn render_project_without_text_item(
    project: &moxzk_storage_spike::Project,
    page: &moxzk_storage_spike::PageSnapshot,
    id: &str,
) -> Result<ProjectRaster> {
    render_page(project, page, true, true, Some(id))
}

/// History, existing patches and repairs without translated text, for image processing.
pub fn render_project_underlay(
    project: &moxzk_storage_spike::Project,
    page: &moxzk_storage_spike::PageSnapshot,
) -> Result<ProjectRaster> {
    render_page(project, page, true, false, None)
}

fn render_page(
    project: &moxzk_storage_spike::Project,
    page: &moxzk_storage_spike::PageSnapshot,
    full_page: bool,
    include_text: bool,
    excluded_id: Option<&str>,
) -> Result<ProjectRaster> {
    let items = stored_field(
        stored_field(stored_field(&page.row, "image_state")?, "viewer_state")?,
        "text_items_state",
    )?;
    let mut state = json!({"text_items_state": if include_text { neutral_text_json(items)? } else { json!([]) }});
    if let Some(id) = excluded_id {
        exclude_text_item(&mut state["text_items_state"], id)?;
    }
    let mut background = if full_page {
        persisted_export_background(project, page)?
    } else {
        decode_background(&project.page_image(page)?)?
    };
    let mut patch_bytes = Vec::new();
    if full_page {
        for pixel in background.pixels_mut() {
            pixel[3] = 255;
        }
        let image_state = stored_field(&page.row, "image_state")?;
        state["brush_strokes"] = stored_field(image_state, "brush_strokes")
            .ok()
            .map(neutral_text_json)
            .transpose()?
            .unwrap_or_else(|| json!([]));
        state["patches"] =
            collect_patch_assets(project, page, background.as_raw().len(), &mut patch_bytes)?;
    }
    let (image, metadata) = compose_assets(&state, &background, &patch_bytes)?;
    Ok(ProjectRaster {
        image,
        metadata,
        background,
        state,
    })
}

fn exclude_text_item(items: &mut Value, id: &str) -> Result<()> {
    ensure!(!id.is_empty(), "missing preview text object identity");
    let items = items.as_array_mut().context("text items must be an array")?;
    ensure!(
        items
            .iter()
            .filter(|item| item["object_id"].as_str() == Some(id))
            .count()
            == 1,
        "preview requires exactly one matching text object"
    );
    items.retain(|item| item["object_id"].as_str() != Some(id));
    Ok(())
}

#[cfg(test)]
mod preview_tests {
    use super::*;

    #[test]
    fn excludes_only_selected_text_and_preserves_other_item_order() -> Result<()> {
        let original = json!([
            {"object_id":"back", "text":"behind", "z_value":1},
            {"object_id":"selected", "text":"old glyphs", "rotation":12},
            {"object_id":"front", "text":"in front", "unknown":{"preserve":true}}
        ]);
        let mut items = original.clone();
        exclude_text_item(&mut items, "selected")?;
        assert_eq!(items, json!([original[0], original[2]]));
        Ok(())
    }

    #[test]
    fn missing_empty_and_duplicate_preview_ids_leave_items_unchanged() {
        for (mut items, id) in [
            (json!([{"object_id":"other"}]), "missing"),
            (json!([{"object_id":""}]), ""),
            (json!([{"object_id":"same"},{"object_id":"same"}]), "same"),
        ] {
            let original = items.clone();
            assert!(exclude_text_item(&mut items, id).is_err());
            assert_eq!(items, original);
        }
    }
}

fn collect_patch_assets(
    project: &moxzk_storage_spike::Project,
    page: &moxzk_storage_spike::PageSnapshot,
    background_bytes: usize,
    patch_bytes: &mut Vec<u8>,
) -> Result<Value> {
    let stored_patches = stored_field(&page.row, "patches")?
        .as_array()
        .context("patch list must be an array")?;
    ensure!(stored_patches.len() <= 4096, "excessive patch count");
    let mut patches = Vec::new();
    for patch in stored_patches {
        let hash = stored_field(patch, "png_hash")?
            .as_str()
            .context("missing patch blob hash")?;
        let mut image = decode_background(&project.blob_bytes(hash)?)?;
        // Retained imkit/Format_RGB888 export ignores asset alpha rather than blending it.
        for pixel in image.pixels_mut() {
            pixel[3] = 255;
        }
        let bbox = neutral_text_json(stored_field(patch, "bbox")?)?;
        let bbox = bbox.as_array().context("patch bbox must be an array")?;
        ensure!(bbox.len() == 4, "patch bbox must have four values");
        let offset = background_bytes + patch_bytes.len();
        ensure!(
            offset + image.as_raw().len() <= 512 * 1024 * 1024,
            "page assets exceed 512 MiB"
        );
        patches.push(json!({"position": [bbox[0], bbox[1]], "width":image.width(), "height":image.height(), "offset":offset}));
        patch_bytes.extend_from_slice(image.as_raw());
    }
    Ok(patches.into())
}

/// Current canvas history baseline and patches, excluding repairs and translated text.
pub fn translation_source_raster(
    project: &moxzk_storage_spike::Project,
    page: &moxzk_storage_spike::PageSnapshot,
) -> Result<RgbaImage> {
    let mut background = persisted_export_background(project, page)?;
    for pixel in background.pixels_mut() {
        pixel[3] = 255;
    }
    let mut assets = Vec::new();
    let patches = collect_patch_assets(project, page, background.as_raw().len(), &mut assets)?;
    let (image, _) = compose_assets(
        &json!({"text_items_state": [], "patches": patches}),
        &background,
        &assets,
    )?;
    Ok(image)
}
