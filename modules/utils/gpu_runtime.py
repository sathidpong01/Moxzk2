"""Install pinned NVIDIA runtime wheels only when CUDA is requested."""

from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import sys
import tempfile
from threading import Event
from typing import Callable
from urllib.parse import urlparse
import zipfile

import requests

from .paths import get_user_data_dir


RUNTIME_ID = "cuda13-cudnn9-ort1.30"
WHEELS = (
    ("nvidia-cublas", "13.8.0.4", "8c5494423bb8a46822cb6b0cb95d7fa4be2d7b96a31155dff083839ec8297910"),
    ("nvidia-cuda-nvrtc", "13.4.92", "6af7ac5372920f6a7a560d0699348560fe44cb52c1d722d6afd3119f8af948c4"),
    ("nvidia-cuda-runtime", "13.4.92", "08dca5e4aba480c2fd5b55075c0fa71b84ef9dcf0521f2d58baa14a803a7311c"),
    ("nvidia-cudnn-cu13", "9.26.0.51", "8e37a83d7dd7c2663afcae38b1c95c5e9e7c9754f313800da95ca81439fa37f9"),
    ("nvidia-cufft", "12.4.0.43", "4ff7075f2d0b5f69291f70938d37a86ec632cbe5747184c74ba1f50f17accacc"),
    ("nvidia-curand", "10.4.4.72", "e0bce83e083ef25976ee74f59e8f067c15149a74538f1be6c2462e286e7c9c68"),
    ("nvidia-nvjitlink", "13.4.92", "b286f3a4f227a9363efdec263c7b91788cef1478d2b8a5fa8bab7f3e82ff82fd"),
)
_REQUIRED = (
    "nvidia/cu13/bin/x86_64/cublasLt64_13.dll",
    "nvidia/cu13/bin/x86_64/cublas64_13.dll",
    "nvidia/cu13/bin/x86_64/cufft64_12.dll",
    "nvidia/cu13/bin/x86_64/cudart64_13.dll",
    "nvidia/cudnn/bin/cudnn64_9.dll",
)


def runtime_dir() -> Path:
    return Path(get_user_data_dir()) / "runtimes" / RUNTIME_ID


def installed_runtime_dir() -> Path | None:
    root = runtime_dir()
    try:
        marker = json.loads((root / "installed.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    if marker.get("runtime") != RUNTIME_ID:
        return None
    return root if all((root / name).is_file() and (root / name).stat().st_size for name in _REQUIRED) else None


def runtime_bin_dirs(root: Path) -> tuple[Path, Path]:
    return root / "nvidia/cu13/bin/x86_64", root / "nvidia/cudnn/bin"


def _wheel_metadata(session: requests.Session) -> list[tuple[str, str, int]]:
    result = []
    for package, version, expected_sha in WHEELS:
        response = session.get(f"https://pypi.org/pypi/{package}/{version}/json", timeout=30)
        response.raise_for_status()
        matches = [
            entry for entry in response.json().get("urls", [])
            if entry.get("filename", "").endswith("-win_amd64.whl")
            and entry.get("digests", {}).get("sha256") == expected_sha
        ]
        if len(matches) != 1:
            raise RuntimeError(f"Verified Windows GPU package unavailable: {package} {version}")
        entry = matches[0]
        if urlparse(entry["url"]).hostname != "files.pythonhosted.org":
            raise RuntimeError(f"Unexpected GPU download host for {package}")
        result.append((entry["url"], expected_sha, int(entry["size"])))
    return result


def install_nvidia_runtime(
    progress: Callable[[int, int], None] | None = None,
    cancel: Event | None = None,
) -> Path:
    """Download verified PyPI wheels into the user's data directory atomically."""
    if sys.platform != "win32":
        raise RuntimeError("The NVIDIA runtime installer supports Windows only.")
    existing = installed_runtime_dir()
    if existing:
        return existing

    destination = runtime_dir()
    destination.parent.mkdir(parents=True, exist_ok=True)
    with requests.Session() as session:
        wheels = _wheel_metadata(session)
        total = sum(size for _, _, size in wheels)
        received = 0
        with tempfile.TemporaryDirectory(prefix="moxzk-gpu-", dir=destination.parent) as temp:
            stage = Path(temp) / "runtime"
            stage.mkdir()
            wheel_path = Path(temp) / "package.whl"
            for url, expected_sha, _size in wheels:
                if cancel and cancel.is_set():
                    raise RuntimeError("GPU runtime download cancelled.")
                digest = hashlib.sha256()
                with session.get(url, stream=True, timeout=(30, 120)) as response:
                    response.raise_for_status()
                    with wheel_path.open("wb") as output:
                        for chunk in response.iter_content(chunk_size=1024 * 1024):
                            if cancel and cancel.is_set():
                                raise RuntimeError("GPU runtime download cancelled.")
                            if chunk:
                                output.write(chunk)
                                digest.update(chunk)
                                received += len(chunk)
                                if progress:
                                    progress(received, total)
                if digest.hexdigest() != expected_sha:
                    raise RuntimeError("GPU runtime download failed the SHA-256 check.")
                with zipfile.ZipFile(wheel_path) as archive:
                    for item in archive.infolist():
                        path = PurePosixPath(item.filename)
                        if item.is_dir() or path.suffix.lower() != ".dll" or not path.parts or path.parts[0] != "nvidia":
                            continue
                        if any(part in ("", ".", "..") for part in path.parts):
                            raise RuntimeError("GPU package contains an invalid file path.")
                        target = stage.joinpath(*path.parts)
                        target.parent.mkdir(parents=True, exist_ok=True)
                        with archive.open(item) as source, target.open("wb") as output:
                            shutil.copyfileobj(source, output)
                wheel_path.unlink()

            if not all((stage / name).is_file() and (stage / name).stat().st_size for name in _REQUIRED):
                raise RuntimeError("GPU runtime is incomplete after download.")
            (stage / "installed.json").write_text(json.dumps({"runtime": RUNTIME_ID}), encoding="utf-8")
            if destination.exists():
                shutil.rmtree(destination)
            os.replace(stage, destination)
    return destination
