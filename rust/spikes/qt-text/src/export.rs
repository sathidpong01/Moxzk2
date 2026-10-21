use crate::page::{decode_background, moxzk_qt_encode, render_project_page};
use anyhow::{Context, Result, ensure};
use image::RgbaImage;
use moxzk_storage_spike::Project;
use std::{collections::HashSet, io::Write, path::Path};

pub fn encode(image: &RgbaImage, extension: &str) -> Result<Vec<u8>> {
    let codec = match extension.to_ascii_lowercase().as_str() {
        "png" => "png",
        "jpg" | "jpeg" => "jpeg",
        "webp" => "webp",
        _ => anyhow::bail!("unsupported retained output extension: {extension}"),
    };
    let mut bytes = vec![0; image.as_raw().len() + 1024 * 1024];
    let mut length = 0;
    let mut error = vec![0; 4096];
    // SAFETY: separate live bounded buffers, exact raster dimensions; the native writer retains no pointers.
    let status = unsafe {
        moxzk_qt_encode(
            image.as_ptr(),
            image.as_raw().len(),
            image.width(),
            image.height(),
            codec.as_ptr(),
            codec.len(),
            bytes.as_mut_ptr(),
            bytes.len(),
            &mut length,
            error.as_mut_ptr(),
            error.len(),
        )
    };
    ensure!(
        status == 0,
        "native encoder error {status}: {}",
        String::from_utf8_lossy(&error)
    );
    ensure!(length <= bytes.len(), "invalid native encoded length");
    bytes.truncate(length);
    Ok(bytes)
}

fn temporary(target: &Path) -> Result<tempfile::NamedTempFile> {
    ensure!(!target.exists(), "export target already exists");
    let parent = target
        .parent()
        .filter(|parent| !parent.as_os_str().is_empty())
        .unwrap_or(Path::new("."));
    tempfile::NamedTempFile::new_in(parent).context("cannot create export temporary file")
}

pub fn image(project: &Project, ordinal: usize, target: &Path) -> Result<()> {
    let mut temporary = temporary(target)?;
    let extension = target
        .extension()
        .and_then(|value| value.to_str())
        .context("image output needs an extension")?;
    let page = project.page(ordinal)?;
    let rendered = render_project_page(project, &page, true)?;
    temporary.write_all(&encode(&rendered.image, extension)?)?;
    temporary.as_file().sync_all()?;
    temporary
        .persist_noclobber(target)
        .context("cannot publish image without overwriting")?;
    Ok(())
}

pub fn page_name(number: usize, path: &str) -> String {
    let basename = path.rsplit(['/', '\\']).next().unwrap_or(path);
    let path = Path::new(basename);
    let stem = path
        .file_stem()
        .and_then(|value| value.to_str())
        .unwrap_or("");
    let extension = path
        .extension()
        .and_then(|value| value.to_str())
        .filter(|value| !value.is_empty())
        .unwrap_or("png")
        .to_ascii_lowercase();
    let mut sanitized = String::new();
    let mut invalid = false;
    for character in stem.chars() {
        if character.is_ascii_alphanumeric() || matches!(character, '.' | '_' | '-') {
            sanitized.push(character);
            invalid = false;
        } else if !invalid {
            sanitized.push('_');
            invalid = true;
        }
    }
    let stem = sanitized.trim_matches(['.', '_', '-']);
    if stem.is_empty() {
        format!("page_{number:04}.{extension}")
    } else {
        format!("{stem}.{extension}")
    }
}

/// Selected pages whose final export pixels differ from their original artwork.
pub fn edited_pages(project: &Project, selected: &[usize]) -> Result<Vec<usize>> {
    edited_pages_with_progress(project, selected, |_, _| Ok(()))
}

