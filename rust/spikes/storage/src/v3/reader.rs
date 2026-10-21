//! Moxzk Project v3 container reader.
//! Provides lazy, on-demand streaming of pages and content-addressed blobs from a v3 ZIP package.

use super::schema::{
    PageCleanLayer, PageRecord, PageTextLayer, PreservedLegacyMetadata, ProjectManifest,
};
use anyhow::{Context, Result, ensure};
use sha2::{Digest, Sha256};
use std::{fs::File, io::Read, path::Path};
use zip::ZipArchive;

/// Lazy reader for v3 `.mxpr` container packages.
pub struct V3Reader {
    archive: ZipArchive<File>,
    manifest: ProjectManifest,
}

impl V3Reader {
    /// Open and validate a v3 container package.
    pub fn open(path: &Path) -> Result<Self> {
        let file =
            File::open(path).with_context(|| format!("Cannot open v3 project at {:?}", path))?;
        let mut archive = ZipArchive::new(file)?;

        let mut manifest_entry = archive
            .by_name("moxzk.json")
            .context("Container missing top-level moxzk.json manifest")?;
        let mut manifest_bytes = Vec::new();
        manifest_entry.read_to_end(&mut manifest_bytes)?;
        drop(manifest_entry);

        let manifest: ProjectManifest =
            serde_json::from_slice(&manifest_bytes).context("Failed to deserialize moxzk.json")?;

        ensure!(
            manifest.format_version.starts_with("3."),
            "Unsupported format version: {}",
            manifest.format_version
        );

        Ok(Self { archive, manifest })
    }

    /// Access project manifest.
    pub fn manifest(&self) -> &ProjectManifest {
        &self.manifest
    }

    /// Ordered list of page IDs.
    pub fn page_ids(&self) -> &[String] {
        &self.manifest.page_order
    }

    /// Number of pages in the project.
    pub fn page_count(&self) -> usize {
        self.manifest.page_order.len()
    }

    /// Read metadata for one page by ID.
    pub fn read_page_record(&mut self, page_id: &str) -> Result<PageRecord> {
        let entry_name = format!("pages/{}.json", page_id);
        let mut entry = self
            .archive
            .by_name(&entry_name)
            .with_context(|| format!("Page record {} not found", entry_name))?;
        let mut bytes = Vec::new();
        entry.read_to_end(&mut bytes)?;
        let record: PageRecord = serde_json::from_slice(&bytes)?;
        Ok(record)
    }

    /// Read text and typography layer for one page by ID.
    pub fn read_text_layer(&mut self, page_id: &str) -> Result<PageTextLayer> {
        let entry_name = format!("pages/{}_text.json", page_id);
        let mut entry = match self.archive.by_name(&entry_name) {
            Ok(e) => e,
            Err(zip::result::ZipError::FileNotFound) => {
                // If text layer file is missing, return empty text layer
                return Ok(PageTextLayer {
                    version: "3.0".to_string(),
                    text_blocks: Vec::new(),
                    extra: Default::default(),
                });
            }
            Err(error) => return Err(error.into()),
        };
        let mut bytes = Vec::new();
        entry.read_to_end(&mut bytes)?;
        let layer: PageTextLayer = serde_json::from_slice(&bytes)?;
        Ok(layer)
    }

    /// Read clean/inpainting layer for one page by ID.
    pub fn read_clean_layer(&mut self, page_id: &str) -> Result<PageCleanLayer> {
        let entry_name = format!("pages/{}_clean.json", page_id);
        let mut entry = match self.archive.by_name(&entry_name) {
            Ok(e) => e,
            Err(zip::result::ZipError::FileNotFound) => {
                // If clean layer file is missing, return empty clean layer
                return Ok(PageCleanLayer {
                    version: "3.0".to_string(),
                    patches: Vec::new(),
                    extra: Default::default(),
                });
            }
            Err(error) => return Err(error.into()),
        };
        let mut bytes = Vec::new();
        entry.read_to_end(&mut bytes)?;
        let layer: PageCleanLayer = serde_json::from_slice(&bytes)?;
        Ok(layer)
    }

    /// Read raw content-addressed asset blob by SHA-256 hash.
    pub fn read_blob(&mut self, hash: &str) -> Result<Vec<u8>> {
        let entry_name = format!("blobs/{}", hash);
        let mut entry = self
            .archive
            .by_name(&entry_name)
            .with_context(|| format!("Blob {} not found in archive", hash))?;
        let mut bytes = Vec::new();
        entry.read_to_end(&mut bytes)?;
        let calculated = format!("{:x}", Sha256::digest(&bytes));
        ensure!(
            calculated == hash,
            "Blob data corruption: expected hash {}, got {}",
            hash,
            calculated
        );
        Ok(bytes)
    }

    /// Read preserved legacy/unknown tags if present.
    pub fn read_preserved_metadata(&mut self) -> Result<Option<PreservedLegacyMetadata>> {
        let mut entry = match self.archive.by_name("meta/preserved_tags.json") {
            Ok(e) => e,
            Err(zip::result::ZipError::FileNotFound) => return Ok(None),
            Err(error) => return Err(error.into()),
        };
        let mut bytes = Vec::new();
        entry.read_to_end(&mut bytes)?;
        let meta: PreservedLegacyMetadata = serde_json::from_slice(&bytes)?;
        Ok(Some(meta))
    }
}
