# Retained page processing library

This native Rust library uses the existing VisionSession/image/imageproc runtime.
It returns plain owned TextBlocks, masks and cleaned pixels; it does not own Qt,
project persistence, translation or a subprocess worker. See the measured scope
and remaining gates in [P5_NATIVE_PIPELINE](../../../docs/rust-migration/P5_NATIVE_PIPELINE.md).

- `detection::detect_page` uses a caller-owned detector session and cancellation job.
- `masks::block_mask` / `generate_mask` implement retained automatic mask policy.
- `masks::fast_bubble_cleanup` returns owned RGB, residual mask and successful count.
- `clean::clean_page` applies retained fast/adaptive full-or-patch policy and
  returns owned RGB patches. Its inference callback opens a model only when
  residual pixels need it; the editor reuses VisionSession for that callback.

Use the portable GNU/LLVM/CMake/Ninja environment already required by the vision
spike, with one Cargo job. Check fmt, tests and all-target Clippy with warnings
denied; build examples with `cargo build --release --examples --locked --offline`.
The `detect` and `masks_oracle` examples are development comparison entry points,
not application subprocess workers. Python helpers provide independent source
results only during development. They make no model downloads or live LLM calls.

Every public masks function takes a final `cancelled: &dyn Fn() -> bool` argument.
Pass a worker-owned AtomicBool read (or the parent's combined stop/job predicate);
this CPU stage requires no initialized ORT runtime or RunOptions. Oracle callers
pass `&|| false`. A cancellation returns the existing typed
`moxzk_vision_spike::Cancelled` in the error chain and publishes no partial owned
result. Checkpoints precede work/allocation, cover rows/chunks/component traversal
and run between blocks. The caller still joins the worker and checks job/page
revision before applying a completed result. Never reuse a cancelled job token.

`masks_cancel` is a development-only worker cancellation/recovery proof. It signals
after128 checkpoints have already been reached, requests cancellation from its
parent thread, joins the worker and verifies typed error, immutable input and
exact subsequent mask/fast-clean bytes. It initializes no inference runtime.

Explicit Detect/OCR/LaMa/AOT editor apply/cancel flows now pass separately;
heuristic lines and full batch orchestration remain. Production peak-memory budget is unmeasured. Do not treat
these standalone examples as the complete Detect/OCR/Clean user flow.
