import json
import os
import pytest

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import imkit as imk
import numpy as np
from PySide6 import QtCore, QtGui, QtWidgets

from app.controllers import ocr_review as review_controller_module
from controller import Moxzk
from modules.ocr import ollama_review
from modules.utils.textblock import TextBlock

_qt_app = None


@pytest.fixture(autouse=True)
def disable_background_model_refresh(monkeypatch):
    from app.ui.settings.llms_page import LlmsPage
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    monkeypatch.setattr(review_controller_module, "detect_missing_boxes", lambda *_a, **_kw: [])


@pytest.mark.parametrize("zoom", [0.3, 2.5])
@pytest.mark.parametrize("detection_fails", [False, True])
def test_review_uses_original_pixels_at_any_zoom_and_shows_partial_results(monkeypatch, tmp_path, zoom, detection_fails):
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    window = Moxzk()
    try:
        image = np.full((1817, 1280, 3), 255, dtype=np.uint8)
        path = str(tmp_path / "27.png")
        imk.write_image(path, image)
        window.image_files = [path]
        window.curr_img_idx = 0
        window.image_viewer.display_image_array(image)
        window.image_viewer.setTransform(QtGui.QTransform.fromScale(zoom, zoom))
        first = TextBlock(text_bbox=np.array([10, 10, 60, 60]), text="old")
        second = TextBlock(text_bbox=np.array([70, 10, 120, 60]), text="keep")
        window.blk_list = [first, second]
        box = (700, 1200, 950, 1300)

        def detect(original, existing, **_kwargs):
            assert original.shape == image.shape
            assert existing == [(10, 10, 60, 60), (70, 10, 120, 60)]
            if detection_fails:
                raise RuntimeError("detector unavailable")
            return [box]

        def read(original, _blocks, _source, _settings, **kwargs):
            assert original.shape == image.shape
            assert kwargs["missing_boxes"] == ([] if detection_fails else [box])
            return ollama_review.OCRReview({0: "new"}, [
                ollama_review.MissingText("THRUST", None if detection_fails else box)
            ], ("Some OCR readings are missing. Completed readings have been kept; check the remaining boxes again.",))

        monkeypatch.setattr(review_controller_module, "detect_missing_boxes", detect)
        monkeypatch.setattr(review_controller_module, "read_with_ollama", read)
        monkeypatch.setattr(window, "run_threaded", lambda work, done, failed, finished: (done(work()), finished()))
        window.ocr_review_ctrl.read_page()
        panel = window.ocr_review_panel
        assert panel.results.topLevelItem(1).text(2) == panel.tr("No reading returned")
        assert (first.text, second.text) == ("old", "keep")
        assert "\n" in panel.status.text()
        if detection_fails:
            assert -1 not in window.image_viewer._ocr_review_regions
            assert window.ocr_review_ctrl.tr("Text location detection failed. Readings are still available without missing-text positions.") in panel.status.text()
        else:
            assert window.image_viewer._ocr_review_regions[-1] == QtCore.QRectF(700, 1200, 250, 100)
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        _qt_app.processEvents()


def test_ollama_review_returns_suggestions_without_mutating_blocks(monkeypatch):
    captured = {}

    class FakeClient:
        def chat(self, **kwargs):
            captured.update(kwargs)
            return {"message": {"content": json.dumps({
                "block_2": "正しい文字",
                "unmatched": [{"text": "見落とし", "box_xyxy": [1, 2, 10, 11]}],
            })}}

    monkeypatch.setattr(ollama_review, "show_model", lambda _config: {"capabilities": ["vision"]})
    monkeypatch.setattr(ollama_review, "create_client", lambda _config: FakeClient())
    image = np.zeros((12, 18, 3), dtype=np.uint8)
    result = ollama_review.read_with_ollama(
        image, [(2, (1, 2, 10, 11), "誤字")], "Japanese", {"model": "vision-test"}
    )
    assert result.readings == {2: "正しい文字"}
    assert result.unmatched == [ollama_review.MissingText("見落とし")]
    assert captured["format"]["required"] == ["block_2", "unmatched"]
    assert captured["messages"][1]["images"]
    assert captured["format"]["properties"]["unmatched"]["items"] == {"type": "string"}


