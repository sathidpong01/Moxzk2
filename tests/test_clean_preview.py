import os
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from types import SimpleNamespace

import numpy as np
import pytest
from PySide6 import QtCore, QtTest, QtWidgets

from app.ui.clean_preview import CleanPreviewDialog


@pytest.fixture
def dialog():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    image = np.full((120, 160, 3), 240, np.uint8)
    blocks = [SimpleNamespace(text="Keep credit", translation="", xyxy=(10, 10, 30, 30)),
              SimpleNamespace(text="Clean dialogue", translation="", xyxy=(50, 40, 90, 70))]
    widget = CleanPreviewDialog(image, blocks, [1])
    widget.show()
    app.processEvents()
    widget.view.fit_image()
    yield widget
    assert np.all(image == 240)
    widget.close()
    widget.deleteLater()
    QtCore.QCoreApplication.sendPostedEvents(None, QtCore.QEvent.Type.DeferredDelete)
    app.processEvents()


def stroke(view, start, end):
    first = view.mapFromScene(QtCore.QPointF(*start))
    last = view.mapFromScene(QtCore.QPointF(*end))
    QtTest.QTest.mousePress(view.viewport(), QtCore.Qt.MouseButton.LeftButton, pos=first)
    QtTest.QTest.mouseMove(view.viewport(), last)
    QtTest.QTest.mouseRelease(view.viewport(), QtCore.Qt.MouseButton.LeftButton, pos=last)


def test_paint_erase_strokes_undo_redo_without_mutating_source(dialog):
    mask = np.zeros(dialog.image.shape[:2], np.uint8)
    dialog.set_mask(mask)
    dialog.view.set_mode("add")
    stroke(dialog.view, (30, 30), (90, 30))
    painted = dialog.view.mask_array()
    assert painted[30, 60] == 255 and painted[100, 120] == 0
    assert not mask.any()
    assert dialog.view.undo_stack.count() == 1
    dialog.view.undo_stack.undo()
    assert not dialog.view.mask_array().any()
    dialog.view.undo_stack.redo()
    np.testing.assert_array_equal(dialog.view.mask_array(), painted)
    dialog.view.set_mode("erase")
    stroke(dialog.view, (60, 25), (60, 35))
    assert dialog.view.mask_array()[30, 60] == 0
    assert dialog.view.undo_stack.count() == 2
    dialog.view.undo_stack.undo()
    np.testing.assert_array_equal(dialog.view.mask_array(), painted)


def test_selection_and_method_invalidate_preview_and_mask(dialog):
    assert [block.text for block in dialog.selected_blocks()] == ["Clean dialogue"]
    mask = np.full(dialog.image.shape[:2], 255, np.uint8)
    dialog.set_mask(mask)
    dialog.set_result(np.zeros_like(dialog.image))
    revision = dialog.revision
    dialog.list.item(0).setCheckState(QtCore.Qt.CheckState.Checked)
    assert dialog.revision > revision and dialog.result is None
    assert not dialog.view.mask_array().any()
    assert not dialog.preview_button.isEnabled() and not dialog.apply_button.isEnabled()
    assert dialog.view.undo_stack.count() == 0
    dialog.set_mask(mask)
    dialog.set_result(np.zeros_like(dialog.image))
    dialog.method.setCurrentIndex(1)
    assert dialog.result is None and not dialog.view.mask_array().any()
    dialog.none_button.click()
    assert not dialog.selected_blocks() and not dialog.generate_button.isEnabled()
    dialog.all_button.click()
    assert len(dialog.selected_blocks()) == 2


def test_edit_after_preview_restores_red_mask_and_requires_new_preview(dialog):
    dialog.set_mask(np.zeros(dialog.image.shape[:2], np.uint8))
    dialog.set_result(np.zeros_like(dialog.image))
    assert dialog.show_result.isChecked() and not dialog.show_mask.isChecked()
    revision = dialog.revision
    dialog.view.set_mode("add")
    stroke(dialog.view, (20, 20), (50, 20))
    assert dialog.revision > revision and dialog.result is None
    assert dialog.show_mask.isChecked() and dialog.view.overlay.isVisible()
    assert not dialog.show_result.isChecked()
    assert dialog.preview_button.isEnabled() and not dialog.apply_button.isEnabled()
    assert dialog.view.picture.pixmap().toImage().pixelColor(0, 0).red() == 240


def test_busy_locks_edit_actions_and_accept_requires_result(dialog):
    dialog.accept()
    assert dialog.isVisible()
    QtTest.QTest.keyClick(dialog, QtCore.Qt.Key.Key_Return)
    assert dialog.isVisible()
    dialog.set_mask(np.full(dialog.image.shape[:2], 255, np.uint8))
    dialog.view.set_mode("erase")
    stroke(dialog.view, (20, 20), (50, 20))
    dialog.set_result(np.zeros_like(dialog.image))
    before = dialog.view.mask_array()
    dialog.set_busy(True)
    for control in (dialog.list, dialog.method, dialog.view, dialog.all_button,
                    dialog.none_button, dialog.undo_action, dialog.redo_action,
                    dialog.generate_button, dialog.preview_button, dialog.apply_button):
        assert not control.isEnabled()
    QtTest.QTest.keyClick(dialog, QtCore.Qt.Key.Key_Z, QtCore.Qt.KeyboardModifier.ControlModifier)
    np.testing.assert_array_equal(dialog.view.mask_array(), before)
    dialog.accept()
    assert dialog.isVisible()
    dialog.set_busy(False)
    assert dialog.undo_action.isEnabled()
    dialog.accept()
    assert dialog.result is not None
    assert not dialog.isVisible()


def test_escape_during_stroke_restores_mask_without_undo_entry(dialog):
    dialog.set_mask(np.zeros(dialog.image.shape[:2], np.uint8))
    dialog.view.set_mode("add")
    pos = dialog.view.mapFromScene(QtCore.QPointF(40, 40))
    QtTest.QTest.mousePress(dialog.view.viewport(), QtCore.Qt.MouseButton.LeftButton, pos=pos)
    assert dialog.view.mask_array().any()
    QtTest.QTest.keyClick(dialog.view, QtCore.Qt.Key.Key_Escape)
    QtTest.QTest.mouseRelease(dialog.view.viewport(), QtCore.Qt.MouseButton.LeftButton, pos=pos)
    assert not dialog.view.mask_array().any()
    assert dialog.view.undo_stack.count() == 0 and dialog.isVisible()


def test_reject_is_disposable_and_checks_mask_shape(dialog):
    with pytest.raises(ValueError, match="size"):
        dialog.set_mask(np.zeros((10, 10), np.uint8))
    with pytest.raises(ValueError, match="size"):
        dialog.set_result(np.zeros((10, 10, 3), np.uint8))
    dialog.set_mask(np.full(dialog.image.shape[:2], 255, np.uint8))
    dialog.set_result(np.zeros_like(dialog.image))
    dialog.reject()
    assert not dialog.isVisible()
    assert np.all(dialog.image == 240)
