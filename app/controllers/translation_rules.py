from copy import copy

from PySide6 import QtCore, QtGui, QtWidgets

from app.ui.translation_rule_dialog import TranslationRuleDialog
from modules.translation.config import TranslationConfig
from modules.translation.factory import TranslationFactory
from modules.translation.llm.base import BaseLLMTranslation
from modules.translation.project_context import build_request_context
from modules.utils.language_utils import to_canonical_language_name


class TranslationRuleController(QtCore.QObject):
    def __init__(self, main):
        super().__init__(main)
        self.main = main
        self.panel = main.context_panel
        self._busy = False
        self.panel.remember_correction.clicked.connect(self.remember)
        self.refresh()

    def refresh(self):
        self.panel.remember_correction.setEnabled(
            not self._busy and not self.main.loading.isVisible()
            and not getattr(self.main, "_batch_active", False)
            and self.main.text_ctrl.selected_correction() is not None)

    def remember(self):
        if self._busy or self.main.loading.isVisible() or getattr(self.main, "_batch_active", False):
            return
        self.main.text_ctrl._commit_pending_text_command()
        correction = self.main.text_ctrl.selected_correction()
        index = self.main.curr_img_idx
        if correction is None or not 0 <= index < len(self.main.image_files):
            self.panel.correction_status.setText(self.tr("Select a text object whose translation you corrected first."))
            return
        project_pages = self.main.image_files
        path = project_pages[index]
        _, source, before, after = correction
        try:
            config = TranslationConfig.from_settings(
                self.main.settings_page,
                source_lang=to_canonical_language_name(self.main.s_combo.currentText(), self.main.lang_mapping),
                target_lang=to_canonical_language_name(self.main.t_combo.currentText(), self.main.lang_mapping),
            )
            # A private copy keeps temporary text-only options out of concurrent translation requests.
            engine = copy(TranslationFactory.create_engine_from_config(config))
            if not isinstance(engine, BaseLLMTranslation):
                raise ValueError(self.tr("Select an AI translator to suggest a correction guideline."))
            block = self.main.text_ctrl._find_text_block_for_item(self.main.curr_tblock_item)
            context = build_request_context(self.main, path, [block])
        except Exception as exc:
            self.panel.correction_status.setText(self.tr(str(exc)))
            return

        def still_current():
            current_index = self.main.curr_img_idx
            return (self.main.image_files is project_pages and 0 <= current_index < len(project_pages)
                    and project_pages[current_index] == path
                    and self.main.text_ctrl.selected_correction() == correction)

        def ready(suggestion):
            if not still_current():
                self.panel.correction_status.setText(self.tr("Selection or project changed. Select the corrected text and try again."))
                return
            dialog = TranslationRuleDialog(source, before, after, suggestion, self.panel.glossary.toPlainText(), self.main)
            if dialog.exec() != QtWidgets.QDialog.Accepted:
                self.panel.correction_status.setText(self.tr("Suggestion cancelled. Nothing was saved."))
                return
            if not still_current():
                self.panel.correction_status.setText(self.tr("Selection or project changed. Nothing was saved."))
                return
            kind, text = dialog.suggestion
            editor = self.panel.glossary if kind == "glossary" else self.panel.story_notes
            existing = editor.toPlainText().strip()
            if text in existing.split("\n\n"):
                self.panel.correction_status.setText(self.tr("This guideline is already saved."))
                return
            cursor = editor.textCursor()
            cursor.movePosition(QtGui.QTextCursor.End)
            cursor.beginEditBlock()
            cursor.insertText(("\n" if kind == "glossary" else "\n\n") + text if existing else text)
            cursor.endEditBlock()
            self.panel.correction_status.setText(self.tr("Saved for this story. It will be used on the next translation."))

        def error(error_tuple):
            if self.main.image_files is project_pages:
                error = error_tuple[1] if isinstance(error_tuple, tuple) else error_tuple
                self.panel.correction_status.setText(self.tr("Could not suggest a guideline: {error}").format(error=self.tr(str(error))))

        def finished():
            self._busy = False
            self.refresh()

        self._busy = True
        self.refresh()
        self.panel.correction_status.setText(self.tr("Suggesting a guideline with the selected AI model..."))
        self.main.run_threaded(lambda: engine.suggest_correction_rule(source, before, after, context), ready, error, finished)
