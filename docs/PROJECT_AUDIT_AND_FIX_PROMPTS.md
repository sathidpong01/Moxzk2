# Project Audit Report and Fix Prompts (Moxzk Avalonia)

This document consolidates the Moxzk Avalonia source audit findings across real bugs, overlooked edge cases (accumulating cache files and unbounded memory), and missing companion capabilities that leave existing features feeling incomplete. It also provides ready-to-copy prompts to instruct an AI coding agent to implement and verify the fixes wave by wave.

---

## 1. Overview, Scope, and Owner Guardrails

- **Goal:** Organize all remediation work into 6 ordered waves (Wave 1 through Wave 6) by risk and user-visible impact so changes can be implemented and verified safely in isolated batches.
- **Target platform:** Windows x64 (`net10.0`, Avalonia `12.1.5`, Semi.Avalonia `12.1.0.2`)

### Explicit Guardrails and Out-of-Scope Items (Do Not Touch)

1. **Do NOT alter text-box corner resizing (`ResizeLettering` in [PageCanvas.cs](../src/Moxzk.Desktop/Controls/PageCanvas.cs)):**
   Dragging the bottom-right corner handle to resize a text box while proportionally scaling `FontSize` (`Math.Sqrt(width / text.Width * (height / text.Height))`) is an intentional owner design choice. **Do not change the formula, do not disable proportional font scaling on corner drag, and do not add separate edge handles for font-locked reflow resizing.**
2. **Do NOT add Webtoon / Manhwa / Long-strip detection (`> 3.5 : 1` aspect ratio):**
   Keep the existing aspect ratio guard in `LocalDetection.ValidatePage` ([LocalDetection.cs](../src/Moxzk.Desktop/Detection/LocalDetection.cs)) as is. Do not implement vertical sliding-window slicing or a long-strip splitter on import.

### Shared Implementation Principles Across All Waves

- Preserve `.mzk` and `.moxzk` project file compatibility according to [ProjectFile.cs](../src/Moxzk.Desktop/Persistence/ProjectFile.cs) (if new persisted fields are introduced, validate versioning and legacy load paths thoroughly).
- Integrate every document mutation with the Undo/Redo system (`EditorDocument` and `EditHistory`).
- Keep Moxzk's in-app UI strings in Thai following existing wording and styling conventions, and keep Compiled Bindings enabled across all AXAML files.
- Verify every completed wave with `pwsh -File ./scripts/build.ps1`, confirming `0 warnings, 0 errors` under `-warnaserror` and a passing `Moxzk.Smoke` run.

---

## 2. Detailed Remediation Report by Wave

### Wave 1 (P0): Image Integrity, Workflow Cache GC, `IsDirty`/Undo, and Recovery

- [x] **1.1 Fix EXIF Orientation mismatch (90°/180°/270°) causing saved `.mzk` files to fail on reopen**
  - **Files:** [ImageImport.cs](../src/Moxzk.Desktop/Imaging/ImageImport.cs) (`DecodeImport`, `DecodeArtwork`, `DecodeThumbnail`, `ValidateHeader`, `VerifyArtworkHeader`) and [SkiaBuffers.cs](../src/Moxzk.Desktop/Imaging/SkiaBuffers.cs)
  - **Symptom & root cause:** During initial import, `DecodeImport` calls `SKCodec.GetPixels(...)`, which does not apply `codec.EncodedOrigin`, and stores pre-rotation `PixelWidth`/`PixelHeight` in `PageDocument`. When reopening the saved `.mzk` project, `DecodeArtwork` uses Avalonia's `new Bitmap(stream)`, which auto-orients EXIF metadata. For 90°/270° images, width and height swap and trigger `image.PixelSize.Width != stored.PixelWidth`, throwing `InvalidDataException` and blocking the project from opening. For 180° images, the file opens upside down relative to text frames and clean patches.
  - **Required fix:** Handle `SKCodec.EncodedOrigin` consistently across all decoding paths (`ImageImport` and `SkiaBuffers`). On new imports in `DecodeImport`, if `codec.EncodedOrigin != SKCodecOrigin.TopLeft`, rotate/flip pixels to `TopLeft`, re-encode the normalized artwork bytes into `page.Artwork`, and record post-rotation dimensions so Avalonia, SkiaSharp, Detection, OCR, Clean, Color Sampler, and Export agree on orientation and dimensions. Keep existing `.mzk` files whose stored dimensions already match working safely.
  - **Acceptance criteria:** Add smoke tests importing JPEG/WebP fixtures with EXIF Orientation (e.g., 90°, 180°, 270°), saving to `.mzk`, reloading successfully, and asserting matching dimensions and pixel orientation.

- [x] **1.2 Fix unbounded `WorkflowCache` `.blob` accumulation (1 GiB lock-out) and leaked `unsaved-*` folders**
  - **Files:** [WorkflowCache.cs](../src/Moxzk.Desktop/Persistence/WorkflowCache.cs) (`PutAsync`, `MaximumBytes`) and [MainWindow.Automation.cs](../src/Moxzk.Desktop/MainWindow.Automation.cs) (`CreateAutomationCache`, `MoveAutomationCacheAsync`)
  - **Symptom & root cause:** `WorkflowCache` enforces a `1 GiB` per-project `.blob` cap, yet has no method to delete unreferenced `.blob` files. Furthermore, `MoveAutomationCacheAsync` copies blobs from `unsaved-<DocumentId>` to the saved project cache via `CopyToAsync` without deleting the source directory. Once a project reaches 1 GiB, the app raises `"พื้นที่ร่างงานอัตโนมัติครบ 1 GiB · บันทึก/รับงานก่อนเริ่มชุดใหม่"` and permanently blocks automation for that project even after drafts are accepted and saved.
  - **Required fix:**
    - Add `PruneUnusedBlobsAsync(WorkflowRun? activeRun)` on `WorkflowCache` to keep only hashes referenced by the active `run.json` / `WorkflowPayload` (including nested hashes in `Clean`, `Readings`, `Artwork`, `DraftHash`, etc.), remove orphaned `.blob` files, and recalculate `_blobBytes`.
    - Add `DeleteDirectoryAsync()` on `WorkflowCache` (enforcing path containment and rejecting reparse points) to remove `unsaved-*` directories after `MoveAutomationCacheAsync` completes or when closing/discarding an unsaved project.
    - Prune stale, unused `unsaved-*` cache directories during app startup.
  - **Acceptance criteria:** Add smoke tests verifying that `PruneUnusedBlobsAsync` retains referenced blobs, removes unreferenced ones, updates `_blobBytes`, and that `MoveAutomationCacheAsync` deletes the old `unsaved-*` directory.

- [x] **1.3 Fix `EditorDocument.SameContent` (`IsDirty`) omitting `Paint`, unsafe `TranslationSources` comparison, and unbounded `_undo` memory**
  - **Files:** [EditorDocument.cs](../src/Moxzk.Desktop/Editing/EditorDocument.cs) (`SameContent`, `_undo`)
  - **Symptom & root cause:**
    - `SameContent` omits `Paint = current.Paint` from its `previous with { ... }` projection and never compares `PaintTile` contents, falling back to `ImmutableArray<PaintTile>` reference equality.
    - `SameContent` compares `TranslationSources` (`ImmutableDictionary`) with `SequenceEqual(...)`, which depends on enumeration order rather than key-value equality.
    - The `_undo` stack has no memory bound, so hundreds of brush, eraser, or clean-restore strokes retain encoded PNG `PaintTile`/`CleanPatch` buffers indefinitely.
  - **Required fix:**
    - Include `Paint = current.Paint` in the `with` comparison and compare both `Paint` and `Patches` by coordinates, dimensions, and `Image.Span.SequenceEqual(...)`.
    - Compare `TranslationSources` order-independently (equal `Count` and matching `TryGetValue` for every key).
    - Bound `_undo` memory using a byte budget for image-layer deltas (optionally combined with a step cap while preserving a reasonable minimum number of recent steps), keeping `CaptureEditHistory` and `RestoreHistory` consistent.
  - **Acceptance criteria:** Add smoke tests verifying `IsDirty` after editing and reverting `Paint`, `Patches`, and `TranslationSources` constructed in different orders, plus a test verifying oldest undo entries trim when the budget is exceeded.

