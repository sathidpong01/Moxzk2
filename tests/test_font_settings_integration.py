import os
import json
import unittest
from types import SimpleNamespace
from unittest.mock import MagicMock

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6.QtWidgets import QApplication

from app.controllers.text import TextController
from app.ui.emotion_font_dialog import EmotionFontDialog
from app.ui.settings.text_rendering_page import TextRenderingPage
from app.ui.settings.llms_page import LlmsPage
from app.ui.main_window.tools import ToolStateMixin
from modules.rendering.emotion_fonts import EMOTIONS, default_presets, load_presets, refresh_available_fonts, save_presets
from unittest.mock import patch


FREE_CLOUD_MODELS = (
    "gemma4:31b",
    "gpt-oss:120b",
    "gpt-oss:20b",
    "nemotron-3-nano:30b",
    "nemotron-3-super",
    "nemotron-3-ultra",
)


class FontSettingsIntegrationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QApplication.instance() or QApplication([])

    def test_global_emotion_controls_live_with_text_rendering_settings(self):
        page = TextRenderingPage()
        self.assertTrue(hasattr(page, "emotion_fonts_checkbox"))
        self.assertTrue(hasattr(page, "emotion_fonts_button"))
        self.assertEqual(len(EMOTIONS), 4)
        with patch("app.ui.emotion_font_dialog.load_presets", return_value={key: "Tahoma" for key in EMOTIONS}):
            dialog = EmotionFontDialog("Tahoma")
        self.assertEqual(list(dialog.choices), list(EMOTIONS))

    def test_selected_item_font_does_not_replace_render_default(self):
        main = MagicMock()
        main.lang_mapping = {"ไทย": "Thai"}
        main.t_combo.currentText.return_value = "ไทย"
        main.font_dropdown.currentText.return_value = "Item font"
        main.default_font_family = "Default font"
        main.settings_page.ui.min_font_spinbox.value.return_value = 5
        main.settings_page.ui.max_font_spinbox.value.return_value = 40
        main.block_font_color_button.property.return_value = "#000000"
        main.outline_font_color_button.property.return_value = "#ffffff"
        main.outline_width_dropdown.currentText.return_value = "1.0"
        main.line_spacing_spinbox.value.return_value = 1.0
        settings = TextController.render_settings(SimpleNamespace(main=main))
        self.assertEqual(settings.font_family, "Default font")

    def test_direct_cloud_offers_exact_free_model_names(self):
        page = LlmsPage()
        page.ollama_mode_combo.setCurrentIndex(page.ollama_mode_combo.findData("cloud"))
        available = [page.ollama_model_combo.itemText(i) for i in range(page.ollama_model_combo.count())]
        self.assertTrue(set(FREE_CLOUD_MODELS).issubset(available))
        page._on_ollama_models_loaded([{"name": "private-model"}], {})
        available = [page.ollama_model_combo.itemText(i) for i in range(page.ollama_model_combo.count())]
        self.assertTrue(set(FREE_CLOUD_MODELS).issubset(available))

    def test_normal_preset_keeps_existing_default_font(self):
        refresh_available_fonts()
        with patch("modules.rendering.emotion_fonts.QFontDatabase.families", return_value=["Tahoma", "Selected"]), patch(
            "modules.rendering.emotion_fonts.font_has_thai", return_value=True
        ):
            self.assertEqual(default_presets("Selected")["normal"], "Selected")
        refresh_available_fonts()

    def test_legacy_normal_preset_does_not_override_selected_default(self):
        settings = MagicMock()
        settings.value.return_value = '{"normal":"Tahoma","angry":"Kanit"}'
        with patch("modules.rendering.emotion_fonts.QSettings", return_value=settings), patch(
            "modules.rendering.emotion_fonts.font_has_thai", return_value=True
        ), patch("modules.rendering.emotion_fonts.default_presets", return_value={"normal": "Selected", "soft": "Selected", "thought": "Selected", "shout": "Selected"}):
            presets = load_presets("Selected")
        self.assertEqual(presets["normal"], "Selected")
        self.assertEqual(presets["shout"], "Kanit")

    def test_version_two_presets_migrate_to_four_roles(self):
        settings = MagicMock()
        settings.value.return_value = json.dumps({
            "__version": 2, "whisper": "Soft font", "thought": "Thought font", "angry": "Loud font"
        })
        defaults = {key: "Base" for key in EMOTIONS}
        with patch("modules.rendering.emotion_fonts.QSettings", return_value=settings), patch(
            "modules.rendering.emotion_fonts.default_presets", return_value=defaults
        ):
            presets = load_presets("Base")
        self.assertEqual(presets, {
            "normal": "Base", "soft": "Soft font", "thought": "Thought font", "shout": "Loud font"
        })

    def test_saving_presets_keeps_normal_linked_to_default_font(self):
        settings = MagicMock()
        with patch("modules.rendering.emotion_fonts.QSettings", return_value=settings), patch(
            "modules.rendering.emotion_fonts.default_presets", return_value={"normal": "Base", "soft": "Base", "thought": "Base", "shout": "Base"}
        ):
            save_presets({"normal": "Base", "soft": "Base", "thought": "Base", "shout": "Kanit"}, "Base")
        stored = json.loads(settings.setValue.call_args.args[1])
        self.assertNotIn("normal", stored)
        self.assertEqual(stored["shout"], "Kanit")

    def test_manual_font_can_return_to_automatic_preset(self):
        item = MagicMock()
        item.emotion = "shy"
        item.font_size = 20
        item.font_manual = True
        owner = SimpleNamespace(
            render_settings=lambda: SimpleNamespace(font_family="Base"),
            _apply_format_to_selected=lambda _name, callback: callback(item),
            _update_font_auto_button=lambda: None,
        )
        with patch("app.controllers.text.automatic_fonts_enabled", return_value=True), patch(
            "app.controllers.text.font_for_block", return_value="Preset"
        ):
            TextController.reset_font_to_auto(owner)
        item.set_font.assert_called_once_with("Preset", 20)
        self.assertFalse(item.font_manual)
        self.assertEqual(item.font_family, "Preset")

    def test_importing_font_changes_default_without_restyling_selected_box(self):
        owner = SimpleNamespace(
            ensure_custom_font_loaded=lambda name: name,
            default_font_family="Old",
            curr_tblock_item=object(),
            font_dropdown=MagicMock(),
            set_font=MagicMock(),
        )
        with patch("app.ui.main_window.tools.QtCore.QSettings"):
            ToolStateMixin.set_imported_default_font(owner, "Imported")
        self.assertEqual(owner.default_font_family, "Imported")
        owner.set_font.assert_not_called()


if __name__ == "__main__":
    unittest.main()
