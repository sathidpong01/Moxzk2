# Moxzk Rust Workspace Rules

## Build and Test Artifact Hygiene (Latest-Only Rule)

- After any build, packaging run, or real/live test run, delete superseded build outputs, old packages, temporary staging directories (`.work-*`, `worker-publish-*`), and superseded test-run dumps.
- Keep ONLY the latest verified package under `artifacts/windows/Moxzk-Rust-*`, the latest verification logs, and minimal reusable test fixtures (`artifacts/ocr-worker-cli`, `artifacts/detect-review-proof`, `artifacts/clean-worker-cli`, `artifacts/ocr-readers-cli`).
- `packaging/build.ps1` automatically prunes older `artifacts/windows/Moxzk-Rust-*` folders and removes its temporary `.work-*` staging directory after verification succeeds.
- Keep `.env` local and gitignored; never print, log, or commit API keys.
- Push to remote only when explicitly instructed by the owner.
