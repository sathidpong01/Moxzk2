# Native mxpr storage experiment

This library and CLI read current SQLite, interim SQLite and legacy ZIP mxpr files
without importing Python, Qt or NumPy. Neutral MessagePack tags remain plain data,
including unknown fields and binary/extension values. The crate exposes `Project`,
`PageSnapshot`, `manifest`, `page`, `page_image`, `blob_bytes`, `inspect` and `save_copy` for
editor prototypes. Images are read on demand, not reconstructed at project open.

The final scope is [USAGE_SCOPE.md](../../../docs/rust-migration/USAGE_SCOPE.md).
This prototype does not render text/images or convert old Webtoon coordinates.
See [observed evidence](../../../docs/rust-migration/P0_STORAGE.md).

## Build/check

Use a working Windows Rust/C linker toolchain. SQLite is compiled into the binary
through rusqlite's `bundled` feature; there is no separate SQLite DLL or downloaded
runtime. Cargo.lock pins dependencies. Rust 1.99 GNU was tested on this host.

```powershell
cargo fmt --manifest-path rust/spikes/storage/Cargo.toml --check
cargo test --manifest-path rust/spikes/storage/Cargo.toml --locked
cargo clippy --manifest-path rust/spikes/storage/Cargo.toml --all-targets --all-features --locked -- -D warnings
cargo build --manifest-path rust/spikes/storage/Cargo.toml --release --locked
```

## Native commands

```powershell
rust/spikes/storage/target/release/moxzk-storage-spike.exe inspect "image tester/Kiwi bubble tea.mxpr"
rust/spikes/storage/target/release/moxzk-storage-spike.exe copy "image tester/Kiwi bubble tea.mxpr" "build/new-copy.mxpr"
rust/spikes/storage/target/release/moxzk-storage-spike.exe patch-page "build/new-copy.mxpr" "build/edited-copy.mxpr" 0 "build/patch.json"
```

Patch JSON replaces an existing neutral field by an array of map keys and array
indices, using a zero-based page ordinal. Example development patch:

```json
{"path":["image_state","blk_list",0,"data","translation"],"value":"การแก้ไขทดสอบ"}
```

This is a developer codec probe. It does not implement the editor's corresponding
rendered-text update, ownership, undo or dirty revision policy. The future editor
must construct a complete coherent `PageSnapshot` before calling storage.

Current SQLite saves use the native SQLite backup API to preserve unknown schema,
tables, metadata and blobs, followed by a transaction updating only the selected
page. Unchanged rows remain byte-identical. Interim/ZIP inputs convert into the
current schema while retaining their original state. ZIP entry payloads, including
unknown entries, remain in `legacy_archive_entries`; nothing extracts to a source
path. Conversion retains orphan page rows as well as displayed pages.

Saves target a new filename only. A temporary database in that same directory is
committed, closed, reopened, integrity-checked and flushed before publishing with
no-clobber rename. Existing projects and outputs are never overwritten. This is
the safe save-copy step from the plan; normal editor save/recovery/cancel needs its
own lifecycle integration. Forced termination can leave a temporary file; it must
not be interpreted as a successful project save.

The reader rejects corrupt SQLite, missing referenced assets, SHA/size mismatches,
future format versions, malformed/trailing/deep MessagePack, duplicate map/page
keys and unsafe ZIP paths. Record size is limited to 64 MiB, requested asset size
to 256 MiB, ZIP entries to 100,000 and ZIP uncompressed payloads to 2 GiB. These
limits are deliberate prototype limits and do not imply a whole-process RAM bound.

## Original implementation oracle

```powershell
.venv/Scripts/python.exe -m pytest tests/test_native_storage.py -q
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_storage.py `
  --binary rust/spikes/storage/target/release/moxzk-storage-spike.exe `
  --project "image tester/Kiwi bubble tea.mxpr" `
  --project "audit/midnight_results/previous_draft_review/reviewed.mxpr" `
  --project "audit/midnight_results/all_drafts_review/reviewed.mxpr" `
  --output-directory "build/new-storage-proof"
```

The oracle uses Python only during development. It stores copies under ignored
`build/`, validates all native tables/records, runs targeted edits, verifies source
checksums, reopens/saves through the original Python `ProjectSession`, and reopens
that save through Rust. No GUI or provider requests are made. Real page text never
appears in its report. Native pytest integrations skip if the release binary has
not been built; the recorded run had no skips.

The same library now creates new ordered PNG/JPEG/WebP FORMAT2 projects through
`create_project_from_rasters`, with caller-owned native decoder validation,
bounded inputs, exact retained originals and atomic no-overwrite publication.
See [native import proof](../../../docs/rust-migration/P2_NATIVE_IMPORT.md).
