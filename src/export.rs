use crate::{
    document::{Artwork, Lettering, Result, TextRenderer},
    project::{self, ProjectPage, SavedProject},
};
use image::{ExtendedColorType, ImageEncoder, codecs::png::PngEncoder, imageops};
use std::{
    fs::{self, File},
    io::{self, BufWriter, Write},
    path::Path,
    sync::atomic::{AtomicBool, Ordering},
};
use tempfile::NamedTempFile;
use zip::{CompressionMethod, ZipWriter, write::SimpleFileOptions};

pub fn first_overflow<'a>(
    pages: impl IntoIterator<Item = &'a ProjectPage>,
    renderer: &mut TextRenderer,
    cancel: &AtomicBool,
) -> Result<Option<(usize, usize)>> {
    for (index, page) in pages.into_iter().enumerate() {
        for (frame, text) in page.lettering.iter().enumerate() {
            check_cancelled(cancel)?;
            if renderer.overflows(text) {
                return Ok(Some((index, frame)));
            }
        }
    }
    Ok(None)
}

pub fn export_png(
    artwork: &Artwork,
    lettering: &[Lettering],
    renderer: &mut TextRenderer,
    path: &Path,
    cancel: &AtomicBool,
) -> Result<()> {
    publish(path, "png", cancel, |file| {
        let mut buffered = BufWriter::new(file);
        write_png(&mut buffered, artwork, lettering, renderer, cancel)?;
        buffered.flush()?;
        Ok(())
    })
}

#[allow(dead_code)]
pub fn page_is_ready(page: &ProjectPage) -> bool {
    if page.lettering.is_empty() && page.regions.is_empty() {
        return false;
    }
    let has_non_empty_lettering = page.lettering.iter().any(|l| !l.text.trim().is_empty());
    let all_regions_translated = page.regions.iter().all(|region| {
        region.lettering_id.is_some_and(|id| {
            page.lettering
                .iter()
                .any(|l| l.id == id && !l.text.trim().is_empty())
        })
    });
    has_non_empty_lettering && all_regions_translated
}

pub fn export_zip(
    pages: &[ProjectPage],
    saved: Option<&SavedProject>,
    renderer: &mut TextRenderer,
    path: &Path,
    cancel: &AtomicBool,
    report: impl FnMut(usize, usize),
) -> Result<()> {
    let numbered: Vec<_> = pages
        .iter()
        .enumerate()
        .map(|(i, page)| (i + 1, page))
        .collect();
    export_numbered_zip(&numbered, saved, renderer, path, cancel, report)
}

pub fn export_numbered_zip(
    pages: &[(usize, &ProjectPage)],
    saved: Option<&SavedProject>,
    renderer: &mut TextRenderer,
    path: &Path,
    cancel: &AtomicBool,
    mut report: impl FnMut(usize, usize),
) -> Result<()> {
    if pages.is_empty() {
        return Err("โปรเจกต์ยังไม่มีหน้าสำหรับส่งออก".into());
    }
    publish(path, "zip", cancel, |file| {
        let mut zip = ZipWriter::new(BufWriter::new(file));
        let options = SimpleFileOptions::default().compression_method(CompressionMethod::Stored);
        for (done, &(number, page)) in pages.iter().enumerate() {
            check_cancelled(cancel)?;
            let artwork = project::load_composited_artwork(page, saved)
                .map_err(|error| format!("หน้า {number} · {} · {error}", page.name))?;
            zip.start_file(entry_name(number, &page.name), options)?;
            write_png(&mut zip, &artwork, &page.lettering, renderer, cancel)
                .map_err(|error| format!("หน้า {number} · {} · {error}", page.name))?;
            check_cancelled(cancel)?;
            report(done + 1, pages.len());
        }
        zip.finish()?.flush()?;
        Ok(())
    })
}

