import unittest

import numpy as np

from modules.detection.heuristic_lines.mask import _compute_integral_image, _sum_box_pixels
from modules.detection.heuristic_lines.scoring import _score_line_candidate


class HeuristicLineBoundsTests(unittest.TestCase):
    def test_integral_sum_clamps_exclusive_image_edge_coordinates(self):
        mask = np.ones((50, 50), dtype=bool)
        integral = _compute_integral_image(mask)

        self.assertEqual(_sum_box_pixels(integral, 0, 0, 50, 50), 2500)

    def test_integral_sum_returns_zero_for_box_outside_image(self):
        mask = np.ones((50, 50), dtype=bool)
        integral = _compute_integral_image(mask)

        self.assertEqual(_sum_box_pixels(integral, 50, 0, 60, 20), 0)

    def test_line_scoring_accepts_box_touching_exclusive_image_edge(self):
        mask = np.ones((50, 50), dtype=bool)

        score = _score_line_candidate([[0, 0, 50, 50]], "horizontal", mask)

        self.assertTrue(np.isfinite(score))


if __name__ == "__main__":
    unittest.main()
