"""Independent HD Crop oracle fixtures; no model or API calls."""
import importlib.util
import json
from pathlib import Path

import numpy as np

spec = importlib.util.spec_from_file_location(
    "crop_oracle", Path(__file__).resolve().parents[1] / "docs/rust-migration/tools/verify_native_hd_crop.py")
oracle = importlib.util.module_from_spec(spec)
spec.loader.exec_module(oracle)


def test_crop_fixture_has_overlap_empty_trigger_boundary_and_threshold_edges():
    image, cases = oracle.fixtures()
    assert image.shape == (129, 257, 3) and image.dtype == np.uint8
    assert set(np.unique(cases["edges-threshold"][0])) == {0, 127, 128, 255}
    assert not np.any(cases["empty"][0])
    assert cases["nested-overlap"][0][49, 73] == 255
    assert cases["nested-overlap"][0][44, 70] == 0
    assert cases["trigger-equality"][2] == max(image.shape)


def test_reference_crop_numpy_endpoints_are_normalized_for_report_json():
    from modules.inpainting.base import InpaintModel
    from modules.inpainting.schema import Config
    image, cases = oracle.fixtures()
    crop = InpaintModel._crop_box(None, image, cases["edges-threshold"][0],
                                np.array([0, 0, 19, 15]), Config(hd_strategy_crop_margin=16))[2]
    assert json.loads(json.dumps(list(map(int, crop)))) == [0, 0, 50, 46]
