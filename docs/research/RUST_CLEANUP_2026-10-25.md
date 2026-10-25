# Python main integration and Rust cleanup — 25 October 2026

The owner requested merging the completed Python work into main and removing Rust. The Python branch was committed as `ac0e3cc1` and merged into local main with a fast-forward, including the 16 preceding Python commits. The integration full suite passed: **582 tests, 81 subtests, 25 warnings**, exit 0 in 399.47 seconds. Logs: `build/text-save-implementation-2026-10-25/pytest-main-integration.log` and `pytest-main-integration-exit.json`.

## Local cleanup status

There are no Rust sources, Cargo manifests or native migration executables in the active application source/build inventory. Python/PySide remains the runtime; the v2 project format and Python environment are retained. AGENTS.md and README now describe the Rust migration as ended. Older reports describe their historical state and are retained as evidence. Git history and archived source branches are retained.

The remaining local Rust workspace is **D:\Project\Moxzk Rust Archive 2026-10-21**: 247,168 files totaling **79,741,824,612 logical bytes**. It contains native crate outputs, SDKs, staged runtime copies, test environments and migration evidence. The inventory found no reparse directories.

Before deleting anything, project saves and images were inspected and preserved by SHA256. Of 13,472 candidate files, duplicates resolve to an existing owner file or one retained copy. **3,759 unique files, 2,477,935,735 bytes**, were copied to `image tester/recovered project data/`. These are historical files copied unchanged, not a guarantee that every experimental native project is usable by the Python reader. Their original-to-retained mapping is in `build/rust-cleanup-2026-10-25/retained-data-manifest.json`. All **71 original owner files** present under image tester before this task retain their original hashes. Existing owner image deletions and graph cache changes were excluded from the commit.

**Archive removal is unfinished.** The owner explicitly confirmed deletion of the external archive. Retained data was verified again: all 3,820 unique retained destinations have matching SHA256 hashes. The execution policy nevertheless rejected the confirmed recursive PowerShell deletion before launching the command, reporting only `blocked by policy`. The archive still exists; no SSD space recovery is claimed. Further confirmation is not needed; the remaining action requires manual removal by the owner because the execution tool continues to block it. The exact target is `D:\Project\Moxzk Rust Archive 2026-10-21`; no deletion through an alternative shell or API was attempted.

Inspection evidence is under `build/rust-cleanup-2026-10-25/`: archive-inventory.json, owner-data-before.json, retained-data-manifest.json and verification.json. Shared/system Rust tooling was not uninstalled, and Git history was not rewritten.
