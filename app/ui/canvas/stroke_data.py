from __future__ import annotations

import enum
import logging
from dataclasses import dataclass, field
from typing import Any

from PySide6.QtCore import Qt
from PySide6.QtGui import QBrush, QColor, QPainterPath, QPen
from PySide6.QtWidgets import QGraphicsPathItem

logger = logging.getLogger(__name__)


class StrokeKind(str, enum.Enum):
    """Semantic category of a drawing stroke."""
    MASK = "mask"
    REPAIR = "repair"
    SEGMENTATION = "segmentation"


@dataclass
class StrokeData:
    """
    Structured domain representation of a vector drawing stroke.

    Encapsulates path geometry, styling, and semantic category
    for serialization, undo stacks, and rasterization.
    """
    path: QPainterPath
    kind: StrokeKind = StrokeKind.MASK
    color: QColor = field(default_factory=lambda: QColor(255, 0, 0, 100))
    width: int = 25
    style: Qt.PenStyle = Qt.SolidLine
    cap: Qt.PenCapStyle = Qt.RoundCap
    join: Qt.PenJoinStyle = Qt.RoundJoin
    brush_color: QColor | None = None
    extra: dict[str, Any] = field(default_factory=dict)

    def to_properties_dict(self) -> dict[str, Any]:
        """Convert to legacy PathProperties dict format for backwards compatibility."""
        pen_hex = self.color.name(QColor.HexArgb) if self.color else "#00000000"
        brush_hex = self.brush_color.name(QColor.HexArgb) if self.brush_color else "#00000000"
        return {
            "path": self.path,
            "pen": pen_hex,
            "brush": brush_hex,
            "width": self.width,
            "kind": self.kind.value,
            "pen_settings": {
                "color": self.color,
                "width": self.width,
                "style": self.style,
                "cap": self.cap,
                "join": self.join,
            },
        }

    @classmethod
    def from_properties_dict(cls, props: dict[str, Any]) -> StrokeData:
        """Create StrokeData from legacy PathProperties dict."""
        path = props.get("path", QPainterPath())
        kind_str = props.get("kind", "mask")
        try:
            kind = StrokeKind(kind_str)
        except ValueError:
            kind = StrokeKind.MASK

        pen_settings = props.get("pen_settings", {})
        color = pen_settings.get("color")
        if color is None:
            color = QColor(props.get("pen", "#ff000064"))

        width = pen_settings.get("width", props.get("width", 25))
        style = pen_settings.get("style", Qt.SolidLine)
        cap = pen_settings.get("cap", Qt.RoundCap)
        join = pen_settings.get("join", Qt.RoundJoin)

        brush_hex = props.get("brush")
        brush_color = QColor(brush_hex) if brush_hex and brush_hex != "#00000000" else None

        return cls(
            path=path,
            kind=kind,
            color=color,
            width=width,
            style=style,
            cap=cap,
            join=join,
            brush_color=brush_color,
        )

    @classmethod
    def from_graphics_item(cls, item: QGraphicsPathItem) -> StrokeData:
        """Extract StrokeData from a QGraphicsPathItem on a scene."""
        path = item.path()
        if not item.pos().isNull():
            path = QPainterPath(path)
            path.translate(item.pos())
        pen = item.pen()
        brush = item.brush()

        kind_tag = item.data(1)
        brush_color = brush.color()
        if kind_tag == "repair":
            kind = StrokeKind.REPAIR
        elif brush_color.name(QColor.HexArgb) == "#80ff0000":
            kind = StrokeKind.SEGMENTATION
        else:
            kind = StrokeKind.MASK

        return cls(
            path=path,
            kind=kind,
            color=pen.color(),
            width=pen.width(),
            style=pen.style(),
            cap=pen.capStyle(),
            join=pen.joinStyle(),
            brush_color=brush_color if brush.style() != Qt.NoBrush else None,
        )

    def to_graphics_item(self) -> QGraphicsPathItem:
        """Instantiate a QGraphicsPathItem configured with this stroke data."""
        item = QGraphicsPathItem()
        item.setPath(self.path)

        pen = QPen(self.color, self.width, self.style, self.cap, self.join)
        item.setPen(pen)

        if self.brush_color is not None:
            item.setBrush(QBrush(self.brush_color))
        else:
            item.setBrush(QBrush(Qt.NoBrush))

        if self.kind == StrokeKind.REPAIR:
            item.setData(1, "repair")
            item.setZValue(0.7)
        elif self.kind == StrokeKind.SEGMENTATION:
            item.setData(1, "segmentation")
            item.setZValue(0.8)
        else:
            item.setData(1, "mask")
            item.setZValue(0.8)

        return item