fn write_png(
    sink: impl Write,
    artwork: &Artwork,
    lettering: &[Lettering],
    renderer: &mut TextRenderer,
    cancel: &AtomicBool,
) -> Result<()> {
    check_cancelled(cancel)?;
    let mut composed = None;
    for (index, text) in lettering
        .iter()
        .enumerate()
        .filter(|(_, text)| !text.text.trim().is_empty())
    {
        check_cancelled(cancel)?;
        let layer = renderer.render(text);
        if layer.overflow {
            return Err(format!("ข้อความกล่องที่ {} ล้นกรอบ · กดจัดให้พอดีก่อนส่งออก", index + 1).into());
        }
        let pixels = composed.get_or_insert_with(|| artwork.pixels.clone());
        imageops::overlay(pixels, &layer.pixels, layer.x, layer.y);
    }
    let pixels = composed.as_ref().unwrap_or(&artwork.pixels);
    check_cancelled(cancel)?;
    PngEncoder::new(Cancellable { sink, cancel }).write_image(
        pixels.as_raw(),
        pixels.width(),
        pixels.height(),
        ExtendedColorType::Rgba8,
    )?;
    Ok(())
}

fn publish(
    path: &Path,
    extension: &str,
    cancel: &AtomicBool,
    write: impl FnOnce(&mut File) -> Result<()>,
) -> Result<()> {
    if !path
        .extension()
        .is_some_and(|ext| ext.eq_ignore_ascii_case(extension))
    {
        return Err(format!("ไฟล์ส่งออกต้องลงท้ายด้วย .{extension}").into());
    }
    match fs::symlink_metadata(path) {
        Ok(_) => return Err("มีไฟล์ชื่อนี้อยู่แล้ว · เลือกชื่อใหม่สำหรับส่งออก".into()),
        Err(error) if error.kind() == io::ErrorKind::NotFound => {}
        Err(error) => return Err(error.into()),
    }
    check_cancelled(cancel)?;
    let parent = path
        .parent()
        .filter(|path| !path.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    let mut temp = NamedTempFile::new_in(parent)?;
    write(temp.as_file_mut())?;
    check_cancelled(cancel)?;
    temp.as_file().sync_all()?;
    check_cancelled(cancel)?;
    temp.persist_noclobber(path).map_err(|error| error.error)?;
    Ok(())
}

fn entry_name(number: usize, name: &str) -> String {
    let base = name.rsplit(['/', '\\']).next().unwrap_or_default();
    let stem = Path::new(base)
        .file_stem()
        .and_then(|stem| stem.to_str())
        .unwrap_or_default();
    let safe: String = stem
        .chars()
        .filter(|ch| !ch.is_control() && !r#"<>:"/\|?*"#.contains(*ch))
        .collect();
    let mut units = 0;
    let safe: String = safe
        .trim_matches([' ', '.'])
        .chars()
        .take_while(|ch| {
            units += ch.len_utf16();
            units <= 80
        })
        .collect();
    let safe = if safe.is_empty() { "page" } else { &safe };
    format!("{number:04}-{safe}.png")
}

struct Cancellable<'a, W> {
    sink: W,
    cancel: &'a AtomicBool,
}

impl<W: Write> Write for Cancellable<'_, W> {
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        check_cancelled(self.cancel)?;
        self.sink.write(bytes)
    }

    fn flush(&mut self) -> io::Result<()> {
        check_cancelled(self.cancel)?;
        self.sink.flush()
    }
}

