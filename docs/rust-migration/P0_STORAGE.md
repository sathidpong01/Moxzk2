# P0 G5: native project storage evidence

Observed on 12 October 2026, branch `codex/rust-migration-plan`, Python baseline
`a566f06`. Latest scope: [USAGE_SCOPE.md](USAGE_SCOPE.md). This is the native data
boundary proof and P1 storage starting point, **not a passed full G5 renderer/editor
gate**. Owner originals were never overwritten.

## Implemented boundary

[Rust library/CLI](../../rust/spikes/storage/README.md) directly uses SQLite and
MessagePack. `Project` owns a read snapshot; `PageSnapshot` holds its stored page
identity and complete neutral record. It can lazily resolve/read an image baseline
or patch blob, edit neutral fields and save a verified new copy. Native saving is
not a filesystem-copy claim: it uses SQLite's backup API, native codec traversal,
transactional page replacement and native read validation after save.

Current SQLite snapshot preserves every table and blob including unknown extensions,
unreferenced blobs and untouched MessagePack bytes. Modified records retain unknown
fields/tags/binary/extensions and the remaining styles/source/translation/IDs. It
rejects duplicate map keys, malformed or trailing MessagePack and excessive depth.
No Qt/NumPy/Python objects are constructed in Rust. Existing qcolor, painterpath,
alignment/layout, tuple, NumPy array/scalar, datetime, outline and TextBlock tags
are retained as neutral values for the future adapters.

Interim SQLite reads the `project_state.state_blob` representation and converts
to manifest/page rows in the output. Original state/tables survive. Legacy ZIP
reads entries without filesystem extraction, generates content-addressed image/patch
blobs and current rows, and retains all original entry payloads in an extra table.
Unknown state fields and orphan/non-displayed rows survive conversion. This is
project-format compatibility, not ZIP image import or Webtoon runtime support.

Save-copy refuses every existing destination. It creates a temporary database in
the target directory, commits, closes, reopens and verifies all hashes/references,
flushes it, then performs Windows no-clobber publishing. Invalid edits and corrupt
inputs never publish output or replace the last good source. Existing-file editor
saving, job cancel and recovery are still integration work under G8/P1.

## Observed corpus/results

Local development report: `build/storage-proof-03/report.json` (ignored; copies and
comic text stay local). All six cases passed native inspect/copy/reopen, semantic
comparison, a native translation-field edit, Python field-write → Rust copy and
existing-output rejection. The three real cases additionally passed original
Python `ProjectSession.open/save` → native reopen/copy, exact rendered-text state
comparison, source/translation/provenance comparisons and unchanged source SHA.

| Corpus | Pages / rows | Blocks | Editable text | Patch refs | Stored blobs |
|---|---:|---:|---:|---:|---:|
| Synthetic current SQLite | 1 / 1 | 1 | 1 | 1 | 2 |
| Synthetic interim SQLite with orphan row | 1 / 2 | 1 | 1 | 1 | 2 |
| Synthetic ZIP with orphan row/unknown entry | 1 / 2 | 1 | 1 | 1 | 2 |
| Passing love | 88 / 88 | 801 | 757 | 724 | 825 |
| Midnight previous draft review | 64 / 64 | 585 | 8 | 0 | 64 |
| Midnight all drafts review | 64 / 64 | 585 | 538 | 0 | 64 |

Real input SHA256, unchanged before/after:

- Passing love: `88d2119a3460c691d57438dcc21cfb873f5956c362eb2c7dfb3609796e95f7d5`
- Midnight previous: `185811e9e8a5d51660a137b41ea66b797ffd41b924ed2821ca3db822f94f6b68`
- Midnight all: `feb22c3df033d8665a96f30a1305f3af39fa2feb747b8dddd9fdda11e3aaf046`

Checks passed: **7 Rust tests**, **8 Python tests**, release build, rustfmt and
Clippy all targets/features with `-D warnings`. Additional Python cases cover empty
project, 128-page Unicode order, failed-reference edit and no destination publish.
Six negative oracle cases reject bad blob hash, wrong size, missing blob, truncated
MessagePack, unsupported version and path-traversal ZIP. None are allowed to silently
drop data. Unit fixtures are decoded by the original Python codec too.

The three additional Rust tests exercise lazy image reads: current baseline takes
priority, a nil current reference falls back to original, integer/string catalog
keys and direct/metadata hashes resolve, invalid/missing references return errors,
and requested assets reject missing, corrupt-hash or oversized payloads.

The first oracle run failed in corruption-fixture setup: changing every blob key
to the same string violated SQLite's unique constraint before exercising native
validation. The fixture now corrupts one blob key and the whole oracle was rerun.
Initial compile API mismatches (rusqlite names, rmpv mutable access and zip name API)
were corrected against the actual installed source; no warnings/errors remain.

## Build evidence and limits

Rust 1.99 GNU, rusqlite 0.40.2 with bundled SQLite, rmpv 1.3.1, ZIP 9.0.2,
tempfile 3.27.0, SHA2 0.10.9. Cargo.lock pins the dependency graph. Native binary
4,619,264 bytes at this checkpoint; SHA256
`9164e86e1b6d31ec823af8fa62e82749bbce1549cbbc7f539a88a9bfcc209463`.
Cargo.lock SHA256 `39ed9130bf1d3f72aa488a2b117a00ad2b021999f363ee9bdec946370a8c5c31`.
Direct imports are Windows system DLLs only (`kernel32`, `ntdll`, `msvcrt`, USERENV,
WS2_32, bcryptprimitives, api-ms-win-core-synch). No Python/Qt/SQLite runtime DLL
appears in the executable imports. This host proof does not pass clean-machine G7.

Relevant APIs checked against installed crate source and official
[rusqlite backup documentation](https://docs.rs/rusqlite/0.40.2/rusqlite/backup/struct.Backup.html),
[rmpv](https://docs.rs/rmpv/1.3.1/rmpv/), and
[ZIP](https://docs.rs/zip/9.0.2/zip/). Dependencies use MIT and/or Apache-2.0 licenses;
release notices/installer remain P7. The GNU host uses local bundled GCC linker and
LLVM `dlltool`; SQLite C compilation uses local LLVM clang. The latest check uses
LLVM clang/LLD linking with explicit library search paths: LLVM's
`x86_64-w64-mingw32/lib` first, then Rust GNU's `lib/self-contained` for `libgcc`.
An initial rerun omitted the latter and failed to link `gcc`/`gcc_eh`; it was fixed
before the recorded checks. Two fixture-only unsigned SQL size parameters also
failed compilation and were changed to checked i64 conversions. No system PATH change.

Remaining G5 evidence: native rendering/geometry/glyph parity, a real Rust edit/undo
workflow and save/reopen, historical owner ZIP/interim files beyond synthetic
fixtures, and any required old Webtoon coordinate conversion. No owner Webtoon
fixture exists in this corpus; its fields are preserved but not converted. The
generic developer patch deliberately does not claim editor ownership or text/block
synchronization. Spike API still uses diagnostic `anyhow` errors; production editor
needs its error categories when recovery decisions become part of the flow.

Record limit 64 MiB/depth 128; one requested asset 256 MiB; ZIP 100,000 entries/
2 GiB uncompressed. ZIP conversion temporarily retains duplicate asset payloads
to preserve unknown entries. Those are explicit prototype limits, not a RAM or
performance result. Power-loss/forced termination can leave an unpublished temporary
file; no crash-recovery or normal existing-file save claim is made.
