import os
import tempfile
import unittest
from unittest.mock import patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtCore, QtGui, QtWidgets, QtTest

from app.ui.canvas.image_viewer import ImageViewer
from app.ui.color_picker import ColorPickerPopup
from app.ui.dayu_widgets import dayu_theme


class ColorPickerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.settings = QtCore.QSettings(self.temp.name + "/colors.ini", QtCore.QSettings.IniFormat)
        self.window = QtWidgets.QWidget()
        layout = QtWidgets.QVBoxLayout(self.window)
        self.viewer = ImageViewer(self.window)
        layout.addWidget(self.viewer)
        self.anchor = QtWidgets.QPushButton("Color")
        layout.addWidget(self.anchor)
        pixmap = QtGui.QPixmap(200, 200)
        pixmap.fill(QtGui.QColor("#175bd3"))
        self.viewer.photo.setPixmap(pixmap)
        self.viewer.empty = False
        self.viewer.setSceneRect(0, 0, 200, 200)
        self.window.resize(650, 650)
        self.window.show()
        self.app.processEvents()
        self.popup = ColorPickerPopup(self.anchor, QtGui.QColor("#123456"), "Text color", self.viewer, self.settings)
        self.popup._position()
        self.app.installEventFilter(self.popup)
        self.popup.show()
        self.app.processEvents()

    def tearDown(self):
        self.app.removeEventFilter(self.popup)
        self.popup._finish(None)
        self.popup.deleteLater()
        self.window.close()
        self.window.deleteLater()
        self.app.processEvents()
        self.temp.cleanup()

    def test_inputs_cancel_and_recent_colors_only_commit_on_apply(self):
        popup = self.popup
        self.assertEqual(popup.hex_edit.text(), "#123456")
        self.assertEqual(popup.grab().toImage().pixelColor(4, 4), QtGui.QColor(dayu_theme.background_color))
        self.assertTrue(popup.windowFlags() & QtCore.Qt.Popup)
        QtTest.QTest.keyClick(popup.plane, QtCore.Qt.Key_Right)
        self.assertNotEqual(popup.color.name(), "#123456")
        popup.hex_edit.setFocus()
        popup.hex_edit.selectAll()
        QtTest.QTest.keyClicks(popup.hex_edit, "FF0000")
        self.assertEqual([s.value() for s in popup.rgb], [255, 0, 0])
        QtTest.QTest.keyClick(popup.hex_edit, QtCore.Qt.Key_Backspace)
        self.assertFalse(popup.apply_button.isEnabled())
        popup._accept()
        self.assertFalse(popup._finished)
        popup.set_color(QtGui.QColor("red"))
        popup._finish(None)
        self.assertIsNone(popup.result)
        self.assertIsNone(self.settings.value("color_picker/recent_colors"))
        popup = ColorPickerPopup(self.anchor, QtGui.QColor("#123456"), "Text color", settings=self.settings)
        popup.set_color(QtGui.QColor("red"))
        popup._accept()
        self.assertEqual(popup.result.name(), "#ff0000")
        self.assertEqual(self.settings.value("color_picker/recent_colors"), ["#ff0000"])
        popup.deleteLater()

    def test_eyedropper_consumes_click_and_restores_cursor_and_selection(self):
        marker = self.viewer.scene().addRect(20, 20, 100, 100)
        marker.setFlag(QtWidgets.QGraphicsItem.ItemIsSelectable)
        marker.setSelected(True)
        self.viewer.current_tool = "repair"
        self.viewer.drawing_manager.update_cursor()
        viewport = self.viewer.viewport()
        cursor = viewport.cursor()
        tracking = viewport.hasMouseTracking()
        repair_color = QtGui.QColor(self.viewer.drawing_manager.repair_color)
        self.popup._start_sampling()
        self.assertFalse(self.popup.isVisible())
        position = self.viewer.mapFromScene(QtCore.QPointF(50, 50))
        QtTest.QTest.mouseClick(viewport, QtCore.Qt.LeftButton, pos=position)
        self.app.processEvents()
        self.assertTrue(self.popup.isVisible())
        self.assertEqual(self.popup.color.name(), "#175bd3")
        self.assertEqual(self.popup.original.name(), "#123456")
        self.assertEqual(self.viewer.current_tool, "repair")
        self.assertEqual(self.viewer.drawing_manager.repair_color, repair_color)
        self.assertIsNone(self.viewer.drawing_manager.current_path)
        self.assertTrue(marker.isSelected())
        self.assertEqual(viewport.cursor().pixmap().cacheKey(), cursor.pixmap().cacheKey())
        self.assertEqual(viewport.hasMouseTracking(), tracking)
        self.assertIsNone(self.settings.value("color_picker/recent_colors"))
        self.popup._start_sampling()
        QtTest.QTest.keyClick(viewport, QtCore.Qt.Key_Escape)
        self.assertTrue(self.popup.isVisible())
        self.assertEqual(self.popup.color.name(), "#175bd3")
        self.assertFalse(self.popup._sampling)

    def test_sampler_handles_transformed_hidpi_patch_and_transparent_pixels(self):
        image = QtGui.QImage(40, 40, QtGui.QImage.Format_ARGB32)
        image.fill(QtGui.QColor("#c02030"))
        image.setPixelColor(30, 20, QtGui.QColor("#35ab40"))
        image.setPixelColor(10, 10, QtCore.Qt.transparent)
        pixmap = QtGui.QPixmap.fromImage(image)
        pixmap.setDevicePixelRatio(2)
        patch = self.viewer.scene().addPixmap(pixmap)
        patch.setOffset(3, 4)
        patch.setPos(50, 60)
        patch.setScale(2)
        patch.setRotation(35)
        patch.setZValue(1)
        sample = self.viewer.drawing_manager.sample_image_color
        self.assertEqual(sample(patch.mapToScene(QtCore.QPointF(18.1, 14.1))).name(), "#35ab40")
        self.assertEqual(sample(patch.mapToScene(QtCore.QPointF(8.1, 9.1))).name(), "#175bd3")
        image.setPixelColor(30, 20, QtGui.QColor(255, 0, 0, 128))
        pixmap = QtGui.QPixmap.fromImage(image)
        pixmap.setDevicePixelRatio(2)
        patch.setPixmap(pixmap)
        self.assertEqual(sample(patch.mapToScene(QtCore.QPointF(18.1, 14.1))).name(), "#8b2d69")
        self.assertIsNone(sample(QtCore.QPointF(-10, -10)))

    def test_choose_loop_survives_hidden_popup_while_sampling(self):
        self.popup._finished = True
        self.popup.hide()
        popup = ColorPickerPopup(self.anchor, QtGui.QColor("#123456"), "Text color", self.viewer, self.settings)
        QtCore.QTimer.singleShot(0, popup._start_sampling)

        def pick_then_accept():
            position = self.viewer.mapFromScene(QtCore.QPointF(50, 50))
            QtTest.QTest.mouseClick(self.viewer.viewport(), QtCore.Qt.LeftButton, pos=position)
            popup._accept()

        QtCore.QTimer.singleShot(25, pick_then_accept)
        watchdog = QtCore.QTimer(popup)
        watchdog.setSingleShot(True)
        watchdog.timeout.connect(lambda: popup._finish(None))
        watchdog.start(1000)
        result = popup.choose()
        watchdog.stop()
        self.assertIsNotNone(result)
        self.assertEqual(result.name(), "#175bd3")
        self.assertFalse(popup._sampling)

    def test_moxzk_caller_applies_sample_as_one_undoable_change(self):
        import numpy as np
        from controller import Moxzk
        from app.ui.canvas.text.text_item_properties import TextItemProperties
        from modules.utils.textblock import TextBlock

        old_format = QtCore.QSettings.defaultFormat()
        QtCore.QSettings.setDefaultFormat(QtCore.QSettings.IniFormat)
        QtCore.QSettings.setPath(QtCore.QSettings.IniFormat, QtCore.QSettings.UserScope, self.temp.name)
        window = None
        try:
            self.popup._finish(None)
            with patch("app.ui.settings.llms_page.LlmsPage.refresh_ollama_models"):
                window = Moxzk()
            window.show()
            path = "color-test.png"
            window.image_files = [path]
            window.curr_img_idx = 0
            window.image_data[path] = np.full((600, 600, 3), (17, 93, 211), dtype=np.uint8)
            window.image_viewer.display_image_array(window.image_data[path])
            window.blk_list = [TextBlock(text_bbox=np.array([50, 50, 250, 200]), translation="Hello")]
            item = window.image_viewer.add_text_item(TextItemProperties(
                text="Hello", text_color=QtGui.QColor("#123456"), position=(50, 70),
                width=200, object_id="color-text"))
            window.text_ctrl.connect_text_item_signals(item, force_reconnect=True)
            item.setSelected(True)
            window.text_ctrl.on_text_item_selected(item)
            window.image_ctrl.save_current_image_state()
            stack = QtGui.QUndoStack(window)
            window.undo_stacks[path] = stack
            window.undo_group.addStack(stack)
            window.undo_group.setActiveStack(stack)
            failures = []

            def sample_and_apply():
                popup = next(w for w in self.app.topLevelWidgets()
                    if isinstance(w, ColorPickerPopup) and w.isVisible())
                try:
                    self.assertEqual(popup.original.name(), "#123456")
                    popup._start_sampling()
                    position = window.image_viewer.mapFromScene(QtCore.QPointF(350, 350))
                    QtTest.QTest.mouseClick(window.image_viewer.viewport(), QtCore.Qt.LeftButton, pos=position)
                    self.assertEqual(item.text_color.name(), "#123456")
                    self.assertTrue(item.isSelected())
                    self.assertEqual(stack.count(), 0)
                    self.assertEqual(popup.color.name(), "#115dd3")
                    popup._accept()
                except Exception as error:
                    failures.append(error)
                    popup._finish(None)

            QtCore.QTimer.singleShot(0, sample_and_apply)
            window.text_ctrl.on_font_color_change()
            self.assertEqual(failures, [])
            self.assertEqual(item.text_color.name(), "#115dd3")
            self.assertEqual(stack.count(), 1)
            stack.undo()
            self.assertEqual(item.text_color.name(), "#123456")
            stack.redo()
            self.assertEqual(item.text_color.name(), "#115dd3")
        finally:
            if window is not None:
                window._skip_close_prompt = True
                window.close()
                # Drain deferred UI animation callbacks before destroying their widgets.
                QtTest.QTest.qWait(300)
                window.deleteLater()
                QtCore.QCoreApplication.sendPostedEvents(window, QtCore.QEvent.DeferredDelete)
            QtCore.QSettings.setDefaultFormat(old_format)


if __name__ == "__main__":
    unittest.main()
