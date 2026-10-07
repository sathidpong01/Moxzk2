import os
import unittest
from types import SimpleNamespace, MethodType
from unittest.mock import patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtWidgets

from controller import Moxzk


class OllamaToolbarTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def make_owner(self):
        settings_combo = QtWidgets.QComboBox()
        settings_combo.setEditable(True)
        settings_combo.addItems(["qwen3.5:cloud", "gemma3:cloud"])
        toolbar_combo = QtWidgets.QComboBox()
        translator_combo = QtWidgets.QComboBox()
        translator_combo.addItems(["Ollama", "Gemini-3.8-Flash", "Gemini-3.5-Flash-Lite", "Gemini-3.1-Flash-Lite", "Custom"])
        custom_model = QtWidgets.QLineEdit("custom-model")
        owner = SimpleNamespace(
            settings_page=SimpleNamespace(
                get_tool_selection=lambda _tool: translator_combo.currentText(),
                ui=SimpleNamespace(
                    translator_combo=translator_combo,
                    credential_widgets={"Custom_model": custom_model},
                    credentials_page=SimpleNamespace(
                        gemini_connection_state="untested",
                        gemini_test_status=QtWidgets.QLabel("Not tested"),
                    ),
                    llms_page=SimpleNamespace(ollama_model_combo=settings_combo),
                )
            ),
            ollama_model_toolbar_combo=toolbar_combo,
            gemini_connection_indicator=QtWidgets.QLabel(),
        )
        owner._sync_gemini_connection_indicator = MethodType(Moxzk._sync_gemini_connection_indicator, owner)
        translator_combo.currentTextChanged.connect(lambda _text: Moxzk._sync_ollama_model_toolbar(owner))
        settings_combo.currentTextChanged.connect(lambda text: Moxzk._sync_ollama_model_toolbar(owner, text))
        toolbar_combo.currentTextChanged.connect(lambda text: Moxzk._set_ollama_model_from_toolbar(owner, text))
        return owner, settings_combo, toolbar_combo

    def test_toolbar_mirrors_settings_model_list(self):
        owner, _settings_combo, toolbar_combo = self.make_owner()

        Moxzk._sync_ollama_model_toolbar(owner, "gemma3:cloud")

        self.assertEqual(
            [toolbar_combo.itemText(i) for i in range(toolbar_combo.count())],
            ["qwen3.5:cloud", "gemma3:cloud"],
        )
        self.assertEqual(toolbar_combo.currentText(), "gemma3:cloud")

    def test_toolbar_selection_updates_settings_model(self):
        owner, settings_combo, _toolbar_combo = self.make_owner()

        with patch("controller.QtCore.QSettings"):
            Moxzk._set_ollama_model_from_toolbar(owner, "gemma3:cloud")

        self.assertEqual(settings_combo.currentText(), "gemma3:cloud")

    def test_provider_switch_and_ollama_refresh_keep_active_model(self):
        owner, settings_combo, toolbar_combo = self.make_owner()
        settings_combo.setCurrentText("gemma3:cloud")
        provider_combo = owner.settings_page.ui.translator_combo
        provider_combo.setCurrentText("Gemini-3.8-Flash")
        self.assertEqual(toolbar_combo.currentText(), "Gemini-3.8-Flash")
        for model in ("Gemini-3.5-Flash-Lite", "Gemini-3.1-Flash-Lite", "Gemini-3.8-Flash"):
            provider_combo.setCurrentText(model)
            self.assertEqual(toolbar_combo.currentText(), model)
            self.assertEqual(settings_combo.currentText(), "gemma3:cloud")
        self.assertFalse(toolbar_combo.isEditable())
        self.assertFalse(toolbar_combo.isEnabled())
        self.assertFalse(owner.gemini_connection_indicator.isHidden())
        with patch("controller.QtCore.QSettings") as store:
            Moxzk._set_ollama_model_from_toolbar(owner, "Gemini-3.8-Flash")
            store.assert_not_called()
        self.assertEqual(settings_combo.currentText(), "gemma3:cloud")
        settings_combo.addItem("new-ollama-model")
        Moxzk._sync_ollama_model_toolbar(owner, "new-ollama-model")
        self.assertEqual(toolbar_combo.currentText(), "Gemini-3.8-Flash")
        provider_combo.setCurrentText("Ollama")
        self.assertEqual(toolbar_combo.currentText(), "gemma3:cloud")
        self.assertTrue(toolbar_combo.isEditable())
        self.assertTrue(toolbar_combo.isEnabled())
        self.assertTrue(owner.gemini_connection_indicator.isHidden())

    def test_custom_displays_configured_model_without_changing_ollama(self):
        owner, settings_combo, toolbar_combo = self.make_owner()
        owner.settings_page.ui.translator_combo.setCurrentText("Custom")
        self.assertEqual(toolbar_combo.currentText(), "custom-model")
        self.assertFalse(toolbar_combo.isEnabled())
        self.assertEqual(settings_combo.currentText(), "qwen3.5:cloud")

    def test_gemini_indicator_has_status_text_and_detail(self):
        owner, _settings_combo, _toolbar_combo = self.make_owner()
        owner.settings_page.ui.translator_combo.setCurrentText("Gemini-3.8-Flash")
        Moxzk._sync_gemini_connection_indicator(owner, "passed", "API verified")
        self.assertEqual(owner.gemini_connection_indicator.text(), "● Test passed")
        self.assertEqual(owner.gemini_connection_indicator.toolTip(), "API verified")
        Moxzk._sync_gemini_connection_indicator(owner, "quota", "Daily quota exceeded")
        self.assertEqual(owner.gemini_connection_indicator.text(), "● Quota reached")
        self.assertIn("Quota reached", owner.gemini_connection_indicator.accessibleName())


if __name__ == "__main__":
    unittest.main()