@pytest.mark.parametrize("box", [[0, 0, 30, 10], [0, 0, 10, 30], [10, 0, 5, 10],
                                  [-1, 0, 10, 10], [0, 0, 0, 10], [True, 0, 10, 10],
                                  [0, 0, 10], [0, 0, 10.5, 10]])
def test_missing_text_keeps_reading_without_trusting_ai_coordinates(box):
    parsed = ollama_review._parse_review(json.dumps({"unmatched": [{"text": "missing", "box_xyxy": box}]}),
                                        [], selected_block=False, image_size=(20, 20))
    assert parsed["unmatched"] == [ollama_review.MissingText("missing")]


def test_missing_text_without_location_remains_reviewable():
    parsed = ollama_review._parse_review(json.dumps({"unmatched": ["old response", {"text": "unknown", "box_xyxy": None}]}),
                                        [], selected_block=False, image_size=(20, 20))
    assert parsed["unmatched"] == [ollama_review.MissingText("old response"), ollama_review.MissingText("unknown")]


def test_ollama_review_retries_missing_fields_and_preserves_fenced_reading(monkeypatch):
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
    assert result.readings == {0: "誤字"}
    assert len(calls) == 2


def test_ocr_review_error_status_omits_worker_traceback():
    error = (ollama_review.OllamaProviderError,
             ollama_review.OllamaProviderError("Check one selected text box."),
             "private traceback details")
    assert review_controller_module.OCRReviewController._error_text(error) == "Check one selected text box."


def test_empty_ocr_block_is_retried_from_its_pixels(monkeypatch):
    requests = []
    class Client:
        def chat(self, **kwargs):
            requests.append(kwargs)
            return {"message": {"content": json.dumps({
                "block_1": "" if len(requests) == 1 else "嗯哈", "unmatched": [],
            })}}
    monkeypatch.setattr(ollama_review, "show_model", lambda _: {"capabilities": ["vision"]})
    monkeypatch.setattr(ollama_review, "create_client", lambda _: Client())
    result = ollama_review.read_with_ollama(
        np.full((2880, 2037, 3), 255, dtype=np.uint8),
        [(1, (316, 388, 428, 590), "")], "Auto", {"model": "vision-test"})
    assert result.readings == {1: "嗯哈"}
    assert len(requests) == 2
    assert imk.decode_image(requests[1]["messages"][1]["images"][0]).shape[:2] == (202, 112)


def test_review_selected_empty_block_without_canvas_rectangle(monkeypatch, tmp_path):
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    window = Moxzk()
    try:
        path = str(tmp_path / "empty.png")
        image = np.full((400, 300, 3), 255, dtype=np.uint8)
        imk.write_image(path, image)
        window.image_files = [path]
        window.curr_img_idx = 0
        window.image_viewer.display_image_array(image)
        block = TextBlock(text_bbox=np.array([30, 40, 70, 100]), text="", translation="")
        window.blk_list = [block]
        window.image_ctrl.save_current_image_state()
        stack = QtGui.QUndoStack(window)
        window.undo_stacks[path] = stack
        window.undo_group.addStack(stack)
        window.undo_group.setActiveStack(stack)
        get_tool = window.settings_page.get_tool_selection
        monkeypatch.setattr(window.settings_page, "get_tool_selection",
                            lambda name: "Gemini" if name == "translator" else get_tool(name))
        calls = []
        def read(_image, blocks, *_a, **kwargs):
            calls.append(kwargs["selected_block"])
            return ollama_review.OCRReview({0: "嗯哈" if kwargs["selected_block"] else ""}, [])
        monkeypatch.setattr(review_controller_module, "read_with_ollama", read)
        monkeypatch.setattr(window, "run_threaded", lambda work, done, failed, finished: (done(work()), finished()))
        ctrl, panel = window.ocr_review_ctrl, window.ocr_review_panel
        ctrl.read_page()
        block.text = "\n \t"
        panel.results.setCurrentItem(panel.results.topLevelItem(0))
        assert panel.results.topLevelItem(0).text(2) == panel.tr("No reading returned")
        panel.add_missing_button.click()
        assert calls == [False, True]
        panel.results.setCurrentItem(panel.results.topLevelItem(0))
        ctrl.accept_selected()
        assert block.text == "嗯哈"
        block.text = "嗯\n哈"
        ctrl.accept_selected()
        assert block.text == "嗯\n哈"
        assert panel.status.text() == ctrl.tr("The current text already matches the Ollama reading.")
        class Translator:
            def __init__(self, *_a): pass
            def translate(self, blocks, *_a):
                assert blocks[0].text == "嗯\n哈"
                blocks[0].translation = "อืม"
        monkeypatch.setattr(review_controller_module, "Translator", Translator)
        monkeypatch.setattr(review_controller_module, "build_request_context", lambda *_a, **_kw: "")
        panel.add_missing_button.click()
        assert len(window.image_viewer.text_items) == 1
        assert block.translation == "อืม"
        assert window.image_viewer.text_items[0].pos() == QtCore.QPointF(30, 40)
        assert "Ollama" in panel.provider.text()
        assert "Gemini" in panel.provider.text()
        stack.undo()
        assert not window.image_viewer.text_items
        assert block.translation == ""
        stack.redo()
        assert len(window.image_viewer.text_items) == 1
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        _qt_app.processEvents()


