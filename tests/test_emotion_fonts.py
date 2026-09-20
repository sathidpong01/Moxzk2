import json
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from modules.rendering.emotion_fonts import EMOTIONS, font_for_block, normalize_emotion
from modules.translation.emotion_response import apply_response, decode_response, emotion_instruction
from modules.translation.llm.ollama import OllamaTranslation
from modules.translation.llm.base import BaseLLMTranslation
from modules.translation.llm.ollama_provider import OllamaConfig
from modules.utils.textblock import TextBlock
from pipeline.cache_manager import CacheManager
from app.ui.canvas.text.text_item_properties import TextItemProperties
from tests.test_ollama_translation import FakeClient


class EmotionFontTests(unittest.TestCase):
    def test_generic_llm_requests_emotion_during_translation(self):
        class FakeEngine(BaseLLMTranslation):
            def _perform_translation(self, user_prompt, system_prompt, image):
                self.prompts = (user_prompt, system_prompt)
                return '{"block_0":{"text":"สวัสดี","emotion":"soft"}}'

        engine = FakeEngine()
        engine.source_lang = "English"
        engine.target_lang = "Thai"
        block = SimpleNamespace(text="hello", translation="", emotion="normal")
        with patch("modules.translation.llm.base.automatic_fonts_enabled", return_value=True):
            engine.translate([block], None, "")
        self.assertIn('"emotion"', engine.prompts[1])
        self.assertEqual((block.translation, block.emotion), ("สวัสดี", "soft"))

    def test_translation_and_emotion_are_applied_together(self):
        blocks = [SimpleNamespace(translation="old", emotion="normal")]
        response = json.dumps({"block_0": {"text": "แปลแล้ว", "emotion": "normal"}})
        apply_response(blocks, response)
        self.assertEqual((blocks[0].translation, blocks[0].emotion), ("แปลแล้ว", "normal"))

        with self.assertRaises(ValueError):
            apply_response(blocks, '{"block_0":{"emotion":"sad"}}')
        self.assertEqual(blocks[0].translation, "แปลแล้ว")

    def test_unknown_emotion_and_plain_string_use_normal(self):
        self.assertEqual(decode_response('{"block_0":{"text":"ok","emotion":"unknown"}}', 1), [("ok", "normal")])
        self.assertEqual(decode_response('{"block_0":"ok"}', 1), [("ok", "normal")])

    def test_preset_selection_falls_back_when_font_lacks_thai(self):
        block = SimpleNamespace(emotion="soft")
        with patch("modules.rendering.emotion_fonts.automatic_fonts_enabled", return_value=True), patch(
            "modules.rendering.emotion_fonts.load_presets", return_value={"soft": "Chosen"}
        ), patch("modules.rendering.emotion_fonts.font_has_thai", return_value=True):
            self.assertEqual(font_for_block(block, "Base"), "Chosen")
        with patch("modules.rendering.emotion_fonts.automatic_fonts_enabled", return_value=True), patch(
            "modules.rendering.emotion_fonts.load_presets", return_value={"soft": "Broken"}
        ), patch("modules.rendering.emotion_fonts.font_has_thai", return_value=False):
            self.assertEqual(font_for_block(block, "Base"), "Base")

    def test_ollama_requests_emotion_in_same_translation_call(self):
        client = FakeClient('{"block_0":{"text":"สวัสดี","emotion":"shout"}}')
        engine = OllamaTranslation()
        engine.client = client
        engine.model = "test-model"
        engine.source_lang = "English"
        engine.target_lang = "Thai"
        engine.img_as_llm_input = False
        engine.temperature = 0.0
        engine.config = OllamaConfig(model="test-model", num_ctx=4096, num_predict=512)
        blocks = [SimpleNamespace(text="hello", translation="", emotion="normal")]
        with patch("modules.translation.llm.ollama.automatic_fonts_enabled", return_value=True):
            engine.translate(blocks, None, "")
        self.assertEqual((blocks[0].translation, blocks[0].emotion), ("สวัสดี", "shout"))
        self.assertEqual(client.request["format"]["properties"]["block_0"]["properties"]["emotion"]["type"], "string")
        self.assertEqual(client.request["format"]["properties"]["block_0"]["properties"]["emotion"]["enum"], list(EMOTIONS))

    def test_four_roles_keep_shouting_separate_from_anger(self):
        self.assertEqual(list(EMOTIONS), ["normal", "soft", "thought", "shout"])
        instruction = emotion_instruction()
        self.assertIn("shout only for clearly yelled", instruction)
        self.assertIn("including anger or excitement", instruction)
        self.assertEqual(normalize_emotion("angry"), "normal")
        self.assertEqual(normalize_emotion("whisper"), "soft")
        self.assertEqual(normalize_emotion("narration"), "thought")

    def test_cache_keeps_emotion_with_translation(self):
        cache = CacheManager()
        original = TextBlock(text_bbox=[1, 2, 20, 25], text="hello", translation="สวัสดี", emotion="shy")
        cache._cache_translation_results("page", [original])
        restored = TextBlock(text_bbox=[1, 2, 20, 25], text="hello")
        cache._apply_cached_translations_to_blocks("page", [restored])
        self.assertEqual((restored.translation, restored.emotion), ("สวัสดี", "shy"))

    def test_project_item_roundtrip_keeps_manual_font(self):
        saved = TextItemProperties(font_family="Chosen", emotion="teasing", font_manual=True).to_dict()
        loaded = TextItemProperties.from_dict(saved)
        self.assertEqual((loaded.font_family, loaded.emotion, loaded.font_manual), ("Chosen", "teasing", True))


if __name__ == "__main__":
    unittest.main()
