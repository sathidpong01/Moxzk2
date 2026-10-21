from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path

import pytest


spec = spec_from_file_location("native_oneocr_oracle", Path(__file__).resolve().parents[1] /
                              "docs/rust-migration/tools/verify_native_oneocr.py")
oracle = module_from_spec(spec)
spec.loader.exec_module(oracle)


def test_comparison_requires_exact_native_text_and_geometry():
    expected = [{"text": "abc", "lines": [{"text": "abc", "bounding_rect": {
        "x1": 0, "y1": 0, "x2": 10, "y2": 0, "x3": 10, "y3": 10, "x4": 0, "y4": 10}}]}]
    native = {"texts": ["abc"], "crops": [{"lines": expected[0]["lines"]}]}
    assert oracle.compare_results(expected, native)["exact_texts_and_rectangles"]
    native["texts"] = ["changed"]
    with pytest.raises(AssertionError, match="reading-order"):
        oracle.compare_results(expected, native)
    native["texts"] = ["abc"]
    native["crops"] = []
    with pytest.raises(AssertionError, match="crop count"):
        oracle.compare_results(expected, native)


def test_comparison_catches_rectangle_mismatch_even_when_text_matches():
    rectangle = dict(x1=0, y1=0, x2=10, y2=0, x3=10, y3=10, x4=0, y4=10)
    expected = [{"text": "abc", "lines": [{"text": "abc", "bounding_rect": rectangle}]}]
    native = {"texts": ["abc"], "crops": [{"lines": [
        {"text": "abc", "bounding_rect": {**rectangle, "x1": 0.01}}]}]}
    with pytest.raises(AssertionError, match="rectangle"):
        oracle.compare_results(expected, native)
