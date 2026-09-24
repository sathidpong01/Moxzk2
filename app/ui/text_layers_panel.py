"""Project text objects grouped by image, ordered from front to back."""

from PySide6 import QtCore, QtGui, QtWidgets


class LayerTree(QtWidgets.QTreeWidget):
    order_changed = QtCore.Signal(str, list)

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setHeaderHidden(True)
        self.setDragDropMode(self.DragDropMode.InternalMove)
        self.setDefaultDropAction(QtCore.Qt.DropAction.MoveAction)
        self.setSelectionMode(self.SelectionMode.SingleSelection)

    def dropEvent(self, event):
        source = self.currentItem()
        target = self.itemAt(event.position().toPoint())
        if source is None or source.parent() is None or target is None:
            event.ignore()
            return
        destination = target.parent() or target
        if destination is not source.parent():
            event.ignore()
            return
        page = source.parent()
        super().dropEvent(event)
        order = [page.child(i).data(0, QtCore.Qt.ItemDataRole.UserRole) for i in range(page.childCount())]
        self.order_changed.emit(page.data(0, QtCore.Qt.ItemDataRole.UserRole), order)


class TextLayersPanel(QtWidgets.QWidget):
    add_requested = QtCore.Signal()
    refresh_requested = QtCore.Signal()
    object_activated = QtCore.Signal(str, int)
    order_changed = QtCore.Signal(str, list)

    def __init__(self, parent=None):
        super().__init__(parent)
        layout = QtWidgets.QVBoxLayout(self)
        toolbar = QtWidgets.QHBoxLayout()
        self.add_button = QtWidgets.QPushButton(self.tr("+ Add text"))
        self.add_button.setToolTip(self.tr("Create a text object on the current image"))
        self.add_button.clicked.connect(self.add_requested)
        refresh_button = QtWidgets.QPushButton(self.tr("Refresh"))
        refresh_button.clicked.connect(self.refresh_requested)
        toolbar.addWidget(self.add_button)
        toolbar.addWidget(refresh_button)
        layout.addLayout(toolbar)
        self.hint = QtWidgets.QLabel(self.tr("Drag text within its image to change which text appears on top."))
        self.hint.setWordWrap(True)
        layout.addWidget(self.hint)
        self.tree = LayerTree(self)
        self.tree.order_changed.connect(self.order_changed)
        self.tree.itemActivated.connect(self._activate)
        self.tree.itemClicked.connect(self._activate)
        layout.addWidget(self.tree)

    def set_webtoon_mode(self, enabled):
        self.add_button.setEnabled(not enabled)
        self.tree.setDragEnabled(not enabled)
        self.hint.setText(
            self.tr("Switch to regular page mode to add text or reorder layers.")
            if enabled else self.tr("Drag text within its image to change which text appears on top.")
        )

    def _activate(self, item, *_):
        parent = item.parent()
        if parent is not None:
            self.object_activated.emit(
                parent.data(0, QtCore.Qt.ItemDataRole.UserRole),
                item.data(0, QtCore.Qt.ItemDataRole.UserRole),
            )

    def set_pages(self, pages, states, current_path):
        self.tree.clear()
        for page_number, path in enumerate(pages, 1):
            title = f"{page_number}. {QtCore.QFileInfo(path).fileName()}"
            parent = QtWidgets.QTreeWidgetItem([title])
            parent.setData(0, QtCore.Qt.ItemDataRole.UserRole, path)
            parent.setFlags(parent.flags() & ~QtCore.Qt.ItemFlag.ItemIsDragEnabled)
            self.tree.addTopLevelItem(parent)
            items = (states.get(path) or {}).get("viewer_state", {}).get("text_items_state", [])
            for index, data in enumerate(items):
                label = QtGui.QTextDocument()
                label.setHtml(str(data.get("text") or ""))
                preview = " ".join(label.toPlainText().split()) or self.tr("(empty text)")
                child = QtWidgets.QTreeWidgetItem([preview[:80]])
                child.setData(0, QtCore.Qt.ItemDataRole.UserRole, index)
                child.setToolTip(0, preview)
                child.setFlags(child.flags() & ~QtCore.Qt.ItemFlag.ItemIsDropEnabled)
                parent.addChild(child)
            parent.setExpanded(path == current_path)
