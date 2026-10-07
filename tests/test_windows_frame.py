import ctypes
import sys
import unittest
from unittest.mock import Mock, patch

from PySide6 import QtCore, QtWidgets
from app.ui.main_window.window import MoxzkUI


@unittest.skipUnless(sys.platform == "win32", "Windows desktop frame")
class WindowsFrameTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def test_main_window_is_opaque_and_requests_native_frame(self):
        window = MoxzkUI()
        try:
            self.assertFalse(window.testAttribute(QtCore.Qt.WidgetAttribute.WA_TranslucentBackground))
            user32 = Mock()
            user32.GetWindowLongPtrW.return_value = 0
            dwm = Mock()
            with patch("app.ui.main_window.window.ctypes.windll.user32", user32), patch("app.ui.main_window.window.ctypes.windll.dwmapi", dwm):
                window._apply_windows_snap_window_style()
            attributes = {
                call.args[1]: ctypes.cast(call.args[2], ctypes.POINTER(ctypes.c_int)).contents.value
                for call in dwm.DwmSetWindowAttribute.call_args_list
            }
            self.assertEqual(attributes, {2: 2, 33: 2})
            dwm.DwmExtendFrameIntoClientArea.assert_called_once()
            self.assertTrue(window._win_snap_style_applied)
        finally:
            window.close()
            self.app.processEvents()


if __name__ == "__main__":
    unittest.main()
