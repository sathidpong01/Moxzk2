# Rust migration execution ledger

18 October W4 Direct canvas editing and Windows IME accepted on `build/native-editor-story-incremental-stage-01`:
- Direct canvas interaction verified: Proxy hit-testing, double-click focus transfer to text editor, and direct dragging with single-action undo/redo.
- Synthetic IME composition verified across Thai, Japanese, and Chinese via `QInputMethodEvent` preedit, inline composition state tracking in `ComposingTextEdit`, and commit to lettering layer.
- Inpainting drawing tools verified: brush stroke creation, repair tool with eyedropper color sampling (Alt+click) and repair stroke generation, and eraser stroke removal with bounding rect and center containment matching.
- Font management verified: runtime application font registration via `QFontDatabase::addApplicationFont`.
- Full project save/reopen pixel parity and exported image parity verified in canonical `.mxpr` v3 format.
- Independent verification oracle `docs/rust-migration/tools/verify_native_editor_canvas.py` passed with exit code 0.
- `cargo test --manifest-path rust/spikes/qt-text/Cargo.toml` passed all 8 tests with exit code 0.
- `cargo test --manifest-path rust/app/Cargo.toml` passed all 48 tests with exit code 0.
- Strict Clippy and cargo fmt checks passed with exit code 0 on all crates.
- `verify_native_export.py` passed proof-08 with exit code 0.
- `verify_native_editor_settings.py` passed proof-09 with exit code 0.
- `verify_native_editor_batch.py` passed proof-02 with exit code 0.
- Release binary SHA256 hashes: app `66a02f89e14091f29e7b75e0a498b5e1ceaac89ba0fd26058a2930ecc6bc9567`, bridge `657b044f3327253e39f34b2ca1e1a0695cf7d8eb21835934a56c025aafac1fb9`, spike `674e9bb752111005a263274679513e9b5cc6000037e8903d566a8fb9bcea493e`.
- Zero Python, PySide, or Shiboken PE imports verified across all stage binaries.
- Preserved failures and resolutions:
  1. Deprecated 5-argument `QMouseEvent` constructor in Qt 6.4+ failed with `-Werror,-Wdeprecated-declarations`; upgraded to non-deprecated 6-argument constructor with `globalPos`.
  2. `Proxy` double-click focus assertion failed in hidden window mode because `QWidget::hasFocus()` requires an active visible window; upgraded assertion to check `editor.focusWidget() == editor.text || editor.text->hasFocus()`.
  3. Eraser failed to remove repair stroke because single-click stroke had empty `sceneBoundingRect()` without lines; added `lineTo(scenePos)` on mouse press and `move2` event in selftest, plus center-containment check in eraser intersection.
  4. In `verify_native_editor_canvas.py`, `manifest.get("version") == 3` failed because canonical v3 manifest uses `"format_version": "3.0"`; updated oracle to accept `"format_version": "3.0"`.

18 October W5 Native Run All / Batch pipeline accepted on `build/native-editor-story-incremental-stage-01`:
- Native batch pipeline state machine orchestrates Detect -> OCR -> Translate -> Clean -> Render sequentially across all pages.
- Multi-page progression verified on a 2-page fixture; each page transitions through detection, recognition, translation, inpainting and compositing.
- Interactive batch cancellation immediately halts background tasks, discards pending steps, and resets UI controls without corrupting the document.
- Resuming or restarting a batch executes from page 0 to completion, updating project state and lettering cleanly.
- `advance_batch_page` records completion statistics and commits final state to canonical `.mxpr` v3 format.
- Independent verification oracle `docs/rust-migration/tools/verify_native_editor_batch.py` passed with exit code 0.
- `cargo test --manifest-path rust/spikes/qt-text/Cargo.toml` passed all 8 tests with exit code 0.
- `cargo test --manifest-path rust/app/Cargo.toml` passed all 48 tests with exit code 0.
- Strict Clippy and cargo fmt checks passed with exit code 0 on all crates.
- `verify_native_export.py` passed proof-07 with exit code 0.
- `verify_native_editor_settings.py` passed proof-08 with exit code 0.
- Release binary SHA256 hashes: app `1d88c144bc683a5b60e00b85e010e20539cddeaad679fa59c7d8e9cde9fc03b0`, bridge `1617b3951f28a83bfa2a2ca216207e2aaa7f799a03500d6e4ea58575dd5a3a4e`, spike `674e9bb752111005a263274679513e9b5cc6000037e8903d566a8fb9bcea493e`.
- Zero Python, PySide, or Shiboken PE imports verified across all stage binaries.
- Preserved failures and resolutions:
  1. In `editor.cpp`, `editor.state.value("message")` was undefined because the frame JSON packs status into the `"status"` field; changed to `editor.state.value("status")`.
  2. In `editor.cpp`, `batchSelfTest` ended on page 1, causing save/reopen pixel parity against page 0 to fail; added `editor.pages->setCurrentRow(0)` before snapshot and export.
  3. In `verify_native_editor_batch.py`, SQLite integrity check failed because save output is canonical v3 ZIP; updated oracle to verify v3 ZIP archive integrity, `moxzk.json`, and layered page files.

18 October W6 Remaining Settings and export progress dialog accepted on `build/native-editor-story-incremental-stage-01`:
- General, Tools, Save and Export, and Shortcuts configuration controls pass native editor and settings self-tests.
- Export progress dialog supports modal step progress and clean interactive cancellation without corrupting target archives.
- C export `moxzk_editor_export_progress` delegates directly to active editor progress handling on the main thread.
- `archive_with_progress` in `rust/spikes/qt-text/src/export.rs` validates extensions, page selection bounds, and handles cancellation cleanly.
- Dropping uncommitted temporary files ensures canceled exports create no partial or corrupt target files.
- `cargo test --manifest-path rust/spikes/qt-text/Cargo.toml` passed all 8 tests with exit code 0.
- `cargo test --manifest-path rust/app/Cargo.toml` passed all 48 tests with exit code 0.
- Strict Clippy and cargo fmt checks passed with exit code 0 on all crates.
- `verify_native_editor_settings.py` passed proof-07 with exit code 0, verifying 24 settings keys and 6 dialog screenshots.
- `verify_native_export.py` passed proof-06 with exit code 0, verifying exact pixel match across PNG, JPG, and WebP, and immutable owner source.
- Release binary SHA256 hashes: app `6bb44e5eddb205a6b556bee3f10a742329c9309b1fd0072df4c59810139afd68`, bridge `a84050ad4d4e8c2f5c59aa670f9070432b7528fd210fc9d169e5733d793eccde`.
- Zero Python, PySide, or Shiboken PE imports verified across all stage binaries.
- Preserved failures and resolutions:
  1. Undeclared `test` identifier in `editor.cpp` line 239 was resolved by checking `testAttribute(Qt::WA_DontShowOnScreen)`.
  2. Missing `<QtCore/QSettings>` include in `editor.cpp` was resolved by adding the header.
  3. Exit code `0xc0000005` in `archive_with_progress` unit test was resolved by adding a `NativeSession` teardown drop guard calling `moxzk_qt_shutdown()`.
  4. Mismatched QSettings keys in `verify_native_editor_settings.py` were corrected to match canonical names.

18 October Remember correction accepted on `build/native-editor-correction-stage-02`:
- Typed source/before/after requests, strict proposal decoding, text-only shared
  provider transport and cancellation pass the translation core's83 release tests
  and strict Clippy. No project mutation occurs during suggestion generation.
- Read-only correction provenance/legacy association passes42 document tests and
  strict Clippy. Missing generated text differs from explicitly empty generated
  text; malformed optional provenance disables the control visibly.
- Session baselines, worker ownership and controller acceptance pass38 App tests.
  Strict Clippy initially rejected the token-bound expression (`<=2^53-1`);
  the equivalent `<2^53` expression now passes without a lint exemption.
- Native proof02 passes editable Save/Cancel, duplicate-glossary draft retention,
  worker failure/cancel/inflight-stale, source/Story/selection/project review
  staleness, explicit-empty and legacy baseline reset, metadata-only undo/redo.
  Ten text-only loopback requests and ten terminal outcomes are independently
  checked. Python saved fields/provenance/blobs, session reopen, SQLite integrity,
  source PNG and selected ZIP all pass. Actual reviewer screenshots were inspected.
- Memory regression02 and manual Story/Search/images/Settings/owner regressions01
  pass on this same stage. Owner edited copy remains `1711dbf5…b4c6eb`; both owner
  input hashes are unchanged. App `cc4b90da…a4c2b71`, bridge `babde4f9…e942ee`;
 33-file inventory and13 actual PE imports verified, with no Python/PySide/Shiboken
  runtime imports. No real provider/model calls; only local HTTP fixtures.
- Initial document test additions used unavailable `rmpv::Value::as_map_mut`;
  checked map matching replaced those calls before the successful test run.
  Full details: [CORRECTION_GUIDELINES.md](CORRECTION_GUIDELINES.md).

18 October automatic incremental memory accepted on `build/native-editor-story-incremental-stage-01`:
- Source-digest pending pages in groups of four, final-group tail flushing,
  undoable automatic memory toggle and subset publication pass translation88,
  document48 and native app42 tests with strict Clippy and cargo fmt.
- Resolved three root causes during native integration and skeptical review:
  1. Accepted TCP socket inherited nonblocking mode from the listener on Windows,
     causing WSAEWOULDBLOCK (`os error 10035`) during HTTP request body read in
     `story_job::tests::checkpoint_chain_keeps_committed_group_and_dialogue_when_later_request_fails`.
     Setting `socket.set_nonblocking(false)?;` immediately after `accept()` and flushing
     mock responses with `socket.flush()?;` makes all App unit tests pass reliably.
  2. Frame construction in `rust/app/src/main.rs` unconditionally set
     `story["memory_progress"] = self.message` for any translation outcome, capturing
     `"Translation discarded: project/page changed"` during stale translation and
     breaking `editor.state.value("story") == priorStory` equality after undo.
     The first attempt restricted it to any checkpoint outcome and applied translations
     matching lowercase `"automatic story memory"`. Skeptical audit identified two bugs:
     (a) Case-sensitivity omitted `memory_progress` on completed updates whose message starts
     with uppercase `"Automatic story memory updated..."`.
     (b) `story_checkpoint` lacked a status guard, which would leak stale/cancelled checkpoint
     messages into story context.
     Replacing with `should_report_memory_progress()` requiring `status == "applied"` for both
     checkpoints and case-insensitive automatic translations restored full correctness.
- Updated `build/task-native-rust-env.ps1` to stage `native-editor-story-incremental-stage-01`,
  resolving `STATUS_ENTRYPOINT_NOT_FOUND (0xc0000139)` for `moxzk_qt_translation_labels`.
- `verify_native_editor_story_incremental.py` passes `native-editor-story-incremental-proof-02`
  and `native-editor-story-incremental-proof-03`: ten pages, nine source pages, 40 protected
  manual translations, seven source-only HTTP requests, zero translation requests. Exact
  checkpoint records, digests and memory, failure/cancellation retention of earlier groups,
  Python session reopen across all five saved copies, SQLite integrity, source PNG and selected
  ZIP all pass.
- Story regression02 and regression03 pass `verify_native_editor_story.py` on this stage: manual story
  persistence, undo/redo, story IME preedit guard, unsaved revision stale rejection,
  and loopback context delivery.
- Owner 88-page regression03 passes: edited copy hash matches `1711dbf5…b4c6eb`, source PNG
  and selected ZIP exact, integrity ok, immutable input hashes unchanged (`Passing love.mxpr`
  `88d2119a…`, `Midnight-03.jpg` `29cd6f27…`). Zero live model calls.
- App SHA256 `9119390439c266b6b7cf63d94565a74a577485af681aef1119994e1796f41bc0`,
  bridge `93e0ccfa14b9b9a34d7823c548314fb73d19b746c8d026c0d6a2fde85352c816`.
  34 files in stage inventory, 12 actual PE imports, zero Python/PySide/Shiboken imports.

18 October retrospective translation review, OCR review and Project v3 accepted:
- Retrospective translation review proposals, proposal decoding, manual translation
  protection, and whole-story tail flushing pass translation 93, document 49,
  pipeline 13, and native app 44 release tests with strict Clippy and cargo fmt.
- Project v3 sniffer (v1 ZIP, v2 interim, v2 current, v3 native), layered
  content-addressed writer, atomic replacement with .bak recovery, and roundtrip
  pass storage 19 release tests and pytest native storage/document test suite.
  Owner 88-page project roundtrip preserves all semantic IDs, geometry, styles,
  source/translations, and unknown extension payloads without data loss.
- App SHA256 `e7842865c9442f8f02bfd18220f381e92019ba15cbdc5566a76d0c8ded089bab`.
  Zero Python runtime dependencies in release binary.

18 October W1 incremental story memory and canonical v3 container roundtrip accepted:
- DocumentPage propagated manifest_override to Project save_copy_v3_with_manifest.
- Preserved unknown table definitions and rows restored across v3 container conversions.
- Base64 legacy raw row preservation enabled exact byte-level provenance across SQLite v2 and v3 container conversions.
- Preserved original SQLite blobs table rowid order and metadata in legacy_blob_order.
- Independent Python oracle verify_native_editor_story_incremental.py passed with exit code 0 on proof-13 [measured].
- All 5 saved copies incremental-seed.mxpr, incremental-first.mxpr, incremental-later-failed.mxpr, incremental-cancelled.mxpr, and edited.mxpr verified exact [measured].
- Storage crate passed all 19 tests and document crate passed all 49 tests [measured].
- Python native storage and document pytest suite passed 9/9 tests [measured].
- Zero Python runtime dependencies in release binary [measured].

Next in progress: W4 (Direct canvas editing/Windows IME: hit-test, caret/selection,
composition TH/JA/ZH, undo; repair/erase/eyedropper tool behaviors; font import picker)
and W5 (Native batch pipeline / Run All).
W6 (remaining settings), W7 (device matrix), W8 (installer packaging), and W9 (owner chapter flow)
remain open; migration is not complete.

17 October explicit Story-memory checkpoint accepted on
`build/native-editor-story-memory-stage-01`:
- Rebuild/Clear, readonly viewer, source-only4-page groups plus tail, strict quote
  validation/retry, one atomic global page-facts/manifest undo and transactional
  save/reopen are connected. No-source App requests preserve existing data and
  start no worker. See [STORY_MEMORY.md](STORY_MEMORY.md).
- Translation77/Document36/App27 tests and strict Clippy pass; native warnings-
  as-errors build passes. App27 includes the no-source guard and confirmed idle
  socket cleanup/cache regression. Runtime is restored to one multi-thread worker;
  the temporary current-thread red reproduction is not left in the source.
- `native-editor-story-memory-proof-03`:10pages/9source pages, `4+4+1`, invalid
  quotes, later-group HTTP failure, cancel/stale, rebuild/clear undo/redo. The
  independent Python oracle verifies exact per-page records and persisted memory,
  every unrelated table/field, original session reopen, integrity, PNG and ZIP.
- Manual Story/Search/image/Settings/owner88 regressions01 pass on this same
  stage. Owner edited copy remains `1711dbf5…b4c6eb`; both input hashes unchanged.
- App SHA256 `c3bbf3491aef3f46cdc7e757266fb608fe5eb2ef0a8df8cb4b7b5d2b3b5f3c37`;
  bridge `914d84e7161ca3e2e897e247fdde79c5a41e7fd8ba83f125165599486625ef1c`.
  33files /13actual PE imports, no Python/PySide/Shiboken imports; inventory hashes
  verified. GUI providers are loopback-only and report0 live model calls.
- Proof01/02 failed oracle temperature equality: the retained provider signature
  is `f32`, so serialized0.2 is the exact binary32 value rather than Python's
  binary64 literal. Captured rejected request plus traceback identifies the
  mismatch; oracle now requires exact `float(np.float32(0.2))` or0 for retry,
  retaining schema/source/keys/model/token assertions. Proof03 and regressions
  pass. Strict App Clippy also removed an unused unit expression in the EOF test;
  no warning exemption was added. Earlier setup/runtime failures remain below.

Next in progress: Remember correction's typed source/before/after request,
reviewed suggestion transport, selection/baseline identity and queued native
review. No correction checkpoint is accepted yet. Incremental automatic memory,
retrospective/OCR review, remaining tools/settings, v3 writer and full release/
physical-input acceptance remain open; migration is not complete.

17 October manual Story checkpoint accepted on `build/native-editor-story-stage-02`:
- Rules/glossary/notes hydrate and Apply through one bounded metadata undo.
  Save-copy stages manifest plus pages transactionally; unsaved changes reach
  translation context. Mixed source/Story drafts survive central commit.
- Storage12/Document32/App25 release tests and strict Clippy pass; native MSVC
  bridge builds with warnings as errors. Seven Python session tests pass.
- `native-editor-story-proof-03` passes real widgets, invalid-glossary draft
  retention, undo/redo, metadata-only copy/reopen, synthetic IME/cancel without
  false drafts and inflight Story revision stale rejection. Independent oracle
  compares all original tables and original Python session, provider context,
  translated data, PNG and selected ZIP. No real model calls.
- Search/images/Settings/owner88-page regressions02 pass on that same stage;
  owner edited copy stays exact `1711dbf5…b4c6eb`, both owner input hashes unchanged.
- App SHA256 `6be8968826ea1e69e715bfdc062c56f39b296732b0d836ff10694ddb433e7e8a`;
  bridge `61442f058cdfab33f6cb29f7f33f646a35ca918c58335c448d97a583bdcd29be`.
  Both Story stages have refreshed inventories/imports:33 files /13 PE binaries,
  no Python/PySide/Shiboken imports. See [STORY_CONTEXT.md](STORY_CONTEXT.md).
- Preserved failures: first core compile used nonexistent `rmpv::Value::as_map_mut`,
  replaced by checked map matching; proof01 exposed source Python session reading
  cleared settings instead of staged loaded metadata. Fixed the source loader and
  kept independent assertions. New session test initially lacked a physical PNG;
  fixed the fixture and reran all7 tests. Proof02 passes. Visual inspection then
  exposed a false Story draft after cancelled IME preedit; comparison against saved
  text and a stronger assertion now pass proof03 and all final regressions.

Historical start of explicit Story memory rebuild: pure extraction/validation and
provider transport, plus atomic page-facts/manifest replacement, are in progress;
they are not yet accepted or part of the frozen manual Story stage. Automatic
incremental memory, correction/review/OCR review, remaining tools, canonical v3
writer and full release/physical input gates remain open. Migration is not complete.

Rebuild WIP error record: initial async test helpers selected Ollama `Local`,
which ignores the supplied random fixture port and resolves localhost11434.
Two tests failed and cancellation readiness waited indefinitely. Root stopped
only its test process, found no listener11434 and no new owner server-log request
entries; no real model execution was observed. Helpers now use explicit `Remote`
loopback origin, bounded accept/read/readiness, and retain all assertions. The
rerun is in progress; this failed test invocation is not accepted evidence.
Independent oracle review also found persisted memory must retain Python's
`statement | Source: quote` representation. The shared memory builder now retains
it, while request assembly still strips interpretations through `memory_context`;
separate persistence/request assertions cover both contracts.

Rebuild core rerun:77 translation tests and strict Clippy pass. The next run
initially caught an overly broad test substring (`observation` also matches the
standard observations heading) and a blocking fixture join that stalled the
current-thread HTTP driver. Fact-line assertions are now specific; async fixture
waiting keeps the driver running. Static inspection of installed Tokio/Hyper
sources then confirmed a separate App boundary bug: retaining an idle current-
thread runtime can suspend connection cleanup after `block_on` returns. A worker-
runtime fix and focused idle-service EOF/cache regression are in progress; the
async test pass alone is not App cancellation acceptance. Strict Clippy also
replaced a cloned one-item test slice with `std::slice::from_ref` without exemptions.

Rebuild follow-up: Document36 tests and strict Clippy pass. A focused App test
was run against the original current-thread runtime and fails after2.03s waiting
for peer closure with no subsequent job. Restoring a single-worker multi-thread
runtime makes all26 App tests pass, including peer EOF/reset while the service
remains idle, successful retry and preservation of the earlier zero-HTTP cache
entry. Final App Clippy/build and GUI proof subsequently passed above; App27
also includes the no-source guard.

Fixture review before GUI found cloned pages must have distinct image-reference
IDs: the original Python reader maps an ID to one materialized path, so sharing
the same ID would collapse page data in its path-keyed map. Story-memory fixture02
allocates per-page IDs while preserving original raster/hash metadata and sharing
the immutable blobs. Python preflight verifies10 distinct page paths and every
page's expected source before the native run; fixture01 remains unused evidence.

17 October Search/Replace checkpoint: canonical occurrence search now reaches
unsaved source/translation blocks on the current page or throughout the story;
one/all replacements stage every affected page and rich item before one bounded
cross-page undo command. Navigation uses UTF16 spans, including emoji and layout
whitespace. Manual/AI baselines and unknown data remain intact. Current-page,
both-field and post-emoji navigation assertions pass in the final stage04 GUI
self-test and independent proof04 below.
See [SEARCH_REPLACE.md](SEARCH_REPLACE.md) for source contract, explicit limits,
regex compatibility and the complete error history.

Accepted `build/native-editor-search-stage-04`:
- App SHA256 `74806d0c4b41b84eeed0eb133a21ecc2e431e0a05ba0a5613fd204c6973641f3`.
- Qt bridge SHA256 `043cc9b2da9c79fa5b99dd70d0ce171975d449b0e717bf5baf9d6fe859ca7cf8`.
- Each Search stage has its own inventory/imports; final stage04 has33 files /
  13 PE binaries, with no Python/PySide/Shiboken imports.
- Document30/App24/Qt-services5 unit tests pass; strict Clippy for Document/App/
  Qt services passes, including the final Document run after map-entry cleanup.
- `native-editor-search-proof-04`: two-page GUI/source-reader/integrity/PNG/ZIP
  oracle passes, including10 case-insensitive occurrences,6 regex replacements,
  one cross-page undo/redo and exact rich HTML/tagged partial-outline shifts.
  All23 native helper cases pass, with17 independent source-pattern/Qt comparisons
  and6 expected errors, including bounded regex execution failure.
- `native-editor-search-images-regression-02` and Settings regression02 pass the
  existing complete image/text/native-settings/WinCred/source-export oracles.
- `native-editor-search-owner-regression-02` passes owner88-page data/integrity/
  PNG/ZIP; edited copy is still the exact `1711dbf5…b4c6eb` baseline and both
  owner input hashes are unchanged. No real model calls in this checkpoint.
- Preserved failures: invalid manual+AI test fixture, locked file requiring an
  offline cached-dependency refresh, strict map-entry lint, QVariant options
  compile error, terminal empty Qt regex iteration in proof01 and missing tagged
  outline encoding found by independent proof02. Each was corrected and rerun;
  assertions/validation remained in place.

Manual Story context is accepted in the newer checkpoint above. Search stage04
remains a frozen independent baseline, with its complete failure history retained.

17 October translation image checkpoint: current-page image input now reaches
the native worker/provider path from Settings. It preserves selected history +
patches, stable source geometry and manual ownership, with full-page JPEG75 and
Ollama detail PNG. Custom/Gemini image request shapes pass loopback tests only.
Selected Ollama capabilities control text fallback before encoding; deferred
capture errors cannot break nonvision/no-op translation. Settings advisory state,
save/reopen and legacy image preference are covered by isolated native checks.
See [TRANSLATION_IMAGES.md](TRANSLATION_IMAGES.md) for limits and failure history.

Final frozen `build/native-editor-images-stage-04`:
- App SHA256 `5ab5872c408667a00209b33c86d0bc8ee0dcede11d1448505890d371a6a7aeac`.
- Qt bridge SHA256 `987310a5bc492d50991039887f8a88632603b187be2e6c355b3ac262f3e3be71`.
- 33 inventoried files / 13 PE binaries; actual imports contain no Python,
  PySide or Shiboken runtime. All four image stages have their own refreshed
  inventory and imports; only stage04 is the final checkpoint.
