import os
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import pytest
from PySide6 import QtCore, QtGui, QtWidgets, QtTest
from app.ui.canvas.image_viewer import ImageViewer
from test_text_group_tools import text_window as text_window


@pytest.mark.parametrize("pan", ["middle", "space", "tool"])
def test_zoom_control_stays_anchored_while_pan_is_still_held(pan):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    viewer = ImageViewer(None)
    viewer.resize(500, 400)
    image = QtGui.QPixmap(1600, 1600)
    image.fill(QtCore.Qt.white)
    viewer.setPhoto(image, fit=False)
    viewer.show()
    viewer.resetTransform()
    viewer.centerOn(800, 800)
    viewer.setFocus()
    QtTest.QTest.qWait(20)
    if pan == "space":
        QtTest.QTest.keyPress(viewer, QtCore.Qt.Key_Space)
    elif pan == "tool":
        viewer.set_tool("pan")
    button = QtCore.Qt.MiddleButton if pan == "middle" else QtCore.Qt.LeftButton
    control = viewer.zoom_control
    geometry = control.geometry()
    scroll = viewer.horizontalScrollBar().value()
    start = viewer.viewport().rect().center()
    end = start - QtCore.QPoint(70, 40)
    try:
        QtTest.QTest.mousePress(viewer.viewport(), button, pos=start)
        for delta in (QtCore.QPoint(20, 10), QtCore.QPoint(45, 25), QtCore.QPoint(70, 40)):
            QtTest.QTest.mouseMove(viewer.viewport(), start - delta)
            app.processEvents()
            assert viewer.panning
            assert viewer.horizontalScrollBar().value() != scroll
            assert control.geometry() == geometry
            assert control.value.text() == "100%"
            assert control.isVisible()
            assert QtWidgets.QApplication.widgetAt(control.plus.mapToGlobal(control.plus.rect().center())) is control.plus
    finally:
        QtTest.QTest.mouseRelease(viewer.viewport(), button, pos=end)
        if pan == "space":
            QtTest.QTest.keyRelease(viewer, QtCore.Qt.Key_Space)
        viewer.close()


def test_zoom_overlay_buttons_transform_sync_and_viewport_geometry():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    viewer = ImageViewer(None)
    viewer.resize(700, 500)
    viewer.show()
    control = viewer.zoom_control
    assert control.isHidden()
    image = QtGui.QPixmap(800, 600)
    image.fill(QtCore.Qt.white)
    viewer.setPhoto(image)
    viewer.resetTransform()
    assert control.value.text() == "100%"
    QtTest.QTest.mouseClick(control.plus, QtCore.Qt.LeftButton)
    assert control.value.text() == "125%"
    QtTest.QTest.mouseClick(control.minus, QtCore.Qt.LeftButton)
    assert control.value.text() == "100%"
    viewer.scale(0.5, 0.5)
    assert control.value.text() == "50%"
    wheel = QtGui.QWheelEvent(QtCore.QPointF(50, 50), QtCore.QPointF(50, 50),
                             QtCore.QPoint(), QtCore.QPoint(0, 120), QtCore.Qt.NoButton,
                             QtCore.Qt.ControlModifier, QtCore.Qt.NoScrollPhase, False)
    QtWidgets.QApplication.sendEvent(viewer.viewport(), wheel)
    assert control.value.text() == "62.5%"
    viewer.fitInView()
    assert float(control.value.text().rstrip("%")) == pytest.approx(viewer.transform().m11() * 100, abs=0.01)
    viewer.resize(600, 400)
    QtTest.QTest.qWait(20)
    assert viewer.viewport().rect().contains(control.geometry())
    assert abs(control.geometry().center().x() - viewer.viewport().rect().center().x()) <= 1
    assert control.parentWidget() is viewer
    assert all(item is not control for item in viewer.scene().items())
    viewer.clear_scene()
    assert control.isHidden() and not viewer.hasPhoto()
    viewer.setPhoto(image, fit=False)
    assert not control.isHidden()
    viewer.setPhoto(None)
    assert control.isHidden()
    viewer.close()


def test_zoom_shortcuts_custom_bindings_and_no_document_edit(text_window):
    window, _items, stack = text_window
    viewer = window.image_viewer
    window.set_project_clean()
    window.activateWindow()
    viewer.setFocus()
    QtWidgets.QApplication.processEvents()
    viewer.resetTransform()
    QtTest.QTest.keyClick(viewer.viewport(), QtCore.Qt.Key_Plus, QtCore.Qt.ControlModifier)
    assert viewer.zoom_control.value.text() == "125%"
    viewer.resetTransform()
    QtTest.QTest.keyClick(viewer.viewport(), QtCore.Qt.Key_Equal, QtCore.Qt.ControlModifier)
    assert viewer.zoom_control.value.text() == "125%"
    QtTest.QTest.keyClick(viewer.viewport(), QtCore.Qt.Key_Minus, QtCore.Qt.ControlModifier)
    assert viewer.zoom_control.value.text() == "100%"
    settings = QtCore.QSettings("Moxzk", "Moxzk")
    settings.setValue("shortcuts/zoom_in", "Alt+I")
    window.shortcut_ctrl.apply_shortcuts()
    assert "Alt+I" in viewer.zoom_control.plus.toolTip()
    QtTest.QTest.keyClick(viewer.viewport(), QtCore.Qt.Key_I, QtCore.Qt.AltModifier)
    assert viewer.zoom_control.value.text() == "125%"
    assert not window.has_unsaved_changes() and stack.count() == 0
