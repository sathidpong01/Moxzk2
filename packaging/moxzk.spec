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
