# Clean mask assistance verification

7 November 2026. Implements the owner-approved single-region checkpoint in `CLEAN_MASK_ASSIST.md`: explicitly prepare a mask inside an existing source region, inspect/paint/erase, then generate/compare/accept using the existing Clean flow. The owner subsequently confirmed finding the helper inside Clean and successfully using it to complete cleanup in the actual app. This records native acceptance of the basic helper flow, not independent native verification of every automated edge case below. The owner then authorized committing this checkpoint and proceeding to multi-region Clean.

## Implementation boundary

`Cleaning/CleanMaskSuggestion.cs` returns a plain binary mask from the current composed Clean crop, off the UI thread. It calls the installed RapidOcrNet 4.2.0 public detector API without classification/recognition or source mutation. API/normalization/cancellation behavior was checked against the installed assembly and [matching publisher source](https://github.com/BobLd/RapidOcrNet/blob/708cae2fcb88720e1d891a81b5ee3e8b2bcc139e/RapidOcrNet/TextDetector.cs); resizing uses the library's bounded long-side helper at 1024. Line polygons expand by two source pixels, then clip to the selected source frame by pixel center. This is proposed line coverage, not exact character segmentation or proof of artwork protection.

`CleanMaskCanvas.AddMask` unions the proposal into the existing draft, updates overlay/revision once only when pixels change, and retains existing manual pixels. Repeating an identical suggestion creates no change. The existing mask-change path invalidates a preview and cancels work when the user paints/erases/clears. `MainWindow.Clean` captures the Clean session/target and mask revision, observes target invalidation while working and rejects late results. Stop/error/no new pixels retains the current mask and any compatible previous preview. Generate/Apply remain separate commands. Source/lettering/artwork/history/project format do not change until accepting the resulting patch.

## Checks

`CleanMaskChecks.cs` uses Avalonia Headless on Windows, bundled real PP-OCRv5 detection and opt-in installed LaMa:

- Synthetic dialogue produces a real mask; neighboring text and a border in the surrounding context remain outside the proposal because all suggested pixels stay inside the source frame.
- Manual-mask union, unchanged repeated proposals, invalid-length rejection and mask-revision behavior. Blank crop, invalid geometry/NaN, oversized/mismatched/corrupt area and cancellation paths are checked.
- Real helper button, bilingual accessible name/tooltip, no preparation on opening, no project mutation during mask review, preserved painted pixels, Stop, Clear during work, stale crop followed by Undo, missing detector recovery, cancel and document replacement.
- A compatible existing LaMa preview survives a repeated suggestion with no new pixels; erasing suggested mask invalidates it. Compact 1100 × 650 helper/install/generate/apply/canvas bounds are checked.
- The owner's supplied 2030 × 2880 WebP and the same `ARE YOU AWAKE?` region used in manual Clean received a suggested mask including the question mark. Real LaMa removed the dialogue without manual painting in this test. Original dark pixels inside the source crop decreased by over 90%; this is a sample-specific cleanup assertion, not a general quality metric. The before/after crop was visually inspected for dialogue removal and retained balloon boundary.
- Accepted patch preserves original artwork, source/lettering identities/content/style, one-step Undo/Redo, save/open and source-resolution PNG export. A rejecting HTTP handler checks that assistance never calls a cloud service.

The focused Release build/checks passed with zero build warnings/errors. The complete smoke executable also exited 0, including existing lettering/overflow, translation contracts/queues, selected/batch OCR, detection, manual Clean, project persistence/export, page management/drop and compact editor checks. Screenshots inspected under ignored `artifacts/smoke/mask-assist`: `mask-assist-owner-mask.png`, `mask-assist-owner-preview.png`, `mask-assist-compact.png`; exported artifact `mask-assist-owner-export.png` and before/after crop `mask-assist-owner-crop.png`. The isolated build does not overwrite the owner's running application. `git diff --check` passed; the separate Python worktree matched its recorded baseline.

```powershell
& C:\Users\ZAYHIII\.dotnet\dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/mask-assist-build --no-restore -warnaserror
$env:MOXZK_CLEAN_TEST_MODEL='1'
$env:MOXZK_TRANSLATION_TEST_IMAGE='C:\Users\ZAYHIII\AppData\Local\Temp\codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/mask-assist-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll --clean-mask artifacts/smoke/mask-assist
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/mask-assist-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/mask-assist/full.png
```

No new dependency/model download, owner key/quota, schema, release identity, installer or CI change is involved. Existing first-use LaMa provisioning remains unchanged and was not retested over the network. Detection stays current-page only. This checkpoint does not introduce batch Clean or recognition-language changes. Broader dark/colored/vertical/textured dialogue, IME, Narrator, mixed DPI and native interaction need separate acceptance; the helper can miss text or include artwork and always needs review.
