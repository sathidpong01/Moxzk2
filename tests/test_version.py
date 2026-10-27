import re
from pathlib import Path
import subprocess
import json
import runpy

from app.version import VERSION, __version__, revision_build


def test_moxzk_build_counts_from_rename_inclusively():
    root = Path(__file__).resolve().parents[1]
    expected = int(subprocess.check_output([
        "git", "rev-list", "--first-parent", "--count", "5d503136^..HEAD"
    ], cwd=root, text=True))
    assert revision_build(root) == expected
    assert __version__ == f"{VERSION}+build.{expected:04d}"
    assert re.fullmatch(r"\d+\.\d+\.\d+\+build\.\d{4,}", __version__)


def test_installed_version_reads_embedded_build_without_git(tmp_path, monkeypatch):
    (tmp_path / "moxzk-version.json").write_text(json.dumps({"build": 39}), encoding="utf-8")
    monkeypatch.setattr("sys.frozen", True, raising=False)
    monkeypatch.setattr("sys._MEIPASS", str(tmp_path), raising=False)
    def no_git(*args, **kwargs):
        raise AssertionError("Installed application must not invoke Git")
    monkeypatch.setattr(subprocess, "run", no_git)
    result = runpy.run_path(str(Path(__file__).resolve().parents[1] / "app" / "version.py"))
    assert result["__version__"] == f"{VERSION}+build.0039"


def test_source_version_without_available_git_still_loads(monkeypatch):
    def no_git(*args, **kwargs):
        raise FileNotFoundError("git")
    monkeypatch.setattr(subprocess, "run", no_git)
    result = runpy.run_path(str(Path(__file__).resolve().parents[1] / "app" / "version.py"))
    assert result["__version__"] == f"{VERSION}+build.0000"
