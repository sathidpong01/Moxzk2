use anyhow::{Context, Result};
use moxzk_storage_spike::{
    Project, ProjectFormatVersion, V3PackageWriter, V3Reader, detect_project_version,
    v3::{PageCleanLayer, PageDimensions, PageRecord, PageTextLayer, ProjectManifest, TextBlockV3},
};
use sha2::{Digest, Sha256};
use std::{collections::BTreeMap, path::Path};

fn first_value_difference(expected: &rmpv::Value, actual: &rmpv::Value, path: &str) -> String {
    if let (Some(expected), Some(actual)) = (expected.as_map(), actual.as_map()) {
        for (key, value) in expected {
            let key_path = format!("{path}[{key:?}]");
            let Some((_, other)) = actual.iter().find(|(other_key, _)| other_key == key) else {
                return format!("{key_path}: missing key");
            };
            if value != other {
                return first_value_difference(value, other, &key_path);
            }
        }
        if expected.len() != actual.len() {
            let added = actual
                .iter()
                .find(|(key, _)| !expected.iter().any(|(original, _)| original == key));
            return format!(
                "{path}: map length {} -> {}, added key {:?}",
                expected.len(),
                actual.len(),
                added.map(|(key, _)| key)
            );
        }
        return format!("{path}: map entry order changed");
    }
    if let (Some(expected), Some(actual)) = (expected.as_array(), actual.as_array()) {
        for (index, (value, other)) in expected.iter().zip(actual).enumerate() {
            if value != other {
                return first_value_difference(value, other, &format!("{path}[{index}]"));
            }
        }
        return format!(
            "{path}: array length {} -> {}",
            expected.len(),
            actual.len()
        );
    }
    let describe = |value: &rmpv::Value| match value {
        rmpv::Value::Binary(bytes) => format!("Binary({} bytes)", bytes.len()),
        rmpv::Value::Ext(kind, bytes) => format!("Ext({kind}, {} bytes)", bytes.len()),
        rmpv::Value::Map(entries) => format!("Map({} entries)", entries.len()),
        rmpv::Value::Array(entries) => format!("Array({} entries)", entries.len()),
        _ => format!("{value:?}").chars().take(160).collect(),
    };
    format!("{path}: {} -> {}", describe(expected), describe(actual))
}

#[test]
fn test_value_difference_reports_nested_type_and_map_order() {
    use rmpv::Value;
    let expected = Value::Map(vec![("a".into(), Value::Array(vec![1.into()]))]);
    let actual = Value::Map(vec![("a".into(), Value::Array(vec!["1".into()]))]);
    let difference = first_value_difference(&expected, &actual, "root");
    assert!(difference.contains("[0]"));
    assert!(difference.contains("Integer"));
    assert!(difference.contains("String"));

    let expected = Value::Map(vec![("a".into(), 1.into()), ("b".into(), 2.into())]);
    let actual = Value::Map(vec![("b".into(), 2.into()), ("a".into(), 1.into())]);
    assert_eq!(
        first_value_difference(&expected, &actual, "root"),
        "root: map entry order changed"
    );
}

#[test]
fn test_v3_package_writer_and_reader_roundtrip() -> Result<()> {
    let dir = tempfile::tempdir()?;
    let v3_path = dir.path().join("test_manual.mxpr");

    let mut writer = V3PackageWriter::new(&v3_path)?;

    let manifest = ProjectManifest {
        format_version: "3.0".to_string(),
        generator: "Moxzk Unit Test".to_string(),
        created_at: "2026-10-18T00:00:00Z".to_string(),
        modified_at: "2026-10-18T00:00:00Z".to_string(),
        project_title: "Synthetic Unit Test".to_string(),
        page_order: vec!["page_0000".to_string()],
        languages: Default::default(),
        translation_context: Default::default(),
        extra: BTreeMap::new(),
    };
    writer.write_manifest(&manifest)?;

    let test_blob = b"synthetic png blob data 12345";
    let blob_hash = format!("{:x}", Sha256::digest(test_blob));
    writer.write_blob(&blob_hash, test_blob)?;

    let page_record = PageRecord {
        page_id: "page_0000".to_string(),
        ordinal: 0,
        original_file_name: "test.png".to_string(),
        dimensions: PageDimensions {
            width: 1200,
            height: 1800,
        },
        source_image_blob: blob_hash.clone(),
        languages: None,
        extra: BTreeMap::new(),
    };

    let text_layer = PageTextLayer {
        version: "3.0".to_string(),
        text_blocks: vec![TextBlockV3 {
            id: "block_001".to_string(),
            z_order: 0,
            bounds: [10.0, 20.0, 100.0, 50.0],
            bubble_bounds: None,
            source_text: "こんにちは".to_string(),
            translation: "สวัสดี".to_string(),
            rendered_html: None,
            style: Default::default(),
            outlines: Vec::new(),
            extra: BTreeMap::new(),
        }],
        extra: BTreeMap::new(),
    };

    let clean_layer = PageCleanLayer {
        version: "3.0".to_string(),
        patches: Vec::new(),
        extra: BTreeMap::new(),
    };

    writer.write_page(&page_record, &text_layer, &clean_layer)?;
    writer.persist_noclobber(&v3_path)?;

    // Sniffer verification
    let info = detect_project_version(&v3_path)?;
    assert_eq!(info.version, ProjectFormatVersion::V3RustNative);
    assert_eq!(info.container, "ZIP");
    assert_eq!(info.schema_version, "3.0");
    assert!(!info.is_legacy);
    assert_eq!(info.page_count, Some(1));
    assert!(!info.requires_migration);

    // Reader verification
    let mut reader = V3Reader::open(&v3_path)?;
    assert_eq!(reader.manifest().project_title, "Synthetic Unit Test");
    assert_eq!(reader.page_count(), 1);
    assert_eq!(reader.page_ids(), &["page_0000".to_string()]);

    let read_page = reader.read_page_record("page_0000")?;
    assert_eq!(read_page.dimensions.width, 1200);
    assert_eq!(read_page.dimensions.height, 1800);
    assert_eq!(read_page.source_image_blob, blob_hash);

    let read_text = reader.read_text_layer("page_0000")?;
    assert_eq!(read_text.text_blocks.len(), 1);
    assert_eq!(read_text.text_blocks[0].source_text, "こんにちは");
    assert_eq!(read_text.text_blocks[0].translation, "สวัสดี");

    let read_blob_bytes = reader.read_blob(&blob_hash)?;
    assert_eq!(read_blob_bytes, test_blob);

    Ok(())
}

