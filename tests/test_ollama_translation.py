import json
import unittest
from unittest.mock import patch
from types import SimpleNamespace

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


if __name__ == "__main__":
    unittest.main()