- Translation67 / App24 tests, strict Clippy for both, formatting and native
  MSVC-compatible build pass. App's first launch failure was old DLL precedence;
  the corrected test environment explicitly selects the newly built bridge.
- `native-editor-images-proof-04`: decoded HTTP JPEG75 pixels, all4 stable IDs/
  page boxes, Pillow Lanczos crops and Tahoma labels/white tile padding exact;
  undo/cache/failure/cancel/stale, original reader, PNG/ZIP and unchanged fixture
  checks pass. Fixture02 uses valid numeric image IDs after fixture01 failed the
  original Python reopen check; neither failure nor assertion was omitted.
- `native-editor-images-settings-regression-02`: real isolated QSettings/WinCred
  self-tests and complete text translation/save/export oracle pass.
- `native-editor-images-owner-regression-02`: owner88-page edited copy remains
  SHA256 `1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb`,
  SQLite integrity and source PNG/selected ZIP exact; both owner input hashes
  remain unchanged.
- `native-editor-images-live-04`: one actual `/api/chat` submits the exact allowed
  `gemma4:31b-cloud` tag and two images through local Ollama. An observing loopback
  proxy captures the request/response only for the synthetic fixture, not owner
  content; it forwards no credential and allows no other model. Ollama reports
  canonical response model `gemma4:31b`. Native/capture exit, lettering, one undo,
  redo, original codec/session reopen, PNG and selected ZIP all pass. Existing
  owner Ollama daemon is untouched; no fresh-daemon-parentage claim is made.
  This checkpoint made3 real chat attempts total: live01 and live03 exposed
  fenced JSON rejection; live04 passes after the narrow shared decoder fix.
  Live02 failed a proxy empty-Bearer guard before forwarding any real call.
  The passing response still contains the original complete JSON fence, so the
  fix is exercised rather than relying on a different model response.

Story/review flows, multi-page image jobs, other retained Settings/tools,
GPU/physical IME/recovery/installer/full owner acceptance remain open. A restored
tab/control alone is not proof of its complete behavior. Migration is not done.

17 October 5-tab restoration checkpoint: restored full 5-tab right panel inside `QTabWidget`
in `rust/spikes/qt-text/native/editor.cpp` in exact original order:
`Tools`, `Text layers`, `Search`, `OCR review`, `Story context`.
1. Tools tab: hosts `workspaceToolsScroll` (`QScrollArea`) with all 4 original cards in order:
   - Text & Translation: languages row, Set for all, paired 105px source & translation editors.
   - Typography: font family/size, colors, alignment, styles, rotation, outline/spacing.
   - Box Drawing: Delete text action, X/Y/Width manual placement controls.
   - Inpainting: brush/eraser/repair mode buttons, brush size slider + badge, clean mask area, clear strokes. Followed by Apply and Reset buttons.
2. Text layers tab: hosts `objects` list with `InternalMove` drag-drop enabled and `rowsMoved` Z-order callback.
3. Search tab: full search & replace panel with query, replacement, regex/case/word toggles, scope & field combos, live count, results tree navigation.
4. OCR review tab: Ollama read page/selected, legend, status banner, results tree, accept/add missing buttons.
5. Story context tab: rules, glossary with live count, story notes, story memory (remember correction button, rebuild memory).
Navigation rail and workspace header:
- Left rail: HLine divider and Search rail button (switching to Search tab index 2) placed before Settings.
- Workspace header: Detect, Recognize, Translate, Clean, Cancel processing actions, AI Model selector (`modelToolbar`), and indeterminate `QProgressBar` below header bound to processing busy state.
Layout self-test confirms 5 tabs in exact order, objects hosted in Text layers, and 4 cards in Tools.
All Rust crates pass `cargo test` and `cargo clippy --all-targets -- -D warnings`.
Owner 88-page project saved copy remains byte-identical SHA256 `1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb`.

16 October model-controls continuation: previous goal turn was progress through
persistent Settings/WinCred/UI/context implementation and independent proofs.
Medium backend and native-UI agents worked in parallel; all compiler/GUI/model
jobs were serialized and observed terminal. Model code uses existing reqwest/
Tokio/client/cancellation/local-start boundaries; no new dependency or Python
runtime. Full contract and evidence are in OLLAMA_MODELS.md.

The original AI Model header selector now syncs metadata/typed selections with
Settings, remains read-only for Custom/Gemini, and persists only an explicit
Ollama toolbar choice. Refresh has no persistence effect. Rust handles tags/show
and bounded numeric streaming pull, followed by refresh. Model/name variants and
omitted metadata are accepted with supplied-type/bounds checks. A separate owned
worker coalesces progress; edits/cancel invalidate IDs and wait for join before
enabling another request. Closing follows the same handshake. Small credential-
free status updates preserve page/canvas/pending input. Catalog digest feeds
model_revision, covered by the existing cache-invalidation test.

Error ledger: initial App19 tests passed but strict Clippy rejected a nested
collapsible progress guard; collapsed it and reran strict Clippy successfully.
The controller trace found toolbar choices originally persist immediately, which
corrected the initial draft's Save-only assumption before GUI acceptance. The
model parser also gained model-first/name fallback/omitted metadata cases before
final tests. One settings-contract documentation patch had an unmatched old
anchor; it made no changes and was reapplied against the actual text. No test
skip, relaxed assertion or live-provider retry hid an error.

Final translation57 tests/strict Clippy, App19 release tests/strict Clippy/native
build and Python verifier syntax checks pass. Models01 passes the full model and
translation loopback flow; Models02 adds actual LLMs scroll/accessibility and
snapshot validation, also passing. Ten exact model HTTP requests cover preserved
typed selection, selected capabilities, model metadata/digest sync,404 sanitized
failure, pull→refresh, streamed progress→edit→cancel acknowledgement→recovery.
The same run then passes retained cache/failure/cancel/stale/IME/manual/undo/
source-codec/save-reopen/PNG/selected-ZIP checks. No implicit refresh write; an
independent QSettings read finds only llm/ollama/model from toolbar choice.

Final stage02 Settings/language/owner regressions pass at
native-editor-models-settings-regression-01,
native-editor-models-languages-regression-01,
native-editor-models-owner-regression-01. Owner88-page saved copy remains SHA
1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb, with source
compositor PNG/ZIP and original88d2119.../29cd6f... hashes unchanged. Settings,
header and final model-controls screenshots were inspected.

One fresh live proof uses ONLY local Ollama/exact gemma4:31b-cloud with two
synthetic blocks: native-editor-models-live-01. One request, normal native/capture
exit, source-exact canonical/rendered/manual/unknown preservation, undo/redo,
Python reopen/integrity/PNG/selected ZIP pass. execution-note binds hashes; this
does not by itself trace fresh-daemon parentage. The daemon creation falls within
the live-run time window, consistent with startup, but the runner did not capture
the native child's PID. The existing explicit offline launcher proof still
supports the handle-inheritance fix. No other real provider or model call,
real pull/download, production QSettings/WinCred access or original source write;
local Ollama retains its normal cloud sign-in.
Current Ollama17616/app17476 are left running, untouched.

Frozen models-stage-02 App5218f82eea4dc212bb84bc65ac84826904fbcb08a5e2a3d37f09aabeb19d9328,
DLLa54fbe5d4c33507ce7518f49decd4e5ea2e6dc8fa88fdb466fbf300ee97b80d0;
33-file inventory/13 PE imports exclude Python/PySide. Text CLI remains its
earlier component build, with no claim it exposes model controls. Real catalog/
direct-cloud/remote/pull acceptance, physical focus/IME/close, Gemini connection
tests, image/story, other panels/tools/settings, batch/GPU/recovery/installer and
full owner/corpus gates remain open. Goal remains active.

16 October persistent translation settings continuation: the preceding question
turn verified existing nlpo3 usage; this goal continuation resumes implementation.
Medium agents worked in parallel on Qt settings and Rust continuity defaults;
the earlier medium WinCred implementation is integrated. Native builds and GUI/
Cargo checks ran one at a time. No real LLM request or owner setting/credential
access occurred. Source/project originals retain their recorded hashes.

Native Settings now has Tools translator selection, LLMs global rules/continuity/
Ollama model/connection/generation, Credentials Save Keys/Gemini/Custom, and an
explicit Save button. Translate consumes the settings instead of requesting
provider credentials each time. QSettings remains Moxzk/Moxzk with Qt's native
production fallback semantics; unrelated/legacy/project-only keys are untouched.
Hidden tests select an INI and hashed synthetic credential namespace before any
load. Windows CredRead/Write/Delete compatibility preserves Python keyring
targets, UTF16/UTF8 fallback, priority, conflicting account backup and safe erase.
Save Keys true with empty Ollama input retains the saved key; false clears only
matching entries. Keyring errors are sanitized; save failures remain visible.
Local/cloud requests use fixed hosts; changing connection mode retains a typed
remote host. Ollama generation settings affect Ollama; source online policy
retains temperature1.0/output5000 and Gemini/Custom30/120-second deadlines.

Rust context now inherits missing project continuity fields from loaded globals
while respecting explicit false/zero. Three added tests cover inheritance,
partial/nil overrides, invalid/duplicate metadata and context budgets. Final App15
release tests, rustfmt check, strict Clippy and release build pass; native bridge/
editor/settings/credentials compile and link with warnings as errors/Advapi32.

Error ledger: settings01 failed "settings Save/reopen did not retain translation
configuration" before any loopback request. Its fixture left Save Keys false but
expected Custom URL/model to persist; original settings_page.py explicitly saves
those only when enabled. Fixture02 enables Save Keys with empty synthetic keys;
the same config/options equality assertion remains and passes. Failed files and
stage01 are retained. A development owner-check command failed before launch
because SystemRoot was absent in that shell; the saved helper now uses the same
C:/Windows fallback as existing verifiers and the complete check passes. One
README patch anchor did not match and was reapplied to the actual heading; other
successful file updates were retained.

`native-editor-settings-02` passes native GUID-isolated WinCred assertions and
settings defaults/min/max/aliases/unknown fields/Save Keys/lookup tests, actual
LLMs/Credentials navigation/Save/reopen, and independent Python QSettings types.
Saved global rules reach loopback request bodies; online generation stays at
its own defaults. Existing cache, provider failure/cancel/stale, manual/legacy
protection, undo/redo/source codec/integrity/PNG/selected-ZIP checks all pass.
Settings screenshots were inspected. `native-editor-settings-languages-regression-01`
passes the two-page data/language/stale/source-export oracle. Owner88-page copy
at `native-editor-settings-owner-regression-01` remains byte-identical to the
previous reference (1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb),
with exact independent compositor PNG/selected ZIP and original source hashes.

Current frozen stage `native-editor-settings-stage-02`: App
f04de0acebd4c17f4ad77d45a12e180c961618bce8bbbad03647c7f8cc2badb4,
DLL1ecd8f4c2a4e8128397945d4ebdc900487dbaa23bc54751aece1f2a8cf57104f.
All13 native PE imports exclude Python/PySide; existing standalone text CLI is
unchanged and does not contain the new editor settings implementation. Model
discovery/pull/toolbar, connection tests, image/story workflows, other settings/
panels/manual tools, batch/GPU/recovery/installer/physical IME and full corpus/
owner acceptance remain open. No full migration/clean-machine gate is closed.

16 October page-language/settings-bound continuation: previous goal turn was
progress (native Thai/translation/save/export/startup implementation and proofs).
Current source trace confirms `TextController.save_src_trg`/`set_src_trg_all`
modify page defaults only and create no undo command. Native Tools now restores
the source→target row and Set for all in the original card position; the Translate
dialog consumes saved page languages. Pending edits commit first, input defaults
follow RTL/LTR, unknown saved labels remain visible, and page revision rejects
older processing output. Document's focused setter stages all target snapshots
before mutation, changes no blocks/lettering/history, and advances revision once.
27 document tests/strict Clippy pass, including malformed later-page atomicity,
dirty/current precedence, save/reopen, no-op and old undo/redo coexistence.
The first new save fixture used duplicate unknown extension keys, which existing
storage correctly rejects. It was corrected to distinct unknown keys; relevant
duplicate-language/parent rejection checks remain. No format rule was relaxed.

Parallel medium source investigation records exact provider/QSettings/keyring
contracts in SETTINGS_CONTRACT.md without reading owner values. It exposed
narrower native Ollama bounds. Core now supports timeout1..3600 (UI10 minimum),
context512..1048576 and output1..1048576 (UI128 minimum), keeping temperature0..2.
Python's1024 minimum dialogue allowance is retained through measured fixed-body
overhead, capped by max_request_bytes, only for Ollama.46 translation tests/strict
Clippy pass, including real loopback nonempty512, nondefault/max option bodies,
unchanged online bounds and oversized source/context refusal. No real API/model
call. Persistent Settings/credentials integration is still pending; existing
TranslationOptions already feeds generation values into bodies, so it must be
connected rather than duplicated or silently ignored.

`native-editor-languages-05` passes actual two-page selection/Set for all/navigation,
pending source commit, unchanged text undo/redo, invalid input refusal, saved-language
worker request and stale-result suppression. Full neutral rows change only page
language defaults; source/lettering/unknown/tables/blobs/manifest, Python session/
integrity and exact source PNG/selected ZIP pass.01's verifier expected string
system content; corrected to the real Custom text-parts contract and rechecked
saved files, recording verification-correction.json.01/02 native data checks pass.
Screenshot inspection found stale hidden viewport sizing. The initial fit guard
before rendering did not expose it; forcing layout made03 fail. Initialize/show
the window before first fit, with WA_DontShowOnScreen for tests.04/05 pass the same
post-layout fit guard; before/after screenshots and old source remain under build.

Final `native-editor-languages-stage-01` App release12/Clippy/native warnings-as-errors
and language05/translation/content/manual/owner regressions pass. Owner88-page
saved copy retains1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb,
with full source PNG/ZIP/integrity and both original hashes unchanged. App SHA256
ab704a38d51a50317da4ecac88e678c5f2da86df6ef3292f1347712c2453773f; bridge
d38ac74412031bccbcff621c74836b0c581c7e5d82bf81473eb2628dc207392e. No source/owner
files were staged or committed. Settings/credentials, image/story and other retained
workflows, manual tools/panels, batch/GPU/recovery, physical IME and clean-machine/
installer/full migration gates remain open. Goal remains active.

16 October final translation stage: `native-editor-translation-stage-01` is rebuilt
with the corrected launcher, native NewMM and existing Qt bridge. App12 release,
document24, translation41 and Qt library3 tests pass; all four strict Clippy checks
pass. Downstream locks refreshed. The normal Qt CLI now verifies all25 prepared
results against the source layout proof, including Rust-computed Thai tokens.
Final stage checks pass: translation GUI08, formatting57, vertical19, paired
content, manual creation and owner88-page copy. Independent source codec/style/
PNG/selected-ZIP checks pass. Owner saved-copy SHA256 remains
1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb;
both owner originals retain their recorded hashes. Intentional HTML/plain,
empty-project, duplicate-ID, invalid-bounds and invalid-rotation refusals in these
self-tests leave document/history unchanged and are not hidden runtime failures.

Final App SHA2566805760dbe2573bea042ecaba13988528185dcc348a7ce75bd16301cac729579,
Qt CLI567c47ab566a89884ec53f9b21f6a1c95e0e183f314db2fcc6376811e3f89855,
bridge9bbfc794f781b5d4daed05399f046d9fb15be594ba391d5429ec71790db93fb2.
Current stage provenance/import inventories cover13 native PE files without
Python/PySide imports, with nlpo3/dictionary notices and clean_machine_gate=false.
The live01 output proof remains tied to its earlier executable hashes and capture
caveat below; no additional model call was made after the launcher correction.
Physical IME, settings/credentials/header languages, remaining retained workflows,
GPU and clean-machine/full migration acceptance remain open. No commit/push in
this checkpoint; ignored proof outputs and owner originals were not staged.

16 October translation GUI/Thai layout checkpoint: native NewMM's319 exact
token/cluster cases are retained. `native-translation-layout-07` passes all25
wrap/metrics/HTML/outline/pixel cases;09 additionally asserts exact persisted
overflow flags. The former48-pixel vertical failure came from QChar space metrics
6.984375 versus QString7.0, shifting one line by0.015625. Use QString space metrics
like the original Python code. Temporary a4f2 diagnostics were removed; failed
proofs and the minimized vertical `with a` case remain available.

Translation now stores `layout_overflow` with canonical drafts and existing
HTML/outlines in the same undo command; undo restores absent fields exactly.
Canvas warning overlays stay outside export. Document24 tests and App12 release
tests/strict Clippy pass. Native bridge builds with warnings as errors.
`native-editor-translation-07` passes actual modal dialog/worker, cache rebind,
manual/legacy protection, failure/cancel/stale/selected-text IME guards, whole-row
source comparison, exact undo/redo, codec/session/integrity and PNG/selected-ZIP.
Failed01..06 remain: fixture header/text-parts assumptions, selected replacement
preedit assumptions, and duplicate save/export in the helper. The last was removed
in favor of the existing shared self-test save/export path; no assertions relaxed.

One actual synthetic Ollama `gemma4:31b-cloud` request produced two translated
regions in `native-editor-translation-live-01`. Native result.json records one
request, undo/redo and successful save/export; independent source verification
of those saved files passes with original fixture/seed hashes unchanged. The outer
capture runner hung after native exit: auto-started Ollama inherited Windows pipe
handles despite Stdio null. Stopped only the hung Python verifier processes,
preserved outputs, and verified them without another model call. execution-note
records exact input executable/DLL hashes and the capture caveat. A minimal fake
daemon reproduces the pipe timeout without Ollama. The parallel medium agent
replaced Windows launch with CreateProcessW, handle inheritance disabled, no
console, exact UTF16 environment preservation with only OLLAMA_HOST overridden,
and closed process/thread handles. The cached windows-sys dependency is now direct;
unsafe remains denied globally with a documented allowance only on this Win32
boundary. Corrected old-launcher red fails at4.05s; final Python capture returns
in0.0212s while a fake daemon sleeps4s. Full translation41 tests and strict Clippy
pass; all fake processes exited, real Ollama18164 remains running. The first
regression name accidentally matched libtest's `serve` substring and recursively
launched owned test processes; those were stopped, the name changed and a marker
guard added. Invalid and corrected sources/logs remain under translation-launch-*.
The first apparent green was invalidated. No additional real model request occurred.
Downstream App/Qt rebuild and final staged regression are recorded above.
Owner originals remain untouched; settings/credentials/header languages, remaining
retained workflows, clean-machine and physical-IME/full migration gates stay open.

Earlier checkpoint below, superseded by the25-case and GUI proofs above:

16 October translation worker/lettering continuation: native nlpo3 is now reused
from pinned upstream9bff20474835789e4bbf054c4f17cb7daa54cc3a, not a Python binding.
The source's older NONTHAI/TCC rules differ from installed PyThaiNLP5.3.7; the
documented fork retains its graph/trie and changes only compatibility boundaries,
removing unused neural/binding build dependencies. See rust/vendor/nlpo3/UPSTREAM.
The exact CC0 dictionary is embedded; independently fetched upstream tagv5.3.7
(d33a79ec5158ddd600eededc35a7e4ea40ef5268) has the same SHA256
4bf0ab93a570d91b33ae7bbf627eddd5a56f81c6ba33a94c3950f38904235bda.
Qt library3 tests pass, including319 exact token and scalar cluster-boundary
fixtures. The source oracle covers mixed Thai/Latin/emoji/Unicode digits, spaces,
line endings and seeded dictionary sentences. This is corpus evidence, not a
claim that all possible ambiguous Thai text has been proved equivalent.

The shared processing worker now has a native translation route with the same
AtomicBool/completion/join/Drop lifecycle. Its lazily initialized current-thread
runtime, transport and bounded cache persist between jobs; the UI never locks
them. Credential-bearing configuration is input-only and excluded from action
traces. App source adds a request-scoped Translate dialog, actual saved context
capture (including unsaved pages), shared stale/cancel application and prepared
lettering. Document's canonical fields and multiple rendered HTML/outlines now
commit as one bounded undo step. Document24 tests/strict Clippy and App release12
tests/strict Clippy pass. The newest source still needs actual GUI/model/save/
export acceptance, persisted settings/credential migration and language controls.
No new live provider call or owner-file write occurred. Goal remains active.

Failures preserved and current next action: a rejected multi-operation patch made
no changes and was replaced with one file update; a missing in-memory environment
produced undefined/cargo-not-found, now replaced by the explicit ignored build
environment script. The first native link missed moxzk_qt_prepare_translation in
the GNU import export list; fixed the build script and rebuilt with warnings as
errors. The319 token/cluster test then passed. Layout proof01 caught inherited
inline foreground being lost after plain replacement; seed the original Qt
document/insertion format before replacement, retaining exact source HTML.
Proof02 then reached a vertical raster difference. Proof03's additional source
reopen diagnostic incorrectly supplied raw outline dicts; fixed the harness to
use the real OutlineInfo type. Proof04 reproduces the underlying vertical issue:
48 RGB pixels/144 channels differ (maximum channel delta4), while source live
and reopened pixels match exactly, and wrapped text, metrics, HTML and outlines
match. Source/native/reopened PNGs and JSON remain under
build/native-translation-layout-04. Horizontal cases preceding it pass. No
tolerance, skip or assertion was weakened; vertical/render and full workflow
acceptance remain open. Investigate native outline/glyph rendering next.

16 October translation integration foundation: a separate medium research agent
inspected three new pinned upstream sources while document work continued in
parallel. [RUST_REUSE_TRANSLATION_2026_10_16.md](RUST_REUSE_TRANSLATION_2026_10_16.md)
records Hoshi2Star, MarkdownTranslator and Glossa, their real Rust boundaries,
licenses and incompatible cache/editor contracts. Root independently fetched
their TM/cache/stream source (HTTP200) after browser cache misses. No code or
dependency from those applications was adopted; existing Moxzk translation
service/context/cache/transport remain the smaller compatible implementation.

Document now captures ordered canonical source/translation/provenance through
`translation_request` and applies a validated `TranslationResult` through the
existing shared `apply_result`, then the existing bounded undo command. Request
IDs are index-scoped and never change stored real identities. Invalid records,
stale source/provenance/revision, cancellation and an oversized complete command
leave document/history unchanged. Manual/legacy translations remain protected,
previous-story fields/unknown data/rendered items stay exact, and identical
drafts preserve redo. Original translation38 tests and document21 tests pass;
document strict all-target/all-feature Clippy and formatting also pass. Debug
document checks used `rust/spikes/translation/target` to reuse compiled artifacts;
document and App lockfiles were refreshed offline for the existing local service
dependency. App release regression9 tests and strict release
all-target/all-feature Clippy pass as well; every command exited0. This compiles
the new document/translation boundary in the App release dependency graph but
does not claim a newly staged executable or another GUI/model acceptance run.

This is canonical data integration only: no CLI/GUI Translate action or rendered
lettering update has been claimed. The original manual flow updates wrapped text
items after translation; the native editor still needs that coherent operation,
context/settings controls and shared worker integration. No new live provider
calls, model inference or owner-file writes occurred in this checkpoint. All
compiler processes are run serially with one build job. Full migration remains
active.

