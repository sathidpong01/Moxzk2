from PySide6.QtGui import QUndoCommand
from .base import RectCommandBase


class TextGeometryCommand(QUndoCommand):
    def __init__(self, main, old_state, new_state):
        super().__init__("Move or resize text")
        self.main = main
        self.before = old_state
        self.after = new_state

    def _apply(self, state, *, mark_dirty=True):
        item = next((item for item in self.main.image_viewer.text_items
                     if getattr(item, "object_id", "") == state.object_id), None)
        if item is None:
            return
        controller = self.main.text_ctrl
        block = controller._find_text_block_for_item(item)
        suspended = controller._suspend_text_command
        controller._suspend_text_command = True
        try:
            x1, y1, x2, y2 = state.rect
            item.font_size = state.font_size
            item.layout_target_size = state.layout_target_size
            item.set_text(state.html, x2 - x1)
            if item.layout:
                item.layout.set_max_size(x2 - x1, y2 - y1)
            item.setPos(x1, y1)
            item.setRotation(state.rotation)
            item.setTransformOriginPoint(state.transform_origin)
            if block is not None:
                block.angle = state.rotation
                block.tr_origin_point = (state.transform_origin.x(), state.transform_origin.y())
        finally:
            controller._suspend_text_command = suspended
        controller._last_item_text[item] = item.toPlainText()
        controller._last_item_html[item] = item.toHtml()
        if self.main.curr_tblock_item is item:
            controller.set_values_for_blk_item(item)
        if mark_dirty:
            self.main.mark_project_dirty()

    def redo(self):
        self._apply(self.after)

    def undo(self):
        self._apply(self.before)


class TextFormatCommand(QUndoCommand, RectCommandBase):
    def __init__(self, viewer, item):
        super().__init__("Format text")
        self.viewer = viewer
        self.object_id = item.object_id
        self.old_item_prp = self.save_txt_item_properties(item)
        self.new_item_prp = None

    def _get_item(self):
        return next((item for item in self.viewer.text_items if item.object_id == self.object_id), None)

    def finalize_new_state(self):
        item = self._get_item()
        if item is not None:
            self.new_item_prp = self.save_txt_item_properties(item)

    def _apply(self, props):
        item = self._get_item()
        if item is None or props is None:
            return
        for name in ("font_family", "font_size", "text_color", "alignment", "line_spacing",
                     "emotion", "font_manual", "outline_color", "outline_width", "outline",
                     "bold", "italic", "underline"):
            setattr(item, name, getattr(props, name))
        cursor = item.textCursor()
        cursor.clearSelection()
        item.setTextCursor(cursor)
        item.set_text(props.text, props.width)
        item.layout_target_size = props.layout_target_size
        item.outline = props.outline
        item.selection_outlines = props.selection_outlines.copy()
        if item.layout:
            item.layout.set_max_size(props.width, props.height)
        item.set_layout_overflow(props.layout_overflow)
        item.refresh_layout_overflow()
        item.update()

    def redo(self):
        self._apply(self.new_item_prp)

    def undo(self):
        self._apply(self.old_item_prp)

class TextRotationCommand(QUndoCommand):
    def __init__(self, viewer, item, angle, blk=None):
        super().__init__("Rotate text")
        self.viewer = viewer
        self.item = item
        self.object_id = getattr(item, "object_id", "")
        self.blk = blk
        self.old_angle = item.rotation()
        self.new_angle = angle
        self.old_origin = item.transformOriginPoint()
        self.new_origin = item.boundingRect().center()
        self.old_block_angle = blk.angle if blk is not None else None
        self.old_block_origin = blk.tr_origin_point if blk is not None else None

    def _apply(self, angle, origin, block_angle, block_origin):
        item = next((candidate for candidate in self.viewer.text_items
                     if candidate is self.item or
                     (self.object_id and getattr(candidate, "object_id", "") == self.object_id)), None)
        if item is not None:
            item.setTransformOriginPoint(origin)
            item.setRotation(angle)
        if self.blk is not None:
            self.blk.angle = block_angle
            self.blk.tr_origin_point = block_origin

    def redo(self):
        self._apply(self.new_angle, self.new_origin, self.new_angle,
                    (self.new_origin.x(), self.new_origin.y()))

    def undo(self):
        self._apply(self.old_angle, self.old_origin, self.old_block_angle, self.old_block_origin)
