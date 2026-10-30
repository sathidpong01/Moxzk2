from PySide6.QtGui import QUndoCommand
from copy import deepcopy
from modules.utils.document_state import capture_page_target, page_target_is_current


class RetranslateBlocksCommand(QUndoCommand):
    """Restore translations replaced by an explicit retranslation action."""

    def __init__(self, main, changes):
        super().__init__(main.tr("Retranslate"))
        self.main = main
        self.changes = changes
        paths = getattr(main, "image_files", [])
        index = getattr(main, "curr_img_idx", -1)
        self.path = paths[index] if 0 <= index < len(paths) else None
        self._first_redo = True

    def _apply(self, use_new: bool) -> None:
        state = self.main.image_states.get(self.path, {}) if self.path else {}
        saved_blocks = state.get("blk_list", [])
        old_translations = [block.translation for block in saved_blocks]
        current = self.path is None or (
            0 <= self.main.curr_img_idx < len(self.main.image_files)
            and self.main.image_files[self.main.curr_img_idx] == self.path)
        for block, old_translation, new_translation in self.changes:
            translation = new_translation if use_new else old_translation
            object_id = getattr(block, "object_id", "")
            block.translation = translation
            if object_id:
                for candidate in saved_blocks + (self.main.blk_list if current else []):
                    if getattr(candidate, "object_id", "") == object_id:
                        candidate.translation = translation
        if saved_blocks:
            self.main.manual_workflow_ctrl._update_saved_translation_layout(state, saved_blocks, old_translations)
        if current:
            self.main.manual_workflow_ctrl.update_translated_text_items(len(self.changes) == 1, restoring=True)
        self.main.mark_project_dirty()

    def redo(self):
        if self._first_redo:
            self._first_redo = False
            return
        self._apply(True)

    def undo(self):
        self._apply(False)


class RetranslatePageCommand(QUndoCommand):
    """Restore only the translated blocks and text layouts of one completed page."""
    def __init__(self, main, path, before, after):
        super().__init__(main.tr("Retranslate"))
        self.main = main
        self.path = path
        self.before = before
        self.after = after
        self.target = capture_page_target(main, path)
        self._first_redo = True

    @staticmethod
    def snapshot(state):
        return deepcopy((state.get("blk_list", []),
                         state.get("viewer_state", {}).get("text_items_state", []),
                         state.get("viewer_state", {}).get("rectangles", [])))

    def _apply(self, snapshot):
        main = self.main
        state = main.image_states.get(self.path)
        if state is None or not page_target_is_current(main, self.target):
            return
        page_index = main.image_files.index(self.path)
        blocks, items, rectangles = deepcopy(snapshot)
        state["blk_list"] = blocks
        state.setdefault("viewer_state", {})["text_items_state"] = items
        state["viewer_state"]["rectangles"] = rectangles
        if main.curr_img_idx == page_index:
            main.manual_workflow_ctrl._set_current_blocks_from_page_state(blocks)
            main.image_ctrl.on_render_state_ready(self.path)
            if not items:
                main.image_viewer.clear_text_items()
                main.text_ctrl.clear_text_edits()
            state["viewer_state"]["rectangles"] = rectangles
            main.image_viewer.load_state({"rectangles": rectangles})
        main.mark_project_dirty()

    def redo(self):
        if self._first_redo:
            self._first_redo = False
        else:
            self._apply(self.after)

    def undo(self):
        self._apply(self.before)


class RestoreTextItemCommand(QUndoCommand):
    """Restore a missing text layer while retaining its existing OCR block."""

    def __init__(self, main, path, props):
        super().__init__(main.tr("Create missing translation box"))
        self.main, self.path, self.props = main, path, props
        self.target = capture_page_target(main, path)

    def _apply(self, restore):
        main = self.main
        state = main.image_states.get(self.path)
        if state is None or not page_target_is_current(main, self.target):
            return
        page = main.image_files.index(self.path)
        items = state.setdefault("viewer_state", {}).setdefault("text_items_state", [])
        items[:] = [data for data in items if data.get("object_id") != self.props.object_id]
        if restore:
            items.append(self.props.to_dict())
        if main.curr_img_idx == page:
            viewer = main.image_viewer
            item = next((item for item in viewer.text_items if item.object_id == self.props.object_id), None)
            if restore and item is None:
                viewer.add_text_item(self.props)
            elif not restore and item is not None:
                if main.curr_tblock_item is item:
                    main.text_ctrl.clear_text_edits()
                viewer._scene.removeItem(item)
                viewer.text_items.remove(item)
        main.mark_project_dirty()

    def redo(self):
        self._apply(True)

    def undo(self):
        self._apply(False)
