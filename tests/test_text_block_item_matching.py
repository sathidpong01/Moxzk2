import unittest

import numpy as np

from app.controllers.text import find_text_block_for_rendered_item
from modules.utils.textblock import TextBlock


class TextBlockItemMatchingTests(unittest.TestCase):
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


if __name__ == "__main__":
    unittest.main()
