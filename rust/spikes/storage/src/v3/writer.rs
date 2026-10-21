//! Moxzk Project v3 atomic container writer.
//! Packages manifest, pages, text layers, clean layers, and content-addressed blobs into a ZIP container.

use super::schema::{
    PageCleanLayer, PageRecord, PageTextLayer, PreservedLegacyMetadata, ProjectManifest,
};
use anyhow::{Context, Result, ensure};
use sha2::{Digest, Sha256};
use std::{collections::HashSet, fs::File, io::Write, path::Path};
use tempfile::NamedTempFile;
use zip::{ZipWriter, write::SimpleFileOptions};

#[cfg(windows)]
fn persist_replace_atomic(temp: NamedTempFile, destination: &Path) -> std::io::Result<()> {
    let failure = match temp.persist(destination) {
        Ok(_) => return Ok(()),
        Err(failure) => failure,
    };
    let first_error = failure.error;
    if !matches!(first_error.raw_os_error(), Some(5 | 32 | 33)) {
        return Err(first_error);
    }
    let mut temp = failure.file;
    // MoveFileExW also reports ACCESS_DENIED for open handles without FILE_SHARE_DELETE.
    for delay_ms in [25, 50, 100, 200] {
        std::thread::sleep(std::time::Duration::from_millis(delay_ms));
        match temp.persist(destination) {
            Ok(_) => return Ok(()),
            Err(failure) => {
                if !matches!(failure.error.raw_os_error(), Some(5 | 32 | 33)) {
                    return Err(first_error);
                }
                temp = failure.file;
            }
        }
    }
    Err(first_error)
}

#[cfg(not(windows))]
fn persist_replace_atomic(temp: NamedTempFile, destination: &Path) -> std::io::Result<()> {
    temp.persist(destination)
        .map(|_| ())
        .map_err(|failure| failure.error)
}

/// Builder that constructs a canonical v3 `.mxpr` container atomically.
pub struct V3PackageWriter {
    temp: NamedTempFile,
    zip: ZipWriter<File>,
    written_pages: HashSet<String>,
    written_blobs: HashSet<String>,
    has_manifest: bool,
}

impl V3PackageWriter {
    /// Create a new writer targeting a temporary file in the destination's directory.
    pub fn new(destination: &Path) -> Result<Self> {
        let parent = destination
            .parent()
            .filter(|p| !p.as_os_str().is_empty())
            .unwrap_or_else(|| Path::new("."));
        ensure!(parent.is_dir(), "Destination directory must exist");
        let temp = NamedTempFile::new_in(parent)?;
        let file = temp.as_file().try_clone()?;
        let zip = ZipWriter::new(file);
        Ok(Self {
            temp,
            zip,
            written_pages: HashSet::new(),
            written_blobs: HashSet::new(),
            has_manifest: false,
        })
    }

    fn zip_options() -> SimpleFileOptions {
        SimpleFileOptions::default().compression_method(zip::CompressionMethod::Deflated)
    }

    /// Write top-level project manifest `moxzk.json`.
    pub fn write_manifest(&mut self, manifest: &ProjectManifest) -> Result<()> {
        ensure!(!self.has_manifest, "Project manifest already written");
        self.zip.start_file("moxzk.json", Self::zip_options())?;
        let bytes = serde_json::to_vec_pretty(manifest)?;
        self.zip.write_all(&bytes)?;
        self.has_manifest = true;
        Ok(())
    }

    /// Write page record, text layers, and clean layers for one page.
    pub fn write_page(
        &mut self,
        record: &PageRecord,
        text: &PageTextLayer,
        clean: &PageCleanLayer,
    ) -> Result<()> {
        ensure!(
            self.written_pages.insert(record.page_id.clone()),
            "Duplicate page ID written: {}",
            record.page_id
        );

        let page_json_path = format!("pages/{}.json", record.page_id);
        self.zip.start_file(&page_json_path, Self::zip_options())?;
        self.zip.write_all(&serde_json::to_vec_pretty(record)?)?;

        let text_json_path = format!("pages/{}_text.json", record.page_id);
        self.zip.start_file(&text_json_path, Self::zip_options())?;
        self.zip.write_all(&serde_json::to_vec_pretty(text)?)?;

        let clean_json_path = format!("pages/{}_clean.json", record.page_id);
        self.zip.start_file(&clean_json_path, Self::zip_options())?;
        self.zip.write_all(&serde_json::to_vec_pretty(clean)?)?;

        Ok(())
    }

