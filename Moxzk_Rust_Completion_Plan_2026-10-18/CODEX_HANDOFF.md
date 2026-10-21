# Handoff message for the currently running Codex thread

Send this as an ordinary prompt **after copying the revised PLAN.md into `docs/rust-migration/PLAN.md` and revised AGENTS.md into the repository root**. Do not interrupt work mid-write; ask Codex to reconcile first.

```text
Use docs/rust-migration/PLAN.md §0 as the current execution overlay and USAGE_SCOPE.md as the product scope. Reconcile actual HEAD/git status, the last PROGRESS.md checkpoints and any uncommitted work first. Do not restart a milestone that is already implemented and verified; continue the incremental Story Memory task in progress unless new evidence shows it already passed.

Produce a compact current-state table for W0–W9 with evidence file/test/commit and a blocker column. Check reproducible Cargo dependency path (clipper-sys under ignored build), v3 schema contract, physical IME, full batch automation, and G7 packaging as open gates. Explicitly mark tests you cannot run as NOT RUN or MANUAL REQUIRED.

Before each milestone, create a small task/owner matrix (file globs, dependency/API seam, acceptance, shared resources). Spawn 2–4 subagents where independent work exists, preferably using isolated worktrees; never let separate agents edit the same shared file or native job/document contract simultaneously. Main agent merges/reviews, runs integration regressions and records evidence and errors append-only in PROGRESS.md.

Fix failures rather than hiding/skipping them. Test actual native behavior and preserve the user's original image tester images and .mxpr files. Only gemma4:31b-cloud via Ollama is authorized for live AI calls. Do not change old Python implementation except when essential to oracle/compatibility and scoped.

Proceed with implementation and verification across the planned workstreams as the active Goal permits. Report true blocker/owner acceptance needs without falsely closing the migration.
```

## Optional Codex config (check current installed version)

Place in user-level Codex `config.toml` only after verifying compatibility; the configured cap is a maximum, not a spawn quota:

```toml
[agents]
enabled = true
max_concurrent_threads_per_session = 4
```

Avoid automatically editing an existing user-level config from a repository plan. The user may already have another concurrency limit or active session.
