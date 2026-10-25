"""Exercise the real preview dialog, page patches, project store and renderer."""
import os
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from copy import deepcopy
from types import SimpleNamespace
import sys
from threading import Event
import traceback

import imkit as imk
import numpy as np
import pytest
from PySide6 import QtCore, QtGui, QtTest, QtWidgets

from app.controllers import clean_preview as clean
from app.projects.project_state import close_state_store
from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.commands.inpaint import PatchInsertCommand
from app.ui.settings.llms_page import LlmsPage
from controller import Moxzk
from modules.utils.textblock import TextBlock


@pytest.fixture
def clean_window(monkeypatch, tmp_path):
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    errors = []
    monkeypatch.setattr(sys, "excepthook", lambda kind, error, tb: errors.append(error))
    window = Moxzk()
    monkeypatch.setattr(window, "default_error_handler", errors.append)
    paths = [str(tmp_path / f"page-{index}.png") for index in range(2)]
    window.image_files = paths
    window.curr_img_idx = 0
    original = np.full((200, 240, 3), 225, np.uint8)
    original[20:45, 20:55] = 0
    original[70:95, 120:150] = 0
    for path in paths:
        imk.write_image(path, original)
        window.image_data[path] = original.copy()
        stack = QtGui.QUndoStack(window)
        window.undo_stacks[path] = stack
        window.undo_group.addStack(stack)
    stack = window.undo_stacks[paths[0]]
    window.undo_group.setActiveStack(stack)
    viewer = window.image_viewer
    viewer.display_image_array(original)
    blocks = [TextBlock(text_bbox=np.array(box), text=f"Source {index}",
                        translation=f"Manual translation {index}", object_id=f"block-{index}")
              for index, box in enumerate([(20, 20, 55, 45), (120, 70, 150, 95)])]
    window.blk_list = blocks
    items = [viewer.add_text_item(TextItemProperties(
        text=block.translation, font_family="Tahoma", font_size=12,
        text_color=QtGui.QColor("black"), position=(20, 130 + index * 25), width=190,
        height=25, object_id=block.object_id)) for index, block in enumerate(blocks)]
    for item in items:
        window.text_ctrl.connect_text_item_signals(item, force_reconnect=True)
    items[0].setSelected(True)
    window.text_ctrl.on_text_item_selected(items[0])

    calls = []

    def mask(image, selected):
        calls.append(("mask", image.copy(), deepcopy(selected)))
        result = np.zeros(image.shape[:2], np.uint8)
        for block in selected:
            x1, y1, x2, y2 = block.xyxy
            result[y1:y2, x1:x2] = 255
        return result

    def inpaint(handler, image, mask, config, selected):
        calls.append(("clean", image.copy(), deepcopy(selected)))
        # Deliberately change every pixel: the controller must enforce the edited mask.
        return np.full_like(image, 180)

    def run_sync(work, done=None, failed=None, finished=None, *args):
        try:
            value = work(*args)
        except Exception as error:
            if failed:
                failed((type(error), error, traceback.format_exc()))
        else:
            if done:
                done(value)
        finally:
            if finished:
                finished()

    monkeypatch.setattr(clean, "standard_mask", mask)
    monkeypatch.setattr(clean.InpaintingHandler, "inpaint_image", inpaint)
    monkeypatch.setattr(clean, "inpaint_map", {"Fake": lambda *args, **kwargs: object()})
    monkeypatch.setattr(clean, "get_config", lambda settings: SimpleNamespace())
    monkeypatch.setattr(clean, "get_inpainter_backend", lambda name: "onnx")
    monkeypatch.setattr(clean, "resolve_device", lambda *args: "cpu")
    monkeypatch.setattr(window.settings_page, "get_tool_selection", lambda name: "Fake")
    monkeypatch.setattr(window, "run_threaded", run_sync)
    window.show()
    app.processEvents()
    yield SimpleNamespace(window=window, viewer=viewer, stack=stack, paths=paths,
                          image=original, calls=calls, errors=errors, app=app)
    dialog = window.clean_preview_ctrl.dialog
    if dialog is not None:
        dialog.reject()
    window._skip_close_prompt = True
    window.close()
    QtTest.QTest.qWait(20)
    window.deleteLater()
    QtCore.QCoreApplication.sendPostedEvents(window, QtCore.QEvent.DeferredDelete)
    close_state_store(str(tmp_path / "clean.mxpr"))
    app.processEvents()


