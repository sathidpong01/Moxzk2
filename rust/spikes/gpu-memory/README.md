# Native process GPU memory observations

Development-only W7 diagnostic. This executable owns an existing LaMa
`VisionSession` and a sampler thread in the **same process**. The sampler creates
only DXGI factory/adapter objects; it never creates a D3D device or changes memory
reservations. It queries every enumerated adapter's **node zero**, LOCAL and
NON_LOCAL groups, without inferring which adapter ORT selected.
The inventory is taken once at sampler startup; adapter hotplug is not tracked.

```powershell
cargo build --manifest-path rust/spikes/gpu-memory/Cargo.toml --release --locked --offline
rust/spikes/gpu-memory/target/release/moxzk-gpu-memory-probe.exe DLL MODEL IMAGE MASK NEW_BUILD_OUTPUT directml
```

The provider argument is `cpu`, `cuda`, or `directml`. All inputs are existing
read-only files. The image/mask must meet the existing vision library contract;
LaMa uses `HDStrategy::Original`. Output must be a fresh directory under the
repository's ignored `build/` with an existing parent. No runtime/model download,
cache mutation, owner save, native GUI, product renderer, or Python is involved.
This probe is not included in product packaging.

The nominal sampling interval is 20 ms. Sampling storage is capped at 6000
cycles; reaching the cap records an explicit
incomplete-observation error. This bounds retained diagnostic records even if
the workload lasts much longer than expected. Baseline, open, inference, drop and
postdrop transitions have monotonic timestamps. Baseline and postdrop waits are
100 ms each; an additional 100 ms after open permits observations of the opened
session. Drop may complete between samples: `unsampled_phases` reports that fact,
and samples crossing a transition retain both phase names. No synchronous query
is inserted into the product/inference call. Sampler startup/enumeration and slow
queries can miss phases or intervals; raw cycle gaps, missed nominal intervals,
timestamps, enumeration duration and individual query durations remain evidence.

`observations.json` retains the calling PID, command and input/executable hashes,
adapter LUIDs and descriptor IDs/capacities, HRESULT errors, and all four unsigned
64-bit query values. Capacities are separate descriptor fields and never replace
missing usage. LOCAL is **not labeled physical VRAM**: on UMA it can be system
memory. Every observation covers this process/adapter, not just a session, and
node zero does not cover additional nodes in a linked adapter.

The report includes the actual native ORT profile path/hash and kernel counts.
CPU requires only CPU kernels; CUDA/DML require corresponding executed kernels,
with CPU fallback allowed for those nonstrict provider preferences. Registration
alone provides no execution evidence. `cleaned.png` is the completed native
result, not an independent expected image or quality/parity oracle. Profiling
and sampling affect timing; no performance comparison is made.

Exit 0 / `OBSERVED` means inference completed, matching provider kernels and
successful DXGI samples were recorded without enumeration/query errors. It
**does not mean a gate or memory budget passed**. Exit 2 / `BLOCKED` retains
incomplete API/provider observations. Exit 1 / `FAIL` records a workload/probe
error. On workload errors the sampler is stopped/joined and profiling is
finalized when a session exists; the report retains partial observations and
errors. Invalid CLI or output-creation failure can occur before a report exists.

There is no hard peak, leak-freedom, physical residency, total allocation,
provider-to-LUID, or W7 acceptance claim. A short sample series can miss transient
usage. OS budgets vary, and runtime/driver contexts or caches may outlive a
session. Residual usage after drop alone cannot distinguish cache from leak;
falling usage cannot prove all resources were released. CUDA coverage under
WDDM and driver behavior need independent validation; TCC is not claimed.

The generated Windows API calls require unsafe blocks, confined to `src/dxgi.rs`
and documented there. Product/vision unsafe-code rules remain unchanged. The
cached Microsoft `windows` crate supplies COM ownership and vtables; no handwritten
COM is used. Pure tests check exact serialization of large byte counts, signed
LUID fields, failed reads without zero substitution, transition retention and
sampling-gap accounting.

Primary contracts: [QueryVideoMemoryInfo](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_4/nf-dxgi1_4-idxgiadapter3-queryvideomemoryinfo),
[returned fields](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_4/ns-dxgi1_4-dxgi_query_video_memory_info),
[UMA/discrete pool mapping](https://learn.microsoft.com/en-us/windows/win32/api/d3d12/ne-d3d12-d3d12_memory_pool).

Rollback removes only this development crate and its generated build evidence.
