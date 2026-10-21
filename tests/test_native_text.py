import importlib.util
from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pytest


@pytest.fixture(scope="module")
def oracle():
    path = Path(__file__).parents[1] / "docs/rust-migration/tools/verify_native_text.py"
    spec = importlib.util.spec_from_file_location("native_text_oracle", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def test_comparison_reports_actual_pixel_difference(oracle):
    plain = np.full((5, 5, 4), 255, np.uint8)
    plain[1, 2, :3] = 0
    changed = plain.copy()
    changed[2, 2, :3] = 0
    report = oracle.compare(plain, changed)
    assert not report["pixel_exact"]
    assert report["different_rgb_pixels"] == 1
    assert report["native_bounds"] == [2, 1, 3, 2]
    assert report["qt_bounds"] == [2, 1, 3, 3]


def test_empty_reference_is_an_error_instead_of_passing(oracle):
    with pytest.raises(ValueError, match="empty"):
        oracle.bounds(np.full((2, 2, 4), 255, np.uint8))


def test_reference_dimension_mismatch_is_an_error(oracle):
    with pytest.raises(ValueError, match="dimensions"):
        oracle.compare(np.zeros((2, 2, 4)), np.zeros((3, 2, 4)))


def test_missing_requested_font_is_an_error_instead_of_silent_fallback(oracle, monkeypatch):
    monkeypatch.setattr(oracle, "QFontDatabase", SimpleNamespace(families=lambda: ["Tahoma"]))
    with pytest.raises(ValueError, match="not installed"):
        oracle.qt_reference({"family": "Missing owner font"})
