import unittest
import os
import time
import tempfile
import json
import hashlib
from pathlib import Path
import numpy as np
from types import SimpleNamespace
from unittest.mock import Mock, patch

from modules.translation.config import TranslationConfig
from modules.translation.factory import TranslationFactory
from modules.translation.llm.gemini import GeminiTranslation
from modules.translation.story_facts import review_page


def response(data=None, status=200, headers=None):
    return Mock(status_code=status, headers=headers or {}, json=Mock(return_value=data))


def completed(text='{"block_0":"สวัสดี"}'):
    return {"candidates": [{"finishReason": "STOP", "content": {"parts": [{"text": text}]}}]}


class GeminiTranslationTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        diagnostic_directory = patch("modules.translation.llm.gemini.tempfile.gettempdir", return_value=directory.name)
        diagnostic_directory.start()
        self.addCleanup(diagnostic_directory.stop)

    def engine(self, model="Gemini-3.8-Flash", key="test-secret"):
        engine = GeminiTranslation()
        engine.initialize(TranslationConfig(api_key=key), "English", "Thai", model)
        return engine

    def test_headless_factory_initializes_and_request_uses_key_header(self):
        config = TranslationConfig(translator_key="Gemini-3.8-Flash", api_key="test-secret")
        engine = TranslationFactory.create_engine_from_config(config)
        data = completed()
        data["candidates"][0]["content"]["parts"].insert(0, {"text": "private thought", "thought": True})
        data["usageMetadata"] = {"promptTokenCount": 120, "candidatesTokenCount": 10, "thoughtsTokenCount": 20, "totalTokenCount": 150}
        with patch("modules.translation.llm.gemini.requests.post", return_value=response(data)) as post, self.assertLogs("modules.translation.llm.gemini", level="INFO") as logs:
            self.assertEqual(engine._perform_translation("source dialogue", "system", None), '{"block_0":"สวัสดี"}')
        url = post.call_args.args[0]
        self.assertIn("gemini-3.8-flash:generateContent", url)
        self.assertNotIn("test-secret", url)
        request = post.call_args.kwargs
        self.assertEqual(request["headers"]["x-goog-api-key"], "test-secret")
        self.assertEqual(request["json"]["generationConfig"]["thinkingConfig"], {"thinkingLevel": "low"})
        self.assertNotIn("temperature", request["json"]["generationConfig"])
        self.assertIn("input=120 output=10 thinking=20 total=150", "\n".join(logs.output))
        self.assertNotIn("source dialogue", str(logs.output))

    def test_correction_guideline_is_text_only_even_when_translation_uses_images(self):
        engine = self.engine()
        engine.img_as_llm_input = True
        with patch("modules.translation.llm.gemini.requests.post", return_value=response(
            completed('{"kind":"note","text":"A speaks politely only to the boss."}')
        )) as post:
            self.assertEqual(engine.suggest_correction_rule("Hello", "ดี", "สวัสดีครับ", "A speaks to the boss")[0], "note")
        parts = post.call_args.kwargs["json"]["contents"][0]["parts"]
        self.assertFalse(any("inline_data" in part for part in parts))
        self.assertIn("corrected_translation", parts[0]["text"])
        self.assertTrue(engine.img_as_llm_input)

    def test_preserves_old_model_settings_and_lite_minimal(self):
        for model, level in (("Gemini-3.1-Flash-Lite", "minimal"), ("Gemini-3.5-Flash-Lite", "minimal"), ("Gemini-2.5-Pro", None)):
            with self.subTest(model=model), patch("modules.translation.llm.gemini.requests.post", return_value=response(completed())) as post:
                self.engine(model)._perform_translation("source", "", None)
                config = post.call_args.kwargs["json"]["generationConfig"]
                if level:
                    self.assertEqual(config["thinkingConfig"]["thinkingLevel"], level)
                else:
                    self.assertNotIn("thinkingConfig", config)
                    self.assertEqual(config["temperature"], 1.0)

    def test_failures_preserve_existing_translation(self):
        for data in ({}, {"promptFeedback": {"blockReason": "SAFETY"}}, completed(" "), {"candidates": [{"finishReason": "MAX_TOKENS", "content": {"parts": [{"text": '{"block_0":"partial"}'}]}}]}, {"candidates": [{"finishReason": "SAFETY"}]}):
            block = SimpleNamespace(text="hello", translation="existing", xyxy=[0, 0, 10, 10])
            engine = self.engine()
            with self.subTest(data=data), patch("modules.translation.llm.gemini.requests.post", return_value=response(data)), patch.object(engine, "get_page_layout_context", return_value=""):
                with self.assertRaises(RuntimeError):
                    engine.translate([block], None, "")
                self.assertEqual(block.translation, "existing")

    def test_retries_transient_status_and_honors_server_delay(self):
        transient = response({"error": {"details": [{"retryDelay": "3s"}]}}, 429)
        busy = response({}, 503, {"Retry-After": "4"})
        with patch("modules.translation.llm.gemini.requests.post", side_effect=[transient, busy, response(completed())]) as post, patch("modules.translation.llm.gemini.time.sleep") as sleep:
            self.engine()._perform_translation("source", "", None)
            self.assertEqual(post.call_count, 3)
            self.assertEqual([call.args[0] for call in sleep.call_args_list], [3, 4])

    def test_empty_response_reports_api_reason_without_guessing_or_retrying(self):
        cases = [
            ({"promptFeedback": {"blockReason": "PROHIBITED_CONTENT"}}, "blockReason=PROHIBITED_CONTENT"),
            ({"promptFeedback": {"blockReason": "SAFETY", "safetyRatings": [{"category": "HARM_CATEGORY_SEXUALLY_EXPLICIT", "blocked": True}]}}, "HARM_CATEGORY_SEXUALLY_EXPLICIT"),
            ({"candidates": [{"finishReason": "RECITATION"}]}, "finishReason=RECITATION"),
            ({}, "No block reason was provided"),
        ]
        for data, reason in cases:
            with self.subTest(data=data), patch("modules.translation.llm.gemini.requests.post", return_value=response(data)) as post:
                with self.assertRaisesRegex(RuntimeError, reason):
                    self.engine()._perform_translation("source", "", None)
                self.assertEqual(post.call_count, 1)

    def test_untrusted_feedback_does_not_echo_source_or_secrets(self):
        data = {"promptFeedback": {"blockReason": "test-secret source dialogue", "safetyRatings": [{"category": "test-secret source dialogue", "blocked": True}]}}
        with patch("modules.translation.llm.gemini.requests.post", return_value=response(data)):
            with self.assertRaises(RuntimeError) as error:
                self.engine()._perform_translation("source", "", None)
        self.assertNotIn("test-secret", str(error.exception))
        self.assertNotIn("source dialogue", str(error.exception))

    def test_blocked_request_is_saved_locally_without_credentials_or_image_data(self):
        engine = self.engine()
        engine.img_as_llm_input = True
        with tempfile.TemporaryDirectory() as directory, patch("modules.translation.llm.gemini.tempfile.gettempdir", return_value=directory), patch.object(engine, "encode_image", return_value=("private-image-base64", "image/png")), patch("modules.translation.llm.gemini.requests.post", return_value=response({"promptFeedback": {"blockReason": "PROHIBITED_CONTENT"}})) as post:
            with self.assertRaisesRegex(RuntimeError, "Diagnostic request") as error:
                engine._perform_translation("source dialogue", "system instructions", np.zeros((2, 2, 3), dtype=np.uint8))
            path = Path(directory) / "Moxzk" / "diagnostics" / "gemini-last-blocked-request.json"
            record = json.loads(path.read_text(encoding="utf-8"))
            payload = post.call_args.kwargs["json"]
            expected = hashlib.sha256(json.dumps({"model": engine.model_api_name, "request": payload}, ensure_ascii=False, sort_keys=True).encode("utf-8")).hexdigest()
            self.assertEqual(record["request_sha256"], expected)
            self.assertEqual(record["request"]["contents"][0]["parts"][1], {"text": "source dialogue"})
            self.assertEqual(record["request"]["systemInstruction"], payload["systemInstruction"])
            self.assertEqual(record["image_parts"], 1)
            self.assertNotIn("test-secret", path.read_text(encoding="utf-8"))
            self.assertNotIn("private-image-base64", path.read_text(encoding="utf-8"))
            self.assertEqual(payload["contents"][0]["parts"][0]["inline_data"]["data"], "private-image-base64")
            self.assertIn(str(path), str(error.exception))
            post.assert_called_once()

    def test_diagnostic_write_failure_preserves_the_original_block_error(self):
        with patch("modules.translation.llm.gemini.requests.post", return_value=response({"promptFeedback": {"blockReason": "PROHIBITED_CONTENT"}})), patch("modules.translation.llm.gemini.Path.mkdir", side_effect=OSError("disk unavailable")):
            with self.assertRaisesRegex(RuntimeError, "blockReason=PROHIBITED_CONTENT"):
                self.engine()._perform_translation("source", "", None)

    def test_memory_checkpoint_restores_settings_and_next_translation_request(self):
        from modules.translation.story_facts import checkpoint, memory_text
        engine = self.engine()
        paths = [f"page{i}" for i in range(1, 5)]
        states = {path: {"blk_list": [SimpleNamespace(text=path, translation="old")]} for path in paths}
        facts = '{"facts":[],"scene":"An evening conversation","uncertain":[]}'
        block = SimpleNamespace(text="The stars are out", translation="old")
        replies = [response(completed(facts)), response({"promptFeedback": {"blockReason": "PROHIBITED_CONTENT"}}), response(completed())]
        with patch("modules.translation.llm.gemini.requests.post", side_effect=replies) as post, self.assertLogs("modules.translation.llm.gemini", level="INFO") as logs:
            checkpoint(engine, paths, states)
            self.assertFalse(engine.img_as_llm_input)
            self.assertEqual(engine.max_tokens, 5000)
            self.assertEqual(engine.temperature, 1.0)
            context = memory_text(paths, states)
            with self.assertRaisesRegex(RuntimeError, "PROHIBITED_CONTENT"):
                engine.translate([block], None, context)
            self.assertEqual(block.translation, "old")
            engine.translate([block], None, context)
        payloads = [call.kwargs["json"] for call in post.call_args_list]
        self.assertEqual(payloads[0]["generationConfig"]["maxOutputTokens"], 1600)
        self.assertEqual(payloads[1]["generationConfig"]["maxOutputTokens"], 5000)
        self.assertEqual(payloads[1], payloads[2])
        self.assertTrue(all(len(payload["contents"][0]["parts"]) == 1 for payload in payloads))
        requests = [line for line in logs.output if "Gemini request operation=" in line]
        self.assertIn("operation=story_memory", requests[0])
        self.assertEqual(requests[1], requests[2])

    def test_blocked_page_preserves_all_blocks_including_punctuation(self):
        from modules.translation.processor import Translator
        engine = self.engine()
        settings = SimpleNamespace(get_tool_selection=lambda _kind: 'Gemini-3.8-Flash')
        with patch('modules.translation.factory.TranslationFactory.create_engine', return_value=engine):
            translator = Translator(SimpleNamespace(settings_page=settings, lang_mapping={}), 'English', 'Thai')
        blocks = [SimpleNamespace(text="hello", translation="old dialogue", xyxy=[0, 0, 10, 10]),
                  SimpleNamespace(text="!!!", translation="old sound", xyxy=[0, 0, 10, 10])]
        with patch("modules.translation.llm.gemini.requests.post", return_value=response({"promptFeedback": {"blockReason": "SAFETY"}})), patch.object(translator.engine, "get_page_layout_context", return_value=""):
            with self.assertRaisesRegex(RuntimeError, "blockReason=SAFETY"):
                translator.translate(blocks)
        self.assertEqual([block.translation for block in blocks], ["old dialogue", "old sound"])

    def test_retry_is_bounded_and_long_server_wait_is_not_shortened(self):
        for headers, calls, sleeps in (({}, 3, 2), ({"Retry-After": "3600"}, 1, 0)):
            with self.subTest(headers=headers), patch("modules.translation.llm.gemini.requests.post", return_value=response({}, 429, headers)) as post, patch("modules.translation.llm.gemini.time.sleep") as sleep:
                with self.assertRaisesRegex(RuntimeError, "Quota exceeded"):
                    self.engine()._perform_translation("source", "", None)
                self.assertEqual(post.call_count, calls)
                self.assertEqual(sleep.call_count, sleeps)

    def test_credentials_and_model_errors_make_no_request(self):
        for model, key in (("Gemini-3.8-Flash", ""), ("Gemini-unknown", "test-secret")):
            with self.subTest(model=model), patch("modules.translation.llm.gemini.requests.post") as post:
                with self.assertRaises(ValueError):
                    self.engine(model, key)._perform_translation("source", "", None)
                post.assert_not_called()

    def test_http_error_does_not_echo_response_or_retry_non_transient_status(self):
        bad = response({}, 403)
        bad.text = "test-secret source dialogue"
        with patch("modules.translation.llm.gemini.requests.post", return_value=bad) as post:
            with self.assertRaisesRegex(RuntimeError, "permissions") as error:
                self.engine()._perform_translation("source", "", None)
            self.assertNotIn("test-secret", str(error.exception))
            self.assertNotIn("source dialogue", str(error.exception))
            self.assertEqual(post.call_count, 1)

    def test_invalid_response_and_missing_image_fail_cleanly(self):
        for data in ([], {"candidates": [None]}, {"candidates": [{"finishReason": "STOP", "content": {"parts": [None]}}]}):
            with self.subTest(data=data), patch("modules.translation.llm.gemini.requests.post", return_value=response(data)):
                with self.assertRaisesRegex(RuntimeError, "invalid response"):
                    self.engine()._perform_translation("source", "", None)
        bad_json = response()
        bad_json.json.side_effect = ValueError("not JSON")
        with patch("modules.translation.llm.gemini.requests.post", return_value=bad_json):
            with self.assertRaisesRegex(RuntimeError, "invalid response"):
                self.engine()._perform_translation("source", "", None)
        engine = self.engine()
        engine.img_as_llm_input = True
        with patch("modules.translation.llm.gemini.requests.post") as post:
            with self.assertRaisesRegex(ValueError, "no page image"):
                engine._perform_translation("source", "", None)
            post.assert_not_called()

    def test_transport_error_does_not_expose_request_details(self):
        import requests
        with patch("modules.translation.llm.gemini.requests.post", side_effect=requests.ConnectionError("test-secret")):
            with self.assertRaisesRegex(RuntimeError, "connection") as error:
                self.engine()._perform_translation("source", "", None)
            self.assertNotIn("test-secret", str(error.exception))

    def test_image_translation_memory_and_review_use_same_adapter(self):
        engine = self.engine()
        engine.img_as_llm_input = True
        block = SimpleNamespace(text="Hello", translation="old", xyxy=[0, 0, 8, 8])
        image = np.zeros((10, 10, 3), dtype=np.uint8)
        facts = '{"facts":[{"page":1,"statement":"A greeting","quote":"Hello"}],"scene":"greeting","uncertain":[]}'
        replies = [response(completed()), response(completed(facts)), response(completed('{"block_0":"หวัดดี"}'))]
        with patch("modules.translation.llm.gemini.requests.post", side_effect=replies) as post:
            engine.translate([block], image, "")
            self.assertEqual(block.translation, "สวัสดี")
            extracted = engine.extract_story_facts([{"page": 1, "source": "Hello"}])
            self.assertEqual(extracted["facts"][0]["quote"], "Hello")
            self.assertTrue(engine.img_as_llm_input)
            self.assertEqual(engine.max_tokens, 5000)
            self.assertEqual(engine.temperature, 1.0)
            block.story_generated_translation = block.translation
            edits = review_page(engine, [block], "Source evidence: Hello")
            self.assertEqual(edits, [(0, "หวัดดี", "normal")])
            self.assertEqual(block.translation, "สวัสดี")
            self.assertTrue(engine.img_as_llm_input)
        for index, call in enumerate(post.call_args_list):
            payload = call.kwargs["json"]
            parts = payload["contents"][0]["parts"]
            self.assertEqual(any("inline_data" in part for part in parts), index == 0)
            self.assertEqual(payload["generationConfig"]["thinkingConfig"], {"thinkingLevel": "low"})
            self.assertNotIn("temperature", payload["generationConfig"])


class GeminiConnectionButtonTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
        from PySide6.QtWidgets import QApplication
        cls.app = QApplication.instance() or QApplication([])

    def setUp(self):
        from PySide6.QtCore import QSettings
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        settings_path = os.path.join(directory.name, "settings.ini")
        settings_patch = patch("app.ui.settings.credentials_page.QtCore.QSettings", side_effect=lambda *_args: QSettings(settings_path, QSettings.Format.IniFormat))
        settings_patch.start()
        self.addCleanup(settings_patch.stop)

    def test_button_checks_generation_without_saving_key_and_recovers_after_failure(self):
        from PySide6.QtTest import QTest
        from app.ui.settings.credentials_page import CredentialsPage

        page = CredentialsPage(["Google Gemini"], {})
        page.gemini_test_button.click()
        self.assertIn("API key first", page.gemini_test_status.text())
        self.assertIsNone(page._gemini_worker)
        for status in (200, 403):
            with self.subTest(status=status):
                page.credential_widgets["Google Gemini_api_key"].setText(" test-secret ")
                with patch("modules.translation.llm.gemini.requests.post", return_value=response(completed("OK"), status)) as post:
                    page.gemini_test_button.click()
                    self.assertFalse(page.gemini_test_button.isEnabled())
                    deadline = time.monotonic() + 5
                    while page._gemini_worker is not None and time.monotonic() < deadline:
                        QTest.qWait(10)
                    self.assertIsNone(page._gemini_worker)
                    post.assert_called_once()
                    request = post.call_args.kwargs
                    self.assertEqual(request["headers"]["x-goog-api-key"], "test-secret")
                    self.assertEqual(request["json"]["generationConfig"]["maxOutputTokens"], 1024)
                    self.assertEqual(request["json"]["contents"][0]["parts"], [{"text": "Reply only with OK."}])
                self.assertTrue(page.gemini_test_button.isEnabled())
                self.assertTrue(page.credential_widgets["Google Gemini_api_key"].isEnabled())
                self.assertFalse(page.save_keys_checkbox.isChecked())
                self.assertIn("responded successfully" if status == 200 else "HTTP 403", page.gemini_test_status.text())
                self.assertNotIn("test-secret", page.gemini_test_status.text())
        page.credential_widgets["Google Gemini_api_key"].clear()
        self.assertEqual(page.gemini_test_status.text(), "")
        page.deleteLater()

    def test_saved_result_restores_only_for_tested_key_and_records_quota(self):
        from app.ui.settings.credentials_page import CredentialsPage

        page = CredentialsPage(["Google Gemini"], {})
        page.credential_widgets["Google Gemini_api_key"].setText("test-secret")
        page._gemini_test_fingerprint = page._gemini_fingerprint()
        page._gemini_test_succeeded(None)
        self.assertEqual(page.gemini_connection_state, "passed")
        restored = CredentialsPage(["Google Gemini"], {})
        restored.credential_widgets["Google Gemini_api_key"].setText("test-secret")
        self.assertEqual(restored.gemini_connection_state, "passed")
        self.assertIn("saved result", restored.gemini_test_indicator.toolTip())
        restored.credential_widgets["Google Gemini_api_key"].setText("different-key")
        self.assertEqual(restored.gemini_connection_state, "untested")
        page._gemini_test_failed((RuntimeError, RuntimeError("Gemini API HTTP 429. Quota exceeded."), ""))
        self.assertEqual(page.gemini_connection_state, "quota")
        restored.credential_widgets["Google Gemini_api_key"].setText("test-secret")
        self.assertEqual(restored.gemini_connection_state, "quota")
        self.assertIn("quota limit", restored.gemini_test_status.text())
        from PySide6 import QtCore
        settings = QtCore.QSettings("Moxzk", "Moxzk")
        self.assertNotIn("test-secret", str([settings.value(name) for name in settings.allKeys()]))
        page.deleteLater()
        restored.deleteLater()

    def test_selected_model_is_tested_and_results_survive_model_switches(self):
        from PySide6.QtTest import QTest
        from app.ui.settings.credentials_page import CredentialsPage

        page = CredentialsPage(["Google Gemini"], {})
        page.credential_widgets["Google Gemini_api_key"].setText("test-secret")
        for model in ("Gemini-3.5-Flash-Lite", "Gemini-3.1-Flash-Lite"):
            page.set_gemini_model(model)
            self.assertEqual(page.gemini_connection_state, "untested")
            with patch("modules.translation.llm.gemini.requests.post", return_value=response(completed("OK"))) as post:
                page.gemini_test_button.click()
                deadline = time.monotonic() + 5
                while page._gemini_worker is not None and time.monotonic() < deadline:
                    QTest.qWait(10)
                self.assertIsNone(page._gemini_worker)
                post.assert_called_once()
                self.assertTrue(post.call_args.args[0].endswith(f"/{model.lower()}:generateContent"))
                self.assertEqual(post.call_args.kwargs["json"]["generationConfig"]["thinkingConfig"], {"thinkingLevel": "minimal"})
            self.assertEqual(page.gemini_connection_state, "passed")
            self.assertIn(model, page.gemini_test_status.text())
        restored = CredentialsPage(["Google Gemini"], {})
        restored.credential_widgets["Google Gemini_api_key"].setText("test-secret")
        self.assertEqual(restored.gemini_connection_state, "untested")
        for model in ("Gemini-3.5-Flash-Lite", "Gemini-3.1-Flash-Lite"):
            restored.set_gemini_model(model)
            self.assertEqual(restored.gemini_connection_state, "passed")
        page.deleteLater()
        restored.deleteLater()

    def test_legacy_status_and_inflight_result_belong_to_the_tested_model(self):
        from app.ui.settings.credentials_page import CredentialsPage
        from PySide6 import QtCore

        page = CredentialsPage(["Google Gemini"], {})
        page.credential_widgets["Google Gemini_api_key"].setText("test-secret")
        settings = QtCore.QSettings("Moxzk", "Moxzk")
        settings.setValue("gemini_connection_test/fingerprint", page._gemini_fingerprint())
        settings.setValue("gemini_connection_test/state", "passed")
        page._restore_gemini_test()
        self.assertEqual(page.gemini_connection_state, "passed")
        page.set_gemini_model("Gemini-3.5-Flash-Lite")
        page._gemini_test_fingerprint = page._gemini_fingerprint()
        page.set_gemini_model("Gemini-3.1-Flash-Lite")
        page._gemini_test_succeeded(None)
        self.assertEqual(page.gemini_connection_state, "untested")
        page.set_gemini_model("Gemini-3.5-Flash-Lite")
        self.assertEqual(page.gemini_connection_state, "passed")
        page.deleteLater()


if __name__ == "__main__":
    unittest.main()
