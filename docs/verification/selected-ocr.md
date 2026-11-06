# Selected-region local OCR — 6 November 2026

Checkpoint: one gold source region → local English/Latin OCR → inspect original crop/current accepted source → edit suggestion → explicitly accept → use the existing selected-source translation command. This extends source-region commit `83c8c691`; it is not full-page OCR, automatic detection, cleanup or batch processing.

## Implementation and ownership

`Ocr/LocalOcr.cs` decodes original embedded artwork, validates dimensions/crop before processing, flattens transparency onto white, and runs the crop through RapidOcrNet 4.2.0 with bundled PP-OCRv5 Latin models. Recognition does not read rendered lettering or upload images. Decode, model initialization and inference run on a worker; one request owns/disposes its native sessions. There is no Python process, local HTTP server, API key requirement or runtime model downloader.

The locked dependency graph uses Microsoft.ML.OnnxRuntime 1.29.0, Clipper2 2.0.0 and the existing SkiaSharp 3.119.4. Four unchanged model/dictionary files copy to `models/v5` in both desktop and smoke output via standard content items. The dependency's own after-build target was excluded because it did not propagate models into the referencing smoke executable. Model paths resolve from `AppContext.BaseDirectory`, independent of working directory. Upstream license/attribution is retained in `THIRD_PARTY_NOTICES.md` and `Assets/Ocr.LICENSE.txt`, also copied to build output.

`EditorDocument` captures document/page/region identity, exact crop geometry and accepted source. Changes to those inputs reject OCR at completion and again at acceptance. Lettering content, typography, movement and navigation do not change the crop. Accepting updates only its region source in one Undo edit, preserves current selection, and creates no placeholder lettering. Reading, previewing or cancelling creates no document/history edit. The existing `.moxzk` v2 format already stores accepted source; suggestions/previews are temporary session state.

`MainWindow.Ocr.cs` serializes OCR/translation requests, keeps navigation usable during reading, exposes stop/cancellation and a two-minute deadline, waits for active canvas gestures, and defers review during file/unsaved-work decisions. Replacing/closing the document cancels the old request; late results cannot publish. The modal review cycles focus within its controls, supports editable multiline text, disables blank acceptance and dismisses with Escape. It names the originating page and pixel crop, even after navigation. Saving before acceptance retains the captured old content; accepting later marks work unsaved.

## Actual recognition evidence

The owner's supplied WebP is 2030 × 2880 pixels. Source crop X=700, Y=230, W=230, H=240 returns four lines: `ARE`, `YOU`, `AWAKE`, `?`. These are real local inference results, not transcribed test responses. The generated 600 × 400 fixture with Arial dialogue also returns `ARE YOU AWAKE?`.

Probe limits: enlarging the owner crop to include more balloon border produced an extra `7`; the lower `IT WAS QUITE A STRUGGLE...` crop produced edge characters; another crop read `HAVE` as `IAVE`. These observations justify editable review. They do not establish accuracy over a chapter or representative multilingual pages. Japanese, Chinese, Korean, Thai and vertical-script recognition are not supported by this checkpoint; the toolbar/review explicitly labels English/Latin.

## Owner-reported manual check and checkpoint boundary

On 6 November 2026 the owner reported following the documented flow in the native desktop app and supplied an overview screenshot showing several source regions with translated lettering on the same page. This supports completion of the basic per-region workflow in the owner's session. The owner also reported these current limits:

- OCR and translation operate on one selected region at a time; all regions cannot be processed together.
- There is no Clean implementation, and the screenshot shows translated lettering overlapping the original artwork's dialogue.
- There is no whole-page translation command.

The owner clarified that these were observations to record, not instructions to implement the missing features or a new roadmap. This checkpoint closes the selected-region OCR scope only. Further work will be chosen separately. The screenshot does not establish OCR accuracy across all regions, translation quality, native cancellation/Undo behavior or full-page usability.

