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
            binding = current_shortcuts.get(shortcut_id, "")
            if shortcut_id == "zoom_in" and binding == "Ctrl++":
                shortcut.setKeys([QtGui.QKeySequence("Ctrl++"), QtGui.QKeySequence("Ctrl+=")])
            else:
                shortcut.setKey(QtGui.QKeySequence(binding))
        controls = {
            "save_project": getattr(self.main, "save_project_button", None),
            "delete_selected_box": getattr(self.main, "delete_button", None),
            "restore_text_blocks": getattr(self.main, "draw_blklist_blks", None),
        }
        zoom_control = getattr(self.main.image_viewer, "zoom_control", None)
        if zoom_control is not None:
            controls.update(zoom_in=zoom_control.plus, zoom_out=zoom_control.minus)
        undo_tools = getattr(self.main, "undo_tool_group", None)
        if undo_tools is not None:
            undo_buttons = undo_tools.get_button_group().buttons()
            controls.update(undo=undo_buttons[0], redo=undo_buttons[1])
        for definition in get_shortcut_definitions():
            control = controls.get(definition.id)
            if control is None:
                continue
            title = QtCore.QCoreApplication.translate("ShortcutDefinitions", definition.label)
            detail = QtCore.QCoreApplication.translate("ShortcutDefinitions", definition.description)
            key = QtGui.QKeySequence(current_shortcuts[definition.id]).toString(QtGui.QKeySequence.NativeText)
            control.setToolTip(f"{title} ({key})\n{detail}" if key else f"{title}\n{detail}")
            control.setAccessibleName(title)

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
            "zoom_in": lambda: self._zoom(True),
            "zoom_out": lambda: self._zoom(False),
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

    def _zoom(self, increase: bool):
        if not self._workspace_is_active() or self._is_text_input_focused():
            return
        if increase:
            self.main.image_viewer.zoom_in()
        else:
            self.main.image_viewer.zoom_out()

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
