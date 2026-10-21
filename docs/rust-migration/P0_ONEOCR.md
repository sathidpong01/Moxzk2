# P0 native OneOCR evidence

12 October 2026. Scope follows [USAGE_SCOPE.md](USAGE_SCOPE.md). Implementation:
[rust/spikes/oneocr](../../rust/spikes/oneocr/README.md), standalone native Windows
helper. **G3 is partial**, not a release/installer approval.

## ABI, image behavior and artifacts

The implementation was checked against installed `oneocr 1.0.12` ctypes source
and the current Moxzk `oneocr_worker.py`/`oneocr_engine.py` call path. The owner
flow consumes ordered line text; word/confidence/image-angle APIs are unused and
were not bound. X64 image ABI is 32 bytes, step offset 16, pointer offset 24;
bounding rectangle is eight f32 values / 32 bytes. Calling convention is Windows
`system`, native handles/results are released before DLL unload.

The Python SDK comment says BGRA, but `recognize_pil` actually preserves RGB order
then appends alpha. Native input matches these observed bytes and image `type=3`.
This is parity evidence, not an official native channel-format specification.
Native code matches minimum 50×50 centered white padding, clipping, request-box
order, top/left line sorting and reversed vertical ASCII correction. Zero-area
crops pad white; reversed/outside bounds fail. Model errors fail explicitly;
the Python SDK sometimes silently returns empty output on native errors, which
the port deliberately does not reproduce.

Local active runtime is Microsoft.ScreenSketch **11.2607.23.0 / X64**. All three
cached artifacts match SHA256 of the locally installed WindowsApps package:

| Artifact | Bytes | SHA256 | Authenticode on cached file |
|---|---:|---|---|
| oneocr.dll | 40,680,288 | `4664609b6f4a7fa1c7c570009c0572ec6fce1ea926fba6abd48d950bd19d103c` | Valid, Microsoft Corporation |
| oneocr.onemodel | 58,446,000 | `f6cef38b839012cd824abf8b854ee9fa4f87d4c5265440661d66b23f4fab5155` | UnknownError, no signer (not a signed PE artifact) |
| onnxruntime.dll | 15,204,152 | `ff08c3c2310adb16840abd9edf90b8176c8b2a6df79711a33bb91a18f19c3cfe` | Valid, Microsoft Corporation |

