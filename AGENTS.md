# Moxzk Avalonia

Develop Moxzk in C# and Avalonia for Windows. Write the UI in Thai, retaining familiar technical terms, names, formats, and shortcuts where clearer. Use Moxzk Python 2.4.0 as the behavioral reference.

Use `main` for active Moxzk development. The archived Python/PySide application lives on `legacy/python`.

## Owner communication

- Reply to the owner in concise Thai. State conclusions and next actions directly without broad background lectures or unrequested tutorials.
- The owner directs product behavior and workflow in everyday terms; translate those requests into C#, Avalonia, and [domain terms](CONTEXT.md) yourself. Ask clarifying questions in user-workflow terms.
- Frame tradeoffs and technical risks (such as UI freezes, Undo history, or `.moxzk` save compatibility) by their visible effect in the app. Attach a brief plain-Thai gloss only when a technical term is essential.

## Read before making changes

- [Product context](.agents/context/PRODUCT.md) explains the users, goals, and existing workspace.
- Read [App flow](docs/APP_FLOW.md) before designing behavior, [UI baseline](docs/UI_BASELINE.md) before changing layout or interactions, and [domain terms](CONTEXT.md) for data ownership.
- Use the current source and relevant runtime evidence to check implementation. Use owner-approved rules and contracts to determine intended behavior. Record discrepancies and keep pending decisions and dated verification distinct from the active contract.

## Product and workflow rules

- Preserve the existing workspace and effective entry points, action order, Canvas interactions, and shortcuts. Identify the concrete gap in the familiar Python path and make the smallest complete change. Walk through first use, returning users, unfinished work, and relevant changes or failures mid-task.
- Give the normal workspace one clear next action. Use project state and saved preferences to choose and advance routine work. Keep manual commands near the selected page or item, with scope and stage policies available as optional overrides. With prerequisites satisfied, first use should reach the result without advanced settings.
- Ask the user for judgment, permission, or a decision the app cannot safely make. Start authorizes the disclosed work and scope. Opening or reopening restores locally. Require a user action for a new cloud run and explicit authorization before irreversible changes or replacing accepted work.
- Apply usable results on the existing Canvas. Keep guided review there, mark issues at their page or region, and continue independent work when safe. Keep progress, pause and recovery easy to find, and allow export when ready under the agreed output rules.
- Track work by page or item through insertion, removal, reordering and reimport. Keep run completion, pending work, review and output readiness distinct. Preserve accepted results, manual edits and Undo when applying, stopping or retrying work.

## Implementation and skills

- Use the versions pinned in [Directory.Build.props](Directory.Build.props) and [global.json](global.json). Verify community examples against the installed Avalonia 12 packages and official APIs. Use the [migration guide](.agents/references/68-avalonia-12-migration-guide.md) for older examples.
- Prefer Avalonia controls, templates, styles and .NET APIs. Add libraries or custom rendering for demonstrated gaps. Keep document data independent of controls, input and focus in the UI layer, and processing off the UI thread. Apply results only to their originating page/item and revision, honoring cancellation.
- Preserve reliable Avalonia project saves and supported `.moxzk` data. Python `.mxpr` and settings migration is outside scope. Keep the legacy implementation in Git history and the separate Python worktree.
- Use focused [branch-local skills](.agents/SOURCES.md) and their shared references under `.agents/references/`. Use `impeccable` with the product context for UI and UX review. Follow the [desktop design baseline](docs/UI_BASELINE.md) and the relevant Avalonia skills for implementation.
- Use the local `graphify` skill for codebase tasks before broad file search. Prefer the `graphify` MCP server (`get_node`, `get_neighbors`, `shortest_path`, `query_graph` with `context_filter`) when configured on this machine, otherwise use CLI commands against `graphify-out/graph.json`: `graphify explain "<Symbol>"` for one symbol, `graphify affected "<Symbol>" --depth 2` for change impact, `graphify path "A" "B"` for shortest path, or `graphify query "<terms>" --context call --budget 1200` for call-chain lookup. Run `./scripts/setup-graphify.ps1` once on a new machine (or `graphify update .` after code edits; use `graphify extract . --code-only --force --max-workers 2` after `.graphifyignore` changes or large deletions). Keep `.graphifyignore` tracked and `graphify-out/` ignored. Verify AXAML, callers and event wiring directly in source even when the graph query is incomplete.

## Verification and release

- Follow the [build](README.md#run) and [verification](README.md#check) procedures. Use `./scripts/build.ps1` and the stable `artifacts/build/latest` output for local runnable builds. Add focused checks at changed behavior boundaries, inspect real interaction and rendering for UI changes, and identify what was checked or blocked.
- Use the [31-page fixture](tests/fixtures/Image%20English/README.md) as the primary manga test data. Preserve original pixels, filenames and numeric order. Use live Google with the configured key only when the owner explicitly requests a live run.
- This branch is a development preview. Read [versioning](docs/VERSIONING.md) before changing release identity, packaging or CI.
