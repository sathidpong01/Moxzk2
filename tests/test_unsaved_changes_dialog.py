import unittest
from types import SimpleNamespace
from unittest.mock import Mock, patch

from PySide6 import QtGui

from app.ui.unsaved_changes_dialog import UnsavedChangesDialog
from controller import Moxzk


class UnsavedChangesDialogTests(unittest.TestCase):
    def test_close_event_keeps_project_open_for_save_and_cancel(self):
        for choice, should_save in ((UnsavedChangesDialog.SAVE, True), (0, False)):
            with self.subTest(choice=choice), patch("controller.UnsavedChangesDialog") as dialog_type:
                dialog_type.SAVE = UnsavedChangesDialog.SAVE
                dialog_type.DISCARD = UnsavedChangesDialog.DISCARD
                dialog_type.return_value.exec.return_value = choice
                owner = SimpleNamespace(
                    text_ctrl=SimpleNamespace(_commit_pending_text_command=Mock()),
                    _skip_close_prompt=False,
                    has_unsaved_changes=lambda: True,
                    project_ctrl=SimpleNamespace(thread_save_project=Mock()),
                    _finish_close_after_save=Mock(),
                )
                event = QtGui.QCloseEvent()
                Moxzk.closeEvent(owner, event)
                self.assertFalse(event.isAccepted())
                self.assertEqual(owner.project_ctrl.thread_save_project.call_count, int(should_save))