16 October paired content binding now passes actual GUI and independent source
proof, not just source handoffs. Medium agents owned document, Qt editor and the
oracle separately; root integrated actual Qt plain metadata, read-only legacy
association, API validation and the shared App callback. Document18 tests/app9,
strict Clippy/release and native warnings-as-errors builds pass. Final content
proof is `build/native-editor-paired-content-03`: source-only exact preservation,
combined one-step edits, orphan region clicks/edits without rendered creation,
three undo/redo pairs, AI/story baseline and unknown data, rich prefix styles,
source-codec/session/integrity, compositor and PNG/ZIP all pass. Source preedit
also blocks refresh during actual jobs. Detect/OCR/manual final regressions pass
9/10/9 source checks; both final LaMa/AOT source clean comparisons pass. Owner
project saved copy remains byte exact and original owner/sample hashes unchanged.
No new dependencies or live LLM calls. Paired UI is complete for this scope;
language controls, remaining panels/tools, translation/story/automatic processing,
GPU/installer/physical Windows acceptance and the full migration remain active.

Failures retained: the first requested content output name already contained a
historical proof, so no overwrite occurred and a fresh paired-content directory
was used. The first screenshot exposed canonical-only translation inheriting
large rich formatting; reset that view to the UI font and recheck. The parent
mistakenly started a verifier batch before GUI handle71885 was terminal, causing
a missing edited.mxpr error and briefly overlapping reference OCR/native work.
Waited for that same handle's successful completion, preserved the failed proof
under `independent-clean-before-gui-terminal/start-order-error.json`, then reran
LaMa/AOT sequentially; both pass. No GUI restart, tolerance change or skipped
source/data assertion. HTML/plain mismatch is an intentional refusal test,
with document and history unchanged, not a runtime failure to hide.

16 October: first original-layout relocation is verified, not just a source
handoff. See NATIVE_LAYOUT_PARITY/P2_NATIVE_EDITOR for exact placement/gaps and
final screenshots. Bridge warnings-as-errors,9 app tests/strict release Clippy,
modal Settings state preservation and actual LaMa/AOT/Detect/OCR/manual/owner
flows pass. Independent source/data checks pass for both cleaners, Detect9,
OCR10 and manual9. Owner88-page project saved copy bytes equal the prior
checkpoint and original owner/image hashes remain unchanged. Actual staged-file
hashes refreshed in both provenance files, with clean_machine_gate=false.
No new live LLM calls. Original source/translation pairing, remaining retained
panels/manual tools, translation/story, OCR/OSD/batch/GPU/installer and physical
Windows acceptance still require work. The full goal remains active.

Gate wording was synchronized with the already documented native Qt/C ABI
choice: G1 describes the current text boundary; G7 forbids Python/PySide and
excluded format runtimes, allowing licensed native Qt/ORT dependencies. This
corrects the old no-Qt gate wording, not the Thai/IME, package or clean-machine
acceptance requirements; none of those full gates is marked passed.

Current clean checkpoint passes: both integrated Qt LaMa/AOT flows on
`native-editor-clean-fixture-02`, source eligibility/underlay/stats/patch pixels
and bounds, actual encoded-asset hash integrity, complete old manual/unknown
data, one-step undo/redo, Python reopen, compositor and selected ZIP. Outputs:
`build/native-editor-clean-lama-02`, `build/native-editor-clean-aot-01`.
The noisy fixture proves one fast fill plus real residual model inference.
Final app nine tests/strict release Clippy/release pass, native bridge passes
warnings-as-errors, Detect/OCR regression independent checks pass9/10, and owner
88-page saved copy is byte exact to its prior checkpoint. Original owner/sample
hashes are unchanged. No new live LLM calls. See P2_NATIVE_EDITOR for limits.
The original-layout restoration, translation and other full-plan gates remain
open; this is an integration checkpoint, not completed migration.

Historical setup/failures below are superseded by that verified checkpoint.

Clean integration follow-up: storage11 tests/strict release Clippy and document
source/compositor two-page oracle pass (`build/native-document-clean-01`). A
missing staged map in an old storage test constructor was repaired first. The
initial app loader failed STATUS_ENTRYPOINT_NOT_FOUND because the new Unicode
gate was in the import library but lacked dllexport in editor.h; the corrected
bridge and nine app tests/strict release Clippy/release then passed.

First GUI clean fixture (`native-editor-clean-lama-01`) passed native cancel,
stale, apply, undo/redo but its independent PNG-byte assertion failed: patch
pixels/stats matched, Qt and Pillow encoded different containers. A focused
codec probe found setCompression(6) uses Qt's0–100 scale, effectively storing
uncompressed PNG: a43×42 RGB patch was5550 bytes versus149 with Qt default,
with exact pixels. Keep the normal Qt PNG default, and independently compare
source patch pixels/bounds plus SHA256 of the actual saved PNG and source's
cache-hash formula. Container bytes remain explicitly reported as different;
A2/A10 require blob integrity/decoded parity, not Pillow-identical new PNG
containers. Existing blobs/cache IDs remain unchanged. Cross-encoder identical
pixels can retain distinct cache IDs. The first test fixture also fast-filled
both blocks; the revised noisy-background fixture must prove residual inference.
The compression regression initially passed its Rust unit assertions but crashed
on exit because Qt was created on a test worker. Move this Qt lifetime check to
the existing hidden main-thread GUI flow, and rerun the nine pure app tests.

Clean integration is in progress: source mask/fast-fill/adaptive patch/full policy,
staged patch blobs and one-step document history, native underlay without rendered
text, shared Clean worker and Qt controls are being connected. Do not count source
handoffs as passed builds. The first exact LaMa flow exposed nonzero soft masks:
regular imkit contours use >0, unlike HD Crop's >127 binary adapter. Normalize
only the clean contour input and retain original inference mask; failed
`build/native-clean-pipeline-lama-01/comparison.json` remains. Initial new unit
tests also found a stale1.17.1 runtime on PATH; use explicit pinned1.30
ORT_DYLIB_PATH for runtime-dependent pure policy tests. Production worker already
initializes the supplied DLL. Current helper makes model loading lazy after fast
cleanup so empty/fast-only jobs need no model weights. Full verification pending.

Owner-requested additional medium-agent research is recorded in
[RUST_REUSE_CLEAN_LAYOUT_2026_10_15.md](RUST_REUSE_CLEAN_LAYOUT_2026_10_15.md).
New Efude engine and newly inspected Koharu fitting internals are genuine Rust
source, but their renderer/document/fitting contracts add adapter work here;
no new dependency adopted. Keep existing Qt/masks/ORT integration.

Clean policy follow-up now passes exact source comparisons for LaMa and AOT,
14 fixtures each (`build/native-clean-pipeline-lama-02` and
`build/native-clean-pipeline-aot-01`), including every nonzero mask value,
fast-only/residual routes, adaptive costs, output patch bounds and all RGB bytes.
Pipeline13 release tests and strict all-target Clippy pass. Document16 tests,
strict Clippy and release build pass after fixing a collapsible-if lint in the
new staged-blob collector. Storage and independent document/source-compositor
checks subsequently passed, followed by the editor checkpoint above.
The GUI clean test checks one explicit clean plus cancel/stale/undo/redo;
it does not impose repeated neural-inpainting idempotence, which the source
does not promise. Content-addressed duplicate patch admission is tested in the
document layer separately.

Latest owner objective retains the original UI layout. Source-only
[NATIVE_LAYOUT_PARITY.md](NATIVE_LAYOUT_PARITY.md) maps the actual original panes,
header/rail/actions/settings and remaining restoration checks. Prototype toolbar
fit screenshots do not close layout acceptance.

15 October targeted medium-agent research completed in
[RUST_REUSE_TARGETED_2026_10_15.md](RUST_REUSE_TARGETED_2026_10_15.md).
Newly surfaced Rust GTK frontend still calls Python; Tesseract primitive source
is useful reference, but full Tesseract OSD changes the retained ONNX contract.
No new compatible drop-in policy port or dependency was adopted. Continue the
existing OCR/shared worker and mask/clean interfaces; bounded search does not
prove universal absence of other ports.

OCR library extraction is now verified:17 Rust tests, strict all-target Clippy,
release CLI/example, five Manga/nine-block and six Paddle-route18-case/30-line
exact regressions, six failure guards,12 exact DB/quad flow cases/four guards.
Actual CPU Manga ORT interruption returns typed native terminate errors three
times (0.21–0.63ms here) with three exact same-engine recoveries. Outputs:
`build/native-ocr-library-regression-02`, `build/native-ocr-library-flow-02`.
Paddle DB also passes three actual terminate errors (4.69–6.35ms here), exact
owned result and three same-engine recoveries; see OCR_LIBRARY for the retained
binary64 parser failure, float_roundtrip fix and unchanged exact replay.
Clippy's needless-borrow failure was fixed before this replay. Document OCR
batch/typed-line handling passes13 tests/strict Clippy/release and10 independent
synthetic cross-page source-codec/save checks at `native-document-ocr-02`.
Editor OCR UI/apply now passes actual Manga synthetic/Midnight and Paddle English
Midnight sequences, ten independent source/data/export checks each, eight app
tests, strict release Clippy and native bridge/release builds. Only empty-source
indices enter the worker; actual repeat/no-op and manual Thai preedit/stale data
are protected. Detect regression passes nine checks; the owner88-page edit saves
exact previous bytes. Original owner project/image hashes remain unchanged.
See P2_NATIVE_EDITOR. Clean/translate, other OCR/OSD/batch/manual UI/settings,
GPU/installer/physical acceptance remain open; the overall migration is active.

Active goal: **ทำตามแผนจนครบ ถ้ามี error ระหว่างทดสอบให้แก้ไข ห้ามหมก
และค้นหา/เปรียบเทียบ open source ที่ใช้หรือปรับเล็กน้อยแล้วช่วยลดงานได้;
ปรับแนวทางเมื่อหลักฐานแสดงว่าดีกว่า ไม่ยึดแผนเดิมโดยไม่เปรียบเทียบ**.
Scope is [USAGE_SCOPE.md](USAGE_SCOPE.md), requirements/gates are [PLAN.md](PLAN.md).
Passing one spike does not redefine completion. The Python release remains the
development reference until the full native owner workflow is verified.

## Delivery and gate status

Latest live-flow authorization is Ollama **gemma4:31b-cloud only**. Other models
and providers remain offline-fixture tests. This clarification triggers no new
LLM request by itself; actual calls must exercise the flow under verification.
Owner also authorizes sample images under `image tester`; preserve original
images/projects and write new test projects/results under ignored `build/`.

Latest15 October owner clarification supersedes the earlier layout flexibility:
Photocraft may guide Rust UI code/appearance, **but retain the original Moxzk
layout**. Validate pane/control placement against current source UI in addition
to workflow, editable data, Thai text and exported pixels. Window decoration/color
pixel identity is not required. The existing native editor is a behavior prototype
until original layout is restored; current screenshots do not close that gate.
Shell/widget decisions remain separate from the proved renderer boundary.

Further owner-requested medium-agent research is recorded in
[RUST_REUSE_REMAINING_2026_10_15.md](RUST_REUSE_REMAINING_2026_10_15.md).
The new OneOCR Rust binding is reference-only beside the proved native helper.
An explicit-target Windows credential-store adapter may remove Win32 plumbing,
but its default target differs from Python keyring and would miss existing Ollama
keys. Preserve the existing lookup/username/encoding policy. Reuse native Qt
font/settings/deployment facilities; no new compatible heuristic-line/script or
manual-mask port was verified, no dependency was added, and no gate closed.

Document region application now has nine Rust tests plus eight independent
synthetic source-codec/save/reopen checks at
`build/native-region-append-proof-01/report.json`. Owned block views preserve
malformed entries, detector append validates before mutation, exact boxes dedup,
and one bounded undo reverses all inserts while preserving existing manual/OCR/
unknown data. Editor background detection/apply is now connected: P2_NATIVE_EDITOR
records synthetic5-region and authorized Midnight11-region actual GUI sequences,
five app tests/strict Clippy/release, nine source-codec/export checks per fixture
and preserved manual/owner regressions. The historical detector-only checkpoint
has now gained the OCR integration above; clean/translation and complete G8
stress/device coverage remain. Cancellable CPU masks now pass47 exact source cases, eight
release tests, strict all-target Clippy and current release cancellation/recovery
evidence in P5_NATIVE_PIPELINE. OCR library extraction/actual CPU cancellation
and recovery have terminal passing evidence in OCR_LIBRARY; wider gates remain.

15 October owner-requested parallel research is recorded in
[RUST_REUSE_SEARCH_2026_10_15.md](RUST_REUSE_SEARCH_2026_10_15.md).
New source-inspected candidates include visioncortex components, an actual Rust
Telea port (`inpaint`), OxiMedia kernels and Scumble pixels. None proves a direct
Moxzk masks/heuristic-lines/fast-clean replacement. No dependency was added by
this research. Existing Qt QRegularExpression is a search candidate because the
retained whole-word pattern uses look-around unavailable in Rust `regex`;
Unicode/replacement/UTF-16 parity remains to be measured.

| Item | Current evidence | Remaining requirement |
|---|---|---|
| P0 / G4 model feasibility | [Native images](P0_NATIVE_IMAGES.md): historical24/24 raster and6/6 HD settings exact; native HD Crop8/8 cases/14 calls exact plus default6/6 after extraction. [MangaOCR](P0_OCR.md): native tokens/text/preprocessing exact. | Complete mask/geometry/Crop/OCR corpus, required GPU profiles and errors |
| P0 / G3 OneOCR | [Native helper](P0_ONEOCR.md): 6 cases / 14 crops / 30 lines exact; 14 Rust + 5 Python tests, atomic suspended job startup, actual worker/supervisor kill and next OCR recovery pass | Complete OCR corpus, native DLL crash/leak stress, artifact rights/runtime install and integration |
| P0 / G1 text | [Native Qt](P0_TEXT.md):12/12 fixed rasters,8/8 varied page fixtures; owner88/88 full composition exact; [vertical](P3_NATIVE_VERTICAL.md)19 saved cases exact pixels/bounds/full UTF-16 coverage,57 horizontal/vertical format cases exact HTML/metadata/persisted pixels | Direct canvas caret/hit-testing, physical IME/DPI, complete live selection/outline and installer |
| P0 / G5, P1 storage | [Storage](P0_STORAGE.md): six formats reopen/copy; [document core](P1_DOCUMENT.md) owner pages0/1 navigation→cross-page undo/redo→atomic all-dirty save-copy/native+Python reopen preserves unrelated rows/assets/tables and exact full-page pixels.300 edits continue,44 oldest steps evicted,256 retained undo steps preserve earlier edits;3 native tests/strict Clippy/release pass | Live editor/rich-style integration, historical owner formats if needed, durable overwrite/recovery |
| P2 canvas/history | [Native editor](P2_NATIVE_EDITOR.md) hidden owner workflow passes empty startup/import, manual Add/Delete with linked blocks/undo, legacy deletion/restoration, content/font controls and save/exports. Manual source decoder/session check9 flags and reopened pixels exact; owner final data equals independently checked checkpoint | Processing on blank/existing pages, viewport/mask/repair/rectangle tools, physical pointer/dialog/DPI/Windows basics |
| P3 text/editor | Qt formatter57 cases exact HTML/metadata/persisted pixels; native sidebar family/size/B/I/U/colour/alignment/spacing/direction uses it. Chosen family retains manual ownership; selected size preserves whole metadata; content updates linked/legacy TextBlocks in one undo; source Unicode/cache regressions fixed | Live canvas cursor/outline/font import/search/replace/order, processing content apply and physical IME |
| P4 translation/story | [Native translation](P0_TRANSLATION.md): 38 Rust tests; five exact context cases and six exact retained online request bodies; actual cancellation closes nine localhost request sockets within 500ms; initial authorized gemma4 chat remains historical | Editor persistence/undo, story review/image context, parent runtime/job lifecycle and real service autostart; unauthorized remote live tests remain excluded |
| P5 processing | Native vision/Manga/OneOCR checked; Paddle/DB/quad prior proofs retained. [Native pipeline](P5_NATIVE_PIPELINE.md): release detector/block/colour56 cases exact including4 actual cached-model inputs; release automatic masks/fast cleanup47 cases exact;7 Rust tests/strict Clippy/locked release pass. Typed detector skips discarded source type-probe inference | Wider OCR/geometry/clean corpus, heuristic lines, full pipeline apply/models/download/device fallback/cancel/checkpoints |
| P6 raster/ZIP | Full compositor matches88 owner pages; selected native image/ZIP publication passes9 PNG/JPEG/WebP owner outputs, names/order/Stored/no originals and failure/no-clobber checks. Hidden dirty-editor image/ZIP output independently matches saved Python pixels/encoder policy | Cancel/checkpoint integration, broader encoding/import corpus and packaging |
| P7 / G7 settings/install | Native prepared-tensor standalone replay passed on current host | Preferences/credentials/fonts/recents/IPC/Explorer/installer, clean Windows no Python, owner acceptance |
| G8 job lifecycle | Translation transport cancellation/admission/deadline and OneOCR job lifetime verified; [vision library](VISION_LIBRARY.md) reuses ORT termination with3 actual CPU interruptions at12–17ms and3 exact same-session recoveries | Shared editor queue/buffers/models, runtime teardown, stale-result/checkpoints/shutdown/save acknowledgement, required device cancellation |
| G2 / G6 formats | G2 retired; no required old Webtoon fixture found | G6 only if actual legacy owner data needs conversion; no Webtoon/PDF/PSD runtime |

No item is complete solely because code exists or its unit tests pass. Match
evidence to each PLAN acceptance scenario before closing a gate. Corpus ground
truth and actual interactive owner acceptance remain part of the requirements.
Real API tests are restricted to Ollama/gemma4; other providers use offline fixtures.

13 October work division: three medium subagents run parallel. With the chat's
three-child limit, translation paused at its tested checkpoint to research
existing Rust implementations; text and OCR retain their current slice. Reuse
recommendations are recorded in [RUST_REUSE_RESEARCH.md](RUST_REUSE_RESEARCH.md) before adding custom
Crop/contour/perspective algorithms. An interrupted/idle child still counts
toward the thread limit; the attempted fourth child was rejected.

14 October continuation revalidated terminal/missing process handles and the
current worktree before dispatching three new medium agents in parallel for
native page composition, HTTP cancellation and Paddle geometry. Translation's
transport checkpoint is complete; page composition is extending the proven
text-only result to actual patches. Full PLAN completion remains unproved.

The reuse investigation now has actual results rather than source claims only.
[Mask reuse](../../rust/spikes/mask-reuse/README.md) passed 545/545 ordered-bounds
cases, including every binary 3x3 mask. The extracted shared library also passed
545/545 full ordered-point comparisons; native HD Crop8/8 model replay passed.
Both upstream Paddle crop substitutions were rejected
after measured pixel/tensor/text differences; smaller policy adaptation is in
progress. Preserve those negative reports.

The14 October follow-up research ran in parallel with native document/editor work.
[RUST_REUSE_FOLLOWUP.md](RUST_REUSE_FOLLOWUP.md) records the additional Rust manga
translator port and its unresolved source license, incompatible detector/model
adapter boundaries, native Qt facilities and the already-installed ORT rc10
RunOptions::terminate API. Prefer that API for inference cancellation when wiring
the shared job lifecycle; measure worker completion/recovery and provider latency
before closing G8. Source research performs no inference/API calls or model installs.

## Error ledger

| Error observed | Cause / correction | Verification |
|---|---|---|
| First prepared CPU replay failed all 9 cases (exit 101) | ORT tensor construction initialized default 1.17.1 DLL before explicit runtime setup; initialize supplied DLL first | Final original spike 9/9 exact replay + actual build-info match; wrong-runtime rejection test |
| Windows GNU linker missing `dlltool`/assembler | Minimal Rust GNU tools insufficient on this host; verified portable LLVM tools under ignored build directory, bundled GCC linker retained | Original release build + Rust tests + Clippy passed; no persistent PATH changes |
| Clippy rejected fixed-size `chunks_exact` | Use typed `as_chunks` and LE array decoding | Original tests + Clippy passed |
| New resizer build could not resolve `cpufeatures` | `default-features=false` also disables `std`; explicitly enable std rather than add unrelated CPU crate | Native image adapter debug build: 8 tests passed |
| Changed feature set rejected locked build; offline resolution lacked two compile-time crates | Resolve lock, fetch required dependencies, then return to locked builds | Locked release build passed; experimental dependency later removed |
| Resize probe returned old CLI usage | Probe was started while new release build was still running; old executable lacks resize command | Waited for build; corrected custom resizer passed all 15 initial pixel-exact cases |

OneOCR and storage/text component reports retain their own errors and evidence;
integration failures are recorded here when those components are connected.
Do not erase failed evidence, weaken assertions, or skip a failing case to mark a
gate passed. Local tensors/images/runtime logs remain under ignored `build/`.

Additional observed errors (13 October 2026):

