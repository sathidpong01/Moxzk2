# Native translation image input — 17 October 2026

Settings → LLMs restores **Provide Image as Input to AI**, disabled by default,
using the original `llm/image_input_enabled` preference. Save persists it.
Ollama checks the exact selected model through `/api/show` before image encoding;
models without `vision` retain text translation. Discovery failures remain errors.
Known nonvision selections disable/uncheck the control; editing the connection or
model invalidates that advisory UI state. Gemini and Custom remain available.

The native current-page snapshot uses the displayed persisted history baseline
plus image patches, excluding translated lettering and repair/brush overlays.
It keeps page coordinates and stable `block-X` identities. Layout and detail use
the complete request before batching, including source context for protected
manual translations; manual ownership still controls which translations apply.

The owned translation worker encodes a full-page JPEG at quality 75. Ollama also
receives a PNG detail sheet: padded/clipped crops, up to three 320×264 tiles per
row, Pillow-compatible Lanczos, and stable identity labels. Labels use native
Tahoma 18px; their glyphs intentionally differ from Pillow's bundled font.
Gemini receives JPEG `inline_data` before text. Custom receives one JPEG data URL
after text. Only Ollama receives the detail sheet. No Python runtime is involved.

The existing Qt image boundary now allows worker-owned QImage painting/encoding
after the GUI application exists. QWidget access and GUI creation remain on the
main thread. The worker joins before that application is destroyed.

Encoded pixels are ephemeral, excluded from project/settings/action JSON. Plans
borrow an image payload rather than copying base64 per batch; cache identity
includes the image/layout digest. Raw images never become cache keys. Text keeps
its existing 64 KiB HTTP bound; image requests have a separate 20 MiB bound,
with at most 12 MiB of encoded image assets and 180 detail crops. Exceeding a bound
returns an actionable error; crops are never silently omitted. Source capture
errors are deferred until a vision request actually needs them, so they cannot
break nonvision or manual-only no-op translation. Capturing the source raster
still takes place on the UI thread because the retained compositor owns Qt state.

## Evidence and errors

The synthetic fixture deliberately has different original, selected-history and
current-image blobs, a patch, a repair stroke and existing lettering.
`verify_native_editor_images.py` independently compares the actual HTTP images
against the retained Python compositor, JPEG75 pixels and Pillow crop resizing.
It checks all four source block identities/geometry and native label placement.
The ordinary translation oracle also checks manual/legacy ownership, undo/redo,
cache rebind, failure/cancel/stale atomicity, Python project reopening, SQLite
integrity, PNG and selected ZIP pixels, and unchanged source/seed hashes.

Preserved failures during this checkpoint:

- Initial App test startup selected an older staged DLL through PATH and failed
  with `STATUS_ENTRYPOINT_NOT_FOUND`; placing the freshly built DLL first fixed
  startup. No test was suppressed.
- Strict Clippy rejected a nested image-crop condition; it was simplified and
  checked again without an allow attribute.
- The first image fixture used textual image reference IDs. Native image checks
  passed, but the original Python reader rejected those IDs during reopen.
  The fixture now uses unused numeric IDs and the entire oracle was rerun.
- The live model returned complete translations inside a `json` Markdown fence.
  The old Rust parser rejected that response. The shared decoder now accepts one
  complete plain/JSON fence, matching a retained source behavior, while rejecting
  prose, nested/truncated fences and invalid fields/IDs/order/incomplete results.
  The parser regression initially attempted private-field access; the test now
  compares the public serialized result without changing the result API.
- A development live proxy initially rejected an empty `Bearer` header before
  forwarding any real request. Its guard now permits only absent/empty bearer
  credentials; it never forwards credentials or other model names.

Final `native-editor-images-stage-04` passes Translation67/App24 tests and strict
Clippy, `native-editor-images-proof-04`, Settings regression02 and owner regression02.
`native-editor-images-live-04` also passes the real two-image flow using only
Ollama `gemma4:31b-cloud`; the observed response still contains its JSON fence.
The hidden `--self-test-images` route uses only a loopback mock. The hidden
`--self-test-images-live` route fixes the model tag and may use a loopback proof
proxy through `MOXZK_TRANSLATION_TEST_PORT`; it is not an end-user setting.
Exact hashes and all live attempts are recorded in PROGRESS.md.
This checkpoint does not close story memory/review, multi-page image translation,
physical Windows input, GPU, installer or full owner-acceptance gates.
