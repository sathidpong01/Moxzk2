import unittest
from types import SimpleNamespace

from modules.translation.story_context import (
    build_story_continuity_context,
    combine_context,
)


def block(text, translation="", text_class="text_bubble"):
    return SimpleNamespace(text=text, translation=translation, text_class=text_class)


class StoryContextTests(unittest.TestCase):
    def test_counts_meaningful_pages_not_physical_pages(self):
        paths = [f"p{i}" for i in range(1, 7)]
        states = {
            "p1": {"blk_list": [block("first", "หนึ่ง")]},
            "p2": {"blk_list": []},
            "p3": {"blk_list": [block("boom", "ตู้ม", "text_free")]},
            "p4": {"blk_list": [block("second", "สอง")]},
            "p5": {"blk_list": []},
            "p6": {"blk_list": [block("current")]},
        }
        result = build_story_continuity_context(
            "p6",
            paths,
            states,
            {
                "continuity_enabled": True,
                "previous_context_pages": 2,
                "next_preview_pages": 0,
                "skip_empty_context_pages": True,
                "skip_sfx_only_context_pages": True,
            },
            max_chars=5000,
        )
        self.assertIn("[Page 1]", result)
        self.assertIn("[Page 4]", result)
        self.assertNotIn("boom", result)
        self.assertIn("หนึ่ง", result)

    def test_zero_disables_each_direction_and_manual_rules_win(self):
        result = build_story_continuity_context(
            "p2",
            ["p1", "p2", "p3"],
            {
                "p1": {"blk_list": [block("before")]},
                "p2": {"blk_list": [block("now")]},
                "p3": {"blk_list": [block("after")]},
            },
            {
                "continuity_enabled": True,
                "previous_context_pages": 0,
                "next_preview_pages": 0,
            },
            max_chars=5000,
        )
        self.assertEqual(result, "")
        combined = combine_context("Use เรือ.", "Previous context")
        self.assertTrue(combined.endswith("User translation rules (highest priority):\nUse เรือ."))


if __name__ == "__main__":
    unittest.main()