- [x] **1.4 Fix auto-recovery gaps (`RecoverySession` and `MainWindow.Recovery.cs`)**
  - **Files:** [MainWindow.Recovery.cs](../src/Moxzk.Desktop/MainWindow.Recovery.cs) (`CheckpointRecoveryAsync`, `WriteRecoveryAsync`) and [RecoverySession.cs](../src/Moxzk.Desktop/Persistence/RecoverySession.cs) (`FindAbandoned`)
  - **Symptom & root cause:**
    - `CheckpointRecoveryAsync` omits `snapshot.Dialogue == previous.Dialogue` when checking whether state changed since the last checkpoint.
    - Every auto-recovery write overwrites `StatusText.Text`, clobbering active tool hints.
    - If the app crashes before writing its first recovery `.mzk` file, a folder containing only `session.lock` stays orphaned inside `recovery/` forever.
  - **Required fix:** Include `Dialogue` in the `CheckpointRecoveryAsync` dirty comparison, avoid overwriting `StatusText.Text` while the user is in an interactive canvas mode (`AddMode`, `RegionMode`, `PaintMode != PaintTool.None`, or `IsEditingSelection`), and have `FindAbandoned` delete `session.lock` and empty session directories (best-effort) when the lock can be acquired and no valid recovery file exists inside.
  - **Acceptance criteria:** Add smoke tests for `Dialogue`-triggered recovery checkpoints, preserved `StatusText` during interactive canvas modes, and cleanup of empty recovery directories.

#### Wave 1 verification · 2026-12-30

- The baseline import ignored EXIF. With the pinned Avalonia 12.1.5 headless backend, reopening the test images retained the encoded dimensions, so the reported automatic width/height swap was not reproduced. New non-TopLeft imports store oriented PNG pixels within the existing 64 MiB artwork limit. Legacy project artwork retains its original pixel grid for lettering and patches.
- Unsaved caches previously used the same path-hash naming scheme as saved projects. Startup leaves unidentified hash folders alone. New temporary folders have document IDs and a session lock. The sweep waits seven days and skips live sessions, pending migrations and links. Draft pruning runs at workflow and save boundaries. An isolated Windows junction check preserved the target, and a 1 GiB sparse orphan blocked writes until pruning freed the quota.
- Undo tracks changed Paint and Clean image buffers with a 128 MiB budget and keeps at least the latest edit. This is a history budget, not a limit on total application memory.
- `dotnet run --project tests/Moxzk.Smoke -c Release -- --wave1` passed all eight JPEG/WebP orientations, preview/export/crop/sampler parity, 31-page PNG roundtrip and lazy opening, cache ownership and failed-move retry, history navigation, recovery and automation checks. Tests use local fixtures and simulated cloud responses.
- `pwsh -NoProfile -File ./scripts/build.ps1` passed the locked Release build with zero warnings and errors, the standard headless suite and Windows x64 publish. The default run skips four optional model/image checks. See [WaveOneChecks](../tests/Moxzk.Smoke/WaveOneChecks.cs), [RecoveryChecks](../tests/Moxzk.Smoke/RecoveryChecks.cs) and [AutomationChecks](../tests/Moxzk.Smoke/AutomationChecks.cs).
- Supplemental runs passed single and batch detection, native Clean, and guided workflow. The guided OCR wait timed out under concurrent load, then passed in isolation with both the public fixture and English page 1. The separate legacy Clean owner-image assertion expects a dialogue at (700, 230) in a different image and failed on English page 1. A separate check using (61, 1584, 149, 91) on page 1 reduced dark pixels from 2,221 to zero, preserved original artwork bytes and gave identical OCR before and after project reload. The legacy assertion was left unchanged.

---

### Wave 2 (P1): Image Import, Drag & Drop, Page Locking, and Open Flow

- [x] **2.1 Apply natural numeric sorting (`PageFileOrder`) in the File Picker (`Ctrl+O` / Insert Pages)**
  - **Files:** [MainWindow.axaml.cs](../src/Moxzk.Desktop/MainWindow.axaml.cs) (`ImportClicked`, `ImportFilesAsync`) and [MainWindow.PageDrop.cs](../src/Moxzk.Desktop/MainWindow.PageDrop.cs) (`PageFileOrder`)
  - **Symptom & root cause:** Drag-and-drop sorts files with `PageFileOrder` (`CompareOptions.NumericOrdering | CompareOptions.IgnoreCase`), whereas the File Picker iterates the raw array returned by Windows. With `Shift+Click` multi-selection, Windows frequently puts the last-focused file first, making the final page appear as page 1.
  - **Required fix:** Reuse `PageFileOrder` to sort `files` before importing in `ImportClicked` / `ImportFilesAsync` so import, insert, and drag-and-drop always agree on ordering.
  - **Acceptance criteria:** Add a smoke test verifying `[ "10.png", "2.png", "1.png" ]` resolves to `1.png`, `2.png`, `10.png` through both paths.

- [x] **2.2 Enable Drag & Drop on `CanvasWorkspace` / `EmptyCanvas` plus folders, `.mzk`/`.moxzk`, and Explorer `Open with`**
  - **Files:** [MainWindow.axaml](../src/Moxzk.Desktop/MainWindow.axaml) (`CanvasWorkspace`, `EmptyCanvas`), [MainWindow.PageDrop.cs](../src/Moxzk.Desktop/MainWindow.PageDrop.cs), and [App.axaml.cs](../src/Moxzk.Desktop/App.axaml.cs) (`StartupProject`)
  - **Symptom & root cause:** The empty-state canvas text says `"หรือลากภาพมาวาง"` (or drag images here), yet `DragDrop.AllowDrop="True"` and `DropEvent` are attached only to the narrow 200 px left `PageDropSurface`. Dropping on the center canvas fails, and collapsing the pages panel or entering focus mode (`F11`) disables drag-and-drop completely. Folders, `.mzk`/`.moxzk` drops, and opening image files via command-line args (`Open with`) are also unsupported.
  - **Required fix:**
    - Enable `DragDrop.AllowDrop="True"` and attach drag/drop handlers on `CanvasWorkspace` with a subtle drop indicator so dropping works on both the empty state and active canvas (including when the left panel is collapsed or in `F11`).
    - Support dropping image folders (`IStorageFolder`) by reading supported top-level image files sorted by `PageFileOrder`.
    - Support dropping `.mzk` / `.moxzk` files to open the project via `RunFileOperationAsync` and `OpenProjectFromAsync`.
    - Extend `App.axaml.cs` to accept one or more image file paths via command-line arguments (`Open with`) in addition to project files.
  - **Acceptance criteria:** Verify dropping images onto the empty and active canvas (including collapsed rail / `F11`), dropping a folder of images, dropping a `.mzk` project file, and parsing startup image arguments.

- [x] **2.3 Lock page deletion and reordering while `GuidedPagesLocked` is active**
  - **Files:** [MainWindow.Pages.cs](../src/Moxzk.Desktop/MainWindow.Pages.cs) (`RefreshPageCommands`, `MovePageClicked`, `RemovePageClicked`, `PageListKeyDown`), [MainWindow.PageDrop.cs](../src/Moxzk.Desktop/MainWindow.PageDrop.cs) (`PageDragOver`, `PageDropped`), and [MainWindow.Files.cs](../src/Moxzk.Desktop/MainWindow.Files.cs) (`RefreshFileState`)
  - **Symptom & root cause:** During `GuidedPagesLocked`, import/insert buttons are disabled, but delete, move up/down buttons, `Alt+Up`/`Alt+Down`/`Delete` shortcuts, and page drag-reordering only check `CanManagePages`. `RefreshFileState()` also omits calling `RefreshPageCommands()`.
  - **Required fix:** Enforce `!GuidedPagesLocked` across page deletion and reordering buttons, keyboard shortcuts, and drag-and-drop handlers, and invoke `RefreshPageCommands()` from `RefreshFileState()`.
  - **Acceptance criteria:** Add smoke tests verifying that page removal and reordering are blocked via buttons, shortcuts, and drag-and-drop whenever `GuidedPagesLocked` is true.

