import unittest
from types import SimpleNamespace

import numpy as np
from PySide6.QtCore import QPointF

from app.controllers.text import TextController, find_text_block_for_rendered_item
from modules.utils.textblock import TextBlock


class TextBlockItemMatchingTests(unittest.TestCase):
    def test_legacy_block_adopts_rendered_identity_before_edit_and_save(self):
        block = TextBlock(text_bbox=np.array([0, 0, 100, 100]), translation='draft')
        item = SimpleNamespace(object_id='stable', pos=lambda: QPointF(0, 0),
                               rotation=lambda: 0, toPlainText=lambda: 'draft')
        ctrl = TextController.__new__(TextController)
        ctrl.main = SimpleNamespace(blk_list=[block])
        self.assertIs(ctrl._find_text_block_for_item(item), block)
        self.assertEqual(block.object_id, 'stable')

    def test_matches_vertically_centered_translation_to_ocr_block(self):
        block = TextBlock(
            text_bbox=np.array([100, 200, 300, 400]),
            text="母",
            translation="แม่",
        )

        matched = find_text_block_for_rendered_item(
            [block], 100, 285, 0, "แม่"
        )

        self.assertIs(matched, block)

    def test_wrapped_translation_identifies_block_after_repositioning(self):
        first = TextBlock(
            text_bbox=np.array([10, 10, 110, 110]),
            text="一",
            translation="บรรทัดแรก",
        )
        second = TextBlock(
            text_bbox=np.array([200, 200, 400, 400]),
            text="二",
            translation="ข้อความภาษาไทย",
        )

        matched = find_text_block_for_rendered_item(
            [first, second], 250, 260, 0, "ข้อความ\nภาษาไทย"
        )

        self.assertIs(matched, second)

    def test_render_skips_existing_centered_text_and_keeps_new_block(self):
        old = TextBlock(text_bbox=np.array([100, 200, 300, 400]), translation="แม่")
        new = TextBlock(text_bbox=np.array([400, 200, 600, 400]), translation="ใหม่")
        item = SimpleNamespace(object_id="", pos=lambda: QPointF(100, 285),
                               rotation=lambda: 0, toPlainText=lambda: "แม่")
        ctrl = TextController.__new__(TextController)
        ctrl.main = SimpleNamespace(blk_list=[old, new],
                                    image_viewer=SimpleNamespace(text_items=[item]))
        self.assertEqual(ctrl.unrendered_blocks(), [new])


if __name__ == "__main__":
    unittest.main()
