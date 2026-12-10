
## 2026-12-05 17:15:03 UTC

**Decision:** Greenfield Rust app with Avalonia as the parity reference

**Rationale:** Owner chose a separate Rust start. Freeze Avalonia main f859188d as the behavioral reference, and preserve .moxzk v1-10 read/v9-10 write, UI and complete workflows. The initial risk gate is a single Thai lettering frame covering native Windows input, fit and offscreen PNG. Plans: docs/RUST_REBUILD_PLAN.md and docs/research/STORYTOLD_RUST_REFERENCES.md.

## 2026-12-05 17:15:03 UTC

**Decision:** Keep the original model bytes and optimized runtime policies

**Rationale:** Use adapters for pinned ONNX/SDK and Google Interactions; leave model conversions and tuning out of the parity baseline. Freeze hashes, preprocessing, decoding, CPU/GPU options, warm sessions, flat/adaptive Clean, masks, and capture effective settings without secrets. See docs/RUST_PROCESSING_BASELINE.md.

## 2026-12-06 01:47:50 UTC

**Decision:** Avalonia layout 99%, familiar workflow 90%, selective Storytold reuse

**Rationale:** Owner updated the greenfield Rust acceptance target. Preserve at least 99% of predefined window/control placements and 90% of predefined workflow checkpoints, with full task coverage and data correctness. Replace applicable icons with semantically equivalent or near-equivalent Storytold assets in the existing slots, and adopt or adapt superior Storytold designs when before/after checks demonstrate the improvement. This refines the earlier parity decision. See docs/RUST_REBUILD_PLAN.md sections 1 and 6 and docs/research/STORYTOLD_RUST_REFERENCES.md.

## 2026-12-06 02:03:55 UTC

**Decision:** Use .mzk for new Rust projects

**Rationale:** The owner removed old-save compatibility from initial Rust scope. This supersedes the .moxzk read/write requirement in the first decision. Design a versioned .mzk schema for Rust Open/Save/Save As, keep atomic saves and recovery, and test Rust Save/Reopen and continued work. Use Avalonia as the workflow reference with matching source-image fixtures. See docs/RUST_REBUILD_PLAN.md.

## 2026-12-06 02:12:02 UTC

**Decision:** Use SQLite for .mzk v1 and store page thumbnails in the project

**Rationale:** Freeze the .mzk container as bundled SQLite with rollback journal DELETE and synchronous EXTRA for durable incremental saves on local Windows disks. Store original artwork bytes, per-page edit state, Clean/Paint assets, and lazy 320px JPEG thumbnails in separate tables. The measured 31-page storage probe found 11.272 ms median per changed-page SQLite transaction versus 336.459 ms for a full ZIP rewrite (12 alternating runs); a pre-commit process kill recovered the old revision. See docs/RUST_MZK_FORMAT.md for the plan, evidence limits, and Rust acceptance tests.

## 2026-12-06 03:05:24 UTC

**Decision:** Start the Windows editor proof with eframe/Glow, cosmic-text and ICU4X

**Rationale:** These released crates ran the first Windows single-page proof. ICU4X uses Thai dictionary break opportunities while cosmic-text uses HarfRust and Swash. Fit checks the same layout used for Canvas and PNG, preserving an unbreakable Thai word as overflow. Glow and raster outline are phase-one choices pending Avalonia visual, physical Thai input, and Windows hardware checks.

## 2026-12-06 07:40:51 UTC

**Decision:** Use one leased .mzk draft per Recovery session

**Rationale:** Recovery uses the Avalonia default 30-second interval with independent local SQLite checkpoint files. The original artwork hashes validate short reads from the source .mzk, which avoids holding a read transaction across the whole copy and permits normal Save between pages. First checkpoint is self-contained and later checkpoints update changes transactionally. A held OS file lease keeps active drafts out of other windows. Restore treats the draft as image backing only and requires a new user destination; clean Save or confirmed discard retires the draft.

## 2026-12-10 13:17:00 UTC

**Decision:** Retain only the latest build, package, and real-test artifacts to prevent workspace bloat

**Rationale:** Repeated Rust builds, .NET worker publishes, Windows packages, and multi-page test dumps quickly accumulate multi-gigabyte bloat (over 15 GiB combined in `target/` and `artifacts/`). Enforce a latest-only retention rule in `AGENTS.md` and `packaging/build.ps1`: prune previous `artifacts/windows/Moxzk-Rust-*` packages, always remove temporary `.work-*` and `worker-publish-*` staging directories, and retain only minimal reusable test fixtures (`ocr-worker-cli`, `detect-review-proof`, `clean-worker-cli`, `ocr-readers-cli`) plus the latest verified package and logs.