- [x] **2.4 Confirm unsaved changes before decoding the next project + add Recent Projects, Replace Page Artwork, and multi-page management**
  - **Files:** [MainWindow.Files.cs](../src/Moxzk.Desktop/MainWindow.Files.cs) (`OpenProjectCoreAsync`), [MainWindow.WorkspaceMemory.cs](../src/Moxzk.Desktop/MainWindow.WorkspaceMemory.cs), [MainWindow.Pages.cs](../src/Moxzk.Desktop/MainWindow.Pages.cs), [MainWindow.axaml](../src/Moxzk.Desktop/MainWindow.axaml), and [EditorDocument.cs](../src/Moxzk.Desktop/Editing/EditorDocument.cs)
  - **Symptom & root cause:**
    - `OpenProjectCoreAsync` reads and decodes the entire target project into `staged` before calling `ConfirmUnsavedAsync`; cancelling wastes load time and holds two decoded projects in RAM simultaneously.
    - `WorkspaceMemory` tracks up to 100 projects but stores only SHA-256 path hashes, so there is no Recent Projects menu.
    - There is no "Replace Page Artwork" command to swap a page's raw image without losing regions, translations, clean patches, and paint strokes.
    - `PageList` is single-select only, preventing bulk delete or bulk reorder.
  - **Required fix:**
    - Move `ConfirmMcpBusyAsync` and `ConfirmUnsavedAsync` ahead of reading/decoding the new project in `OpenProjectCoreAsync` (performing only lightweight path/header checks beforehand if needed).
    - Persist full paths in a backward-compatible `RecentProjects` field in `WorkspaceMemory`, hide missing files, and expose a Thai Recent Projects menu (with a clear-history option) on the Open button and `EmptyCanvas`.
    - Add an undoable "Replace Page Artwork" action (keeping `Regions`, `Texts`, `Patches`, and `Paint` when dimensions match, and prompting clearly about existing patches/paint or dimension mismatches).
    - Support multi-selection in `PageList` to delete or reorder multiple pages as a single Undo step.
  - **Acceptance criteria:** Add smoke tests covering confirmation order before decode, Recent Projects (including missing files), Replace Page Artwork with Undo, and multi-page delete/reorder with Undo.

#### Wave 2 verification · 2026-12-30

- The file picker and page drop now share numeric filename sorting. Canvas drops append, thumbnail drops use the insertion gap, and folders contribute top-level images only. Dropping a single project uses the normal open flow.
- Right-click Open or use the empty workspace to access recent projects. The workspace saves up to 12 full paths, filters unavailable files when opening the menu and keeps reading positions when clearing the list.
- Ctrl and Shift select pages. One Undo restores a group move or removal. Guided runs lock page changes until the run finishes or ends. Same-size artwork replacement keeps the page ID and editable layers. A size change requires confirmation before replacing the page and its layers, with Undo available.
- [Page management checks](../tests/Moxzk.Smoke/PageManagementChecks.WaveTwo.cs) passed picker and insert order, routed empty/active/collapsed/F11 drops, folders, both project extensions, startup image arguments, legacy workspace data and restart, missing files and clearing history, replacement previews, thumbnail refresh, save/reopen, Ctrl/Shift, disjoint moves, group drag, Delete, Undo/Redo and guided locking. [Project checks](../tests/Moxzk.Smoke/ProjectChecks.cs) verified MCP and unsaved prompts before a malformed project is read. Avalonia Headless exercised the app-side paths. The Windows Explorer shell and native picker were not driven interactively.
- The standard `pwsh -NoProfile -File ./scripts/build.ps1` run passed with zero warnings and errors, headless checks and Windows x64 publish. The separate `--wave1` run passed the 31-page English chapter, recovery and automation regression checks.
- A second full build with `MOXZK_PROCESSING_TEST_IMAGE=tests/fixtures/Image English/1.png` (absolute path) and `MOXZK_CLEAN_TEST_MODEL=1` passed with zero warnings, errors or reported skips. This covered single and batch detection (14 candidates on page 1), guided local OCR with simulated translation, and native Clean. All three published files listed in `build.json` matched their recorded hashes.

---

### Wave 3 (P1/P2): Outline Clipping, Canvas Editing Companions, Shortcuts, and Clean Mask Undo

> **Wave 3 Guardrail:** Do NOT modify `ResizeLettering` or its proportional `FontSize` calculation in [PageCanvas.cs](../src/Moxzk.Desktop/Controls/PageCanvas.cs). Dragging the bottom-right corner handle must continue scaling `FontSize` proportionally with the box area, and do not add separate edge handles for font-locked resizing.

- [x] **3.1 Fix hollow outline clipping in `PageDrawing.DrawText` when text overflows**
  - **Files:** [PageDrawing.cs](../src/Moxzk.Desktop/Imaging/PageDrawing.cs) (`DrawText`, `Draw`)
  - **Symptom & root cause:** `DrawText` clips the text `Outline` to `pageBounds` while clipping the glyph fill (`layout.Draw`) to `fillClip = bounds`. When outlined text overflows its box, the overhanging portion renders as a hollow outline with no interior fill.
  - **Required fix:** Align the clip bounds for `Outline` and `Fill` consistently across canvas preview and export (for example, clipping both to the page-level `clip` rect so glyphs and outlines match while keeping the canvas overflow indicator border intact).
  - **Acceptance criteria:** Add a smoke test rendering overflowing text with `OutlineWidth > 0` and asserting that no hollow fill-less outline protrudes beyond the clipped fill.

- [x] **3.2 Add Copy / Cut / Paste / Duplicate (`Ctrl+C`, `Ctrl+X`, `Ctrl+V`, `Ctrl+D`) and Copy/Paste Style for selected frames**
  - **Files:** [PageCanvas.cs](../src/Moxzk.Desktop/Controls/PageCanvas.cs) (`OnKeyDown`), [MainWindow.axaml.cs](../src/Moxzk.Desktop/MainWindow.axaml.cs) (`HandleShortcut`), [EditorDocument.cs](../src/Moxzk.Desktop/Editing/EditorDocument.cs), and [MainWindow.axaml](../src/Moxzk.Desktop/MainWindow.axaml)
  - **Symptom & root cause:** Canvas and layer list lack copy/cut/paste/duplicate commands for text boxes and source regions. Only `ApplyAllButton` exists, overwriting styles across the entire page or project instead of copying style between selected frames.
  - **Required fix:**
    - When focus is on the canvas or layer list (not inside a `TextBox`), support `Ctrl+C`, `Ctrl+X`, `Ctrl+V`, and `Ctrl+D` for single/multi-selected `TextObject` items and `SourceRegion` items both on the same page (offset slightly and clamped within page bounds) and across pages in the same project, with single-step Undo/Redo.
    - Add Copy Style / Paste Style commands (in `ApplyAllButton.Flyout` or context menu) that apply typography only to the selected frame(s) with Undo.
  - **Acceptance criteria:** Add smoke tests for copy/cut/paste/duplicate (same-page and cross-page) and copy/paste style with Undo/Redo verification.

- [x] **3.3 Add an on-canvas Rotation Handle for selected text**
  - **Files:** [PageCanvas.cs](../src/Moxzk.Desktop/Controls/PageCanvas.cs) and [MainWindow.Angle.cs](../src/Moxzk.Desktop/MainWindow.Angle.cs)
  - **Symptom & root cause:** Rotating text currently requires opening the `GeometryButton` flyout and dragging the slider; there is no direct rotation handle on the canvas.
  - **Required fix:** Render a stem and rotation handle above a single selected text box in Select mode to adjust `Angle` live on canvas (with `Shift` snapping to 15° increments, `Esc` cancelling mid-drag, syncing with `AngleInput`/`AngleSlider`, and committing a single Undo entry on release). Do NOT touch the bottom-right resize handle or `ResizeLettering`.
  - **Acceptance criteria:** Add smoke tests for drag rotation (free, `Shift` 15° snap, `Esc` cancel) and confirm `ResizeLettering` still scales `FontSize` proportionally.

- [x] **3.4 Add brush size shortcuts (`[`/`]`), zoom shortcuts (`Ctrl+1`, `Ctrl++`, `Ctrl+-`), and Clean Mask Undo/Redo**
  - **Files:** [PageCanvas.Paint.cs](../src/Moxzk.Desktop/Controls/PageCanvas.Paint.cs), [MainWindow.Paint.cs](../src/Moxzk.Desktop/MainWindow.Paint.cs), [MainWindow.axaml.cs](../src/Moxzk.Desktop/MainWindow.axaml.cs), [MainWindow.axaml](../src/Moxzk.Desktop/MainWindow.axaml), [CleanMaskCanvas.cs](../src/Moxzk.Desktop/Controls/CleanMaskCanvas.cs), and [MainWindow.Clean.cs](../src/Moxzk.Desktop/MainWindow.Clean.cs)
  - **Symptom & root cause:** Paint tools lack `[` / `]` brush size adjustments; zooming lacks `Ctrl+1` (100% actual pixels, and clicking `ZoomLabel` does nothing) plus `Ctrl++`/`Ctrl+-`; and the manual clean mask dialog (`CleanPrompt`) offers only an eraser and Clear All with no stroke-level Undo/Redo.
  - **Required fix:**
    - Wire `[` and `]` in `Brush`/`Eraser`/`Restore`/`RestoreAll` modes to step brush size smoothly within `1..512`.
    - Wire `Ctrl+1` (and clicking `ZoomLabel`) to reset `Scale = 1.0` around the current center, plus `Ctrl+OemPlus`/`Ctrl+Add` and `Ctrl+OemMinus`/`Ctrl+Subtract` for zoom in/out.
    - Add a bounded mask snapshot history stack (e.g., 30 entries) in `CleanMaskCanvas` with Undo/Redo buttons and `Ctrl+Z`/`Ctrl+Y` scoped to `CleanPrompt`.
  - **Acceptance criteria:** Add smoke tests covering brush size shortcuts, zoom shortcuts, and `CleanMaskCanvas` undo/redo.