pub fn edited_pages_with_progress<F>(
    project: &Project,
    selected: &[usize],
    mut on_progress: F,
) -> Result<Vec<usize>>
where
    F: FnMut(usize, usize) -> Result<()>,
{
    ensure!(
        selected.len() <= 4096,
        "export selection exceeds 4096 pages"
    );
    let mut seen = HashSet::new();
    let mut edited = Vec::new();
    on_progress(0, selected.len())?;
    for (position, &ordinal) in selected.iter().enumerate() {
        ensure!(
            seen.insert(ordinal),
            "duplicate export page index: {ordinal}"
        );
        let page = project.page(ordinal)?;
        let mut original = moxzk_storage_spike::PageSnapshot {
            key: page.key.clone(),
            row: page.row.clone(),
        };
        // Resolve original artwork through storage, ignoring the current image/history baseline.
        let rmpv::Value::Map(fields) = &mut original.row else {
            anyhow::bail!("page row must be a map");
        };
        fields.retain(|(key, _)| key.as_str() != Some("image_data_ref"));
        let mut baseline = decode_background(&project.page_image(&original)?)?;
        for pixel in baseline.pixels_mut() {
            pixel[3] = 255;
        }
        if render_project_page(project, &page, true)?.image != baseline {
            edited.push(ordinal);
        }
        on_progress(position + 1, selected.len())?;
    }
    Ok(edited)
}

pub fn archive_with_progress<F>(
    project: &Project,
    ordinals: &[usize],
    target: &Path,
    mut on_progress: F,
) -> Result<()>
where
    F: FnMut(usize, usize) -> Result<()>,
{
    ensure!(
        target
            .extension()
            .and_then(|value| value.to_str())
            .is_some_and(|extension| extension.eq_ignore_ascii_case("zip")),
        "archive target must have .zip extension"
    );
    ensure!(!ordinals.is_empty(), "export selection is empty");
    ensure!(
        ordinals.len() <= 4096,
        "export selection exceeds 4096 pages"
    );
    let mut temporary = temporary(target)?;
    {
        let mut archive = zip::ZipWriter::new(temporary.as_file_mut());
        let options = zip::write::SimpleFileOptions::default()
            .compression_method(zip::CompressionMethod::Stored);
        let mut names = HashSet::new();
        let total = ordinals.len();
        on_progress(0, total)?;
        for (position, &ordinal) in ordinals.iter().enumerate() {
            let page = project.page(ordinal)?;
            let base = page_name(position + 1, &page.key);
            let (stem, extension) = base.rsplit_once('.').context("missing export extension")?;
            let mut name = base.clone();
            let mut suffix = 2;
            while !names.insert(name.to_ascii_lowercase()) {
                name = format!("{stem}_{suffix}.{extension}");
                suffix += 1;
            }
            let rendered = render_project_page(project, &page, true)?;
            let encoded = encode(&rendered.image, extension)?;
            archive.start_file(name, options)?;
            archive.write_all(&encoded)?;
            on_progress(position + 1, total)?;
        }
        archive.finish()?;
    }
    temporary.as_file().sync_all()?;
    temporary
        .persist_noclobber(target)
        .context("cannot publish ZIP without overwriting")?;
    Ok(())
}

