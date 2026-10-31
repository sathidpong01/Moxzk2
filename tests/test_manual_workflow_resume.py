"""Manual correction, action readiness and project resume through the real UI."""
import os
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import imkit as imk
import numpy as np
import pytest
from PySide6 import QtCore, QtGui, QtTest, QtWidgets
from controller import Moxzk
from app.controllers import ocr_review as review_module
from app.controllers import manual_workflow as manual_module
from modules.ocr.ollama_review import OCRReview
from modules.translation.config import TranslationResult
from modules.utils.textblock import TextBlock
from modules.utils.workflow_state import needs_translation, translation_input, evaluate_actions
from modules.translation.service import TranslationService
from modules.translation.config import TranslationConfig, TranslationRequest
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.projects.project_state import close_state_store


@pytest.fixture
def page(monkeypatch, tmp_path):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    from app.ui.settings.llms_page import LlmsPage
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    from modules.translation.factory import TranslationFactory
    monkeypatch.setattr(TranslationFactory, "create_engine", lambda *a, **kw: pytest.fail("No live providers in this fixture"))
    window = Moxzk()
    window.settings_page.ui.llms_page.auto_story_memory_enabled.setChecked(False)
    image = np.full((100, 100, 3), 255, dtype=np.uint8)
    path = str(tmp_path / "page.png")
    imk.write_image(path, image)
    window.image_files = [path]
    window.curr_img_idx = 0
    window.image_data[path] = image
    window.image_viewer.display_image_array(image)
    window.blk_list = [TextBlock(text_bbox=np.array([10, 10, 60, 60]), text="same source")]
    window.image_ctrl.save_current_image_state()
    stack = QtGui.QUndoStack(window)
    window.undo_stacks[path] = stack
    window.undo_group.addStack(stack)
    window.undo_group.setActiveStack(stack)
    monkeypatch.setattr(window, "get_selected_page_paths", lambda: [path])
    def run(work, done=None, failed=None, finished=None, *args):
        result = work(*args)
        if done:
            done(result)
        if finished:
            finished()
    monkeypatch.setattr(window, "run_threaded", run)
    yield window
    window._skip_close_prompt = True
    window.close()
    window.deleteLater()
    app.processEvents()


def test_accept_matching_ocr_with_missing_translation_can_proceed(page, monkeypatch):
    monkeypatch.setattr(review_module, "detect_missing_boxes", lambda *a, **kw: [])
    monkeypatch.setattr(review_module, "read_with_ollama", lambda *a, **kw: OCRReview({0: "same source"}, []))
    calls = []
    class Translator:
        def __init__(self, *a):
            pass
        def translate(self, blocks, *a):
            calls.append(len(blocks))
            blocks[0].translation = "translated"
    monkeypatch.setattr(review_module, "Translator", Translator)
    monkeypatch.setattr(review_module, "build_request_context", lambda *a, **kw: "")
    page.ocr_review_ctrl.read_page()
    page.ocr_review_panel.results.setCurrentItem(page.ocr_review_panel.results.topLevelItem(0))
    page.ocr_review_panel.accept_selected_button.click()
    page.ocr_review_panel.retranslate_button.click()
    assert calls == [1], page.ocr_review_panel.status.text()


def test_manual_translation_creates_missing_visible_text(page, monkeypatch):
    monkeypatch.setattr(manual_module, "validate_translator", lambda *a: True)
    def translate(request, *a):
        request.blocks[0].translation = "translated"
        return TranslationResult(blocks=request.blocks, success=True)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "translate_blocks", translate)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "build_continuity_context", lambda **kw: "")
    page.manual_workflow_ctrl.translate_image(current_page_only=True)
    assert page.blk_list[0].translation == "translated"
    assert page.image_viewer.text_items, "Translation succeeded but no text object was created"