#### Wave 3 verification · 2026-12-30

- Canvas and export share a page clip for both glyphs and outlines. Overflow warnings and the export guard remain active. The bottom-right `ResizeLettering` method matches the starting commit.
- Ctrl+C/X/V/D operate on one kind of frame at a time in Canvas and Layers. Copies stay inside the current project, receive new IDs and keep layer order. Same-page copies move 12 source pixels on both axes before clamping. On smaller pages oversized boxes shrink to the page bounds without changing font size. Linked lettering becomes standalone with its source and translation warning state. New source crops have no lettering link or stale detection geometry.
- Use the typography menu to copy a single style and paste onto one or more selected lettering frames. Drag the circle above a text frame to rotate, hold Shift for 15° increments or press Escape to cancel. Brackets adjust brush diameter. Click the zoom percentage or use Ctrl+1 for 100% and Ctrl++/Ctrl+- for centered zoom.
- [Wave 3 checks](../tests/Moxzk.Smoke/WaveThreeChecks.cs) passed via `--wave3 artifacts/wave3` with Avalonia Headless and Skia. Coverage includes overflowing pixels, shortcuts and focus, same-page and cross-page edits, undo/redo, save/reopen, angle preview, snap and cancellation, all four brush modes and a 30-step mask history scoped to one crop. [Clean checks](../tests/Moxzk.Smoke/CleanChecks.cs) verified that undoing or redoing the mask invalidates the previous native preview. Inspected rendered rotation, typography menu, overflow and compact Clean views. No interactive Windows session or live Google request was used.
- `pwsh -NoProfile -File ./scripts/build.ps1` passed with the English page 1 processing fixture and `MOXZK_CLEAN_TEST_MODEL=1`, zero warnings, zero errors, no reported skips and Windows x64 publish. Translation and MCP sources changed separately after the smoke binary was built. The log of the passing run is in `artifacts/wave3/verified-build.log` locally.
- A fresh Release solution build and `--wave3` passed again with the concurrent translation changes. The supplemental `--mcp` run reached a disabled Disconnect menu item. A retry passed that point and failed the 250-page prompt bound (4,025 characters against the existing <4,000 check). The concurrent change lengthened `DialogueStyle` by 88 characters. This is outside the Wave 3 editing changes. The prompt and MCP test threshold were left untouched.

---

### Wave 4 (P1/P2): Search & Replace, `StoryBible` UI, and Flexible Export

- [x] **4.1 Fix `F3` / `Shift+F3` skipping intra-frame matches and add `Ctrl+H`, combined field search, and page scope**
  - **Files:** [MainWindow.Search.cs](../src/Moxzk.Desktop/MainWindow.Search.cs) (`MoveSearchResult`, `SearchClicked`), [TextSearch.cs](../src/Moxzk.Desktop/Editing/TextSearch.cs), [MainWindow.axaml](../src/Moxzk.Desktop/MainWindow.axaml) (`SearchPane`), and [MainWindow.axaml.cs](../src/Moxzk.Desktop/MainWindow.axaml.cs) (`HandleShortcut`)
  - **Symptom & root cause:** `TextSearch.Find` groups results as one row per frame, and `MoveSearchResult` only changes `SearchResultsList.SelectedIndex`, so pressing `F3` skips the 2nd and 3rd occurrences inside the same frame (unlike Replace Next, which advances via `NextOffset`). It also lacks `Ctrl+H`, searching source and lettering together, and a current-page scope.
  - **Required fix:**
    - Update `MoveSearchResult(int direction)` to advance/retreat `_searchOffset` across occurrences inside the current frame before moving to the next/previous frame row (wrapping around cleanly).
    - Add `Ctrl+H` to open `SearchPane` and focus `SearchReplacement`.
    - Add a combined `"Both source and lettering"` search option (`SearchField.Both`) and a `"Whole project"` / `"Current page"` scope toggle, keeping `ReplaceOne`, `ReplaceNext`, `ReplaceAll`, and canvas highlighting consistent.
  - **Acceptance criteria:** Add smoke tests for navigating forward/backward across 3 matches within a single frame before switching frames, plus `SearchField.Both` and current-page scope.

- [x] **4.2 Add `StoryBible` inspection, editing, and clear UI inside `StoryPane`**
  - **Files:** [MainWindow.axaml](../src/Moxzk.Desktop/MainWindow.axaml) (`StoryPane`), [MainWindow.Story.cs](../src/Moxzk.Desktop/MainWindow.Story.cs), and [StoryContext.cs](../src/Moxzk.Desktop/Editing/StoryContext.cs)
  - **Symptom & root cause:** `StoryBible` is persisted inside `.mzk` files and read/updated by MCP Assistant and `TranslateBatchAsync`, yet `StoryPane` exposes no UI for it. If AI writes a wrong gender, pronoun, or glossary term into `StoryBible`, users cannot see, fix, or clear it.
  - **Required fix:** Add a Thai `StoryBible` management section in `StoryPane`:
    - `SettingAndArcs` editor with live character counters against the `1,600` field cap and `4,000` total budget.
    - `Characters` list (`Name`, `Aliases`, `Gender`, `SelfPronoun`, `AddressRules`, `SpeechStyle`, `Personality`) supporting add, edit, and delete.
    - `Bible.Glossary` list supporting deletion and promoting an auto-discovered term up into the owner's `Story.Glossary`.
    - Clear-all `StoryBible` button with confirmation.
    - Route all edits through `Document.UpdateStory(...)` so Undo/Redo and `StoryBible.Validate()` apply cleanly.
  - **Acceptance criteria:** Add smoke tests for editing a character, deleting/promoting a glossary term, clearing `StoryBible`, Undo/Redo, and `.mzk` save/reload roundtrip.

- [x] **4.3 Allow overriding overflow block on Export and add Export to Folder, JPEG (`.jpg`), and WebP/JPEG quality**
  - **Files:** [MainWindow.Files.cs](../src/Moxzk.Desktop/MainWindow.Files.cs) (`ExportAsync`, `RefreshGuidedExportMenu`), [PageExport.cs](../src/Moxzk.Desktop/Imaging/PageExport.cs) (`RenderForExport`, `ZipAsync`), and [MainWindow.axaml](../src/Moxzk.Desktop/MainWindow.axaml) (`ExportButton.Flyout`)
  - **Symptom & root cause:** Export unconditionally refuses to run when any frame reports overflow, multi-page export forces `.zip` output, `.jpg` is unsupported, and WebP quality cannot be configured.
  - **Required fix:**
    - When `TextFitting.FirstOverflow` finds an overflowing frame, prompt with the page and frame index offering either "Jump to overflowing frame" (current selection behavior) or "Export anyway", backed by an optional `bool allowOverflow = false` parameter in `PageExport`.
    - Add an "Export to folder…" action (`OpenFolderPickerAsync`) writing 4-digit-numbered page files directly into the chosen folder without zipping.
    - Add JPEG (`.jpg`) encoding for single-page, folder, and ZIP export, plus configurable quality (`1..100`) for WebP and JPEG.
  - **Acceptance criteria:** Add smoke tests covering JPEG/WebP quality settings, folder export, and `allowOverflow` confirmation path.

#### Wave 4 verification · 2026-12-30

- [Wave 4 checks](../tests/Moxzk.Smoke/WaveFourChecks.cs) passed via `--wave4 artifacts/wave4`. Ctrl+H focuses replacement. F3 and Shift+F3 follow individual hits and wrap. A result is tied to its source or lettering field, including standalone text with both fields populated. The current-page scope follows navigation. Replacing one hit, a field or the whole chosen scope retains the other pages. [Generated replacement checks](../tests/Moxzk.Smoke/EditorPropertyChecks.cs) also exercise both fields, source stamps and no-op replacements.
- The Story panel edits setting and arcs directly. Add or save a character to commit its form. Duplicate names, excess total length and promotion into a full owner glossary leave the document unchanged. Moving a term is one Undo step. Confirmed Clear removes only the Bible. Tested cancel, acceptance, Undo/Redo and .mzk save/reopen. The existing `--story-bible`, `--story`, `--search` and `--lettering` suites also passed.
- Folder export stages the pages before publishing numbered files and refuses existing names. The shared WebP/JPEG quality defaults to 92 per window. Tests decoded real files and compared quality 1 and 100, ZIP and single-file bytes, folder names, overflow rejection, the explicit one-export override and the next export prompting again. Inspected rendered search, StoryBible and overflow panels at 1100 × 650 using Avalonia Headless. Tests supplied local paths at the native picker boundary. Windows dialogs and live Google were not exercised.
- `pwsh -NoProfile -File ./scripts/build.ps1` passed with the absolute English page 1 processing fixture and `MOXZK_CLEAN_TEST_MODEL=1`. Release reported zero warnings and errors, no reported skips and a successful self-contained Windows x64 publish. The updated MCP checks passed, including 174 assistant boundary checks. Verified the three published hashes in `build.json`. The local run log is `artifacts/wave4/verified-build.log`.

