# Graphify setup — 14 November 2026

The owner selected Graphify for this Avalonia worktree, requested its use for subsequent codebase work, and authorized committing the existing chosen-page detection changes together with this setup.

The branch-local skill is `.agents/skills/graphify/SKILL.md`, installed with all eight reference files from the existing isolated `graphifyy` 0.9.58 package. `.agents/SOURCES.md` records installation and license provenance. `AGENTS.md` requires scoped graph queries before code investigation and a refresh after code changes; relevant source remains authoritative.

From the repository root:

```powershell
graphify extract . --code-only --max-workers 2
graphify query 'DetectPagesAsync' --budget 2000
```

The initial root scan read 79 code files and produced 1,916 nodes and 4,622 edges. Queries for `DetectPagesAsync` and `RunDetectionBatchAsync` returned the queue entry points, retry handlers, local detector, model provisioning and smoke checks; these were checked against source. Small query budgets truncate results, so raise the budget or narrow the question before drawing conclusions about missing callers.

`graphify-out/` is local, persistent and ignored by Git. Rebuild it after cloning. Code extraction uses local parsers without a model backend. Documentation is excluded by `--code-only`; version 0.9.58 also skips `.axaml` and `Directory.Build.props`, so inspect those files directly for UI wiring, bindings and build configuration.

`graphify cluster-only .` generated `GRAPH_REPORT.md` and `graph.html`. Its optional automatic community labeling attempted the installed Claude CLI, which was not logged in; fallback labels remain. Source relationship queries work without this optional labeling step. No Cloud service or model backend was configured.

The initial default `--no-restore` build found missing dependency references in existing restore output. A locked restore and Release build with warnings as errors passed using the isolated artifacts path `C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-graphify-20261114`, with zero warnings and errors. This leaves the running application's build output untouched.

The complete smoke executable from that build exited `0`, using the owner's local `06.webp` fixture via `MOXZK_TRANSLATION_TEST_IMAGE`. It passed real single/multi-page detection, local OCR, mask assistance, queue cancellation/stale ownership, controlled translation contracts, history, persistence, PNG/ZIP, typography and headless UI interaction. Log: ignored `artifacts/graphify-smoke-20261114.log`; render artifacts: ignored `artifacts/smoke/graphify-20261114/`. Native LaMa inference was explicitly skipped because `MOXZK_CLEAN_TEST_MODEL` was not enabled. No live Google API, native desktop acceptance, first-use download or performance benchmark was run. `git diff --cached --check` and the skill's eight local reference targets also passed.
