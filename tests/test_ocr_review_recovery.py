import json

import numpy as np
import pytest

from modules.ocr import ollama_review as review


@pytest.mark.parametrize("left,right,equal", [
    ("嗯哈", "嗯\n哈", True),
    ("我…又快要射了…！！", " 我… 又快要\n射了…！！\t", True),
    ("hello world", "hello\r\n  world", True),
    ("ice cream", "icecream", False),
    ("café au lait", "café\nau lait", True),
    ("รักเธอ", "รัก เธอ", False),
    ("40", "哈", False),
    ("哈！", "哈？", False),
    ("哈", "啊", False),
])
def test_ocr_comparison_ignores_layout_but_preserves_text(left, right, equal):
    assert review.same_ocr_text(left, right) is equal


def read_replies(monkeypatch, replies, **kwargs):
    responses = iter(replies)
    calls = []

    class Client:
        def chat(self, **request):
            calls.append(request)
            reply = next(responses)
            if isinstance(reply, Exception):
                raise reply
            return reply

    monkeypatch.setattr(review, "show_model", lambda _: {"capabilities": ["vision"]})
    monkeypatch.setattr(review, "create_client", lambda _: Client())
    result = review.read_with_ollama(
        np.zeros((1817, 1280, 3), dtype=np.uint8),
        [(0, (10, 10, 60, 60), "old"), (1, (70, 10, 120, 60), "old 2")],
        "Chinese", {"model": "gemma4:31b-cloud", "num_ctx": 256000, "num_predict": 16384},
        **kwargs,
    )
    return result, calls


def response(payload, reason="stop"):
    return {"message": {"content": json.dumps(payload)}, "done_reason": reason}


@pytest.mark.parametrize("retry_fails", [False, True])
def test_empty_crop_retry_is_bounded_and_preserves_page_results(monkeypatch, retry_fails):
    calls = []
    class Client:
        def chat(self, **kwargs):
            calls.append(kwargs)
            if len(calls) == 2 and retry_fails:
                raise RuntimeError("crop request failed")
            return response({"block_0": "kept", "block_1": "", "unmatched": ["extra"]})
    monkeypatch.setattr(review, "show_model", lambda _: {"capabilities": ["vision"]})
    monkeypatch.setattr(review, "create_client", lambda _: Client())
    result = review.read_with_ollama(
        np.zeros((100, 100, 3), dtype=np.uint8),
        [(0, (0, 0, 20, 20), "old"), (1, (30, 30, 50, 50), "")],
        "Chinese", {"model": "vision-test"})
    assert len(calls) == 2
    assert result.readings == {0: "kept", 1: ""}
    assert result.unmatched == [review.MissingText("extra")]
    assert bool(result.warnings) == retry_fails


def test_missing_markers_use_detector_boxes_and_never_ai_coordinates(monkeypatch):
    result, calls = read_replies(monkeypatch, [response({
        "block_0": "one", "block_1": "two", "missing_0": "THRUST",
        "unmatched": [{"text": "PLAP", "box_xyxy": [100, 100, 200, 200]}],
    })], missing_boxes=[(700, 1200, 950, 1300)])
    assert result.unmatched == [review.MissingText("THRUST", (700, 1200, 950, 1300)),
                                review.MissingText("PLAP")]
    assert "format" not in calls[0]
    assert "num_ctx" not in calls[0]["options"]
    assert '"missing_0": {"type": "string"}' in calls[0]["messages"][0]["content"]
    import imkit as imk
    images = calls[0]["messages"][1]["images"]
    assert imk.decode_image(images[0]).shape[:2] == (1817, 1280)
    assert len(images) == 2
    assert "labelled crop" in calls[0]["messages"][1]["content"]


def test_partial_retries_preserve_valid_readings(monkeypatch):
    result, calls = read_replies(monkeypatch, [
        response({"block_0": "one", "unmatched": ["extra"]}),
        response({"block_1": "two", "unmatched": []}),
    ])
    assert result.readings == {0: "one", 1: "two"}
    assert result.unmatched == [review.MissingText("extra")]
    assert len(calls) == 2
    assert not result.warnings
    assert "block_1" in calls[1]["messages"][1]["content"]


def test_cut_off_answer_keeps_complete_fields_without_fabricating_unread_text(monkeypatch):
    cut = {"message": {"content": '{"block_0":"one","block_1":"unfin'},
           "done_reason": "length"}
    result, _ = read_replies(monkeypatch, [cut, cut])
    assert result.readings == {0: "one"}
    assert any("output token limit" in warning for warning in result.warnings)


def test_retry_does_not_overwrite_completed_text(monkeypatch):
    result, _ = read_replies(monkeypatch, [
        response({"block_0": "one", "unmatched": []}),
        response({"block_0": "", "block_1": "two", "unmatched": []}),
    ])
    assert result.readings == {0: "one", 1: "two"}


def test_non_token_failure_does_not_suggest_increasing_tokens(monkeypatch):
    bad = {"message": {"content": "Not JSON"}, "done_reason": "stop"}
    with pytest.raises(review.OllamaProviderError) as error:
        read_replies(monkeypatch, [bad, bad])
    assert "format" in str(error.value)
    assert "Tokens" not in str(error.value)


def test_bad_locations_extra_fields_and_bad_entries_do_not_drop_valid_text(monkeypatch):
    result, _ = read_replies(monkeypatch, [response({
        "block_0": "one", "block_1": "two", "explanation": "ignored",
        "unmatched": [{"text": "PLAP", "box_xyxy": [-1, 0, 9999, 99]}, 123, ""],
    })])
    assert result.readings == {0: "one", 1: "two"}
    assert result.unmatched == [review.MissingText("PLAP")]


def test_missing_detection_excludes_existing_and_duplicate_boxes(monkeypatch):
    from types import SimpleNamespace
    from modules.detection.factory import DetectionEngineFactory

    boxes = [(12, 12, 58, 58), (700, 1200, 950, 1300), (710, 1210, 940, 1290),
             (-10, 1500, 100, 1700)]
    detector = SimpleNamespace(detect=lambda _: [SimpleNamespace(xyxy=np.array(b)) for b in boxes])
    monkeypatch.setattr(DetectionEngineFactory, "create_engine", lambda *_a, **_kw: detector)
    found = review.detect_missing_boxes(np.zeros((1817, 1280, 3), dtype=np.uint8),
                                        [(10, 10, 60, 60)], gpu_enabled=False)
    assert found == [(700, 1200, 950, 1300), (0, 1500, 100, 1700)]


def test_empty_detector_region_does_not_create_missing_marker(monkeypatch):
    result, _ = read_replies(monkeypatch, [response({
        "block_0": "one", "block_1": "two", "missing_0": "", "unmatched": [],
    })], missing_boxes=[(700, 1200, 950, 1300)])
    assert result.unmatched == []
    assert not result.warnings


def test_retry_connection_failure_keeps_completed_reading(monkeypatch):
    result, _ = read_replies(monkeypatch, [response({"block_0": "one"}), TimeoutError()])
    assert result.readings == {0: "one"}
    assert any("too long" in warning for warning in result.warnings)


def test_partial_fields_are_not_recovered_from_non_json_prose():
    with pytest.raises(ValueError):
        review._json_fields('Explanation: {"block_0":"one"}')
