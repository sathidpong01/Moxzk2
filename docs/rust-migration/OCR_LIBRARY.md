# Reusable retained OCR boundary

`rust/spikes/ocr` exports `moxzk_ocr_spike::{OcrEngine, Block, Line, OcrResult}`.
Its existing CLI remains the development evidence adapter. The library shares
the same Manga Mobile and six Paddle route algorithms, preprocessing, output
guards, DB/quad mapping, OpenBLAS routines and postprocessing. It makes no Python
or subprocess inference calls and downloads no models.

Open `OcrEngine::open(dll, models, route, optional_lapack_dll)` in the worker,
then create a fresh `moxzk_vision_spike::JobCancellation` for each job. The engine
owns the sessions and dictionaries. Paddle retains a lazily opened DB session
between pages and loads only the supplied pinned LAPACK when requested. Runtime
paths, route names and artifact hash policies match the existing CLI.

`recognize(&mut self, &RgbImage, &[Block], &job)` takes borrowed RGB8 plus plain
stable block IDs, bounds, rectangle/quad lines, direction/language/script, and
returns an entirely owned `OcrResult`. Manga and Paddle variants retain their
distinct existing tokens/end-state or lines/confidence/skipped-small-text
metadata. IDs, request order and source coordinates are preserved. Invalid Manga
crops remain explicit invalid/empty records. The application owns route selection,
job admission, persistence and revision-safe apply.

Library calls create no directories, preprocessed tensors, logits dumps or result
files. Manga's `preprocessing_file` is `None`; Paddle's legacy audit filename
strings are empty and detector audit file keys are absent. The CLI supplies an
evidence destination to the same private processing path, retaining its old
filenames/result format for the unchanged independent oracle. Model/session RAM
remains outside the explicit RGB/tensor/line/cache budgets in [P0_OCR](P0_OCR.md).

## Cancellation and proof boundary

The shared `JobCancellation::run` delegates to installed ORT rc10
`run_with_options` using the job's `Arc<RunOptions<NoSelectedOutputs>>`. It
preserves the vision observer and native error chain, returning typed `Cancelled`
when cancellation was observed. Every Manga encoder/init/decoder-step, Paddle DB
and width-bucket recognition call uses this helper. There is no future-drop
substitute or duplicate cancellation runtime.

Checks before blocks/line preparation, between native calls and after owned
materialization prevent partial results escaping. Cancellation can wait for the
current bounded CPU geometry/postprocessing stage. Actual worker completion
acknowledges termination. The app must await that completion before reusing
sessions/buffers and reject stale job/page revisions immediately before apply.
CUDA/DML latency, OCR quality and shutdown integration remain separate gates.

`examples/library_recovery.rs` reads an existing captured RGB request and
independent expected result. It compares owned results exactly after removing
timing/audit filenames, checks pre-cancel rejection, requests cancellation during
ORT execution three times, then requires exact same-engine recovery each time.
It retains failure reports. A source implementation is not a passed runtime proof.

15 October verification passed:17 Rust tests, strict all-target/all-feature
Clippy and the release CLI/example build. Clippy caught one needless borrow in
the extracted Manga crop call; removing the extra reference changes no behavior.
`build/native-ocr-library-regression-02/report.json` replays five Manga cases /
nine blocks and all six Paddle rectangle routes (18 cases /30 valid lines),
with exact preprocessing, tokens/logits, text, confidence and geometry plus six
safe-failure guards. `native-ocr-library-flow-02/report.json` passes12 DB/quad/
vertical flow cases and four guards against the actual source implementation.

`native-ocr-library-regression-01/library-recovery.json` records exact owned
result comparison, pre-cancel rejection, three actual ORT terminate errors
(request to worker completion0.21–0.63ms on this fixture) and three exact
same-engine recoveries. Paddle no-lines/DB now also passes exact owned result,
pre-cancel and three actual native terminate/recovery cycles at4.69–6.35ms:
`native-ocr-library-flow-01/library-recovery-paddle-04.json`.

The first Paddle owned comparison failed by one binary64 unit in a confidence:
the CLI wrote0.9810541272163391, but default serde_json input parsed the adjacent
f64. Enabling its existing `float_roundtrip` feature fixes the evidence boundary
and fractional request reads; a focused exact decimal test protects it. Reports
02/03 retain that failure and diagnostics. The subsequent02 CLI/DB/quad replay
above remains exact; no tolerance or expected confidence was changed. An earlier
Paddle proof invocation used a wrong directory name and its failed report also
remains. GPU profiles, full-page quality and physical UI acceptance remain open.
Shared editor integration is separately verified in P2.