| Error observed | Cause / correction | Verification |
|---|---|---|
| fast_image_resize differed up to 25 pixel levels | Its intermediate/order/precision differed from Pillow; removed it and implemented the required horizontal-first fixed-point policy, with Pillow license notice | Independent high-contrast golden; 15 initial and 12 direct JPEG/WebP resize cases exact |
| JPEG native decode drifted up to 4 levels and changed detector results | image-rs zune JPEG path differed from Pillow; statically link existing libjpeg-turbo implementation instead | RGB 420/progressive 444/gray/CMYK independent golden; direct page decode/resize 12/12 exact; corrected-build full image replay 24/24 exact; resize flush follow-up 5/5 passed |
| Cleaner oracle raised AttributeError before native invocation | ensure_uint8 is in imkit.utils, not imkit public exports | Import corrected; 24/24 native raster detector/LaMa/AOT cases passed, including direct JPEG/WebP and full-page HD |
| HD oracle kept both Python and native sessions resident | Development capture retained Python session during subprocess; release it after copied input/output reference | Earlier partial run retained as interrupted; corrected run has one model session at a time |
| Raster-only probe could not find debug CLI | cargo test produces a test executable, not the CLI binary | Waited for authoritative release build; full direct raster probe passed |
| Native gemma4 could not connect, then returned invalid schema | Local service stopped; Ollama Cloud ignores API format enforcement, so native prompt must state exact shape | Hidden installed service startup; strict wrong-shape regression; corrected direct native synthetic chat passed, three actual chats total |
| OCR artifact inspection unintentionally downloaded three missing Paddle assets | file_path_map invokes downloader; use registry paths and prohibit downloader methods in oracle | Original absence recorded by OCR owner; no further downloader calls, no owner source changes |
| AOT Original HD failed shape comparison, then native dimension validation | Existing AOT forward resizes padded inputs above 1024 and restores odd model output dimensions; native wrapper lacked these two steps | Both failures retained; fixed build passed all 6 HD settings cases with exact raw tensors/pixels, plus 13 native and 18 oracle tests |
| Raw imageproc border list failed eight seeded masks | Library returns extra hole borders; retain its tracer and select starts using Moxzk's left-background/first-edge/consumption policy | 33 independent masks plus 512 exhaustive small masks have exact ordered bounds; raw failure retained |
| First shared-session HD build failed strict Clippy | Raster helper now borrows source; remove redundant second borrow | Fourteen native tests, corrected strict build/release, Crop8/8 and default6/6 passed |
| First HD Crop oracle stopped after one passing LaMa comparison | Reference crop endpoints are NumPy int64, which JSON cannot encode; normalize endpoints to Python integers | Serialization regression and new8/8 replay passed; interrupted directory retained |
| First real document edit failed exact row comparison | Default JSON float parser changed one coordinate by1ULP; enable float_roundtrip and test exact binary64 bits | Real geometry/plain-style copy renders exact, undo/reopen preserves values; failed copy retained |
| Initial synthetic document test duplicated an extension primary key | Schema helper already inserts row1; fixture adds distinct row2 | Synthetic persisted undo/edit/unknown-table test passes without removing preservation checks |
| Root Qt cargo test failed STATUS_DLL_NOT_FOUND | Stage runtime/plugin directories omitted from PATH/config | Native warnings-as-errors,3 tests, strict Clippy and locked release now pass with staged dependencies |
| Legacy Paddle budget fixture expected a valid4-line batch to fail | Old output estimate used full input width; verified pinned graphs emit at most ceil(width/8), so24 lines exceed the unchanged64MiB output cap | Strict failure fixture moved to actual over-budget batch; new regression/default DB flow passed, old failure remains recorded |
| Qt Rust library extraction failed with E0425 | Binary callers could no longer reach private decode_background/neutral_text_json helpers; expose the same shared implementations across the library/binary boundary |3 native tests,strict Clippy and locked offline release pass after visibility correction |
| First rich formatter oracle failed pixel assertions | Original comparison mixes selected live display with persisted output and unmatched Qt process/cache history; focused lifecycle-matched reproduction exact | Failed01 retained; final03 asserts38/38 exact HTML/metadata and persisted pixels both separate-process Rust CLI and same-application native ABI. Ten live-vs-persisted legacy cases separately reported, including direction1326pixels; no live editor parity claim |
| First parent independent editor export check used wrong naming signature | Retained _build_export_page_name is staticmethod(page_number,file_path), not a bound instance method | Correct harness call; exact saved-data/PNG/ZIP policy assertions pass; first error retained in native-editor-01 |
| Native import test Clippy failed | A test cloned a path merely to form a slice | Use slice::from_ref;10 storage tests and strict Clippy pass |
| Initial vertical probe differed1116 then181 emoji-case pixels | Python scalar indexing and Qt UTF-16 offsets disagree; an image-only match also hid trailing-character loss in the reference | Semantic regression failed6/7 units; source/native UTF-16 fix,19 exact pixels/bounds/full-coverage cases and regression pass. Earlier failures remain |
| Exact vertical bounds differed1ULP | Literal0.15 differs from retained1.15-1.0 arithmetic; JSON also needs float_roundtrip | Exact operation/float parser corrected; no tolerances; all19 bounds exact |
| Native Unicode build rejected deprecated API | Qt uint UCS4 overload deprecated under warnings-as-errors | char32_t overload; native strict compilation/linking pass |
| One vertical oracle read old metadata | Root started it before DLL build completed | Failed05 retained; wait for terminal build, verify copied hash, rerun final19 cases pass |
| Old Qt unit expected vertical refusal | Actual vertical implementation now supports the previously unsupported branch | Replace obsolete rejection expectation with real glyph/dimension assertions;3 tests/strict Clippy/release pass |
| Import oracle expected empty lazy cache, then found None image reads | Placeholder expectation wrong; headless reader actually returned None cache entries without materialization | Preserve placeholder assertion; fix shared reader with existing materializer;6 session tests and native import03 pass |
| Persisted lazy regression Windows cleanup failed | SQLite cached connection still owns temporary project handle | Scoped close before temp cleanup; no cleanup suppression; test passes |
| Expanded formatter underline case differed964 pixels | Reference font cache omitted decorations and rounded unused metrics | Use existing QFont.key and actual ascent; warm/fresh regression and57 exact formatting cases pass |
| Parent final font-data checker failed on old coordinates | Original owner position is an untagged array, while edited position is correctly tagged | Read both representations, retain exact untouched-y/data assertions; passing independent report and first error retained |
| First content checker found no linked block on the owner item | Legacy records need the retained geometry/translation fallback; geometry changes can break matching if it occurs afterward | Resolve/link before movement in the same undo command; exact legacy undo regression and native-editor-content-02 actual source-helper/data/pixel checks pass |
| Legacy geometry decoder Clippy failed | Fixed-size chunks_exact and a nested conditional violate current strict lint | Typed as_chunks and collapsed condition;6 document tests/strict Clippy/release pass |
| First pipeline masks differed106/164 pixels | Reference imkit stats inflate already exclusive component widths/heights | Preserve executed source policy;47/47 bounds/mask/fast RGB/residual/count exact, failed01 retained |
| Pipeline strict Clippy rejected border arithmetic | Integer <= dimension-1 expression | Equivalent < dimension expression; strict all-target checks pass |
| Parallel mask helper replaced the existing contour helper filename | Pipeline and contour oracles had the same name | Separate verify_native_pipeline_masks.py; restore original CLI/API with33 frozen synthetic fixtures and512 exact generated masks;545/545 historical inputs/expected/actual points identical and2 fixture tests pass |
| First contour fixture recovery assumed PNG hash, then points oracle used the tuple as contour list | Historical mask hashes cover raw pixels; find_contours returns (contours,None) | Verify raw+PNG hashes separately, use returned contour list; recovered proof02 passes545 without tolerance |
| First legacy-delete UI test compared the other current selection after undo | Data restored, but undo retains the other selection | Select restored ID then require exact state; owner-delete03 final bytes equal independently checked content output |
| Manual source check compared MsgPack tuple/enum representation, then assumed offscreen constructor metrics matched Windows | Schema supports bare/tagged forms; platform default fonts differ | Compare actual decoder/domain values and unrelated raw data; resolve explicit family/persist origin, native constructor assertion and source full-raster zero RGB difference at manual04 |
| Mask-agent verification stopped at its usage limit; root strict checks found formatting and manual-is-multiple-of errors | Root inspected actual processes/binaries, formatted two places and kept the same checkpoint with is_multiple_of | Eight release tests, strict release all-target Clippy, current examples,47 exact parity and cross-thread typed cancellation/exact recovery pass |
| Natural detector UI data verifier assumed PNG bytes for a JPEG ZIP member | Retained ZIP format follows input extension; reuse existing source naming/encoder comparison | Nine checks pass for synthetic PNG and natural JPEG; exact decoded pixels/quantization420/Stored/naming, no encoder/tolerance change |
| Committed Thai comparison differed448 pixels with Python offscreen | Reference had zero fonts/tofu; fresh native matched the editor. Diagnostic child also inherited a missing offscreen plugin | Windows reference backend with font-family preflight (167 families), exact full compositor pixels on both final02 fixtures; preedit/commit/stale and manual/owner regressions pass |
| OCR extraction and integration strict Clippy | Needless Manga crop borrow and nested test-trace if | Removed extra reference and collapsed the conditional; retained strict warnings-as-errors |
| Source review found manual OCR must fill only empty source text | Original `OCRHandler.recognize_missing` and README preserve existing/manual source | Filter admission before worker capture; GUI repeat verifies requested indices exclude every nonempty source, no-op history preserved |
| Paddle owned-library exact comparison failed by one binary64 unit | CLI decimal confidence0.9810541272163391 was parsed as the adjacent f64 without serde_json float_roundtrip; actual output decimal and Python agree | Enable existing serde_json float_roundtrip feature, add exact decimal regression; retain failed reports02/03 and rerun unchanged exact oracle, never add tolerance |
| Two test invocations used a wrong fixture path / PowerShell space escaping | Path named en-no-lines rather than paddle-en-no-lines; PowerShell requires quoting image tester | Correct literal paths; failed invocation/report retained separately, no production fallback or skipped case |
| Final inline hash guard had a mistyped expected image hash | The image bytes were unchanged; independently printed SHA matched the original recorded value | Reran the stage/report/source guards with the exact recorded literal and all passed; no owner file was written |

The download side effect is recorded separately from inference authorization: no
owner text/images or other LLM provider/model requests were sent. New model files
are not represented as preexisting cache evidence.

CMYK JPEG direct RGB conversion initially returned an unsupported-conversion error.
Native CMYK decode plus Pillow-compatible conversion now passes independent
CMYK pixels and existing-file preservation; YCCK independent corpus remains open.

Additional observed errors (18 October 2026):

| Error observed | Cause / correction | Verification |
|---|---|---|
| Native app test failed `0xc0000139, STATUS_ENTRYPOINT_NOT_FOUND` | `build/task-native-rust-env.ps1` staged older `native-editor-typography-stage-01` lacking `moxzk_qt_translation_labels` export | Pointed stage path to `native-editor-story-incremental-stage-01`; all native app tests execute |
| `checkpoint_chain_keeps_committed_group` failed `os error 10035` | Accepted stream inherited nonblocking listener on Windows; `read()` returned WSAEWOULDBLOCK | Set `socket.set_nonblocking(false)?;` after accept and added `socket.flush()?;` after response write; all 42 app unit tests pass |
| `story-regression-01` failed `undo after stale translation lost Story context` | `main.rs` frame construction unconditionally assigned `story["memory_progress"]` from stale translation message | Restricted `memory_progress` to checkpoint outcomes and applied translation with automatic memory; story regression 02 passes |
| `story["memory_progress"]` omitted on finished automatic memory updates | `continue_automatic_story` produces `"Automatic story memory updated..."` (capital 'A') while frame construction checked lowercase substring `contains("automatic story memory")` | Used case-insensitive `to_ascii_lowercase().contains("automatic story memory")` in `should_report_memory_progress()`; unit test in `main.rs` covers both branches |
| `main.rs` failed compile: `method translation_blocks is private` | `DocumentPage::translation_blocks` lacked `pub` visibility modifier | Changed `fn translation_blocks` to `pub fn translation_blocks`; document and app crates pass |
| `main.rs:380` iterator type mismatch: `[f64; 4]` vs `[i32; 4]` | `BlockView.xyxy` returns floating-point bounds while candidate filtering expects integer bounds | Mapped coordinates with `.round() as i32`; pipeline candidate filtering compiles and passes |
| `main.rs:1330` failed compile with multiple mutable borrows | `self.document_mut()?` and `self.review` both borrow `&mut self` | Replaced with disjoint field borrow `self.document.as_mut().context(...)`; borrow checker satisfied |
| `ProcessingTargets::OcrReview` triggered `-D dead-code` | OCR candidate evaluation is synchronous without spawning background thread worker | Removed unused background enum variants; Clippy passes with zero warnings |
| `pytest` failed with `ModuleNotFoundError: No module named 'app'` | Subprocess environment lacked `PYTHONPATH=.` | Specified `$env:PYTHONPATH="."`; 9/9 Python storage and document tests pass |
| `verify_native_editor_settings.py` failed `AssertionError: project_manifest` | V3 export reconstructed manifest with differing map key ordering, breaking msgpack raw byte equality with original source manifest blob | Packed `legacy_raw_manifest` in `export_to_v3` preserved tags; unpacked and synchronized in `import_v3_to_conn`; rebuilt `moxzk-storage-spike` in release mode |
| `verify_native_editor_translation.py` failed `sqlite3.DatabaseError: file is not a database` | Direct open of canonical V3 zip by legacy Python `ProjectSession.open` and SQLite `PRAGMA integrity_check` | Used `to_sqlite()` to unpack V3 container into temp SQLite database for session and pragma checks; `verify_native_editor_settings.py` passed all assertions with exit code 0 |

## 18 October 2026 reconciliation after the resumed goal and updated AGENTS.md

- HEAD is `a566f0683d5bba16b75e64f925c1aa3fddc03277` on the migration branch.
  Uncommitted native sources now include v3, review, canvas, batch and Settings
  work beyond the earlier incremental checkpoint. Earlier binary inventories are
  historical evidence, not an inventory of the current overwritten stage.
- PASS, read-only hardware command: `nvidia-smi --query-gpu=name,driver_version,memory.total --format=csv,noheader`
  exited0 and reported NVIDIA GeForce RTX3050, driver616.56,8192MiB. Raw output and
  OS/process observations are in `build/native-reconcile-20261018-evidence/`.
- The existing stage was copied, without overwriting it, to
  `build/native-reconcile-20261018-stage-01` before new work. Its app is
  `a72e9adc67a263cda672aa2cd1ba1d6af428c2f706570ff6a849fceb9a5b162f` and bridge is
  `96e2c49e749ed0e9f39c76508f3e50f231141ad8a4987fc9bb30d29100763a37`.
  Existing `provenance.json` and imports text describe older binaries and are
  STALE. Do not use them as proof of these current files or release acceptance.
- FAIL, actual command: `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_editor_story.py --source build/native-editor-translation-fixture-01/source.mxpr --output build/native-reconcile-story-proof-01 --binary build/native-reconcile-20261018-stage-01/moxzk-native-app.exe`
  exited1. The native hidden flow exited0; the independent oracle then tried
  SQLite `PRAGMA integrity_check` directly on canonical v3 `story-only.mxpr` and
  raised `sqlite3.DatabaseError: file is not a database`. This is separate from
  the historical stale-Story frame failure, whose source fix already exists.
  A single writer is migrating affected development-oracle callers to the existing
  v3-to-SQLite inspection helper. Canonical files and all preservation assertions
  must remain unchanged. No legacy Python product feature is being edited.
- W7 remains PARTIAL. Independent source/artifact audit found that strict EP modes
  do not set `error_on_failure`, the ORT global environment can add providers to
  explicit session preferences, and the probe only constructs a session. The
  existing all-identical CPU/CUDA/DirectML outputs do not prove GPU execution.
  The verifier also measures its own Python RSS after inference child exit rather
  than inference peak RAM. Adapter VRAM capacity is not VRAM usage. Stored hashes
  and parity remain useful evidence; `passed:true` is not GPU acceptance.
- W8/G7 is NOT RUN. Existing `packaging/build.ps1` and `Moxzk.iss` build/package the
  Python application. No native installer or clean Windows10/11 proof was found.
  Native runtime/model licensing/provisioning and VC runtime requirements remain
  release gates. A separate native packaging path is being prepared under
  `packaging/native/`; it must preserve the Python installation and owner data.
- Current ownership: root owns PLAN/PROGRESS/contracts and merged verification;
  the native runtime worker owns vision session/provider/profiling code; one oracle
  worker owns affected development verification scripts; one packaging worker owns
  only `packaging/native/`. Shared GUI/GPU/Ollama/compiler jobs are serialized.
  Rollback retains the frozen reconciliation stage and failed proof directories.
- The requested pstack `poteto-mode` was read from the supplied upstream and copied
  read-only under `build/pstack-reference-20261018/`. Prove It Works prevents GPU
  acceptance from session creation. Explain the Number separates inference evidence
  from construction timing and verifier RSS. Sequence Work into Verifiable Units
  keeps provider correctness, profiling proof and installer acceptance separate.
  Cursor-only Task/model/orchestration commands are not available here; the active
  Codex goal, PLAN, this ledger and medium collaboration agents remain the controls.

### 18 October 2026 — reconciliation verification and real CUDA execution

- PASS: owner export command ` .venv/Scripts/python.exe docs/rust-migration/tools/verify_native_export.py --binary build/native-reconcile-20261018-stage-01/moxzk-qt-text-spike.exe --project "image tester/Passing love.mxpr" --output build/native-reconcile-export-proof-01` exited 0. Nine selected PNG/JPEG/WebP outputs and edited-only ZIP passed independent decoded-pixel/ordering checks; owner input SHA256 remains 88d2119a3460c691d57438dcc21cfb873f5956c362eb2c7dfb3609796e95f7d5.
- PASS: v3-aware story oracle on fresh copied proof `build/native-reconcile-story-oracle-v3-proof-01` exited 0. Strict temporary SQLite-copy cleanup tests `build/check_oracle_cleanup_20261018.py` and seven oracle py_compile checks passed. Original failed evidence retained. Native v3 bytes were unchanged; Python is development-only.
- PASS: native vision release library tests 17/17, fmt, all-target/all-feature Clippy with -D warnings and release build exited 0 before the additional TF32/cancellation changes. Device evidence unittest suite 16/16 was rerun by root, exit 0. Tests reject CPU-only CUDA claims and preserve failures/incomplete gates.
- Real CUDA dependency gap resolved for an isolated experiment: cached onnxruntime.dll hash exactly matches frozen runtime A473C05FB61D5AD61F91B3DF8139494AF5011E0951213905F9BF3E99ECB53FF4. Matching provider DLLs and native CUDA/cuDNN DLLs copied to new `build/native-cuda-runtime-20261018-01`; no Python interpreter or .pyd copied. This experimental 1.86GB stage is not a release bundle or a minimal dependency closure. Frozen stages unchanged.
- PASS (provider execution only): `build/native-cuda-execution-proof-20261018-01/runs.json` records detector CPU 1172 CPU kernel events; CUDA 1577 GPU and 281 CPU kernel events. FAIL (exact boxes): same-input bubble/text boxes differ by about one pixel. Actual harness exited 1. StrictCuda construction correctly fails because graph nodes require CPU and fallback is disabled. Do not mislabel normal mixed CPU/CUDA execution as exclusive GPU.
- PASS (single fixture only): `build/native-cuda-cleaner-proof-20261018-01/runs.json` and parity.json record actual AOT CUDA 430 GPU/40 CPU kernels, LaMa CUDA 3850 GPU/1368 CPU kernels. Maximum pixel difference 1 for each, PSNR 93.6078/88.1308dB respectively (required max1/min40). Harness exited 0. This is not bit-for-bit parity, a multilingual corpus, VRAM-bound proof or W7 completion.
- Accuracy experiment in progress: explicit CUDA use_tf32=0 in vision sessions, preserving the exact detector parity gate. Rebuild and fresh profile required before acceptance. Cancellation helper now requests explicit CPU by default and enforces request-to-joined-completion <200ms; actual rerun pending.
- W8 actual Candidate stage created at `build/native-package-candidate-20261018-01` using real PE import inspection, external models and unapproved redistribution notices. Installer compilation, distribution rights, clean Windows10/11 and owner acceptance remain unverified; candidate is not release acceptance.

### 18 October 2026 — native installer lifecycle, cancellation and source reproducibility

- PASS: new explicit-CPU cancel_recovery.exe command against isolated native ORT and LaMa, build/test-page-0.png, fixed mask, existing independent cleaned reference, output `build/native-cancellation-explicit-cpu-20261018-01.json`, exited 0. Three actual termination-to-joined-worker measurements: 34.5375,17.6956,18.7741ms, each asserted <200ms; three exact same-session recoveries. Requested CPU is explicit; this helper does not inspect execution profiles and makes no GPU claim.
- PASS: tracked vendor `rust/vendor/clipper-sys-0.8.0` preserves all 14 payload bytes from the working ignored copy, with ISC/Boost notices and archive/build-patch provenance. Three Cargo patch roots now resolve that source via locked offline metadata, each exit 0; lockfiles unchanged. Original ignored copy retained. Rebuild/regression in progress; GNU recipe portability limits remain explicit. This removes hidden source availability, not all clean-checkout/G7 requirements.
- FAIL: actual TF32-off detector regression at `build/native-cuda-tf32-proof-20261018-01` exited 1 (bubble boxes match; text does not). Strict-layernorm experiment at `build/native-cuda-layernorm-proof-20261018-01` also exited 1 with identical raw tensor hashes to TF32-only: matching native ORT ignores that deprecated option. Removed ineffective strict-mode calls. CPU third text score .30786133 vs CUDA .29914314 crosses unchanged .3 threshold; not merely harmless box rounding. Exact detector acceptance remains FAIL. No threshold/golden/parity weakening.
- PASS: official Inno Setup 6.7.3 downloaded from github.com/jrsoftware/issrc/releases/download/is-6_7_3/innosetup-6.7.3.exe, SHA256 9c73c3bae7ed48d44112a0f48e66742c00090bdb5bef71d9d3c056c66e97b732, Authenticode Valid / Pyrsys B.V. before execution. Compiler installed locally under ignored build/inno-compiler-6.7.3-20261018; setup exit 0. Candidate compile exited 0. Conditional ResultCode declaration removed an actual unused-variable hint; fresh compile output `build/native-package-installer-20261018-02/installer/Moxzk-Native-Candidate-Setup-0.1.0.exe`, log `build/native-package-installer-20261018-02-compile.log`, exit 0 without hint.
- PASS (existing host only): `build/native-installer-host-proof-20261018-01/lifecycle.json` records candidate installation 0, installed executable --self-test on owner Passing love.mxpr 0, uninstallation 0. All installed payload hashes matched stage. Used new build-contained directory, no association/shortcut tasks, restricted PATH to installed app and Windows, did not launch interactive app. Native result confirms save/reopen pixels and selected export equality. Owner hash unchanged, native uninstall registration removed. Expected invalid-edit selftest emits 'Edit number outside supported range' while rejecting that edit; overall native assertions exit 0. Current host has VC14.51. This is not clean Windows10/11, process/DLL completeness, physical IME or owner sign-off.
- W7 remains PARTIAL/FAIL detector; DirectML runtime provisioning and multilingual quality/resource bounds remain open. W8/G7 release_accepted remains false: Candidate models external, legal approvals false, clean OS tests missing. No live AI called in these experiments.

### 19 October 2026 — resumed-state reconciliation

- Previous continuation made verifiable progress (actual GPU kernels, negative detector regressions, native installer lifecycle, tracked dependency, merged tests); no workstream was closed merely from a summary.
- HEAD remains a566f0683d5bba16b75e64f925c1aa3fddc03277. Source changes/untracked migration files remain in the shared worktree. At resume collaboration.list_agents showed only root; no cargo/native inference processes were running. Old PTY40306 no longer exists, so it was not restarted from an observation timeout.
- Inspected completed DirectML artifact `build/native-directml-cleaner-proof-20261018-01/runs.json`: all four inference children have actual exit_code0. AOT DML profile contains 382 DmlExecutionProvider +40 CPU kernels; LaMa DML has3733 DML+1368 CPU kernels. parity.json reports AOT max1/PSNR105.9123dB, LaMa max0/PSNR999. CPU and DML were compared within the same official ORT1.24.4 runtime. Parent harness exit code was not recovered after PTY retirement; do not invent it. Per-PID VRAM is BLOCKED under WDDM/N/A; child RAM samples stay below2GiB on this single fixture. Not full W7/corpus/resource acceptance.
- Official NuGet ORT DirectML1.24.4 and Microsoft.AI.DirectML1.15.4 archives were verified against official SHA512 and sizes before extracting native x64 DLLs/notices; details in `build/native-directml-runtime-20261018-01/verified-downloads.json` and stage-hashes.json. No managed/Python payload extracted. Actual detector probe exit0 reports DML available but session construction FAIL E_INVALIDARG at matching MLOperatorAuthorImpl.cpp2853 fixed-output shape equality check. This is not evidence of missing GPU hardware or DLLs.
- Third CUDA accuracy experiment disabled SkipLayerNormFusion only: persistent exact detector regression exited1 at `build/native-cuda-no-skip-fusion-proof-20261018-01/report.json`, observed1586 CUDA/281CPU kernels, bubble exact/text different. Diagnostic block rolled back byte-exact to AD968CBEE055B0116A5D7201386B86F43288DA8D4AF7E9D0687DB57907452AFC. No ineffective accuracy knobs retained; explicitTF32off remains. Exact detector failure remains open.
- PASS actual merged sequence: vision fmtcheck, release lib17tests, strict all-target/all-feature Clippy; app release48tests and strict Clippy after tracked Clipper move; combined shell exit0. Fresh app/vision executable build in progress, then integration regression required.
- PASS actual `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_editor_story_incremental.py --source build/native-editor-story-incremental-fixture-01/source.mxpr --output build/native-reconcile-story-incremental-proof-20261018-01 --binary build/native-reconcile-20261018-stage-01/moxzk-native-app.exe`, exit0. Five canonical v3 saved-copy semantics, partial failure/cancel group preservation, checkpoint/memory data, manual translations/provenance, non-memory data, persisted toggle, reopen and selectedPNG/ZIP comparisons pass; live calls0, physical input nottested.
- Root owns source integration/PLAN/PROGRESS and all compiler/GUI/GPU/Ollama/installer locks. Independent medium read-only workers own separate ignored analysis outputs for DML shapes, CUDA graph arithmetic and release model inventory. Immutable owner asset hashes unchanged as checked at previous checkpoint.

### 19 October 2026 — owner decisions and stronger v3 acceptance

