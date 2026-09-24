from __future__ import annotations

from dataclasses import dataclass
from typing import Any

from PySide6.QtCore import QRectF
from PySide6.QtWidgets import QGraphicsPixmapItem, QGraphicsScene


@dataclass
class CanvasContext:
    """
    Lightweight contextual adapter for canvas drawing operations.

    Decouples DrawingManager and StrokeRasterizer from the full ImageViewer widget.
    """
    scene: QGraphicsScene
    photo_item: QGraphicsPixmapItem | None = None
    current_tool: str = "box"

    @property
    def has_photo(self) -> bool:
        return self.photo_item is not None and not self.photo_item.pixmap().isNull()

    @property
    def image_rect(self) -> QRectF:
        if self.photo_item is not None and not self.photo_item.pixmap().isNull():
            return self.photo_item.boundingRect()
        return self.scene.sceneRect()

    @property
    def image_size(self) -> tuple[int, int]:
        rect = self.image_rect
        return int(rect.width()), int(rect.height())

    @classmethod
    def from_viewer(cls, viewer: Any) -> CanvasContext:
        """Create a CanvasContext from an ImageViewer widget."""
        scene = getattr(viewer, "_scene", None)
        if scene is None:
            scene = getattr(viewer, "scene", None)
            if callable(scene):
                scene = scene()
        photo = getattr(viewer, "photo", None)
        tool = getattr(viewer, "current_tool", "box")
        return cls(scene=scene, photo_item=photo, current_tool=tool)
