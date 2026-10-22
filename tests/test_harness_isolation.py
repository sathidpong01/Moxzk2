"""The test harness keeps normal Qt APIs while redirecting persistent writes."""
from pathlib import Path

import keyring
from PySide6 import QtCore


def test_settings_org_app_and_explicit_file_overloads_are_isolated(tmp_path):
    settings = QtCore.QSettings('Moxzk', 'Moxzk')
    assert Path(settings.fileName()).is_relative_to(tmp_path)
    settings.setValue('fixture', 'isolated')
    settings.sync()
    assert QtCore.QSettings('Moxzk', 'Moxzk').value('fixture') == 'isolated'
    explicit = tmp_path / 'explicit.ini'
    saved = QtCore.QSettings(str(explicit), QtCore.QSettings.IniFormat)
    saved.setValue('fixture', 3)
    saved.sync()
    assert Path(saved.fileName()) == explicit
    assert QtCore.QSettings(str(explicit), QtCore.QSettings.IniFormat).value('fixture', type=int) == 3


def test_keyring_and_recovery_paths_are_isolated(tmp_path):
    from app.controllers.projects import ProjectController
    from modules.utils.paths import get_default_project_autosave_dir
    keyring.set_password('fixture-service', 'fixture-user', 'fixture-value')
    assert keyring.get_password('fixture-service', 'fixture-user') == 'fixture-value'
    keyring.delete_password('fixture-service', 'fixture-user')
    assert keyring.get_password('fixture-service', 'fixture-user') is None
    ctrl = ProjectController.__new__(ProjectController)
    assert Path(ctrl._recovery_project_path()).is_relative_to(tmp_path)
    assert Path(get_default_project_autosave_dir()).is_relative_to(tmp_path)
