import os
import unittest
import tempfile
from pathlib import Path
from unittest.mock import patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtWidgets, QtCore

from app.catalog import ClientCatalog
from app.ui.settings.settings_ui import SettingsPageUI
from app.ui.settings.settings_page import SettingsPage
from modules.utils.translator_utils import MODEL_MAP
from modules.translation.config import TranslationConfig
from modules.translation.factory import TranslationFactory
from modules.utils.pipeline_config import validate_ocr


class _SettingsPage:
    def __init__(self, ocr="Default"):
        self.ui = type("UI", (), {"tr": staticmethod(lambda value: value)})()
        self.ocr = ocr

    def get_all_settings(self):
        return {"tools": {"ocr": self.ocr}, "credentials": {}}

class _Main:
    settings_page = _SettingsPage()


class LocalFirstModeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def test_local_ocr_does_not_require_a_moxzk_session(self):
        self.assertTrue(validate_ocr(_Main()))

    def test_bundled_catalog_exposes_gemini_without_changing_local_default(self):
        catalog = ClientCatalog.fallback()
        self.assertEqual([item["id"] for item in catalog["translators"]], ["Ollama", "Custom", "Gemini-3.8-Flash", "Gemini-3.5-Flash-Lite", "Gemini-3.1-Flash-Lite"])
        self.assertEqual(MODEL_MAP["Gemini-3.8-Flash"], "gemini-3.8-flash")
        self.assertEqual(
            [item["id"] for item in catalog["ocr_models"]],
            ["Default", "Xiaomi-OCR-0", "Windows OneOCR"],
        )
        self.assertNotIn("image_context_credits", catalog)

    def test_oneocr_requires_local_install_but_not_login(self):
        main = type("Main", (), {"settings_page": _SettingsPage("Windows OneOCR")})()
        with (
            patch("modules.ocr.oneocr_runtime.active_runtime_dir", return_value=None),
            patch("modules.utils.pipeline_config.Messages.show_oneocr_not_installed_error") as error,
        ):
            self.assertFalse(validate_ocr(main))
            error.assert_called_once_with(main)

    def test_settings_ui_defaults_to_ollama_and_hides_account_navigation(self):
        ui = SettingsPageUI()
        self.assertEqual(ui.value_mappings.get(ui.translator_combo.currentText()), "Ollama")
        self.assertEqual(ui.ocr_combo.currentText(), ui.tr("Default"))
        self.assertEqual(len(ui.nav_cards), 7)
        self.assertFalse(hasattr(ui, "account_page"))
        self.assertEqual(ui.image_checkbox.text(), ui.tr("Provide Image as Input to AI"))
        self.assertFalse(ui.tools_page.oneocr_widget.isVisible())
        oneocr_index = ui.ocr_combo.findData("Windows OneOCR")
        if oneocr_index < 0:
            oneocr_index = ui.ocr_combo.findText(ui.tr("Windows OneOCR (Experimental)"))
        ui.ocr_combo.setCurrentIndex(oneocr_index)
        self.assertFalse(ui.tools_page.oneocr_widget.isHidden())
        ui.deleteLater()

    def test_gemini_choice_and_key_persist_only_when_requested(self):
        with tempfile.TemporaryDirectory() as directory:
            path = str(Path(directory) / "settings.ini")
            def isolated_settings(*args):
                return QtCore.QSettings(path, QtCore.QSettings.Format.IniFormat)

            with (
                patch("app.ui.settings.settings_page.QSettings", side_effect=isolated_settings),
                patch("app.ui.settings.settings_page.keyring.get_password", return_value=None),
                patch("app.ui.settings.settings_page.keyring.delete_password"),
            ):
                page = SettingsPage()
                page.load_settings()
                self.assertEqual(page.get_tool_selection("translator"), "Ollama")
                combo = page.ui.translator_combo
                combo.setCurrentIndex(combo.findData("Gemini-3.8-Flash"))
                key = page.ui.credential_widgets["Google Gemini_api_key"]
                key.setText("test-key")
                self.assertEqual(page.get_credentials("Google Gemini")["api_key"], "test-key")
                config = TranslationConfig.from_settings(page, source_lang="English", target_lang="Thai")
                self.assertEqual(config.get_credentials("Google Gemini")["api_key"], "test-key")
                with patch.dict(TranslationFactory._engines, clear=True):
                    engine = TranslationFactory.create_engine_from_config(config)
                    with patch("modules.translation.llm.gemini.requests.post") as post:
                        post.return_value.status_code = 200
                        post.return_value.json.return_value = {
                            "candidates": [{"finishReason": "STOP", "content": {"parts": [{"text": "สวัสดี"}]}}]
                        }
                        self.assertEqual(engine._perform_translation("Hello", "Translate to Thai", None), "สวัสดี")
                        self.assertTrue(post.call_args.args[0].endswith("/gemini-3.8-flash:generateContent"))
                        self.assertEqual(post.call_args.kwargs["headers"]["x-goog-api-key"], "test-key")
                        self.assertFalse(any("inline_data" in part for part in post.call_args.kwargs["json"]["contents"][0]["parts"]))
                page.save_settings()
                store = isolated_settings()
                self.assertFalse(any("api_key" in name for name in store.allKeys()))
                page.ui.save_keys_checkbox.setChecked(True)
                page.save_settings()
                key.clear()
                combo.setCurrentIndex(combo.findData("Ollama"))
                page.load_settings()
                self.assertEqual(page.get_tool_selection("translator"), "Gemini-3.8-Flash")
                self.assertEqual(key.text(), "test-key")
                page.ui.save_keys_checkbox.setChecked(False)
                page.save_settings()
                self.assertFalse(any("api_key" in name for name in store.allKeys()))
                page.deleteLater()

    def test_lite_selection_reaches_engine_and_connection_test_after_reload(self):
        with tempfile.TemporaryDirectory() as directory:
            def isolated_settings(*_args):
                return QtCore.QSettings(str(Path(directory) / "settings.ini"), QtCore.QSettings.Format.IniFormat)

            with patch("app.ui.settings.settings_page.QSettings", side_effect=isolated_settings), patch("app.ui.settings.settings_page.keyring.get_password", return_value=None), patch("app.ui.settings.settings_page.keyring.delete_password"):
                page = SettingsPage()
                combo = page.ui.translator_combo
                for model in ("Gemini-3.5-Flash-Lite", "Gemini-3.1-Flash-Lite"):
                    with self.subTest(model=model):
                        self.assertGreaterEqual(combo.findData(model), 0)
                        combo.setCurrentIndex(combo.findData(model))
                        page.save_settings()
                        combo.setCurrentIndex(combo.findData("Ollama"))
                        page.load_settings()
                        self.assertEqual(page.get_tool_selection("translator"), model)
                        self.assertEqual(page.ui.credentials_page.gemini_model_name, model)
                        page.ui.credential_widgets["Google Gemini_api_key"].setText("test-key")
                        config = TranslationConfig.from_settings(page, source_lang="English", target_lang="Thai")
                        engine = TranslationFactory.create_engine_from_config(config)
                        self.assertEqual(engine.model_api_name, MODEL_MAP[model])
                page.deleteLater()


if __name__ == "__main__":
    unittest.main()
