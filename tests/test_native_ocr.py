from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path

import numpy as np
import pytest

spec = spec_from_file_location("native_ocr_oracle", Path(__file__).resolve().parents[1] /
                              "docs/rust-migration/tools/verify_native_ocr.py")
oracle = module_from_spec(spec)
spec.loader.exec_module(oracle)


def fixture(tmp_path):
    reference = {"block_id": "stable-id", "xyxy": [1, 2, 3, 4], "valid_crop": True,
                 "text": "日本語", "token_ids": [2, 5, 6], "ended": True,
                 "preprocessing": np.array([0.1, 0.5, 1.0], dtype=np.float32)}
    reference["preprocessing"].tofile(tmp_path / "pre.f32")
    actual = {"blocks": [{**{key: value for key, value in reference.items()
                            if key != "preprocessing"}, "preprocessing_file": "pre.f32"}]}
    return [reference], actual


def test_requires_exact_preprocessing_tokens_text_and_stable_geometry(tmp_path):
    reference, actual = fixture(tmp_path)
    assert oracle.compare(reference, actual, tmp_path)["exact_preprocessing_tokens_text_geometry_ids"]


@pytest.mark.parametrize("key,value", [("text", "違う"), ("token_ids", [2, 7]),
                                     ("block_id", "different"), ("xyxy", [0, 2, 3, 4]),
                                     ("ended", False), ("valid_crop", False)])
def test_rejects_result_drift_even_when_other_fields_match(tmp_path, key, value):
    reference, actual = fixture(tmp_path)
    actual["blocks"][0][key] = value
    with pytest.raises(AssertionError, match=key):
        oracle.compare(reference, actual, tmp_path)


def test_rejects_preprocessing_drift_with_same_recognized_text(tmp_path):
    reference, actual = fixture(tmp_path)
    np.array([0.1001, 0.5, 1.0], dtype=np.float32).tofile(tmp_path / "pre.f32")
    with pytest.raises(AssertionError, match="preprocessing"):
        oracle.compare(reference, actual, tmp_path)


def paddle_fixture(tmp_path):
    preprocessing = np.array([0.1, 0.5, 1.0], dtype=np.float32)
    logits = np.array([[0.2, 0.8]], dtype=np.float32)
    preprocessing.tofile(tmp_path / "pre.f32")
    logits.tofile(tmp_path / "logits.f32")
    line = {"line_index": 0, "line": [0, 0, 4, 4], "clipped_xyxy": [0, 0, 4, 4],
            "rotated": False, "target_width": 320, "text": "A", "confidence": 0.8,
            "logits_shape": [1, 2], "preprocessing": preprocessing, "logits": logits}
    block = {"block_id": "paddle-id", "xyxy": [0, 0, 4, 4], "text": "A", "texts": ["A"],
             "skipped_small_texts": [], "lines": [line]}
    reference = {"engine": "paddle-en", "blocks": [block]}
    native_line = {key: value for key, value in line.items() if key not in ("preprocessing", "logits")}
    native_line.update(preprocessing_file="pre.f32", logits_file="logits.f32")
    actual = {"engine": "paddle-en", "blocks": [{**block, "lines": [native_line]}]}
    return reference, actual


def test_paddle_requires_exact_raw_logits_and_preprocessing(tmp_path):
    reference, actual = paddle_fixture(tmp_path)
    assert oracle.compare_paddle(reference, actual, tmp_path)["exact_preprocessing_logits_text_confidence_geometry_ids"]
    np.array([[0.2001, 0.8]], dtype=np.float32).tofile(tmp_path / "logits.f32")
    with pytest.raises(AssertionError, match="logits"):
        oracle.compare_paddle(reference, actual, tmp_path)


@pytest.mark.parametrize("key,value", [("clipped_xyxy", [1, 0, 4, 4]), ("rotated", True),
                                     ("confidence", 0.8001), ("target_width", 321)])
def test_paddle_rejects_line_contract_drift(tmp_path, key, value):
    reference, actual = paddle_fixture(tmp_path)
    actual["blocks"][0]["lines"][0][key] = value
    with pytest.raises(AssertionError, match=key):
        oracle.compare_paddle(reference, actual, tmp_path)


def reuse_oracle():
    reuse_spec = spec_from_file_location("native_ocr_reuse_oracle", Path(__file__).resolve().parents[1] /
                                         "docs/rust-migration/tools/verify_native_ocr_reuse.py")
    reuse = module_from_spec(reuse_spec)
    reuse_spec.loader.exec_module(reuse)
    return reuse


def test_reuse_evidence_distinguishes_shape_drift_from_value_drift():
    reuse = reuse_oracle()
    values = np.array([0.1, 0.5], dtype=np.float32)
    shape = reuse.difference(values, values.reshape(1, 2))
    assert shape == {"exact": False, "expected_shape": [2], "actual_shape": [1, 2]}
    altered = values.copy()
    altered[0] = np.nextafter(altered[0], np.float32(1.0))
    drift = reuse.difference(values, altered)
    assert not drift["exact"] and drift["different_values"] == 1 and drift["max_abs"] > 0


def test_reuse_evidence_never_accepts_matching_text_as_tensor_parity():
    reuse = reuse_oracle()
    expected = np.zeros((1, 3), dtype=np.uint8)
    assert reuse.difference(expected, expected.copy())["exact"]
    actual = expected.copy()
    actual[0, 0] = 1
    assert reuse.difference(expected, actual) == {"exact": False, "different_values": 1, "max_abs": 1.0}
