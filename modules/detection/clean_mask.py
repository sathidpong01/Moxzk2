"""Automatic cleanup masks for balloons and large outlined free text."""

import numpy as np
import imkit as imk

from modules.detection.ctd_mask import CTDMaskGenerator
from modules.utils.image_utils import collect_block_mask_data

OUTLINE_KERNEL_SIZE = 49


def is_large_free_text(block, image_shape):
    if block.text_class != "text_free":
        return False
    x1, y1, x2, y2 = block.xyxy
    height, width = image_shape[:2]
    # shortcut: size routes likely display lettering; validate smaller outlined text before broadening.
    return y2 - y1 > height * 0.30 or x2 - x1 > width * 0.50


def generate_clean_mask(image, blocks):
    large = [block for block in blocks if is_large_free_text(block, image.shape)]
    regular = [block for block in blocks if not is_large_free_text(block, image.shape)]
    result = np.zeros(image.shape[:2], np.uint8)
    for entry in collect_block_mask_data(image, regular, require_text_or_translation=False):
        x1, y1, x2, y2 = entry["bounds"]
        result[y1:y2, x1:x2] |= entry["mask"]
    if large:
        glyphs = CTDMaskGenerator().generate_mask(image, large)
        seeds = np.zeros_like(result)
        height, width = result.shape
        for block in large:
            x1, y1, x2, y2 = [int(v) for v in block.xyxy]
            x1, y1, x2, y2 = max(0, x1), max(0, y1), min(width, x2), min(height, y2)
            seeds[y1:y2, x1:x2] |= glyphs[y1:y2, x1:x2]
        # shortcut: k49 is calibrated on the owner's 2880px pages; retune for other scan scales.
        result |= imk.dilate(seeds, np.ones((OUTLINE_KERNEL_SIZE, OUTLINE_KERNEL_SIZE), np.uint8))
    return result
