from __future__ import annotations

import json
import os
import platform
import shutil
import subprocess
import tempfile
from pathlib import Path

from modules.utils.paths import get_user_data_dir


REQUIRED_FILES = ("oneocr.dll", "oneocr.onemodel", "onnxruntime.dll")


def runtime_root() -> Path:
    return Path(get_user_data_dir()) / "models" / "ocr" / "oneocr"


def active_runtime_dir() -> Path | None:
    root = runtime_root()
    try:
        version = json.loads((root / "active.json").read_text(encoding="utf-8"))["version"]
    except (OSError, ValueError, KeyError, TypeError):
        return None
    candidate = root / str(version)
    return candidate if _has_runtime(candidate) else None


def installed_version() -> str | None:
    active = active_runtime_dir()
    return active.name if active else None


def discover_snipping_tool() -> tuple[Path, str, str]:
    if platform.system() != "Windows":
        raise RuntimeError("Windows OneOCR is available only on Windows.")
    script = (
        "$env:PSModulePath=(Join-Path $env:WINDIR 'System32\\WindowsPowerShell\\v1.0\\Modules');"
        "Import-Module Microsoft.PowerShell.Security;"
        "$p=Get-AppxPackage Microsoft.ScreenSketch|Sort-Object Version -Descending|"
        "Select-Object -First 1;"
        "if($p){$d=Join-Path $p.InstallLocation 'SnippingTool';"
        "$a=Get-AuthenticodeSignature (Join-Path $d 'oneocr.dll');"
        "$b=Get-AuthenticodeSignature (Join-Path $d 'onnxruntime.dll');"
        "[pscustomobject]@{path=$d;version=$p.Version.ToString();arch=$p.Architecture.ToString();"
        "aStatus=$a.Status.ToString();bStatus=$b.Status.ToString();"
        "aSigner=$a.SignerCertificate.Subject;bSigner=$b.SignerCertificate.Subject}|"
        "ConvertTo-Json -Compress}"
    )
    powershell_env = os.environ.copy()
    # A parent PowerShell 7 session can inject an incompatible PSModulePath
    # into Windows PowerShell 5.1, preventing its Security module from loading.
    powershell_env.pop("PSModulePath", None)
    result = subprocess.run(
        ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script],
        capture_output=True,
        text=True,
        timeout=15,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        env=powershell_env,
        check=False,
    )
    if result.returncode or not result.stdout.strip():
        raise RuntimeError("Snipping Tool is not installed or could not be located.")
    try:
        data = json.loads(result.stdout)
        source, version, architecture = Path(data["path"]), str(data["version"]), str(data["arch"])
        trusted = (
            data.get("aStatus") == "Valid"
            and data.get("bStatus") == "Valid"
            and "Microsoft Corporation" in str(data.get("aSigner", ""))
            and "Microsoft Corporation" in str(data.get("bSigner", ""))
        )
    except (ValueError, KeyError, TypeError) as exc:
        raise RuntimeError("Snipping Tool returned invalid package information.") from exc
    if architecture.upper() not in {"X64", "AMD64"}:
        raise RuntimeError(f"Unsupported Snipping Tool architecture: {architecture}")
    if not trusted:
        raise RuntimeError("OneOCR DLL signatures are not valid Microsoft signatures.")
    if not _has_runtime(source):
        raise RuntimeError("This Snipping Tool version does not contain OneOCR files.")
    return source, version, architecture


def install_from_snipping_tool() -> Path:
    source, version, architecture = discover_snipping_tool()
    root = runtime_root()
    root.mkdir(parents=True, exist_ok=True)
    destination = root / version
    if not _has_runtime(destination):
        temp_dir = Path(tempfile.mkdtemp(prefix="oneocr-", dir=root))
        try:
            for name in REQUIRED_FILES:
                shutil.copy2(source / name, temp_dir / name)
            if not _has_runtime(temp_dir):
                raise RuntimeError("OneOCR files were not copied completely.")
            temp_dir.replace(destination)
        except Exception:
            shutil.rmtree(temp_dir, ignore_errors=True)
            raise
    metadata = {"version": version, "architecture": architecture, "source": str(source)}
    temp_metadata = root / "active.json.tmp"
    temp_metadata.write_text(json.dumps(metadata, indent=2), encoding="utf-8")
    temp_metadata.replace(root / "active.json")
    return destination


def _has_runtime(directory: Path) -> bool:
    return directory.is_dir() and all(
        (directory / name).is_file() and (directory / name).stat().st_size > 0
        for name in REQUIRED_FILES
    )