---

### Wave 5 (P1/P2): Google Gemini API, Profile Management, and Local Storage Cleanup

- [x] **5.1 Fix `ValidModelRegex`, `ModelRouting.Route`, and dropped `StoryBible` in `StageTranslationBatchAsync`**
  - **Files:** [GoogleApiClient.cs](../src/Moxzk.Desktop/Translation/GoogleApiClient.cs) (`ModelRouting.Route`, `ValidModelRegex`, `ThinkingLevels`) and [MainWindow.Automation.Steps.cs](../src/Moxzk.Desktop/MainWindow.Automation.Steps.cs) (`StageTranslationBatchAsync`)
  - **Symptom & root cause:**
    - `ValidModelRegex` only accepts `gemini-3...` and narrow suffixes, silently filtering out valid AI Studio models such as `gemini-2.5-pro`, `gemini-2.5-flash`, `-exp`, and `-latest`.
    - In `ModelRouting.Route(TranslationModelRole.OcrTriageAndQa)`, when `readingModel` is empty ("use translation model") and the selected translation model lacks `"lite"`, the router silently substitutes `"gemini-3.5-flash-lite"`.
    - `StageTranslationBatchAsync` calls `TranslateBatchAsync` and discards `reply.StoryBible` instead of persisting it into `Document.Story`.
  - **Required fix:**
    - Broaden `ValidModelRegex` to accept `gemini-2.5-*` and standard Google AI Studio suffixes while still rejecting control characters and path traversal.
    - Update `ModelRouting.Route(OcrTriageAndQa)` to honor `preferred.Model` when `readingModel` is empty and a valid translation model is configured.
    - Either persist/merge `reply.StoryBible` when applying batch translations or avoid requesting `storyBible` when accumulation is disabled.
  - **Acceptance criteria:** Add smoke tests for `ValidModelRegex`, `ModelRouting.Route` with empty `readingModel`, and `StageTranslationBatchAsync` `StoryBible` handling (using mocks/fixtures only — no live Google calls).

- [x] **5.2 Add Delete Profile button, `Enter`/`Escape` rename keys, and transactional API key deletion**
  - **Files:** [MainWindow.GoogleProfiles.cs](../src/Moxzk.Desktop/MainWindow.GoogleProfiles.cs), [MainWindow.Translation.cs](../src/Moxzk.Desktop/MainWindow.Translation.cs) (`ConfirmCloudKeyDeleteClicked`, `SaveCloudSettingsClicked`, `HideTranslationSettings`), and [MainWindow.axaml](../src/Moxzk.Desktop/MainWindow.axaml)
  - **Symptom & root cause:**
    - Users can add and rename API profiles, but cannot delete extra profiles.
    - `CloudProfileName` does not commit on `Enter` or cancel on `Escape` to refresh the dropdown immediately.
    - Clicking Delete API Key immediately deletes the secret from Windows Credential Manager and cancels active runs even if the user later clicks Cancel to close Settings.
  - **Required fix:**
    - Add a Delete Profile button (enabled when more than one non-development profile exists) that stages removal until Save is clicked, then deletes both the profile entry and its stored credential.
    - Handle `Enter` (commit rename and update `CloudProfileInput` immediately) and `Escape` (cancel rename) inside `CloudProfileName`.
    - Stage key deletions in a draft set (`_deletedKeyProfiles`), show pending-deletion feedback in the UI, and perform Credential Manager deletion / job cancellation only when Save is confirmed.
  - **Acceptance criteria:** Add smoke tests covering profile add/rename-with-Enter/delete and verifying that deleting a key followed by Cancel preserves the saved credential.

- [x] **5.3 Show disk usage and add delete/cleanup buttons for models, GPU addon, and old workflow caches in `SettingsWindow`**
  - **Files:** [SettingsWindow.axaml](../src/Moxzk.Desktop/Views/SettingsWindow.axaml), [SettingsWindow.axaml.cs](../src/Moxzk.Desktop/Views/SettingsWindow.axaml.cs), [MainWindow.Settings.cs](../src/Moxzk.Desktop/MainWindow.Settings.cs), [GpuAddon.cs](../src/Moxzk.Desktop/Processing/Gpu/GpuAddon.cs), and [AutoOcrModels.cs](../src/Moxzk.Desktop/Ocr/AutoOcrModels.cs)
  - **Symptom & root cause:** Downloaded AI models, the GPU addon (~900 MB download, larger unpacked), and workflow draft caches live under `%LOCALAPPDATA%\Moxzk\Avalonia` (and persist across uninstall), yet Settings shows neither disk usage nor any way to delete them.
  - **Required fix:**
    - Compute and display installed sizes (MB/GB) off the UI thread on the Local Models, GPU, and Files & Recovery pages.
    - Add confirmation-guarded Delete Model (Detector, LaMa, Auto OCR), Remove GPU Addon (stopping `GpuAcceleration` workers before deleting locked DLLs), and Clear Old Workflow Caches buttons, all disabled while `IsProcessing` is true.
  - **Acceptance criteria:** Add smoke tests for directory size calculation, path-contained deletion safety, and disabled controls during `IsProcessing`.

#### Wave 5 verification · 2026-12-31

- [Wave 5 checks](../tests/Moxzk.Smoke/WaveFiveChecks.cs), [translation checks](../tests/Moxzk.Smoke/TranslationChecks.cs), [StoryBible checks](../tests/Moxzk.Smoke/StoryBibleChecks.cs) and [automation checks](../tests/Moxzk.Smoke/AutomationChecks.cs) passed via `--wave5`, `--google-api`, `--story-bible` and `--automation`. The tests covered model suffixes, rejected unsafe paths and control characters, model selection for reading, and the outbound batch schema and instruction with accumulation off. Existing story context remains available as input. No live Google request or real API key was used.
- Profile checks covered Enter and Escape, deletion of a saved profile with its credential, preserving the last profile, cancelling staged changes, saving a key deletion and rolling credentials back after a locked settings file prevented saving. Fixtures used isolated credential targets.
- Inspected rendered settings at 800 × 480 in Avalonia Headless. Sizes were calculated in the background. Temporary model and GPU files were removed only after confirmation. Cleanup was disabled during processing. The seven-day workflow sweep retained a recent draft, an open draft, a pending save, a saved project's cache and recovery data. Windows denied creating a file symlink, so a separate junction test verified that measurement and removal both refused to follow a redirected models folder. A temporary process held a dummy DLL open until GPU removal stopped it. The installed models and GPU addon were left in place. Local evidence is in `artifacts/wave5/`.
- `pwsh -NoProfile -File ./scripts/build.ps1` completed with the absolute English page 1 fixture, `MOXZK_CLEAN_TEST_MODEL=1` and an isolated process-only development key fixture. Release produced zero warnings and zero errors. The full Smoke log has 72 PASS lines and one file symlink skip as described above. The self-contained Windows x64 publish recorded `tests: passed`. All three SHA-256 hashes matched `build.json`. The retained local log is `artifacts/wave5/verified-build.log`.

---

### Wave 6 (P1/P2): OneOCR Cleanup, MCP Lifecycle, Crash Logger, and Inno Setup

- [x] **6.1 Fix orphaned `%TEMP%\moxzk-oneocr-*` directories and reduce repeated worker startup overhead**
  - **Files:** [OneOcr.cs](../src/Moxzk.Desktop/Ocr/OneOcr.cs), [Program.cs](../src/Moxzk.Desktop/Program.cs), and [App.axaml.cs](../src/Moxzk.Desktop/App.axaml.cs)
  - **Symptom & root cause:** The `--oneocr-worker` subprocess has no parent-watch mechanism like `GpuWorker` and does not delete its temp folder on exit. Crashes or forced termination leave tens of MB of DLL/model copies in `%TEMP%` permanently. `LocalOcr.ReleaseResources()` and `LocalDetection.ReleaseResources()` run in `desktop.Exit` rather than `Program.Main`'s `finally`. After any timeout, the parent kills the worker and spawns a new `powershell.exe` signature-verification copy pass from scratch.
  - **Required fix:**
    - Pass `MOXZK_ONEOCR_PARENT` so `--oneocr-worker` watches parent exit (matching `GpuWorker.WatchParent`) and removes its own `%TEMP%\moxzk-oneocr-*` directory after `OneOcrNative.Dispose()` releases DLL handles.
    - Best-effort sweep stale unlocked `moxzk-oneocr-*` directories when initializing a session.
    - Call `Ocr.LocalOcr.ReleaseResources()` and `Detection.LocalDetection.ReleaseResources()` from `Program.Main`'s `finally` block.
    - Cache the signature-verified `SnippingTool` source directory in parent memory (verifying files still exist) to skip spawning `powershell.exe` after every timeout.
  - **Acceptance criteria:** Add smoke tests for the stale temp cleanup helper and worker shutdown cleanup path.