    /// Write a content-addressed raw blob (image, patch, etc.) into `blobs/<hash>`.
    pub fn write_blob(&mut self, hash: &str, data: &[u8]) -> Result<()> {
        if self.written_blobs.contains(hash) {
            return Ok(());
        }
        let calculated = format!("{:x}", Sha256::digest(data));
        ensure!(
            calculated == hash,
            "Blob hash mismatch: expected {}, got {}",
            hash,
            calculated
        );

        let blob_path = format!("blobs/{}", hash);
        self.zip.start_file(&blob_path, Self::zip_options())?;
        self.zip.write_all(data)?;
        self.written_blobs.insert(hash.to_string());
        Ok(())
    }

    /// Write preserved legacy/unknown metadata into `meta/preserved_tags.json`.
    pub fn write_preserved_metadata(&mut self, meta: &PreservedLegacyMetadata) -> Result<()> {
        self.zip
            .start_file("meta/preserved_tags.json", Self::zip_options())?;
        self.zip.write_all(&serde_json::to_vec_pretty(meta)?)?;
        Ok(())
    }

    /// Flush and finish the ZIP archive without persisting to destination yet.
    pub fn finish(self) -> Result<NamedTempFile> {
        ensure!(
            self.has_manifest,
            "Cannot finalize container without moxzk.json manifest"
        );
        self.zip.finish()?;
        self.temp.as_file().sync_all()?;
        Ok(self.temp)
    }

    /// Atomically persist to a new file without overwriting an existing destination.
    pub fn persist_noclobber(self, destination: &Path) -> Result<()> {
        ensure!(
            !destination.exists(),
            "Refusing to overwrite existing destination: {:?}",
            destination
        );
        let temp = self.finish()?;
        temp.persist_noclobber(destination)
            .map_err(|e| e.error)
            .with_context(|| format!("Failed to atomically persist to {:?}", destination))?;
        Ok(())
    }

    /// Atomically persist to destination, safely replacing existing destination with optional backup.
    pub fn persist_replace(self, destination: &Path, backup_legacy: bool) -> Result<()> {
        let temp = self.finish()?;
        if destination.exists() {
            if destination.metadata()?.permissions().readonly() {
                return Err(std::io::Error::new(
                    std::io::ErrorKind::PermissionDenied,
                    "Destination is read-only",
                ))
                .with_context(|| format!("Cannot atomically replace {:?}", destination));
            }
            if backup_legacy {
                let ext = destination
                    .extension()
                    .and_then(|s| s.to_str())
                    .unwrap_or("mxpr");
                let bak = destination.with_extension(format!("{}.bak", ext));
                let mut backup =
                    NamedTempFile::new_in(destination.parent().unwrap_or_else(|| Path::new(".")))?;
                std::io::copy(&mut File::open(destination)?, &mut backup)?;
                backup.as_file().sync_all()?;
                backup
                    .persist_noclobber(&bak)
                    .map_err(|error| error.error)
                    .with_context(|| format!("Cannot create legacy backup {:?}", bak))?;
            }
            // tempfile uses MoveFileExW(REPLACE_EXISTING) on Windows, without a rename gap.
            persist_replace_atomic(temp, destination)
                .with_context(|| format!("Cannot atomically replace {:?}", destination))?;
        } else {
            temp.persist_noclobber(destination)
                .map_err(|e| e.error)
                .with_context(|| format!("Failed to persist to {:?}", destination))?;
        }

        Ok(())
    }
}
