"""Quick access to the project's translation context from the page sidebar."""

from PySide6 import QtCore, QtWidgets
from app.ui.dayu_widgets.qt import MIcon

from modules.translation.project_context import parse_glossary


class TranslationContextPanel(QtWidgets.QWidget):
    def __init__(self, settings_controls, parent=None):
        super().__init__(parent)
        self.setObjectName("workspaceContextPanel")
        self.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        self.setMinimumWidth(260)

        layout = QtWidgets.QVBoxLayout(self)
        layout.setContentsMargins(8, 8, 8, 8)
        layout.setSpacing(6)
        layout.addWidget(QtWidgets.QLabel(self.tr("Project translation context")))
        scope = QtWidgets.QLabel(self.tr("This project"))
        scope.setObjectName("toolsSubLabel")
        layout.addWidget(scope)
        self.manual_toggle = QtWidgets.QToolButton()
        self.manual_toggle.setText(self.tr("Your story context"))
        self.manual_toggle.setToolButtonStyle(QtCore.Qt.ToolButtonTextBesideIcon)
        self.manual_toggle.setArrowType(QtCore.Qt.DownArrow)
        self.manual_toggle.setCheckable(True)
        self.manual_toggle.setChecked(True)
        layout.addWidget(self.manual_toggle)
        self.manual_fields = QtWidgets.QWidget()
        manual = QtWidgets.QVBoxLayout(self.manual_fields)
        manual.setContentsMargins(0, 0, 0, 0)
        manual.setSpacing(4)
        layout.addWidget(self.manual_fields)
        self.manual_toggle.toggled.connect(self.manual_fields.setVisible)
        self.manual_toggle.toggled.connect(lambda value: self.manual_toggle.setArrowType(
            QtCore.Qt.DownArrow if value else QtCore.Qt.RightArrow))
        self.story_rules = settings_controls.extra_context
        self.glossary = settings_controls.project_glossary
        self.story_notes = settings_controls.project_memory
        for title, editor, validator in (
                (self.tr("Rules for this story"), self.story_rules, None),
                (self.tr("Glossary"), self.glossary, parse_glossary),
                (self.tr("Story notes"), self.story_notes, None)):
            row = QtWidgets.QHBoxLayout()
            row.addWidget(QtWidgets.QLabel(title), 1)
            expand = QtWidgets.QToolButton()
            expand.setIcon(MIcon("gridicons--create.svg"))
            expand.setFixedSize(28, 28)
            expand.setToolTip(self.tr("Expand editor: {field}").format(field=title))
            expand.clicked.connect(lambda _checked=False, source=editor, caption=title, check=validator:
                                   self._expand_field(source, caption, check))
            row.addWidget(expand)
            manual.addLayout(row)
            editor.setFixedHeight(100)
            editor.setAccessibleName(title)
            manual.addWidget(editor)
        self.glossary_status = getattr(settings_controls, "glossary_status", QtWidgets.QLabel())
        self.glossary_status.setWordWrap(True)
        manual.addWidget(self.glossary_status)
        self.remember_correction = QtWidgets.QPushButton(self.tr("Remember correction…"))
        self.remember_correction.setEnabled(False)
        self.remember_correction.setToolTip(self.tr(
            "Select a corrected text object. The selected AI model suggests a note or glossary entry for you to review before saving. "
            "Online models use API quota only when you click."))
        manual.addWidget(self.remember_correction)
        self.correction_status = QtWidgets.QLabel()
        self.correction_status.setWordWrap(True)
        manual.addWidget(self.correction_status)

        self.memory_toggle = QtWidgets.QToolButton()
        self.memory_toggle.setText(self.tr("Automatic story memory") + " · AI")
        self.memory_toggle.setToolButtonStyle(QtCore.Qt.ToolButtonTextBesideIcon)
        self.memory_toggle.setArrowType(QtCore.Qt.DownArrow)
        self.memory_toggle.setCheckable(True)
        self.memory_toggle.setChecked(True)
        layout.addWidget(self.memory_toggle)
        self.memory_body = QtWidgets.QWidget()
        memory = QtWidgets.QVBoxLayout(self.memory_body)
        memory.setContentsMargins(0, 0, 0, 0)
        memory.setSpacing(4)
        layout.addWidget(self.memory_body)
        self.memory_toggle.toggled.connect(self.memory_body.setVisible)
        self.memory_toggle.toggled.connect(lambda value: self.memory_toggle.setArrowType(
            QtCore.Qt.DownArrow if value else QtCore.Qt.RightArrow))
        self.auto_enabled = settings_controls.auto_story_memory_enabled
        self.auto_enabled.setToolTip(self.tr("Keep source-backed facts every four pages; review AI translations after a batch."))
        memory.addWidget(self.auto_enabled)
        self.auto_memory = settings_controls.auto_story_memory
        self.auto_memory.setReadOnly(True)
        self.auto_memory.setParent(self)
        self.auto_memory.hide()
        self.memory_summary = QtWidgets.QLabel()
        self.memory_summary.setWordWrap(True)
        memory.addWidget(self.memory_summary)
        memory_row = QtWidgets.QHBoxLayout()
        self.view_memory = QtWidgets.QPushButton(self.tr("View memory…"))
        self.view_memory.setToolTip(self.tr("Read AI-generated memory. Opening this window does not call an AI model."))
        self.view_memory.clicked.connect(lambda: self._expand_field(
            self.auto_memory, self.tr("Automatic story memory") + " · AI", read_only=True))
        memory_row.addWidget(self.view_memory)
        self.rebuild_memory = QtWidgets.QPushButton(self.tr("Rebuild memory"))
        self.rebuild_memory.setToolTip(self.tr("Rebuild facts from saved source text in groups of four pages. Existing translations stay as they are."))
        memory_row.addWidget(self.rebuild_memory)
        more = QtWidgets.QToolButton()
        more.setText("…")
        more.setToolTip(self.tr("Manage AI memory"))
        menu = QtWidgets.QMenu(more)
        self.clear_memory = settings_controls.clear_auto_story_memory
        self.clear_memory.setParent(self)
        self.clear_memory.hide()
        self.clear_memory_action = menu.addAction(self.tr("Clear AI memory…"), self._confirm_clear_memory)
        self.clear_memory_action.setEnabled(self.clear_memory.isEnabled())
        self.clear_memory.installEventFilter(self)
        more.setMenu(menu)
        more.setPopupMode(QtWidgets.QToolButton.InstantPopup)
        memory_row.addWidget(more)
        memory.addLayout(memory_row)
        self.auto_memory.textChanged.connect(self._refresh_memory_summary)
        self._refresh_memory_summary()

        self.translation_scope = QtWidgets.QLabel()
        self.translation_scope.setWordWrap(True)
        layout.addWidget(self.translation_scope)
        self.retranslate_pages = QtWidgets.QPushButton(self.tr("Retranslate selected pages"))
        self.retranslate_pages.setToolTip(self.tr("Select affected pages in the left list, or use the current page. If memory is wrong, rebuild it before and after retranslation."))
        self.review_translations = QtWidgets.QPushButton(self.tr("Review earlier translations"))
        self.review_translations.setToolTip(self.tr("Use later source evidence to correct AI drafts and update their layout. Manually edited text is kept."))
        layout.addWidget(self.review_translations)
        layout.addWidget(self.retranslate_pages)
        self.story_memory_status = getattr(settings_controls, "story_memory_status", QtWidgets.QLabel())
        self.story_memory_status.setWordWrap(True)
        layout.addWidget(self.story_memory_status)
        layout.addStretch()
        self.refresh_translation_scope()

        self.glossary.textChanged.connect(self._validate_glossary)
        self._validate_glossary()

    def _expand_field(self, source, title, validate=None, *, read_only=False):
        from app.ui.compact_controls import ExpandedTextDialog
        dialog = ExpandedTextDialog(source, title, self.window(), read_only=read_only, validate=validate)
        dialog.exec()
        dialog.deleteLater()

    def _refresh_memory_summary(self):
        self.memory_summary.setText(self.tr("AI-generated memory is available. Review before using.")
                                    if self.auto_memory.toPlainText().strip() else self.tr("No automatic memory yet."))

    def refresh_translation_scope(self):
        pages = getattr(self.window(), "page_list", None)
        count = len(pages.selectedItems()) if pages is not None else 0
        self.translation_scope.setText(self.tr("Retranslation scope: {count} selected pages").format(count=count)
                                       if count > 1 else self.tr("Retranslation scope: current page"))

    def _confirm_clear_memory(self):
        answer = QtWidgets.QMessageBox.question(self, self.tr("Clear AI memory"), self.tr(
            "Clear generated memory and source-backed facts for this project? Your rules, glossary, story notes and translations are kept."),
            QtWidgets.QMessageBox.Yes | QtWidgets.QMessageBox.Cancel, QtWidgets.QMessageBox.Cancel)
        if answer == QtWidgets.QMessageBox.Yes:
            self.clear_memory.click()

    def eventFilter(self, watched, event):
        if watched is self.clear_memory and event.type() == QtCore.QEvent.EnabledChange:
            self.clear_memory_action.setEnabled(self.clear_memory.isEnabled())
        return super().eventFilter(watched, event)

    def set_auto_memory(self, memory: str):
        if self.auto_memory.toPlainText() != memory:
            with QtCore.QSignalBlocker(self.auto_memory):
                self.auto_memory.setPlainText(memory)
        self._refresh_memory_summary()

    def _validate_glossary(self):
        try:
            parse_glossary(self.glossary.toPlainText())
        except ValueError as exc:
            self.glossary_status.setText(str(exc))
            self.glossary_status.setStyleSheet("color: #e67575")
        else:
            self.glossary_status.clear()