def open_ready(fixture):
    fixture.window.clean_preview_ctrl.open()
    dialog = fixture.window.clean_preview_ctrl.dialog
    assert dialog.isVisible() and dialog.preview_button.isEnabled()
    assert dialog.list.item(0).checkState() == QtCore.Qt.Checked
    assert dialog.list.item(1).checkState() == QtCore.Qt.Unchecked
    return dialog


def test_selected_clean_edit_mask_apply_undo_save_reopen_export(clean_window, tmp_path):
    f = clean_window
    old_patch = np.full((10, 10, 3), 70, np.uint8)
    f.stack.push(PatchInsertCommand(f.window, [{"bbox": [22, 22, 10, 10], "image": old_patch}], f.paths[0]))
    before = f.viewer.get_image_array()
    manual_text = [(block.text, block.translation) for block in f.window.blk_list]
    dialog = open_ready(f)
    assert np.array_equal(f.calls[0][1], f.image), "Mask generation must use the original, before patches"
    mask = dialog.view.mask_array()
    mask[20:30, 20:30] = 0  # Erasing the mask is an explicit request to preserve this area.
    dialog.view.set_mask(mask)
    dialog.preview_button.click()
    assert len(f.calls) == 2
    assert [block.object_id for block in f.calls[-1][2]] == ["block-0"]
    assert np.array_equal(f.calls[-1][1], before), "Cleaning must start from the displayed patches"
    expected = before.copy()
    expected[mask > 0] = 180
    assert np.array_equal(dialog.result, expected)
    assert np.array_equal(f.viewer.get_image_array(), before), "Preview must not edit the document"
    assert dialog.apply_button.isEnabled()
    dialog.apply_button.click()
    assert f.stack.count() == 2 and not dialog.isVisible()
    assert np.array_equal(f.viewer.get_image_array(), expected)
    assert np.array_equal(f.viewer.get_image_array(False, False), f.image)
    assert [(block.text, block.translation) for block in f.window.blk_list] == manual_text
    assert np.array_equal(f.viewer.get_image_array()[70:95, 120:150], f.image[70:95, 120:150])
    f.stack.undo()
    assert np.array_equal(f.viewer.get_image_array(), before)
    f.stack.redo()
    assert np.array_equal(f.viewer.get_image_array(), expected)

    def export(path):
        renderer = ImageSaveRenderer(f.viewer.get_image_array())
        renderer.add_state_to_image(f.viewer.save_state())
        renderer.save_image(str(path))
        return imk.read_image(str(path))

    exported = export(tmp_path / "before-reopen.png")
    saved = str(tmp_path / "clean.mxpr")
    f.window.image_ctrl.save_current_image_state()
    f.window.project_ctrl.save_current_state()
    f.window.project_ctrl.save_project(saved)
    f.window.project_ctrl.thread_load_project(saved)
    QtTest.QTest.qWait(450)
    assert np.array_equal(f.viewer.get_image_array(), expected)
    assert [(block.text, block.translation) for block in f.window.blk_list] == manual_text
    assert [item.toPlainText() for item in f.viewer.text_items] == [value[1] for value in manual_text]
    assert np.array_equal(export(tmp_path / "after-reopen.png"), exported)
    assert np.array_equal(imk.read_image(f.paths[0]), f.image)
    assert f.errors == []


