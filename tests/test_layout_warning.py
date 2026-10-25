import os
import unittest

import numpy as np

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6.QtGui import QColor
from PySide6.QtWidgets import QApplication, QGraphicsSimpleTextItem

from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.image_viewer import ImageViewer
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.canvas.text_item import TextBlockItem


class LayoutWarningTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QApplication.instance() or QApplication([])

    def test_overflow_flag_round_trips_and_editor_badge_is_not_exported(self):
        props = TextItemProperties(
            text="long translation",
            text_color=QColor("black"),
            layout_overflow=True,
            width=50,
            height=20,
        )
        restored = TextItemProperties.from_dict(props.to_dict())
        self.assertTrue(restored.layout_overflow)

        item = TextBlockItem("long translation")
        item.set_layout_overflow(True)
        self.assertEqual(len(item.childItems()), 1)
        item.set_layout_overflow(False)
        self.assertFalse(item._overflow_badge.isVisible())
        self.assertFalse(item.layout_overflow)

        renderer = ImageSaveRenderer(np.zeros((80, 80, 3), dtype=np.uint8))
        renderer.add_state_to_image({"text_items_state": [props.to_dict()]})
        self.assertFalse(
            any(isinstance(scene_item, QGraphicsSimpleTextItem) for scene_item in renderer.scene.items())
        )

    def test_live_canvas_export_hides_warning_badge(self):
        viewer = ImageViewer(None)
        viewer.display_image_array(np.full((100, 100, 3), 255, dtype=np.uint8), fit=False)
        item = viewer.add_text_item(TextItemProperties(
            text="Hi",
            text_color=QColor("black"),
            position=(30, 40),
            width=40,
            height=20,
            layout_overflow=True,
        ))
        self.assertTrue(item._overflow_badge.isVisible())
        exported = viewer.get_image_array(paint_all=True)
        self.assertTrue(item._overflow_badge.isVisible())
        orange = (exported[:, :, 0] > 200) & (exported[:, :, 1] > 90) & (exported[:, :, 1] < 210) & (exported[:, :, 2] < 100)
        self.assertFalse(orange.any())


if __name__ == "__main__":
    unittest.main()
