"""Moxzk release version and reproducible revision-based build identity."""
import json
from pathlib import Path
import subprocess
import sys

VERSION = "2.2.0"
REBRAND_COMMIT = "5d503136"


def revision_build(root: Path) -> int:
    result = subprocess.run(
        ["git", "rev-list", "--first-parent", "--count", f"{REBRAND_COMMIT}^..HEAD"],
        cwd=root, check=True, capture_output=True, text=True, timeout=5,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    return int(result.stdout.strip())


if getattr(sys, "frozen", False):
    __build__ = json.loads((Path(sys._MEIPASS) / "moxzk-version.json").read_text(encoding="utf-8"))["build"]
else:
    root = Path(__file__).resolve().parents[1]
    # Source archives have no Git history; release packaging embeds the exact build.
    try:
        __build__ = revision_build(root) if (root / ".git").exists() else 0
    except (OSError, subprocess.SubprocessError, ValueError):
        __build__ = 0

__version__ = f"{VERSION}+build.{__build__:04d}"
