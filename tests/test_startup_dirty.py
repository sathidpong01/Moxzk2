import os

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import pytest
import numpy as np
import imkit as imk
from PySide6 import QtCore, QtWidgets

from controller import Moxzk
from app.controllers import projects
from app.ui.settings import settings_page
from app.ui.settings.llms_page import LlmsPage
from modules.utils.textblock import TextBlock

_qt_app = None


@pytest.mark.parametrize("legacy_notes", ["", "Saved story notes from an earlier version"])
def test_fresh_window_can_open_project_without_unsaved_prompt(monkeypatch, tmp_path, legacy_notes):
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    settings = QtCore.QSettings(str(tmp_path / "settings.ini"), QtCore.QSettings.Format.IniFormat)
    settings.setValue("llm/extra_context", legacy_notes)
    monkeypatch.setattr(projects, "QSettings", lambda *_a: settings)
    monkeypatch.setattr(settings_page, "QSettings", lambda *_a: settings)
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    monkeypatch.setattr(settings_page.SettingsPage, "save_settings", lambda self: None)
    prompts = []
    monkeypatch.setattr(QtWidgets.QMessageBox, "exec", lambda dialog: prompts.append(dialog) or 0)
    window = Moxzk()
    try:
        _qt_app.processEvents()
        assert not window.image_files
        assert not window.has_unsaved_changes()
        assert window._dirty_revision == 0
        assert not window.isWindowModified()
        assert window._confirm_start_new_project()
        assert not prompts
        # Loading a baseline must not suppress later edits, even without a page.
        window.settings_page.ui.llms_page.extra_context.setPlainText("New story notes")
        assert window.has_unsaved_changes()
        assert window.isWindowModified()
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        _qt_app.processEvents()


@pytest.mark.parametrize("with_page", [False, True])
def test_opening_saved_project_is_clean_and_keeps_saved_data(monkeypatch, tmp_path, with_page):
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    settings = QtCore.QSettings(str(tmp_path / "settings.ini"), QtCore.QSettings.IniFormat)
    monkeypatch.setattr(projects, "QSettings", lambda *_a: settings)
    monkeypatch.setattr(settings_page, "QSettings", lambda *_a: settings)
    monkeypatch.setattr(settings_page.SettingsPage, "save_settings", lambda self: None)
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    window = Moxzk()
    try:
        fields = window.settings_page.ui.llms_page
        fields.extra_context.setPlainText("Saved story notes")
        fields.project_glossary.setPlainText("A -> เอ")
        fields.project_memory.setPlainText("Saved memory")
        if with_page:
            path = str(tmp_path / "page.png")
            image = np.full((100, 100, 3), 255, dtype=np.uint8)
            imk.write_image(path, image)
            window.image_files = [path]
            window.curr_img_idx = 0
            window.image_data[path] = image
            window.image_viewer.display_image_array(image)
            window.blk_list = [TextBlock(text_bbox=np.array([10, 10, 50, 40]), text="原文", translation="เดิม")]
            window.image_ctrl.save_current_image_state()
        saved = str(tmp_path / "project.mxpr")
        window.project_ctrl.save_project(saved)
        window.set_project_clean()

        def run_sync(work, done=None, failed=None, finished=None, *args):
            result = work(*args)
            if done:
                done(result)
            if finished:
                finished()

        monkeypatch.setattr(window, "run_threaded", run_sync)
        window._open_project_from_home(saved)
        _qt_app.processEvents()
        assert not window.has_unsaved_changes()
        assert not window.isWindowModified()
        assert window._confirm_start_new_project()
        assert fields.extra_context.toPlainText() == "Saved story notes"
        assert fields.project_glossary.toPlainText() == "A -> เอ"
        assert fields.project_memory.toPlainText() == "Saved memory"
        if with_page:
            assert len(window.image_files) == 1
            assert window.blk_list[0].text == "原文"
            assert window.blk_list[0].translation == "เดิม"
        fields.extra_context.insertPlainText(" Edited")
        assert window.has_unsaved_changes()
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        _qt_app.processEvents()
