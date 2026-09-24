from __future__ import annotations

from typing import TYPE_CHECKING

from PySide6 import QtCore, QtGui, QtWidgets
from PySide6.QtCore import QSettings

from app.shortcuts import get_default_shortcuts, get_shortcut_definitions

if TYPE_CHECKING:
    from controller import Moxzk


class ShortcutController(QtCore.QObject):
    SETTINGS_GROUP = "shortcuts"

    def __init__(self, main: "Moxzk"):
        super().__init__(main)
        self.main = main
        self._shortcuts: dict[str, QtGui.QShortcut] = {}
        self._register_shortcuts()
        QtWidgets.QApplication.instance().installEventFilter(self)

    def eventFilter(self, watched: QtCore.QObject, event: QtCore.QEvent) -> bool:
        viewer = self.main.image_viewer
        if event.type() == QtCore.QEvent.Type.WindowDeactivate and watched is self.main:
            viewer.end_temporary_pan()
            return False

        if event.type() not in (QtCore.QEvent.Type.KeyPress, QtCore.QEvent.Type.KeyRelease):
            return False
        if event.key() != QtCore.Qt.Key.Key_Space:
            return False
        if event.type() == QtCore.QEvent.Type.KeyRelease:
            if not viewer._space_pan_active:
                return False
            if not event.isAutoRepeat():
                viewer.end_temporary_pan()
            return True

        focus_widget = QtWidgets.QApplication.focusWidget()
        focus_item = viewer._scene.focusItem()
        if (
            not self._workspace_is_active()
            or not viewer.hasPhoto()
            or focus_widget is None
            or focus_widget.window() is not self.main
            or self._is_text_input_focused()
            or (getattr(focus_item, "editing_mode", False))
        ):
            return False
        viewer.begin_temporary_pan()
        return True

    def _register_shortcuts(self) -> None:
        for definition in get_shortcut_definitions():
            shortcut = QtGui.QShortcut(self.main)
            shortcut.setContext(QtCore.Qt.ShortcutContext.WindowShortcut)
            shortcut.activated.connect(
                lambda shortcut_id=definition.id: self._activate_shortcut(shortcut_id)
            )
            self._shortcuts[definition.id] = shortcut

        self.apply_shortcuts()

    def apply_shortcuts(self) -> None:
        current_shortcuts = self.get_current_shortcuts()
        for shortcut_id, shortcut in self._shortcuts.items():
            shortcut.setKey(QtGui.QKeySequence(current_shortcuts.get(shortcut_id, "")))

    def get_current_shortcuts(self) -> dict[str, str]:
        shortcuts = get_default_shortcuts()
        settings = QSettings("Moxzk", "Moxzk")
        settings.beginGroup(self.SETTINGS_GROUP)
        for definition in get_shortcut_definitions():
            shortcuts[definition.id] = settings.value(
                definition.id,
                shortcuts[definition.id],
                type=str,
            )
        settings.endGroup()
        return shortcuts

    def _activate_shortcut(self, shortcut_id: str) -> None:
        handlers = {
            "save_project": self._save_project,
            "save_current_image": self._save_current_image,
            "undo": self._undo,
            "redo": self._redo,
            "delete_selected_box": self._delete_selected_box,
            "restore_text_blocks": self._restore_text_blocks,
            "toggle_brush_strokes": self._toggle_brush_strokes,
        }
        handler = handlers.get(shortcut_id)
        if handler is not None:
            handler()

    def _workspace_is_active(self) -> bool:
        try:
            return self.main._center_stack.currentWidget() is self.main.main_content_widget
        except Exception:
            return False

    def _is_text_input_focused(self) -> bool:
        focus_widget = QtWidgets.QApplication.focusWidget()
        editable_types = (
            QtWidgets.QLineEdit,
            QtWidgets.QTextEdit,
            QtWidgets.QPlainTextEdit,
            QtWidgets.QAbstractSpinBox,
            QtWidgets.QKeySequenceEdit,
        )
        return isinstance(focus_widget, editable_types)

    def _undo(self) -> None:
        if not self._workspace_is_active() or self._is_text_input_focused():
            return
        stack = self.main.undo_group.activeStack()
        if stack is not None and stack.canUndo():
            self.main.undo_group.undo()

    def _save_project(self) -> None:
        if not self._workspace_is_active():
            return
        self.main.project_ctrl.thread_save_project()

    def _save_current_image(self) -> None:
        if not self._workspace_is_active():
            return
        self.main.save_browser.click()

    def _redo(self) -> None:
        if not self._workspace_is_active() or self._is_text_input_focused():
            return
        stack = self.main.undo_group.activeStack()
        if stack is not None and stack.canRedo():
            self.main.undo_group.redo()

    def _delete_selected_box(self) -> None:
        if not self._workspace_is_active() or self._is_text_input_focused():
            return
        self.main.delete_selected_box()

    def _restore_text_blocks(self) -> None:
        if not self._workspace_is_active() or self._is_text_input_focused():
            return
        self.main.restore_text_blocks()

    def _toggle_brush_strokes(self) -> None:
        if not self._workspace_is_active() or self._is_text_input_focused():
            return
        self.main.brush_button.click()
