import os
import unittest
from unittest.mock import patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtWidgets

from app.catalog import ClientCatalog
from app.ui.settings.settings_ui import SettingsPageUI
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

    def test_bundled_catalog_only_exposes_local_first_choices(self):
        catalog = ClientCatalog.fallback()
        self.assertEqual([item["id"] for item in catalog["translators"]], ["Ollama", "Custom"])
        self.assertEqual(
            [item["id"] for item in catalog["ocr_models"]],
            ["Default", "Windows OneOCR"],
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
        self.assertEqual(len(ui.nav_cards), 9)
        self.assertFalse(hasattr(ui, "account_page"))
        self.assertEqual(ui.image_checkbox.text(), ui.tr("Provide Image as Input to AI"))
        self.assertFalse(ui.tools_page.oneocr_widget.isVisible())
        oneocr_index = ui.ocr_combo.findData("Windows OneOCR")
        if oneocr_index < 0:
            oneocr_index = ui.ocr_combo.findText(ui.tr("Windows OneOCR (Experimental)"))
        ui.ocr_combo.setCurrentIndex(oneocr_index)
        self.assertFalse(ui.tools_page.oneocr_widget.isHidden())
        ui.deleteLater()


if __name__ == "__main__":
    unittest.main()
