"""Review Ollama OCR suggestions before changing page text."""

from PySide6 import QtCore, QtWidgets


class OCRReviewPanel(QtWidgets.QWidget):
    read_page_requested = QtCore.Signal()
    read_selected_requested = QtCore.Signal()
    accept_selected_requested = QtCore.Signal()
    accept_all_requested = QtCore.Signal()
    retranslate_requested = QtCore.Signal()
    add_missing_requested = QtCore.Signal(str)
    result_selected = QtCore.Signal(int)

    def __init__(self, parent=None):
        super().__init__(parent)
        layout = QtWidgets.QVBoxLayout(self)
        self.read_page_button = QtWidgets.QPushButton(self.tr("Read this page with Ollama"))
        self.read_selected_button = QtWidgets.QPushButton(self.tr("Check selected text"))
        layout.addWidget(self.read_page_button)
        layout.addWidget(self.read_selected_button)
        self.status = QtWidgets.QLabel(self.tr("Run a review when this page's OCR looks wrong."))
        self.status.setWordWrap(True)
        layout.addWidget(self.status)
        self.results = QtWidgets.QTreeWidget()
        self.results.setHeaderLabels([self.tr("Block"), self.tr("Current OCR"), self.tr("Ollama read")])
        self.results.setRootIsDecorated(False)
        self.results.setAlternatingRowColors(True)
        self.results.header().setStretchLastSection(True)
        layout.addWidget(self.results, 1)
        actions = QtWidgets.QVBoxLayout()
        self.accept_selected_button = QtWidgets.QPushButton(self.tr("Accept selected"))
        self.accept_all_button = QtWidgets.QPushButton(self.tr("Accept all differences"))
        actions.addWidget(self.accept_selected_button)
        actions.addWidget(self.accept_all_button)
        layout.addLayout(actions)
        self.add_missing_button = QtWidgets.QPushButton(self.tr("Add missing text"))
        self.add_missing_button.setEnabled(False)
        layout.addWidget(self.add_missing_button)
        self.retranslate_button = QtWidgets.QPushButton(self.tr("Translate corrected text"))
        layout.addWidget(self.retranslate_button)

        self.read_page_button.clicked.connect(self.read_page_requested)
        self.read_selected_button.clicked.connect(self.read_selected_requested)
        self.accept_selected_button.clicked.connect(self.accept_selected_requested)
        self.accept_all_button.clicked.connect(self.accept_all_requested)
        self.add_missing_button.clicked.connect(self._add_missing_selected)
        self.retranslate_button.clicked.connect(self.retranslate_requested)
        self.results.currentItemChanged.connect(self._selected)
        self.results.itemDoubleClicked.connect(self._double_clicked)

    def set_busy(self, busy: bool):
        self.read_page_button.setEnabled(not busy)
        self.read_selected_button.setEnabled(not busy)
        self.status.setText(self.tr("Ollama is reading the image…") if busy else self.status.text())

    def show_review(self, rows: list[tuple[int, str, str]], unmatched: list[str]):
        self.results.clear()
        self.add_missing_button.setEnabled(False)
        differences = 0
        for index, old, candidate in rows:
            item = QtWidgets.QTreeWidgetItem([str(index + 1), old, candidate])
            item.setData(0, QtCore.Qt.ItemDataRole.UserRole, index)
            item.setToolTip(1, old)
            item.setToolTip(2, candidate)
            self.results.addTopLevelItem(item)
            if candidate and candidate != old:
                differences += 1
        for text in unmatched:
            item = QtWidgets.QTreeWidgetItem([self.tr("Missing"), "", text])
            item.setData(0, QtCore.Qt.ItemDataRole.UserRole, -1)
            item.setToolTip(2, self.tr("Double-click to create a text object; place it on the image."))
            self.results.addTopLevelItem(item)
        self.status.setText(
            self.tr("{count} differences, {missing} possible missing texts. Review before accepting.").format(
                count=differences, missing=len(unmatched)
            )
        )

    def selected_index(self) -> int | None:
        item = self.results.currentItem()
        if item is None:
            return None
        return int(item.data(0, QtCore.Qt.ItemDataRole.UserRole))

    def _selected(self, item, _old):
        self.add_missing_button.setEnabled(
            item is not None and item.data(0, QtCore.Qt.ItemDataRole.UserRole) == -1
        )
        if item is not None:
            index = self.selected_index()
            if index is not None and index >= 0:
                self.result_selected.emit(index)

    def _double_clicked(self, item, _column):
        if item.data(0, QtCore.Qt.ItemDataRole.UserRole) == -1:
            self.add_missing_requested.emit(item.text(2))

    def _add_missing_selected(self):
        item = self.results.currentItem()
        if item is not None and item.data(0, QtCore.Qt.ItemDataRole.UserRole) == -1:
            self.add_missing_requested.emit(item.text(2))
