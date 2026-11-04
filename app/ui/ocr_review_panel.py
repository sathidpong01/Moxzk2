"""Review Ollama OCR suggestions before changing page text."""

from PySide6 import QtCore, QtGui, QtWidgets
from modules.ocr.ollama_review import MissingText, same_ocr_text
from app.ui.compact_controls import ExpandedTextDialog


class ReviewRowDelegate(QtWidgets.QStyledItemDelegate):
    def initStyleOption(self, option, index):
        super().initStyleOption(option, index)
        current = index.siblingAtColumn(1).data() or ""
        candidate = index.siblingAtColumn(2).data() or ""
        key = index.data(QtCore.Qt.UserRole)
        status = self.tr("Missing") if key is not None and key < 0 else (
            self.tr("No reading") if not index.data(QtCore.Qt.UserRole + 1) else
            self.tr("Matches") if same_ocr_text(current, candidate) else self.tr("Review"))
        option.text = f"{index.data()} · {status}\n{candidate.replace(chr(10), ' ')}"
        option.features |= QtWidgets.QStyleOptionViewItem.WrapText

    def sizeHint(self, option, index):
        return QtCore.QSize(160, option.fontMetrics.height() * 2 + 12)

    def paint(self, painter, option, index):
        option = QtWidgets.QStyleOptionViewItem(option)
        self.initStyleOption(option, index)
        title, preview = option.text.split("\n", 1)
        option.text = ""
        style = option.widget.style() if option.widget else QtWidgets.QApplication.style()
        style.drawControl(QtWidgets.QStyle.CE_ItemViewItem, option, painter, option.widget)
        painter.save()
        painter.setFont(option.font)
        selected = bool(option.state & QtWidgets.QStyle.State_Selected)
        painter.setPen(option.palette.color(QtGui.QPalette.HighlightedText if selected else QtGui.QPalette.Text))
        rect = option.rect.adjusted(6, 4, -6, -4)
        rect.setHeight(option.fontMetrics.height())
        for text in (title, preview):
            painter.drawText(rect, QtCore.Qt.AlignLeft | QtCore.Qt.AlignVCenter,
                             option.fontMetrics.elidedText(text, QtCore.Qt.ElideRight, rect.width()))
            rect.translate(0, option.fontMetrics.height() + 2)
        painter.restore()


