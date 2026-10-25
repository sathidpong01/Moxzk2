# Python main integration and Rust cleanup — 25 October 2026

The owner requested merging the completed Python work into main and removing Rust. The Python branch was committed as `ac0e3cc1` and merged into local main with a fast-forward, including the 16 preceding Python commits. The integration full suite passed: **582 tests, 81 subtests, 25 warnings**, exit 0 in 399.47 seconds. Logs: `build/text-save-implementation-2026-10-25/pytest-main-integration.log` and `pytest-main-integration-exit.json`.

## Local cleanup status

There are no Rust sources, Cargo manifests or native migration executables in the active application source/build inventory. Python/PySide remains the runtime; the v2 project format and Python environment are retained. AGENTS.md and README now describe the Rust migration as ended. Older reports describe their historical state and are retained as evidence. Git history and archived source branches are retained.

The removed local Rust workspace was **D:\Project\Moxzk Rust Archive 2026-10-21**: 247,168 files totaling **79,741,824,612 logical bytes**. It contained native crate outputs, SDKs, staged runtime copies, test environments and migration evidence. The inventory found no reparse directories.

Before deleting anything, project saves and images were inspected and preserved by SHA256. Of 13,472 candidate files, duplicates resolve to an existing owner file or one retained copy. **3,759 unique files, 2,477,935,735 bytes**, were copied to `image tester/recovered project data/`. These are historical files copied unchanged, not a guarantee that every experimental native project is usable by the Python reader. Their original-to-retained mapping is in `build/rust-cleanup-2026-10-25/retained-data-manifest.json`. All **71 original owner files** present under image tester before this task retain their original hashes. Existing owner image deletions and graph cache changes were excluded from the commit.

**Archive removal is complete.** The owner ran the removal manually after the execution policy rejected the confirmed deletion. A subsequent filesystem check confirms the exact archive directory no longer exists. Retained data was verified before deletion: all 3,820 unique retained destinations had matching SHA256 hashes. D: has 131,978,780,672 free bytes at the follow-up check. This is an observed free-space level, not an exact recovery measurement: the deletion occurred between checks and Git maintenance also ran.

## AppData follow-up

The active Python runtime uses `%LOCALAPPDATA%/Moxzk`: 2,225,707,322 bytes across 50 files, consisting of models (581,247,194 bytes), CUDA runtime (1,644,018,916 bytes), and fonts (441,212 bytes). The runtime directory matches `cuda13-cudnn9-ort1.30` in the Python GPU runtime module. These files are retained; the directory is shared with the supported Python application, not an obsolete Rust cache. The installed `%LOCALAPPDATA%/Programs/Moxzk` also contains `_internal/python312.dll` and is a Python installation.

`%LOCALAPPDATA%/ComicTranslate`, two `moxzk-pytest-*` Temp directories, and `C:\Users\ZAYHIII\.rustup` contain no files. No `.cargo` directory or cargo/rustup executable on PATH was found. No matching Moxzk/Rust crash dumps or WER report names were found in the inspected LocalAppData and ProgramData locations. No user-level CARGO_HOME/RUSTUP_HOME/RUST_LOG setting was found. `HKCU\Software\Moxzk\Moxzk` is the current Python QSettings store and is retained. No files or registry settings were deleted during this follow-up; unrelated temporary directories and other applications' caches were not exhaustively inspected.

Inspection evidence is under `build/rust-cleanup-2026-10-25/`: archive-inventory.json, owner-data-before.json, retained-data-manifest.json and verification.json. Shared/system Rust tooling was not uninstalled, and Git history was not rewritten.
