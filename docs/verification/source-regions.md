# Source-region editing checkpoint

5 November 2026, after `f9dbd5d4`. This implements the data/editing foundation described in `../MANUAL_PROCESSING.md`, before connecting an OCR engine. It does not claim image text recognition or cleanup.

## Delivered behavior

- A source region has its own identity, accepted source and source-image geometry. It may exist without lettering. Source owns one optional same-page lettering link, and both selections edit that source value.
- The framed-lines tool (**R**) draws a gold region in either direction, selects/moves existing regions and resizes their bottom-right handle. New region entry focuses source. Double-click/Enter edits accepted source; Enter with no selected region adds a frame in the viewport. Escape/capture loss discards an uncommitted draft. A new draft must span at least one source pixel and four screen units in each dimension.
- **V** and the existing text controls edit lettering independently. Layers selects either kind, including overlapping frames; inspector geometry follows the selected frame. Source-only selection disables output/typography until translation creates lettering.
- Selected-source translation uses the existing direct Ollama Cloud path. Its first accepted result creates lettering/link in one history edit; later replies retain current lettering layout/style. A reply targets the original document/page/region/link and cannot replace changed source/output, restore deleted content or follow a new selection. It waits for active text/region gestures before applying.
- Deleting a region retains lettering and moves accepted source to the standalone text. Deleting linked lettering keeps the region/source and clears the link. Undo/Redo restores identities, content and links without repeating requests.
- `.moxzk` writes version 2 and reads versions 1/2. Version 1 opens clean with source/text/styles/artwork unchanged and no invented crops; subsequent saves use version 2. Version 2 requires valid region arrays, bounds and unique same-page links. An earlier version 1-only build cannot open version 2; Save As retains a separate older copy when needed.
- Source regions are editor overlays. Export pixels are identical with/without region data; original image bytes are retained in saved projects.

## Checks and reproduction

The normal Release build encountered the already-open previous `Moxzk.Desktop.exe` (process 13616). It was left running. Verification builds into a separate ignored directory rather than closing that window or replacing its executable:

```powershell
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' build Moxzk.slnx -c Release --artifacts-path artifacts/source-regions-build -p:RestoreLockedMode=true -warnaserror
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' artifacts/source-regions-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/source-region-editor.png
git diff --check
```

`MOXZK_TRANSLATION_TEST_IMAGE` is optional; without it, checks use generated comic artwork. No image or generated `.moxzk`/PNG is added to Git. Cloud checks inject controlled responses into the production HTTP client. They use an isolated temporary preference directory and dummy Windows credential target, removed afterward, without reading or changing the owner's saved key.

Result: the isolated Release build passed with zero warnings/errors, and the full smoke run passed including the owner's WebP fixture. `git diff --check` passed. The original Python worktree's full status matched its branch-creation baseline; its existing changes were not staged or modified. No dependency, app release number, installer or CI change was required.

`SourceRegionChecks.cs` exercises model invariants, source ownership through both editing paths, independent geometry, dirty-content equality, output/link creation and Undo/Redo, deletion, off-page completion and stale inputs/lifetimes. File checks include a genuine version 1 manifest, v2 round-trip, identity/link/bounds rejection, failed-save preservation and pixel-identical export exclusion. The actual XAML window is driven through Avalonia Headless for reverse pointer drawing, Thai output, source/output typing groups, text and region movement, handle resize, numeric geometry, pending reply during a region drag, Escape during draft, high-zoom subpixel rejection, keyboard creation, Layers selection, Save/Open/Delete/Undo, and opening a version 1 project then saving/reopening version 2.

The owner's 2030×2880 WebP is also imported into the actual headless window when supplied. Its `ARE YOU AWAKE?` dialogue is **manually transcribed** into a source region at X700/Y230, W230/H240. A controlled `ตื่นแล้วเหรอ?` reply creates linked lettering; that lettering is moved to the top margin without moving the source crop, then saved/reopened/exported. This is no OCR or live inference claim. The English source is still visible; no cleanup has run.

Generated review artifacts under `artifacts/smoke/`:

- `source-regions.png`, `source-regions.moxzk`: generated-page workspace/project with independent source and lettering positions.
- `source-regions-owner-workspace.png`, `source-regions-owner.moxzk`, `source-regions-owner.png`: owner-page workspace, editable project and source-resolution output.
- Existing editing, translation-settings, project/export and compact-layout frames are refreshed by the full smoke run.

## Acceptance limits and next work

On 5 November 2026 the owner reported manually entering source in a gold frame, translating it, and seeing lettering initially at that frame's position. The owner also confirmed the gold frame is absent from exported output. This is owner-reported native acceptance of those paths, not an agent-observed native session or acceptance of every interaction.

Build is checked with warnings treated as errors; the full smoke executable covers the prior persistence/export/translation/editor flows as well as source regions. Headless rendering is inspected separately from native acceptance. Physical pointer/pen feel, mixed-DPI behavior, Thai IME composition, Narrator and large-chapter performance remain unverified. The automated checks make no live translation request; the owner's live success reports remain separate evidence.

Next validate a concrete C# OCR runtime/model, actual crop preprocessing/decoding, language coverage and model license on representative pages, then connect that result to these persisted source regions with cancellation and stale-crop protection. Detection, cleanup and multi-page processing remain disabled.