@pytest.mark.parametrize("cached_translation", [None, "...", ""])
def test_rectangle_context_translate_creates_missing_layer(page, monkeypatch, cached_translation):
    from app.ui.canvas.rectangle import MoveableRectItem
    from app.ui.dayu_widgets.menu import MMenu
    calls = []
    monkeypatch.setattr(manual_module, "validate_translator", lambda *a: True)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "build_continuity_context", lambda **kw: "")
    class Engine:
        def translate(self, blocks, *args):
            calls.extend(block.text for block in blocks)
            blocks[0].translation = "translated"
    service = page.pipeline.translation_handler.service
    translate = service.translate_blocks
    monkeypatch.setattr(service, "translate_blocks", lambda *a, **kw: translate(*a, **kw, engine=Engine()))
    if cached_translation is not None:
        cache = service.cache_manager
        monkeypatch.setattr(cache, "_get_translation_cache_key", lambda **kw: "test-cache")
        cache.translation_cache["test-cache"] = {cache._get_block_id(page.blk_list[0]): {
            "source_text": page.blk_list[0].text, "translation": cached_translation}}
    rect = MoveableRectItem(QtCore.QRectF(10, 10, 50, 50))
    page.image_viewer._scene.addItem(rect)
    page.image_viewer.rectangles.append(rect)
    page.rect_item_ctrl.connect_rect_item_signals(rect)
    page.loading.hide()
    event = QtWidgets.QGraphicsSceneContextMenuEvent()
    event.setScenePos(QtCore.QPointF(30, 30))
    def choose(menu, *args):
        action = menu.actions()[1]
        assert action.isEnabled(), action.toolTip()
        action.trigger()
    monkeypatch.setattr(MMenu, "exec_", choose)
    rect.contextMenuEvent(event)
    assert calls == ["same source"], page.workflow_status.text()
    assert len(page.image_viewer.text_items) == 1


def test_current_page_action_accepts_saved_source_without_prior_translation(page):
    page.refresh_retranslate_page_button()
    assert page.retranslate_current_page_action.isEnabled(), "Current-page action disabled despite saved source text"


def test_unusable_translation_shows_error_and_can_be_retried(page, monkeypatch):
    from app.ui.messages import Messages
    monkeypatch.setattr(manual_module, "validate_translator", lambda *a: True)
    service = page.pipeline.translation_handler.service
    monkeypatch.setattr(service, "build_continuity_context", lambda **kw: "")
    output = ["..."]
    class Engine:
        def translate(self, blocks, *args):
            blocks[0].translation = output[0]
    translate = service.translate_blocks
    monkeypatch.setattr(service, "translate_blocks", lambda *a, **kw: translate(*a, **kw, engine=Engine()))
    errors = []
    monkeypatch.setattr(Messages, "show_error_with_copy", lambda parent, title, text, detail: errors.append(text))
    def run(work, done=None, failed=None, finished=None):
        try:
            result = work()
            if done:
                done(result)
        except Exception as exc:
            failed((type(exc), exc, ""))
        finally:
            if finished:
                finished()
    monkeypatch.setattr(page, "run_threaded", run)
    rect = page.image_viewer.add_rectangle(QtCore.QRectF(0, 0, 50, 50), QtCore.QPointF(10, 10))
    page.rect_item_ctrl.connect_rect_item_signals(rect)
    page.image_viewer.select_rectangle(rect)
    page.loading.hide()
    page.translate_image(True)
    assert len(errors) == 1 and "no usable translation" in errors[0]
    assert not page.image_viewer.text_items
    assert not page.blk_list[0].translation
    assert page.loading.isHidden()
    output[0] = "คำแปลที่ใช้ได้"
    page.translate_image(True)
    assert len(errors) == 1
    assert len(page.image_viewer.text_items) == 1


@pytest.mark.parametrize('reported_visible', [False, True])
def test_toolbar_translate_runs_real_worker_and_creates_layer(page, monkeypatch, reported_visible):
    monkeypatch.setattr(manual_module, "validate_translator", lambda *a: True)
    service = page.pipeline.translation_handler.service
    monkeypatch.setattr(service, "build_continuity_context", lambda **kw: "")
    calls = []
    class Engine:
        def translate(self, blocks, *args):
            calls.append(len(blocks))
            blocks[0].translation = "คำแปลทดสอบ"
    translate = service.translate_blocks
    monkeypatch.setattr(service, "translate_blocks", lambda *a, **kw: translate(*a, **kw, engine=Engine()))
    monkeypatch.setattr(page, "run_threaded", Moxzk.run_threaded.__get__(page))
    page.manual_radio.setChecked(True)
    page.loading.hide()
    # The installed toolbar reported visible=True while explicitly hidden.
    monkeypatch.setattr(page.loading, 'isVisible', lambda: reported_visible)
    page.refresh_workflow_actions()
    button = page.hbutton_group.get_button_group().buttons()[2]
    assert button.isEnabled(), button.toolTip()
    QtTest.QTest.mouseClick(button, QtCore.Qt.LeftButton)
    for _ in range(100):
        QtTest.QTest.qWait(20)
        if page.image_viewer.text_items:
            break
    assert calls == [1]
    assert len(page.image_viewer.text_items) == 1
    assert page.loading.isHidden()


