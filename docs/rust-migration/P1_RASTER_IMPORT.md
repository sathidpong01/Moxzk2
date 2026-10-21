# Native raster project creation

Storage owns the FORMAT2 transaction and no-clobber publication. The Qt caller
owns decoding on its main thread. The reviewed API is
`moxzk_storage_spike::create_project_from_rasters(destination: &Path,
sources: &[PathBuf], source_language: &str, target_language: &str,
validate: impl FnMut(&[u8]) -> anyhow::Result<(u32, u32)>) -> Result<()>`.
The callback must perform full native decoding with a bounded allocation before
returning dimensions; the editor uses its existing `page::decode_background`
(Rust image PNG/WebP and native Qt JPEG). Storage has no Qt dependency or new crate.

Inputs retain caller order and their exact encoded bytes. Page identities are
`imported/000000/<Unicode basename>` and remain stable across saves; duplicate
basenames and repeated selections stay separate pages. Catalog IDs map each
page's original/current/history references to content-addressed image blobs.
No external source path is needed to reopen the project. The current history
index starts at zero, and patches, brush strokes, blocks and editable text start
empty. Canonical source/target languages are supplied explicitly (the native
editor's initial workflow uses Auto/Thai), preserving the existing page-state
schema. Viewer text state includes `text_items_state: []` for the native compositor.
Python's existing loader still creates lazy history/image entries.

Limits: 1–512 pages, 128 MiB per encoded image, 2 GiB total encoded input, maximum
32768 pixels on either axis, and 256 MiB RGBA decoded pixels (64 Mi pixels).
Only PNG/JPEG/WebP signatures are accepted. Every source is read and validated
once into a per-page buffer, then stored; buffers are not accumulated by chapter.
All pages commit into a temporary SQLite database in the destination directory.
It closes, reopens with the existing native hash/reference validation, flushes,
and publishes with `persist_noclobber`. A malformed later source, failed decoder,
or existing destination leaves no published project and preserves every input.
The same publication limitation as save-copy applies: forced process termination
can leave an unpublished temporary file. This API creates a project; appending
pages to an already edited project is a separate document command.

The development-only [oracle](tools/verify_native_import.py) generates four small
ordered PNG/JPEG/WebP pages including duplicate Unicode basenames, calls the native
Qt CLI `--import NEW_PROJECT Auto Thai INPUT...`, checks exact blobs/schema/history,
opens/saves through Python `ProjectSession`, and compares all native compositor
pixels with the original Python image decoder. It also checks existing destination,
malformed second JPEG, unsupported GIF and unchanged source hashes. Python is an
oracle here and is not used by the native import path.

Validation status will be recorded after the native CLI is rebuilt and the oracle runs.
