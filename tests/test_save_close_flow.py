import os
import threading
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtGui, QtWidgets, QtTest

import imkit as imk
import numpy as np

from app.ui.settings.llms_page import LlmsPage
from app.ui.settings.settings_page import SettingsPage
from controller import Moxzk
from app.projects import project_state_v2 as store
from app.projects.session import ProjectSession
from app.ui.canvas.text.text_item_properties import TextItemProperties
from modules.utils.textblock import TextBlock
from app.path_materialization import ensure_path_materialized


def test_close_during_save_keeps_assets_and_window_alive(monkeypatch):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    monkeypatch.setattr(SettingsPage, "save_settings", lambda self: None)
    window = Moxzk()
    monkeypatch.setattr(window.project_ctrl, "save_main_page_settings", lambda: None)
    monkeypatch.setattr(window.project_ctrl, "has_pending_saves", lambda: True, raising=False)
    asset = Path(window.temp_dir) / "clean.png"
    asset.write_bytes(b"pending clean image")
    try:
        window.set_project_clean()
        event = QtGui.QCloseEvent()
        window.closeEvent(event)
        assert not event.isAccepted()
        assert asset.exists(), "Close deleted assets still needed by the save worker"
        assert not getattr(window, "_is_shutting_down", False)
    finally:
        monkeypatch.setattr(window.project_ctrl, "has_pending_saves", lambda: False)
        Path(window.temp_dir).mkdir(exist_ok=True)
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        app.processEvents()


def test_save_then_close_does_not_discard_edits_made_during_save():
    owner = SimpleNamespace(has_unsaved_changes=lambda: True, close=Mock(), _skip_close_prompt=False)
    Moxzk._finish_close_after_save(owner)
    assert not owner._skip_close_prompt
    owner.close.assert_called_once()


def test_async_save_close_reopen_retains_clean_patches_and_translations(monkeypatch, tmp_path):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    monkeypatch.setattr(SettingsPage, "save_settings", lambda self: None)
    window = Moxzk()
    monkeypatch.setattr(window.project_ctrl, "save_main_page_settings", lambda: None)
    monkeypatch.setattr(window.settings_page, "get_export_settings", lambda: {"project_autosave_enabled": False})
    monkeypatch.setattr(window.project_ctrl, "add_recent_project", lambda *_: None)
    errors = []
    window.default_error_handler = errors.append
    entered, release = threading.Event(), threading.Event()
    writer = store._save_state_to_proj_file_v2
    def delayed_writer(*args):
        entered.set()
        assert release.wait(5)
        return writer(*args)
    target = str(tmp_path / "saved.mxpr")
    try:
        path = str(Path(window.temp_dir) / "original.png")
        image = np.zeros((180, 240, 3), np.uint8)
        imk.write_image(path, image)
        window.image_files = [path]
        window.curr_img_idx = 0
        window.image_data[path] = image
        window.image_history[path] = [path]
        window.current_history_index[path] = 0
        window.in_memory_history[path] = [image]
        window.image_states[path] = {'source_lang': 'Chinese', 'target_lang': 'Thai'}
        window.image_viewer.display_image_array(image)
        stack = QtGui.QUndoStack(window)
        window.undo_stacks[path] = stack
        window.undo_group.addStack(stack)
        window.undo_group.setActiveStack(stack)
        window.blk_list = []
        for index in range(2):
            x = 10 + index * 110
            block = TextBlock([x, 20, x + 90, 80], text=f"source {index}",
                              translation=f"คำแปล {index}", object_id=f"block-{index}")
            window.blk_list.append(block)
            window.image_viewer.add_text_item(TextItemProperties(
                text=block.translation, object_id=block.object_id, position=(x, 20), width=90,
                font_size=16, text_color=QtGui.QColor("black")))
        window.image_ctrl.apply_inpaint_patches([
            {"bbox": (10 + i * 110, 20, 90, 60), "image": np.full((60, 90, 3), 255, np.uint8)}
            for i in range(2)])
        window.project_file = target
        window.mark_project_dirty()
        monkeypatch.setattr(store, "_save_state_to_proj_file_v2", delayed_writer)
        assert window.project_ctrl.thread_save_project()
        assert entered.wait(3)
        event = QtGui.QCloseEvent()
        window.closeEvent(event)
        assert not event.isAccepted()
        assert Path(path).exists()
        release.set()
        for _ in range(200):
            QtTest.QTest.qWait(10)
            if getattr(window, "_is_shutting_down", False):
                break
        assert getattr(window, "_is_shutting_down", False), "Close did not resume after save"
        assert not errors
        data = ProjectSession().to_moxzk_shim()
        store.load_state_from_proj_file_v2(data, target)
        saved_path = data.image_files[0]
        state = data.image_states[saved_path]
        assert [b.translation for b in state['blk_list']] == ["คำแปล 0", "คำแปล 1"]
        assert len(state['viewer_state']['text_items_state']) == 2
        assert len(data.image_patches[saved_path]) == 2
        for patch in data.image_patches[saved_path]:
            ensure_path_materialized(patch['png_path'])
            assert np.all(imk.read_image(patch['png_path']) == 255)
    finally:
        release.set()
        window.threadpool.waitForDone(5000)
        app.processEvents()
        store.close_cached_connection(target)
        if not getattr(window, "_is_shutting_down", False):
            window._skip_close_prompt = True
            window.close()
        window.deleteLater()
        app.processEvents()
