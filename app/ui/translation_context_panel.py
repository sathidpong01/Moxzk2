"""Quick access to the project's translation context from the page sidebar."""

from PySide6 import QtCore, QtWidgets

from modules.translation.project_context import parse_glossary


class TranslationContextPanel(QtWidgets.QWidget):
    def __init__(self, settings_controls, parent=None):
        super().__init__(parent)
        self.setObjectName("workspaceContextPanel")
        self.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        self.setMinimumWidth(260)

        layout = QtWidgets.QVBoxLayout(self)
        layout.setContentsMargins(14, 14, 14, 14)
        layout.setSpacing(10)
        title = QtWidgets.QLabel(self.tr("Project translation context"))
        title.setObjectName("contextPanelTitle")
        layout.addWidget(title)

        self.story_rules = QtWidgets.QPlainTextEdit()
        self.story_rules.setPlaceholderText(self.tr("Additional translation rules for this story only."))
        self.story_rules.setMaximumHeight(100)
        layout.addWidget(QtWidgets.QLabel(self.tr("Rules for this story")))
        layout.addWidget(self.story_rules)

        self.glossary = QtWidgets.QPlainTextEdit()
        self.glossary.setPlaceholderText(
            self.tr("One term per line, e.g. Sakura -> ซากุระ # character name")
        )
        glossary_label = QtWidgets.QLabel(self.tr("Glossary"))
        glossary_label.setObjectName("contextSectionLabel")
        layout.addWidget(glossary_label)
        layout.addWidget(self.glossary, 1)
        self.glossary_status = QtWidgets.QLabel()
        self.glossary_status.setWordWrap(True)
        layout.addWidget(self.glossary_status)

        self.story_notes = QtWidgets.QPlainTextEdit()
        self.story_notes.setPlaceholderText(
            self.tr("Confirmed: A uses ฉัน–นาย with B in private, but polite speech with the boss.\n"
                    "Period: A and B are only friends in chapter 1.\n"
                    "Uncertain: the speaker may be A. Label guesses explicitly.")
        )
        notes_label = QtWidgets.QLabel(self.tr("Story notes"))
        notes_label.setObjectName("contextSectionLabel")
        layout.addWidget(notes_label)
        layout.addWidget(self.story_notes, 1)

        self.remember_correction = QtWidgets.QPushButton(self.tr("Remember this correction for this story"))
        self.remember_correction.setEnabled(False)
        self.remember_correction.setToolTip(self.tr(
            "Select a corrected text object. The selected AI model suggests a note or glossary entry for you to review before saving. "
            "Online models use API quota only when you click."))
        layout.addWidget(self.remember_correction)
        self.correction_status = QtWidgets.QLabel()
        self.correction_status.setWordWrap(True)
        layout.addWidget(self.correction_status)

        self.auto_enabled = QtWidgets.QCheckBox(
            self.tr("Auto summarize pages")
        )
        self.auto_enabled.setToolTip(self.tr("Keep source-backed facts every four pages; review AI translations after a batch."))
        layout.addWidget(self.auto_enabled)
        memory_label = QtWidgets.QLabel(self.tr("Automatic story memory"))
        memory_label.setObjectName("contextSectionLabel")
        layout.addWidget(memory_label)
        self.auto_memory = QtWidgets.QPlainTextEdit()
        self.auto_memory.setReadOnly(True)
        layout.addWidget(self.auto_memory, 1)
        self.clear_memory = QtWidgets.QPushButton(self.tr("Clear automatic memory"))
        layout.addWidget(self.clear_memory)
        self.rebuild_memory = QtWidgets.QPushButton(self.tr("Rebuild memory"))
        self.rebuild_memory.setToolTip(
            self.tr("Rebuild facts from saved source text in groups of four pages. Existing translations stay as they are.")
        )
        layout.addWidget(self.rebuild_memory)
        self.retranslate_pages = QtWidgets.QPushButton(self.tr("Retranslate selected pages"))
        self.retranslate_pages.setToolTip(
            self.tr("Select affected pages in the left list, or use the current page. If memory is wrong, rebuild it before and after retranslation.")
        )
        layout.addWidget(self.retranslate_pages)
        self.review_translations = QtWidgets.QPushButton(self.tr("Review earlier translations"))
        self.review_translations.setToolTip(self.tr("Use later source evidence to correct AI drafts and update their layout. Manually edited text is kept."))
        layout.addWidget(self.review_translations)
        self.story_memory_status = QtWidgets.QLabel()
        self.story_memory_status.setWordWrap(True)
        layout.addWidget(self.story_memory_status)

        self._bind_text(self.glossary, settings_controls.project_glossary)
        self._bind_text(self.story_rules, settings_controls.extra_context)
        self._bind_text(self.story_notes, settings_controls.project_memory)
        self._bind_text(self.auto_memory, settings_controls.auto_story_memory)
        self._bind_check(self.auto_enabled, settings_controls.auto_story_memory_enabled)
        self.clear_memory.clicked.connect(settings_controls.clear_auto_story_memory.click)
        self.glossary.textChanged.connect(self._validate_glossary)
        settings_controls.project_glossary.textChanged.connect(self._validate_glossary)
        self._validate_glossary()

    @staticmethod
    def _bind_text(sidebar: QtWidgets.QPlainTextEdit, settings: QtWidgets.QPlainTextEdit):
        def update(target, source, *, block_signals):
            value = source.toPlainText()
            if target.toPlainText() != value:
                if block_signals:
                    with QtCore.QSignalBlocker(target):
                        target.setPlainText(value)
                else:
                    target.setPlainText(value)

        update(sidebar, settings, block_signals=True)
        sidebar.textChanged.connect(lambda: update(settings, sidebar, block_signals=False))
        settings.textChanged.connect(lambda: update(sidebar, settings, block_signals=True))

    @staticmethod
    def _bind_check(sidebar: QtWidgets.QCheckBox, settings: QtWidgets.QCheckBox):
        sidebar.setChecked(settings.isChecked())

        def update(target, checked):
            if target.isChecked() != checked:
                with QtCore.QSignalBlocker(target):
                    target.setChecked(checked)

        sidebar.toggled.connect(lambda checked: settings.setChecked(checked))
        settings.toggled.connect(lambda checked: update(sidebar, checked))

    def set_auto_memory(self, memory: str):
        if self.auto_memory.toPlainText() != memory:
            with QtCore.QSignalBlocker(self.auto_memory):
                self.auto_memory.setPlainText(memory)

    def _validate_glossary(self):
        try:
            parse_glossary(self.glossary.toPlainText())
        except ValueError as exc:
            self.glossary_status.setText(str(exc))
            self.glossary_status.setStyleSheet("color: #e67575")
        else:
            self.glossary_status.clear()
