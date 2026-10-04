from PySide6.QtGui import QUndoCommand
from .base import RectCommandBase

class TextFormatCommand(QUndoCommand, RectCommandBase):
    def __init__(self, viewer, item):
        super().__init__()
        self.scene = viewer._scene
        self.item = item
        self.old_dict = item.__dict__.copy()
        self.old_item_prp = self.save_txt_item_properties(item)
        self.old_html = item.toHtml()
        
        # Placeholders for new state, to be finalized after modifications
        self.new_dict = None
        self.new_item_prp = None
        self.new_html = None

    def finalize_new_state(self):
        self.new_dict = self.item.__dict__.copy()
        self.new_item_prp = self.save_txt_item_properties(self.item)
        self.new_html = self.item.toHtml()

    def _get_item(self, properties):
        if self.item and self.item.scene() == self.scene:
            return self.item
        return self.find_matching_txt_item(self.scene, properties)

    def redo(self):
        if self.new_dict is None:
            return
        matching_item = self._get_item(self.old_item_prp)
        if matching_item:
            matching_item.set_text(self.new_html, self.new_item_prp.width)
            matching_item.__dict__.update(self.new_dict)
            matching_item.update()

    def undo(self):
        matching_item = self._get_item(self.new_item_prp)
        if matching_item:
            matching_item.set_text(self.old_html, self.old_item_prp.width)
            matching_item.__dict__.update(self.old_dict)
            matching_item.update()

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
