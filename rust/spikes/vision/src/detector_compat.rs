use anyhow::{Context, Result, ensure};
use sha2::{Digest, Sha256};
use std::{
    fs::File,
    io::{Read, Write},
    path::Path,
};
use tempfile::TempPath;

const SOURCE_LENGTH: u64 = 11_120_765;
const SOURCE_SHA256: &str = "5fe9e4f576e49d4e7e8b0e029d6d3cdc252abd4694113e1cae120e62c931ea79";
const DERIVED_SHA256: &str = "f499486cee0b4de6890104a79f12a9ea6e784de7464f86e61d0c37adebe7c56e";
const TRANSFORM_ID: &str = "rtdetr-v4-s-int8-directml-reshape-v1";
const ALLOWZERO_OFFSETS: [usize; 26] = [
    65632, 65880, 65949, 66438, 67447, 121295, 122070, 122160, 122250, 125414, 130659, 130731,
    131248, 132274, 134059, 134131, 134493, 135742, 144448, 154595, 155853, 162527, 172383, 173641,
    180237, 181280,
];

// This exact revision's 26 Reshape targets contain no zeros (batch N is positive);
// allowzero=0 preserves their semantics and avoids DirectML's unsupported allowzero=1.
pub(super) fn prepare_directml_model(model: &Path) -> Result<Option<TempPath>> {
    let file = File::open(model).context("cannot open model for DirectML compatibility check")?;
    if file.metadata()?.len() != SOURCE_LENGTH {
        return Ok(None);
    }
    let mut bytes = Vec::with_capacity(SOURCE_LENGTH as usize);
    file.take(SOURCE_LENGTH + 1).read_to_end(&mut bytes)?;
    ensure!(
        bytes.len() as u64 == SOURCE_LENGTH,
        "model changed during DirectML compatibility check"
    );
    if !patch_verified(
        &mut bytes,
        SOURCE_SHA256,
        DERIVED_SHA256,
        &ALLOWZERO_OFFSETS,
    )? {
        return Ok(None);
    }
    let mut derived = tempfile::Builder::new()
        .prefix("moxzk-detector-directml-")
        .suffix(".onnx")
        .tempfile()
        .context("cannot create temporary DirectML model")?;
    derived.write_all(&bytes)?;
    derived.flush()?;
    eprintln!(
        "MOXZK_MODEL_COMPATIBILITY {}",
        serde_json::json!({
            "transform_id": TRANSFORM_ID,
            "source_sha256": SOURCE_SHA256,
            "derived_sha256": DERIVED_SHA256,
        })
    );
    // Close the writer before ORT opens it with Windows CRT sharing rules.
    Ok(Some(derived.into_temp_path()))
}

fn patch_verified(
    bytes: &mut [u8],
    source_sha256: &str,
    derived_sha256: &str,
    offsets: &[usize],
) -> Result<bool> {
    if format!("{:x}", Sha256::digest(&*bytes)) != source_sha256 {
        return Ok(false);
    }
    for &offset in offsets {
        ensure!(
            bytes.get(offset) == Some(&1),
            "DirectML model compatibility byte guard failed at {offset}"
        );
    }
    for &offset in offsets {
        bytes[offset] = 0;
    }
    ensure!(
        format!("{:x}", Sha256::digest(bytes)) == derived_sha256,
        "DirectML model compatibility derived SHA256 mismatch"
    );
    Ok(true)
}

#[cfg(test)]
mod tests {
    use super::*;
    use tempfile::NamedTempFile;

    const SOURCE: &str = "53acef2659347568d6da9ca8632fc59d5c39c5f83df9ced36796e54bf0242a44";
    const DERIVED: &str = "c55d497c71e0d0264d50e081fbc78cbef53106caeeacc6f0f4d3c629d6858f23";

    #[test]
    fn patches_only_pinned_bytes() -> Result<()> {
        let mut bytes = [1, 7, 1];
        assert!(patch_verified(&mut bytes, SOURCE, DERIVED, &[0, 2])?);
        assert_eq!(bytes, [0, 7, 0]);
        Ok(())
    }

    #[test]
    fn leaves_unrecognized_source_unchanged() -> Result<()> {
        let mut bytes = [1, 8, 1];
        assert!(!patch_verified(&mut bytes, SOURCE, DERIVED, &[0, 2])?);
        assert_eq!(bytes, [1, 8, 1]);
        Ok(())
    }

    #[test]
    fn rejects_invalid_offsets_and_bytes_before_mutation() {
        for offsets in [&[0, 1][..], &[0, 3][..]] {
            let mut bytes = [1, 7, 1];
            assert!(patch_verified(&mut bytes, SOURCE, DERIVED, offsets).is_err());
            assert_eq!(bytes, [1, 7, 1]);
        }
    }

    #[test]
    fn rejects_incorrect_derived_hash() {
        assert!(patch_verified(&mut [1, 7, 1], SOURCE, SOURCE, &[0, 2]).is_err());
    }

    #[test]
    fn unrelated_models_are_untouched() -> Result<()> {
        let mut model = NamedTempFile::new()?;
        model.write_all(b"unrelated model")?;
        model.flush()?;
        assert!(prepare_directml_model(model.path())?.is_none());
        assert_eq!(std::fs::read(model.path())?, b"unrelated model");
        Ok(())
    }
}