class OCRReviewPanel(QtWidgets.QWidget):
    read_page_requested = QtCore.Signal()
    read_selected_requested = QtCore.Signal()
    accept_selected_requested = QtCore.Signal()
    accept_all_requested = QtCore.Signal()
    retranslate_requested = QtCore.Signal()
    add_missing_requested = QtCore.Signal(str)
    restore_selected_requested = QtCore.Signal()
    result_selected = QtCore.Signal(object)

    def __init__(self, parent=None):
        super().__init__(parent)
        layout = QtWidgets.QVBoxLayout(self)
        self.read_page_button = QtWidgets.QPushButton(self.tr("Read this page with Ollama"))
        self.read_selected_button = QtWidgets.QPushButton(self.tr("Check selected text"))
        self.read_page_button.setText(self.tr("Read page"))
        self.read_page_button.setToolTip(self.tr("Read the current page with Ollama; review suggestions before accepting."))
        self.read_selected_button.setText(self.tr("Check selection"))
        self.read_selected_button.setToolTip(self.tr("Read the selected text region from the original image with Ollama."))
        read_row = QtWidgets.QHBoxLayout()
        read_row.addWidget(self.read_page_button)
        read_row.addWidget(self.read_selected_button)
        layout.addLayout(read_row)
        self.provider = QtWidgets.QLabel(self.tr("OCR uses Ollama. Translation uses the selected translation provider."))
        self.provider.setWordWrap(True)
        layout.addWidget(self.provider)
        self.status = QtWidgets.QLabel(self.tr("Run a review when this page's OCR looks wrong."))
        self.status.setWordWrap(True)
        layout.addWidget(self.status)
        self.legend = QtWidgets.QWidget()
        legend_layout = QtWidgets.QHBoxLayout(self.legend)
        legend_layout.setContentsMargins(0, 0, 0, 0)
        legend_layout.setSpacing(12)
        for color, text in (("#f6c344", self.tr("Different OCR")),
                            ("#41b9ff", self.tr("Located missing text")),
                            ("#ff5d8f", self.tr("Selected"))):
            entry = QtWidgets.QHBoxLayout()
            entry.setSpacing(5)
            sample = QtWidgets.QFrame()
            sample.setFixedSize(12, 12)
            sample.setStyleSheet(f"background: transparent; border: 2px solid {color}; border-radius: 3px;")
            label = QtWidgets.QLabel(text)
            label.setWordWrap(True)
            entry.addWidget(sample)
            entry.addWidget(label, 1)
            legend_layout.addLayout(entry, 1)
        self.legend.setParent(self)
        self.legend.hide()
        self.location_hint = QtWidgets.QLabel(self.tr("Click a row to locate it on the image."))
        self.location_hint.setWordWrap(True)
        self.location_hint.setToolTip(self.tr("Different OCR: yellow. Located missing text: blue. Selection: pink."))
        layout.addWidget(self.location_hint)
        self.results = QtWidgets.QTreeWidget()
        self.results.setHeaderLabels([self.tr("Block"), self.tr("Current OCR"), self.tr("Ollama read")])
        self.results.setRootIsDecorated(False)
        self.results.setAccessibleName(self.tr("OCR review results"))
        self.results.setAlternatingRowColors(True)
        self.results.header().setStretchLastSection(True)
        self.results.setHeaderHidden(True)
        self.results.setColumnHidden(1, True)
        self.results.setColumnHidden(2, True)
        self.results.header().setSectionResizeMode(0, QtWidgets.QHeaderView.Stretch)
        self.results.setItemDelegateForColumn(0, ReviewRowDelegate(self.results))
        self.results.setHorizontalScrollBarPolicy(QtCore.Qt.ScrollBarAlwaysOff)
        self.results.setMinimumHeight(90)
        self.results.setMaximumHeight(190)
        layout.addWidget(self.results, 1)
        self.comparison = QtWidgets.QWidget()
        details = QtWidgets.QVBoxLayout(self.comparison)
        details.setContentsMargins(0, 0, 0, 0)
        self.current_detail = QtWidgets.QPlainTextEdit()
        self.candidate_detail = QtWidgets.QPlainTextEdit()
        for title, editor in ((self.tr("Current OCR"), self.current_detail),
                              (self.tr("Ollama read"), self.candidate_detail)):
            editor.setReadOnly(True)
            editor.setAccessibleName(title)
            editor.setMinimumWidth(0)
            editor.setFixedHeight(65)
            details.addWidget(QtWidgets.QLabel(title))
            details.addWidget(editor)
        self.expand_comparison = QtWidgets.QToolButton()
        self.expand_comparison.setText(self.tr("Expand comparison…"))
        self.expand_comparison.setToolTip(self.tr("Read the full comparison in a larger window. This does not accept the suggestion."))
        self.expand_comparison.clicked.connect(self._expand_comparison)
        details.addWidget(self.expand_comparison)
        layout.addWidget(self.comparison)
        self.comparison.hide()
        actions = QtWidgets.QHBoxLayout()
        self.accept_selected_button = QtWidgets.QPushButton(self.tr("Accept selected"))
        self.accept_all_button = QtWidgets.QPushButton(self.tr("Accept all differences"))
        actions.addWidget(self.accept_selected_button)
        self.accept_all_button.setParent(self)
        self.accept_all_button.hide()
        more = QtWidgets.QToolButton()
        more.setText("…")
        more.setToolTip(self.tr("Accept differences in the current page"))
        menu = QtWidgets.QMenu(more)
        action = QtWidgets.QWidgetAction(menu)
        action.setDefaultWidget(self.accept_all_button)
        self.accept_all_button.show()
        menu.addAction(action)
        self.accept_all_button.clicked.connect(menu.close)
        more.setMenu(menu)
        more.setPopupMode(QtWidgets.QToolButton.InstantPopup)
        actions.addWidget(more)
        layout.addLayout(actions)
        self.add_missing_button = QtWidgets.QPushButton(self.tr("Add missing text"))
        self.add_missing_button.setEnabled(False)
        self.add_missing_button.hide()
        layout.addWidget(self.add_missing_button)
        self.retranslate_button = QtWidgets.QPushButton(self.tr("Translate corrected text"))
        self.retranslate_button.setToolTip(self.tr("Translate pending source in the current page with the selected translation provider."))
        layout.addWidget(self.retranslate_button)

        self.read_page_button.clicked.connect(self.read_page_requested)
        self.read_selected_button.clicked.connect(self.read_selected_requested)
        self.accept_selected_button.clicked.connect(self.accept_selected_requested)
        self.accept_all_button.clicked.connect(self.accept_all_requested)
        self.add_missing_button.clicked.connect(self._add_missing_selected)
        self.retranslate_button.clicked.connect(self.retranslate_requested)
        self.results.currentItemChanged.connect(self._selected)
        self.results.itemDoubleClicked.connect(self._double_clicked)

    def _sync_detail(self):
        item = self.results.currentItem()
        self.current_detail.setPlainText(item.text(1) if item is not None else "")
        self.candidate_detail.setPlainText(item.text(2) if item is not None else "")
        self.expand_comparison.setEnabled(item is not None)
        self.comparison.setVisible(item is not None)

    def _expand_comparison(self):
        item = self.results.currentItem()
        if item is None:
            return
        source = QtWidgets.QPlainTextEdit()
        source.setPlainText(self.tr("Current OCR") + "\n" + item.text(1) + "\n\n" +
                            self.tr("Ollama read") + "\n" + item.text(2))
        dialog = ExpandedTextDialog(source, self.tr("OCR comparison — snapshot"), self.window(), read_only=True)
        source.setParent(dialog)
        source.hide()
        dialog.exec()
        dialog.deleteLater()

    def set_busy(self, busy: bool):
        self.read_page_button.setEnabled(not busy)
        self.read_selected_button.setEnabled(not busy)
        self.status.setText(self.tr("Ollama is reading the image…") if busy else self.status.text())

    def show_review(self, rows: list[tuple[int, str, str | None]], unmatched: list[MissingText]):
        self.results.clear()
        self.location_hint.setText(self.tr("Click a row to locate it on the image."))
        self.add_missing_button.setEnabled(False)
        differences = 0
        for index, old, candidate in rows:
            displayed = candidate if candidate else self.tr("No reading returned")
            item = QtWidgets.QTreeWidgetItem([str(index + 1), old, displayed])
            item.setData(0, QtCore.Qt.ItemDataRole.UserRole, index)
            item.setData(0, QtCore.Qt.UserRole + 1, bool(candidate))
            item.setToolTip(1, old)
            item.setToolTip(2, displayed)
            self.results.addTopLevelItem(item)
            if candidate and not same_ocr_text(candidate, old):
                differences += 1
                item.setForeground(0, QtGui.QColor("#f6c344"))
                item.setToolTip(0, self.tr("Different OCR reading. Click to locate it on the image."))
        for number, missing in enumerate(unmatched, 1):
            located = missing.box_xyxy is not None
            item = QtWidgets.QTreeWidgetItem([f"M{number} " + self.tr("Missing" if located else "Unlocated suggestion"), "", missing.text])
            item.setData(0, QtCore.Qt.ItemDataRole.UserRole, -number)
            item.setForeground(0, QtGui.QColor("#41b9ff" if located else "#aaaaaa"))
            item.setToolTip(0, self.tr("Detected text region. Review before accepting.") if missing.box_xyxy is not None
                            else self.tr("No position found. Locate this text on the original image."))
            item.setToolTip(2, self.tr("Double-click to create a text object; place it on the image."))
            self.results.addTopLevelItem(item)
        self.status.setText(
            self.tr("{count} differences, {missing} possible missing texts. Review before accepting.").format(
                count=differences, missing=len(unmatched)
            )
        )
        self._sync_detail()

    def selected_index(self) -> int | None:
        item = self.results.currentItem()
        if item is None:
            return None
        return int(item.data(0, QtCore.Qt.ItemDataRole.UserRole))

    def update_current_texts(self, rows):
        for row in range(self.results.topLevelItemCount()):
            item = self.results.topLevelItem(row)
            values = rows.get(item.data(0, QtCore.Qt.ItemDataRole.UserRole))
            if values is None:
                continue
            current, original, candidate = values
            item.setText(1, current)
            item.setToolTip(1, self.tr("OCR when reviewed: {text}").format(text=original))
            different = bool(candidate and not same_ocr_text(candidate, current))
            item.setForeground(0, QtGui.QBrush(QtGui.QColor("#f6c344")) if different else QtGui.QBrush())
            item.setToolTip(0, self.tr("Different OCR reading. Click to locate it on the image.") if different
                            else self.tr("The current text already matches the Ollama reading.") if candidate else "")
        self._sync_detail()

    def _selected(self, item, _old):
        self._sync_detail()
        self.add_missing_button.setText(self.tr("Add missing text"))
        self.add_missing_button.setEnabled(
            item is not None and item.data(0, QtCore.Qt.ItemDataRole.UserRole) < 0
        )
        self.add_missing_button.setVisible(
            item is not None and item.data(0, QtCore.Qt.ItemDataRole.UserRole) < 0)
        self.result_selected.emit(self.selected_index())

    def _double_clicked(self, item, _column):
        if item.data(0, QtCore.Qt.ItemDataRole.UserRole) < 0:
            self.add_missing_requested.emit(item.text(2))

    def _add_missing_selected(self):
        item = self.results.currentItem()
        if item is not None and item.data(0, QtCore.Qt.ItemDataRole.UserRole) < 0:
            self.add_missing_requested.emit(item.text(2))
        elif item is not None:
            self.restore_selected_requested.emit()