def test_explicitly_shown_loading_blocks_a_second_translation(page, monkeypatch):
    page.manual_radio.setChecked(True)
    page.loading.show()
    monkeypatch.setattr(page.loading, 'isVisible', lambda: False)
    monkeypatch.setattr(manual_module, 'validate_translator', lambda *a: True)
    monkeypatch.setattr(page, 'run_threaded', lambda *a, **kw: pytest.fail('A second translation was queued'))
    page.refresh_workflow_actions()
    assert not page.hbutton_group.get_button_group().buttons()[2].isEnabled()
    page.manual_workflow_ctrl.translate_image(current_page_only=True)


def test_manual_buttons_reflect_absent_source(page):
    page.blk_list = []
    page.enable_hbutton_group()
    buttons = page.hbutton_group.get_button_group().buttons()
    assert not buttons[2].isEnabled(), "Manual Translate remains enabled with no source text"


def test_saved_translation_restores_one_missing_layer_without_provider(page, monkeypatch):
    old = page.blk_list[0]
    old.translation, old.object_id = "Manual translation", "existing"
    item = page.image_viewer.add_text_item(TextItemProperties(
        text="<p><b>Manual translation</b></p>", position=(25, 30), width=55,
        font_size=18, rotation=17, text_color=QtGui.QColor("black"), object_id=old.object_id))
    html = item.toHtml()
    missing = TextBlock(np.array([65, 15, 95, 65]), text="missed", translation="Saved", object_id="missing")
    page.blk_list.append(missing)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "translate_blocks",
                        lambda *a: pytest.fail("Restoring saved text must not request translation"))
    monkeypatch.setattr(manual_module, "validate_translator",
                        lambda *a: pytest.fail("Restoring saved text does not require credentials"))
    page.manual_workflow_ctrl.translate_image(current_page_only=True)
    assert len(page.image_viewer.text_items) == 2
    assert item.toHtml() == html
    assert item.pos() == QtCore.QPointF(25, 30)
    assert item.rotation() == 17
    stack = page.undo_stacks[page.image_files[0]]
    stack.undo()
    assert page.image_viewer.text_items == [item]
    stack.redo()
    assert len(page.image_viewer.text_items) == 2
    page.manual_workflow_ctrl.translate_image(current_page_only=True)
    assert len(page.image_viewer.text_items) == 2


def test_pending_translation_preserves_manual_text_and_tracks_source_edits():
    old = TextBlock(text="old", translation="Manually corrected", object_id="old")
    new = TextBlock(text="new", object_id="new")
    calls = []
    class Engine:
        def translate(self, blocks):
            calls.append([block.object_id for block in blocks])
            for block in blocks:
                block.translation = "Translated " + block.text
    service = TranslationService()
    config = TranslationConfig(translator_key="Google Translate", target_lang="Thai")
    request = TranslationRequest([old, new], only_pending=True)
    service.translate_blocks(request, config, engine=Engine())
    assert calls == [["new"]]
    assert old.translation == "Manually corrected"
    service.translate_blocks(request, config, engine=Engine())
    assert calls == [["new"]]
    new.text = "new source"
    assert needs_translation(new, "Thai")
    service.translate_blocks(request, config, engine=Engine())
    assert calls == [["new"], ["new"]]
    assert new.translation_input == translation_input(new, "Thai")
    assert not needs_translation(new.deep_copy(), "Thai")
    assert needs_translation(new, "English")


