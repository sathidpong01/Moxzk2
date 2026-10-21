"""Exact pixel oracle checks, no model inference."""
import importlib.util
from pathlib import Path

import numpy as np
import pytest

spec = importlib.util.spec_from_file_location(
    "image_oracle", Path(__file__).resolve().parents[1] / "docs/rust-migration/tools/verify_native_images.py")
oracle = importlib.util.module_from_spec(spec)
spec.loader.exec_module(oracle)


def test_pixel_comparison_rejects_one_channel_error_shape_and_dtype():
    expected = np.zeros((2, 3, 3), dtype=np.uint8)
    assert oracle.compare_pixels(expected, expected.copy())["passed"]
    changed = expected.copy()
    changed[1, 2, 1] = 1
    result = oracle.compare_pixels(expected, changed)
    assert not result["passed"]
    assert result["max_pixel_error"] == result["different_channels"] == 1
    assert not oracle.compare_pixels(expected, expected[:1])["passed"]
    assert not oracle.compare_pixels(expected, expected.astype(np.float32))["passed"]


def test_masks_cover_threshold_edges_without_changing_image():
    image = np.ones((129, 257, 3), dtype=np.uint8)
    mask = oracle.make_mask(image)
    assert mask.shape == image.shape[:2] and mask.dtype == np.uint8
    assert set(np.unique(mask)) == {0, 127, 128, 255}
    assert np.all(image == 1)


@pytest.mark.parametrize("limit", ["0", "16385"])
def test_hd_limits_are_rejected_before_accessing_models_or_inputs(limit, tmp_path):
    with pytest.raises(SystemExit) as error:
        oracle.main(["--binary", "missing.exe", "--ort-dll", "missing.dll",
                     "--output-directory", str(tmp_path / "absent"),
                     "--hd-resize-limit", limit])
    assert error.value.code == 2
    assert not (tmp_path / "absent").exists()
