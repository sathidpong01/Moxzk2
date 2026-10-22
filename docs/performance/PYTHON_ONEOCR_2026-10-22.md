# OneOCR startup decision — 22 October 2026

S6 measured native initialization and process/import startup as the dominant cost, then retained one isolated child per cached Python OneOCR engine. The GUI still never loads the native DLL. On this three-page sample, median page time fell from **1.213 s one-shot to 0.333 s warm** (72.5%); the first reusable call remained **1.209 s**. This is an OCR-only result, not a whole-batch speed claim.

## Inputs and method

Python 3.12.14 x64, installed OneOCR runtime `11.2607.23.0`, Windows. Used the existing `build/python-workflow/run-04/project.mxpr` and its three input image copies, with the saved detection boxes: `01` JPG (2 blocks), `03` JPG (11), `04` PNG (12). The SQLite project is opened with `mode=ro`; owner images/saves and preferences are not written. No model download, network request, translation or GPU inference was run.

`tools/profile_oneocr.py` times PNG encode, subprocess launch to the worker's module timestamp, worker/Pillow imports, OneOCR Python import, image decode, native construction, recognition/cropping/text ordering and response-file read/JSON decode. Both clocks use the same Windows `perf_counter` clock. Interpreter startup and standard-library imports before the module marker belong to process startup. Process teardown/response serialization is an additional residual; medians of separate stages do not sum exactly to the median total.

The baseline launched a fresh process and native engine for each page: three passes, nine calls. The reusable measurement exercised the actual `WindowsOneOCREngine.process_image()` path for ten passes, 30 calls. Warm statistics exclude only the first call, leaving 29 samples. These are repeated local samples, not a latency SLA or chapter-wide p95.

| Baseline stage | Median ms |
|---|---:|
| PNG encode | 78.84 |
| Process/interpreter startup | 128.87 |
| Worker/Pillow imports | 74.29 |
| OneOCR Python import | 12.16 |
| Image decode | 39.72 |
| Native runtime construction | 616.75 |
| Recognition, crops and text ordering | 211.66 |
| Response read/JSON decode | 7.12 |
| Remaining child write/exit time | 56.64 |
| End-to-end PNG encode through response read | **1212.77** |

Native construction alone takes about half the page time; process/import startup adds another ~215 ms. Retaining that work is justified on this sample. PNG encoding and recognition remain per-page work.

| Pass | 2-block baseline ms | 11-block baseline ms | 12-block baseline ms |
|---|---:|---:|---:|
| 1 | 1310.19 | 1260.71 | 1238.85 |
| 2 | 1175.41 | 1212.13 | 1212.77 |
| 3 | 1178.73 | 1209.02 | 1251.75 |

Reusable warm calls ranged **299–409 ms**. All 30 calls used one retained launcher/process tree. The first pass's remaining two calls took 330 ms and 331 ms; exact local per-call evidence is in the profiler JSON rather than rounded comparisons.

## Output and memory checks

Every one-shot and reusable result had the same ordered text list hash and block count for its page, including cross-page interleaving across passes. The hash is SHA-256 over UTF-8 `json.dumps(texts, ensure_ascii=False)`; recognized owner text is not logged in the timing report.

| Page suffix | Blocks | Text-list SHA-256 |
|---|---:|---|
| `01_SJizz.jpg` | 2 | `136b96670e0fd61819ed6cd52bed2b81cbccde452d426535440737c1f796fd8d` |
| `03_SJizz.jpg` | 11 | `81f70ebf47d0619289f38a4d6dcbfc0bd6f276056ad7ced0b827f9a89f22de43` |
| `04_SJizz.png` | 12 | `f0cdcfa0cb9023011b6f6afbb3857ab14bb48ceb3bd4616e18b9baa76d52b47e` |

| Completed three-page passes | Worker-tree RSS MiB |
|---|---:|
| 1 | 149.05 |
| 2 | 152.18 |
| 5 | 153.42 |
| 10 | 153.36 |

RSS sums the launcher and all recursive children, not just the `Popen.pid` process. Measuring only that Windows venv launcher incorrectly showed ~5 MiB; that preliminary measurement was discarded and rerun. After initial allocation, pass-end RSS stayed around 152–155 MiB without page-count-proportional growth in this run. The three-process tree included the Windows launcher/runtime children; shutdown reaped the tree, and the recorded launcher PID no longer existed afterward. This is process RSS, not VRAM or system memory returned by an allocator.

## Lifecycle and rollback

Requests are serialized per engine, each with its own temporary PNG/request/response paths. The child keeps only the native engine between requests; page images/crops/results remain local to each request. Responses are written via a temporary file and replaced atomically so the parent cannot read half-written JSON. Text-list count/type validation completes before any caller block is changed.

The 120-second timeout, native crash and native error all stop/reap the failed worker and raise an error; the next call starts a fresh worker. `cancel()` aborts the current process tree, discards the active result and permits retry. `close()` also permanently rejects new work and is safe to repeat. Windows cleanup uses the built-in `taskkill /T /F` because terminating only a venv launcher can leave a native interpreter child running. No dependency was added to production code.

