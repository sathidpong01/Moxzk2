import os
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import MagicMock, Mock, patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtCore, QtGui, QtWidgets

from app.controllers.image import ImageStateController
from app.controllers.projects import ProjectController
from app.controllers.text import TextController
from app.controllers.translation_rules import TranslationRuleController
from app.ui.canvas.image_viewer import ImageViewer
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.settings.settings_page import SettingsPage
from app.ui.translation_context_panel import TranslationContextPanel
from app.ui.translation_rule_dialog import TranslationRuleDialog
from modules.translation.correction_rules import decode_suggestion
from modules.translation.llm.base import BaseLLMTranslation
from modules.utils.textblock import TextBlock


class FakeLLM(BaseLLMTranslation):
    def __init__(self):
        super().__init__()
        self.target_lang = "Thai"
        self.img_as_llm_input = True
        self.max_tokens = 5000
        self.temperature = 1
        self.calls = []
        self.response = '{"kind":"note","text":"A uses ฉัน–นาย with B only in private."}'

    def _perform_translation(self, user, system, image):
        assert image is None and not self.img_as_llm_input
        self.calls.append(user)
        return self.response


class CorrectionRuleTests(unittest.TestCase):
    def test_draft_is_text_only_scoped_and_restores_engine_options(self):
        engine = FakeLLM()
        suggestion = engine.suggest_correction_rule("Hi", "คุณ", "นาย", "A speaks privately with B")
        self.assertEqual(suggestion[0], "note")
        self.assertIn('"corrected_translation": "นาย"', engine.calls[0])
        self.assertIn("one-scene correction is not a permanent story fact", engine.calls[0])
        self.assertTrue(engine.img_as_llm_input)
        self.assertEqual((engine.max_tokens, engine.temperature), (5000, 1))
        engine.response = '{"kind":"glossary","text":"invalid"}'
        with self.assertRaises(ValueError):
            engine.suggest_correction_rule("Hi", "คุณ", "นาย", "")
        self.assertTrue(engine.img_as_llm_input)
        self.assertEqual((engine.max_tokens, engine.temperature), (5000, 1))

    def test_suggestions_validate_before_any_project_mutation(self):
        self.assertEqual(decode_suggestion('```json\n{"kind":"glossary","text":"Sakura -> ซากุระ"}\n```'),
                         ("glossary", "Sakura -> ซากุระ"))
        for response in ('{}', '{"kind":"note","text":null}', '{"kind":"note","text":""}',
                         '{"kind":"glossary","text":"A -> เอ\\nB -> บี"}',
                         '{"kind":"other","text":"test"}', 'no response'):
            with self.subTest(response=response), self.assertRaises(ValueError):
                decode_suggestion(response)


class CorrectionRuleFlowTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def setUp(self):
        self.main = QtWidgets.QWidget()
        main = self.main
        fields = SimpleNamespace(
            extra_context=QtWidgets.QPlainTextEdit(main), project_glossary=QtWidgets.QPlainTextEdit(main),
            project_memory=QtWidgets.QPlainTextEdit(main), auto_story_memory=QtWidgets.QPlainTextEdit(main),
            auto_story_memory_enabled=QtWidgets.QCheckBox(main), clear_auto_story_memory=QtWidgets.QPushButton(main),
            general_translation_rules=QtWidgets.QPlainTextEdit(main),
        )
        fields.general_translation_rules.setPlainText("Use natural Thai.")
        fields.project_memory.setPlainText("A and B are friends in chapter 1.")
        main.context_panel = TranslationContextPanel(fields, main)
        main.image_viewer = ImageViewer(main)
        main.loading = QtWidgets.QLabel(main)
        main.loading.hide()
        main._batch_active = False
        main.image_files = ["page1", "page2"]
        main.curr_img_idx = 0
        main.blk_list = [TextBlock(text_bbox=[10, 10, 200, 100], text="Hello, B", translation="Hello, B",
                                  object_id="a", story_generated_translation="Hello, B")]
        main.image_states = {"page1": {"blk_list": main.blk_list}}
        main.curr_tblock = main.blk_list[0]
        main.curr_tblock_item = main.image_viewer.add_text_item(TextItemProperties(
            text="Hello, B", font_family="Arial", font_size=12, width=190,
            text_color=QtGui.QColor("black"), object_id="a"))
        main.t_text_edit = QtWidgets.QPlainTextEdit(main)
        main.font_size_dropdown = QtWidgets.QDoubleSpinBox(main)
        main.mark_project_dirty = Mock()
        main.refresh_retranslate_page_button = Mock()
        main.auto_story_memory = ""
        main.s_combo = QtWidgets.QComboBox(main)
        main.s_combo.addItem("English")
        main.t_combo = QtWidgets.QComboBox(main)
        main.t_combo.addItem("Thai")
        main.lang_mapping = {"English": "English", "Thai": "Thai"}
        main.settings_page = SimpleNamespace(
            ui=SimpleNamespace(llms_page=fields, extra_context=fields.extra_context,
                               uppercase_checkbox=QtWidgets.QCheckBox(main), tr=lambda value: value),
            get_llm_settings=lambda: {"general_translation_rules": fields.general_translation_rules.toPlainText(),
                                      "extra_context": fields.extra_context.toPlainText(),
                                      "project_memory": fields.project_memory.toPlainText(),
                                      "project_glossary": fields.project_glossary.toPlainText()},
            get_tool_selection=lambda _: "Ollama", get_ollama_settings=lambda: {"model": "test"},
            get_credentials=lambda _: {},
        )
        main.undo_group = QtGui.QUndoGroup(main)
        self.stack = QtGui.QUndoStack(main)
        main.undo_group.addStack(self.stack)
        main.undo_group.setActiveStack(self.stack)
        main.text_ctrl = TextController.__new__(TextController)
        ctrl = main.text_ctrl
        ctrl.main = main
        ctrl._suspend_text_command = ctrl._is_updating_from_edit = False
        ctrl._pending_text_command = None
        ctrl._correction_baselines = {}
        ctrl._last_item_text = {main.curr_tblock_item: "Hello, B"}
        ctrl._last_item_html = {main.curr_tblock_item: main.curr_tblock_item.toHtml()}
        ctrl._text_change_timer = QtCore.QTimer(main)
        ctrl._text_change_timer.setSingleShot(True)
        main.curr_tblock_item.text_changed.connect(lambda text: ctrl.update_text_block_from_item(main.curr_tblock_item, text))
        main.translation_rule_ctrl = TranslationRuleController(main)
        self.jobs = []
        main.run_threaded = lambda *job: self.jobs.append(job)
        self.engine = FakeLLM()

    def tearDown(self):
        self.stack.clear()
        self.main.close()

    def correct(self):
        self.main.curr_tblock_item.set_plain_text("สวัสดี นาย")
        self.assertTrue(self.main.context_panel.remember_correction.isEnabled())
        self.assertEqual(self.engine.calls, [])

    def request(self):
        with patch("app.controllers.translation_rules.TranslationFactory.create_engine_from_config", return_value=self.engine):
            self.main.context_panel.remember_correction.click()
        self.assertEqual(len(self.jobs), 1)
        return self.jobs[0]

    def test_confirmed_edited_draft_is_saved_only_in_story_notes_and_undoable(self):
        self.correct()
        work, ready, _, finished = self.request()

        class ReviewedDialog(TranslationRuleDialog):
            def exec(self):
                self.draft.setPlainText("A uses ฉัน–นาย only when talking privately with B.")
                self.accept()
                return self.result()

        with patch("app.controllers.translation_rules.TranslationRuleDialog", ReviewedDialog):
            ready(work())
        finished()
        panel = self.main.context_panel
        self.assertIn("A uses ฉัน–นาย only", panel.story_notes.toPlainText())
        self.assertEqual(panel.story_notes.toPlainText(), self.main.settings_page.ui.llms_page.project_memory.toPlainText())
        self.assertEqual(self.main.settings_page.ui.llms_page.general_translation_rules.toPlainText(), "Use natural Thai.")
        self.assertEqual(self.main.curr_tblock.translation, "สวัสดี นาย")
        panel.story_notes.undo()
        self.assertEqual(panel.story_notes.toPlainText(), "A and B are friends in chapter 1.")
        self.assertEqual(self.engine.img_as_llm_input, True)

    def test_cancel_and_stale_project_never_save_a_guideline(self):
        for stale in (False, True):
            with self.subTest(stale=stale):
                self.jobs.clear()
                self.correct()
                work, ready, _, finished = self.request()
                if stale:
                    self.main.image_files = list(self.main.image_files)
                dialog = Mock()
                dialog.exec.return_value = QtWidgets.QDialog.Rejected
                with patch("app.controllers.translation_rules.TranslationRuleDialog", return_value=dialog) as create:
                    ready(work())
                    if stale:
                        create.assert_not_called()
                finished()
                self.assertEqual(self.main.context_panel.story_notes.toPlainText(), "A and B are friends in chapter 1.")
                self.assertEqual(self.main.context_panel.glossary.toPlainText(), "")
                self.assertEqual(self.main.curr_tblock.translation, "สวัสดี นาย")
                self.engine.calls.clear()

    def test_undo_disables_remember_and_redo_restores_correction(self):
        self.correct()
        self.main.text_ctrl._commit_pending_text_command()
        self.stack.undo()
        self.assertFalse(self.main.context_panel.remember_correction.isEnabled())
        self.stack.redo()
        self.assertTrue(self.main.context_panel.remember_correction.isEnabled())
        self.assertEqual(self.main.text_ctrl.selected_correction()[2:], ("Hello, B", "สวัสดี นาย"))

    def test_request_error_keeps_context_and_allows_retry(self):
        self.correct()
        _, _, error, finished = self.request()
        self.assertFalse(self.main.context_panel.remember_correction.isEnabled())
        error((RuntimeError, RuntimeError("Service unavailable"), ""))
        finished()
        self.assertIn("Service unavailable", self.main.context_panel.correction_status.text())
        self.assertEqual(self.main.context_panel.story_notes.toPlainText(), "A and B are friends in chapter 1.")
        self.assertTrue(self.main.context_panel.remember_correction.isEnabled())

    def test_edited_selection_discards_pending_suggestion(self):
        self.correct()
        work, ready, _, finished = self.request()
        self.main.curr_tblock_item.set_plain_text("สวัสดี คุณบี")
        with patch("app.controllers.translation_rules.TranslationRuleDialog") as dialog:
            ready(work())
            dialog.assert_not_called()
        finished()
        self.assertEqual(self.main.context_panel.story_notes.toPlainText(), "A and B are friends in chapter 1.")

    def test_confirmed_glossary_is_saved_in_existing_project_editor(self):
        self.correct()
        self.engine.response = '{"kind":"glossary","text":"B -> บี"}'
        work, ready, _, finished = self.request()

        class ReviewedDialog(TranslationRuleDialog):
            def exec(self):
                self.accept()
                return self.result()

        with patch("app.controllers.translation_rules.TranslationRuleDialog", ReviewedDialog):
            ready(work())
        finished()
        fields = self.main.settings_page.ui.llms_page
        self.assertEqual(fields.project_glossary.toPlainText(), "B -> บี")
        self.assertEqual(fields.project_memory.toPlainText(), "A and B are friends in chapter 1.")

    def test_legacy_block_remembers_first_edit_and_invalidates_changed_ocr(self):
        self.main.curr_tblock.story_generated_translation = None
        self.correct()
        self.main.curr_tblock_item.set_plain_text("สวัสดี นายบี")
        self.assertEqual(self.main.text_ctrl.selected_correction()[2], "Hello, B")
        self.main.curr_tblock.text = "Changed source"
        self.assertIsNone(self.main.text_ctrl.selected_correction())

    def test_dialog_rejects_duplicate_glossary_without_changing_existing_terms(self):
        dialog = TranslationRuleDialog("A", "เอ", "เอ", ("glossary", "A -> เอ"), "A -> เอ", self.main)
        dialog.accept()
        self.assertEqual(dialog.result(), QtWidgets.QDialog.Rejected)
        self.assertIn("duplicate", dialog.status.text())

    def test_new_project_clears_story_rules_but_keeps_general_preferences(self):
        main = MagicMock()
        main.settings_page = self.main.settings_page
        fields = main.settings_page.ui.llms_page
        fields.extra_context.setPlainText("Details of the old story")
        fields.project_glossary.setPlainText("A -> เอ")
        main.text_ctrl._correction_baselines = {"a": ("source", "old")}
        controller = ImageStateController.__new__(ImageStateController)
        controller.main = main
        controller._nav_request_id = 0
        controller._page_skip_errors = {}
        controller._suppress_dismiss_message_ids = set()
        controller._close_transient_skip_notice = Mock()
        controller._hide_active_page_skip_error = Mock()
        controller.page_list_loader = Mock()
        controller.clear_state()
        self.assertEqual(fields.extra_context.toPlainText(), "")
        self.assertEqual(fields.project_memory.toPlainText(), "")
        self.assertEqual(fields.project_glossary.toPlainText(), "")
        self.assertEqual(fields.general_translation_rules.toPlainText(), "Use natural Thai.")
        self.assertEqual(main.text_ctrl._correction_baselines, {})

    def test_existing_project_context_loads_without_overwriting_general_preferences(self):
        main = MagicMock()
        main.workflow_settings = {}
        main.settings_page = self.main.settings_page
        main._loaded_project_glossary = "A -> เอ"
        main._loaded_project_memory = "Existing story notes"
        main._loaded_auto_story_memory_enabled = False
        main._loaded_story_continuity = {}
        main.auto_story_memory = ""
        controller = ProjectController.__new__(ProjectController)
        controller.main = main
        controller.load_state_to_ui("Legacy extra context")
        fields = main.settings_page.ui.llms_page
        self.assertEqual(fields.extra_context.toPlainText(), "Legacy extra context")
        self.assertEqual(fields.project_memory.toPlainText(), "Existing story notes")
        self.assertEqual(fields.general_translation_rules.toPlainText(), "Use natural Thai.")

    def test_application_settings_exclude_project_context(self):
        settings = MagicMock()
        settings.get_llm_settings.return_value = self.main.settings_page.get_llm_settings()
        saved = SettingsPage.get_all_settings(settings)["llm"]
        self.assertEqual(saved["general_translation_rules"], "Use natural Thai.")
        for key in ("extra_context", "project_memory", "project_glossary"):
            self.assertNotIn(key, saved)

    def test_general_preferences_persist_without_saving_current_story_rules(self):
        settings = MagicMock()
        settings.ui.value_mappings = {}
        settings.ui.save_keys_checkbox.isChecked.return_value = True
        settings.ui.llms_page.ollama_api_key_input.text.return_value = ""
        settings.get_credentials.return_value = {}
        settings.get_llm_settings.return_value = self.main.settings_page.get_llm_settings()
        settings.get_all_settings.return_value = {"llm": SettingsPage.get_all_settings(settings)["llm"]}
        with tempfile.TemporaryDirectory() as directory:
            path = os.path.join(directory, "settings.ini")
            saved = QtCore.QSettings(path, QtCore.QSettings.IniFormat)
            saved.setValue("llm/extra_context", "Legacy instructions")
            with patch("app.ui.settings.settings_page.QSettings", return_value=saved):
                SettingsPage.save_settings(settings)
            saved.sync()
            restored = QtCore.QSettings(path, QtCore.QSettings.IniFormat)
            self.assertEqual(restored.value("llm/general_translation_rules"), "Use natural Thai.")
            self.assertEqual(restored.value("llm/extra_context"), "Legacy instructions")
            self.assertFalse(restored.contains("llm/project_memory"))
