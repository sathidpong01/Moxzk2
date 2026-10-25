"""Optional CTD segmentation with Moxzk-owned glyph and bubble protection."""

import numpy as np
from PIL import Image

import imkit as imk
from modules.utils.device import get_providers
from modules.utils.download import ModelDownloader, ModelID
from modules.utils.image_utils import clip_mask_to_bubble
from modules.utils.onnx import make_session, make_session_options


class CTDMaskGenerator:
    """Generate a mask for the supplied blocks without changing their data."""

    def __init__(self, model_path=None, device="cpu"):
        path = str(model_path) if model_path is not None else ModelDownloader.primary_path(ModelID.CTD_MASK_ONNX)
        options = make_session_options()
        options.intra_op_num_threads = 4
        options.inter_op_num_threads = 1
        self.session = make_session(path, providers=get_providers(device), sess_options=options)

    def generate_mask(self, image: np.ndarray, blocks: list) -> np.ndarray:
        if not isinstance(image, np.ndarray) or image.dtype != np.uint8 or image.ndim != 3 or image.shape[2] != 3 or not image.size:
            raise ValueError("CTD requires a nonempty uint8 RGB image")
        height, width = image.shape[:2]
        result = np.zeros((height, width), dtype=np.uint8)
        if not blocks:
            return result
        boxes = []
        for block in blocks:
            box = np.asarray(block.xyxy, dtype=float)
            if box.shape != (4,) or not np.all(np.isfinite(box)) or box[2] <= box[0] or box[3] <= box[1]:
                raise ValueError("CTD requires finite, nonempty text bounds")
            boxes.append(box)
        ratio = 1024 / max(height, width)
        scaled_w, scaled_h = max(1, round(width * ratio)), max(1, round(height * ratio))
        prepared = np.zeros((1024, 1024, 3), dtype=np.uint8)
        prepared[:scaled_h, :scaled_w] = _resize_input(image, scaled_w, scaled_h)
        tensor = np.ascontiguousarray(prepared.transpose(2, 0, 1)[None], dtype=np.float32) / 255
        prediction = self.session.run(["seg"], {self.session.get_inputs()[0].name: tensor})[0]
        if (prediction.shape != (1, 1, 1024, 1024)
                or not np.issubdtype(prediction.dtype, np.floating)
                or not np.all(np.isfinite(prediction))
                or prediction.min() < 0 or prediction.max() > 1):
            raise RuntimeError("CTD returned an invalid segmentation map")
        probability = np.clip(prediction[0, 0, :scaled_h, :scaled_w] * 255, 0, 255).astype(np.uint8)
        probability = imk.resize(probability, (width, height), Image.Resampling.BILINEAR)
        for block, box in zip(blocks, boxes):
            x1, y1, x2, y2 = np.rint(box).astype(int)
            x1, y1, x2, y2 = max(0, x1 - 32), max(0, y1 - 32), min(width, x2 + 32), min(height, y2 + 32)
            if x2 <= x1 or y2 <= y1:
                continue
            local = _refine_glyphs(image[y1:y2, x1:x2], probability[y1:y2, x1:x2])
            if block.text_class == "text_bubble" and block.bubble_xyxy is not None:
                local = clip_mask_to_bubble(local, (x1, y1, x2, y2), block.bubble_xyxy, inset=5, image=image, seed_bbox=block.xyxy)
            result[y1:y2, x1:x2] |= local
        return result


def _resize_input(image, width, height):
    # CTD input uses unfiltered bilinear downsampling; Pillow filters small glyphs differently.
    xs = np.maximum(0, (np.arange(width) + 0.5) * image.shape[1] / width - 0.5)
    ys = np.maximum(0, (np.arange(height) + 0.5) * image.shape[0] / height - 0.5)
    x0, y0 = xs.astype(int), ys.astype(int)
    x1, y1 = np.minimum(x0 + 1, image.shape[1] - 1), np.minimum(y0 + 1, image.shape[0] - 1)
    fx, fy = (xs - x0)[None, :, None], (ys - y0)[:, None, None]
    top = image[y0[:, None], x0] * (1 - fx) + image[y0[:, None], x1] * fx
    bottom = image[y1[:, None], x0] * (1 - fx) + image[y1[:, None], x1] * fx
    return np.rint(top * (1 - fy) + bottom * fy).clip(0, 255).astype(np.uint8)


def _refine_glyphs(image: np.ndarray, probability: np.ndarray) -> np.ndarray:
    """Accept colour components supported by a majority of learned glyph pixels."""
    seed = imk.erode((probability > 60).astype(np.uint8) * 255, imk.get_structuring_element(imk.MORPH_ELLIPSE, (3, 3))) > 0
    result = np.zeros_like(probability)
    if not seed.any():
        return result
    gray = imk.to_gray(image)
    candidates = []

    def add_candidate(binary):
        negative = ~binary
        score = int(np.abs(binary.astype(np.int16) * 255 - probability).sum())
        negative_score = int(np.abs(negative.astype(np.int16) * 255 - probability).sum())
        candidates.append((min(score, negative_score), binary if score <= negative_score else negative))

    channel_candidates = []
    for channel in image.transpose(2, 0, 1):
        _, binary = imk.otsu_threshold(channel)
        add_candidate(binary > 0)
        channel_candidates.append(candidates.pop())
    candidates.append(min(channel_candidates, key=lambda entry: entry[0]))
    glyph_values = gray[imk.erode((probability > 127).astype(np.uint8) * 255, np.ones((3, 3), np.uint8)) > 0]
    if glyph_values.size:
        counts = np.bincount(glyph_values, minlength=256)
        for _ in range(3):
            color = int(np.argmax(counts))
            if not counts[color]:
                break
            add_candidate(np.abs(gray.astype(np.int16) - color) <= 30)
            counts[max(0, color - 10):min(256, color + 11)] = 0
    for _, candidate in sorted(candidates, key=lambda entry: entry[0]):
        count, labels = imk.connected_components(candidate, connectivity=8)
        remaining = result == 0
        sizes = np.bincount(labels[remaining], minlength=count)
        supported = np.bincount(labels[seed & remaining], minlength=count)
        accepted = (sizes >= 3) & (supported * 2 > sizes)
        accepted[0] = False
        result[accepted[labels]] = 255
    return imk.dilate(result, np.ones((5, 5), np.uint8))
