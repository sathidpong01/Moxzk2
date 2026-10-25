import unittest
from types import SimpleNamespace
from unittest.mock import patch

import numpy as np

from modules.detection.ctd_mask import CTDMaskGenerator, _refine_glyphs, _resize_input
from modules.utils.textblock import TextBlock
from pipeline.inpainting import InpaintingHandler


class FastFillResidualTests(unittest.TestCase):
    def test_unfilled_neighbour_keeps_residual_but_unowned_outline_is_removed(self):
        image = np.full((80, 80, 3), 255, dtype=np.uint8)
        mask = np.zeros((80, 80), dtype=np.uint8)
        mask[20:30, 20:30] = 255
        mask[20:30, 60:65] = 255
        mask[20:30, 75:78] = 255
        cleaned = TextBlock(text_bbox=np.array([20, 20, 30, 30]), bubble_bbox=np.array([0, 0, 80, 80]), text_class="text_bubble")
        for text_class in ("text_free", "text_bubble"):
            with self.subTest(text_class=text_class):
                neighbour = TextBlock(text_bbox=np.array([60, 20, 65, 30]), bubble_bbox=np.array([55, 10, 70, 40]), text_class=text_class)
                handler = InpaintingHandler(None)
                allowed = np.zeros((80, 80), dtype=bool)
                allowed[10:50, 10:50] = True

                def fill(output, residual, block, bounds, crop_mask):
                    residual[20:30, 20:30] = 0
                    return True, "filled"

                with (
                    patch.object(handler, "_get_fast_fill_bounds", return_value=(0, 0, 80, 80)),
                    patch.object(handler, "_is_fast_fill_bubble_background_uniform", side_effect=lambda im, b, *a: (b is cleaned, "test")),
                    patch.object(handler, "_get_fast_fill_uniformity_mask", side_effect=lambda im, b, bounds, m: m),
                    patch.object(handler, "_fast_fill_block", side_effect=fill),
                    patch("pipeline.inpainting.clip_mask_components_to_bubble", side_effect=lambda m, *a, **k: m),
                    patch("pipeline.inpainting.build_bubble_clip_mask", return_value=allowed),
                    patch("pipeline.inpainting.build_block_mask_data", return_value=(np.full((10, 5), 255, np.uint8), (60, 20, 65, 30))),
                ):
                    _, residual, count = handler._apply_fast_bubble_cleanup(image, mask, [cleaned, neighbour])
                self.assertEqual(count, 1)
                self.assertTrue(np.all(residual[20:30, 60:65] == 255))
                self.assertFalse(np.any(residual[20:30, 75:78]))
                self.assertFalse(np.any(residual[20:30, 20:30]))


class CTDMaskTests(unittest.TestCase):
    def test_resize_keeps_unfiltered_pixel_centre_sampling(self):
        image = np.arange(16, dtype=np.uint8).reshape(4, 4)
        image = np.repeat(image[:, :, None], 3, axis=2)
        expected = np.array([[2, 4], [10, 12]], dtype=np.uint8)
        np.testing.assert_array_equal(_resize_input(image, 2, 2)[:, :, 0], expected)
        np.testing.assert_array_equal(_resize_input(image, 4, 4), image)

    def generator(self, prediction):
        generator = CTDMaskGenerator.__new__(CTDMaskGenerator)
        generator.session = SimpleNamespace(
            get_inputs=lambda: [SimpleNamespace(name="images")],
            run=lambda names, feeds: [prediction],
        )
        return generator

    def test_rgb_contract_and_model_output_errors_are_explicit(self):
        generator = self.generator(np.zeros((1, 1, 20, 20), dtype=np.float32))
        block = TextBlock(text_bbox=np.array([10, 10, 20, 20]), text_class="text_free")
        with self.assertRaises(ValueError):
            generator.generate_mask(np.zeros((40, 40), np.uint8), [block])
        with self.assertRaises(RuntimeError):
            generator.generate_mask(np.zeros((40, 40, 3), np.uint8), [block])

    def test_learned_glyphs_preserve_surrounding_outline(self):
        image = np.full((80, 80, 3), 255, np.uint8)
        image[5:75, 5:7] = 0
        image[20:35, 25:29] = 0
        probability = np.zeros((80, 80), np.uint8)
        probability[19:36, 24:30] = 255
        mask = _refine_glyphs(image, probability)
        self.assertTrue(np.all(mask[20:35, 25:29] == 255))
        self.assertFalse(np.any(mask[:, 5:7]))
        self.assertFalse(np.any(_refine_glyphs(image, np.ones((80, 80), np.uint8))))

    def test_only_supplied_block_regions_are_returned(self):
        image = np.full((160, 160, 3), 255, np.uint8)
        image[20:35, 20:25] = 0
        image[120:135, 120:125] = 0
        prediction = np.ones((1, 1, 1024, 1024), np.float32)
        block = TextBlock(text_bbox=np.array([15, 15, 30, 40]), text_class="text_free")
        mask = self.generator(prediction).generate_mask(image, [block])
        self.assertEqual(mask.dtype, np.uint8)
        self.assertEqual(mask.shape, image.shape[:2])
        self.assertFalse(np.any(mask[100:, 100:]))
        self.assertTrue(np.any(mask[:70, :70]))


if __name__ == "__main__":
    unittest.main()
