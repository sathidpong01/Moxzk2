# Owned native detection and OCR worker

`src/processing_job.rs` contains one `std::thread` worker for page detection or
OCR. Its interface is `ProcessingJob::spawn(ProcessingInput)`, `cancel()` and
nonblocking `poll()`. `Operation::Detect { model }` uses the existing detector;
`Operation::Ocr { engine, models, blocks, lapack_dll }` uses the retained OCR
library. `ProcessingOutput` returns either `Detected(Vec<TextBlock>)` or the full
owned `Recognized(OcrResult)` including engine-specific metadata. No result is
flattened into a lossy shared DTO.
Input owns RGB8 pixels plus explicit DLL/model paths. The unchanged
`ProcessingStamp { project_epoch, page_key, revision }` accompanies completion;
the UI must compare all three against its current document before applying a
result, and must maintain at most one live job. The module never owns Qt or
document objects, applies results, downloads assets, or starts a subprocess.

The selected branch opens a retained detector `VisionSession` or `OcrEngine`,
then calls the shared private `publish_token` helper to create fresh
`JobCancellation` only after runtime initialization and publish its clone.
It calls existing `pipeline::detection::detect_page` or
`OcrEngine::recognize(&image, &blocks, &job)`. The image, blocks, paths and engine
are worker-owned; both branches drop their native session/engine and input
buffers before Done. This adds one operation match, not another queue or worker.
An atomic flag records an
earlier UI cancellation, including cancellation while session-open is running.
The worker checks before opening, after initialization and after processing;
the native token and existing pipeline checks cover inference and intervening
processing. A cancelled parent always suppresses an otherwise successful result.
The first UI-side native cancellation error is both returned by `cancel` and
retained as `completion.cancellation_error`; repeated requests do not repeat
the native cancellation attempt. A worker-side initialization cancellation
failure remains the processing error.

A bounded channel holds exactly two events: Ready(token) and Done. Both use
nonblocking sends; the JoinHandle owns the actual completion, so abandoning
polling cannot lose its result/error or block a send. Done is emitted only after
the owning processing closure returns (including unwinding); its session,
image and scratch buffers have been dropped. `poll` ingests events and joins
only after `JoinHandle::is_finished`, returning completion once. Panic messages
become processing errors; Rust abort/OOM and native process faults cannot be
recovered by `catch_unwind`.

Drop sets cancellation, then receives the possibly late Ready event and forwards
native cancellation before joining. This covers the interval in which the UI
stops polling while session-open/inference begins. Ordinary cancellation stays
quiet; otherwise-unconsumed processing/panic/cancellation failures are printed
to stderr. Keep/drop the job **before Qt/runtime shutdown**, including early
return paths. Drop is deliberately blocking to avoid detaching a worker or
unloading dependencies beneath native code. Session/DLL open cannot be
interrupted, nor does ORT promise immediate kernel termination; closing the app
may therefore wait. UI polling never waits for the thread itself.

Private closure-based tests require no model or runtime: they cover cancellation
before processing release, repeated cancel, unchanged stamps and suppression,
panic conversion, no completion before processing-owned resources drop, and
joining owned resources when polling stops. This seam is private and does not
add another production processing abstraction. Native Ready/cancel/error paths
still require an actual ORT integration check.

Historical detection-only integrated checkpoint: five app tests (four worker, one saved-language regression),
rustfmt, strict release all-target Clippy and release build pass. The hidden Qt
event loop now drives the actual cached detector through apply, undo/redo, dedup,
same-turn cancel and stale revision rejection; synthetic and authorized Midnight
fixtures pass with five/11 regions and nine independent saved-data/export checks
each. See P2_NATIVE_EDITOR. This is not proof of mid-inference UI cancellation,
late-Ready native shutdown stress, DLL faults, GPU timing or full OCR/clean jobs;
existing Vision cancellation tests cover the narrower actual CPU ORT termination.

The shared worker is now integrated with atomic document OCR application.
The editor captures only empty-source regions by stored index and expected ID;
unique per-job IDs also support legacy nil/duplicate stored IDs. Result count,
identity and geometry are checked before creating one document undo batch.
Manga updates source text only; Paddle supplies its owned source-line metadata.
Existing source text, translations, rendered manual HTML/styles and AI baselines
remain protected. Test traces record requested indices only in hidden selftests.
Busy polling/IME preedit protection and cancellation/stale rejection use the
same path as detection. P2 records actual GUI and independent source checks;
the OCR library separately proves CPU Manga and Paddle ORT termination/recovery.
Session-open shutdown, native DLL faults, GPU behavior and full cleaning remain
separate gates.