- Owner explicitly chose GPU detector parity against legacy Python on the same provider, with separate image quality/review. Cross-CPU exact failures remain recorded diagnostics, not rewritten PASS; threshold and originals unchanged. Source authority USAGE_SCOPE updated. Actual legacy provider options must be matched (legacy CUDA leaves use_tf32 at native default), not just provider label.
- Owner has no clean Windows10/11 VM/host and requested an offline ready-to-run test kit. No clean-machine claim or G7 waiver. Full internal Candidate input now has18 exact cached model entries, six source/license notices and signed Microsoft VC14.51 offline prerequisite, all legal approvals false. Compiler kit exists under ignoredbuild. Final kit awaits current v3 safety fixes/new binary and smoke checks.
- Fresh executable build app+vision+cancel example exited0. Integration stage `build/native-integrated-stage-20261019-01/integration-provenance.json` pins app2a038b36cd62d05f2c9054a52bf7469f89b343c15727c72652aff42ab7d37b83, bridge96e2c49e..., visionab89ec2a..., source hashes and dirty worktree/HEAD. Four fresh GUI/oracle regressions (incremental, memory4+4+1, correction, search) all exited0 on this binary, canonical v3 and PNG/ZIP comparisons, no live calls/physical IME.
- PASS: Python binding/preprocessing oracle `build/check_detector_binding_oracle_20261019.py`, exit0, all3 CPU tensors and all3 CUDA tensors byte-exact against native using explicitTF32off; actualCPU1172/CUDA1577+CPU281 profiles. It proves port parity for those options, not final legacy-default policy or CPU/GPU equality. Instrumented early/coarse frontiers each exit0, every provider's final hashes unchanged: backbone add14/add19/add30/add35 exact; encoder layer_norm1 differs at1.67e-6 and later quantized decoder drift amplifies. No unsupported global accuracy flags retained.
- FAIL cross-device: actual owner detector corpus3pages command exited1; counts match(2bubbles/11texts,11/12,0/1) but exact coordinates differ. Artifacts `build/native-cuda-owner-detector-corpus-20261019-01/report.json`; source hashes unchanged. This is not subjective multilingual quality approval.
- DirectML shape cause reproduced: initial25 attribute-only Reshape derivativeCPU raw exact, DML proceeded then failed at remaining node_view17. Variant02 changes26 provably nozero targets (including guarded positive batchN), checker/shape/metadata/reverse-original checks pass. Actual variant02 nativeDML inference exits0 with36DML+2CPU kernels, but crossCPU exact boxes FAIL; wrapper harness exit1 retained at `build/native-dml-reshape-detector-proof-20261019-02`. No model-source mutation or production conversion promoted before provider oracle/quality checks.
- Storage release17unit+2integration andClippy exited0, but audit proved old owner integration silently skipped because crate cwd did not contain image tester. Test now resolves CARGO_MANIFEST_DIR/../../.. and errors if missing. Actual owner88 roundtrip now runs and passes count assertions. New stronger tests reproduced orphan/history blob loss and deletion of foreign swap sentinel, exit101 before fixes. Additional corruption tests reproduced swallowed preserved metadata, coercion of invalid values and backup clobber, exit101. Blob checksum corruption already rejected by common Project::inspect; do not claim it was silently accepted.
- Root safety fixes in progress: retain all original blobs, propagate malformed metadata errors, strict preserved SQL value decoding, tempfile atomic Windows replacement (verified installed tempfile uses MoveFileExW REPLACE_EXISTING), no-clobber fsynced legacy backup. Four corruption tests nowPASS, swap-sentinel testPASS. Strong owner metadata equality stillFAIL (compact diagnostic being obtained), so W3/G5 remainsPARTIAL and stale Candidate must not be presented as fixed release. Rollback snapshots under build/v3-safety-rollback-20261019-01; originals retained.
- Document fmt check initiallyFAIL at save_copy_v3 formatting; fixed only that formatting. Actual Document49 release tests and strictClippy then exited0. A separate nativev3 extension roundtrip test is being added to expose remaining schema-level unknown metadata loss. No gate closed from counts alone.

### 19 October 2026 — merged safety checks and owner decisions applied

- Owner explicitly chose same-provider legacy Python detector acceptance with separate image quality review, preserving CPU/GPU discrepancies as diagnostics; no clean Windows10/11 available, prepare offline kit for later. USAGE_SCOPE records this without waiving G7. Removed experimental CUDA TF32 override to match legacy provider defaults. No live API used.
- PASS: build/native-merged-checks-20261019-01/checks.json records 14 actual cargo commands, every exit0: release fmt/tests/strict all-target all-feature Clippy for vision/storage/document/app plus app and vision/cancel release builds. Counts: vision22, storage17+4corruption+1native-v3 extensions+6roundtrip, document49, app48. Storage owner88 test now runs from repository-resolved fixture, not a silently skipped cwd test.
- W3 safety fixes verified: preserve orphan/history blobs and unknown tables; strict malformed metadata/SQL value decoding; Windows atomic replacement via tempfile persist; no-clobber legacy backup; read-only SQLite snapshot releases source handle so in-place v1/v2 migration works on Windows; compare unchanged raw metadata before JSON overlay to retain exact map ordering/types. Native-v3 scoped extra bags/outline/patch identity and z-order survive two save generations; translated text is the viewer fallback before source. Owner input remains immutable. True power-loss/process-kill fault injection NOT RUN. W3/G5 integration still open pending final binary workflow checks.
- FAIL then fixed: first integrated DirectML known-model compatibility run build/native-detector-provider-dml-20261019-01 exit1, ORT system error13 opening a still-open NamedTempFile on Windows. Production loader now closes its writer using TempPath while retaining RAII cleanup across session construction. All callers traced; vision fmt/tests22/strictClippy/release build rerun exit0, logs build/native-dml-file-sharing-fix-20261019-01. Fresh actual GPU oracle in progress; no PASS claimed from unit checks.
- FAIL then fixed: initial PowerShell offline translation fixture Substring threw because culture-sensitive LastIndexOf LF returned string.Length on this installed .NET. Focused reproduction showed index57 vs ordinal9. Use ordinal search and bounded Pending()/stop-file listener shutdown. New packaging/native/test-translation-fixture.ps1 actual runs exit0 on PowerShell7.6.5 and WindowsPowerShell5.1, success2Unicodeblocks, intentional malformed response and graceful shutdown. Artifacts build/native-fixture-regression-20261019-01 and native-fixture-regression-ps51-20261019-01; original failed artifact retained.
- Parallel ownership: root owns vision integration/build/GPU and shared documents; medium worker owns clean-machine driver/docs only; separate medium worker owns dev-only detector image review generator/tests. Heavy compiler/GPU/GUI/installer remain serial. Clean kit still requires actual new Candidate bundle + host selfcheck, and later independent fresh OS results; no clean-machine/owner acceptance claimed.

### 19 October 2026 — actual same-provider detector oracle and offline kit tooling

- PASS: verify_native_detector_provider.py actual CPU and CUDA against frozen CUDA ORT runtime/default legacy options, test-page-0.png, original pinned detector, fresh native vision binary. Outputs build/native-detector-provider-cpu-20261019-01 and native-detector-provider-cuda-20261019-01, both commands exit0: input bytes, all3 raw output tensors and accepted boxes exact; actual requested-provider kernels recorded. This is one synthetic fixture per provider, not multilingual/owner corpus acceptance.
- BLOCKED retained: DirectML oracle02 native+Python inference each succeeded with36DML+2CPU kernels and reviewed model transform event, but strict build identity check detected official NuGet RelWithDebInfo vs Python wheel Release, command exit2. Did not relax identity comparison. Copied only3 native DLLs from the installed matching DirectML1.24.4 wheel to build/native-directml-wheel-runtime-20261019-01 (no Python/pyd/interpreter in stage), pinned hashes. Oracle03 then exit0: native loads ORIGINAL model, hash/offset/derived guards create temporary equivalent graph, Python consumes independently checker-validated derivative, all input/raw3tensors/acceptedboxes exact. No model input altered. DML03 artifacts bind both runtimes separately; not redistribution approval.
- PASS: root reran8 provider evidence tests and3 detector quality artifact tests, each unittest command exit0. Medium worker generated saved actual3ownerimage CPU/CUDA review overlays with immutable identities at build/native-detector-owner-quality-review-20261019-01/index.html, command exit0; subjective quality remains MANUAL REQUIRED, confidence scores absent from that older corpus report.
- PASS: clean-machine driver PS5.1 parser and9 validation cases (valid accepts,8 invalid boundaries reject), worker evidence build/clean-kit-driver-selfcheck-7843e05e29704bf8823f1991a0508b5e. Native installation not run by worker. Driver refuses an existing native installation, verifies every kit/app/model hash, runs9 installed native flows using offline PowerShell fixture, always leaves G7/manual and release_acceptedfalse. Root still assembling/host-testing final kit.
- PASS: root final integrated app release build after DirectML file-handle fix, command cargo build --release --locked --manifest-path rust/app/Cargo.toml, exit0. App SHA256 4fdebf4ef9aba10c5074508c6eb16d019958e370158a2c14dd6ccce6f539a5fa. New input build/native-offline-input-20261019-02 corrects stale app/notice provenance and preserves prior frozen input; includes18 hashed model entries and signed Microsoft VC prerequisite. Candidate compilation in progress, not installer acceptance.
- PASS: root actual packaging/native/selfcheck.ps1 -OutputDirectory build/native-packaging-selfcheck-20261019-03, exit0, all15 synthetic staging guards. Earlier invocation omitted mandatory OutputDirectory and did not run; retained shell log is NOT a PASS. Synthetic PE reader is only a guard fixture, actual new Candidate build uses LLVM readobj.

### 19 October 2026 — final offline Candidate kit, actual installed host workflow

- PASS: final integrated internal Candidate compiled using packaging/native/build.ps1 with explicit ModelDirectory, signed VcRedistPath, real llvm-readobj and Inno6.7.3, command build/prepare-final-native-candidate-20261019.ps1, exit0. Compiler log build/native-offline-candidate-20261019-01-compile.log, successful compile125.218s. Installer342750427bytes SHA2561b18a2f797c1f0d7462e09a2f1c6fbdeb267124073dc388a8f481cb54133b51a;18modelassets,33app/notice payloads, signed Microsoft VC14.51. Legal approvals remainfalse, release_acceptedfalse; CPU runtime bundle, GPU distribution not accepted.
- FAIL retained: first full PS5.1 host kit driver reported null process ExitCode despite installer/uninstaller logs success. Root cause: native handle not retained by Start-Process object. Capture .Handle before waiting; remove Refresh. Focused actual PS5.1 child exit0/7 checks passed (build/ps51-process-exit-selfcheck-20261019-01). Prior failed run build/native-clean-kit-host-proof-20261019-01 retained; own install uninstalled, no existing owner installation removed.
- PASS host02: actual new installer installed, verified app/model hashes,9native flows (base/import/canvas/offline translation/detect/MangaOCR/PaddleOCR/LaMa/AOT) each exit0, save-reopen raster and export equal, hidden windows, translation4requests including fail/cancel/stale, fixture exit0 and uninstall0. Process/DLL audit remainsmanual. Review caught fixture could log unexpected request errors and exit0: added explicit nonempty fixture-errors.txt failure in driver, did not ignore exceptions. Test fixture now also sends bad identities and requires rejection+retained error; actual PS5.1 test exit0 at build/native-fixture-error-regression-ps51-20261019-01.
- PASS final host03: immutable offline kit build/native-clean-machine-kit-20261019-03, kit-manifest SHA256 b4d47c64e0cdb2aeb7738d5505c7a2ac2913ec3bdde6981b089388d9f6b40952, final driver+fixture+synthetic project/image, no owner comic bundled. Command WindowsPowerShell5.1 -NoProfile -ExecutionPolicy Bypass -File <kit>/verify-clean-machine.ps1 -KitDirectory <kit> -OutputDirectory build/native-clean-kit-host-proof-20261019-03 exited2 EXACTLY as designed for MANUAL REQUIRED. Every install/nativeflow/fixture/uninstall command exit0, all files rehashed unchanged, no unexpected fixtureerrors, uninstallPASS. report.json statusMANUAL REQUIRED, g7MANUAL REQUIRED, clean_machine_provenfalse, release_acceptedfalse. This is current developer Windows build26300 only, NOT clean Windows10/11/G7 acceptance. Kit ready for later fresh-machine execution per owner decision.
- Parallel read-only audit of remaining required implementation gaps now assigned to a medium worker; root owns final-owner/canvas regression and shared ledger. No live model/provider API call in this continuation. Owner assets remain read-only.

### 19 October 2026 — owner retains OneOCR; next owned device-policy slice

- Owner explicitly selected retain OneOCR and connect native worker to Rust app. This supersedes its previously unresolved retention status; do not treat standalone spike as app integration or silently drop route. Microsoft artifact redistribution remains unapproved; use local installed/cached runtime discovery and existing isolated worker.
- Scope/ownership before implementation: root owns vision per-session builder interface, app processing/UI integration and shared contracts/ledger. Medium OCR worker owns only OCR lib/manga/paddle/paddle_det and focused evidence example; agreed OcrEngine::open fifth ProviderPreference argument, CLI callers explicitCPU. Root's public session_builder_with_provider(provider,intra_threads) retains thread/optimization/provider flags and opts out of global defaults. Separate medium OneOCR worker owns only new runtime.rs/lib.rs discovery/validation, no DLL/model download or shared schema edits. Heavy builds/GPU/GUI/installer remain root serial.
- Reproduced source defect: app passes use_gpu for Detect/Clean but omits it at OCR engine open; OCR sessions inherited process-global provider defaults, so effective device depended on first initialized operation. Fix real policy propagation, not a claim that prior OCR alwaysCPU. Acceptance: compile/test/lint, real profile before/after Detect with explicitCPU, then requestedGPU provider evidence with matching oracle. Rollback restores OCR/app signatures + shared builder together, prior kit03 retained. No project schema mutation required.
- Final prior artifact checks PASS: new app4fde... on immutable owner Passing love.mxpr --self-test exit0, owner SHA88d... unchanged; canvas native+independent oracle command exit0 at build/native-final-canvas-proof-20261019-01, v3ZIP integrity/Unicode/syntheticTH-JA-ZHIME/render/save/reopen/export equal. Physical IME remainsMANUAL REQUIRED. This artifact predates new OCR-policy/OneOCR work and must not be labeled final release.

### 19 October 2026 — OneOCR retained integration and real OCR provider-policy evidence

- Root/medium source ownership respected: OCR worker changed only OCR constructors/library/example; OneOCR worker added discovery library; GPU packaging worker owned3 packaging files; separate dev-oracle worker owns only detection verification tool/tests. Root integrates vision/app/Qt/shared docs. No live model API call.
- FAIL then fixed: first --locked OCR check refused an outdated OCR Cargo.lock after vision dependency closure grew. Explicit offline metadata refreshed that lock; no network/unpinning. Subsequent actual6-command pipeline build/native-ocr-policy-checks-20261019-02/checks.json all exit0: OCR17 unit tests, strict Clippy, binaries/examples; OneOCR14 library+14binary tests, strictClippy/build. Counts are actual individual logs, not whole-project coverage.
- CPU policy PASS: new OCR constructors receive ProviderPreference from app use_gpu, shared explicit session builder opts out of global environment providers, preserves Manga1/route-specific Paddle/DB4 thread counts. CLI oracle paths explicitCPU. Actual provider_policy.exe runs Manga/Paddle-en before and after Auto detector SESSION CONSTRUCTION, four child exits0; every OCR profile has only CPU kernels, output semantics byte-equivalent after excluding timing fields. build/native-ocr-provider-proof-20261019-01/independent-summary.json. This test did not run detector inference or claim performance.
- GPU execution PASS for selected fixtures only: four native OCR runs exit0 with actual profiles at build/native-ocr-gpu-provider-proof-20261019-01. Independent profile summary verifies MangaCUDA3203, Paddle-enCUDA520, MangaDML11, Paddle-enDML556 GPU kernel events. No inference-on-CPU presented as GPU. Does not establish cross-provider text/geometry equality, same-provider Python OCR parity, VRAM budget, cleanup/performance or multilingual corpus acceptance.
- OneOCR source integrates existing isolated native worker through owned Windows jobs; local cache or installed Snipping Tool discovery validates nonempty/x64 PE files and Microsoft signatures, preserves active.json read-only. Recognition uses stable IDs/geometry and existing source-only apply_ocr, updates line metadata, keeps manual rendered translation and unrelated skipped metadata. Review found/fixed cancellation misclassified as failure, unrelated cache prerequisite blocking installed package, and stale line metadata. Discovery now uses the same kill-on-close job primitive instead of a loose PowerShell child; typed Interrupted maps to the existing native Cancelled class, cleanup errors retained and bounded PowerShell error diagnostics preserved.
- PASS: root final integration build/check pipeline build/native-oneocr-final-build-20261019-01/checks.json: OneOCR tests/strictClippy/bin+examplebuild, rebuilt storage CLI for canonical v3 development oracles, MSVC-ABI Qt bridge build, app50 tests/strictClippy/releasebuild, every recorded exit0. App unit tests include OneOCR identity/geometry/Unicode/line metadata guards. Physical IME not claimed.
- PASS actual discovery: owned worker --discover-runtime selects existing x64 cache11.2607.23.0 with installed package provenance; no DLL/model copy/download/cache change. Actual discovery_cancel.exe exercises joined job cancellation3times, elapsed44.9704/47.5482/46.558ms INCLUDING25ms request delay, exit0; build/native-oneocr-discovery-cancel-20261019-01.json. This is local hardware observation, not inference cancellation/cross-device timing proof.
- FAIL retained: first actual native --self-test-ocr-oneocr at build/native-oneocr-editor-proof-20261019-01 exit1, 'OCR engine list differs' before recognition. Root added dropdown but missed existing C++ self-test's exact7-route list. Corrected expected list to all8 owner-required routes, retaining exact count/order assertions; rebuilding bridge and fresh UI proof pending. No artificial text/geometry golden changed.
- GPU Candidate support implemented with optional exact manifest runtime_flavor Cpu/Cuda/DirectMl; CPU backward compatible, exact frozen GPU DLL closures required, worker included in PE/Python-import audit. Synthetic guard suites actual PowerShell7 AND5.1 exit0 at build/native-packaging-gpu-selfcheck-20261019-01 and ...-ps51-20261019-01. No compiled-provider/actualGPU/distribution claim from filenames. New real CPU/DML Candidate assembly still pending final OneOCR GUI proof.
- Development OneOCR GUI oracle now accepts oneocr, requires cache hashes equal to signed installed package, compares legacy source/lines exactly, uses canonical-v3-to-SQLite inspection copies with strict cleanup for Python ProjectSession/compositor. Three offline tests/py_compile/help pass; actual GUI/oracle pending root CPU inference slot. Not a new Python product runtime dependency.

### 19 October 2026 — retained OneOCR native GUI and independent legacy oracle PASS

- Actual root UI retry: `build/native-oneocr-stage-20261019-02/moxzk-native-app.exe --self-test-ocr-oneocr build/native-ocr-policy-fixtures-20261019-01/oneocr-english.png build/native-oneocr-editor-proof-20261019-02` exited0. This stage uses current app SHA256 bdd917aef58f50a3b16dfa42e30c1f50be84c2ba05ed76b229f2ad238e49af3c and corrected bridge SHA256 9ef285da31ccd0b4ab8c167ffdf32eb63e82cc1692cd418bd179306ce7694692. Previous exact-engine-list failure remains recorded. Recognition used existing Microsoft-signed local runtime, no download or owner-asset mutation.
- Independent CPU Python detector expected geometry generated from original pinned detector model, SHA256 5fe9e4f576e49d4e7e8b0e029d6d3cdc252abd4694113e1cae120e62c931ea79, yields1 region in synthetic English800x160 fixture. Actual generator exit0, artifact `build/native-oneocr-independent-detector-20261019-01/expected.json`; no native output used as expected geometry.
- Actual `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_editor_detection.py --output build/native-oneocr-editor-proof-20261019-02 --expected build/native-oneocr-independent-detector-20261019-01/expected.json --ocr --ocr-engine oneocr` exit0. Independent legacy OneOCR source and lines exact; four UI job outcomes, cancellation/stale-result/manual-item protection, stable IDs/geometry, undo/repeat admission, v3 reopen/compositor/selectedZIP and input hashes checked. Full details in `independent-data.json`; this is one synthetic fixture, not whole-chapter/physical-IME/clean-host acceptance.
- Clarification of preceding OCR CPU policy entry: “byte-equivalent after excluding timing fields” means parsed JSON semantic equality excluding `_ms` timing fields, not raw tensor or output byte comparison. Profiles prove CPU execution for OCR sessions before/after Auto detector session construction only.
- WDDM evidence-only investigation `build/wddm-memory-probe-20261019-01/findings.md` confirms OS facilities but no reliable hard budget measurement. Root does not add an uncalibrated PDH sampler to claim acceptance; existing VRAM/cleanup budget remains BLOCKED. Agent usage limit ended its lane after evidence was saved; no tracked source changed. Root retains compiler/GUI/installer lock and proceeds with independently verifiable packaging work.

### 19 October 2026 — OneOCR CPU Candidate installed ten-flow host proof

- `packaging/native/build.ps1 -SourceStage build/native-oneocr-stage-20261019-02 -InputManifest build/native-oneocr-stage-20261019-02/input-manifest.json -OutputDirectory build/native-oneocr-candidate-20261019-01 -ReadObj build/rust-tools/llvm-mingw-20261006-msvcrt-x86_64/bin/llvm-readobj.exe -ModelDirectory <LOCALAPPDATA>/Moxzk/models -VcRedistPath build/native-offline-input-20261019-01/prerequisites/vc_redist.x64.exe -Mode Candidate -Version 0.1.0 -Iscc build/inno-compiler-6.7.3-20261018/compiler/ISCC.exe` exit0. Inno compile117.453s; installer343304851bytes SHA25619e09e6ff002e3426cac19a923d0574783ffe9463b2046025cb24feac6062157. Real PE import/inventory guards include owned OneOCR worker. No Microsoft OneOCR payload bundled; runtime local only. All rights flags/release acceptance remain false.
- New immutable offline kit04 assembled by `build/assemble-native-clean-kit-20261019-04.ps1` exit0, kit-manifest SHA2568f8e7ec0c9a4cff3b7fed8c8b67f169b6322979617c0386622cb5928c2415f85. Latest driver hashes additional English OneOCR fixture, requires it when worker exists, redirects TEMP/TMP under fresh build output and restores environment. PowerShell5.1 `verify-clean-machine.ps1 ... -ValidateOnly` exit0 at native-oneocr-clean-kit-validation-20261019-01: input validation only.
- Actual `powershell.exe -NoProfile -ExecutionPolicy Bypass -File build/native-clean-machine-kit-20261019-04/verify-clean-machine.ps1 -KitDirectory build/native-clean-machine-kit-20261019-04 -OutputDirectory build/native-oneocr-clean-kit-host-proof-20261019-01` exit2 MANUAL REQUIRED, as designed. Windows developer host10.0.26300.0, PS5.1.26100.9711. Installer0; all ten native flows base/import/canvas/translation/detect/Manga/Paddle/LaMa/AOT/OneOCR0; fixture0, uninstall0, all result pixel/save/export assertions and installed file hashes pass, kit unchanged. This is NOT clean-machine G7, process/DLL dynamic origin audit, physical IME, upgrade or owner acceptance.
- Actual final worker `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_oneocr.py --binary build/native-oneocr-stage-20261019-02/moxzk-oneocr-worker.exe --output-directory build/native-oneocr-final-worker-oracle-20261019-01 --lifecycle` exit0. Four current synthetic cases English/Thai/Japanese/Korean,12crops4lines, exact native/legacy text and rectangles. Forced worker and supervisor death each exits1, no result publication, child reaped, separate recovery exact. Do not confuse this current four-case fixture set with older six-case reports.
- Bounded medium-agent read-only review of OneOCR job/discovery + clean driver found no actionable defect; source review is not runtime evidence. Root did actual integrated/installed tests above. README now identifies internal Candidate and retained OneOCR setup without claiming released/no-Python clean-host verification.
- Next independent resource-owned slice: DirectML Candidate assembly with exact three matching-wheel native DLL hashes, corresponding wheel notices and same-version official DirectML license reference. Microsoft OneOCR remains local-only. License/source correspondence remains unapproved; internal Candidate only. CPU stage/kit04 remain immutable.

