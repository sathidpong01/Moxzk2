import os
import unittest
from types import SimpleNamespace
from unittest.mock import Mock, patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtCore, QtGui, QtWidgets, QtTest

from app.ui.unsaved_changes_dialog import UnsavedChangesDialog
from controller import Moxzk
from app.ui.main_window.builders import nav


class UnsavedChangesDialogTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def test_replacing_project_only_continues_after_explicit_discard(self):
        for choice in (0, UnsavedChangesDialog.SAVE, UnsavedChangesDialog.DISCARD):
            with self.subTest(choice=choice), patch.object(nav, "UnsavedChangesDialog") as dialog_type:
                dialog_type.DISCARD = UnsavedChangesDialog.DISCARD
                dialog_type.return_value.exec.return_value = choice
                owner = SimpleNamespace(
                    text_ctrl=SimpleNamespace(_commit_pending_text_command=Mock()),
                    has_unsaved_changes=lambda: True,
                )
                self.assertEqual(nav.NavRailMixin._confirm_start_new_project(owner),
                                 choice == UnsavedChangesDialog.DISCARD)
                dialog_type.assert_called_once_with(owner, discard_only=True)

    def test_replacement_dialog_defaults_to_cancel_with_native_frame(self):
        parent = QtWidgets.QWidget()
        dialog = UnsavedChangesDialog(parent, discard_only=True)
        try:
            self.assertFalse(dialog.windowFlags() & QtCore.Qt.FramelessWindowHint)
            self.assertTrue(dialog.save_button.isHidden())
            self.assertTrue(dialog.cancel_button.isDefault())
            dialog.show()
            self.app.processEvents()
            self.assertTrue(dialog.isVisible())
            QtTest.QTest.keyClick(dialog, QtCore.Qt.Key_Return)
            self.assertFalse(dialog.isVisible())
            self.assertEqual(dialog.result(), QtWidgets.QDialog.Rejected)
            dialog.show()
            dialog.discard_button.click()
            self.assertEqual(dialog.result(), UnsavedChangesDialog.DISCARD)
            closing = UnsavedChangesDialog(parent)
            self.assertFalse(closing.save_button.isHidden())
            self.assertTrue(closing.save_button.isDefault())
            closing.save_button.click()
            self.assertEqual(closing.result(), UnsavedChangesDialog.SAVE)
        finally:
            parent.close()
            parent.deleteLater()
            self.app.processEvents()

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
                    project_ctrl=SimpleNamespace(thread_save_project=Mock(), has_pending_saves=lambda: False),
                    _finish_close_after_save=Mock(),
                )
                event = QtGui.QCloseEvent()
                Moxzk.closeEvent(owner, event)
                self.assertFalse(event.isAccepted())
                self.assertEqual(owner.project_ctrl.thread_save_project.call_count, int(should_save))
