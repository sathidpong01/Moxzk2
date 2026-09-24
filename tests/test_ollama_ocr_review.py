import json

import imkit as imk
import numpy as np
from PySide6 import QtGui, QtWidgets

from app.controllers import ocr_review as review_controller_module
from controller import Moxzk
from modules.ocr import ollama_review
from modules.utils.textblock import TextBlock

_qt_app = None


def test_ollama_review_returns_suggestions_without_mutating_blocks(monkeypatch):
    captured = {}

    class FakeClient:
        def chat(self, **kwargs):
            captured.update(kwargs)
            return {"message": {"content": json.dumps({
                "block_2": "正しい文字",
                "unmatched": ["見落とし"],
            })}}

    monkeypatch.setattr(ollama_review, "show_model", lambda _config: {"capabilities": ["vision"]})
    monkeypatch.setattr(ollama_review, "create_client", lambda _config: FakeClient())
    image = np.zeros((12, 18, 3), dtype=np.uint8)
    result = ollama_review.read_with_ollama(
        image, [(2, (1, 2, 10, 11), "誤字")], "Japanese", {"model": "vision-test"}
    )
    assert result.readings == {2: "正しい文字"}
    assert result.unmatched == ["見落とし"]
    assert captured["format"]["required"] == ["block_2", "unmatched"]
    assert captured["messages"][1]["images"]


def test_ollama_review_retries_incomplete_json_and_reads_fenced_result(monkeypatch):
    replies = iter([
        "```json\n{\"block_0\": \"誤字\"}\n```",
        "```json\n{\"block_0\": \"正しい文字\", \"unmatched\": []}\n```",
    ])
    calls = []

    class FakeClient:
        def chat(self, **kwargs):
            calls.append(kwargs)
            return {"message": {"content": next(replies)}}

    monkeypatch.setattr(ollama_review, "show_model", lambda _config: {"capabilities": ["vision"]})
    monkeypatch.setattr(ollama_review, "create_client", lambda _config: FakeClient())
    result = ollama_review.read_with_ollama(
        np.zeros((12, 18, 3), dtype=np.uint8),
        [(0, (1, 2, 10, 11), "誤字")], "Japanese", {"model": "vision-test"},
    )
    assert result.readings == {0: "正しい文字"}
    assert len(calls) == 2


def test_ocr_review_error_status_omits_worker_traceback():
    error = (ollama_review.OllamaProviderError,
             ollama_review.OllamaProviderError("Check one selected text box."),
             "private traceback details")
    assert review_controller_module.OCRReviewController._error_text(error) == "Check one selected text box."


def test_accept_ollama_reading_updates_source_with_undo_and_translates_only_changed(monkeypatch, tmp_path):
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    window = Moxzk()
    try:
        path = str(tmp_path / "review-page.png")
        image = np.full((100, 100, 3), 255, dtype=np.uint8)
        imk.write_image(path, image)
        window.image_files = [path]
        window.curr_img_idx = 0
        window.image_data[path] = np.zeros_like(image)  # Simulate a cleaned editor image.
        window.image_viewer.display_image_array(image)
        block = TextBlock(text_bbox=np.array([10, 10, 50, 40]), text="誤字", translation="เก่า")
        untouched = TextBlock(text_bbox=np.array([55, 10, 90, 40]), text="別", translation="เดิม")
        window.blk_list = [block, untouched]
        window.image_ctrl.save_current_image_state()
        stack = QtGui.QUndoStack(window)
        window.undo_stacks[path] = stack
        window.undo_group.addStack(stack)
        window.undo_group.setActiveStack(stack)

        def fake_read(review_image, *_args, **_kwargs):
            assert review_image[0, 0, 0] == 255
            return ollama_review.OCRReview({0: "正しい文字", 1: "別"}, [])

        monkeypatch.setattr(review_controller_module, "read_with_ollama", fake_read)
        monkeypatch.setattr(window, "run_threaded", lambda work, done=None, failed=None, finished=None:
                            (done(work()) if done else work(), finished() if finished else None))
        window.ocr_review_ctrl.read_page()
        assert block.text == "誤字"
        assert block.translation == "เก่า"
        window.ocr_review_ctrl.accept_all()
        assert block.text == "正しい文字"
        assert untouched.text == "別"
        assert block.translation == "เก่า"
        stack.undo()
        assert block.text == "誤字"
        stack.redo()

        class FakeTranslator:
            def __init__(self, *_args):
                pass

            def translate(self, blocks, *_args):
                assert len(blocks) == 1
                blocks[0].translation = "ใหม่"

        monkeypatch.setattr(review_controller_module, "Translator", FakeTranslator)
        monkeypatch.setattr(review_controller_module, "build_request_context", lambda *_a, **_kw: "")
        window.ocr_review_ctrl.translate_corrected()
        assert block.translation == "ใหม่"
        assert untouched.translation == "เดิม"
        stack.undo()
        assert block.translation == "เก่า"

        monkeypatch.setattr(QtWidgets.QInputDialog, "getMultiLineText", lambda *_args: ("見落とし", True))
        window.ocr_review_ctrl.add_missing("見落とし")
        assert window.blk_list[-1].text == "見落とし"
        assert window.blk_list[-1].object_id
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        _qt_app.processEvents()
