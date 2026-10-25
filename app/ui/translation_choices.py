from threading import Event

from PySide6 import QtCore, QtGui, QtWidgets

from app.thread_worker import GenericWorker
from app.ui.dayu_widgets import dayu_theme
from app.ui.dayu_widgets.clickable_card import ClickCard
from app.ui.dayu_widgets.push_button import MPushButton


class TranslationChoicesDialog(QtWidgets.QDialog):
    def __init__(self, source, current, drafts, parent=None, *, regenerate=None):
        super().__init__(parent)
        self.setObjectName("translationChoices")
        self.setWindowTitle(self.tr("Choose a translation"))
        self.setMinimumWidth(380)
        self.drafts = list(drafts)
        self._regenerate = regenerate
        self._retry_cancel = Event()
        self._worker = None
        self.finished.connect(self._cancel_retry)
        layout = QtWidgets.QVBoxLayout(self)
        layout.setContentsMargins(12, 12, 12, 12)
        layout.setSpacing(8)

        def label(text, role="body"):
            widget = QtWidgets.QLabel(text)
            widget.setProperty("role", role)
            widget.setTextFormat(QtCore.Qt.TextFormat.PlainText)
            widget.setWordWrap(True)
            policy = widget.sizePolicy()
            policy.setHorizontalPolicy(QtWidgets.QSizePolicy.Policy.Ignored)
            widget.setSizePolicy(policy)
            return widget

        scroll = QtWidgets.QScrollArea()
        scroll.setFrameShape(QtWidgets.QFrame.Shape.NoFrame)
        scroll.setWidgetResizable(True)
        scroll.setHorizontalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        content = QtWidgets.QWidget()
        content.setObjectName("choicesContent")
        rows = QtWidgets.QVBoxLayout(content)
        rows.setContentsMargins(0, 0, 4, 0)
        rows.setSpacing(6)
        for heading, text, name in ((self.tr("Source"), source, "sourceReference"),
                                    (self.tr("Current translation"), current, "currentReference")):
            panel = QtWidgets.QFrame()
            panel.setObjectName(name)
            panel_rows = QtWidgets.QHBoxLayout(panel)
            panel_rows.setContentsMargins(10, 8, 10, 8)
            panel_rows.setSpacing(12)
            caption = label(heading, "muted")
            caption.setSizePolicy(QtWidgets.QSizePolicy.Policy.Fixed, QtWidgets.QSizePolicy.Policy.Preferred)
            caption.setFixedWidth(90)
            panel_rows.addWidget(caption, 0, QtCore.Qt.AlignmentFlag.AlignTop)
            text_label = label(text)
            text_label.setTextInteractionFlags(QtCore.Qt.TextInteractionFlag.TextSelectableByMouse)
            panel_rows.addWidget(text_label, 1)
            rows.addWidget(panel)
        rows.addSpacing(4)

        self.choices = QtWidgets.QButtonGroup(self)
        self._cards, self._translations = [], []
        for index, draft in enumerate(drafts):
            card = ClickCard(title="")
            card.setObjectName("translationChoice")
            card.setProperty("chosen", False)
            body = QtWidgets.QWidget()
            body_row = QtWidgets.QHBoxLayout(body)
            body_row.setContentsMargins(10, 8, 10, 8)
            body_row.setSpacing(10)
            radio = QtWidgets.QRadioButton(str(index + 1))
            radio.setAccessibleName(self.tr("Option {number}").format(number=index + 1) + ": " + draft.translation)
            radio.setShortcut(str(index + 1))
            radio.setFocusPolicy(QtCore.Qt.FocusPolicy.StrongFocus)
            radio.setFixedWidth(22)
            self.choices.addButton(radio, index)
            card.setFocusProxy(radio)
            card.clicked.connect(radio.click)
            body_row.addWidget(radio, 0, QtCore.Qt.AlignmentFlag.AlignTop)
            text = label(draft.translation, "translation")
            body_row.addWidget(text, 1)
            card.set_widget(body)
            radio.toggled.connect(lambda checked, frame=card: self._select_card(frame, checked))
            self._cards.append(card)
            self._translations.append(text)
            rows.addWidget(card)
        rows.addStretch()
        scroll.setWidget(content)
        layout.addWidget(scroll, 1)

        self.status = label("", "muted")
        self.status.hide()
        layout.addWidget(self.status)
        buttons = QtWidgets.QDialogButtonBox()
        self.retry_button = MPushButton(self.tr("Translate again"))
        self.retry_button.setAutoDefault(False)
        self.retry_button.setEnabled(regenerate is not None)
        self.retry_button.clicked.connect(self._start_retry)
        self.apply_button = MPushButton(self.tr("Use translation")).primary()
        self.apply_button.setDefault(True)
        buttons.addButton(self.apply_button, QtWidgets.QDialogButtonBox.ButtonRole.AcceptRole)
        buttons.addButton(MPushButton(self.tr("Cancel")), QtWidgets.QDialogButtonBox.ButtonRole.RejectRole)
        self.apply_button.setEnabled(False)
        self.choices.buttonToggled.connect(self._selection_changed)
        buttons.accepted.connect(self.accept)
        buttons.rejected.connect(self.reject)
        footer = QtWidgets.QHBoxLayout()
        footer.addWidget(self.retry_button)
        footer.addStretch()
        footer.addWidget(buttons)
        layout.addLayout(footer)

        dayu_theme.apply(self)
        accent = QtGui.QColor(dayu_theme.primary_color)
        tint = f"rgba({accent.red()}, {accent.green()}, {accent.blue()}, 24)"
        self.setStyleSheet(self.styleSheet() + f"""
            QDialog#translationChoices {{ background: {dayu_theme.background_color}; }}
            QDialog#translationChoices QLabel {{
                background: transparent; border: none; color: {dayu_theme.primary_text_color}; font-size: 14px;
            }}
            QDialog#translationChoices QLabel[role="muted"] {{ color: {dayu_theme.secondary_text_color}; font-size: 12px; }}
            QDialog#translationChoices QLabel[role="translation"] {{ font-size: 15px; }}
            QFrame#sourceReference, QFrame#currentReference {{
                background: {dayu_theme.background_in_color}; border: 1px solid {dayu_theme.border_color}; border-radius: 6px;
            }}
            QFrame#currentReference {{ border-left: 3px solid {dayu_theme.primary_color}; }}
            ClickCard#translationChoice {{
                background: {dayu_theme.background_in_color}; border: 1px solid {dayu_theme.border_color}; border-radius: 6px;
            }}
            ClickCard#translationChoice:hover {{ border-color: {dayu_theme.primary_color}; }}
            ClickCard#translationChoice[chosen="true"] {{ background: {tint}; border-color: {dayu_theme.primary_color}; }}
            ClickCard#translationChoice QRadioButton {{
                color: {dayu_theme.secondary_text_color}; font-size: 13px; background: transparent;
            }}
            ClickCard#translationChoice QRadioButton:checked, ClickCard#translationChoice QRadioButton:focus {{
                color: {dayu_theme.primary_color}; font-weight: 600;
            }}
            ClickCard#translationChoice QRadioButton::indicator {{
                image: none; border: none; background: transparent; width: 0; height: 0;
            }}
            QDialog#translationChoices QPushButton {{ font-size: 13px; min-height: 30px; padding: 0 12px; }}
            QWidget#choicesContent, QScrollArea {{ background: transparent; }}
        """)
        screen = self.screen().availableGeometry()
        width = min(500, screen.width() - 40)
        content.ensurePolished()
        height = rows.heightForWidth(width - 40) + 80
        self.resize(width, min(height, int(screen.height() * 0.85)))

    def _selection_changed(self, button, checked):
        self.apply_button.setEnabled(self._worker is None and self.choices.checkedId() >= 0)

    @staticmethod
    def _select_card(card, checked):
        card.setProperty("chosen", checked)
        card.style().unpolish(card)
        card.style().polish(card)
        card.update()

    def _start_retry(self):
        if self._worker is not None or self._regenerate is None:
            return
        previous = [draft.translation for draft in self.drafts]
        self.status.setText(self.tr("Translating again…"))
        self.status.show()
        self.retry_button.setEnabled(False)
        self.apply_button.setEnabled(False)
        for card in self._cards:
            card.setEnabled(False)
        self._worker = GenericWorker(self._regenerate, previous, self._retry_cancel.is_set)
        self._worker.signals.result.connect(self._retry_result)
        self._worker.signals.error.connect(self._retry_error)
        self._worker.signals.finished.connect(self._retry_finished)
        # The main task queue is waiting for this modal dialog to close.
        QtCore.QThreadPool.globalInstance().start(self._worker)

    @QtCore.Slot(object)
    def _retry_result(self, drafts):
        if self._retry_cancel.is_set():
            return
        self.drafts = list(drafts)
        self.choices.setExclusive(False)
        for index, draft in enumerate(drafts):
            radio = self.choices.button(index)
            radio.setChecked(False)
            radio.setAccessibleName(self.tr("Option {number}").format(number=index + 1) + ": " + draft.translation)
            self._translations[index].setText(draft.translation)
        self.choices.setExclusive(True)
        self.status.hide()

    @QtCore.Slot(tuple)
    def _retry_error(self, error):
        if not self._retry_cancel.is_set():
            self.status.setText(self.tr("Could not translate again: {error}").format(error=str(error[1])))
            self.status.show()

    @QtCore.Slot()
    def _retry_finished(self):
        self._worker = None
        if not self._retry_cancel.is_set():
            self.retry_button.setEnabled(True)
            for card in self._cards:
                card.setEnabled(True)
            self._selection_changed(None, False)

    def _cancel_retry(self, result):
        self._retry_cancel.set()
        if self._worker is not None:
            self._worker.cancel()