The closeout review found no blocking issue within the selected-region scope. Changes cover OCR execution, document-target checks, review UI, processing/file lifecycle coordination, the locked dependency/models and notices, focused checks and documentation. No application behavior was changed during this closeout. The preceding locked restore, warning-as-error build and full smoke run passed; their results are retained rather than rerunning unchanged behavior. The owner report above is separate native evidence. The final staged patch is checked before commit.

## Checks performed

- Actual inference: generated dialogue and owner WebP crop; preview bytes decode and show the original crop.
- Input/recovery boundaries: cancelled token, nonfinite/out-of-bounds crop, corrupt artwork, metadata mismatch, blank/tiny crops and a missing recognition model. Failure changes no document state.
- Domain behavior: invalid/empty/oversized acceptance, changed source/crop, region deletion, document replacement, unrelated lettering edits, off-page acceptance, unchanged-source no-op, saved-content dirty tracking and one-step Undo/Redo.
- Actual headless window: immediate busy/stop states, navigation during reading, source/output unchanged until acceptance, editable suggestion, blank acceptance disabled, Escape/cancel, stale-source/crop rejection, immediate cancellation, save while reading, Open replacement, review deferred behind unsaved-close prompt, closing review and closing while inference is active.
- Full owner flow: real WebP OCR → explicit source acceptance → controlled HTTP translation using that exact recognized text → linked Thai lettering → `.moxzk` save/reopen preserving original bytes/source/output → PNG export. This uses an isolated dummy credential profile; no owner credentials or cloud inference quota are used. It is not a new live cloud test.
- Full existing project/export, translation, source-region and editor smoke suite, including 1440/900 workspace rendering. OCR review rendered/inspected at 1440 × 900 and 1100 × 650; confirmation controls remain inside the compact window.

Reproduce from the Avalonia worktree (the normal desktop output may be locked by the owner's running app):

```powershell
& C:\Users\ZAYHIII\.dotnet\dotnet.exe restore Moxzk.slnx --artifacts-path artifacts/ocr-build --locked-mode
& C:\Users\ZAYHIII\.dotnet\dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/ocr-build --no-restore -warnaserror
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:\Users\ZAYHIII\AppData\Local\Temp\codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/ocr-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/ocr.png
```

The optional image environment variable adds the owner-image checks; generated-image OCR always runs. Generated evidence stays in ignored `artifacts/smoke`: `ocr-review.png`, `ocr-review-compact.png`, `ocr-owner-review.png`, `ocr-owner.moxzk`, `ocr-owner.png`. Build output: `artifacts/ocr-build/bin/Moxzk.Desktop/release/Moxzk.Desktop.exe`. Keep its adjacent model/native files together.

## Evidence limits

Headless checks exercise the actual window, document commands, native CPU inference and rendering. The owner has reported completing the basic per-region flow in the native app; physical input feel, native cancellation/Undo, IME/Narrator/mixed-DPI acceptance and chapter-wide OCR accuracy remain unverified. OCR currently initializes sessions per request; warm-start latency, memory/performance benchmarks, other languages/models and whole-page reading remain unmeasured. Cancellation is checked around initialization and during inference; native model initialization may finish before observing cancellation. No installer/publish validation or additional agent-run live cloud inference was performed. The owner's earlier real-key translation success and current manual report remain distinct from controlled HTTP checks.

## Primary sources checked

- [RapidOcrNet README and implementation](https://github.com/BobLd/RapidOcrNet): C# pipeline, .NET targets, bundled Latin models, cancellation and other-language requirements; checked against installed 4.2.0 APIs and real execution.
- [RapidOcrNet 4.2.0 NuGet](https://www.nuget.org/packages/RapidOcrNet/4.2.0): pinned package/dependency metadata.
- [RapidOcrNet license](https://github.com/BobLd/RapidOcrNet/blob/master/LICENSE.txt): retained Apache-2.0 terms.
- [ONNX Runtime C#](https://onnxruntime.ai/docs/get-started/with-csharp.html): native managed-runtime boundary. This alone is not an OCR quality claim.

Legacy Python OCR source was consulted read-only as a behavior reference. No Python dependencies/resources were restored to this branch, and the separate original worktree was preserved.
