import unittest

import numpy as np
from pythainlp.tokenize import word_tokenize

from modules.rendering.render import _wrap_thai_text_greedily, get_best_render_area
from modules.utils.textblock import TextBlock


class ThaiRenderingTests(unittest.TestCase):
    def test_thai_wrap_keeps_dictionary_words_intact(self):
        text = "ขอโทษทีเดี๋ยวผมไปรับตอนกลับเอง"
        wrapped = _wrap_thai_text_greedily(text, len, 8)
        self.assertEqual(wrapped.replace("\n", ""), text)
        lines = wrapped.splitlines()
        for token in word_tokenize(text, engine="newmm", keep_whitespace=False):
            self.assertTrue(any(token in line for line in lines), token)

    def test_thai_target_uses_bubble_interior_for_horizontal_source(self):
        block = TextBlock(
            text_bbox=np.array([40, 20, 60, 160]),
            bubble_bbox=np.array([10, 10, 210, 210]),
            text_class="text_bubble",
            direction="horizontal",
            source_lang="en",
        )
        get_best_render_area([block], np.zeros((240, 240, 3), dtype=np.uint8), target_lang_code="th")
        width = int(block.xyxy[2] - block.xyxy[0])
        self.assertGreater(width, 150)


if __name__ == "__main__":
    unittest.main()
