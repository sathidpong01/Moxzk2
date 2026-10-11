import json
import unittest
from unittest.mock import patch
from types import SimpleNamespace
import numpy as np

from modules.translation.llm.ollama import OllamaTranslation
from modules.translation.llm.ollama_provider import OllamaConfig, OllamaProviderError


class FakeSettings:
    def get_llm_settings(self):
        return {"image_input_enabled": False}

    def get_ollama_settings(self):
        return {
            "mode": "local",
            "host": "http://localhost:11434",
            "model": "test-model",
        }


class FakeClient:
    def __init__(self, content):
        self.content = content
        self.request = None

    def chat(self, **kwargs):
        self.request = kwargs
        content = self.content.pop(0) if isinstance(self.content, list) else self.content
        return {"message": {"content": content}}


class OllamaTranslationTests(unittest.TestCase):
    def make_engine(self, response):
        client = FakeClient(response)
        with patch("modules.translation.llm.ollama.create_client", return_value=client), patch(
            "modules.translation.llm.ollama.show_model", return_value={"capabilities": ["completion"]}
        ):
            engine = OllamaTranslation()
            engine.initialize(FakeSettings(), "English", "ภาษาไทย", "Ollama")
        return engine, client

    def test_correction_guideline_uses_its_own_schema_without_an_image(self):
        engine, client = self.make_engine('{"kind":"note","text":"ใช้ นาย เฉพาะเมื่อคุยกับเพื่อน"}')
        engine.img_as_llm_input = True
        result = engine.suggest_correction_rule("you", "คุณ", "นาย", "friends speaking privately")
        self.assertEqual(result, ("note", "ใช้ นาย เฉพาะเมื่อคุยกับเพื่อน"))
        self.assertEqual(client.request["format"]["required"], ["kind", "text"])
        self.assertNotIn("images", client.request["messages"][0])
        self.assertTrue(engine.img_as_llm_input)

    def test_uses_structured_schema_and_preserves_block_contract(self):
        engine, client = self.make_engine('{"block_0":"หนึ่ง","block_1":"สอง"}')
        prompt = 'context\nTranslate this:\n{"block_0":"one","block_1":"two"}'
        result = json.loads(engine._perform_translation(prompt, "system", None))
        self.assertEqual(result, {"block_0": "หนึ่ง", "block_1": "สอง"})
        self.assertEqual(client.request["format"]["required"], ["block_0", "block_1"])
        self.assertFalse(client.request["stream"])

    def test_rejects_incomplete_response_before_textblocks_are_updated(self):
        engine, _ = self.make_engine('{"block_0":"หนึ่ง"}')
        prompt = 'Translate this:\n{"block_0":"one","block_1":"two"}'
        with self.assertRaises(OllamaProviderError):
            engine._perform_translation(prompt, "system", None)

    def test_accepts_exact_json_wrapped_and_repeated_by_chatty_cloud_model(self):
        content = (
            'Reasoning that should be ignored. Final: {"block_0":"draft"}'
            '{"block_0":"คำแปลสุดท้าย"}'
        )
        engine, _ = self.make_engine(content)
        prompt = 'Translate this:\n{"block_0":"final translation"}'
        result = json.loads(engine._perform_translation(prompt, "system", None))
        self.assertEqual(result, {"block_0": "คำแปลสุดท้าย"})

    def test_failed_later_batch_does_not_partially_update_blocks(self):
        engine, _ = self.make_engine('{"block_0":"unused"}')
        engine.config = OllamaConfig(model="test-model", num_ctx=512)
        blocks = [
            SimpleNamespace(text="a" * 800, translation="old-0"),
            SimpleNamespace(text="b" * 800, translation="old-1"),
        ]
        with patch.object(
            engine,
            "_perform_translation",
            side_effect=['{"block_0":"new-0"}', OllamaProviderError("failed")],
        ):
            with self.assertRaises(OllamaProviderError):
                engine.translate(blocks, None, "")
        self.assertEqual([block.translation for block in blocks], ["old-0", "old-1"])

    def test_retries_invalid_structured_output_with_deterministic_prompt(self):
        engine, client = self.make_engine([
            "not json",
            '{"block_0":"สำเร็จ"}',
        ])
        result = json.loads(
            engine._perform_translation('Translate this:\n{"block_0":"ok"}', "system", None)
        )
        self.assertEqual(result, {"block_0": "สำเร็จ"})
        self.assertEqual(client.request["options"]["temperature"], 0.0)
        self.assertIn("Return exactly one JSON object", client.request["messages"][1]["content"])

    def test_retries_when_thai_translation_contains_source_script(self):
        engine, client = self.make_engine([
            '{"block_0":"แปลแล้ว かいせい"}',
            '{"block_0":"แปลแล้วเรียบร้อย"}',
        ])

        result = json.loads(
            engine._perform_translation(
                'Translate this:\n{"block_0":"かいせい"}', "system", None
            )
        )

        self.assertEqual(result, {"block_0": "แปลแล้วเรียบร้อย"})
        self.assertEqual(client.request["options"]["temperature"], 0.0)

    def test_exhausted_language_retries_leave_existing_translation_untouched(self):
        engine, _ = self.make_engine('{"block_0":"未翻訳"}')
        blocks = [SimpleNamespace(text="hello", translation="เดิม")]
        with self.assertRaises(OllamaProviderError):
            engine.translate(blocks, None, "")
        self.assertEqual(blocks[0].translation, "เดิม")

    def test_visual_layout_uses_request_keys_and_actual_image_coordinates(self):
        engine, client = self.make_engine('{"block_0":"สวัสดี","block_1":"ดี"}')
        engine.img_as_llm_input = True
        blocks = [
            SimpleNamespace(text="hello", xyxy=np.array([-5, 12, 40, 60]), translation=""),
            SimpleNamespace(text="good", xyxy=np.array([50, 20, 120, 100]), translation=""),
        ]
        image = np.zeros((80, 100, 3), dtype=np.uint8)
        engine.translate(blocks, image, "")
        message = client.request["messages"][1]
        self.assertEqual(len(message["images"]), 2)
        layout_text = message["content"].split("Translate this:\n")[0]
        layout = json.loads(layout_text[layout_text.index("{"):layout_text.index("}") + 1])
        self.assertEqual(layout, {"block_0": [0, 12, 40, 60], "block_1": [50, 20, 100, 80]})
        self.assertEqual([b.translation for b in blocks], ["สวัสดี", "ดี"])

    def test_text_only_translation_does_not_claim_visual_locations(self):
        engine, client = self.make_engine('{"block_0":"สวัสดี"}')
        block = SimpleNamespace(text="hello", xyxy=np.array([0, 0, 10, 10]), translation="")
        engine.translate([block], np.zeros((20, 20, 3), dtype=np.uint8), "")
        self.assertNotIn("images", client.request["messages"][1])
        self.assertNotIn("Current image layout", client.request["messages"][1]["content"])

    def test_empty_source_cannot_acquire_dialogue_from_the_image(self):
        engine, _ = self.make_engine('{"block_0":"สิ่งที่ไม่มีในต้นฉบับ","block_1":"สวัสดี"}')
        blocks = [SimpleNamespace(text="", translation=""), SimpleNamespace(text="hello", translation="")]
        engine.translate(blocks, None, "")
        self.assertEqual([b.translation for b in blocks], ["", "สวัสดี"])

    def test_story_facts_accept_wrapped_json_and_never_send_images(self):
        response = '{"facts":[{"page":12,"statement":"ทั้งกลุ่มเป็นผู้ชาย","quote":"WE ARE GUYS"}],"scene":"พูดคุย","uncertain":[]}'
        engine, client = self.make_engine('```json\n' + response + '\n```')
        engine.img_as_llm_input = True
        result = engine.extract_story_facts([{"page": 12, "source": "WE ARE GUYS"}])
        self.assertEqual(result['facts'][0]['quote'], 'WE ARE GUYS')
        self.assertNotIn('images', client.request['messages'][0])
        self.assertFalse(client.request['think'])
        self.assertTrue(engine.img_as_llm_input)

    def test_unverified_story_quote_is_not_committed_after_retries(self):
        response = '{"facts":[{"page":1,"statement":"unsupported","quote":"invented"}],"scene":"","uncertain":[]}'
        engine, client = self.make_engine(response)
        result = engine.extract_story_facts([{"page": 1, "source": "Hello"}])
        self.assertEqual(result['facts'], [])
        self.assertEqual(client.request['options']['temperature'], 0.0)


if __name__ == "__main__":
    unittest.main()
