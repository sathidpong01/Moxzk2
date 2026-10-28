from pathlib import Path
import subprocess

import pytest

from app.version import VERSION
from tools.check_version import check_version, release_parts


@pytest.mark.parametrize("version", ["2.01.1", "2.1", "2.1.1+build.0039", "v2.1.1", "-1.0.0"])
def test_invalid_release_is_rejected(version):
    with pytest.raises(ValueError, match="Invalid stable release"):
        release_parts(version)


def test_current_checkout_passes_against_same_release():
    root = Path(__file__).resolve().parents[1]
    assert check_version(root, "HEAD").startswith(f"{VERSION}+build.")


def test_release_rollback_is_rejected(monkeypatch):
    monkeypatch.setattr("tools.check_version.VERSION", "0.0.0")
    with pytest.raises(ValueError, match="went backwards"):
        check_version(Path(__file__).resolve().parents[1], "HEAD")


def test_unknown_history_fails_instead_of_using_runtime_fallback(monkeypatch):
    def missing_history(root):
        raise subprocess.CalledProcessError(128, "git")
    monkeypatch.setattr("tools.check_version.revision_build", missing_history)
    with pytest.raises(subprocess.CalledProcessError):
        check_version(Path(__file__).resolve().parents[1])


def test_build_that_exceeds_windows_version_capacity_is_rejected(monkeypatch):
    monkeypatch.setattr("tools.check_version.revision_build", lambda root: 65536)
    with pytest.raises(ValueError, match="16-bit"):
        check_version(Path(__file__).resolve().parents[1])