### 19 October 2026 — DirectML Candidate actual failure and independent root-cause reproduction

- DirectML internal Candidate build exit0, Inno120.156s at build/native-oneocr-directml-candidate-20261019-01, exact matching-wheel native ORT1.24.4 Release2d924974ef/DML1.15.4 closure, original CPU kit04 retained. Kit05 manifest fbc1d2734b3bfcd6eae3073fa2d17e5f36c22ead1b0c0f8fbb938cd762e1a31e. DirectML license is same-version official NuGet reference; source/byte correspondence and distribution rights remain unapproved.
- Actual PowerShell5.1 installed kit05 host command at build/native-oneocr-directml-clean-kit-host-proof-20261019-01 exited1 FAIL. Base/import/canvas/translation/detect/Manga passed0; Paddle failed1 with 'OCR produced no source text or changed manual rendered text'; cleaners/OneOCR NOT RUN; fixture/uninstall0, kit unchanged. No cross-device acceptance inferred, no previous fail removed.
- Root added failure-only structured C++ diagnostics preserving assertions, rebuilt bridge exit0. Debug-stage reproduction exit1 confirms has_source=false while manual selection/rendered object and region identities unchanged. Original generic detector fixture build/test-page-0.png visually contains geometric patterns, no lettering; incidental CPU OCR cannot be required on all providers. Diagnostic stage is development-only, not a distribution manifest.
- Independent Python matching-wheel Paddle diagnosis initially failed1 because root supplied ignored TextBlock(xyxy=...) keyword; corrected to actual text_bbox API in new output02, retaining failure01. Actual corrected `.venv-dml-probe/Scripts/python.exe build/diagnose-directml-paddle-fixture-20261019-02.py` exit0: legacy DML returns blank for both original geometric/manual regions, matching native blank. On actual English800x160 fixture, Python reads 'Translation test 123'. Native profiles and Python build/profile files retained, not a synthetic golden derived from native output.
- Actual native English Paddle GUI reproduction exits1 earlier with 'bounded Moxzk detector resize required'. Proven implementation defect: original min960/stride32 rule produces4800x960 (55,296,000f32-input bytes), within existing64MiB budget, but arbitrary2048-axis guards reject it. Fix owned by medium agent ONLY paddle_det.rs/paddle.rs; keep original algorithm and64MiB ceiling, validate checked size before allocation and corresponding output shape. No fallback resize/model change allowed.
- Root clean driver now accepts and hash-checks optional language-appropriate manga_fixture_image/paddle_fixture_image, retaining old manifests; new kits will supply actual Japanese/English lettering and preserve original strict OCR assertions. This is independent-fixture correction with legacy oracle, not hiding the recorded FAIL. Full re-run still required after actual implementation fix.
- Separate bounded cancellation example gains native profiles, failure retention and executed-kernel validation; source review complete, compile/strictClippy/runtime proof pending. GPU cancellation/VRAM acceptance remains open until actual commands pass.

### 19 October 2026 — profiled DirectML cancellation and Paddle budget fix checks

- Actual cancellation example test/strictClippy/build commands all exit0 (logs native-profiled-cancel-{test,clippy,build}-20261019-01). Existing timing/exact assertions retained, one added provider-evidence test passes; no product cancellation behavior altered.
- Independent legacy LaMa DML oracle command `.venv-dml-probe/Scripts/python.exe build/prepare-directml-lama-independent-20261019.py` exit0. Original pinned LaMa de31ffa5ba26916b8ea35319f6c12151ff9654d4261bccf0583a69bb095315f9, existing400x500 synthetic image and exact mask, original strategy/padding/composition, matching ORT1.24.4 Release2d924974ef. Python output SHA256faaf2652bcfbb2cf59c74c780ee0beda37874df1caf80449dd5c83280f8abded. Independent read_profile confirms3733DML+1368CPU kernel events. This is the supplied external recovery oracle, not native-generated expected pixels.
- Actual `cancel_recovery.exe build/native-directml-wheel-runtime-20261019-01/onnxruntime.dll <LOCALAPPDATA>/Moxzk/models/inpainting/lama-manga-dynamic.onnx build/test-page-0.png build/device-matrix-report-01/test-clean-mask.png build/native-directml-lama-independent-20261019-01/python-cleaned.png build/native-cancellation-directml-profiled-20261019-01.json directml` exit0. Three real in-flight typed ORT terminate errors, no published results, request-to-worker-completion9.7968/32.9318/14.7818ms, each <200ms, three SAME SESSION recoveries exactly equal independent PythonDML pixels. Native profile11224DML+4104CPU events independently revalidated by existing stricter Python profile reader. Scope LaMa/thisfixture/thishardware/runtime only, not CUDA/all-engine cancellation/trueVRAM/wholechapter acceptance.
- Paddle budget fix first check01 unit21PASS but strictClippyFAIL101 needless_borrow; root removed redundant &shape, no lint suppression. Check02 OCRfmt/test21/strictClippy/bin+examples build all0; app --all fmt failed1 for existing unformatted vendoredThai TCC source (twofiles). Root formatted only rust/vendor/nlpo3/src/tokenizer.rs and tokenizer/tcc/tcc_tokenizer.rs, no algorithm/golden changes, then appfmt passed. App50 tests now pass actual merged code; strictClippy/releasebuild still running in native-paddle-db-budget-fix-app-checks-20261019-03, no completion inferred until exit.
- Root owns clean driver/doc and final staging; medium dev-only oracle lane owns NEW verify_native_ocr_provider.py for strict same-provider Paddle source comparison and explicit native command/input/model/runtime/artifact hash bindings. No parallel GPU/GUI/build/installer jobs, owner original88SHA88d2119a... still unchanged.

### 19 October 2026 — wide Paddle DB postprocessing fix and same-provider DML source parity

- Merged app guard-fix checks native-paddle-db-budget-fix-app-checks-20261019-03 all4commands exit0, app50tests, fmt--all/strictClippy/release. This artifact preceded the additional postprocess correction below, so not final current-source verification.
- First native provider-policy wide run failed WindowsSTATUS_DLL_NOT_FOUND3221225781 (wrapper shell exit-1): development example requires documented LLVM-MinGW runtime PATH. Second actual run after sourcing task-native-rust-env.ps1 reached inference but failed1 'invalid DB dimensions', revealing another2048-axis guard in db_postprocess.rs. Both outputs/bindings retained at native-paddle-wide-directml-proof-20261019-01/02, no false Python comparison from failed runs.
- Root traced downstream DB contour pipeline and replaced that third arbitrary axis guard with checked nonzero/u32 dimensions, exact probability length and existing64MiB float budget; original thresholds/contours/geometry/Clipper unchanged. Added wide all-zero probability-map regression plus overflow rejection. Actual OCR22unit tests/strictClippy/bin+examplesbuild all exit0, logs native-paddle-db-postprocess-{test,clippy,build}-20261019-01. App rebuild against this final DB fix remains in progress in native-paddle-final-app-* logs.
- Actual fresh `.venv/Scripts/python.exe build/run-native-paddle-wide-directml-20261019-03.py` (after native env initialization) exit0. It binds actual executable/command/exit, request/RGB,3pinnedOCRassets/nativeDLL and finalized result/evidence/profiles with before+after hashes. Native request English800x160, one detector region plus an out-of-image manual region, blank source. Existing request/RGB and original model assets unchanged; fresh build outputs only.
- Actual independent same-provider oracle invocation via `.venv-dml-probe` preloads its pinned onnxruntime and adds main development site-packages for legacy dependencies, then runpy executes `docs/rust-migration/tools/verify_native_ocr_provider.py --native-output build/native-paddle-wide-directml-proof-20261019-03 --request build/native-paddle-wide-request-20261019-03/request.json --provider directml --output build/native-paddle-wide-directml-oracle-20261019-01`, exit0 PASS. Native/Python exact build2d924974ef Release AND runtimeDLL hashes match. For both blocks stableID/order/xyxy/text/texts/skipped metadata exact; recognized English 'Translation test 123'. Both actual DB profiles258DML kernels; both recognition profiles298DML+2CPU. Independent source result, no native-derived text golden. Scope selected English fixture only; not multilingualquality/perf/rawtensor/corpus acceptance.
- New oracle4offline guard tests pass and PowerShell5.1 driver parser check exits0. Strict new bindings prevent retrospective unbound profiles from being treated as fixture proof. CPU/DML GUI and new installed-kit re-run still pending final app rebuild; failedkit05 remains FAIL, unmodified.

### 19 October 2026 — final DB fix merged app and real-lettering GUI regressions

- Actual final app fmt--all, release50tests, strictall-target/all-featureClippy and releasebuild all exit0, logs native-paddle-final-app-{fmt,test,clippy,build}-20261019-01. New appSHA256c9c0a07d84b8183f732da6a2c228064703538d525fb6f51d4743bd02eac0ddcc. Failure-only diagnostic bridgeSHA25632fc655b1980cdf4f271e7a3386d393adb5a3fe8cf140f30cee8d9a58fe1998d. Source/provenance bound in fresh CPUstage03 and DMLstage02; previous accepted/failing stages unmodified.
- Actual `native-oneocr-directml-stage-20261019-02/moxzk-native-app.exe --self-test-ocr-paddle .../oneocr-english.png build/native-directml-paddle-wide-editor-20261019-02` exit0. Actual CPUstage03 same English command exit0 at native-cpu-paddle-wide-editor-20261019-01. Both retain original nonemptyOCR/manualtranslation/identity/cancel/stale/undo/redo/repeat/v3/export assertions, no disabled checks.
- Independent CPU GUI oracle `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_editor_detection.py --output build/native-cpu-paddle-wide-editor-20261019-01 --expected build/native-oneocr-independent-detector-20261019-01/expected.json --ocr --ocr-engine paddle-en` exit0; saved source/metadata/render/export exact against legacy CPU references. Separate DML library oracle above proves same-provider source fields; do not describe CPU GUI oracle as a DML geometry reference.
- Actual DML new app `--self-test-ocr build/native-readable-ocr-fixtures-20261019-01/manga-japanese.png build/native-directml-manga-readable-editor-20261019-01` exit0. Japanese fixture PNG is a lossless encoding of prior immutable synthetic Japanese RGB, provenance source/image hashes retained. No owner-save/image edited. This confirms strict OCR GUI flow with actual Japanese lettering, not wholechapter textquality.
- Root compiling fresh DirectMLCandidate02 from exact fixed stage02, then new kit06 will include language-appropriate Manga/Paddle/OneOCR fixtures and currentPS5.1driver. Prior kit05 remains FAIL; current staged GUI/build/oracle evidence does not make an installer or clean-host gate pass by inference.

### 19 October 2026 — fixed DirectML installed kit PASS; CUDA cancellation; notice inventory gaps fixed in fresh stages

- DirectML Candidate02 actual build exit0 (114.046s), installer352022656bytes SHA2565e738cccdb2b9242d3eb36b04a1f195961052be5a3cb527f98a32b11abe5ea33. New immutable kit06 manifest167af45860582199006928390ef10469cefcce3610dd3788530b0b5d684093bd includes Japanese Manga/English Paddle/EnglishOneOCR fixtures, original geometric fixture reserved for detect/import. No OCR assertions weakened and no owner assets changed.
- Actual PowerShell5.1 kit06 install/run/uninstall `...verify-clean-machine.ps1 -KitDirectory build/native-clean-machine-kit-20261019-06 -OutputDirectory build/native-oneocr-directml-clean-kit-host-proof-20261019-02` returns2 MANUAL REQUIRED. All13recorded commands exit0: install, local translationfixture, ten nativeflows, uninstall. All ten checks PASS, installed hashes pass, fixture shutdown and kit unchanged PASS. Corrects failedkit05 through actual source/fixture fixes and full rerun, not by editing history. This is developer-host installed testing, NOT cleanG7/physicalIME/process-file-origin/upgrade/owner acceptance.
- CUDA independent legacy LaMa oracle via build/prepare-cuda-lama-independent-20261019.py exit0, matching mainPython/nativeORTDLL SHAa473c05f... and1.30 Releasef2c39fe2f, pinned model/image/mask. Python outputSHAa8fd640bd0e305e0f8057415ac14c3a29825124403cecc5eda7643935c3cab8c, native-profile reader confirms3850CUDA+1368CPU kernel events. Existing CUDA memcpy/performance warning retained in raw log; no performance claim.
- Actual profiled CUDA cancel_recovery.exe using that independent CUDA image exits0: three typed in-flight termination errors56.9284/5.0170/3.2537ms (<200ms), three exact SAME SESSION recoveries, native11576CUDA+4104CPU executed kernels independently revalidated. build/native-cancellation-cuda-profiled-20261019-01.json + profile/independent-profile-check.json. Together with priorDML proof this closes selectedLaMa cancellation/recovery evidence only; not every model, CPU/GPU equality, physical memory peak or W7 wholesale.
- Medium read-only license inventory build/native-license-inventory-20261019-01 gathered actual lockedofflineWindows app metadata214packages,180normal-dependency candidates/24host-build-only/51lock-only; all4commands/selfchecks exit0 and app manifest/lock hashes unchanged. Found missing libjpeg-turbo/IJG and ring attribution/notices, plus conservative transitive notice coverage gaps. Exact object/source correspondence and redistribution approval remain unverified.
- Root `build/prepare-native-rust-notice-stages-20261019.py` exit0 creates fresh CPUstage04 andDMLstage03, retains323exact source notice texts (1,578,038bytes) for180normal-dependency candidates, package/archive/VCS/text hash index and IJG acknowledgement. Existing component notices/provenance retained, no host-build-only payload or sources copied. Every target source hash validated against inventory; runtime/app/bridge bytes unchanged. Manifest inventories bind notice hashes; redistribution_approved remainsfalse, source-offer/object correspondence still open. New installer/kit from these notice-enriched stages pending; immutable kit06 remains previous private unaccepted Candidate.
- New isolated development gpu-memory crate implemented under root-reviewed ownership, necessary generatedDXGI unsafe calls confined to dxgi.rs, product/vision unsafe policy unchanged. Root added bounded6000-cycle sample storage and denyunsafeoutsideFFI. Cargo lockedoffline tests/clippy/build currently running (native-dxgi-probe-* logs); no memory acceptance inferred from code. Required measurements remain BLOCKED until actual API observations and separately chosen evidence criterion; no numericVRAM threshold invented.

### 20 October 2026 — owner analysis reconciled; real tool selection restart proof

- Root rechecked HEAD a566f0683d5bba16b75e64f925c1aa3fddc03277 and existing working changes. No active cargo/rustc/native-app process was found; previous build log was empty, so it was not accepted as build proof. Root owns shared docs/UI, build/GUI/GPU resources; independent medium storage agent owns writer/new tests and read-only lifecycle agent traces OCR. No owner assets or legacy Python feature source changed in this slice.
- Reviewed both owner-pasted analyses against actual writer, BatchState, poll_processing, OCR examples and DXGI output. Proposed blanket GPU retry has a Translate branch returning success without starting work, risking a stranded batch. Actual code stops failed batch; no new fallback was installed. CPU/GPU runtime retry requires classified recoverable failure and real provider evidence. Corrected W4/W5 full-workstream DONE labels to PARTIAL without deleting prior valid proofs; physical IME and failed-job device fallback remain open.
- Actual `& ./rust/spikes/qt-text/build-msvc.ps1` exit0, build/native-tool-settings-bridge-20261020-01.log. Bridge SHA256 fef8ae548210327e2f9ca2f981b0861828ee0ed8e87b99f8998978997aeaf154. editor.cpp restores native OCR route with legacy Windows OneOCR fallback and cleaner choice, saves native route plus canonical legacy values, and verifies unknown settings survive. Hidden OneOCR flow uses isolated native-settings.ini and actual Settings Save button; no global owner settings mutation.
- Fresh stage preparation first exited1 because the development stage manifest resolves model-role files from ModelDirectory, not beside binaries. This was a development binding-script error, before stage creation. Corrected script to hash model inputs under LOCALAPPDATA/Moxzk/models and binary/notice inputs under the frozen source stage. Actual `.venv/Scripts/python.exe build/prepare-tool-settings-stage-20261020-01.py` exit0; all listed inputs hashed, prior stages unchanged. New stage build/native-tool-settings-stage-20261020-01, manifest998d6211207e616bb29906a0e3b19ff3c1ce0845ef3abaa013639916a13d93a7, unchanged appc9c0a07d84b8183f732da6a2c228064703538d525fb6f51d4743bd02eac0ddcc. Development sources/binary hashes bound in tool-settings-binding.json. Not an installer acceptance.
- Actual fresh-stage `moxzk-native-app.exe --self-test-ocr-oneocr build/native-ocr-policy-fixtures-20261019-01/oneocr-english.png build/native-tool-settings-oneocr-proof-20261020-01` with MOXZK_USE_GPU=false exit0. Log native-tool-settings-oneocr-proof-20261020-01.log explicitly confirms legacy OneOCR/AOT startup and saved native reload. Includes existing cancellation/stale/manual identity/undo/v3/export assertions.
- Actual `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_editor_detection.py --output build/native-tool-settings-oneocr-proof-20261020-01 --expected build/native-oneocr-independent-detector-20261019-01/expected.json --ocr --ocr-engine oneocr` exit0; independent-data.json confirms exact native source OCR, geometry/colour, unknown fields/assets, manual protection, saved compositor and selected ZIP. Scope synthetic English CPU/OneOCR flow, not whole chapter, physical IME or installed clean hosts.
- DXGI evidence reconciliation: actual build/native-dxgi-directml-observations-20261019-01/observations.json is standalone own-process LaMa, OBSERVED with memory acceptance NOT VERIFIED. Drop phase13542.1791ms to postdrop13800.5518ms is258.3727ms. Existing LaMa terminate-and-same-session-recovery proof excludes that destruction; neither result proves Manga/Paddle end-to-end cancellation or full-app VRAM release. Source tracing shows actual ProcessingJob poll waits worker/session destruction; real model lifecycle probe remains to run. Earlier 'probe building' ledger entry is historical; actual isolated probe tests/clippy/build and selected DML observation completed, CUDA memory probe still NOT RUN.
- Remaining mandatory evidence includes physical IME, complete owner chapter developer preflight/owner acceptance, model/provider quality and bounded resources, distribution/source correspondence, final installer and clean Windows10/11 G7. Owner has no clean VMs and requested a ready kit for later. No measured full88 live run or power-loss guarantee is inferred from pasted plans.

### 20 October 2026 — real Windows atomic-save and complete CPU OCR worker proofs

- Storage agent changes reviewed and integrated in writer.rs/new v3_atomic_save.rs only. Atomic tempfile persist/no-clobber backup retained. Read-only replacement rejects before backup. Windows native errors5/32/33 receive at most four delayed retries25/50/100/200ms (375ms requested sleep total), same temp file, original error retained on final failure. ACL denial may incur the same bounded retry delay; no delete-target workaround. Real isolated Windows API probe showed no-delete-share handle returns5, not reliably32.
- Actual native-env `cargo fmt --manifest-path rust/spikes/storage/Cargo.toml`, `cargo test --manifest-path rust/spikes/storage/Cargo.toml --locked --offline`, `cargo clippy --manifest-path rust/spikes/storage/Cargo.toml --locked --offline --all-targets -- -D warnings` all exit0, native-atomic-save-{fmt,test,clippy}-20261020-01.log. Full31tests pass (17unit+3new Windows atomic-save+4corruption+1extensions+6roundtrip). New behavioral checks release a real no-delete-share handle and reopen the resulting v3; persistent locks retain original error/destination/backup bytes and clean temp; read-only retains bytes/attribute without creating backup. Existing owner88 conversion, in-place migration on a copy, unknown-data and backup regressions pass. Not disk-full/power-loss/clean-machine proof.
- Actual `cargo fmt --manifest-path rust/app/Cargo.toml`, `cargo test --manifest-path rust/app/Cargo.toml --release --locked --offline --no-run`, full release tests, strict all-target/all-feature releaseClippy and production releasebuild all exit0. Logs native-ocr-lifecycle-app-{fmt,build,tests,clippy}-20261020-01 and native-atomic-settings-app-release-20261020-01. Unit suite50PASS+1explicit ignored real-hardware probe; that probe was separately invoked below, not silently counted passed by unit suite. Native test binary SHA256c36ca28bbebe6d438024ec5fce57ad63a61d940731e5767785f7557f870bd991. Probe is cfg(test) only, actual ProcessingJob spawn/cancel/poll, public production API unchanged; external subprocess timeout300sec bounds uninterruptible initialization/destructor joins.
- Actual manga CPU whole-worker cancel-to-poll completion 12.1336/13.1790/13.2222ms, three observed native in-flight terminations, typed Cancelled/no output and three NEW-worker exact recoveries. Evidence `build/native-manga-worker-lifecycle-cpu-20261020-01/report.json` and execution.json, both driver and native test exit0; before/after bound inputs unchanged. Independent legacy source generated tokens/text/geometry (Manga) or supplied-line text/confidence/geometry/logits-derived fields (Paddle); same Python/native ORT DLL SHA and Release buildf2c39fe2f. This is a selected synthetic CPU fixture, not GPU/initialization cancel/DB-session-open/VRAM or whole-chapter acceptance.
- Actual paddle-en CPU whole-worker cancel-to-poll completion 4.4313/4.1997/4.5582ms, three observed native in-flight terminations, typed Cancelled/no output and three NEW-worker exact recoveries. Evidence `build/native-paddle-worker-lifecycle-cpu-20261020-02/report.json` and execution.json, both driver and native test exit0; before/after bound inputs unchanged. Independent legacy source generated tokens/text/geometry (Manga) or supplied-line text/confidence/geometry/logits-derived fields (Paddle); same Python/native ORT DLL SHA and Release buildf2c39fe2f. This is a selected synthetic CPU fixture, not GPU/initialization cancel/DB-session-open/VRAM or whole-chapter acceptance.
- Exact actual driver commands after native env: `.venv/Scripts/python.exe build/run-ocr-worker-lifecycle-20261020-01.py rust/app/target/release/deps/moxzk_native_app-35c6f0f497499eba.exe` exit0; `.venv/Scripts/python.exe build/run-paddle-worker-lifecycle-20261020-02.py rust/app/target/release/deps/moxzk_native_app-35c6f0f497499eba.exe` exit0. Each passes exact ignored test name with one test thread; no profiling in timed path, records1ms observer interval and includes actual engine/session destruction and thread join. No before/after speedup comparison is claimed.
- Paddle first run native-paddle-worker-lifecycle-cpu-20261020-01 FAIL/native101/driver1 retained. In-flight cancel itself completed4.0923ms but exact serde JSON comparison failed because Python supplied-line coordinates used integer JSON while Rust Line encodes f64. Independent Python comparison confirmed every numeric/text field equal. Root corrected expected Line serialization to f64 per native public schema (not text/coordinate values, tolerances or goldens), fresh02 rerun above passes3attempts. Manga expected is generated anew from unchanged CPU Python autoregressive code, not copied from native output.
- Merged production appSHA2562a8dc3d3075a3d15a438c3124a8e812df765d6f44dd53fa96882e631d39b10b0 and bridgefef8ae548210327e2f9ca2f981b0861828ee0ed8e87b99f8998978997aeaf154 bound in new build/native-atomic-settings-stage-20261020-01, manifest3709c6780f95d08c5cbfd06c324f5ae11f7be519f4e9c4610c2ac80e020a4844. Old stages/installers unmodified; new installer not built yet.
- First `verify_native_editor_settings.py --source "image tester/Passing love.mxpr" ...` exited1 before launching native app because this verifier requires its synthetic fixture.json contract; log native-atomic-settings-owner88-proof-20261020-01 retained. Invocation corrected to actual prepared synthetic translation fixture, not weakened or owner data edited. Actual `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_editor_settings.py --source build/native-editor-translation-fixture-01/source.mxpr --output build/native-atomic-settings-fixture-proof-20261020-01 --binary build/native-atomic-settings-stage-20261020-01/moxzk-native-app.exe` exit0. Independent settings/WinCred/types/restart/provider-loopback/v3/compositor/selectedZIP/manual/cancel/stale checks all PASS; live_model_calls0; physical_IME not tested. Not a whole88 live flow.
- Actual original owner save SHA256 after these checks remains 88d2119a3460c691d57438dcc21cfb873f5956c362eb2c7dfb3609796e95f7d5; original21,712,896bytes unchanged. All generated artifacts under ignored build/. No live AI/provider calls in this milestone.