This OneOCR runtime DLL is distinct from the application's general ONNX Runtime
1.30.0 DLL. Isolated workers load the matching local OneOCR dependency through
restricted Windows DLL search flags, avoiding process-wide path changes. Current
package discovery/signature checks remain in the Python reference; they still
need a Rust installer/runtime-manager implementation. The
[SDK repository](https://github.com/AuroraWright/oneocr) describes requiring three
Snipping Tool artifacts; its installed package declares MIT. Neither fact proves
Microsoft artifact redistribution rights. No model/DLL distribution or licensing
permission is asserted, and no model download was performed.

## Real native comparison

`verify_native_oneocr.py` ran the release executable against the Python SDK and
Moxzk crop/reading-order reference on the same pixels and artifacts. Output is
local `build/oneocr-native-01/report.json`; detailed text and inputs stay ignored.

| Case | Crops | Lines | Text and rectangle result | Native startup + crop inference ms |
|---|---:|---:|---|---:|
| English colored synthetic | 3 | 1 | exact | 872.075 |
| Thai colored synthetic | 3 | 1 | exact | 1,462.849 |
| Japanese synthetic | 3 | 1 | exact | 2,114.469 |
| Korean synthetic | 3 | 1 | exact | 1,063.921 |
| Midnight-00 JPEG top crop | 1 | 3 | exact | 1,212.777 |
| Midnight-01 JPEG top crop | 1 | 23 | exact | 1,450.071 |

**6 cases / 14 crops / 30 lines passed**, including native line order and every
bounding-rectangle float. Synthetic language strings were recognized as drawn;
small blank crops and zero-area crops remained empty. These timings include
initial model loading; they are not comparative speed/RAM benchmarks. Two bounded
natural page crops do not establish full corpus, vertical Japanese/rotated text,
all fonts/languages, or handwriting quality.

The corpus passed again after the final exclusive-result-write and mutable-engine
changes: `build/oneocr-native-03/report.json` has the same artifact, pixel and text
hashes and exact rectangles for all six cases. The intermediate run is also saved
at `build/oneocr-native-02/report.json`. Final checks passed: `cargo fmt --check`,
10 Rust tests, Clippy with warnings denied, release build, and 5 Python oracle/runtime
tests. The oracle's negative geometry test changes one rectangle float while
keeping text and line counts equal, confirming that geometry drift fails.

## Lifecycle, failures and build correction

The 13 October lifecycle continuation removes the spawn-to-job-assignment window.
`CreateProcessW` uses `CREATE_SUSPENDED`, extended startup information and
`PROC_THREAD_ATTRIBUTE_JOB_LIST` to assign the kill-on-close job during creation,
before resuming the primary thread. Handles are non-inheritable. Owned process,
thread and job handles cover both before-resume and after-resume errors; dropping
the guard closes the job and waits for exit. Job termination includes descendants.
This is Windows 10+ behavior checked against installed `windows-sys 0.61.2` source
and Microsoft's [process creation](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw)
and [job-list attribute](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute)
contracts, without a fallback to uncontained startup.

`process::Worker::wait` accepts a caller cancellation closure, polled every 25ms;
timeout/cancellation terminate the job and wait for worker exit before returning
distinct outcomes. A fixed 120s public supervisor deadline remains. Exit waits
are bounded at five seconds; wait/termination API errors fail explicitly, while
Drop provides best-effort cleanup when propagating another error. Tests use real
sleeping Windows processes to prove timeout/cancellation, job close, abrupt forced
termination, subsequent successful process startup, and early errors before/after
resume. `IsProcessInJob` plus the primary thread's suspension count are checked
before resume. These tests do not claim native DLL fault or OS-failure injection.

The release executable passed exact OCR again in `build/oneocr-native-04/report.json`
and `build/oneocr-native-05/report.json`: **6 cases / 14 crops / 30 lines**, identical
artifact, input and text hashes to run 03, with every rectangle exact. Run 05 also
used the oracle's `--lifecycle` checks: forced death of the actual native worker
and forced death of the actual supervisor during 1000-crop requests. In both cases
the child exited, no `result.json` was published, and a fresh native OCR request
matched all three English crops/one line/rectangles exactly. Both failed supervisor
invocations returned exit 1. psutil is development-only process inspection.

Final continuation checks passed: format, **14 Rust tests**, Clippy with warnings
denied, release build and **5 Python oracle/runtime tests**. Two intermediate
implementation failures were corrected before these checks: an edit left an
incomplete test attribute (parse error), and a raw structure pointer needed an
explicit pointee type (E0282). Neither failed build was counted as a passing check.
Cancellation is currently a native process-module seam; the CLI uses no cancellation
source. Queue cancellation, stale revision rejection, automatic retry/checkpoints,
DLL-internal crash/leak stress and application recovery remain broader G8 work.

Malformed native requests were executed, not merely inspected: missing artifacts,
path traversal, wrong RGB byte count, reversed crop and existing output directory
all returned exit 1 and produced no `result.json`. Native DLL errors are propagated
through worker exit. Resource cleanup is covered by ownership/drop plus a
release-on-error unit check; DLL-internal crash/leak stress testing remains open.
The internal worker's exclusive result creation was exercised with an existing
sentinel file: exit 1 and sentinel bytes preserved. A zero-box request returned
explicit empty arrays without loading fake artifacts, validating publication
without requiring native inference in that specific check. These checks produced
no new build/test errors; earlier linker failures and their correction follow.

An actual build error was found and fixed: adding Windows job-object APIs through
`windows-sys 0.61.2` to the original bundled GCC / LLVM dlltool setup built an
executable that crashed before tests with `0xc0000005` / DEP import-thunk fault.
Full LLVM-mingw clang/LLD resolved it. Clang initially lacked GCC support libraries,
then mixed CRT search order caused unresolved `__p___initenv` / `_crt_atexit`.
The tested environment puts LLVM msvcrt libraries first and Rust GNU
self-contained GCC support second. Exact commands are in the spike README;
errors were neither suppressed nor represented as passing tests.

Static release PE imports contain only Windows DLLs (bcryptprimitives, KERNEL32,
msvcrt, synchronization API set, WS2_32, ntdll, USERENV); no CPython/Qt/pthread DLL
appears. Dynamic OneOCR dependencies remain native. This host still contains
Python; this is not G7 clean-machine validation or transitive-license approval.

G3 remaining: final engine integration/runtime install/version compatibility,
complete retained OCR corpus, application job integration and crash/leak/cancel
stress, artifact terms and clean-machine native dependency verification.
