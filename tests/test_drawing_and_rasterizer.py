from __future__ import annotations

import unittest
import numpy as np

from PySide6.QtCore import Qt, QPointF
from PySide6.QtGui import QColor, QPainterPath
from PySide6.QtWidgets import QApplication, QGraphicsPathItem, QGraphicsScene

from app.ui.canvas.stroke_data import StrokeData, StrokeKind
from app.ui.canvas.stroke_rasterizer import StrokeRasterizer
from app.ui.canvas.canvas_context import CanvasContext
from app.ui.commands.brush import BrushStrokeCommand, EraseUndoCommand


# Ensure QApplication instance exists for QGraphicsScene / QPainter operations
app = QApplication.instance()
if app is None:
    app = QApplication([])


class TestStrokeData(unittest.TestCase):
    def test_stroke_data_default_and_roundtrip(self):
        path = QPainterPath()
        path.moveTo(0, 0)
        path.lineTo(50, 50)

        stroke = StrokeData(
            path=path,
            kind=StrokeKind.REPAIR,
            color=QColor(255, 255, 255),
            width=15,
        )
        self.assertEqual(stroke.kind, StrokeKind.REPAIR)
        self.assertEqual(stroke.width, 15)

        # Roundtrip to properties dict
        props = stroke.to_properties_dict()
        self.assertEqual(props["kind"], "repair")
        self.assertEqual(props["width"], 15)

        restored = StrokeData.from_properties_dict(props)
        self.assertEqual(restored.kind, StrokeKind.REPAIR)
        self.assertEqual(restored.width, 15)
        self.assertEqual(restored.color, QColor(255, 255, 255))

    def test_graphics_item_roundtrip(self):
        path = QPainterPath()
        path.addRect(10, 10, 30, 30)

        stroke = StrokeData(
            path=path,
            kind=StrokeKind.MASK,
            color=QColor(255, 0, 0, 100),
            width=20,
        )

        item = stroke.to_graphics_item()
        self.assertIsInstance(item, QGraphicsPathItem)
        self.assertEqual(item.data(1), "mask")

        extracted = StrokeData.from_graphics_item(item)
        self.assertEqual(extracted.kind, StrokeKind.MASK)
        self.assertEqual(extracted.width, 20)


class TestStrokeRasterizer(unittest.TestCase):
    def test_rasterize_mask_and_repair_separation(self):
        path1 = QPainterPath()
        path1.moveTo(10, 10)
        path1.lineTo(90, 10)

        path2 = QPainterPath()
        path2.moveTo(10, 50)
        path2.lineTo(90, 50)

        mask_stroke = StrokeData(path=path1, kind=StrokeKind.MASK, width=10)
        repair_stroke = StrokeData(path=path2, kind=StrokeKind.REPAIR, color=QColor(0, 255, 0, 255), width=10)

        strokes = [mask_stroke, repair_stroke]

        # 1. Mask rasterization: should only contain mask_stroke, repair_stroke must be ignored
        mask = StrokeRasterizer.rasterize_mask(strokes, width=100, height=100, brush_size=10)
        self.assertIsNotNone(mask)
        self.assertEqual(mask.shape, (100, 100))
        # Point on mask line (y=10) must be 255
        self.assertEqual(mask[10, 50], 255)
        # Point on repair line (y=50) must be 0 in mask
        self.assertEqual(mask[50, 50], 0)

        # 2. Repair rasterization: should only render repair_stroke
        repair_rgba = StrokeRasterizer.rasterize_repair(strokes, width=100, height=100)
        self.assertEqual(repair_rgba.shape, (100, 100, 4))
        # Alpha at y=50 must be > 0 (green repair stroke)
        self.assertGreater(repair_rgba[50, 50, 3], 0)
        # Alpha at y=10 must be 0 (mask stroke not rendered in repair layer)
        self.assertEqual(repair_rgba[10, 50, 3], 0)

    def test_extract_strokes_from_headless_scene(self):
        scene = QGraphicsScene()
        path = QPainterPath()
        path.addEllipse(0, 0, 20, 20)

        stroke = StrokeData(path=path, kind=StrokeKind.REPAIR)
        item = stroke.to_graphics_item()
        scene.addItem(item)

        extracted = StrokeRasterizer.extract_strokes_from_scene(scene)
        self.assertEqual(len(extracted), 1)
        self.assertEqual(extracted[0].kind, StrokeKind.REPAIR)


class TestHeadlessCommands(unittest.TestCase):
    def test_brush_stroke_command_on_headless_scene(self):
        """Verify BrushStrokeCommand works directly on QGraphicsScene without ImageViewer."""
        scene = QGraphicsScene()
        path = QPainterPath()
        path.addRect(0, 0, 10, 10)

        item = QGraphicsPathItem(path)
        cmd = BrushStrokeCommand(scene, item)

        # Redo adds item to scene
        cmd.redo()
        self.assertEqual(len(scene.items()), 1)

        # Undo removes item from scene
        cmd.undo()
        self.assertEqual(len(scene.items()), 0)


if __name__ == "__main__":
    unittest.main()