def test_layout_only_reading_is_not_counted_or_colored_as_a_difference():
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    from app.ui.ocr_review_panel import OCRReviewPanel
    panel = OCRReviewPanel()
    panel.show_review([(0, "嗯哈", "嗯\n哈")], [])
    assert panel.status.text() == panel.tr(
        "{count} differences, {missing} possible missing texts. Review before accepting.").format(count=0, missing=0)
    row = panel.results.topLevelItem(0)
    assert row.foreground(0).color() != QtGui.QColor("#f6c344")
    panel.update_current_texts({0: ("嗯 哈", "嗯哈", "嗯\n哈")})
    assert row.text(1) == "嗯 哈"
    assert row.foreground(0).color() != QtGui.QColor("#f6c344")
    panel.deleteLater()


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
        block.text = "誤\n字"
        assert block.translation == "เก่า"
        window.ocr_review_ctrl.accept_all()
        assert block.text == "正しい文字"
        assert window.ocr_review_panel.results.topLevelItem(0).text(1) == "正しい文字"
        assert 0 not in window.image_viewer._ocr_review_regions
        window.ocr_review_panel.results.setCurrentItem(window.ocr_review_panel.results.topLevelItem(0))
        window.ocr_review_ctrl.accept_selected()
        assert window.ocr_review_panel.status.text() == window.ocr_review_ctrl.tr(
            "The current text already matches the Ollama reading.")
        assert untouched.text == "別"
        assert block.translation == "เก่า"
        stack.undo()
        assert block.text == "誤\n字"
        assert window.ocr_review_panel.results.topLevelItem(0).text(1) == "誤\n字"
        stack.redo()

        window.curr_tblock = untouched
        with QtCore.QSignalBlocker(window.t_text_edit):
            window.t_text_edit.setPlainText(untouched.translation)
        window.s_text_edit.setPlainText("manual edit")
        assert window.ocr_review_panel.results.topLevelItem(1).text(1) == "manual edit"
        window.ocr_review_ctrl.accept_all()
        assert untouched.text == "manual edit"
        assert window.ocr_review_panel.results.topLevelItem(1).text(1) == "manual edit"
        assert window.ocr_review_panel.status.text() == window.ocr_review_ctrl.tr(
            "Source text changed since this review. Check selected text again before accepting.")
        untouched.text = "別"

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