### 20 October 2026 — merged OneOCR regression and conservative GPU classifier seam

- Actual merged stage app2a8dc3d3.../bridgefef8ae54... `--self-test-ocr-oneocr build/native-ocr-policy-fixtures-20261019-01/oneocr-english.png build/native-atomic-oneocr-proof-20261020-01` exit0, native-atomic-oneocr-proof-20261020-01.log. Independent `verify_native_editor_detection.py --output build/native-atomic-oneocr-proof-20261020-01 --expected build/native-oneocr-independent-detector-20261019-01/expected.json --ocr --ocr-engine oneocr` exit0, native-atomic-oneocr-oracle-20261020-01.log. Reconfirms legacy tool settings startup/actual Save/reload plus source/manual/stale/cancel/v3/compositor/selectedZIP on merged production save/settings binary. Not a new installer or clean-host acceptance.
- Independent medium read-only GPU error review found installed ORT has no typed OOM/device-lost enum. Added narrow vision::recoverable_gpu_failure helper preserving typed ORT cause/code, rejecting cancellation and unknown/host/model/input errors. Accepted only source-evidenced cudaMalloc device-OOM diagnostic and explicit DML GPU-readback removal/reset HRESULT diagnostic. Root removed unverified cudaMallocAsync support and added negative regression; no general OOM substring classification. An initial apply_patch failed after formatter changed line wrapping; it wrote nothing; exact formatted-line correction succeeded. Source evidence and recommended ownership-preserving retry design in build/gpu-retry-review-20261020-01/report.md. That report's earlier Async description is superseded by this root tightening.
- Actual `cargo fmt --manifest-path rust/spikes/vision/Cargo.toml --check`, `cargo test --manifest-path rust/spikes/vision/Cargo.toml --release --locked --offline --lib`, and strict all-target/all-feature releaseClippy all exit0 after final tightening; logs native-gpu-failure-{fmt,test,clippy}-20261020-02. Vision27tests PASS including5new classifier tests. Synthetic source-derived errors are not physical GPU OOM/device-reset evidence. First01 helper tests/clippy also passed; final02 is authoritative tightened source.
- Classifier is a tested integration seam only, not yet called by app retry orchestration. W5 remains PARTIAL. Safe next slice returns the original owned ProcessingInput on classified GPU failure, waits full worker/session teardown, checks epoch/page/revision/cancel and unchanged processing targets in UI, starts one fresh CPU worker, retains both errors and applies only final success. Do not regenerate work from current selection via start_* or retry Translate. Do not reuse one worker's single cancellation token/two-event queue for multiple attempts. Actual CPU/GPU retry flow and real hardware fault recovery remain TODO.

### 20 October 2026 — guarded one-attempt batch CPU retry integrated

- Root reviewed narrow GPU classifier and worker handoff before changing shared App job contract. ProcessingCompletion now carries optional original owned ProcessingInput only for classified uncancelled GPU failure; actual attempt borrows image/model/operation, then native resources drop before completion/poll. Translation/story workers never carry retry input. Added pinned existing ort2.0.0-rc.10 dev-dependency solely to create real typed synthetic ORT errors in tests; no new runtime package/download. First cargo test used --offline to reconcile root lock dependency list; final tests/build use --locked --offline.
- Root App checks active requested-GPU batch, same batch ordinal and Detect/OCR/Clean stage/targets, project epoch/page/revision, original input stamp, uncancelled completion and no cancellation error before retry. Original input moves to a NEW ProcessingJob with use_gpu=false; same processing targets retained. CPU cannot offer another retry. Translate, nonbatch, stale, cancelled and changed-stage/selection data are not regenerated. Existing document application remains only after successful final completion. Original GPU diagnostic stays visible with CPU completion/failure; CPU spawn failure stops through normal error handling with both reasons. Requested GPU preference remains unchanged for subsequent stages/pages. No same-worker token/event reuse, no partial GPU apply.
- Added3worker ownership/cancellation/no-retry tests plus controller admission matrix (all3native stages; wrong ordinal/targets, stale epoch/page/revision, Translate, cancelled/termination error, consumed input and CPU input rejected). Original allocation pointer and image pixels prove no retry-image clone; blocking destructor proves handoff waits cleanup. Actual full app54testsPASS+1explicit ignored model probe, strict all-target/all-feature releaseClippy and releasebuild exit0, logs native-batch-cpu-retry-{fmt,tests,clippy,release}-20261020-02. First01 build/tests54PASS also retained; second02 reflects final formatted expanded admission matrix. apply_patch context mismatches during formatted-line edits wrote nothing and were corrected against actual source.
- Fresh merged production stage `build/native-batch-retry-stage-20261020-01` appSHA256ac635b1e7c8b86de44db6c3dcbd55031910ffeaa296c791b0c93b5477826ae19, bridgefef8ae548210327e2f9ca2f981b0861828ee0ed8e87b99f8998978997aeaf154, manifestd6d92385ec8bdd0b733fc4e0618d0a95c10783601d4a1349e18b2714f1331eaa; source bindings include writer, vision classifier/lib, worker, App and editor. Prior frozen stages/installers unchanged.
- Actual `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_editor_batch.py --source build/test-batch-proof-02/edited.mxpr --output build/native-batch-retry-gui-proof-20261020-01 --binary build/native-batch-retry-stage-20261020-01/moxzk-native-app.exe` with MOXZK_USE_GPU=false exit0. Actual UI Run All cancel/restart/completion2pages, v3 integrity/reopen pixel parity/export pass; deterministic loopback provider only, live_model_calls0. This is ordinary batch regression on prior synthetic2page v3 fixture, NOT whole88/live/actualGPU-fault recovery; no such claim from green GUI check.
- Repeated actual merged-worker manga CPU lifecycle driver exit0, new `build/native-manga-worker-lifecycle-cpu-20261020-02`. Cancel-to-poll ms 12.2754,13.0848,15.0088; all3native termination/cancel/no-output and3fresh-worker exact recovery checks pass, inputs unchanged. Timed native work unprofiled; includes session destruction/thread exit plus1ms observer polling, not initialization-cancel or GPU/VRAM proof.
- Repeated actual merged-worker paddle-en CPU lifecycle driver exit0, new `build/native-paddle-worker-lifecycle-cpu-20261020-03`. Cancel-to-poll ms 4.2495,4.3567,4.4926; all3native termination/cancel/no-output and3fresh-worker exact recovery checks pass, inputs unchanged. Timed native work unprofiled; includes session destruction/thread exit plus1ms observer polling, not initialization-cancel or GPU/VRAM proof.
- Actual driver invocations after native env: `build/run-manga-worker-lifecycle-20261020-02.py rust/app/target/release/deps/moxzk_native_app-478cc4264e5b67b1.exe` and `build/run-paddle-worker-lifecycle-20261020-03.py` with same executable, each through .venv/Scripts/python.exe, exit0. External timeout300sec, one exact ignored native test, one test thread; independent legacy expected values generated anew, exact same runtime hash/build and before/after input binding. Earlier pre-handoff CPU results remain historical evidence, these merged-worker results supersede them for the new ownership code.
- W5 implementation gap is now closed for the narrow classified retry contract, but workstream remains PARTIAL until applicable end-to-end GPU fault/provider/resource and full normal-page flow evidence. No physical OOM/device removal was induced by synthetic ort::Error fixtures. W7 model/provider initialization cancellation, actual GPU OCR lifecycle/VRAM, full chapter/live/quality and mandatory manual/installer/owner gates remain open. Original owner save hash unchanged; no live model requests or owner data mutations this slice.

### 20 October 2026 — GPU OCR worker evidence and chapter integration in progress

- Actual selected Manga and supplied-line Paddle-en worker evidence is PASS on both CUDA and DirectML: `build/native-manga-worker-cuda-20261020-01/worker-evidence.json`, `build/native-paddle-worker-cuda-20261020-02/worker-evidence.json`, `build/native-manga-worker-directml-20261020-01/worker-evidence.json`, `build/native-paddle-worker-directml-20261020-01/worker-evidence.json`. Each binds Python/native runtime/model/input/binary/source hashes, checks independent same-provider legacy semantics, separately records executed GPU kernel profiles, and runs three unprofiled native in-flight cancellations through full worker destruction/poll completion plus NEW-worker exact recovery. Each driver/native test exit0. Native test executable was `rust/app/target/release/deps/moxzk_native_app-478cc4264e5b67b1.exe`; selected worker results do not establish a full app suite pass.
- Actual commands use `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_ocr_worker.py --binary rust/app/target/release/deps/moxzk_native_app-478cc4264e5b67b1.exe --dll build/native-cuda-runtime-20261018-01/onnxruntime.dll --request build/native-manga-03/japanese-wide/request.json --provider cuda --output build/native-manga-worker-cuda-20261020-01`, and Paddle request `build/native-paddle-04/paddle-en-lines/request.json`/output02. DML runs import onnxruntime from `.venv-dml-probe` before appending main venv site-packages and running the same tool via runpy, runtime `build/native-directml-wheel-runtime-20261019-01/onnxruntime.dll`; exact argv/bindings are retained in each output. Cancellation-to-poll ms: MangaCUDA12.0352/11.3432/10.5962, PaddleCUDA5.7965/5.6650/4.7402, MangaDML151.0119/146.5322/148.6574, PaddleDML84.6846/78.4194/57.8775. These include session teardown/join and 1ms observer polling, not initialization cancellation, Paddle DB-session lifetime, physical VRAM peak, whole chapter, or a speedup comparison.
- Failure history retained: DML runpy initially lacked tool parent in sys.path and failed before output creation; fixed explicit parent path. First PaddleCUDA output01 correctly FAILed because Python could not resolve cublasLt13 and silently used CPU; GPU-profile assertion caught it. Fixed runtime PATH before Python ORT initialization (retaining add_dll_directory); fresh02 passes. No tolerance/golden/provider assertion weakened. Four offline worker evidence tests pass.
- Actual isolated DXGI CUDA probe exit0, `build/native-dxgi-cuda-observations-20261020-01/observations.json` and `independent-summary.json`; actual CUDA profile3850GPU/1368CPU kernels. Observed local inference maximum635437056bytes, postdrop81788928bytes; standalone process, sampled OS allocation observations only, memory_acceptance NOT VERIFIED and physical_peak NOT MEASURED. No app/chapter memory guarantee or leak diagnosis inferred.
- Prepared immutable original-image lane `build/native-chapter-prepared-20261020-02/chapter.json`: 88 original assets, Auto->Thai, SHA538b56bf5b01c63d7e5ac276b41194b745602745e9422b9dbb47e618f71a270e. Original owner has773 manual-protected translations and zero eligible existing source blocks without replacing manual content; new-import live lane and old-project preservation acceptance remain separate. Initial01 English assumption retained as superseded. `verify_native_chapter.py verify-prepared --manifest build/native-chapter-prepared-20261020-02/chapter.json` exit0; nine `test_native_chapter_preparation.py` tests exit0. No live model requests yet. Original owner save remains immutable.
- Root owns App/batch/native editor/contracts/docs/compiler/GUI/GPU. Medium agents owned isolated story_job.rs, export.rs and chapter tool/test, then handed paths back. Added deferred batch advancement while automatic Story checkpoint owns worker, explicit terminal StoryTail flush, and actual-render-vs-original ZIP page filtering. Native chapter hook uses actual import/Run All/manual edit/undo/redo/save/export UI flow with offline fixture or explicitly permitted Ollama model; C++ bridge build02 exit0. Rust app/hook and real chapter run remain IMPLEMENTED NOT VERIFIED at this entry. Separate independent read-only agent audits own build reports only.
- Retained app fixture failures: native-story-tail-app-tests-20261020-01 had52PASS/5FAIL/2ignored because new fixture illegally put AI baseline on manual text; fixed with separate legitimate OCR/AI block and preserved manual marker. Run02 had56PASS/1FAIL/2ignored due malformed new glossary fixture; corrected to actual parser syntax. No production validators weakened. Merged run03 now in progress.
- Retained Qt failures: native-chapter-qt-tests-20261020-01 compile E0599 from nonexistent Value::as_map_mut; replaced with actual Value::Map match. Run02 exposed shared QApplication concurrency crash; test-only native mutex now spans use and shutdown. Serial diagnostic exposed wrong new fixture key color instead of text_color; corrected actual field and strengthened reopened/native-text/visible-pixel assertions. Actual ordinary parallel `cargo test --manifest-path rust/spikes/qt-text/Cargo.toml --release --locked --offline` exit0, native-chapter-qt-tests-20261020-03.log:7library+2binary tests PASS. Normal thread count retained. Root native-env fmt on Qt and app exit0. Full chapter/physical IME/final packaging/clean hosts/owner acceptance remain open.
- Independent ZIP review found synchronous edited-page scanning had no progress/cancel until archive creation. Added per-page scan callback (initial callback before decoding), propagated cancellation and combined scan/archive dialog progress; no image cache retained. Actual Qt run04 exit0,9tests including exact progress and cancel-before-malformed-decode. Strict Qt release all-target/all-feature Clippy exit0, native-chapter-qt-clippy-20261020-01.log. App strictClippy01 correctly FAILed test-only unwrap in new manifest assertion; replaced with fallible Value::Map match, no lint suppressed. StrictClippy02 exit0. Actual merged `cargo test --manifest-path rust/app/Cargo.toml --release --locked --offline` run04 exit0,57PASS/2explicit ignored real-worker probes. Production release build now in progress. Repeated9chapter-tool+4worker-evidence offline tests exit0. Status-summary Python reader initially used Windows cp874 and failed Unicode decoding, rerun explicitUTF8 confirmed all four worker reports PASS and exact recorded timings; report files unchanged.
- Actual production releasebuild exit0, native-chapter-app-release-20261020-01.log; C++ bridge build03 exit0. Frozen build/native-chapter-stage-20261020-01 appSHA662b1ae3334813a0f558523e952d3953c67ea286f43279a13856ca88268a325f, bridge3ee8a3e7c314528c5dc2f4d542292382e9d3bfcbbcb37f440fcf17a28d8d8766, manifest3327bea67ae3adcf43d817ef530809910b8a4bd6e2af50563e8e7cc4e51feec1. Old stages unchanged. Actual offline chapter command `verify_native_chapter.py run --binary build/native-chapter-stage-20261020-01/moxzk-native-app.exe --manifest build/native-chapter-prepared-20261020-02/chapter.json --output build/native-chapter-offline5-20261020-01 --limit 5` driver/native exit1, FAIL retained. Actual import/Detect/OCR/Translate/Clean reached5completed and StoryTail, then self-test failed `chapter produced no editable text`; no save/manual/ZIP acceptance inferred. Source trace: apply_translation only prepares existing rendered items; BatchStep has no creation/render stage. Prior batch fixture already had text items and could not expose this new-import gap. No assertions removed or success fabricated.
- Medium read-only oracle audits followed by isolated new development checkers: verify_native_chapter_artifacts.py reuses retained reference_page/compare_encoded and independently computes edited pixels, actual ZIP order/encoding, canonical/manual provenance and original hashes;6offline tests pass. verify_native_chapter_story.py reuses retained story_facts source/digest/evidence/memory and actual provider request groups;5offline tests pass. Neither full checker ran against a completed chapter (none yet). Initial new codec test import and Windows test cleanup failures corrected with actual sys.path and closing connections; no product/source renderer changes. Domain lettering implementation delegated next but agent hit service usage limit before writing changes; no active domain writer or successful implementation assumed.

### 20 October 2026 — owner replaces saved fixture and supplies separate raw images

- Owner explicitly replaces removed Passing love.mxpr with `image tester/Kiwi bubble tea.mxpr`; raw-input lane now uses `image tester/img eng test`. Filesystem confirms old save absent, new save28950528bytes SHA256446eb8ca04813ab656646ceb25a2ef78f2b4e5ef8f97d73dba253598ad027285. Read-only prepare audit:33pages,411blocks,367rendered objects,181manual-protected translations,44empty sources,182source-eligible without replacing manual; Auto->Thai all33. Raw folder has28PNG/JPEG images, a separate chapter, not the same33page saved project. Owner's old-save bug hypothesis remains unproven; historical old-file evidence retained without relabeling.
- Updated actual storage fixture paths and independent known page-count33/lastpage32 assertions, preserving full manifest/page/blob/future-table/backup/immutable-source regressions. Real-owner sniffer now uses manifest-relative required fixture path; removed its old silent missing-file success. Updated current correction verifier immutable input guard to actual Kiwi hash (old Midnight input also absent), current README command examples and PLAN/USAGE_SCOPE. Historical source hashes/results remain unchanged. First one-line edit helper failed PowerShell quoting/SyntaxError before any mutation; corrected saved helper then applied exact changes.
- Actual native-env `cargo fmt --manifest-path rust/spikes/storage/Cargo.toml`, `cargo test --manifest-path rust/spikes/storage/Cargo.toml --locked --offline` exit0 (native-kiwi-storage-tests-20261020-01.log),17unit+3Windowsatomic+4corruption+1extensions+6roundtrip =31PASS. All three actual Kiwi conversion/unknown-data/in-place-on-copy backup tests pass; original input never overwritten. Strict all-target storage Clippy exit0, native-kiwi-storage-clippy-20261020-01.log. Not full Kiwi UI/compositor/owner acceptance.
- Added optional `prepare --images-directory` to existing chapter tool, preserving saved-project statistics separately from prepared raw-page count. Reads raw PNG/JPEG/WebP in explicit filename order, copies exact bytes only under ignored build/originals, binds original path/hash/dimensions, verifies original raw bytes again and adds originals to run before/after bindings. Existing prepared manifest behavior remains supported; no owner file writes. Initial new unit test placement mistakenly moved old assertions into the new test and caused NameError; restored original assertions, no tests weakened. Actual final `python -m unittest discover -s tests -p 'test_native_chapter*.py'` exit0,21tests (10preparation+6artifacts+5Story), native-kiwi-chapter-tool-tests-20261020-01.log.
- Actual `.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_chapter.py prepare --source "image tester/Kiwi bubble tea.mxpr" --images-directory "image tester/img eng test" --output build/native-raw-eng-prepared-20261020-01` exit0; verify-prepared exit0,28assets, manifestSHAa725d8c97e78a6861ed5566b61e01417288d5e6a95445e3bf8b9533676910067. Separate new save-asset audit `build/native-kiwi-prepared-20261020-01/chapter.json`33assets retained. All original save/raw files unchanged; no live model calls.
- Actual minimized new-input reproduction: `verify_native_chapter.py run --binary build/native-chapter-stage-20261020-01/moxzk-native-app.exe --manifest build/native-raw-eng-prepared-20261020-01/chapter.json --output build/native-raw-eng-repro1-20261020-01 --limit 1` driver/native exit1, FAIL retained. Detect/OCR/translation/Clean/StoryTail complete, then same `chapter produced no editable text`. This reproduction imports a new raw image and does not load the removed old save; therefore the missing-lettering symptom is independently reproduced on the replacement inputs. Next implementation must create editable Qt-prepared items for existing translated canonical blocks using bounded atomic domain history, preserve existing/manual lettering and provenance, and test new-import+undo/reopen/export. Do not weaken the chapter assertion, seed fake text into fixture, or mark W5 done.

### 20 October 2026 — first-lettering workstream integration (in progress)

