from __future__ import annotations

import logging
from typing import Any, Sequence
import numpy as np

from PySide6.QtCore import Qt, QPointF
from PySide6.QtGui import QBrush, QColor, QImage, QPainter, QPen
from PySide6.QtWidgets import QGraphicsPathItem, QGraphicsScene

import imkit as imk
from app.ui.canvas.stroke_data import StrokeData, StrokeKind

logger = logging.getLogger(__name__)


class StrokeRasterizer:
    """
    Renders vector canvas strokes to raster mask arrays (uint8)
    or transparent RGBA repair artwork layers.

    Decoupled from interactive tool/mouse events and ImageViewer.
    """

    @staticmethod
    def extract_strokes_from_scene(
        scene: QGraphicsScene,
        exclude_item: Any = None,
    ) -> list[StrokeData]:
        """Extract all valid StrokeData objects currently on a QGraphicsScene."""
        strokes: list[StrokeData] = []
        if scene is None:
            return strokes

        for item in scene.items():
            if isinstance(item, QGraphicsPathItem) and item != exclude_item:
                try:
                    stroke = StrokeData.from_graphics_item(item)
                    strokes.append(stroke)
                except Exception as e:
                    logger.warning("Could not extract StrokeData from item: %s", e)
        return strokes

    @staticmethod
    def rasterize_mask(
        strokes: Sequence[StrokeData],
        width: int,
        height: int,
        offset: QPointF | None = None,
    ) -> np.ndarray | None:
        """
        Rasterize mask and segmentation strokes to a binary uint8 mask (0 or 255).
        Repair strokes are strictly excluded from the inpainting mask.
        """
        if width <= 0 or height <= 0 or not strokes:
            return None

        # Filter out repair strokes
        mask_strokes = [s for s in strokes if s.kind != StrokeKind.REPAIR]
        if not mask_strokes:
            return None

        human_qimg = QImage(width, height, QImage.Format_Grayscale8)
        gen_qimg = QImage(width, height, QImage.Format_Grayscale8)
        human_qimg.fill(0)
        gen_qimg.fill(0)

        human_painter = QPainter(human_qimg)
        gen_painter = QPainter(gen_qimg)

        gen_pen = QPen(Qt.PenStyle.NoPen)
        fill_brush = QBrush(QColor(255, 255, 255))

        human_painter.setBrush(fill_brush)
        gen_painter.setPen(gen_pen)
        gen_painter.setBrush(fill_brush)

        dx = offset.x() if offset else 0.0
        dy = offset.y() if offset else 0.0

        for stroke in mask_strokes:
            painter = gen_painter if stroke.kind == StrokeKind.SEGMENTATION else human_painter
            painter.save()
            if stroke.kind != StrokeKind.SEGMENTATION:
                painter.setPen(QPen(QColor(255, 255, 255), stroke.width,
                                    stroke.style, stroke.cap, stroke.join))
            if dx != 0.0 or dy != 0.0:
                painter.translate(dx, dy)
            painter.drawPath(stroke.path)
            painter.restore()

        human_painter.end()
        gen_painter.end()

        def _to_np(qimg: QImage) -> np.ndarray:
            if qimg.width() <= 0 or qimg.height() <= 0:
                return np.zeros((max(1, qimg.height()), max(1, qimg.width())), dtype=np.uint8)
            ptr = qimg.constBits()
            arr = np.array(ptr).reshape(qimg.height(), qimg.bytesPerLine())
            return arr[:, :qimg.width()]

        human_mask = _to_np(human_qimg)
        gen_mask = _to_np(gen_qimg)

        # Human brush strokes are dilated for forgiving manual cleanup.
        human_mask = imk.dilate(human_mask, np.ones((3, 3), np.uint8), iterations=1)

        # Combine masks
        final_mask = np.where((human_mask > 0) | (gen_mask > 0), 255, 0).astype(np.uint8)
        return final_mask

    @staticmethod
    def rasterize_repair(
        strokes: Sequence[StrokeData],
        width: int,
        height: int,
        offset: QPointF | None = None,
    ) -> np.ndarray:
        """
        Rasterize repair strokes into a transparent RGBA numpy array.
        Only StrokeKind.REPAIR strokes are rendered.
        """
        image = QImage(width, height, QImage.Format_ARGB32_Premultiplied)
        image.fill(Qt.transparent)

        repair_strokes = [s for s in strokes if s.kind == StrokeKind.REPAIR]
        if not repair_strokes:
            return np.zeros((height, width, 4), dtype=np.uint8)

        painter = QPainter(image)
        painter.setRenderHint(QPainter.Antialiasing, True)
        dx = offset.x() if offset else 0.0
        dy = offset.y() if offset else 0.0

        try:
            for stroke in reversed(repair_strokes):
                pen = QPen(stroke.color, stroke.width, stroke.style, stroke.cap, stroke.join)
                painter.setPen(pen)
                painter.save()
                if dx != 0.0 or dy != 0.0:
                    painter.translate(dx, dy)
                painter.drawPath(stroke.path)
                painter.restore()
        finally:
            painter.end()

        ptr = image.constBits()
        arr = np.array(ptr).reshape(height, image.bytesPerLine() // 4, 4)
        return arr[:, :width, :].copy()