#[test]
fn test_owner_33_page_conversion_to_v3_roundtrip() -> Result<()> {
    let owner_path = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("../../../image tester/Kiwi bubble tea.mxpr")
        .canonicalize()
        .context("Required owner fixture image tester/Kiwi bubble tea.mxpr is unavailable")?;

    let initial_owner_bytes = std::fs::read(&owner_path)?;
    let initial_owner_hash = format!("{:x}", Sha256::digest(&initial_owner_bytes));

    let project = Project::open(&owner_path)?;
    let inspection = project.inspect()?;
    assert_eq!(inspection.pages, 33);

    let dir = tempfile::tempdir()?;
    let v3_path = dir.path().join("converted_v3.mxpr");

    // Convert and save as v3
    project.save_copy_v3(&v3_path, &[], false)?;

    // Check sniffer on converted v3
    let info = detect_project_version(&v3_path)?;
    assert_eq!(info.version, ProjectFormatVersion::V3RustNative);
    assert_eq!(info.container, "ZIP");
    assert_eq!(info.schema_version, "3.0");
    assert!(!info.is_legacy);
    assert_eq!(info.page_count, Some(33));
    assert!(!info.requires_migration);

    // Read back converted v3
    let mut reader = V3Reader::open(&v3_path)?;
    assert_eq!(reader.page_count(), 33);
    assert_eq!(reader.page_ids().len(), 33);

    // Spot-check first and last pages
    let page_0 = reader.read_page_record("page_0000")?;
    assert_eq!(page_0.ordinal, 0);
    assert!(!page_0.source_image_blob.is_empty());
    let page_0_blob = reader.read_blob(&page_0.source_image_blob)?;
    assert!(!page_0_blob.is_empty());

    let page_32 = reader.read_page_record("page_0032")?;
    assert_eq!(page_32.ordinal, 32);
    assert!(!page_32.source_image_blob.is_empty());

    // Check total text blocks match inspection
    let mut total_blocks = 0;
    for page_id in reader.page_ids().to_vec() {
        let text_layer = reader.read_text_layer(&page_id)?;
        total_blocks += text_layer.text_blocks.len();
    }
    assert_eq!(total_blocks, inspection.blocks);

    // Total patches
    let mut total_patches = 0;
    for page_id in reader.page_ids().to_vec() {
        let clean_layer = reader.read_clean_layer(&page_id)?;
        total_patches += clean_layer.patches.len();
    }
    assert_eq!(total_patches, inspection.patches);

    // Open converted v3 with Universal Project::open loader
    let reopened_project = Project::open(&v3_path)?;
    let reopened_inspect = reopened_project.inspect()?;
    assert_eq!(reopened_inspect.pages, 33);
    assert_eq!(reopened_inspect.blocks, inspection.blocks);
    assert_eq!(reopened_inspect.patches, inspection.patches);

    // Verify original owner file hash remains completely untouched
    let final_owner_bytes = std::fs::read(&owner_path)?;
    let final_owner_hash = format!("{:x}", Sha256::digest(&final_owner_bytes));
    assert_eq!(initial_owner_hash, final_owner_hash);

    Ok(())
}