pub fn archive(project: &Project, ordinals: &[usize], target: &Path) -> Result<()> {
    archive_with_progress(project, ordinals, target, |_, _| Ok(()))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::{Mutex, MutexGuard};

    #[test]
    fn page_names_retain_extension_and_sanitize_without_losing_empty_names() {
        assert_eq!(page_name(7, "C:\\chapter\\A !! B.JPEG"), "A_B.jpeg");
        assert_eq!(page_name(7, "C:/chapter/หน้า.WEBP"), "page_0007.webp");
        assert_eq!(page_name(7, "C:/chapter/.hidden"), "hidden.png");
    }

    static NATIVE_TEST_LOCK: Mutex<()> = Mutex::new(());

    struct NativeSession {
        _guard: MutexGuard<'static, ()>,
    }

    impl NativeSession {
        fn new() -> Result<Self> {
            // Qt application creation, use and shutdown must finish on one test thread.
            let guard = NATIVE_TEST_LOCK
                .lock()
                .map_err(|_| anyhow::anyhow!("native test lock poisoned"))?;
            Ok(Self { _guard: guard })
        }
    }
    impl Drop for NativeSession {
        fn drop(&mut self) {
            unsafe { crate::page::moxzk_qt_shutdown() };
        }
    }

    fn replace(
        row: &mut rmpv::Value,
        path: serde_json::Value,
        value: serde_json::Value,
    ) -> Result<()> {
        moxzk_storage_spike::apply_patch(
            row,
            &serde_json::from_value(serde_json::json!({"path": path, "value": value}))?,
        )
    }

    #[test]
    fn edited_pages_compare_final_pixels_with_original_artwork() -> Result<()> {
        let _session = NativeSession::new()?;
        let build = Path::new(env!("CARGO_MANIFEST_DIR")).join("../../../build");
        std::fs::create_dir_all(&build)?;
        let temp = tempfile::tempdir_in(build)?;
        let mut sources = Vec::new();
        for (name, color) in [
            ("white.png", [255, 255, 255, 0]),
            ("black.png", [0, 0, 0, 255]),
        ] {
            let source = temp.path().join(name);
            image::RgbaImage::from_pixel(80, 40, image::Rgba(color)).save(&source)?;
            sources.push(source);
        }
        let path = temp.path().join("fresh.mxpr");
        moxzk_storage_spike::create_project_from_rasters(&path, &sources, "Auto", "Thai", |_| {
            Ok((80, 40))
        })?;
        let mut project = Project::open(&path)?;
        assert!(edited_pages(&project, &[1, 0])?.is_empty());
        let mut scan_progress = Vec::new();
        assert!(
            edited_pages_with_progress(&project, &[1, 0], |current, total| {
                scan_progress.push((current, total));
                Ok(())
            })?
            .is_empty()
        );
        assert_eq!(scan_progress, vec![(0, 2), (1, 2), (2, 2)]);
        assert!(edited_pages(&project, &[])?.is_empty());
        assert!(edited_pages(&project, &[2]).is_err());
        assert!(edited_pages(&project, &[0, 0]).is_err());

        let mut page = project.page(0)?;
        replace(
            &mut page.row,
            serde_json::json!(["image_state", "blk_list"]),
            serde_json::json!([{"text":"OCR only", "xyxy":[1,2,30,20]}]),
        )?;
        let metadata = temp.path().join("metadata.mxpr");
        project.save_copy(&metadata, Some(&page))?;
        assert!(edited_pages(&Project::open(&metadata)?, &[0])?.is_empty());

        replace(
            &mut page.row,
            serde_json::json!(["image_state", "viewer_state", "text_items_state"]),
            serde_json::json!([{"text":"Edited", "font_family":"Tahoma", "font_size":12,
                "width":75,"height":35,"position":[0,0],"text_color":"#ff000000"}]),
        )?;
        let text = temp.path().join("text.mxpr");
        project.save_copy(&text, Some(&page))?;
        let text_project = Project::open(&text)?;
        let rendered = render_project_page(&text_project, &text_project.page(0)?, true)?;
        assert_eq!(rendered.state["text_items_state"][0]["text"], "Edited");
        assert_eq!(
            rendered.state["text_items_state"][0]["text_color"],
            "#ff000000"
        );
        assert_eq!(rendered.metadata["items"][0]["plain_text"], "Edited");
        assert!(
            rendered.image.pixels().any(|pixel| pixel[0] < 255),
            "reopened text must visibly draw on the white source"
        );
        assert_eq!(edited_pages(&text_project, &[1, 0])?, vec![0]);

        let mut patch_png = Vec::new();
        image::DynamicImage::ImageRgba8(image::RgbaImage::from_pixel(
            3,
            3,
            image::Rgba([255, 0, 0, 255]),
        ))
        .write_to(
            &mut std::io::Cursor::new(&mut patch_png),
            image::ImageFormat::Png,
        )?;
        let hash = project.stage_patch_blobs(&[&patch_png])?.remove(0);
        let mut patched = project.page(1)?;
        replace(
            &mut patched.row,
            serde_json::json!(["patches"]),
            serde_json::json!([{"png_hash":hash,"bbox":[1,1,3,3]}]),
        )?;
        let mixed = temp.path().join("mixed.mxpr");
        project.save_copy_pages(&mixed, &[&page, &patched])?;
        assert_eq!(edited_pages(&Project::open(&mixed)?, &[1, 0])?, vec![1, 0]);

        let mut history = project.page(0)?;
        replace(
            &mut history.row,
            serde_json::json!(["image_history_refs"]),
            serde_json::json!([1]),
        )?;
        replace(
            &mut history.row,
            serde_json::json!(["image_data_ref"]),
            serde_json::json!(1),
        )?;
        let history_path = temp.path().join("history.mxpr");
        project.save_copy(&history_path, Some(&history))?;
        assert_eq!(
            edited_pages(&Project::open(&history_path)?, &[0, 1])?,
            vec![0]
        );

        let mut brush = project.page(0)?;
        replace(
            &mut brush.row,
            serde_json::json!(["image_state", "brush_strokes"]),
            serde_json::json!([{"kind":"repair","path":"M 0 15 L 70 15","pen":"#ffff0000","width":5}]),
        )?;
        let brush_path = temp.path().join("brush.mxpr");
        project.save_copy(&brush_path, Some(&brush))?;
        assert_eq!(edited_pages(&Project::open(&brush_path)?, &[0])?, vec![0]);

        let malformed_source = temp.path().join("malformed.png");
        std::fs::write(&malformed_source, b"\x89PNG\r\n\x1a\ninvalid")?;
        let malformed_path = temp.path().join("malformed.mxpr");
        // Admit a damaged stored source to exercise export's decoder error boundary.
        moxzk_storage_spike::create_project_from_rasters(
            &malformed_path,
            &[malformed_source],
            "Auto",
            "Thai",
            |_| Ok((80, 40)),
        )?;
        assert!(edited_pages(&Project::open(&malformed_path)?, &[0]).is_err());
        let malformed_project = Project::open(&malformed_path)?;
        let mut cancellation_progress = Vec::new();
        let cancelled = edited_pages_with_progress(&malformed_project, &[0], |current, total| {
            cancellation_progress.push((current, total));
            anyhow::bail!("cancelled before source decoding")
        });
        assert_eq!(
            cancelled
                .err()
                .context("scan cancellation was ignored")?
                .to_string(),
            "cancelled before source decoding"
        );
        assert_eq!(cancellation_progress, vec![(0, 1)]);
        Ok(())
    }

    #[test]
    fn archive_with_progress_validates_and_handles_cancellation() -> Result<()> {
        let _session = NativeSession::new()?;
        let temp = tempfile::tempdir()?;
        let source_png = temp.path().join("input.png");
        let mut png_bytes = Vec::new();
        image::DynamicImage::ImageRgba8(image::RgbaImage::new(2, 2)).write_to(
            &mut std::io::Cursor::new(&mut png_bytes),
            image::ImageFormat::Png,
        )?;
        std::fs::write(&source_png, &png_bytes)?;

        let project_path = temp.path().join("test.mxpr");
        moxzk_storage_spike::create_project_from_rasters(
            &project_path,
            &[source_png],
            "Auto",
            "Thai",
            |_| Ok((2, 2)),
        )?;
        let project = Project::open(&project_path)?;

        let invalid_txt = temp.path().join("test.txt");
        assert!(archive_with_progress(&project, &[0], &invalid_txt, |_, _| Ok(())).is_err());
        assert!(
            archive_with_progress(&project, &[], &temp.path().join("out.zip"), |_, _| Ok(()))
                .is_err()
        );

        let zip_cancelled = temp.path().join("cancelled.zip");
        let cancelled = archive_with_progress(&project, &[0], &zip_cancelled, |current, _total| {
            if current == 0 {
                anyhow::bail!("cancelled by user");
            }
            Ok(())
        });
        assert!(cancelled.is_err());
        assert!(
            !zip_cancelled.exists(),
            "cancelled export must not create target file"
        );

        let zip_success = temp.path().join("success.zip");
        let mut progress_reports = Vec::new();
        archive_with_progress(&project, &[0], &zip_success, |current, total| {
            progress_reports.push((current, total));
            Ok(())
        })?;
        assert!(zip_success.exists());
        assert_eq!(progress_reports, vec![(0, 1), (1, 1)]);

        let file = std::fs::File::open(&zip_success)?;
        let mut zip = zip::ZipArchive::new(file)?;
        assert_eq!(zip.len(), 1);
        assert_eq!(zip.by_index(0)?.name()?, "input.png");

        Ok(())
    }
}
