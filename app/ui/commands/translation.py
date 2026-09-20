from PySide6.QtGui import QUndoCommand


class RetranslateBlocksCommand(QUndoCommand):
    """Restore translations replaced by an explicit retranslation action."""

    def __init__(self, main, changes):
        super().__init__(main.tr("Retranslate"))
        self.main = main
        self.changes = changes
        self._first_redo = True

    def _apply(self, use_new: bool) -> None:
        for block, old_translation, new_translation in self.changes:
            block.translation = new_translation if use_new else old_translation
        self.main.manual_workflow_ctrl.update_translated_text_items(
            len(self.changes) == 1
        )
        self.main.mark_project_dirty()

    def redo(self):
        if self._first_redo:
            self._first_redo = False
            return
        self._apply(True)

    def undo(self):
        self._apply(False)
