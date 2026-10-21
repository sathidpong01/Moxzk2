# Working direction for Moxzk

Moxzk is a personal comic translation tool. The owner's current workflow decides which features are useful. There is no fixed feature roadmap: the owner may add, change, or remove features as their needs change.

## Decide what to change

- Start from the owner's concrete task and the current user flow. A feature earns its place when it makes that flow easier, more reliable, or gives the owner useful control.
- Prefer a focused solution that fits the existing application over a general framework built for hypothetical users or future platforms.
- Treat removal and simplification as valid improvements when a feature no longer helps the owner's workflow. Clean up the affected UI, settings, code, and documentation together.
- Preserve existing projects and user data across changes unless the owner explicitly chooses a breaking change. Make migrations or compatibility handling part of a format change.
- Keep the product's current Windows focus and English/Thai interface direction described in `README.md`. Broaden either when the owner asks.

## Rust migration operating rules (paused by owner)

The owner paused Rust migration on 21 October 2026. Do not resume migration implementation or testing without a new owner request. For its checkpoint, known failures and continuation instructions, read `docs/rust-migration/STATUS.md`. The rules below apply if migration is explicitly resumed.

The current Rust migration is governed by `docs/rust-migration/USAGE_SCOPE.md` (latest product scope), `docs/rust-migration/PLAN.md` §0 (current execution queue and acceptance), the relevant subsystem contracts and `docs/rust-migration/PROGRESS.md` (append-only evidence/error history). These rules apply to **Rust migration work only**; Python/PySide guidance below remains useful for the legacy app and Python oracle.

- Continue from **actual Git HEAD, uncommitted changes and verified checkpoints**. Before acting, inspect current progress, source, tests and active concurrent work; never replay historical "next steps" or mark an unverified item complete.
- Keep Rust v1 **no-Python at runtime**, retain the owner's regular-page/editable `.mxpr`/PNG-JPEG-WebP/edited-only ZIP flow. No Webtoon runtime or PDF/PSD/extra archive format port. Preserve older project data, unknown metadata, manual translations, history and original assets.
- Use PhotoCraft as a selectively licensed architectural/UI reference; native Moxzk layout and tool locations remain aligned with original source. Do not replace a verified Qt-native text renderer without evidence and regression coverage.
- Rust app Save/Save As must migrate to canonical `.mxpr` v3 according to `PROJECT_SAVE_V3_PLAN.md`, with robust v1/v2 reader and atomic/no-clobber writer. Do not assume legacy Python can open v3; compare legacy semantics with Python oracle before migration and Rust v3 reopen afterward.
- Live AI tests: **Ollama `gemma4:31b-cloud` only**. Gemini/Custom/other model tests must be offline fixtures. `image tester` and owner saves are immutable inputs; put generated artifacts under ignored `build/`, never overwrite originals.
- Before implementing a workstream, define owned paths, interfaces, acceptance tests, rollback plan and shared resource locks. Proactively spawn 2–4 subagents **only for genuinely independent work**, ideally in isolated branches/worktrees; single writer per path and single owner for contracts/PLAN/PROGRESS. Main agent integrates, runs merged regressions and records results. Never allow parallel agents to mutate a common document schema/job coordinator/UI contract without a reviewed handoff.
- Test results require **actual commands, exit codes, fixtures and relevant manual evidence**. Separate PASS / FAIL / BLOCKED / NOT RUN / MANUAL REQUIRED. Fix root causes; don't hide errors, weaken tests, alter golden outputs without an independent oracle, or claim physical IME/GPU/clean-machine verification from unit tests.
- Use focused native crate checks, Rust fmt/clippy, document/export regressions and clean Windows packaging tests as appropriate. The current app manifest's `clipper-sys` patch into `../../build/ocr-reuse-clipper-sys` is a reproducibility risk to resolve before G7; do not remove it blindly without preserving a working replacement.
- This is an implementation task: do not edit legacy Python features, expand scope or change the original owner `.mxpr` unless explicitly needed for a proven compatibility issue and approved under existing ownership rules.

## Choose implementations

- Prefer Python's standard library, PySide6/Qt controls and APIs, Windows facilities, and dependencies already in this project when they solve the task. Keep the interface consistent with the existing app.
- For a capability those tools do not provide well, consider an established library before writing a substitute. Verify that the library exists, supports this project's Python and Windows runtime, has a suitable license, and is actively maintained. Weigh its size and maintenance cost against the problem it solves.
- Write a custom component or abstraction when the application's behavior really requires it. Keep its interface small and its purpose explicit; avoid wrappers that merely rename a library API.
- Check actual APIs and behavior in the installed version, source, or official documentation before relying on them. Investigate uncertain behavior with a focused reproduction. State uncertainty instead of presenting a guess as fact.

## Shape the code

- Keep related behavior and its invariants in one module behind a small, clear interface. A module should simplify its callers, not just pass their calls through another layer.
- Keep Qt widgets, events, and undo commands in the UI layer. Pass plain project or page data into processing and translation code, and return results for the UI to apply. This keeps core behavior usable and testable without launching the GUI.
- When several flows perform the same work, put the shared behavior in one place and remove the duplicated path. Use domain terms and stable identities from `GLOSSARY.md` across those flows.
- Add an adapter or another seam when a real integration or variation needs it, such as local and online translation providers. Judge a refactor by the complexity and coupling it removes, not by the number of new classes it creates.

## Make changes

1. Trace the affected flow through the UI, project state, processing pipeline, and persistence as relevant. Identify the actual source of behavior before editing.
2. Make the smallest coherent change that solves the task. Reuse existing concepts from `GLOSSARY.md` where they fit; update that file when the domain model changes.
3. Check the behavior at the level the change affects, including the owner's actual workflow and existing project data when relevant. Run relevant tests or a focused manual check, and report what was checked and any remaining uncertainty.
4. Update user-facing text and `README.md` when the way the owner uses the app changes.

When several reasonable approaches remain, prefer the one that is easier for the owner to use and for the next change to modify. Ask the owner only when the tradeoff depends on a personal preference that the task and existing project cannot establish.
