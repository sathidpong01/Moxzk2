# Optional GPU for Clean — 23 November 2026

The owner authorized optional CUDA for the operations that improved in the local CPU/CUDA trial: LaMa Clean and mask suggestion. Local Latin OCR and the INT8 page detector remain CPU processors. There is no new translation provider, Python dependency, release identity or project format.

## Owner flow

Open Settings → Local. The GPU section reports readiness and total VRAM. On a supported NVIDIA machine, Install GPU support downloads the optional runtime; after verification and an actual CUDA convolution self-test, Enable GPU becomes available. Check it and Save. Cancel retains the existing preference. The default is off. Turning it off stops the GPU worker and releases its native resources. Model downloads (LaMa/Detect) retain their existing separate controls.

The download is approximately 842 MiB and currently installs about 1.06 GiB outside the app under `%LOCALAPPDATA%/Moxzk/Avalonia/gpu/ort1.29-cuda13-cudnn9.16-1`. This leaves the main installer CPU-only. Archives are discarded as components finish installing. The app does not require or install CUDA Toolkit, alter system PATH or install a driver. A compatible NVIDIA driver must already be present; the Settings driver button opens NVIDIA's official download page. Unsupported hardware, old drivers, insufficient free VRAM for the self-test, missing/corrupt files or a failed CUDA probe keep the switch disabled and CPU available.

The current runtime requires Windows x64, ONNX Runtime managed 1.29, NVIDIA compute capability 7.5+, driver 580+ and at least 2 GiB total VRAM. Readiness also requires enough currently free VRAM. These limits describe this pinned runtime, not every CUDA version or NVIDIA GPU. Hardware selection prefers the supported adapter with most free VRAM; PCI bus identity maps that adapter to CUDA and NVML. Multi-adapter behavior has controlled policy checks but has not been accepted on physical multi-GPU hardware.

## Runtime and failure boundary

The parent app keeps the CPU ONNX native library. The same app executable has a non-UI `--gpu-worker` role that loads the verified GPU library in a separate process. Its search path contains the add-on, app and Windows system directories; CUDA Toolkit/cuDNN environment hints and Google development credentials are removed. A packaged/self-contained app uses the same role and needs no separate worker executable or .NET installation.

The worker keeps one native model resident at a time. Switching between LaMa and mask releases the previous model; repeated work with the same model remains warm. Requests are serialized and use bounded length-prefixed messages. Original crop pixels and resolution are retained. Replies must match crop dimensions, binary masks remain within the source region, and accepted patch alpha must remain inside the submitted mask. Processing/encoding/validation stays off the UI thread. Existing caller-side page/revision, manual-edit, Stop, preview acceptance and Undo protections still own publication.

The worker reads current free/total memory through the installed driver's NVML API before every crop. Clean and mask share one bounded allowance instead of splitting it in advance. The allowance is 85% of free memory after 128–384 MiB headroom, rounded down to 32 MiB, capped at 5 GiB and requiring at least 256 MiB. This is an arena limit, not an allocation or reservation. Warm sessions account for observed resident allocations; a larger job can recreate its arena when more free memory becomes available. Clean estimates include a 256 MiB base plus dimensions; mask uses a 192 MiB estimate. A crop outside the allowance releases cached models and runs at original resolution on CPU. CUDA allocation failures also release models and retain readiness for later smaller jobs. No automatic image reduction is used. CUDA arena limits do not cap every driver allocation, so safety headroom, estimates and worker isolation remain necessary.

Stop kills the current worker and propagates cancellation; it does not start replacement CPU inference for a cancelled request. Worker death, native loading/processing failure, invalid reply or timeout disables GPU for this session and retries the still-current uncancelled operation on CPU. Explicit Recheck can recover it. Low-memory routing for one crop retains the option for later smaller work. Closing the app or disabling GPU kills the worker; it also watches parent-process exit to avoid orphaned GPU work.

## Download integrity and licensing

`GpuAddon` pins public HTTPS archives by exact size/SHA-256: Microsoft ONNX Runtime GPU Windows 1.29.0; NVIDIA cuDNN 9.16.0.29 for CUDA 13; cuBLAS 13.1.0.3; CUDA runtime 13.0.96. Only named Windows x64 DLLs are extracted to a staging directory. Publisher licenses are retained. Individual DLL hashes are recorded and rechecked before use. A complete verified staging directory replaces the prior version; interrupted or bad downloads retain the prior installation. No GPU NuGet native package enters the base application dependency graph.