fn check_cancelled(cancel: &AtomicBool) -> io::Result<()> {
    if cancel.load(Ordering::Relaxed) {
        return Err(io::Error::other("ยกเลิกการส่งออก"));
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::document::Lettering;
    use image::{Rgba, RgbaImage};
    use std::io::Read;
    use zip::ZipArchive;

    fn pages(path: &Path) -> Result<Vec<ProjectPage>> {
        let a = path.join("ภาษาไทย.png");
        let b = path.join("หน้าที่สอง.png");
        RgbaImage::from_pixel(350, 280, Rgba([221, 210, 200, 255])).save(&a)?;
        RgbaImage::from_pixel(400, 300, Rgba([111, 100, 180, 255])).save(&b)?;
        let mut first = ProjectPage::import(&a)?;
        let mut frame = Lettering::at(350, 280, 15, 15);
        frame.text = "น้ำ เก้าอี้".into();
        frame.width = 200;
        frame.height = 100;
        frame.size = 32;
        first.lettering.push(frame);
        Ok(vec![first, ProjectPage::import(&b)?])
    }

    #[test]
    fn ordered_zip_contains_the_same_png_as_single_export() -> Result<()> {
        let temp = tempfile::tempdir()?;
        let mut pages = pages(temp.path())?;
        let mut renderer = TextRenderer::new();
        let cancel = AtomicBool::new(false);
        let zip_path = temp.path().join("all.zip");
        let png_path = temp.path().join("one.png");
        let art = project::load_artwork(&pages[0], None)?;
        // Same glyphs and placement distinguish painter order with fully overlapping ink.
        let mut top = pages[0].lettering[0].clone();
        top.id = uuid::Uuid::new_v4();
        top.fill_color = [4, 29, 244, 255];
        pages[0].lettering.push(top.clone());
        export_png(&art, &pages[0].lettering, &mut renderer, &png_path, &cancel)?;
        let pixels = image::open(&png_path)?.into_rgba8();
        assert!(pixels.pixels().any(|pixel| pixel.0 == top.fill_color));
        assert!(
            !pixels
                .pixels()
                .any(|pixel| pixel.0 == pages[0].lettering[0].fill_color)
        );
        pages.swap(0, 1);
        let mut progress = Vec::new();
        export_zip(
            &pages,
            None,
            &mut renderer,
            &zip_path,
            &cancel,
            |done, total| {
                progress.push((done, total));
            },
        )?;
        assert_eq!(progress, [(1, 2), (2, 2)]);
        let mut archive = ZipArchive::new(File::open(&zip_path)?)?;
        assert_eq!(archive.len(), 2);
        assert_eq!(archive.by_index(0)?.name()?, "0001-หน้าที่สอง.png");
        {
            let mut entry = archive.by_index(1)?;
            assert_eq!(entry.name()?, "0002-ภาษาไทย.png");
            assert_eq!(entry.compression(), CompressionMethod::Stored);
            let mut bytes = Vec::new();
            entry.read_to_end(&mut bytes)?;
            assert_eq!(bytes, fs::read(png_path)?);
        }
        let original = fs::read(&zip_path)?;
        assert!(export_zip(&pages, None, &mut renderer, &zip_path, &cancel, |_, _| {}).is_err());
        assert_eq!(original, fs::read(zip_path)?);
        assert_eq!(entry_name(99, "..\\/?.png"), "0099-page.png");
        assert_eq!(
            entry_name(2, &format!("a{}x.png", "😀".repeat(40))),
            format!("0002-a{}.png", "😀".repeat(39))
        );
        Ok(())
    }

    #[test]
    fn cancelled_or_overflowing_zip_leaves_no_partial_archive() -> Result<()> {
        let temp = tempfile::tempdir()?;
        let mut pages = pages(temp.path())?;
        let mut renderer = TextRenderer::new();
        let cancel = AtomicBool::new(false);
        let path = temp.path().join("partial.zip");
        let mut completed = 0;
        assert!(
            export_zip(&pages, None, &mut renderer, &path, &cancel, |done, _| {
                completed = done;
                cancel.store(true, Ordering::Relaxed);
            })
            .is_err()
        );
        assert_eq!(completed, 1);
        assert!(!path.exists());
        assert_eq!(fs::read_dir(temp.path())?.count(), 2);

        cancel.store(false, Ordering::Relaxed);
        let mut overflow = pages[0].lettering[0].clone();
        pages[1].lettering.push(overflow.clone());
        overflow.id = uuid::Uuid::new_v4();
        overflow.width = 1;
        pages[1].lettering.push(overflow);
        assert_eq!(
            first_overflow(&pages, &mut renderer, &cancel)?,
            Some((1, 1))
        );
        assert!(export_zip(&pages, None, &mut renderer, &path, &cancel, |_, _| {}).is_err());
        assert!(!path.exists());

        // Exporting a ready subset ignores overflow on the excluded page and retains numbering.
        pages.swap(0, 1);
        let numbered = [(2, &pages[1])];
        assert_eq!(
            first_overflow(
                numbered.iter().map(|(_, page)| *page),
                &mut renderer,
                &cancel
            )?,
            None
        );
        export_numbered_zip(&numbered, None, &mut renderer, &path, &cancel, |_, _| {})?;
        let mut zip = ZipArchive::new(File::open(&path)?)?;
        assert_eq!(zip.len(), 1);
        assert_eq!(zip.by_index(0)?.name()?, "0002-ภาษาไทย.png");
        let cancelled = temp.path().join("cancelled-subset.zip");
        assert!(
            export_numbered_zip(
                &numbered,
                None,
                &mut renderer,
                &cancelled,
                &cancel,
                |_, _| {
                    cancel.store(true, Ordering::Relaxed);
                }
            )
            .is_err()
        );
        assert!(!cancelled.exists());
        Ok(())
    }
}