Factory eviction/project reset/idle/app shutdown must call `close()` before dropping the engine; S3 integrates this into the shared cache lifecycle. Existing batch cancellation still needs to propagate through the normal worker lifecycle; the engine API can stop an active local OCR request immediately when called. The engine does not apply late results after its cancellation check; UI document identity/cancellation checks remain the caller's responsibility.

Rollback: construct `WindowsOneOCREngine(reusable=False)` to launch one native engine per request through the original file-only protocol, with the same timeout/cancel/tree cleanup. Frozen windowed builds automatically default to this fallback, because their redirected `sys.stdin` availability has not been validated. Source Python runs default to reuse. No preference, save-format or model/provider change is required.

## Reproduction and validation

From the repository root:

```powershell
.venv/Scripts/python.exe tools/profile_oneocr.py build/python-workflow/run-04/project.mxpr --repeats 3 --output build/oneocr-profile/oneshot
.venv/Scripts/python.exe tools/profile_oneocr.py build/python-workflow/run-04/project.mxpr --reusable --repeats 10 --output build/oneocr-profile/reusable
.venv/Scripts/python.exe -m pytest tests/test_oneocr_runtime.py tests/test_oneocr_worker_lifecycle.py -q
```

Timing JSON is generated under ignored `build/oneocr-profile/`; the standalone tool requires the existing development `psutil` package for process-tree RSS. Its self-checks reject incomplete results or changed hashes across repeats. The benchmark excludes parent project/image decoding before the OCR API boundary in both modes.

Focused result: **17 passed in 6.86 s**. Tests use actual child processes and a tiny fake native module to cover reuse, simultaneous-page isolation, crash/error/timeout recovery, cancellation and retry, queued-request cancellation, malformed/count/type response rejection, descendant cleanup, repeated shutdown, one-shot rollback, frozen command/default fallback, opt-in profiling and unchanged reading-order/padding behavior. Actual OneOCR equality and RSS were measured separately as above.

Not run: packaged/windowed persistent workers, full desktop/chapter acceptance or system-wide peak RSS/VRAM. Ruff is unavailable in the project venv; no lint success is claimed. Native quality on other pages and hardware remains unmeasured.

## B07 — Windows response sharing lock found by final acceptance

The first final suite run (`build/python-plan/full-suite-final-01.log`) failed `test_close_reaps_idle_worker_and_rejects_new_work` with `PermissionError` while reading the response; 461 tests passed. This was a production reader issue, not the invalid-response fixture: the failing test uses the actual worker and atomic `_write_response`, with only the native OCR module replaced. Three standalone warm-request loops reproduced the same response-read failure without the rest of the suite. The second failed at request index 109. CPython's CRT `open` reported `errno=13` and `winerror=None`; an immediate native `GetLastError()` on the third reproduction returned **32 (`ERROR_SHARING_VIOLATION`)**. The external lock owner/timing was not identified; atomic publication prevents partial JSON but does not establish immediate readability against another Windows handle.

The reader now treats only Windows native sharing/lock violations **32/33** as an unfinished response read and polls within the existing request deadline. Cancellation, worker exit, timeout and worker cleanup checks remain active. It clears the actual Windows last-error value immediately before reading, preventing an ordinary `PermissionError` from being mistaken for a stale sharing code. Other permission failures, malformed JSON, incomplete results and native errors still raise; there is no new timeout setting or retry of OCR inference.

Deterministic regression: publish JSON through the actual atomic writer, hold it with a real `CreateFileW` handle using share mode zero, and call the actual `_request` in another thread. Release/timeout/cancel cases all failed before the change with the same `PermissionError`. After the fix, release returns the expected text; timeout/cancel/worker-exit still fail through their respective paths and clear the worker. Separate tests prove an ordinary permission error with a stale native sharing code and explicit access denied (`winerror=5`) both propagate on the first read attempt. The invalid-worker fixture now publishes its raw payload atomically too, matching the real protocol while retaining intentionally malformed JSON/type/count cases.

Validation command:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_oneocr_runtime.py tests/test_oneocr_worker_lifecycle.py -q
```

Result after B07: **23 passed in 6.42 s**. Three fresh pytest processes each passed all **20 lifecycle tests** (7.89 / 7.66 / 7.13 s). A standalone actual-worker stress run passed **2,000 warm requests in 40.813 s** through the fake native module, verified every per-request text value, and explicitly checked launcher/descendant shutdown. This is file/pipe/process validation, not another native OCR performance or AI/GPU run. An earlier 2,000-request stress run passed response checks but its ad-hoc generator teardown skipped the fixture's post-yield close; that teardown result is excluded from cleanup evidence and was rerun with explicit `engine.close()`.

The earlier failed full-suite run remains a failure in the acceptance record. A later full-suite rerun is required before S7 completion; this focused result does not relabel the old failure.
