# Codex Goal — Moxzk V2 Native Rust Migration

> Copy the text below into the **active thread's `/goal`**. A markdown file in the repository is not itself an active Goal.

```text
/goal Finish the Moxzk V2 native Rust migration against the actual repository HEAD following docs/rust-migration/PLAN.md §0 and docs/rust-migration/USAGE_SCOPE.md. Begin by reconciling PROGRESS.md, active changes, implementations, tests, and blockers; preserve verified work and continue incomplete work without restarting.

Completion requires all in-scope W0–W9 deliverables and mandatory G1/G3/G4/G5/G7/G8 gates (conditional G6 only for required legacy data) backed by real commands, relevant fixture comparisons, interactive Windows IME tests, applicable CPU/GPU device evidence, legacy v1/v2 -> canonical v3 save/reopen without data loss, full normal-page detect/OCR/clean/translate/manual-edit/export workflow, edited-images-only ZIP, no-Python Windows installer checks, and owner acceptance. Never equate build/unit pass or estimated progress with completed migration.

Iterate on each failure by reproducing, fixing the root cause, testing again, and recording evidence and blockers in PROGRESS.md; never hide, skip, weaken tests, falsify results, drop unknown project data, or overwrite owner assets. Preserve existing layout/tool locations while allowing PhotoCraft-inspired Rust UI design and keeping proven rendering. Live AI testing is allowed only through Ollama gemma4:31b-cloud; use offline fixtures for other providers/models and read-only image tester inputs.

At each milestone assess independent work, proactively delegate bounded non-overlapping tasks to 2–4 subagents when beneficial, use isolated worktrees or single-writer ownership, serialize shared GUI/Ollama/GPU/settings resources, and have the primary agent integrate/retest. Do not spawn agents simply to meet a quota or allow concurrent edits to shared contracts. Continue to the next verifiable workstream while active and within budget without asking for routine permission. If genuinely blocked or budget-limited, report precise blockers, tested evidence, safe next action and any owner input needed; do not mark the Goal completed.
```

**Note:** The Goal is thread-scoped and bound by Codex's continuation/budget/permission controls. Subagents are conditional on useful independent work; more agents cannot ensure faster builds when shared compiler/GPU resources contend.