- [x] **6.2 Stop Assistant CLI subprocess trees on disconnect/exit and clean dead MCP registry entries**
  - **Files:** [MainWindow.McpIntegration.cs](../src/Moxzk.Desktop/MainWindow.McpIntegration.cs) (`AssistantDisconnectClicked`), [AssistantSession.cs](../src/Moxzk.Desktop/Mcp/AssistantSession.cs), [McpPipeClient.cs](../src/Moxzk.Mcp/McpPipeClient.cs) (`ScanRegistry`), and [MainWindow.Files.cs](../src/Moxzk.Desktop/MainWindow.Files.cs) (`OnClosing`)
  - **Symptom & root cause:** Disconnecting an assistant session or closing the app only stops accepting MCP writes while leaving spawned `powershell.exe` / `agy.exe` processes consuming AI quota in the background. When the app crashes, `<Pid>-<WindowId>.json` stays in the MCP registry forever because `ScanRegistry` never removes dead-PID files.
  - **Required fix:**
    - Add a guarded process-tree stop helper on `AssistantSession` (verifying process name/start time for the PID recorded in `.state` before calling `Kill(entireProcessTree: true)`), integrated cleanly into disconnect and close confirmation UX.
    - Update `McpPipeClient.ScanRegistry` to best-effort delete registry JSON files whose PID is no longer alive (or aged unreadable corrupt files).
  - **Acceptance criteria:** Add smoke tests verifying `ScanRegistry` removes dead-PID files while retaining live entries.

- [x] **6.3 Add a global crash logger with rotation and secret redaction**
  - **Files:** [Program.cs](../src/Moxzk.Desktop/Program.cs) and [App.axaml.cs](../src/Moxzk.Desktop/App.axaml.cs)
  - **Symptom & root cause:** Because `Moxzk.Desktop` builds as `WinExe` with no console and no `UnhandledException` / `UnobservedTaskException` handlers, unexpected crashes vanish silently with no diagnostics.
  - **Required fix:** Register `AppDomain.CurrentDomain.UnhandledException` and `TaskScheduler.UnobservedTaskException` early in `Program.Main`, writing timestamp, app version, exception type, and stack trace (with API keys redacted) to `%LOCALAPPDATA%\Moxzk\Avalonia\logs\crash-*.log`, retaining at most the latest 10 files.
  - **Acceptance criteria:** Add smoke tests covering crash log writing, 10-file rotation, and API key redaction.

- [x] **6.4 Harden the Inno Setup installer (`Moxzk.Avalonia.iss`)**
  - **Files:** [Moxzk.Avalonia.iss](../packaging/Moxzk.Avalonia.iss) and verify compatibility with [verify-package.ps1](../packaging/verify-package.ps1)
  - **Symptom & root cause:** `CloseApplications=no` risks locked-file failures when upgrading while `Moxzk.Desktop.exe` or `Moxzk.Mcp.exe` is running. There is no `[InstallDelete]` cleanup for stale files across versions, and `.mzk`/`.moxzk` file associations are not registered despite `App.axaml.cs` already accepting startup project paths.
  - **Required fix:**
    - Change `CloseApplications=no` to `CloseApplications=yes` with `CloseApplicationsFilter=*.exe,*.dll`.
    - Add `[InstallDelete]` to remove old app binaries (`.dll`/`.exe`) under `{app}` before installing new ones without touching user data outside `{app}`.
    - Add `ChangesAssociations=yes` and `[Registry]` entries associating `.mzk` and `.moxzk` under `HKCU\Software\Classes` to `"{app}\Moxzk.Desktop.exe" "%1"` with `Flags: uninsdeletekey`.
    - Add an optional Desktop shortcut under `[Tasks]` (`Flags: unchecked` so `/VERYSILENT` in `verify-package.ps1` stays clean) and a post-install launch option under `[Run]` (`Flags: nowait postinstall skipifsilent`).
    - Ensure `packaging/verify-package.ps1` still passes cleanly and uninstall removes shortcuts and registry keys.
  - **Acceptance criteria:** Compile `Moxzk.Avalonia.iss` and run `packaging/verify-package.ps1` (if `ISCC.exe` is unavailable on the machine, report that check as blocked explicitly).

#### Wave 6 verification · 2026-12-31

- [Wave 6 smoke checks](../tests/Moxzk.Smoke/WaveSixChecks.cs) passed with temporary runtime directories, a locked model, a missing parent, a mock CLI with a child process, a mismatched process start time, and 13 simulated crash logs. The logger retains the latest ten reports and records exception types and stack locations. It omits free-form messages and source paths, including credentials embedded in nested exceptions.
- A separate Windows process test terminated a real OneOCR worker, verified reuse of the parent's cached package metadata on restart, then terminated the parent and observed the second worker exit and remove its private runtime. The `--oneocr` suite passed with the original Japanese `6.png` extracted from `0ee1967c^` into a temporary fixture tree and verified against the Git blob. The active Japanese fixtures are WebP. The original fixture directories were unchanged.
- [MCP end-to-end tests](../tests/Moxzk.Smoke/McpChecks.cs) exercised the actual stdio proxy. Dead PID records and old corrupt records were removed, while a live window and fresh incomplete file remained. [Assistant checks](../tests/Moxzk.Smoke/McpChecks.Assistant.cs) covered cancelling and confirming a disconnect. The first full build caught a test clicking again before the menu was enabled. After waiting for the dialog to close and the menu to become available, two consecutive `--mcp` runs passed with 175 assistant boundary checks each.
- A separate Inno Setup test used an isolated installer identity, file extensions and shortcut names. Silent installation created the Start menu shortcut. The desktop shortcut was off by default. A second installation enabled it, cleaned a stale application EXE and DLL, and retained a sample project. Uninstall removed test shortcuts and registry entries while retaining the project. A second case preserved a pre-existing extension handler.
- `pwsh -NoProfile -File ./scripts/build.ps1` passed with English page 1 and `MOXZK_CLEAN_TEST_MODEL=1`. Release had zero warnings and zero errors. The full run recorded 73 PASS lines. The Wave 5 file symlink creation check was skipped by Windows. Verified the three published SHA-256 hashes against `build.json`.
- `packaging/build.ps1` passed with its generated processing fixture, 72 PASS lines and two skips (file symlink creation and optional native Clean, which ran in the full local build). Inno Setup compiled the original installer. Both ZIP and setup hashes matched the manifest. The direct run of `packaging/verify-package.ps1` stopped at its existing-installation safeguard. The installed application was left in place.
- A temporary verification copy used a separate AppId, shortcut names and file associations with the same published application payload and ZIP. Installed hashes, native startup/close, packaged OCR, Thai rendering, PNG/ZIP and project checks, silent uninstall, removal of test associations and preservation of application data passed. This check exercised a separately compiled installer with an isolated identity. It does not certify an in-place upgrade of the installed preview. Local evidence includes `artifacts/wave6/verified-build.log`, `package-smoke.log`, `parent-exit.log`, `sandbox-associations.log`, `verify-package.log` and `isolated-verification.json`.

---

## 3. Ready-to-Use Fix Prompts

Copy any prompt block below into your AI coding agent. Running **Waves 1 → 6 individually** is recommended to keep diffs focused and reviewable; the **Master Sequential Prompt** runs all six waves in order.

### Master Sequential Prompt (Waves 1 through 6)

