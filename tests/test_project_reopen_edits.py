"""Reopening a project must not replay the previous selection's cleared editor."""
import os
import sys
import traceback

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import imkit as imk
import numpy as np
import pytest
from PySide6 import QtCore, QtGui, QtTest, QtWidgets

from app.projects.project_state import close_state_store
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.settings.llms_page import LlmsPage
from controller import Moxzk
from modules.utils.textblock import TextBlock


_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])


@pytest.mark.parametrize("pending_edit", [False, True])
def test_same_project_reopen_preserves_text_then_saves_new_edit(monkeypatch, tmp_path, pending_edit):
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    errors = []
    monkeypatch.setattr(sys, "excepthook", lambda *error: errors.append("".join(traceback.format_exception(*error))))
    window = Moxzk()
    saved = str(tmp_path / "project.mxpr")

    def run_sync(work, done=None, failed=None, finished=None, *args):
        result = work(*args)
        if done:
            done(result)
        if finished:
            finished()

    monkeypatch.setattr(window, "run_threaded", run_sync)
    try:
        path = str(tmp_path / "page.png")
        image = np.full((100, 100, 3), 255, dtype=np.uint8)
        imk.write_image(path, image)
        window.image_files = [path]
        window.curr_img_idx = 0
        window.image_data[path] = image
        window.image_viewer.display_image_array(image)
        block = TextBlock(text_bbox=np.array([10, 10, 80, 70]), text="Source", translation="Saved translation")
        block.object_id = "same-object"
        window.blk_list = [block]
        item = window.image_viewer.add_text_item(TextItemProperties(
            text=block.translation, position=(10, 10), width=70,
            text_color=QtGui.QColor("black"), object_id=block.object_id))
        window.text_ctrl.connect_text_item_signals(item, force_reconnect=True)
        item.setSelected(True)
        window.text_ctrl.on_text_item_selected(item)
        window.image_ctrl.save_current_image_state()
        window.project_ctrl.save_project(saved)
        window.project_file = saved
        window.set_project_clean()
        if pending_edit:
            window.t_text_edit.setPlainText("Unsaved old-document edit")
            assert window.text_ctrl._pending_text_command is not None

        window.project_ctrl.thread_load_project(saved)
        QtTest.QTest.qWait(450)  # Includes the 400 ms text-command debounce.
        assert window.text_ctrl._pending_text_command is None
        assert window.blk_list[0].translation == "Saved translation"
        restored = window.image_viewer.text_items[0]
        assert restored.object_id == "same-object"
        assert restored.toPlainText() == "Saved translation"
        assert not window.has_unsaved_changes()

        restored.setSelected(True)
        window.text_ctrl.on_text_item_selected(restored)
        window.t_text_edit.setPlainText("New manual translation")
        window.text_ctrl._commit_pending_text_command()
        assert window.blk_list[0].translation == "New manual translation"
        window.project_ctrl.save_current_state()
        window.project_ctrl.save_project(saved)
        window.project_ctrl.thread_load_project(saved)
        QtTest.QTest.qWait(450)
        assert window.blk_list[0].translation == "New manual translation"
        assert window.image_viewer.text_items[0].toPlainText() == "New manual translation"
        assert not window.has_unsaved_changes()
    finally:
        window._skip_close_prompt = True
        window.close()
        QtTest.QTest.qWait(300)
        window.deleteLater()
        QtCore.QCoreApplication.sendPostedEvents(window, QtCore.QEvent.DeferredDelete)
        close_state_store(saved)
    assert errors == [], [str(error) for error in errors]
