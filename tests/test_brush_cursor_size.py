import os
import unittest

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import numpy as np
from PySide6 import QtCore, QtGui, QtWidgets

from app.ui.canvas.image_viewer import ImageViewer
from app.ui.main_window.tools import ToolStateMixin


class _Tools(ToolStateMixin, QtWidgets.QWidget):
    def __init__(self):
        super().__init__()
        self.image_viewer = ImageViewer(self)


class BrushCursorSizeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def test_tool_size_matches_stroke_at_different_image_sizes_and_zoom(self):
        tools = _Tools()
        viewer = tools.image_viewer
        try:
            for dimensions in ((200, 200), (1400, 900)):
                viewer.display_image_array(np.zeros((*dimensions, 3), dtype=np.uint8), fit=False)
                for tool in ("brush", "repair", "eraser"):
                    for zoom in (0.5, 1, 2):
                        with self.subTest(dimensions=dimensions, tool=tool, zoom=zoom):
                            viewer.setTransform(QtGui.QTransform.fromScale(zoom, zoom))
                            viewer.set_tool(tool)
                            tools.set_brush_eraser_size(14)
                            manager = viewer.drawing_manager
                            if tool == "eraser":
                                radius = manager.eraser_size / 2
                                path = QtGui.QPainterPath()
                                path.addEllipse(QtCore.QPointF(100, 100), radius, radius)
                                # A point outside the advertised radius must survive erase.
                                dot = QtGui.QPainterPath()
                                dot.addEllipse(110, 99, 2, 2)
                                item = viewer.scene().addPath(dot)
                                manager.erase_at(QtCore.QPointF(100, 100))
                                self.assertIn(item, viewer.scene().items())
                                viewer.scene().removeItem(item)
                                scene_diameter = path.boundingRect().width()
                            else:
                                manager.start_stroke(QtCore.QPointF(100, 100))
                                scene_diameter = manager.current_path_item.pen().widthF()
                                viewer.scene().removeItem(manager.current_path_item)
                                manager.current_path = manager.current_path_item = None
                            cursor = viewer.viewport().cursor()
                            screen_diameter = cursor.pixmap().width() / cursor.pixmap().devicePixelRatio() - 14
                            self.assertAlmostEqual(screen_diameter, scene_diameter * zoom, delta=1)
                            # Zooming must refresh the active cursor without a mouse move.
                            viewer.scale(1.25, 1.25)
                            cursor = viewer.viewport().cursor()
                            screen_diameter = cursor.pixmap().width() / cursor.pixmap().devicePixelRatio() - 14
                            self.assertAlmostEqual(screen_diameter, scene_diameter * zoom * 1.25, delta=1)
        finally:
            tools.deleteLater()

    def test_mask_keeps_each_strokes_drawn_width_after_size_changes(self):
        tools = _Tools()
        viewer = tools.image_viewer
        try:
            viewer.display_image_array(np.zeros((200, 200, 3), dtype=np.uint8), fit=False)
            viewer.set_tool("brush")
            for size, y in ((10, 40), (28, 120)):
                tools.set_brush_eraser_size(size)
                manager = viewer.drawing_manager
                manager.start_stroke(QtCore.QPointF(20, y))
                manager.continue_stroke(QtCore.QPointF(180, y))
                manager.end_stroke()
            mask = viewer.get_mask_for_inpainting()
            # Preserve the existing one-pixel cleanup margin on each side.
            self.assertEqual(np.count_nonzero(mask[:80, 100]), 12)
            self.assertEqual(np.count_nonzero(mask[80:, 100]), 30)
        finally:
            tools.deleteLater()

    def test_fit_restored_zoom_and_hidpi_keep_logical_cursor_size(self):
        tools = _Tools()
        viewer = tools.image_viewer
        try:
            viewer.display_image_array(np.zeros((200, 200, 3), dtype=np.uint8), fit=False)
            viewer.set_tool("repair")
            tools.set_brush_eraser_size(14)
            viewport = viewer.viewport()
            for ratio in (1, 1.25, 2):
                viewport.devicePixelRatioF = lambda value=ratio: value
                for change in (viewer.fitInView, viewer.resetTransform,
                               lambda: viewer.setTransform(QtGui.QTransform.fromScale(0.75, 0.75))):
                    change()
                    cursor = viewport.cursor()
                    pixmap = cursor.pixmap()
                    self.assertEqual(pixmap.devicePixelRatio(), ratio)
                    scale = viewer.transform().m11()
                    self.assertAlmostEqual(pixmap.width() / ratio - 14, 14 * scale, delta=1)
                    pixel = QtCore.QPoint(round(cursor.hotSpot().x() * ratio), round(cursor.hotSpot().y() * ratio))
                    # Fractional DPI antialiases the small center-dot border.
                    for actual, expected in zip(pixmap.toImage().pixelColor(pixel).getRgb()[:3],
                                                viewer.drawing_manager.repair_color.getRgb()[:3]):
                        self.assertAlmostEqual(actual, expected, delta=12)
        finally:
            tools.deleteLater()


if __name__ == "__main__":
    unittest.main()