```text
Read docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md in full before making any edits, then implement the fixes for Moxzk Avalonia sequentially from Wave 1 through Wave 6.

Absolute guardrails (do NOT violate):
1. Do NOT modify the proportional FontSize calculation or behavior in ResizeLettering inside src/Moxzk.Desktop/Controls/PageCanvas.cs. Dragging the bottom-right corner handle must continue scaling FontSize with the box area, and do not add separate edge handles for font-locked resizing.
2. Do NOT add Webtoon / Manhwa / Long-strip (> 3.5:1) detection slicing or splitting in src/Moxzk.Desktop/Detection/LocalDetection.cs.

Working rules for every wave:
- Read the actual source files listed in the wave before editing.
- Keep each fix minimal, complete, and focused strictly on that wave's items.
- Preserve .mzk/.moxzk project compatibility, Undo/Redo semantics, compiled AXAML bindings, and Thai in-app UI strings.
- Add or update focused regression checks in tests/Moxzk.Smoke for the behaviors changed in each wave.
- After completing each wave, run `pwsh -File ./scripts/build.ps1` and confirm 0 warnings / 0 errors (-warnaserror) and passing smoke checks before moving to the next wave.
- Mark completed checklist items from `[ ]` to `[x]` in docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.
- After each wave, summarize the changes concisely, listing modified files, tests added/executed, and any blocked checks (if any).
```

---

### Wave 1 Prompt (P0: EXIF, `WorkflowCache`, `IsDirty`/Undo, and Recovery)

```text
Implement Wave 1 (items 1.1 through 1.4) from docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.

Read these files first:
- src/Moxzk.Desktop/Imaging/ImageImport.cs
- src/Moxzk.Desktop/Imaging/SkiaBuffers.cs
- src/Moxzk.Desktop/Persistence/WorkflowCache.cs
- src/Moxzk.Desktop/MainWindow.Automation.cs
- src/Moxzk.Desktop/Editing/EditorDocument.cs
- src/Moxzk.Desktop/MainWindow.Recovery.cs
- src/Moxzk.Desktop/Persistence/RecoverySession.cs

Required changes:
1. EXIF Orientation (1.1): Make JPEG/WebP images with EXIF Orientation (90/180/270 deg) decode consistently across DecodeImport, DecodeArtwork, DecodeThumbnail, ValidateHeader, VerifyArtworkHeader, and SkiaBuffers. Normalize newly imported non-TopLeft artwork to TopLeft pixels and store post-rotation dimensions in PageDocument while keeping existing valid .mzk files working.
2. WorkflowCache GC (1.2): Add PruneUnusedBlobsAsync(WorkflowRun?) to delete unreferenced .blob files and recalculate _blobBytes; add safe path-contained DeleteDirectoryAsync() to remove unsaved-* folders after MoveAutomationCacheAsync or when discarding an unsaved project; and sweep stale unsaved-* cache directories on startup.
3. EditorDocument.SameContent & _undo (1.3): Include Paint in the `with` projection and compare Paint and Patches by coordinates/size/bytes; compare TranslationSources order-independently; and add a bounded memory budget to _undo for image-layer deltas without breaking CaptureEditHistory or RestoreHistory.
4. RecoverySession & MainWindow.Recovery (1.4): Check Dialogue equality in CheckpointRecoveryAsync; avoid overwriting StatusText.Text during interactive canvas modes or active gestures; and delete empty orphaned recovery session folders (containing only session.lock) in FindAbandoned.

Verification:
- Add focused tests in tests/Moxzk.Smoke covering EXIF .mzk roundtrip, WorkflowCache pruning and unsaved cleanup, IsDirty for Paint/TranslationSources plus Undo budget trimming, and Recovery Dialogue/status/empty-folder cleanup.
- Run `pwsh -File ./scripts/build.ps1` (must pass with 0 warnings / 0 errors) and check off completed `[x]` items in docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.
```

---

### Wave 2 Prompt (P1: Natural Sort, Drag & Drop, Page Locking, Open Flow, and Recent Projects)

```text
Implement Wave 2 (items 2.1 through 2.4) from docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.

Read these files first:
- src/Moxzk.Desktop/MainWindow.axaml.cs (ImportClicked, ImportFilesAsync)
- src/Moxzk.Desktop/MainWindow.axaml (CanvasWorkspace, EmptyCanvas, PageList, Open Project controls)
- src/Moxzk.Desktop/MainWindow.PageDrop.cs
- src/Moxzk.Desktop/App.axaml.cs
- src/Moxzk.Desktop/MainWindow.Pages.cs
- src/Moxzk.Desktop/MainWindow.Files.cs
- src/Moxzk.Desktop/MainWindow.WorkspaceMemory.cs
- src/Moxzk.Desktop/Editing/EditorDocument.cs

Required changes:
1. Natural Sort in File Picker (2.1): Reuse PageFileOrder (CompareOptions.NumericOrdering | IgnoreCase) to sort files in ImportClicked/ImportFilesAsync so File Picker matches drag-and-drop order.
2. Full-window Drag & Drop + Folders + .mzk/.moxzk + Open with (2.2): Enable AllowDrop and drag/drop handlers on CanvasWorkspace with a clear visual cue so dropping works on both the empty state and active canvas (even with the left panel collapsed or in F11); support dropping image folders (top-level supported images sorted by PageFileOrder) and .mzk/.moxzk project files (via RunFileOperationAsync + OpenProjectFromAsync); and extend App.axaml.cs to accept image paths from startup CLI args.
3. GuidedPagesLocked Enforcement (2.3): Enforce !GuidedPagesLocked for page deletion and reordering across buttons, Alt+Up/Alt+Down/Delete shortcuts, and drag-reordering, and call RefreshPageCommands() from RefreshFileState().
4. Open Flow & Page Companions (2.4): Move ConfirmMcpBusyAsync and ConfirmUnsavedAsync before reading/decoding the incoming project in OpenProjectCoreAsync; add backward-compatible RecentProjects paths to WorkspaceMemory and expose a Thai Recent Projects menu (with clear-history and missing-file filtering) on Open and EmptyCanvas; add an undoable Replace Page Artwork command; and support multi-selection in PageList for bulk delete/reorder as a single Undo step.

Constraints:
- Keep existing workspace.json files backward-compatible.
- Use compiled AXAML bindings and Thai in-app UI labels matching existing app conventions.

Verification:
- Add focused tests in tests/Moxzk.Smoke for natural sort, GuidedPagesLocked blocks, confirm-before-decode order, Recent Projects, Replace Page Artwork + Undo, and multi-page delete/reorder + Undo.
- Run `pwsh -File ./scripts/build.ps1` (must pass with 0 warnings / 0 errors) and check off completed `[x]` items in docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.
```

---

### Wave 3 Prompt (P1/P2: Outline Clipping, Copy/Paste/Duplicate, Rotation Handle, Shortcuts, and Clean Mask Undo)

```text
Implement Wave 3 (items 3.1 through 3.4) from docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.

Absolute guardrail for Wave 3:
- Do NOT modify ResizeLettering or its proportional FontSize formula in src/Moxzk.Desktop/Controls/PageCanvas.cs. Dragging the bottom-right corner handle must continue scaling FontSize proportionally with box area, and do NOT add edge handles for font-locked resizing.

Read these files first:
- src/Moxzk.Desktop/Imaging/PageDrawing.cs
- src/Moxzk.Desktop/Controls/PageCanvas.cs
- src/Moxzk.Desktop/Controls/PageCanvas.Paint.cs
- src/Moxzk.Desktop/Controls/CleanMaskCanvas.cs
- src/Moxzk.Desktop/MainWindow.Angle.cs
- src/Moxzk.Desktop/MainWindow.Paint.cs
- src/Moxzk.Desktop/MainWindow.Clean.cs
- src/Moxzk.Desktop/MainWindow.axaml.cs
- src/Moxzk.Desktop/MainWindow.axaml
- src/Moxzk.Desktop/Editing/EditorDocument.cs

Required changes:
1. Outline Clipping (3.1): Fix PageDrawing.DrawText so Outline and Fill share consistent clip bounds on both canvas preview and export, eliminating hollow fill-less outlines when text overflows while preserving canvas overflow indicators.
2. Copy / Cut / Paste / Duplicate & Style (3.2): Support Ctrl+C, Ctrl+X, Ctrl+V, and Ctrl+D on canvas/layer list (when focus is not inside a TextBox) for single/multi TextObject and SourceRegion items both same-page (offset and clamped inside page bounds) and cross-page with Undo/Redo, plus Copy Style / Paste Style targeting only the selected frame(s).
3. On-canvas Rotation Handle (3.3): Draw a stem and rotation handle above a single selected text box in Select mode to adjust Angle live on canvas (Shift snaps to 15-degree increments, Esc cancels mid-drag, syncs AngleInput/AngleSlider, commits one Undo entry). Leave the bottom-right corner resize handle and ResizeLettering untouched.
4. Shortcuts & Clean Mask Undo (3.4): Add `[` and `]` to decrease/increase brush size in paint modes; add Ctrl+1 (and clicking ZoomLabel) for 100% zoom plus Ctrl++ / Ctrl+-; and add a bounded Undo/Redo mask history stack (up to 30 snapshots) in CleanMaskCanvas with buttons and Ctrl+Z / Ctrl+Y inside CleanPrompt.

Verification:
- Add focused tests in tests/Moxzk.Smoke for outline clipping, copy/cut/paste/duplicate and copy/paste style, rotation handle (including Shift snap and Esc cancel), brush/zoom shortcuts, and CleanMaskCanvas undo/redo.
- Run `pwsh -File ./scripts/build.ps1` (must pass with 0 warnings / 0 errors) and check off completed `[x]` items in docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.
```

