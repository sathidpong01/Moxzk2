use anyhow::{Context, Result};
use image::{DynamicImage, ImageFormat};
use moxzk_storage_spike::{Project, V3Reader, create_project_from_rasters};
use rmpv::Value;
use rusqlite::Connection;
use std::{io::Cursor, path::Path};

fn set(map: &mut Value, key: &str, value: Value) -> Result<()> {
    let Value::Map(entries) = map else {
        anyhow::bail!("fixture map");
    };
    if let Some((_, previous)) = entries.iter_mut().find(|(k, _)| k.as_str() == Some(key)) {
        *previous = value;
    } else {
        entries.push((key.into(), value));
    }
    Ok(())
}

fn fixture(path: &Path, bytes: &[u8], ids: &[&str], dimensions: Option<Value>) -> Result<()> {
    let image_path = path.with_extension("png");
    std::fs::write(&image_path, bytes)?;
    create_project_from_rasters(path, &[image_path], "Auto", "Thai", |_| Ok((2, 3)))?;
    let conn = Connection::open(path)?;
    let bytes: Vec<u8> = conn.query_row("SELECT row_blob FROM page_state", [], |r| r.get(0))?;
    let mut row = rmpv::decode::read_value(&mut Cursor::new(bytes))?;
    let Value::Map(row_fields) = &mut row else {
        anyhow::bail!("row map");
    };
    let state = row_fields
        .iter_mut()
        .find(|(key, _)| key.as_str() == Some("image_state"))
        .map(|(_, value)| value)
        .context("image state")?;
    let blocks = ids
        .iter()
        .map(|id| {
            Value::Map(vec![(
                "data".into(),
                Value::Map(vec![
                    ("object_id".into(), (*id).into()),
                    ("text".into(), "original source".into()),
                    ("translation".into(), "แก้ไขเอง".into()),
                ]),
            )])
        })
        .collect();
    set(state, "blk_list", Value::Array(blocks))?;
    if let Some(dimensions) = dimensions {
        set(state, "dimensions", dimensions)?;
    }
    let mut bytes = Vec::new();
    rmpv::encode::write_value(&mut bytes, &row)?;
    conn.execute("UPDATE page_state SET row_blob=?1", [bytes])?;
    Ok(())
}

fn encoded_image(format: ImageFormat) -> Result<Vec<u8>> {
    let mut bytes = Cursor::new(Vec::new());
    DynamicImage::new_rgb8(2, 3).write_to(&mut bytes, format)?;
    Ok(bytes.into_inner())
}

#[test]
fn source_dimensions_and_collision_free_ids_survive_generations_without_changing_legacy_rows()
-> Result<()> {
    for format in [ImageFormat::Png, ImageFormat::Jpeg, ImageFormat::WebP] {
        for dimensions in [
            None,
            Some(Value::Array(vec![0.into(), (-1).into()])),
            Some(Value::Array(vec![999.into(), 888.into()])),
            Some(Value::Array(vec![Value::from(u64::MAX), 3.into()])),
        ] {
            let dir = tempfile::tempdir()?;
            let source = dir.path().join("source.mxpr");
            fixture(
                &source,
                &encoded_image(format)?,
                &["", "block_001", "", "block_001_1", "explicit"],
                dimensions,
            )?;
            let original_bytes = std::fs::read(&source)?;
            let original_row = Project::open(&source)?.page(0)?.row;
            let mut current = source.clone();
            for generation in 1..=2 {
                let destination = dir.path().join(format!("v3_{generation}.mxpr"));
                Project::open(&current)?.save_copy_v3(&destination, &[], false)?;
                let mut reader = V3Reader::open(&destination)?;
                let record = reader.read_page_record("page_0000")?;
                assert_eq!((record.dimensions.width, record.dimensions.height), (2, 3));
                let text = reader.read_text_layer("page_0000")?;
                let ids: Vec<_> = text.text_blocks.iter().map(|b| b.id.as_str()).collect();
                assert_eq!(
                    ids,
                    [
                        "block_001_2",
                        "block_001",
                        "block_003",
                        "block_001_1",
                        "explicit"
                    ]
                );
                assert_eq!(Project::open(&destination)?.page(0)?.row, original_row);
                current = destination;
            }
            assert_eq!(std::fs::read(&source)?, original_bytes);
        }
    }
    Ok(())
}

#[test]
fn invalid_source_image_or_duplicate_explicit_ids_fail_without_replacing_destination() -> Result<()>
{
    let png = encoded_image(ImageFormat::Png)?;
    for (bytes, ids) in [
        (b"\x89PNG\r\n\x1a\ninvalid".as_slice(), vec!["valid"]),
        (png.as_slice(), vec!["duplicate", "duplicate"]),
    ] {
        let dir = tempfile::tempdir()?;
        let source = dir.path().join("source.mxpr");
        fixture(&source, bytes, &ids, None)?;
        let before = std::fs::read(&source)?;
        let destination = dir.path().join("existing.mxpr");
        std::fs::write(&destination, b"existing destination")?;
        assert!(
            Project::open(&source)?
                .save_copy_v3(&destination, &[], false)
                .is_err()
        );
        assert_eq!(std::fs::read(&destination)?, b"existing destination");
        assert_eq!(std::fs::read(&source)?, before);
    }
    Ok(())
}