Publisher references: [ONNX Runtime CUDA requirements](https://onnxruntime.ai/docs/execution-providers/CUDA-ExecutionProvider.html), [NVIDIA CUDA redistribution catalog](https://developer.download.nvidia.com/compute/cuda/redist/redistrib_13.0.2.json), [cuDNN redistribution catalog](https://developer.download.nvidia.com/compute/cudnn/redist/redistrib_9.16.0.json).

## Validation

The adaptive shared-pool update and a real 4 GiB GTX 1650 trial are documented in [reading and adaptive VRAM verification](reading-and-adaptive-vram.md). That trial includes original-size 1024×1024 CPU fallback followed by successful smaller GPU work; current free memory is sampled rather than reserved in advance.

Focused controlled checks exercise budget scaling/reservation, unsupported capability/driver, bounded/malformed messages, verified installation, corrupt/cancelled downloads retaining existing files, worker failure to real CPU mask processing, invalid output rejection, low-memory routing, cancellation and real Settings Save/Cancel/disabled controls. They make no Google requests.

Real validation installs the exact archives and verifies every DLL. The local GPU check uses the production client/worker with Toolkit paths and environment hints removed. It runs real Clean and mask on School Festival imagery, including readable dialogue and 512×512 crops, checks the GPU path was actually used, cancels/restarts, deliberately kills a worker during Clean and verifies real CPU completion, then explicitly rechecks readiness. A separate check launches the self-contained published executable in worker mode. The parent retains its CPU provider.

Commands:

```powershell
dotnet build Moxzk.slnx -c Release --no-restore -warnaserror
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --gpu-checks artifacts/gpu-feature/checks
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --gpu-live artifacts/gpu-feature/live
dotnet publish src/Moxzk.Desktop/Moxzk.Desktop.csproj -c Release -r win-x64 --self-contained true --no-restore -o artifacts/gpu-feature/publish -warnaserror
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --gpu-published artifacts/gpu-feature/publish/Moxzk.Desktop.exe artifacts/gpu-feature/published-live
```

The live/published checks require an installed verified add-on, the pinned LaMa and compatible hardware. Controlled checks remain usable on CPU-only machines. Ignored evidence lives under `artifacts/gpu-feature/`; earlier comparative timings/profile placement are under `artifacts/cuda-trial/summary.json`. Native desktop interaction, clean-VM/driver installation, a physical low-VRAM or multi-GPU machine, maximum-size performance and a public installer/release are not claimed. Computer Use was not used.

Executed results on this GTX 1650 / 4 GiB machine:

- Release build: zero warnings/errors. Full smoke with actual installed detector/OCR/LaMa: exit 0 (`full-smoke.log` / `.exit`). Final GPU/Settings checks and five-stage automation were repeated after the final recheck/draft-state adjustment and passed (`final-checks.log`, `final-automation.log`).
- Real installation from all four exact pinned archives and per-DLL verification passed. The production HTTPS download path was separately exercised against NVIDIA's pinned 2.8 MB CUDA-runtime archive (`download-check.log`), avoiding another complete download during the installation repeat.
- Final self-contained published worker passed with CUDA Toolkit PATH entries and CUDA/cuDNN environment hints removed: all four School Festival pages, 512×512 Clean, a non-square readable English crop with 26,016 proposed mask pixels, Stop/restart, deliberate worker termination → real CPU completion, explicit recovery and a CPU-only parent (`final-published-live/result.json`). One observed 512×512 preview was 9.07 s including startup and 0.87 s warm; these are individual integration observations, not a new repeated benchmark.
- The self-contained CPU payload is 245,786,835 bytes uncompressed; a development ZIP is 95,001,384 bytes (about 90.6 MiB). It contains zero cuDNN/cuBLAS/CUDA-provider files. The add-on is 1,142,077,965 bytes installed and separate (`package-size.json`). This ZIP is a local validation artifact, not a signed installer or public release.
- Ready and unsupported Settings renders were inspected, including the actual owned form's scrolling content and fixed Save/Cancel footer. Unsupported controls, pending recheck retaining the saved choice, unsaved off-choice retention, Save/Cancel persistence and blocked enablement were exercised by headless input. The local code graph was refreshed; existing shared-namespace graph warnings were verified against source/tests.
