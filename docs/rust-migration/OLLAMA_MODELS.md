# Native Ollama model controls —16 October2026

The native editor now restores the original workspace header AI Model selector,
synchronized with Settings LLMs. Ollama remains editable in local/cloud/remote
modes; Custom shows its configured model and Gemini shows its provider, read-only.
The header position, focus policy and behavior come from controller.py:347 and
app/ui/main_window/builders/workspace.py:147, not a new standalone model screen.
Explicit toolbar choices persist only llm/ollama/model, as the original setter
does; refresh/synchronization does not write preferences or credentials.

## Implemented flow

- Settings LLMs has Refresh Models, Pull Model, Cancel and a plain-text status.
  Pull is hidden for direct cloud. Refresh retains typed selections, lists model
  metadata and reads the chosen model's capabilities. Empty selections inspect
  the first returned model, while empty lists succeed without a show request.
- The existing native reqwest/Tokio transport handles GET /api/tags,
  POST /api/show and streaming POST /api/pull. No new dependency or Python binding.
  See [Ollama's primary API contract](https://github.com/ollama/ollama/blob/main/docs/api.md).
  Tags accept model-first/name-fallback, both fields, and omitted size/digest;
  supplied fields remain bounded and typed. No generation happens during refresh.
- Each model job owns one thread/runtime and coalesces numeric progress into one
  slot. Pull requires terminal success and then refreshes the catalog. Ordinary
  metadata is capped at1MiB; pull progress is bounded to64KiB/line,100000 events,
  64MiB total and a one-hour deadline. Model weights are downloaded by Ollama,
  not accumulated in the application's progress buffers.
- Cancel or edits to connection/provider/key/model/deadline invalidate the old
  request ID, drop its HTTP stream and wait for the owned job to join before
  re-enabling requests. A newer request cannot receive old metadata. Closing the
  editor uses this same cancellation handshake. No page/document is needed.
- Credential-bearing model requests stay outside frame/action traces. Status,
  capabilities and catalog metadata use a small synchronous main-thread C ABI;
  progress does not rerender the page or replace pending text/IME state. Selected
  catalog digests feed model_revision so same-tag model updates invalidate drafts.
  Error/progress body strings are discarded in favor of sanitized messages.

## Evidence

Translation57 tests and strict Clippy pass:11 model tests plus retained46.
Coverage includes actual loopback metadata/show, blank selection/list, naming
variants, bounds/status/auth/malformed bodies, split/truncated/error progress,
streams over1MiB, socket cancellation and immediate same-transport recovery.
App19 release tests/strict Clippy pass, including four owned model-worker tests.
Native Qt builds with warnings as errors.

`native-editor-models-02` exercises actual buttons and the toolbar through the
App worker/transport against a deterministic loopback fixture:10 model HTTP
requests, typed choice preservation, metadata/digest/capabilities,404 sanitization,
pull→refresh, in-flight progress→model edit→cancel acknowledgement→refresh recovery,
pending source composition, and original header/Settings scroll accessibility.
The independent helper checks exact HTTP sequence, terminal IDs/statuses,
model-only toolbar persistence and absence of secrets/provider body text in
traces. The following translation flow retains source codec, canonical/rendered
ownership, cache/fail/cancel/stale, undo/save/reopen/PNG/selected-ZIP checks.
Models01 is an earlier passing build without the final Settings-scroll assertion.

Final stage02 also passes:

- native-editor-models-settings-regression-01 (QSettings/WinCred/global rules).
- native-editor-models-languages-regression-01 (two pages/languages/stale/layout).
- native-editor-models-owner-regression-01 (88 pages; same edited-copy hash
  1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb;
  exact source compositor PNG/selected ZIP; original hashes unchanged).
- native-editor-models-live-01: one synthetic two-block request to exact
  gemma4:31b-cloud through local Ollama. Native exit/capture, undo/redo, source
  codec/session/integrity/PNG/selected ZIP checks pass. execution-note.json binds
  input and executable hashes. This run does not prove a fresh daemon launch;
  launcher handle inheritance remains covered by its existing offline proof.

Frozen stage02 App SHA256:
5218f82eea4dc212bb84bc65ac84826904fbcb08a5e2a3d37f09aabeb19d9328.
Native bridge SHA256:
a54fbe5d4c33507ce7518f49decd4e5ea2e6dc8fa88fdb466fbf300ee97b80d0.
The complete inventory has33 files/13 native PE files, no Python/PySide imports.
The standalone text CLI remains the earlier text-component build; it does not
contain the new editor/model controls. Hidden tests do not load/write production
QSettings/WinCred values; local Ollama uses its normal sign-in for the permitted
cloud model.

## Errors and open work

Initial App strict Clippy rejected a collapsible nested progress guard; collapse
it and rerun strict Clippy successfully, without adding an allow. The toolbar's
immediate model-only persistence was found during the controller trace and
restored before GUI acceptance; refresh remains non-writing. No failing model
GUI assertion was waived and no real pull/model download was performed.

Real model-list/direct-cloud/remote/pull acceptance, physical focus/IME and
close-interaction checks remain open. Gemini connection indicators/tests,
image/story controls, other Settings/panels/tools, batch/GPU/recovery/installer
and full owner/corpus acceptance also remain in the original migration scope.
This checkpoint completes these model-control paths, not the full migration.
