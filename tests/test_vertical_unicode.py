"""Qt layout must retain every UTF-16 unit, including text after supplementary characters."""
import numpy as np
from PySide6.QtWidgets import QApplication
from PySide6.QtGui import QColor
from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.text.metrics import FontMetricsCache
from PySide6.QtGui import QFont, QTextLayout


def test_font_metrics_cache_keeps_underline_geometry_distinct():
    application = QApplication.instance() or QApplication([])
    plain = QFont("Tahoma")
    plain.setPointSizeF(21)
    underlined = QFont(plain)
    underlined.setUnderline(True)
    layout = QTextLayout("木", plain)
    layout.beginLayout()
    line = layout.createLine()
    line.setLineWidth(100)
    layout.endLayout()
    warm = FontMetricsCache()
    warm.get_precise_bounds("木", line, plain, 0)
    expected = FontMetricsCache().get_precise_bounds("木", line, underlined, 0)
    assert warm.get_precise_bounds("木", line, underlined, 0) == expected
    assert application is not None


def test_vertical_layout_covers_supplementary_characters_and_following_text():
    application = QApplication.instance() or QApplication([])
    for text in ["木น้ำ😀A", "😀AB木", "𠀀A木", "A😀B"]:
        renderer = ImageSaveRenderer(np.full((330, 330, 3), 255, dtype=np.uint8))
        renderer.add_state_to_image({"text_items_state": [{
            "vertical": True, "text": text, "font_family": "Tahoma", "font_size": 20,
            "text_color": QColor("black"),
            "width": 170, "height": 220, "position": (25, 19),
        }]})
        renderer.render_to_image()
        item = next(item for item in renderer.scene.items() if hasattr(item, "document"))
        block = item.document().begin()
        while block.isValid():
            layout = block.layout()
            covered = sum(layout.lineAt(i).textLength() for i in range(layout.lineCount()))
            assert covered == block.length() - 1, (text, covered, block.length() - 1)
            block = block.next()
    assert application is not None