@pytest.mark.parametrize("change", ["cancel", "page", "new-project", "dirty", "stack", "mask"])
def test_async_callback_is_discarded_after_snapshot_changes(clean_window, monkeypatch, change):
    f = clean_window
    dialog = open_ready(f)
    queued = []
    monkeypatch.setattr(f.window, "run_threaded", lambda *callbacks: queued.append(callbacks))
    dialog.preview_button.click()
    work, done, failed, finished = queued.pop()
    if change == "cancel":
        dialog.reject()
    elif change == "page":
        f.window.curr_img_idx = 1  # No dirty revision change: page identity alone must reject it.
    elif change == "new-project":
        f.window.undo_stacks[f.paths[0]] = QtGui.QUndoStack(f.window)
    elif change == "dirty":
        f.window.mark_project_dirty()
    elif change == "stack":
        f.stack.push(QtGui.QUndoCommand("edit while cleaning"))
    elif change == "mask":
        dialog.view.set_mask(np.zeros(f.image.shape[:2], np.uint8))
    done(work())
    failed((RuntimeError, RuntimeError("stale failure"), "traceback"))
    finished()
    assert dialog.result is None and not dialog.apply_button.isEnabled()
    dialog.accept()
    assert not f.window.image_patches.get(f.paths[0])
    assert np.array_equal(f.viewer.get_image_array(), f.image)
    assert f.errors == []


def test_regenerate_failure_cannot_apply_previous_result(clean_window, monkeypatch):
    f = clean_window
    dialog = open_ready(f)
    dialog.preview_button.click()
    assert dialog.result is not None

    def broken(*args):
        raise RuntimeError("mask failed")

    monkeypatch.setattr(clean, "standard_mask", broken)
    dialog.generate_button.click()
    assert dialog.result is None and not dialog.apply_button.isEnabled()
    assert "mask failed" in dialog.status.text()
    assert len(f.errors) == 1 and isinstance(f.errors[0][1], RuntimeError)
    dialog.accept()
    assert dialog.isVisible() and f.stack.count() == 0


def test_invalid_model_result_reports_failure_without_modifying_project(clean_window, monkeypatch):
    f = clean_window
    dialog = open_ready(f)
    monkeypatch.setattr(clean.InpaintingHandler, "inpaint_image", lambda *args: np.zeros((1, 1, 3), np.uint8))
    dialog.preview_button.click()
    assert "invalid image" in dialog.status.text()
    assert dialog.result is None and not dialog.apply_button.isEnabled()
    assert f.stack.count() == 0 and len(f.errors) == 1


def test_no_change_preview_is_explicit_and_cannot_apply(clean_window, monkeypatch):
    f = clean_window
    dialog = open_ready(f)
    monkeypatch.setattr(clean.InpaintingHandler, "inpaint_image", lambda self, image, *args: image.copy())
    dialog.preview_button.click()
    assert "No image pixels changed" in dialog.status.text()
    assert dialog.result is None and not dialog.apply_button.isEnabled()
    assert f.stack.count() == 0 and f.errors == []


def test_invalid_async_mask_is_handled_on_ui_callback(clean_window, monkeypatch):
    f = clean_window
    monkeypatch.setattr(clean, "standard_mask", lambda *args: np.zeros((1, 1), np.uint8))
    f.window.clean_preview_ctrl.open()
    dialog = f.window.clean_preview_ctrl.dialog
    assert "does not match" in dialog.status.text()
    assert not dialog.preview_button.isEnabled() and not dialog.apply_button.isEnabled()
    assert len(f.errors) == 1 and isinstance(f.errors[0][1], ValueError)


def test_real_task_queue_cancel_discards_worker_result(clean_window, monkeypatch):
    f = clean_window
    started, release = Event(), Event()

    def wait_for(condition):
        for _ in range(300):
            if condition():
                return
            QtTest.QTest.qWait(10)
        pytest.fail("Preview worker did not finish within 3 seconds")

    def inpaint(*args):
        started.set()
        assert release.wait(3), "Test must release the canceled worker"
        return np.full_like(f.image, 180)

    monkeypatch.setattr(f.window, "run_threaded", f.window.task_runner_ctrl.run_threaded)
    monkeypatch.setattr(clean.InpaintingHandler, "inpaint_image", inpaint)
    f.window.clean_preview_ctrl.open()
    dialog = f.window.clean_preview_ctrl.dialog
    wait_for(lambda: dialog.preview_button.isEnabled() and not f.window.task_runner_ctrl.is_processing_queue)
    try:
        dialog.preview_button.click()
        wait_for(started.is_set)
        dialog.reject()
    finally:
        release.set()
    wait_for(lambda: not f.window.task_runner_ctrl.is_processing_queue)
    assert not dialog.isVisible() and dialog.result is None
    assert f.stack.count() == 0 and not f.window.image_patches.get(f.paths[0])
    assert f.errors == []
