from PySide6 import QtWidgets

from modules.translation.correction_rules import validate_suggestion


class TranslationRuleDialog(QtWidgets.QDialog):
    def __init__(self, source, before, after, suggestion, existing_glossary, parent=None):
        super().__init__(parent)
        self.setWindowTitle(self.tr("Remember correction for this story"))
        self.resize(600, 520)
        self.existing_glossary = existing_glossary
        layout = QtWidgets.QVBoxLayout(self)
        example = QtWidgets.QPlainTextEdit()
        example.setReadOnly(True)
        example.setPlainText(self.tr("Source:\n{source}\n\nPrevious translation:\n{before}\n\nYour correction:\n{after}")
                             .format(source=source, before=before, after=after))
        layout.addWidget(example, 1)
        hint = QtWidgets.QLabel(self.tr(
            "Check who is speaking to whom and when this applies. Keep unknown details uncertain. "
            "Only the reviewed guideline is saved; translations and general preferences stay as they are."))
        hint.setWordWrap(True)
        layout.addWidget(hint)
        self.destination = QtWidgets.QComboBox()
        self.destination.addItem(self.tr("Story notes"), "note")
        self.destination.addItem(self.tr("Glossary"), "glossary")
        self.destination.setCurrentIndex(self.destination.findData(suggestion[0]))
        layout.addWidget(self.destination)
        self.draft = QtWidgets.QPlainTextEdit()
        self.draft.setPlainText(suggestion[1])
        layout.addWidget(self.draft, 1)
        self.status = QtWidgets.QLabel()
        self.status.setWordWrap(True)
        layout.addWidget(self.status)
        buttons = QtWidgets.QDialogButtonBox(QtWidgets.QDialogButtonBox.Save | QtWidgets.QDialogButtonBox.Cancel)
        buttons.accepted.connect(self.accept)
        buttons.rejected.connect(self.reject)
        layout.addWidget(buttons)

    def accept(self):
        from modules.translation.project_context import parse_glossary
        try:
            kind, text = validate_suggestion(self.destination.currentData(), self.draft.toPlainText())
            if kind == "glossary":
                parse_glossary(self.existing_glossary + "\n" + text)
        except ValueError as exc:
            self.status.setText(self.tr(str(exc)))
            return
        self.suggestion = kind, text
        super().accept()
