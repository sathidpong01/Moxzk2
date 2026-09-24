import numpy as np
from PySide6.QtCore import QPoint, Qt
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication, QGraphicsView, QLineEdit

from app.ui.canvas.image_viewer import ImageViewer
from controller import Moxzk


def _viewer():
    app = QApplication.instance() or QApplication([])
    viewer = ImageViewer(None)
    viewer.resize(350, 350)
    viewer.show()
    viewer.display_image_array(np.zeros((1000, 1000, 3), dtype=np.uint8))
    item = viewer.add_text_item({
        "text": "Hello",
        "position": (450, 450),
        "font_size": 20,
        "text_color": "#000000",
        "outline_color": "#ffffff",
    })
    viewer.resetTransform()
    viewer.centerOn(500, 500)
    app.processEvents()
    return app, viewer, item


def test_space_hold_pans_over_text_and_restores_the_brush():
    app, viewer, item = _viewer()
    viewer.set_tool("brush")
    viewer.setFocus()

    QTest.keyPress(viewer, Qt.Key.Key_Space)
    app.processEvents()
    assert viewer.current_tool == "pan"
    assert viewer.dragMode() == QGraphicsView.DragMode.ScrollHandDrag
    assert viewer.isInteractive()

    point = viewer.mapFromScene(item.mapToScene(item.boundingRect().center()))
    start_scroll = viewer.horizontalScrollBar().value()
    start_pos = item.pos()
    QTest.mousePress(viewer.viewport(), Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier, point)
    app.processEvents()
    QTest.mouseMove(viewer.viewport(), point - QPoint(50, 50))
    app.processEvents()
    QTest.mouseRelease(viewer.viewport(), Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier, point - QPoint(50, 50))

    assert viewer.horizontalScrollBar().value() > start_scroll
    assert item.pos() == start_pos
    assert not item.selected

    QTest.keyRelease(viewer, Qt.Key.Key_Space)
    assert viewer.current_tool == "brush"
    assert viewer.dragMode() == QGraphicsView.DragMode.NoDrag
    assert not viewer.isInteractive()
    viewer.close()


def test_space_still_types_when_editing_a_text_object():
    app, viewer, item = _viewer()
    item.enter_editing_mode()
    app.processEvents()

    QTest.keyClick(viewer, Qt.Key.Key_Space)

    assert item.toPlainText() == "Hello "
    assert viewer.current_tool is None
    assert not viewer._space_pan_active
    viewer.close()


def test_pan_tool_drag_uses_the_same_path():
    app, viewer, item = _viewer()
    viewer.set_tool("pan")
    point = viewer.mapFromScene(item.mapToScene(item.boundingRect().center()))
    start_scroll = viewer.verticalScrollBar().value()

    QTest.mousePress(viewer.viewport(), Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier, point)
    QTest.mouseMove(viewer.viewport(), point - QPoint(40, 40))
    QTest.mouseRelease(viewer.viewport(), Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier, point - QPoint(40, 40))

    assert viewer.verticalScrollBar().value() > start_scroll
    assert not item.selected
    assert viewer.current_tool == "pan"
    viewer.close()


def test_releasing_space_before_mouse_does_not_leave_pan_active():
    app, viewer, item = _viewer()
    viewer.set_tool("brush")
    viewer.setFocus()
    QTest.keyPress(viewer, Qt.Key.Key_Space)
    point = viewer.mapFromScene(item.mapToScene(item.boundingRect().center()))
    QTest.mousePress(viewer.viewport(), Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier, point)
    assert viewer.panning

    QTest.keyRelease(viewer, Qt.Key.Key_Space)
    assert viewer.current_tool == "brush"
    assert not viewer.panning
    QTest.mouseRelease(viewer.viewport(), Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier, point)
    viewer.close()


def test_space_pan_ends_on_focus_loss_and_keeps_a_new_tool_choice():
    app, viewer, _ = _viewer()
    viewer.set_tool("brush")
    viewer.setFocus()
    QTest.keyPress(viewer, Qt.Key.Key_Space)
    viewer.set_tool("eraser")
    assert viewer.current_tool == "pan"

    editor = QLineEdit()
    editor.show()
    editor.setFocus()
    app.processEvents()

    assert viewer.current_tool == "eraser"
    assert not viewer._space_pan_active
    viewer.close()
    editor.close()


def test_space_pan_works_after_clicking_a_tool_button_without_stealing_text_input():
    app = QApplication.instance() or QApplication([])
    window = Moxzk()
    try:
        window.show()
        window.show_main_page()
        window.image_viewer.display_image_array(np.zeros((600, 600, 3), dtype=np.uint8))
        window.central_stack.setCurrentWidget(window.image_viewer)
        app.processEvents()

        QTest.mouseClick(window.brush_button, Qt.MouseButton.LeftButton)
        window.brush_button.setFocus()
        app.processEvents()
        assert QApplication.focusWidget() is window.brush_button
        assert window.image_viewer.current_tool == "brush"

        QTest.keyPress(window.brush_button, Qt.Key.Key_Space)
        assert window.image_viewer.current_tool == "pan"
        QTest.keyRelease(window.brush_button, Qt.Key.Key_Space)
        assert window.image_viewer.current_tool == "brush"

        window.t_text_edit.setFocus()
        app.processEvents()
        QTest.keyClick(window.t_text_edit, Qt.Key.Key_Space)
        assert window.t_text_edit.toPlainText() == " "
        assert window.image_viewer.current_tool == "brush"
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        app.processEvents()
