"""Text layer ordering and manual text creation for the editor."""

import numpy as np

from PySide6 import QtCore, QtGui, QtWidgets

from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.canvas.text_item import TextBlockItem
from modules.utils.textblock import TextBlock
from modules.utils.document_state import capture_page_target, page_target_is_current


class AddManualTextCommand(QtGui.QUndoCommand):
    def __init__(self, main, block, item):
        super().__init__(main.tr("Add text"))
        self.main = main
        self.block = block.deep_copy()
        self.props = TextItemProperties.from_text_item(item)
        self.path = main.image_files[main.curr_img_idx]
        self.target = capture_page_target(main, self.path)

    def _item(self):
        if not (0 <= self.main.curr_img_idx < len(self.main.image_files)) or self.main.image_files[self.main.curr_img_idx] != self.path:
            return None
        return next((item for item in self.main.image_viewer.text_items
                     if getattr(item, "object_id", None) == self.props.object_id), None)

    def _apply(self, restore):
        if not page_target_is_current(self.main, self.target):
            return
        state = self.main.image_states.setdefault(self.path, {})
        current = (0 <= self.main.curr_img_idx < len(self.main.image_files)
                   and self.main.image_files[self.main.curr_img_idx] == self.path)
        blocks = self.main.blk_list if current else state.setdefault("blk_list", [])
        matching = next((block for block in blocks if block.object_id == self.props.object_id), None)
        if restore and matching is None:
            blocks.append(self.block.deep_copy())
        elif not restore and matching is not None:
            blocks.remove(matching)
        state["blk_list"] = blocks
        items = state.setdefault("viewer_state", {}).setdefault("text_items_state", [])
        items[:] = [data for data in items if data.get("object_id") != self.props.object_id]
        if restore:
            items.append(self.props.to_dict())
        item = self._item()
        if current and restore and item is None:
            self.main.image_viewer.add_text_item(self.props)
        elif current and not restore and item is not None:
            self.main.image_viewer._scene.removeItem(item)
            self.main.image_viewer.text_items.remove(item)
        if current and not restore and self.main.curr_tblock_item is item:
            self.main.text_ctrl.clear_text_edits()
        self.main.mark_project_dirty()

    def redo(self):
        self._apply(True)

    def undo(self):
        self._apply(False)


class ReorderTextLayersCommand(QtGui.QUndoCommand):
    def __init__(self, controller, path, order):
        super().__init__(controller.main.tr("Reorder text layers"))
        self.controller = controller
        self.path = path
        self.after = list(order)
        self.before = [self.after.index(i) for i in range(len(order))]

    def _apply(self, order):
        current = self.controller.main.image_states[self.path]["viewer_state"]["text_items_state"]
        self.controller.apply_order(self.path, [current[i] for i in order])

    def redo(self):
        self._apply(self.after)

    def undo(self):
        self._apply(self.before)


class TextLayersController(QtCore.QObject):
    def __init__(self, main):
        super().__init__(main)
        self.main = main
        panel = main.layers_panel
        panel.refresh_requested.connect(self.refresh)
        panel.object_activated.connect(self.activate)
        panel.order_changed.connect(self.reorder)
        main.inspector_stack.currentChanged.connect(self._on_tab_changed)
        main.page_list.currentItemChanged.connect(lambda *_: QtCore.QTimer.singleShot(0, self, self.refresh_if_visible))
        main.image_viewer.connect_text_item.connect(self._track_item)

    def _track_item(self, item):
        item.text_changed.connect(lambda *_: QtCore.QTimer.singleShot(0, self, self.refresh_if_visible))

    def _on_tab_changed(self, _index):
        self.refresh_if_visible()

    def refresh_if_visible(self):
        if self.main.inspector_stack.currentWidget() is self.main.layers_panel:
            self.refresh()

    def _current_path(self):
        index = self.main.curr_img_idx
        if 0 <= index < len(self.main.image_files):
            return self.main.image_files[index]
        return None

    def refresh(self):
        path = self._current_path()
        if path:
            self.main.image_ctrl.save_current_image_state()
        self.main.layers_panel.set_pages(self.main.image_files, self.main.image_states, path)

    def activate(self, path, index):
        if path not in self.main.image_files:
            return
        page = self.main.image_files.index(path)
        if page != self.main.curr_img_idx:
            self.main.image_ctrl.display_image(page)
            self.main.image_ctrl.set_page_list_current_row(page, emit_signal=False)
        items = [item for item in self.main.image_viewer._scene.items() if isinstance(item, TextBlockItem)]
        if 0 <= index < len(items):
            item = items[index]
            self.main.image_viewer._scene.clearSelection()
            item.setSelected(True)
            self.main.image_viewer.centerOn(item)
            self.main.text_ctrl.on_text_item_selected(item)

    def reorder(self, path, order):
        if path not in self.main.image_files:
            return
        self.refresh()
        state = (self.main.image_states.get(path) or {}).get("viewer_state") or {}
        items = state.get("text_items_state") or []
        if sorted(order) != list(range(len(items))) or order == list(range(len(items))):
            return
        command = ReorderTextLayersCommand(self, path, order)
        stack = self.main.undo_stacks.get(path)
        if stack is not None:
            stack.push(command)
        else:
            command.redo()
            self.main.mark_project_dirty()
        self.refresh_if_visible()

    def apply_order(self, path, ordered):
        state = self.main.image_states[path]["viewer_state"]
        previous_data = list(state.get("text_items_state", []))
        live_by_data = {}
        if path == self._current_path():
            live = [item for item in self.main.image_viewer._scene.items() if isinstance(item, TextBlockItem)]
            live_by_data = {id(data): item for data, item in zip(previous_data, live)}
        for index, data in enumerate(ordered):
            data["z_value"] = float(len(ordered) - index + 1)
        state["text_items_state"] = list(ordered)
        for data in ordered:
            item = live_by_data.get(id(data))
            if item is not None:
                item.setZValue(data["z_value"])
        self.refresh_if_visible()

    def add_text(self, source_text: str | None = None):
        path = self._current_path()
        if path is None:
            return
        if not isinstance(source_text, str):
            source_text = None
        text, accepted = QtWidgets.QInputDialog.getMultiLineText(
            self.main, self.main.tr("Add text"), self.main.tr("Text to place on this image:"), source_text or ""
        )
        if not accepted or not text.strip():
            return
        viewer = self.main.image_viewer
        center = viewer.mapToScene(viewer.viewport().rect().center())
        x, y = max(0, int(center.x() - 120)), max(0, int(center.y() - 40))
        font_size = self.main.font_size_dropdown.value()
        color = QtGui.QColor(self.main.block_font_color_button.property("selected_color") or "#000000")
        props = TextItemProperties(
            text=text, font_family=self.main.font_dropdown.currentFont().family(),
            font_size=font_size, text_color=color, position=(x, y), width=240,
            z_value=max((item.zValue() for item in viewer.text_items), default=1) + 1,
        )
        item = viewer.add_text_item(props)
        block = TextBlock(
            text_bbox=np.array([x, y, x + 240, y + 80]),
            text=text if source_text is not None else "",
            translation=text if source_text is None else "",
            object_id=item.object_id,
        )
        self.main.blk_list.append(block)
        stack = self.main.undo_stacks.get(path)
        if stack is not None:
            stack.push(AddManualTextCommand(self.main, block, item))
        else:
            self.main.mark_project_dirty()
        viewer._scene.clearSelection()
        item.setSelected(True)
        self.main.text_ctrl.on_text_item_selected(item)
        self.refresh_if_visible()
        return block
