use moxzk_storage_spike as storage;

use anyhow::{Context, Result, bail, ensure};
use std::{env, path::Path};

fn main() -> Result<()> {
    let args: Vec<_> = env::args_os().skip(1).collect();
    ensure!(
        args.len() >= 2,
        "Usage: moxzk-storage-spike inspect SOURCE | inspect-format SOURCE | copy SOURCE NEW_DEST | convert-v3 SOURCE NEW_DEST | patch-page SOURCE NEW_DEST PAGE_INDEX PATCH_JSON"
    );
    if let Some("inspect-format") = args[0].to_str() {
        ensure!(args.len() == 2, "Usage: inspect-format SOURCE");
        let info = storage::detect_project_version(Path::new(&args[1]))?;
        println!("{}", serde_json::to_string_pretty(&info)?);
        return Ok(());
    }

    let source = storage::Project::open(Path::new(&args[1]))?;
    match args[0].to_str() {
        Some("inspect") if args.len() == 2 => {
            println!("{}", serde_json::to_string_pretty(&source.inspect()?)?)
        }
        Some("copy") if args.len() == 3 => source.save_copy(Path::new(&args[2]), None)?,
        Some("convert-v3") if args.len() == 3 => {
            source.save_copy_v3(Path::new(&args[2]), &[], false)?
        }
        Some("patch-page") if args.len() == 5 => {
            let index: usize = args[3]
                .to_str()
                .context("Non-Unicode page index")?
                .parse()?;
            ensure!(
                std::fs::metadata(&args[4])?.len() <= 1024 * 1024,
                "Patch exceeds 1 MiB"
            );
            let payload = std::fs::read(&args[4])?;
            ensure!(payload.len() <= 1024 * 1024, "Patch exceeds 1 MiB");
            let patch: storage::Patch = serde_json::from_slice(&payload)?;
            let mut page = source.page(index)?;
            storage::apply_patch(&mut page.row, &patch)?;
            source.save_copy(Path::new(&args[2]), Some(&page))?;
        }
        _ => bail!("Unknown command or wrong argument count"),
    }
    Ok(())
}
