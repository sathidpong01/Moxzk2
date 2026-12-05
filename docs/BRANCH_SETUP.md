# Avalonia branch setup — 4 November 2026

Active development moved to `main` on 5 December 2026. The Avalonia worktree remains at `D:\Project\Moxzk Avalonia`. The Python worktree at `D:\Project\Moxzk V2` now tracks `legacy/python` and retains its local files. The initial setup below records the branch layout at the time.

## Isolation

- Branch: `codex/avalonia`.
- Worktree: `D:\Project\Moxzk Avalonia`.
- Starting commit: `09fb9e9a1d435b0cd91ba854fe28761c8061322a`.
- Original Python worktree: `D:\Project\Moxzk V2`, remaining on `main`.

The original worktree had existing graph/cache changes and deleted owner test images. The new worktree starts from committed source, keeping those local changes in their original location. Cleanup uses Git-tracked removals in the new worktree only. No user projects, settings, model caches or virtual environments were moved out of or deleted from the original worktree.

## Retained

- Existing project license and app identity assets.
- Owner-provided current UI screenshot, a concise interaction baseline and domain terminology.
- The original implementation, save schema and performance evidence through the source checkpoint in Git history.

## Replaced

Python/PySide source, requirements, inference modules, old tests, packaging, Python CI, historical reports/audits, tracked test image copies, generated graphs and previous project-local agent bundles are removed from this branch. User-wide skills are unchanged.

The replacement contains the Avalonia editor shell, a headless render smoke check, pinned .NET/Avalonia configuration and focused branch-local skills with their supporting references. It does not carry Python runtime or model dependencies. Old `.mxpr` copies from tracked audits are excluded from the new tree and remain in Git history/original worktree.

## Toolchain

- .NET SDK: `10.0.403`, installed user-locally at `C:\Users\ZAYHIII\.dotnet` using Microsoft's official `dotnet-install.ps1` with an explicit version. System PATH was not changed.
- Avalonia: `12.1.5`, confirmed available for desktop and headless packages through NuGet. Package versions are locked for restore.
- The SDK installer initially failed while resolving a channel redirect; installation succeeded using the explicit SDK version from Microsoft's release metadata.
- The .NET skills ZIP extraction hit Windows path-length limits; the skill-installer's Git sparse-checkout method succeeded.

## Validation

- `dotnet restore Moxzk.slnx --locked-mode`: passed.
- `dotnet build Moxzk.slnx -c Release --no-restore -warnaserror`: passed, zero warnings and errors.
- `dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- artifacts/smoke/workspace.png`: passed; actual app XAML rendered at 1440×900, all four workspace regions found, unimplemented source/translation editing disabled. The rendered PNG was visually inspected.
- All 15 installed skills' explicit relative Markdown reference paths were checked and exist. Dedicated migration references for other UI frameworks were removed from the imported bundle.
- No Python files remain in the new working tree. The original worktree's complete Git status was compared before/after cleanup and remained identical; its current branch remains `main`.

The render artifact is ignored by Git. Headless rendering does not establish native window/input behavior, mixed-DPI behavior, Thai editing correctness, performance under OCR/translation load or production readiness. No installer was built and nothing was pushed.
