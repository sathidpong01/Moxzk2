# Moxzk Avalonia

Develop this branch in C# and Avalonia for Windows, with English/Thai UI. The owner selected Avalonia and requested a clean branch using the existing Moxzk interface as the initial reference.

Read `docs/APP_FLOW.md` before designing behavior and `docs/UI_BASELINE.md` before changing workspace layout or editor interactions. The existing UI is a starting reference; simplify or reshape its workflow for the new app when that helps the owner.

## Implementation

- Use the versions pinned in `Directory.Build.props` and `global.json`. The installed community skills contain Avalonia 11 examples; match APIs to this project's Avalonia 12 packages and official documentation. Read `.agents/references/68-avalonia-12-migration-guide.md` when an example uses an older API.
- Prefer Avalonia controls, templates, styles and .NET APIs. Add a library or custom rendering only for a concrete missing capability.
- Keep document data independent of controls. Keep pointer handling, focus and visual state in the UI layer. Use the terms in `CONTEXT.md`.
- Keep processing off the UI thread; return results to their originating page and revision. Preserve cancellation, manual edits and Undo ownership.
- Design project persistence for the new app's data and workflow. The owner explicitly waived compatibility with old `.mxpr` files and Python settings; legacy readers, converters and migration adapters are outside scope. Keep saves of new work reliable.
- Implement the smallest complete user flow. Check real interaction and rendering when changing UI; report headless checks separately from hardware acceptance.

## Skills

Branch-local skills live in `.agents/skills`; their shared documents live in `.agents/references`. Use the focused skill matching the task, particularly design systems, styling, rendering, input, threading and diagnostics. `.agents/SOURCES.md` records provenance and version caveats.

Use the local `graphify` skill for every codebase task. Before tracing or changing code, query `graphify-out/graph.json` with `graphify query "<focused question>"`, then verify the relevant source. If the graph is missing or code has changed, rebuild from this root with `graphify extract . --code-only --max-workers 2`; refresh it after code changes before completion. Generated output stays local and ignored by Git. Graphify 0.9.58 skips `.axaml`: read AXAML directly for controls, layout, bindings and event wiring, and inspect documentation directly when needed. A failed or incomplete graph query requires source inspection; it never proves a caller is absent.

## Validation and release

Use `./scripts/build.ps1` for local runnable builds. It validates a new self-contained build before replacing `artifacts/build/latest/Moxzk.Desktop.exe`, then removes older recognized publish/bin/obj outputs. Do not create new ad-hoc publish directories. `-SkipTests` is an explicit fast development build; `-CleanOnly` only cleans after verifying latest, and `-WhatIf` previews without changes. Keep projects, test evidence, prototypes, local keys and installed models/runtimes. `scripts/dev.ps1` uses this same latest-only build path before passing the local key to the child app. Formal installer/CI packaging still uses `packaging/build.ps1`.

Build the solution and run the smoke executable using the commands in `README.md`. For behavior changes, add focused checks at the affected boundary. Check the current screenshot and English/Thai text when changing layout.

Use `tests/fixtures/Image for hard test/` as the primary fixture for manga import, Detect, OCR, translation, Clean, lettering, export, and performance tests. The chapter has 31 original PNGs. Keep the pixels and filenames intact and preserve numeric page order from `1.png` to `31.png`. Use a relevant page or a representative subset for focused checks. For an end-to-end comparison, run the full chapter and record the time, configuration, failures, and output. Use live Google requests with the configured key only when the owner explicitly requests a live run. See the [chapter guide](tests/fixtures/Image%20for%20hard%20test/README.md).

This is a development foundation, not a replacement release. Before changing release identity, packaging or CI, read `docs/VERSIONING.md`. Keep legacy implementations in Git history and the separate Python worktree rather than restoring their dependencies into this branch.
