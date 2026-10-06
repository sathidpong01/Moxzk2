import unittest

from PySide6.QtCore import Qt
from PySide6.QtGui import QColor, QPainterPath, QPen, QPixmap, QTransform
from PySide6.QtWidgets import QApplication, QGraphicsPixmapItem, QGraphicsScene

from app.ui.canvas.drawing_manager import DrawingManager
from app.ui.commands.brush import ClearBrushStrokesCommand
from app.ui.commands.base import PathCommandBase


class _Viewer:
    def __init__(self):
        self._scene = QGraphicsScene()
        self.photo = QGraphicsPixmapItem(QPixmap(20, 20))
        self._scene.addItem(self.photo)
        self.current_tool = "repair"
        self.installed_cursor = None

    def setCursor(self, cursor):
        self.installed_cursor = cursor

    def viewport(self):
        return self

    def transform(self):
        return QTransform()

    def devicePixelRatioF(self):
        return 1


class RepairBrushTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QApplication.instance() or QApplication([])

    @staticmethod
    def _path():
        path = QPainterPath()
        path.moveTo(2, 2)
        path.lineTo(10, 10)
        return path

    def test_repair_stroke_is_opaque_and_not_treated_as_mask(self):
        scene = QGraphicsScene()
        item = scene.addPath(
            self._path(),
            QPen(QColor("white"), 5, Qt.SolidLine, Qt.RoundCap, Qt.RoundJoin),
        )
        item.setData(1, "repair")

        self.assertTrue(DrawingManager.is_repair_item(item))

    def test_clear_mask_command_preserves_repair_strokes(self):
        viewer = _Viewer()
        repair = viewer._scene.addPath(self._path(), QPen(QColor("white"), 5))
        repair.setData(1, "repair")
        mask_color = QColor(255, 0, 0, 100)
        mask = viewer._scene.addPath(self._path(), QPen(mask_color, 5))

        ClearBrushStrokesCommand(viewer).redo()

        self.assertIn(repair, viewer._scene.items())
        self.assertNotIn(mask, viewer._scene.items())

    def test_repair_stroke_remains_above_image_after_undo_recreation(self):
        scene = QGraphicsScene()
        item = scene.addPath(self._path(), QPen(QColor("white"), 5))
        item.setData(1, "repair")
        properties = PathCommandBase.save_path_properties(item)

        restored = PathCommandBase.create_path_item(properties)

        self.assertEqual(restored.zValue(), 0.7)

    def test_alt_sampling_uses_eyedropper_and_restores_repair_cursor(self):
        viewer = _Viewer()
        manager = DrawingManager(viewer)

        manager.update_cursor(sampling_color=True)
        self.assertTrue(manager._sampling_color)
        self.assertEqual(
            viewer.installed_cursor.pixmap().cacheKey(),
            manager.eyedropper_cursor.pixmap().cacheKey(),
        )

        manager.update_cursor(sampling_color=False)
        self.assertFalse(manager._sampling_color)
        self.assertEqual(
            viewer.installed_cursor.pixmap().cacheKey(),
            manager.repair_cursor.pixmap().cacheKey(),
        )

    def test_mask_brush_color_dot_is_at_the_drawing_hotspot(self):
        viewer = _Viewer()
        manager = DrawingManager(viewer)
        cursor = manager.brush_cursor
        hotspot = cursor.hotSpot()

        self.assertEqual(
            cursor.pixmap().toImage().pixelColor(hotspot),
            QColor(255, 0, 0),
        )

    def test_sampled_color_is_used_by_cursor_swatch(self):
        viewer = _Viewer()
        source = QPixmap(20, 20)
        sampled = QColor(17, 93, 211)
        source.fill(sampled)
        viewer.photo.setPixmap(source)
        manager = DrawingManager(viewer)
        manager.update_cursor(sampling_color=True)

        self.assertTrue(manager.sample_repair_color(viewer.photo.scenePos() + viewer.photo.boundingRect().center()))
        self.assertEqual(manager.repair_color, sampled)
        self.assertTrue(manager._sampling_color)

        swatch_image = manager.eyedropper_cursor.pixmap().toImage()
        hotspot = manager.eyedropper_cursor.hotSpot()
        self.assertEqual(swatch_image.pixelColor(hotspot), sampled)
        swatch_colors = {
            swatch_image.pixelColor(x, y).rgb()
            for x in range(swatch_image.width())
            for y in range(swatch_image.height())
        }
        self.assertIn(sampled.rgb(), swatch_colors)


if __name__ == "__main__":
    unittest.main()
