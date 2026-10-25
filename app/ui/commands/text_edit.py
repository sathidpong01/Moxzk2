from PySide6.QtGui import QUndoCommand
from modules.utils.document_state import capture_page_target, page_target_is_current


class TextEditCommand(QUndoCommand):
    def __init__(self, main, text_item, old_text: str, new_text: str,
                 old_html: str | None = None, new_html: str | None = None, blk=None,
                 page_target=None):
        super().__init__()
        self.main = main
        self.text_item = text_item
        self.old_text = old_text
        self.new_text = new_text
        self.old_html = old_html
        self.new_html = new_html
        self.blk = blk
        paths = main.image_files
        index = main.curr_img_idx
        self.page_target = page_target or capture_page_target(
            main, paths[index] if 0 <= index < len(paths) else None)

    def _apply(self, text: str, html: str | None):
        if page_target_is_current(self.main, self.page_target):
            self.main.text_ctrl.apply_text_from_command(
                self.text_item, text, html=html, blk=self.blk, page_path=self.page_target.path)

    def redo(self):
        self._apply(self.new_text, self.new_html)

    def undo(self):
        self._apply(self.old_text, self.old_html)
