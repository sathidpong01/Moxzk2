# Automatic story carryover correction

8 November 2026. Scope: the owner’s 03–09 story sample, apparently missing automatic context, and the unnecessary promotion/confirmation action. Work is in the Avalonia worktree; the Python tree and original images are untouched. No release, installer, dependencies, format-version change or commit is included.

## Reproduced faults

`artifacts/story-carryover-red.log` records three failing checks through actual document/window behavior:

- A later request lost earlier facts when the model returned a page-local summary: composition kept only the latest record.
- Opening Story on a later page retained the first page’s selector/preview, making progress appear absent.
- The apparent confirmation action moved a record into owner fields and removed it from automatic memory; the changed owner fingerprint also made dependent records incompatible.

The automatic promotion button is removed. Manual notes remain directly editable and existing copied content is preserved. The selector follows the current page or nearest preceding record; explicit browsing holds until navigation/reopening. Compatible chronological page notes are bounded to 6,000 characters and preceding accepted dialogue/reference output to 4,000. Missing/invalid model notes store a labeled original-source fallback. All automatic data remains part of the page’s single Undo edit and respects the saved on/off switch.

## Actual cloud check

The opt-in `--story-live` check loaded the supplied original images 03.webp through 09.webp and used manually transcribed dialogue from those images: 34 frames across seven pages (2, 6, 2, 6, 9, 5, 4). It drove the real window’s page queue and configured gemma4:31b endpoint using the existing credential without writing preferences or credentials. This was not a seven-page OCR test; images were not sent to the translation model. Synthetic test boxes are not a typesetting/export-quality fixture.

There were ten requests across deliberate diagnostic resumptions: four initially, one to capture page 06’s malformed reply, three after the first parser correction, and two after isolating optional-memory syntax. Completed pages were saved and never retransmitted. There were no automatic repair/retry requests.

- Page 06 returned all six translations, but a stray terminal backtick made the original parser discard them. A narrow terminal-marker tolerance now precedes full validation.
- Page 08 returned a complete translation array followed by syntactically broken optional memory. Recovery now requires a complete first `translations` array immediately followed by the `memory` property. Exact ID-set and text checks still apply; malformed/incomplete translations are never reconstructed.
- The final resumed run completed all seven pages and all 34 outputs, with seven stored context records. Request captures show prior-page notes and original dialogue passed to later pages without confirmation. If optional memory fails, the complete valid translations now publish with labeled source context rather than losing the page or leaving no context.

Evidence is under `artifacts/smoke/story-carryover/live/`: `live-story.moxzk`, `memory.json`, final `requests.json`/`replies.json`, and preserved diagnostic request/reply captures. Captures omit authorization headers. Logs: `artifacts/story-carryover-live-initial.log`, `story-carryover-live-resume.log`, `story-carryover-live-final.log`, and `story-carryover-live-complete.log`.

The initial three notes were deliberately retained through fixes; one was in English and another inferred waking/hangover beyond an ambiguous line. The final prompt requests target-language current-page facts, distinguishes speculation, prioritizes original dialogue and explicitly states that no images were seen. These changes reduce an identified failure mode; the live run does not establish perfect narrative accuracy, speaker identification or glossary adherence. Inspecting the same artwork outside the app does not imply the app’s model receives it. Imported pages without accepted source contribute no dialogue context.

## Final regression evidence

- `artifacts/story-carryover-final-build.log`: Release build succeeded, zero warnings/errors.
- `artifacts/story-carryover-green.log`: all three original reproductions pass, including prior-source preview without stored records.
- `artifacts/story-carryover-pages.log`: page contracts, source fallback, malformed optional metadata/terminal marker handling, exact IDs, page/chunk history, on/off, cancellation/retry/order/stale ownership pass. Red parser/fallback logs were retained.
- `artifacts/story-carryover-final-smoke.log`: complete smoke suite exited 0, including real local OCR, pinned detector and LaMa flags, save/reopen/export, actual control input/rendering, manual Story history and the new carryover regression. It makes no live cloud requests.
- `artifacts/smoke/story-carryover/automatic-context-no-confirmation.png`: inspected render shows selected page 05 with notes from 03–05, chronological labels and no promotion button.

Final app: `artifacts/story-carryover-final/bin/Moxzk.Desktop/release/Moxzk.Desktop.exe`. On 8 November the owner reported that automatic context works completely and the translation flow passes in the actual app. The remaining reported issue is Clean mask speed, recorded separately in [known issues](../KNOWN_ISSUES.md) and deferred at the owner's request. Broader-story semantic accuracy is not guaranteed by this acceptance. Undo/Redo and switch behavior also have controlled regression coverage; no change was applied to the owner’s live project by the test harness.
