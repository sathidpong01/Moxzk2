# Moxzk — Avalonia

Windows desktop development branch for Moxzk, a personal comic translation and lettering editor. This branch uses C#/.NET and Avalonia. The current Python application's UI is the starting reference.

The app currently contains a resizable editor shell: processing toolbar, page sidebar, central workspace and typography/translation inspector. Processing and text controls are disabled until their behavior is implemented. There is no image import, OCR, translation, canvas editing, project save/load or export yet.

**ภาษาไทย:** branch นี้เตรียมพื้นที่พัฒนา Avalonia โดยยึดหน้าแอปเดิมเป็นต้นแบบ มีโครงหน้าต่างแล้ว แต่ยังไม่ได้เชื่อมฟังก์ชันแก้ไข แปลภาษา หรือเปิดบันทึกโปรเจกต์

## Run

Install the .NET 10 SDK matching `global.json`, then run from this directory:

```powershell
dotnet restore Moxzk.slnx --locked-mode
dotnet build Moxzk.slnx -c Release --no-restore
dotnet run --project src/Moxzk.Desktop -c Release --no-build
```

The SDK prepared on this machine is `C:\Users\ZAYHIII\.dotnet\dotnet.exe`. If `dotnet` is absent from PATH, invoke that executable with PowerShell's `&` operator.

## Check

```powershell
dotnet run --project tests/Moxzk.Smoke -c Release
```

The smoke executable loads the actual app XAML, checks the workspace regions and disabled document editing, and renders a frame through Avalonia Headless with Skia. Pass a PNG path to save that frame:

```powershell
dotnet run --project tests/Moxzk.Smoke -c Release -- artifacts/smoke/workspace.png
```

This does not measure native input latency, mixed-DPI behavior or Thai text editing.

## Working references

- [Current UI and interaction baseline](docs/UI_BASELINE.md)
- [Domain terms](CONTEXT.md)
- [Branch setup and cleanup record](docs/BRANCH_SETUP.md)
- [Installed skill sources](.agents/SOURCES.md)
- [Release boundary](docs/VERSIONING.md)

Python source, model downloads, generated graphs, old reports, installers and unrelated agent bundles are excluded from this branch. The original implementation remains in Git history and the original worktree; see the setup record.
