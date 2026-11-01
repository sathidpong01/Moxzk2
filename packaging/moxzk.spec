# -*- mode: python ; coding: utf-8 -*-
"""Windows onedir bundle. Build with packaging/build.ps1."""

from pathlib import Path
import json
import runpy

from PyInstaller.utils.hooks import collect_data_files
from PyInstaller.utils.win32.versioninfo import FixedFileInfo, StringFileInfo, StringStruct, StringTable, VSVersionInfo


root = Path(SPECPATH).resolve().parent
release = runpy.run_path(str(root / "app" / "version.py"))
release["__build__"] = release["revision_build"](root)
release["__version__"] = f'{release["VERSION"]}+build.{release["__build__"]:04d}'
numeric_version = tuple(map(int, release["VERSION"].split("."))) + (release["__build__"],)
version_info = VSVersionInfo(
    ffi=FixedFileInfo(filevers=numeric_version, prodvers=numeric_version),
    kids=[StringFileInfo([StringTable("040904B0", [
        StringStruct("ProductName", "Moxzk"),
        StringStruct("FileVersion", release["__version__"]),
        StringStruct("ProductVersion", release["__version__"]),
    ])])],
)
metadata = root / "build" / "moxzk-version.json"
metadata.parent.mkdir(exist_ok=True)
metadata.write_text(json.dumps({"build": release["__build__"]}), encoding="utf-8")
datas = [(str(root / "resources"), "resources")]
datas.append((str(metadata), "."))
datas += collect_data_files("modules")
datas.append((str(root / "modules/ocr/xiaomi/worker.py"), "xiaomi"))
datas += collect_data_files("pythainlp")
binaries = []

analysis = Analysis(
    [str(root / "moxzk.py")],
    pathex=[str(root)],
    binaries=binaries,
    datas=datas,
    hiddenimports=["oneocr", "modules.ocr.oneocr_worker"],
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=[],
    noarchive=False,
)

# The Codex workspace runtime adds Poppler's directory to PATH. PyInstaller then
# mistakes Poppler's ICU 78 DLLs for Qt's unversioned Windows ICU dependency and
# bundles them beside the executable. At runtime that local copy shadows the
# compatible ICU DLL provided by Windows and prevents PySide6.QtCore from loading.
_shadowing_icu_dlls = {"icuuc.dll", "icudt78.dll"}
analysis.binaries = [
    entry for entry in analysis.binaries
    if entry[0].lower() not in _shadowing_icu_dlls
]

pyz = PYZ(analysis.pure)
exe = EXE(
    pyz,
    analysis.scripts,
    [],
    exclude_binaries=True,
    name="Moxzk",
    version=version_info,
    icon=str(root / "resources" / "icons" / "icon.ico"),
    console=False,
    debug=False,
    strip=False,
    upx=False,
)
coll = COLLECT(
    exe,
    analysis.binaries,
    analysis.datas,
    strip=False,
    upx=False,
    name="Moxzk",
)