def test_review_marks_differences_and_missing_text_without_existing_rectangles(monkeypatch, tmp_path):
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    window = Moxzk()
    try:
        path = str(tmp_path / "review-highlights.png")
        image = np.full((1000, 1000, 3), 255, dtype=np.uint8)
        imk.write_image(path, image)
        window.image_files = [path]
        window.curr_img_idx = 0
        viewer = window.image_viewer
        viewer.display_image_array(image)
        different = TextBlock(text_bbox=np.array([10, 10, 50, 40]), text="wrong", translation="old")
        same = TextBlock(text_bbox=np.array([60, 10, 90, 40]), text="same", translation="kept")
        window.blk_list = [different, same]
        missing = [ollama_review.MissingText("SLURP", (800, 800, 900, 850)),
                   ollama_review.MissingText("TREMBLE", (100, 300, 200, 350)),
                   ollama_review.MissingText("unlocated")]
        monkeypatch.setattr(review_controller_module, "read_with_ollama",
                            lambda *_a, **_kw: ollama_review.OCRReview({0: "correct", 1: "same"}, missing))
        monkeypatch.setattr(window, "run_threaded", lambda work, done, failed, finished: (done(work()), finished()))
        window.ocr_review_ctrl.read_page()
        assert not viewer.rectangles
        assert set(viewer._ocr_review_regions) == {0, -1, -2}
        panel = window.ocr_review_panel
        assert panel.results.topLevelItem(2).text(0).startswith("M1 ")
        assert panel.results.topLevelItem(3).text(0).startswith("M2 ")
        panel.results.setCurrentItem(panel.results.topLevelItem(0))
        assert viewer._ocr_review_selected == 0
        panel.results.setCurrentItem(panel.results.topLevelItem(2))
        assert viewer._ocr_review_selected == -1
        assert viewer._ocr_review_regions[-1] == QtCore.QRectF(800, 800, 100, 50)
        assert viewer.mapToScene(viewer.viewport().rect()).boundingRect().intersects(viewer._ocr_review_regions[-1])
        panel.results.setCurrentItem(panel.results.topLevelItem(3))
        assert panel.selected_index() == -2
        assert panel.add_missing_button.isEnabled()
        assert viewer._ocr_review_selected == -2
        panel.results.setCurrentItem(panel.results.topLevelItem(4))
        assert -3 not in viewer._ocr_review_regions
        assert panel.tr("Unlocated suggestion") in panel.results.topLevelItem(4).text(0)
        assert panel.results.topLevelItem(4).foreground(0).color() != QtGui.QColor("#41b9ff")
        assert panel.location_hint.text() == window.ocr_review_ctrl.tr(
            "Ollama returned text without a position. It may repeat existing text. No box can be highlighted; add it manually only if it is missing.")
        assert panel.status.text() == window.ocr_review_ctrl.tr(
            "No position found. Locate this text on the original image.")
        panel.results.setCurrentItem(panel.results.topLevelItem(0))
        assert panel.status.text() == window.ocr_review_ctrl.tr(
            "This OCR block has no translation box on the image.")
        assert (different.text, different.translation, same.text, same.translation) == ("wrong", "old", "same", "kept")
        window.inspector_stack.setCurrentIndex(0)
        assert not viewer._ocr_review_regions
        window.inspector_stack.setCurrentWidget(panel)
        assert set(viewer._ocr_review_regions) == {0, -1, -2}
        window.ocr_review_ctrl._page_changed()
        assert not viewer._ocr_review_regions
        assert panel.results.topLevelItemCount() == 0
        different.xyxy[:] = [400, 400, 500, 450]
        window.curr_tblock = different
        monkeypatch.setattr(review_controller_module, "read_with_ollama",
                            lambda *_a, **_kw: ollama_review.OCRReview({0: "correct"}, [
                                ollama_review.MissingText("crop text", (10, 10, 20, 20))]))
        window.ocr_review_ctrl.read_selected()
        assert viewer._ocr_review_regions[-1] == QtCore.QRectF(375, 375, 10, 10)
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        _qt_app.processEvents()


def test_review_highlights_are_visible_but_not_saved_or_exported():
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    from app.ui.canvas.image_viewer import ImageViewer
    viewer = ImageViewer(None)
    try:
        viewer.resize(320, 320)
        viewer.display_image_array(np.full((200, 200, 3), 255, dtype=np.uint8))
        viewer.show()
        _qt_app.processEvents()
        viewer.fitInView()
        state = viewer.save_state()
        exported = viewer.get_image_array(paint_all=True)
        viewer.set_ocr_review_regions({0: QtCore.QRectF(20, 20, 50, 40), -1: QtCore.QRectF(100, 100, 50, 40)}, -1)
        assert viewer.save_state() == state
        np.testing.assert_array_equal(viewer.get_image_array(paint_all=True), exported)
        screenshot = viewer.viewport().grab().toImage()
        different_point = viewer.mapFromScene(QtCore.QPointF(45, 40))
        selected_point = viewer.mapFromScene(QtCore.QPointF(125, 120))
        assert screenshot.pixelColor(different_point) != QtGui.QColor("white")
        assert screenshot.pixelColor(selected_point) != QtGui.QColor("white")
        viewer.display_image_array(np.full((200, 200, 3), 255, dtype=np.uint8))
        assert not viewer._ocr_review_regions
    finally:
        viewer.close()


