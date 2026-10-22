"""Keep desktop tests away from the owner's persistent settings and credentials."""
import hashlib
import os
from pathlib import Path
import tempfile

import keyring
from PySide6 import QtCore
import pytest


_settings_directory = tempfile.TemporaryDirectory(prefix='moxzk-pytest-')
_settings_root = Path(_settings_directory.name)
os.environ["LOCALAPPDATA"] = str(_settings_root / "local")
os.environ["XDG_DATA_HOME"] = str(_settings_root / "local")
from modules.utils import paths
paths.get_default_project_autosave_dir = lambda folder_name="Moxzk": str(_settings_root / "documents" / folder_name)
_QSettings = QtCore.QSettings


class IsolatedQSettings(_QSettings):
    def __init__(self, *args, **kwargs):
        if len(args) >= 2 and isinstance(args[0], str) and isinstance(args[1], str):
            name = hashlib.sha256(repr(args[:2]).encode()).hexdigest() + '.ini'
            super().__init__(str(_settings_root / name), _QSettings.IniFormat, *args[2:], **kwargs)
            self.setFallbacksEnabled(False)
        else:
            super().__init__(*args, **kwargs)


# Install before test collection, including modules that import QSettings directly.
QtCore.QSettings = IsolatedQSettings
_credentials = {}
keyring.get_password = lambda service, username: _credentials.get((service, username))
keyring.set_password = lambda service, username, password: _credentials.__setitem__((service, username), password)
keyring.delete_password = lambda service, username: _credentials.pop((service, username), None)


@pytest.fixture(autouse=True)
def isolated_preferences(tmp_path, monkeypatch):
    global _settings_root
    _settings_root = tmp_path
    _credentials.clear()
    monkeypatch.setenv("LOCALAPPDATA", str(tmp_path / "local"))
    monkeypatch.setenv("XDG_DATA_HOME", str(tmp_path / "local"))
    yield
    _settings_root = Path(_settings_directory.name)
