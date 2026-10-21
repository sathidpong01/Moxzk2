use anyhow::{Context, Result};
use moxzk_storage_spike::{
    Project, V3PackageWriter, V3Reader,
    v3::{PageCleanLayer, PageRecord, PageTextLayer, ProjectManifest},
};
use serde_json::json;
use sha2::{Digest, Sha256};

#[test]
fn native_v3_future_metadata_survives_project_save_and_reopen() -> Result<()> {
    let dir = tempfile::tempdir()?;
    let source = dir.path().join("native.mxpr");
    // A complete one-pixel RGBA PNG keeps the fixture valid for image consumers too.
    let png: &[u8] = &[
        0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0x00, 0x00, 0x00, 0x0d, 0x49, 0x48, 0x44,
        0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1f,
        0x15, 0xc4, 0x89, 0x00, 0x00, 0x00, 0x0d, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9c, 0x63, 0x60,
        0x60, 0x60, 0x60, 0x00, 0x00, 0x00, 0x05, 0x00, 0x01, 0xa5, 0xf6, 0x45, 0x40, 0x00, 0x00,
        0x00, 0x00, 0x49, 0x45, 0x4e, 0x44, 0xae, 0x42, 0x60, 0x82,
    ];
    let hash = format!("{:x}", Sha256::digest(png));
    let future = json!({"nested": [null, true, 17, "ภาษาไทย"], "version": 4,
        "marker_shaped_json": {"type": "binary", "data": [0, 255], "future_note": "keep"}});
    let manifest: ProjectManifest = serde_json::from_value(json!({
        "format_version": "3.0",
        "created_at": "2026-10-19T00:00:00Z",
        "modified_at": "2026-10-19T00:00:00Z",
        "page_order": ["page_0000"],
        "languages": {"default_source": "ja", "default_target": "th"},
        "translation_context": {"future_context": future},
        "future_manifest": future
    }))?;
    let record: PageRecord = serde_json::from_value(json!({
        "page_id": "page_0000", "ordinal": 0, "original_file_name": "pixel.png",
        "dimensions": {"width": 1, "height": 1}, "source_image_blob": hash,
        "future_page": future
    }))?;
    let text: PageTextLayer = serde_json::from_value(json!({
        "version": "3.0", "future_text_layer": future,
        "text_blocks": [{
            "id": "block_001", "z_order": 17, "bounds": [0, 0, 1, 1],
            "source_text": "source text", "translation": "แก้ไขเอง",
            "future_block": future, "style": {"future_style": future},
            "outlines": [{"type": "selection", "start": 0, "end": 1,
                "color": "#ffffff", "width": 1.0, "future_outline": future}]
        }]
    }))?;
    let clean: PageCleanLayer = serde_json::from_value(json!({
        "version": "3.0", "future_clean_layer": future,
        "patches": [{"id": "future_patch_identity", "bounds": [0, 0, 1, 1],
            "png_blob_hash": hash, "future_patch": future}]
    }))?;
    let mut writer = V3PackageWriter::new(&source)?;
    writer.write_manifest(&manifest)?;
    writer.write_page(&record, &text, &clean)?;
    writer.write_blob(&hash, png)?;
    writer.persist_noclobber(&source)?;

    let mut current = source;
    for generation in 1..=2 {
        let destination = dir.path().join(format!("generation_{generation}.mxpr"));
        let project = Project::open(&current)?;
        let page = project.page(0)?;
        let viewer_text = ["image_state", "viewer_state", "text_items_state"]
            .iter()
            .try_fold(&page.row, |value, key| {
                value
                    .as_map()?
                    .iter()
                    .find(|(k, _)| k.as_str() == Some(*key))
                    .map(|(_, v)| v)
            })
            .and_then(|items| items.as_array())
            .and_then(|items| items.first())
            .and_then(|item| item.as_map())
            .and_then(|fields| fields.iter().find(|(k, _)| k.as_str() == Some("text")))
            .and_then(|(_, value)| value.as_str())
            .context("Native manual translation must appear in viewer text")?;
        assert_eq!(viewer_text, "แก้ไขเอง");
        project.save_copy_v3(&destination, &[], false)?;
        let mut reader = V3Reader::open(&destination)?;
        let actual_manifest = reader.manifest().clone();
        let actual_page = reader.read_page_record("page_0000")?;
        let actual_text = reader.read_text_layer("page_0000")?;
        let actual_clean = reader.read_clean_layer("page_0000")?;
        // Compare all bags together so a failure identifies every dropped extension level.
        let actual = json!({
            "manifest": actual_manifest.extra.get("future_manifest"),
            "context": actual_manifest.translation_context.extra.get("future_context"),
            "page": actual_page.extra.get("future_page"),
            "text_layer": actual_text.extra.get("future_text_layer"),
            "block": actual_text.text_blocks[0].extra.get("future_block"),
            "style": actual_text.text_blocks[0].style.extra.get("future_style"),
            "outline": actual_text.text_blocks[0].outlines.first()
                .and_then(|outline| outline.extra.get("future_outline")),
            "clean_layer": actual_clean.extra.get("future_clean_layer"),
            "patch": actual_clean.patches[0].extra.get("future_patch")
        });
        let expected = json!({
            "manifest": future, "context": future, "page": future,
            "text_layer": future, "block": future, "style": future,
            "outline": future, "clean_layer": future, "patch": future
        });
        assert_eq!(actual, expected, "native-v3 save generation {generation}");
        assert_eq!(actual_text.text_blocks[0].translation, "แก้ไขเอง");
        assert_eq!(actual_text.text_blocks[0].z_order, 17);
        assert_eq!(
            actual_text.text_blocks[0].outlines,
            text.text_blocks[0].outlines
        );
        assert_eq!(actual_clean.patches[0].id, "future_patch_identity");
        for public_json in [
            serde_json::to_string(&actual_manifest)?,
            serde_json::to_string(&actual_page)?,
            serde_json::to_string(&actual_text)?,
            serde_json::to_string(&actual_clean)?,
        ] {
            assert!(!public_json.contains("_moxzk_v3_json"));
        }
        assert_eq!(reader.read_blob(&hash)?, png);
        current = destination;
    }
    Ok(())
}
