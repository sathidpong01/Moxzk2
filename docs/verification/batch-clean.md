# Reviewed multi-region Clean

7 November 2026. Implements `BATCH_CLEAN.md` after owner acceptance and commit `8573f0c7` of single-region mask assistance. The owner subsequently reported testing the actual app from creating source regions through OCR and multi-region Clean, with all steps passing. This records owner-reported native acceptance of that integrated flow separately from the assistant checks below. No individual test transcript was supplied, so it does not independently establish native testing of every automated edge case, export or Undo/Redo in this report.

## Flow and ownership

▶ → choose Clean and pages → prepare existing source-region masks locally → inspect/edit/include drafts → explicitly generate selected nonempty masks sequentially → inspect each preview → atomically apply selected ready patches and end the run. Existing single-region Clean remains available. No preparation/generation alone modifies the project; the accepted set is one Undo step. New/Open/Close clears temporary queues, and starting a new run replaces earlier drafts with notice before Start.

Drafts capture original document/page/artwork/patch/crop inputs. Navigation, import and reorder cannot redirect them. Removed/changed targets remain skipped even if Undo restores the old inputs. Save captures accepted content only. Preview crops all use the captured page baseline; masks must be disjoint, and all selected target/patch validation completes before any patch is appended. The same document command handles old single-patch and new multi-patch acceptance. Patch-limit failure retains compatible ready results, allowing the owner to exclude a full page. Every page keeps its source, lettering/style, original artwork and collection position.

## Assistant checks

`CleanBatchChecks.cs` drives the actual window through Avalonia Headless on Windows with the real bundled mask detector and opt-in installed LaMa. Its fixture has two dialogue regions, an overlapping duplicate, a valid but oversized crop that fails preparation, another page with the same filename, and an unselected page.

- Actual operation selector/counts/bounds, captured chosen-page scope, partial preparation failure and no dirty content before acceptance.
- Independent masks survive row changes and closing/reopening review. Excluding a duplicate prevents unwanted processing. Empty masks remain editable; overlapping included masks are rejected before generation and acceptance uses the same checker.
- Stop retains drafts; subsequent Generate keeps ready previews and processes included masks still needing a preview. Failed preparation retries after restoring a missing detector model. The model was temporarily moved only inside the isolated test output, then restored in `finally`.
- Real LaMa generates three previews: two on one page and one on another. Editing one mask removes only its preview; single-region mask assistance/regeneration restores it without discarding the other two. Results remain outside project content until acceptance.
- Selected acceptance creates two patches on the first page and one on the other, together. Duplicate/invalid later patches cannot partially apply the document command. Undo removes the entire set; Redo restores patch identity/order. Source/style/navigation remain intact; `.moxzk` roundtrip and PNG export pass.
- Insert/reorder/navigation while running, removal followed by Undo with a closed report, document replacement while running and during review, 33 captured regions stopped immediately producing only 32 queue rows, and no cloud requests.
- Compact 1100 × 650 bounds for the list, helper, generation, apply and image controls. Screenshots inspected: `artifacts/smoke/clean-batch/clean-batch-masks-compact.png` and `clean-batch-previews-compact.png`; configuration `clean-batch-config.png`, export `clean-batch-page.png`.

The focused Release build passed with zero warnings/errors, and the focused queue checks passed. The final complete smoke executable exited 0 after the last production changes, including existing lettering/overflow, translation contracts/queues, selected/batch OCR, detection, manual Clean/mask assistance, project persistence/export, page management/drop and compact editor checks. A three-frame native inference queue exceeded the generic 30-second test wait; the dedicated review wait now permits three minutes and includes current progress in a timeout error. This changes only test supervision, not production inference deadlines, and is not a performance claim. Production preparation/generation retain two-/fifteen-minute per-item bounds and cancellation. `git diff --check` passed; the separate Python worktree matched its recorded baseline.

```powershell
& C:\Users\ZAYHIII\.dotnet\dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/clean-batch-build --no-restore -warnaserror
$env:MOXZK_CLEAN_TEST_MODEL='1'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/clean-batch-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll --clean-batch artifacts/smoke/clean-batch
$env:MOXZK_TRANSLATION_TEST_IMAGE='C:\Users\ZAYHIII\AppData\Local\Temp\codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/clean-batch-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/clean-batch/full.png
```

## Limits

Each queue takes the first 32 existing regions in captured page/region order and retains at most 64 MiB of encoded crops, binary masks and encoded results. The byte guard was inspected; the suite does not claim a process-memory stress benchmark. Native inference and the active UI's decoded bitmaps are separate temporary memory. A page with more than 32 regions needs single-region Clean for the remainder; restarting the same scope does not automatically advance past the first 32. Each region still has the existing 1024 × 1024 context-area bound; pages retain at most 128 patches.

Only selected ready previews are accepted when ending the run; failed/unready/excluded drafts are not applied and the completed report becomes read-only. There is no automatic acceptance, page-wide combined inference, persistent queue/resume, new model/dependency, format/version/installer/CI change or cloud quota use. Download progress is wired through the existing explicit first-use LaMa action, but no new network-download acceptance test was performed. Mask/cleanup quality beyond the supplied manual/helper image and synthetic queue fixture, native controls/IME/Narrator and mixed DPI remain unverified for this queue.
