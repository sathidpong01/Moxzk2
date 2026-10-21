"""Independent contour oracle fixtures exercise holes, edges and strict threshold."""
import importlib.util
from pathlib import Path

import numpy as np

spec = importlib.util.spec_from_file_location(
    "mask_oracle", Path(__file__).resolve().parents[1] / "docs/rust-migration/tools/verify_native_masks.py")
oracle = importlib.util.module_from_spec(spec)
spec.loader.exec_module(oracle)


def test_contour_corpus_has_independent_nested_threshold_and_diagonal_cases():
    cases = oracle.masks()
    assert cases["nested"][14, 17] == 255 and cases["ring"][14, 17] == 0
    assert set(np.unique(cases["edges-isolated-threshold"])) == {0, 127, 128, 255}
    assert np.count_nonzero(cases["diagonal-chain"]) == 32
    assert all(mask.dtype == np.uint8 and mask.ndim == 2 for mask in cases.values())
    assert {mask.shape for mask in cases.values()} == {(32, 48), (1, 1), (1, 37), (41, 1), (63, 97)}
    assert set(np.unique(cases["checkerboard"])) == {0, 255}


def test_exhaustive_small_masks_cover_every_binary_configuration():
    cases = oracle.masks(exhaustive_3x3=True)
    small = [mask for name, mask in cases.items() if name.startswith("binary-3x3-")]
    assert len({mask.tobytes() for mask in small}) == 512
    assert not np.any(cases["binary-3x3-0"])
    assert np.all(cases["binary-3x3-511"] == 255)
