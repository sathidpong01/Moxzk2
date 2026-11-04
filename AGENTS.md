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

## Validation and release

Build the solution and run the smoke executable using the commands in `README.md`. For behavior changes, add focused checks at the affected boundary. Check the current screenshot and English/Thai text when changing layout.

This is a development foundation, not a replacement release. Before changing release identity, packaging or CI, read `docs/VERSIONING.md`. Keep legacy implementations in Git history and the separate Python worktree rather than restoring their dependencies into this branch.