@pytest.mark.parametrize("saved_translation", ["เดิม", ""])
def test_review_restores_old_save_block_without_translation_box(monkeypatch, tmp_path, saved_translation):
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    from app.ui.canvas.text.text_item_properties import TextItemProperties
    window = Moxzk()
    try:
        path = str(tmp_path / "old-save.png")
        image = np.full((200, 200, 3), 255, dtype=np.uint8)
        imk.write_image(path, image)
        window.image_files = [path]
        window.curr_img_idx = 0
        window.image_data[path] = image
        viewer = window.image_viewer
        viewer.display_image_array(image)
        block = TextBlock(text_bbox=np.array([10, 10, 70, 60]), text="插入", translation=saved_translation)
        other = TextBlock(text_bbox=np.array([100, 100, 180, 150]), text="別", translation="เดิมอื่น")
        window.blk_list = [block, other]
        item = viewer.add_text_item(TextItemProperties(text=other.translation, position=(100, 110), width=80,
                                                      text_color=QtGui.QColor("black")))
        window.image_ctrl.save_current_image_state()
        stack = QtGui.QUndoStack(window)
        window.undo_stacks[path] = stack
        window.undo_group.addStack(stack)
        window.undo_group.setActiveStack(stack)
        monkeypatch.setattr(review_controller_module, "read_with_ollama",
                            lambda *_a, **_kw: ollama_review.OCRReview({0: "持入", 1: "別"}, []))
        monkeypatch.setattr(window, "run_threaded", lambda work, done, failed, finished: (done(work()), finished()))
        calls = []

        class FakeTranslator:
            def __init__(self, *_a):
                pass

            def translate(self, blocks, *_a):
                calls.append([b.text for b in blocks])
                blocks[0].translation = "ใหม่"

        monkeypatch.setattr(review_controller_module, "Translator", FakeTranslator)
        monkeypatch.setattr(review_controller_module, "build_request_context", lambda *_a, **_kw: "")
        ctrl, panel = window.ocr_review_ctrl, window.ocr_review_panel
        ctrl.read_page()
        panel.results.setCurrentItem(panel.results.topLevelItem(0))
        assert panel.add_missing_button.isEnabled()
        panel.add_missing_button.click()
        assert calls == ([] if saved_translation else [["插入"]])  # Unaccepted AI reading is not used.
        assert len(viewer.text_items) == 2
        assert window.blk_list == [block, other]
        assert block.text == "插入"
        assert block.translation == (saved_translation or "ใหม่")
        restored = next(i for i in viewer.text_items if i is not item)
        assert restored.object_id == block.object_id
        assert restored.pos() == QtCore.QPointF(10, 10)
        assert not panel.add_missing_button.isEnabled()
        panel.add_missing_button.click()
        assert len(viewer.text_items) == 2
        stack.undo()
        assert viewer.text_items == [item]
        assert window.blk_list == [block, other]
        assert block.translation == saved_translation
        stack.redo()
        assert len(viewer.text_items) == 2
        window.image_ctrl.save_current_image_state()
        window.curr_img_idx = -1  # Undo when the restored page is not displayed.
        stack.undo()
        assert len(window.image_states[path]["viewer_state"]["text_items_state"]) == 1
        stack.redo()
        assert len(window.image_states[path]["viewer_state"]["text_items_state"]) == 2
        window.curr_img_idx = 0
        window.image_ctrl.load_image_state(path)
        assert len(viewer.text_items) == 2
        ctrl.read_page()
        panel.results.setCurrentItem(panel.results.topLevelItem(0))
        assert not panel.add_missing_button.isEnabled()
        panel.results.setCurrentItem(panel.results.topLevelItem(1))
        assert not panel.add_missing_button.isEnabled()  # Legacy centered box without a shared object ID.
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        _qt_app.processEvents()
