# Working direction for Moxzk

This branch archives Moxzk Legacy (Python/PySide). Keep `.mxpr` support available for existing projects. Make changes here only when the owner requests legacy work. Use `main` for active Avalonia development. Read `docs/PYTHON_RETURN.md` when investigating Python save behavior or the earlier Rust migration.

Moxzk is a personal comic translation tool. The owner's current workflow decides which features are useful. There is no fixed feature roadmap: the owner may add, change, or remove features as their needs change.

## Decide what to change

- Start from the owner's concrete task and the current user flow. A feature earns its place when it makes that flow easier, more reliable, or gives the owner useful control.
- Prefer a focused solution that fits the existing application over a general framework built for hypothetical users or future platforms.
- Treat removal and simplification as valid improvements when a feature no longer helps the owner's workflow. Clean up the affected UI, settings, code, and documentation together.
- Preserve existing projects and user data across changes unless the owner explicitly chooses a breaking change. Make migrations or compatibility handling part of a format change.
- Keep the product's current Windows focus and English/Thai interface direction described in `README.md`. Broaden either when the owner asks.

## Choose implementations

- Prefer Python's standard library, PySide6/Qt controls and APIs, Windows facilities, and dependencies already in this project when they solve the task. Keep the interface consistent with the existing app.
- For a capability those tools do not provide well, consider an established library before writing a substitute. Verify that the library exists, supports this project's Python and Windows runtime, has a suitable license, and is actively maintained. Weigh its size and maintenance cost against the problem it solves.
- Write a custom component or abstraction when the application's behavior really requires it. Keep its interface small and its purpose explicit; avoid wrappers that merely rename a library API.
- Check actual APIs and behavior in the installed version, source, or official documentation before relying on them. Investigate uncertain behavior with a focused reproduction. State uncertainty instead of presenting a guess as fact.

## Shape the code

- Keep related behavior and its invariants in one module behind a small, clear interface. A module should simplify its callers, not just pass their calls through another layer.
- Keep Qt widgets, events, and undo commands in the UI layer. Pass plain project or page data into processing and translation code, and return results for the UI to apply. This keeps core behavior usable and testable without launching the GUI.
- When several flows perform the same work, put the shared behavior in one place and remove the duplicated path. Use domain terms and stable identities from `CONTEXT.md` across those flows.
- Add an adapter or another seam when a real integration or variation needs it, such as local and online translation providers. Judge a refactor by the complexity and coupling it removes, not by the number of new classes it creates.

## Make changes

1. Trace the affected flow through the UI, project state, processing pipeline, and persistence as relevant. Identify the actual source of behavior before editing.
2. Make the smallest coherent change that solves the task. Reuse existing concepts from `CONTEXT.md` where they fit; update that file when the domain model changes.
3. Check the behavior at the level the change affects, including the owner's actual workflow and existing project data when relevant. Run relevant tests or a focused manual check, and report what was checked and any remaining uncertainty.
4. Update user-facing text and `README.md` when the way the owner uses the app changes.

## Version and release

Before changing version numbers, packaging, or CI, read [docs/VERSIONING.md](docs/VERSIONING.md). Keep the release number in `app/version.py`; select its SemVer change from the delivered behavior and let Git determine the build number. Before publishing a package, require the version check and tests to pass, then build with `packaging/build.ps1` so the app, Windows metadata, and installer use the same identity.

When several reasonable approaches remain, prefer the one that is easier for the owner to use and for the next change to modify. Ask the owner only when the tradeoff depends on a personal preference that the task and existing project cannot establish.
