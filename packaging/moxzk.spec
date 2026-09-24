# -*- mode: python ; coding: utf-8 -*-
"""Windows onedir bundle. Build with packaging/build.ps1."""

from pathlib import Path

from PyInstaller.utils.hooks import collect_data_files


root = Path(SPECPATH).resolve().parent
datas = [(str(root / "resources"), "resources")]
datas += collect_data_files("modules")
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