---

### Wave 4 Prompt (P1/P2: Search & Replace, `StoryBible` UI, and Flexible Export)

```text
Implement Wave 4 (items 4.1 through 4.3) from docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.

Read these files first:
- src/Moxzk.Desktop/Editing/TextSearch.cs
- src/Moxzk.Desktop/MainWindow.Search.cs
- src/Moxzk.Desktop/Editing/StoryContext.cs
- src/Moxzk.Desktop/MainWindow.Story.cs
- src/Moxzk.Desktop/Imaging/PageExport.cs
- src/Moxzk.Desktop/MainWindow.Files.cs
- src/Moxzk.Desktop/MainWindow.axaml
- src/Moxzk.Desktop/MainWindow.axaml.cs

Required changes:
1. Search & Replace (4.1): Update MoveSearchResult (F3 / Shift+F3) to step through occurrences within the current frame before moving to the next/previous frame row; add Ctrl+H to open SearchPane and focus SearchReplacement; and add SearchField.Both ("source and lettering") plus "Whole project" / "Current page" scope filtering consistently across highlighting and replace actions.
2. StoryBible UI in StoryPane (4.2): Add Thai UI controls to inspect and edit Document.Story.Bible: SettingAndArcs (with 1,600 / 4,000 counters), Characters (add/edit/delete), Bible.Glossary (delete or promote into owner Story.Glossary), and Clear StoryBible with confirmation. Route all edits through Document.UpdateStory so Undo/Redo and StoryBible.Validate() work cleanly.
3. Flexible Export (4.3): Replace the hard overflow block with a confirmation prompt offering "jump to overflowing frame" or "export anyway" (via optional allowOverflow = false on PageExport); add "Export to folder…" (OpenFolderPickerAsync) writing numbered files without zipping; and add JPEG (.jpg) support plus configurable WebP/JPEG quality (1..100).

Verification:
- Add focused tests in tests/Moxzk.Smoke for intra-frame F3/Shift+F3 navigation + scope/both-field options, StoryBible CRUD/promote/clear + Undo + .mzk roundtrip, and JPEG/WebP quality/folder/allowOverflow exports.
- Run `pwsh -File ./scripts/build.ps1` (must pass with 0 warnings / 0 errors) and check off completed `[x]` items in docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.
```

---

### Wave 5 Prompt (P1/P2: Google Gemini API, Profiles, and Local Storage Cleanup)

```text
Implement Wave 5 (items 5.1 through 5.3) from docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.

Read these files first:
- src/Moxzk.Desktop/Translation/GoogleApiClient.cs
- src/Moxzk.Desktop/MainWindow.Automation.Steps.cs (StageTranslationBatchAsync)
- src/Moxzk.Desktop/MainWindow.GoogleProfiles.cs
- src/Moxzk.Desktop/MainWindow.Translation.cs
- src/Moxzk.Desktop/MainWindow.Settings.cs
- src/Moxzk.Desktop/Views/SettingsWindow.axaml
- src/Moxzk.Desktop/Views/SettingsWindow.axaml.cs
- src/Moxzk.Desktop/Processing/Gpu/GpuAddon.cs
- src/Moxzk.Desktop/Ocr/AutoOcrModels.cs
- src/Moxzk.Desktop/MainWindow.axaml (Google API settings section)

Required changes:
1. GoogleApiClient & Batch StoryBible (5.1): Broaden ValidModelRegex to allow gemini-2.5-* and standard suffixes (-exp, -latest) while rejecting control chars/path traversal; update ModelRouting.Route(OcrTriageAndQa) to honor preferred.Model when readingModel is empty; and handle reply.StoryBible in StageTranslationBatchAsync instead of discarding it (or stop requesting it when accumulation is disabled).
2. Google API Profiles & Cancel Semantics (5.2): Add a Delete Profile button (enabled when > 1 non-development profile exists), handle Enter/Escape inside CloudProfileName to commit/cancel renaming and refresh CloudProfileInput immediately, and stage key deletions in a draft set (_deletedKeyProfiles) so Windows Credential Manager deletion and job cancellation run only on Save, never on Cancel.
3. Storage Cleanup UI in SettingsWindow (5.3): Compute and show disk usage (MB/GB) off the UI thread on Local Models, GPU, and Files & Recovery pages; add confirmation-guarded Delete Model (Detector, LaMa, Auto OCR), Remove GPU Addon (stopping GpuAcceleration first to release DLL handles), and Clear Old Workflow Caches actions, disabled while IsProcessing.

Constraints:
- Do NOT make live Google API calls or read real API keys during tests; use existing mocks/fixtures in tests/Moxzk.Smoke.

Verification:
- Add focused tests in tests/Moxzk.Smoke for ValidModelRegex, ModelRouting.Route, profile delete/rename/cancel-key-delete, and safe storage size/delete helpers.
- Run `pwsh -File ./scripts/build.ps1` (must pass with 0 warnings / 0 errors) and check off completed `[x]` items in docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.
```

---

### Wave 6 Prompt (P1/P2: OneOCR, MCP Lifecycle, Crash Logger, and Inno Setup)

```text
Implement Wave 6 (items 6.1 through 6.4) from docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.

Read these files first:
- src/Moxzk.Desktop/Ocr/OneOcr.cs
- src/Moxzk.Desktop/Program.cs
- src/Moxzk.Desktop/App.axaml.cs
- src/Moxzk.Desktop/Mcp/AssistantSession.cs
- src/Moxzk.Desktop/MainWindow.McpIntegration.cs
- src/Moxzk.Desktop/MainWindow.Files.cs (OnClosing)
- src/Moxzk.Mcp/McpPipeClient.cs
- packaging/Moxzk.Avalonia.iss
- packaging/verify-package.ps1

Required changes:
1. OneOCR Temp Cleanup & Caching (6.1): Pass MOXZK_ONEOCR_PARENT to --oneocr-worker so it watches parent exit (like GpuWorker.WatchParent) and deletes its own %TEMP%\moxzk-oneocr-* folder after OneOcrNative.Dispose(); sweep unlocked stale moxzk-oneocr-* dirs on session start; call LocalOcr.ReleaseResources() and LocalDetection.ReleaseResources() in Program.Main's finally block; and cache the signature-verified SnippingTool directory in parent memory (re-checking file existence) to skip re-spawning powershell.exe after timeouts.
2. MCP Process & Registry Lifecycle (6.2): Add a guarded Kill(entireProcessTree: true) helper on AssistantSession (verifying process name/start time for the PID in .state) wired into disconnect and close UX; and have McpPipeClient.ScanRegistry best-effort delete registry JSON files for dead PIDs.
3. Global Crash Logger (6.3): Hook AppDomain.CurrentDomain.UnhandledException and TaskScheduler.UnobservedTaskException in Program.Main to write redacted crash logs (rotating to keep at most 10 files) under %LOCALAPPDATA%\Moxzk\Avalonia\logs\crash-*.log.
4. Inno Setup (packaging/Moxzk.Avalonia.iss) (6.4): Switch CloseApplications=no to CloseApplications=yes (CloseApplicationsFilter=*.exe,*.dll); add [InstallDelete] for stale app binaries in {app}; add ChangesAssociations=yes and [Registry] entries for .mzk and .moxzk under HKCU\Software\Classes with uninsdeletekey; add an optional unchecked Desktop shortcut [Tasks] entry and post-install [Run] entry with skipifsilent; keep /VERYSILENT compatibility with packaging/verify-package.ps1 and clean uninstall.

Verification:
- Add focused tests in tests/Moxzk.Smoke for OneOCR stale temp cleanup, MCP dead-PID registry cleanup, and crash log writing/rotation/redaction.
- Run `pwsh -File ./scripts/build.ps1` (must pass with 0 warnings / 0 errors).
- If ISCC.exe is installed, compile packaging/Moxzk.Avalonia.iss and/or run packaging/verify-package.ps1; otherwise state clearly that Inno Setup verification was blocked.
- Check off completed `[x]` items in docs/PROJECT_AUDIT_AND_FIX_PROMPTS.md.
```