#[test]
fn test_owner_conversion_preserves_future_table_asset_and_page_rows() -> Result<()> {
    let owner_path = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("../../../image tester/Kiwi bubble tea.mxpr")
        .canonicalize()
        .context("Required owner fixture image tester/Kiwi bubble tea.mxpr is unavailable")?;
    let owner_hash = Sha256::digest(std::fs::read(&owner_path)?);
    let dir = tempfile::tempdir()?;
    let source = dir.path().join("owner_with_future_asset.mxpr");
    std::fs::copy(&owner_path, &source)?;

    let asset = b"future history asset absent from current page references";
    let hash = format!("{:x}", Sha256::digest(asset));
    let connection = rusqlite::Connection::open(&source)?;
    connection.execute(
        "INSERT INTO blobs(hash, kind, ext, size, data) VALUES(?1, 'history', 'bin', ?2, ?3)",
        rusqlite::params![hash, asset.len() as i64, asset.as_slice()],
    )?;
    connection.execute_batch("CREATE TABLE future_asset_reference(hash TEXT NOT NULL);")?;
    connection.execute(
        "INSERT INTO future_asset_reference(hash) VALUES(?1)",
        [&hash],
    )?;
    drop(connection);

    let project = Project::open(&source)?;
    assert_eq!(project.inspect()?.pages, 33);
    let destination = dir.path().join("future_asset_v3.mxpr");
    project.save_copy_v3(&destination, &[], false)?;
    let mut reader = V3Reader::open(&destination)?;
    assert_eq!(reader.read_blob(&hash)?, asset);
    let metadata = reader
        .read_preserved_metadata()?
        .context("Converted project must preserve the future asset table")?;
    let table = metadata
        .preserved_tables
        .iter()
        .find(|table| table.name == "future_asset_reference")
        .context("Missing future_asset_reference table")?;
    assert_eq!(table.rows.len(), 1);
    assert_eq!(table.rows[0][0].value.as_deref(), Some(hash.as_str()));

    let reopened = Project::open(&destination)?;
    assert!(
        reopened.manifest() == project.manifest(),
        "{}",
        first_value_difference(project.manifest(), reopened.manifest(), "manifest")
    );
    for index in 0..33 {
        let original = project.page(index)?.row;
        let restored = reopened.page(index)?.row;
        assert!(
            restored == original,
            "{}",
            first_value_difference(&original, &restored, &format!("page[{index}]"))
        );
    }
    assert_eq!(Sha256::digest(std::fs::read(&owner_path)?), owner_hash);
    Ok(())
}

#[test]
fn test_v3_replace_preserves_foreign_swap_file() -> Result<()> {
    let dir = tempfile::tempdir()?;
    let destination = dir.path().join("project.mxpr");
    let foreign_swap = destination.with_extension("mxpr.swap_old");
    let old_bytes = b"existing destination";
    let sentinel = b"foreign file must survive project replacement";
    std::fs::write(&destination, old_bytes)?;
    std::fs::write(&foreign_swap, sentinel)?;

    let mut writer = V3PackageWriter::new(&destination)?;
    let manifest = ProjectManifest {
        format_version: "3.0".to_string(),
        generator: "Moxzk Unit Test".to_string(),
        created_at: "2026-10-19T00:00:00Z".to_string(),
        modified_at: "2026-10-19T00:00:00Z".to_string(),
        project_title: "Replacement".to_string(),
        page_order: Vec::new(),
        languages: Default::default(),
        translation_context: Default::default(),
        extra: BTreeMap::new(),
    };
    writer.write_manifest(&manifest)?;
    assert_eq!(std::fs::read(&destination)?, old_bytes);
    writer.persist_replace(&destination, false)?;

    assert_eq!(std::fs::read(&foreign_swap)?, sentinel);
    assert_eq!(V3Reader::open(&destination)?.manifest(), &manifest);
    Ok(())
}

#[test]
fn test_owner_in_place_migration_preserves_legacy_backup() -> Result<()> {
    let owner_path = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("../../../image tester/Kiwi bubble tea.mxpr")
        .canonicalize()
        .context("Required owner fixture image tester/Kiwi bubble tea.mxpr is unavailable")?;
    let owner_hash = Sha256::digest(std::fs::read(&owner_path)?);
    let dir = tempfile::tempdir()?;
    let destination = dir.path().join("owner_migration.mxpr");
    std::fs::copy(&owner_path, &destination)?;
    let project = Project::open(&destination)?;
    assert_eq!(project.inspect()?.pages, 33);

    project.save_copy_v3(&destination, &[], true)?;

    let backup = destination.with_extension("mxpr.bak");
    assert_eq!(Sha256::digest(std::fs::read(&backup)?), owner_hash);
    assert_eq!(
        detect_project_version(&destination)?.version,
        ProjectFormatVersion::V3RustNative
    );
    assert_eq!(Project::open(&destination)?.inspect()?.pages, 33);
    assert_eq!(Sha256::digest(std::fs::read(&owner_path)?), owner_hash);
    Ok(())
}