def test_accepted_ocr_survives_reread_and_project_reopen(page, monkeypatch, tmp_path):
    path = page.image_files[0]
    block = page.blk_list[0]
    block.translation, block.object_id = "Old translation", "source-block"
    page.image_states[path]["blk_list"] = [block.deep_copy()]
    monkeypatch.setattr(review_module, "detect_missing_boxes", lambda *a, **kw: [])
    monkeypatch.setattr(review_module, "read_with_ollama", lambda *a, **kw: OCRReview({0: "corrected source"}, []))
    page.ocr_review_ctrl.read_page()
    page.ocr_review_panel.accept_all_button.click()
    target = page.image_states[path]["target_lang"]
    assert block.text == "corrected source"
    assert page.image_states[path]["blk_list"][0].text == "corrected source"
    assert needs_translation(block, target)
    page.ocr_review_ctrl.read_page()
    assert page.ocr_review_panel.retranslate_button.isEnabled()
    page.manual_radio.setChecked(True)
    page.manual_mode_selected()
    page.use_existing_regions_checkbox.setChecked(True)
    saved = str(tmp_path / "resume.mxpr")
    try:
        page.project_ctrl.save_current_state()
        page.project_ctrl.save_project(saved)
        page.automatic_radio.setChecked(True)
        page.batch_mode_selected()
        page.use_existing_regions_checkbox.setChecked(False)
        page.project_ctrl.thread_load_project(saved)
        QtTest.QTest.qWait(100)
        assert page.manual_radio.isChecked()
        assert page.use_existing_regions_checkbox.isChecked()
        assert not page.has_unsaved_changes()
        assert needs_translation(page.blk_list[0], target)
        assert page.ocr_review_panel.retranslate_button.isEnabled()
        calls = []
        class Translator:
            def __init__(self, *a):
                pass
            def translate(self, blocks, *a):
                calls.append([block.text for block in blocks])
                blocks[0].translation = "New translation"
        monkeypatch.setattr(review_module, "Translator", Translator)
        monkeypatch.setattr(review_module, "build_request_context", lambda *a, **kw: "")
        page.ocr_review_panel.retranslate_button.click()
        assert calls == [["corrected source"]]
        assert len(page.image_viewer.text_items) == 1
        assert not needs_translation(page.blk_list[0], target)
        stack = page.undo_stacks[page.image_files[0]]
        stack.undo()
        assert needs_translation(page.blk_list[0], target)
        stack.redo()
        assert not needs_translation(page.blk_list[0], target)
    finally:
        close_state_store(saved)


def test_readiness_uses_mask_kind_and_current_content():
    block = TextBlock(np.array([0, 0, 20, 20]), text="source", translation="saved", object_id="block")
    state = {"blk_list": [block], "brush_strokes": [{"kind": "repair"}]}
    actions = evaluate_actions(state)
    assert actions["translate"].enabled  # Saved translation lacks a text object.
    assert not actions["ocr"].enabled
    assert not actions["clean"].enabled
    state["brush_strokes"].append({"kind": "mask"})
    assert evaluate_actions(state)["clean"].enabled
    assert not evaluate_actions(state)["segment"].enabled
    assert not any(action.enabled for action in evaluate_actions(state, busy=True).values())


def test_current_page_retranslation_ignores_other_selected_pages(page, monkeypatch):
    current = page.image_files[0]
    other = "unselected.png"
    untouched = TextBlock(np.array([0, 0, 20, 20]), text="Other source", translation="Keep this")
    page.image_files.append(other)
    page.image_states[other] = {"blk_list": [untouched]}
    monkeypatch.setattr(page, "get_selected_page_paths", lambda: [current, other])
    monkeypatch.setattr(manual_module, "validate_translator", lambda *a: True)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "build_continuity_context", lambda **kw: "")
    calls = []
    def translate(request, *a):
        calls.append(request.page_path)
        request.blocks[0].translation = "Current page only"
        return TranslationResult(request.blocks)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "translate_blocks", translate)
    page.retranslate_current_page()
    assert calls == [current]
    assert untouched.translation == "Keep this"
    assert len(page.image_viewer.text_items) == 1


def test_review_disables_conflicting_actions_until_request_finishes(page, monkeypatch):
    jobs = []
    monkeypatch.setattr(page, "run_threaded", lambda *args: jobs.append(args))
    monkeypatch.setattr(review_module, "detect_missing_boxes", lambda *a, **kw: [])
    monkeypatch.setattr(review_module, "read_with_ollama", lambda *a, **kw: OCRReview({0: "same source"}, []))
    page.ocr_review_ctrl.read_page()
    page.ocr_review_ctrl.read_page()
    page.translate_image()
    assert len(jobs) == 1
    assert not page.ocr_review_panel.accept_all_button.isEnabled()
    assert not page.ocr_review_panel.retranslate_button.isEnabled()
    work, done, failed, finished = jobs[0]
    done(work())
    finished()
    assert page.ocr_review_panel.retranslate_button.isEnabled()