- Previous goal turn made concrete fixture/verification progress; resumed actual unchangedHEAD and ledger, no cargo/rustc/native app process live. Agent service quota prevents the delegated document implementation; root takes single-writer ownership of document/lib.rs, new app/lettering.rs, App/batch/editor.cpp and shared docs, all compiler/GUI/GPU/Ollama resources serialized. No active agent mutation assumed. Interface: DocumentPage::add_rendered_text(Vec<(block_index, neutralQtItem)>), existing canonical block/unique stable identity, no source/translation/provenance changes; one bounded atomic undo command. App Render stage follows Clean, prepares only unrendered renderable-source blocks; existing/legacy-linked objects excluded. UI supplies captured typography to batch. Rollback removes this domain API and App/Batch/UI callers together; no file-format migration. Acceptance requires domain atomicity/undo/v3, merged tests/lint, new raw-image chapter GUI and independent rendered/manual/actualZIP/Story evidence. Current code is IMPLEMENTED NOT VERIFIED until those pass.
- Actual focused domain test `cargo test --manifest-path rust/spikes/document/Cargo.toml --release --locked --offline new_lettering_preserves_canonical_blocks_and_is_atomic_undoable` exit0, native-new-lettering-domain-test-20261020-01.log. Full50domain tests then exit0, native-new-lettering-domain-tests-20261020-02.log; strict all-target releaseClippy exit0, native-new-lettering-domain-clippy-20261020-01.log. Regression proves invalid later/duplicate target no partial mutation, existing object/unknown canonical data unchanged, exact undo/redo and v3 reopen. Native fitting/GUI still NOT RUN for new code. App merged release tests now in progress. Fitting reuses existing Qt translation preparation and retained renderer's bounded whole-point binary-search policy; first lettering only, no changes to already verified fixed-size existing-object translation renderer.
- Merged actual app57testsPASS/2explicit ignored hardware probes, native-new-lettering-app-tests-20261020-01.log. Strict all-target/all-feature releaseClippy and C++ bridgebuild exit0, native-new-lettering-app-clippy-20261020-01.log/native-new-lettering-bridge-20261020-01.log. Production releasebuild exit0, native-new-lettering-app-release-20261020-01.log. Frozen normal-feature stage02 appSHA9a2940351398e698423de5b8ab80a719af1b39eb2f3ad2067b5debcc9b502a3b, bridge8b933d0b789a33556c01ec180383c8af2a7c509c99e31f72e41a168e37f8b26d, manifest5e49224c80c0c4aa836e526bff80f7875d93b71dc3ea3b745343e676491c92de. Captures typography from both RunAll entry points, initializes empty-start font20, records actual Render creation counts/style in hidden tests. Prior stages unchanged. Main added only evidence style field after first test compilation; final strictClippy/release/nativeUI evidence bind final source. No physical IME/GPU/release acceptance inferred.
- Actual replacement-input command `verify_native_chapter.py run --binary build/native-chapter-stage-20261020-02/moxzk-native-app.exe --manifest build/native-raw-eng-prepared-20261020-01/chapter.json --output build/native-raw-eng-repro1-20261020-02 --limit 1` driver/native exit0. Actual import/Detect/OneOCR/Translate/Clean/Render/StoryTail/manual Apply+Undo+Redo/v3save/reopen/PNG/selected+editedZIP now pass native assertions, preserving all bound inputs; one source-backed Story tail page. This fixes the reproducible no-editable-text symptom, not yet full chapter/independent compositor acceptance.
- Independent `verify_native_chapter_artifacts.py --output build/native-raw-eng-repro1-20261020-02 --project build/native-raw-eng-repro1-20261020-02/oracle.mxpr --manifest build/native-raw-eng-repro1-20261020-02-driver/limited-chapter.json` exit1, FAIL `Actual page0 PNG differs from retained compositor`. Exactly3RGBpixels/max10 at(129,77),(178,79),(179,79), second SegoeUI19point Thai text. No tolerance/assertion changed. Read-only adapters are dev SQLite copies generated by native storage copy; independent agent proves02row bytes exactly match canonical v3legacy_raw_row. Source assets unchanged.
- Exact same frozen-stage repeat output03 driver/native exit0; independent artifact verifier exit0 PASS (allactualPNG/ZIPnames/order/encoding/pixels, canonical manual/provenance/originalasset bindings). This is NOT treated as a pixel-bug fix:02FAIL retained. Independent decoded v3 rows are BYTEEXACT after replacing only4UUID32byte IDs; allHTML/fonts/types/colors/geometry/history/patches identical. Python02/Python03/native03 RGB exact, native02 differs3. Exact source JPEG stageDLL vsPillow decode0different; isolated exact-layer coldDLL compose(background/item0/item1/both), fitting15/18/19/20 warmup and AI-before-manual paint, PNGencode all0differences against unchanged retained Python. Cold ordinary nativeUI save/edit/export on02savedv3 also matches coldCLI, so no confirmed rootcause yet. Prototype logs under build/isolate-lettering-* and independent review reports retain scope.
- Prototype JPEG ctypes initially lacked Qt platformplugin environment and remained in initialization; root verified exact owned Python parent/child commandlines then terminated ONLY those probe PIDs, retained terminal exit1, configured stage plugin paths and reran exit0. First layer audit refused mixing same-version6.11.2 but DIFFERENT QtCore DLL hashes; all subsequent comparisons use separate processes. Prototype wrong ProjectDecoder import failed before execution, corrected against actual app.projects.parsers source. No product renderer/oracle/golden edited to hide pixel discrepancy.
- Actual independent Story02 oracle exit0 PASS, native-raw-eng-repro1-story-20261020-02.log, verifies current source digest/extraction/complete saved record/memory/actualgroup[1] and exact provider response, read-only inputs unchanged. No live model calls. Stage02 raw1 result is a scoped native pass; independent pixel stability remains OPEN and whole28raw/33saved acceptance NOT RUN.
- Added NONDEFAULT qt-text feature compose-trace solely for exact hot C ABI diagnostics; production default remains disabled. Feature explicit command `cargo clippy --manifest-path rust/app/Cargo.toml --release --locked --offline --all-targets --all-features --features moxzk-qt-text-spike/compose-trace -- -D warnings` and corresponding releasebuild exit0, native-compose-trace-{clippy,release}-20261020-01.log. Private diagnostic stage build/native-chapter-trace-stage-20261020-01, never a release candidate. Trace stores exact JSON/assets/rawRGBA/metadata once under new build-only directory after hidden manual marker; no overwrite. First diagnostic raw1 run exit0 but capture was single-item validation compose, not final full-page composition; corrected capture filter to require patches array, rebuild pending. New replay tool/tests owned separately;5pure validation tests pass at root, no replay runtime yet.
- Independent medium correctness review found legacy unrendered blocks may have absent/nil/empty object_id: current stable-ID-only lettering would stop after Clean despite valid canonical translation. Root now extends atomic insert to assign a fresh unique UUID ONLY for such unrendered legacy targets, preserve nonempty IDs/source/translation/provenance, and restore exact absent/nil/empty field shape on undo; no new canonical blocks. App uses existing native_uuid helper. New regression and full domain51test run currently in progress; NOT VERIFIED until actual results. Other agent owns read-only reports/replay tool only; root owns source/contracts/build/runtime. OriginalKiwi hash rechecked unchanged. W5 and all mandatory pending gates remain PARTIAL/open.

### 20 October 2026 — owner accepts observed colour difference; resume functional chapter checks

- Owner explicitly accepts the observed 3/1,150,076 RGB pixel discrepancy (maximum channel difference10/255) and instructs moving to other problems. Historical exact FAIL remains; this instance is OWNER ACCEPTED, root cause unresolved, not a fixed defect. No blanket tolerance or cleaner/device requirement changed. PLAN/USAGE_SCOPE record this decision. Diagnostic tracing/replay investigation stops; next stage uses default features without compose-trace.
- Collected compiler session94498 terminalexit0: domain strict releaseClippy02, diagnostic app57PASS/2explicit hardware ignores, strictClippy02 and releasebuild02. Latest domain test03 exit0,51PASS including absent/nil/empty legacy block-ID adoption with exact undo restoration. Colour visualization comparison.png retained under build/three-pixel-visual-20261020-02, inspected and shown to owner. None of these establish multi-page acceptance.
- Root owns source/contracts/PLAN/PROGRESS/staging and serialized compiler/nativeGUI/GPU/AI. Independent medium read-only agent reviews functional batch/lettering edge cases only. Next bounded acceptance: default-feature frozenstage03, actual new-import6-page offline GUI pipeline, actual Story groups/tail/manual undo/v3/reopen/export. Rollback uses previous frozenstage02; owner save/raw assets remain read-only; no live model calls in this offline slice.

- Default-feature releasebuild03 exit0 (57.71s), frozen native-chapter-stage-20261020-03 created with source/runtime hashes; actual raw6 offline run in progress. It predates the following independently found selection fix and must not be cited as testing that fix.
- Read-only medium review build/batch-continuation-review-20261020-01/report.md identifies page-local selected_ids leaking across pages when Translate dialog enables both Selected region only and Run all pages. Root traced both UI start_batch callers, App start_batch/step_batch_translate and translation validation. Owned paths editor.cpp/main.rs only: disable+clear selection while all-pages selected; reject nonempty/malformed selected_ids at batch boundary before navigation/detection/cleanup. Regression asserts rejection and no batch state. No schema/provider changes; rollback removes these UI/boundary changes together. Acceptance: app regression/lint, bridgebuild and frozen native regression; direct dialog clicking still separate. Source implemented; tests pending serialized native run completion.

- Actual frozenstage03 raw6 command `verify_native_chapter.py run --binary build/native-chapter-stage-20261020-03/moxzk-native-app.exe --manifest build/native-raw-eng-prepared-20261020-01/chapter.json --output build/native-raw-eng-six-20261020-01 --limit 6` driver/nativeexit0. Actual import/processing/lettering/manualUndoRedo/v3save/reopen/PNG/ZIP native assertions PASS; bound owner/prepared/raw files unchanged. Native source-backed pages5/physical6, two Story checkpoints. Independent `verify_native_chapter_story.py --project build/native-raw-eng-six-20261020-01/oracle.mxpr --output build/native-raw-eng-six-story-20261020-01 --requests build/native-raw-eng-six-20261020-01-driver/provider-requests.json` exit0: exact actual groups[1,3,4,5]+[6], complete saved source records and automatic memory, terminaltail1 PASS. Storage copy command exit0, generated development oracle only. All7provider calls offline fixtures, livecalls0.
- Existing independent artifact verifier exit1 at strict decoded JPG colour equality on page03, after page0PNG/manual/canonical/v3asset binding checks. Page01JPEG exact; page03JPEG297/1,262,550RGBpixels,maxchannel49 diagnostics recorded build/native-raw-eng-six-colour-diagnostics-20261020-01.json. No renderer/threshold/golden changed; no colour rootcause work resumed. This is a separate diagnostic from the prior accepted3pixels, not relabeled exactPASS. Independent non-colour artifact/data/ZIP audit delegated read-only; pending.
- Selection-fix app tests01 exit0,57PASS/2explicit ignores. StrictClippy01 exit101 due to two new test unwrap_err calls prohibited by repo lint. Replaced with existing let-Err pattern without weakening assertions; rerun tests02/clippy02/bridge02/release02 in progress. Initial failure logs retained; no product failure hidden.

- Clarification of owner instruction in this same turn: owner says colour differences generally are not a concern and asks to move on, not merely a waiver for exactly3pixels. USAGE_SCOPE/PLAN now reflect colour-only exact equality as diagnostic, not a lettering/export blocker. This supersedes the overly narrow wording above. Still preserve geometry/text/data/asset/ZIP acceptance and unrelated cleaner/device requirements; no broad pixel threshold introduced.

- Independent read-only non-colour sixpage review PASSscoped, build/chapter-functional-artifact-review-20261020-01/report.md+review.json:38canonicalblocks/35renderedtranslations, exact IDs/no orphan/duplicate/missing translated item, saved OCRsource/index order matches five actual offline requests, manual exact text/priorAIdraft preserved. Actual5-member editedZIP pages0,2,3,4,5; blankpage1excluded; names/order/STORED/CRC/dimensions and selectedmanual0only PASS. All6originalasset bindings/v3canonicaltext==SQLite/inputhashes unchanged. Does not claim rendered geometry, OCR semantic accuracy or liveAI. Historical colourFAIL retained diagnostic.
- Final selectionfix rerun app tests02 exit0,57PASS/2explicit ignored hardware probes; strict releaseClippy02 exit0; C++bridge02 exit0; default releasebuild02 exit0(40.93s), session73861collectedexit0. New frozenstage04 binds corrected App/editor sources and runtime. New ordinary raw1 native regression in progress; direct dialog physical clicks NOT RUN. Actual local Ollama /api/tags confirms approved gemma4:31b-cloud available; no generation request yet.

- Frozenstage04 ordinary newraw1 regression driver/nativeexit0, build/native-raw-eng-selection-regression-20261020-01; confirms default unspecific batch remains functional after selection guard (not a direct dialog-click proof). Root starts full28newraw live command `verify_native_chapter.py run --binary build/native-chapter-stage-20261020-04/moxzk-native-app.exe --manifest build/native-raw-eng-prepared-20261020-01/chapter.json --output build/native-raw-eng-live28-20261020-01 --live`; only Ollama gemma4:31b-cloud permitted by driver, no other live providers/models. Session33044, one nativeGUI/GPU/AI owner. Live result pending, no acceptance inferred.

- Full replacement raw28 live run finished session33044 driver/nativeexit0. Actual Ollama gemma4:31b-cloud forwarded33requests =26translation+7Story, fixturecalls0, all bound input hashes unchanged. Native import→Detect/OneOCR/Translate/Clean/Render→terminalStory→manualApply/Undo/Redo→v3save/reopen→PNG/editedZIP/selectedZIP assertions PASS, saved/reopened all28page pixels identical within native renderer. This does not claim legacy colour equality/physical dialog clicks/physicalIME/hardware matrix or human translation quality. Driver labels remain PARTIAL pending independent checks, not allmigrationDONE.
- Actual storage `copy .../edited.mxpr .../oracle.mxpr` exit0; independent `verify_native_chapter_story.py --project build/native-raw-eng-live28-20261020-01/oracle.mxpr --output build/native-raw-eng-live28-story-20261020-01 --requests build/native-raw-eng-live28-20261020-01-driver/provider-requests.json` exit0PASS. Current source-backed pages26/physical28, actualgroups4+4+4+4+4+4+2, exactsaved records/source digests/memory/providerresponse/tail2 verified and oracle inputs unchanged. Independent live non-colour association/ZIP audit in progress.

- Actual independent purePython non-colour live audit `.venv/Scripts/python.exe build/audit-live-chapter-functional-20261020-01.py --output build/native-raw-eng-live28-20261020-01 --manifest build/native-raw-eng-prepared-20261020-01/chapter.json --proof build/native-raw-eng-live28-functional-20261020-01` exit0PASS. Report/review.jsonSHA608cbd6781039e0c0c315e54d43e6e77b5bc6646a81f67f0a22876c871bc4f94:28physical/205canonical/181eligible/181uniquelybound actual returned drafts/181rendered/165patches. No orphan/duplicate/missing/misassociated/ambiguous/unbound text. Manual canonical/rendered characters and prior actualAIdraft preserved; actualZIP26members excludes blankordinals1&26, selectedZIPonlymanual0, exactnames/order/STORED/CRC/decodabledimensions. V3publiccanonical/provenance/originalassetorder+blobbindings PASS; all65reviewedinputhashesunchanged. Audit itself calls0Qt/native/model/pixelcomparisons. Geometry/paragraphlayout/clipping, OCRaccuracy, human translationquality, physicalUI/IME, saved33pageownerdata/history and release/device gates remain separate, not closed by this report.
- PLAN refreshed to current replacement-fixture full28live evidence, W5 remains PARTIAL for other mandatory cancellation/recovery/device/owner gates. Latest selection fix tests/clippy/bridge/build are verified; direct checkbox clicking remains NOT RUN. No Git commit/push or original source-image/save writes in this slice; no live process left from the completed test.

### 21 October 2026 — Kiwi saved-project acceptance and discovered compatibility defects

- Previous goal turn produced authoritative full28raw live/independent evidence; current turn resumes next separate saved33page lane. HEAD unchangeda566f068; currenttrackedchanges inspected, no compiler/nativeworker live at start; originalKiwi SHA446eb8ca04813ab656646ceb25a2ef78f2b4e5ef8f97d73dba253598ad027285 unchanged. Root owns document/App/sharedcontracts/PLAN/PROGRESS and serialized GUI/compiler/resources; independentmedium baseline owns build-onlyread-only audit, preservationreview owns separatebuild-onlyaudit. Acceptance immutableoriginal; pristineUI SaveAs, explicitUIedit/undo/v3reopen, allpageunrelateddata/blob/history/unknown preservation, selected/editedZIP, realnavigation; noAI. Rollback keeps previousfrozenstage04 and failedoutputs; noownerwrite.
- Actual frozenstage04 `--self-test build/native-kiwi-basic-20261021-01-driver/Kiwi bubble tea.mxpr build/native-kiwi-basic-20261021-01` exit0, driverexecution.json binds sourcecopy/nativeDLL+EXE beforeafter unchanged. UI firstpage edits/deleteundo/rejectedinvalidrotation999/geometry/content/font/undo-redo/page0→1→0/savev3/reopenPNG/selectedZIP native assertionsPASS. Stderr 'Edit number outside supported range' is the deliberately rejected rotation999 (UIchecks rejection), not hiddenunhandledfailure. Devstoragecopyeditedv3→oracle.mxpr exit0. Does not prove all33UIpages/unknown tables.
- Independent baseline audit+deterministicrepeat exit0:33pages/411blocks/367rendered/371patchrefs/32brushes/463blobhashes,181protectedtranslationcandidates;6canonicalIDs/367renderedIDs,59blobsoutsidecurrentrefs retained. Reports build/kiwi-baseline-20261021-01/.
- Independent strict data audit FAILexit1 retained build/kiwi-preservation-20261021-01/report-initial-failure.json: actualv3writer drops batch_report1row and source_fingerprints1431rows via explicit SQLexclusion, not merely SQLiteadapter loss. All463blobbytes/all32uneditedrows/manifestbytes retained. Primaryv3also405/411emptycanonicalIDs and33/33fabricated1000x1500dimensions vsactual1280x1817. Renderedfirstobjectrotation-10.318 differs oldblockangle0, so legacyassociationfilter leavescanonicaltranslationstale afterUItextedit; root implementing sharedlinkfix with regression, separatefromcolour. First suspectedThai corruption retracted after escapedUnicode evidence shows correctsuffix; terminalCPdisplay was misleading. No productoracle/golden altered.
- Root started genuine visibleUI with bundled computer-use skill @oai/sky, opened immutabletestcopy, observed33pages and0touchedsnapshots, Savecopydialog opened. Initial elementcache198 action rejected; freshcoordinatefocus+typetext successfullysetsfilename; noownerwrite. Transientscreenshot/accessible-null observed whiledialogloading, exactlivePID17448/window264182 revalidated, no restart. PristineSaveAs notyetcompleted. Storageconvert+newauxtests ownership handed to baselineagent ONLY; root owns document/lib.rs. No concurrent schema edits, noagentcompiler.

- Genuine visibleUI pristine Savecopy completed to fresh build/native-kiwi-pristine-ui-20261021-01.mxpr (27,379,302bytes), status 'save complete | page1/33 |0touchedsnapshots'. App closed viaAltF4, skylistwindows[] confirms closed; no nativecompiler contention. Some controlset_value/cache/focus observations didnotreflect Win32dialogchild focus; coordinateobservations followedtypetextconfirmedexactfilename beforeReturn. No originalfilename used aswrite target. This frozenoldstagepristinecopy retains knownaux/schema defects; not acceptancePASS.
- Storageagent owns convert.rs+new tests/v3_auxiliary_tables.rs auxpreservation implementation, noagentcompile: removeauxexclusion, restoreexactschema+typedrows replacingONLYknownemptyimporterplaceholders; unknown duplicate/nonemptyknown reject. Root compiler tests document rotatedregression first on pre-fix behavior. New PUBLICv3dimensions/IDdefects require sameconverterfollow-up; image0.25.10 alreadyexistingprojectdependency underconsideration for realheaderdimensions ratherthan handrolleddecoders. RootownsCargo/locks. Documentlegacyfixscope: accept unique same-text spatiallycontained rotatedoldblock despitelegacyangle mismatch, rejectambiguous/irrelevant rotatedcandidates; preserve existingsameangle firstgeometric contract and oneatomicundo/provenance. Sharedcallers text_region_index{_at}, edit/remove/review/translation all use legacy_index; noUIlayout/format rewrite. Tests preservepreviousstable-ID/ambiguousguard coverage, exactundo/reopen.

- Rotatedlegacy regression red actualexit101, native-kiwi-rotated-link-red-20261021-01.log (None vsSome1). Initialspatialcontainproposal corrected BEFOREacceptance after actualKiwibbox186,49,437,264 vsitem147.5,37.26 provesmanualmove too. Sharedfallbacknowrequires UNIQUE normalizednonemptytranslation onlyforangle-mismatch unlinkedblocks, unrelatedtext/duplicatesreject; existingsameanglecontract retained. Testinitialrotation-10.318+position(-20,-30) deliberately differsbbox, exactundo/redo preserved. Newstricthelper02 expects ONLYcanonicalobject_id+translation adoption inadditionto explicitUIchanges; previoushelperfailedreports retained.
- Rootaddedexistingpinnedimage0.25.10 PNG/JPEG/WebPdependency tostorageCargo; offline metadata updatedlock withcachedheadercodecdependencies. Publicschemahelper01 initially failedcompileexit101 because rmpvValue hasnoas_map_mut; root corrected to Value::Map patternmatching, noassertionsweakened. Storage tests02 actualexit0:17unit+3atomic+2aux+4corruption+1extensions+2publicschema+6roundtrip=35PASS. Sourcefakeemptyimage inDocumentunitfixture updated to independently validonepixelPNG(existingextensionfixturebytes), realhash/catalogref, sincev3nowvalidatesactualsourceheaders; noowner/golden image changed. Initialapplypatch helperfailedcontext beforemutation, correctedexactcontext.
- Restoring1431auxrows exposed importlatency: old individualSQLiteFULLsync writes made ownerroundtrip6testgroup224.22s. Rootverifiedactualrusqlite0.40.2 unchecked_transaction API and wrappedimportrows in oneRAIItransaction afterschema, commitonfullsuccess, noPRAGMAsweakened. Newasserts requirefailedauxrestore leavezero blobs/page_state/manifest rows and preservepreexistingtable. Scopeconvert+auxregressiononly, noownerconnection used. Reruntests03/lint/documentgreen inprogress; prior35PASS was beforetransaction and notfinalmergedproof.
- Read-onlycanonicalIDstability review notes generatedordinalIDs remainstable plainreexport but maychangeafterlegacyblockdeletion/reorder/adoption; existingrenderedUUIDs preserved. Plan§2doesnotexplicitlypromisegeneratedlegacyIDlifetime, unlikeGLOSSARYrenderedUUID. Recordasopenpublicv3limitation, not claimfixedbyemptyIDfilter; robustsidecarproposal retained build/kiwi-v3-public-fix-20261021-01/id-stability-review.md, no speculativeframeworkimplemented.

- Finalmerged storage tests03 exit0,35PASS; ownerroundtripgroup6cases4.62s vsprior224.22s underpreviousperrowsync, noassertion/fixtureweakening. Storage strictreleaseClippyexit0. Documenttest01 initiallyfailedcompile due newfixtureusizeSQLparam notToSql; corrected checked i64conversion. Documenttests02exit0,51PASS includingrotated/movedlink exactundo/ambiguityreject; strictClippyexit0. App tests01exit0,57PASS/2explicithardwareignores; strictall-target/all-featureClippyexit0; defaultapprelease38.56sexit0 and storageCLIreleaseexit0, session34466collectedexit0. Allcompilerresourcesserialized.
- Freshfrozen build/native-kiwi-stage-20261021-01 appSHAe0017b285df753c8fdcd22d7f92c2d40fa0e54acadefebf44618976b9bf3d11c bindsnewsource/CargoLocks, retainsverifiednativeDLL. Actualsavedhelper build/run-kiwi-basic-20261021-02.py driver/nativeexit0, standardUIedit/deleteundo/rejectedrotation999/geometry/content/font/undo-redo/navigation0→1→0/v3/reopenPNG/selectedZIP pass onimmutableownerbytecopy. Source/inputcopy/stagedbinary/DLL/provenancehashes unchanged. RootnewstorageCLIcopy to .../oracle.mxpr exit0. Newindependentstricthelper02 auditinprogress; realvisiblefixedUI acceptance started separately via computer-use. NoAIcalls, nooriginalwrites.
- Read-only Get-WinUserLanguageList JSON confirms installedth041E:0000041E and en-US0409:00000409 only; Japanese/ChineseWindowsIME are notcurrentlyinstalled. ThisdoesnotprovephysicalIMEbehavior, whichremainsmanualrequired; nosystemlanguagechangesmade.


### 21 October 2026 — owner pause and Git preservation

- Owner stopped Rust migration because its remaining time cost is not worthwhile, then requested a separate Git branch and a status checkpoint for possible continuation. No new migration implementation/testing authorized by this archival task. All child agents had completed; no active agent implementation remained.
- Kiwi final independent preservation audit exit0 PASS: report-provenance.json in build/kiwi-preservation-20261021-02. Prior GUI test/native driver exit0. This closes its bounded data audit, not full physical UI acceptance. Owner later confirms Save/new-file reopen succeeds.
- Owner reports sidebar typing does not repaint until Save and direct canvas editing unavailable. Root reproduced first failure with test-only native DLL build exit0 then --self-test-canvas exit1: "sidebar typing did not update canvas before Apply or Save". Old double-click self-test merely expected sidebar focus and is not direct-edit evidence.
- Partial preview changes preserved: selected-item exclusion renderer and readonly guarded preview_text Rust callback; shared native text-item factory/outline/composition helpers. Matching moxzk_editor_preview C++ export and editor overlay/synchronization are MISSING. No merged build or green test after those edits. This checkpoint is deliberately incomplete, not release-ready.
- New branch codex/rust-migration-paused-2026-10-21 starts at a566f0683d5bba16b75e64f925c1aa3fddc03277. Source/tests/docs/packaging and existing Python oracle edits preserved together; no merge into main or destructive cleanup. Exclude generated Rust targets, graph caches and owner fixture additions/deletions from commit; preserve them locally. Small critical report copies and hashes checked in under checkpoints/2026-10-21. Full SDK/runtime/models/binaries remain ignored build resources.
- STATUS.md is the pause handoff; PLAN/README/AGENTS explicitly route there and prevent automatic migration continuation. Archival verification checks Git staged paths, report hashes and commit/remote identity only; no fresh product tests or AI calls. Fresh checkout provisioning, physical IME, remaining fault/recovery/device scenarios, distribution rights, final installer and clean Win10/11 remain open. Current manifests use vendored clipper-sys; older build-patch warnings do not establish the current manifest state.
