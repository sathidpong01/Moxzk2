# Migration plan review — 18 October 2026

**Reviewed inputs:** supplied PLAN.md (historical baseline dated 16 Oct with 18 Oct checkpoint), USAGE_SCOPE.md, AGENTS.md, README.md and rust/app/Cargo.toml, plus the user's Codex progress summary. This is a **documentation/strategy update, not a Rust source build or a verified 75–80% audit**.

## Changes made

- Added new §0 execution overlay to PLAN.md for as-of 18 Oct priorities, evidence standard, workstream W0–W9 queue, parallel agent ownership, no-Python release gate and explicit release Definition of Done.
- Preserved existing 448-line plan/history rather than deleting audit trails; corrected the **historical "start P0 spike" next-step instruction** at the end to point to latest §0.
- Corrected G5 / P1 roundtrip expectations: original Python app need not open the new canonical v3, whereas Rust must open old v1/v2 and roundtrip v3 while preserving data and pixels as applicable.
- Extended AGENTS.md with **Rust-specific** operating instructions; left its old Python/PySide guidance for legacy app untouched.
- Provided concise `/goal` and active-thread handoff prompts with concurrency/safety and verification boundaries.
- Left USAGE_SCOPE.md and Cargo.toml unchanged (no authority to expand scope; source for the patch dependency not supplied).

## Highest-risk open gaps

1. Rust v3 migration and atomic safe-save, including legacy/unknown data and retained blobs.
2. Direct in-canvas Windows IME and real UI acceptance.
3. Full multi-page automatic pipeline and G8 lifecycle/cancellation/device fallback.
4. OCR/Retrospective review, incremental Story Memory tail flush, manual ownership.
5. Reproducible builds: `rust/app/Cargo.toml` references `../../build/ocr-reuse-clipper-sys` via `[patch.crates-io]`. Need a pinned and reproducible dependency resolution before clean-machine gate.
6. Windows 10/11 installer, native DLL distribution/license, no-Python process/runtime audit, owner end-to-end acceptance.

## Documents still required in the actual repo for accurate implementation

`docs/rust-migration/PROGRESS.md`, `PROJECT_SAVE_V3_PLAN.md`, `STORY_INCREMENTAL.md`, `NATIVE_LAYOUT_PARITY.md`, relevant engine/editor contract docs and repository source/tests/lockfiles. Their content was **not supplied** in this conversation. Let Codex inspect them on its repo before accepting claims and modifying schemas.

## Safe integration

These revised files represent the attached snapshot; **if Codex has made new changes since it was exported, review the patch and merge §0 and the AGENTS section instead of overwriting newer content**. Use a temporary branch, check `git status`, apply and review diff, then commit with the code changes appropriately.
