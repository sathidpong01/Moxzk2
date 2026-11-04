import os
import unittest

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6.QtWidgets import QApplication, QDoubleSpinBox

from app.ui.main_window.window import MoxzkUI


class OutlineWidthControlTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QApplication.instance() or QApplication([])

    def test_outline_width_uses_incrementable_decimal_control(self):
        window = MoxzkUI()
        control = window.outline_width_dropdown

        try:
            self.assertIsInstance(control, QDoubleSpinBox)
            self.assertEqual(control.decimals(), 2)
            self.assertAlmostEqual(control.minimum(), 0.1)
            self.assertAlmostEqual(control.maximum(), 100.0)
            self.assertAlmostEqual(control.singleStep(), 0.05)
            self.assertAlmostEqual(control.value(), 1.0)
            control.setValue(12.5)
            self.assertAlmostEqual(control.value(), 12.5)
            control.stepUp()
            self.assertAlmostEqual(control.value(), 12.55)
            control.setValue(1.0)

            control.stepUp()
            self.assertAlmostEqual(control.value(), 1.05)
            control.stepDown()
            self.assertAlmostEqual(control.value(), 1.0)
        finally:
            window.close()
            self.app.processEvents()


if __name__ == "__main__":
    unittest.main()