def test_manual_text_is_visible_and_undoable_before_story_memory(page, monkeypatch):
    page.settings_page.ui.llms_page.auto_story_memory_enabled.setChecked(True)
    monkeypatch.setattr(manual_module, "validate_translator", lambda *a: True)
    from modules.translation.factory import TranslationFactory
    monkeypatch.setattr(TranslationFactory, "create_engine", lambda *a, **kw: object())
    def translate(request, *a):
        request.blocks[0].translation = "Visible before story request"
        return TranslationResult(request.blocks)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "translate_blocks", translate)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "build_continuity_context", lambda **kw: "")
    calls = []
    def memory(*args, **kwargs):
        assert len(page.image_viewer.text_items) == 1
        assert page.undo_group.activeStack().canUndo()
        calls.append("memory")
    monkeypatch.setattr(manual_module, "update_story_memory", memory)
    page.manual_workflow_ctrl.translate_image(current_page_only=True)
    assert calls == ["memory"]


def test_missing_ocr_suggestion_stays_pending_and_add_undo_survives_translation(page, monkeypatch):
    original = page.blk_list[0]
    original.translation = "Already translated"
    monkeypatch.setattr(review_module, "detect_missing_boxes", lambda *a, **kw: [])
    monkeypatch.setattr(review_module, "read_with_ollama", lambda *a, **kw: OCRReview({0: original.text}, []))
    monkeypatch.setattr(QtWidgets.QInputDialog, "getMultiLineText", lambda *a: ("Additional source", True))
    page.ocr_review_ctrl.read_page()
    page.ocr_review_ctrl.add_missing("Additional source")
    added = page.blk_list[-1]
    added_id = added.object_id
    target = page.image_states[page.image_files[0]]["target_lang"]
    assert needs_translation(added, target)
    monkeypatch.setattr(manual_module, "validate_translator", lambda *a: True)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "build_continuity_context", lambda **kw: "")
    def translate(request, *a):
        block = next(block for block in request.blocks if block.object_id == added_id)
        block.translation = "Translated addition"
        block.translation_input = translation_input(block, target)
        return TranslationResult(request.blocks)
    monkeypatch.setattr(page.pipeline.translation_handler.service, "translate_blocks", translate)
    page.manual_workflow_ctrl.translate_image(current_page_only=True)
    stack = page.undo_stacks[page.image_files[0]]
    stack.undo()  # Restore the un-translated source preview.
    assert needs_translation(next(b for b in page.blk_list if b.object_id == added_id), target)
    stack.undo()  # Remove that added object after block instances were restored.
    assert [b.text for b in page.blk_list] == [original.text]
    assert not any(item.object_id == added_id for item in page.image_viewer.text_items)
    stack.redo()
    stack.redo()
    assert [b.translation for b in page.blk_list if b.object_id == added_id] == ["Translated addition"]


def test_added_source_undo_stays_with_origin_page_and_lifetime(page, monkeypatch):
    origin = page.image_files[0]
    monkeypatch.setattr(QtWidgets.QInputDialog, "getMultiLineText", lambda *a: ("Additional source", True))
    added = page.layers_ctrl.add_text("Additional source")
    page.image_ctrl.save_current_image_state()
    stack = page.undo_stacks[origin]
    other = TextBlock(np.array([0, 0, 20, 20]), text="Other page")
    page.image_files.append("other-page")
    page.image_states["other-page"] = {"blk_list": [other]}
    page.curr_img_idx = 1
    page.blk_list = [other]
    page.image_viewer.clear_text_items()
    stack.undo()
    assert page.blk_list == [other]
    assert not any(b.object_id == added.object_id for b in page.image_states[origin]["blk_list"])
    stack.redo()
    assert page.blk_list == [other]
    assert not page.image_viewer.text_items
    assert sum(b.object_id == added.object_id for b in page.image_states[origin]["blk_list"]) == 1
    page._page_lifetimes[origin] = "replacement-page"
    stack.undo()
    assert sum(b.object_id == added.object_id for b in page.image_states[origin]["blk_list"]) == 1
