from types import SimpleNamespace

import numpy as np

from modules.detection import clean_mask
from modules.inpainting.schema import Config
from modules.utils.textblock import TextBlock
from pipeline.inpainting import InpaintingHandler


def test_automatic_mask_covers_outline_without_expanding_small_text_or_balloons(monkeypatch):
    image = np.zeros((1000, 800, 3), np.uint8)
    large = TextBlock(text_bbox=np.array([100, 100, 350, 500]), text_class="text_free")
    small = TextBlock(text_bbox=np.array([500, 700, 540, 740]), text_class="text_free")
    balloon = TextBlock(text_bbox=np.array([10, 10, 100, 500]), text_class="text_bubble")
    calls = []

    def predict(im, blocks):
        calls.append(blocks)
        glyphs = np.zeros(im.shape[:2], np.uint8)
        glyphs[180:200, 180:200] = 255
        glyphs[750:760, 750:760] = 255
        return glyphs

    monkeypatch.setattr(clean_mask, "CTDMaskGenerator", lambda: SimpleNamespace(generate_mask=predict))
    monkeypatch.setattr(clean_mask, "collect_block_mask_data", lambda im, blocks, **kw: [
        {"bounds": (500, 700, 540, 740), "mask": np.full((40, 40), 255, np.uint8)}
    ] if blocks else [])
    mask = clean_mask.generate_clean_mask(image, [large, small, balloon])
    assert calls == [[large]]
    assert np.all(mask[156:224, 156:224] == 255)
    assert mask[155, 180] == 0 and mask[224, 180] == 0
    assert mask[700, 500] == 255 and mask[699, 500] == 0
    assert not np.any(mask[750:760, 750:760])


def test_lama_large_text_uses_local_detail_and_preserves_edited_mask():
    image = np.full((1000, 800, 3), 200, np.uint8)
    mask = np.zeros((1000, 800), np.uint8)
    mask[150:190, 150:190] = 255
    block = TextBlock(text_bbox=np.array([100, 100, 350, 500]), text_class="text_free")
    calls = []

    def fill(crop, local_mask, config):
        calls.append((crop.shape, config))
        return np.zeros_like(crop)

    handler = InpaintingHandler(None)
    class Model:
        name = "lama"
        __call__ = staticmethod(fill)
    handler.inpainter_cache = Model()
    result = handler.inpaint_image(image, mask, Config(hd_strategy="Resize", hd_strategy_resize_limit=960), [block])
    assert len(calls) == 1
    assert calls[0][0] == (624, 474, 3)
    assert calls[0][1].hd_strategy_resize_limit == 1536
    assert np.all(result[mask > 0] == 0)
    np.testing.assert_array_equal(result[mask == 0], image[mask == 0])
    assert result.dtype == np.uint8


def test_full_image_returns_publishable_uint8():
    class Model:
        def __call__(self, image, mask, config):
            return image.astype(np.float64)
    handler = InpaintingHandler(None)
    handler.inpainter_cache = Model()
    result = handler._inpaint_full_image(np.zeros((10, 10, 3), np.uint8), np.ones((10, 10), np.uint8), Config())
    assert result.dtype == np.uint8
