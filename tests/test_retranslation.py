import unittest
from types import SimpleNamespace
from unittest.mock import MagicMock, patch

import numpy as np
from PySide6.QtGui import QUndoStack

from app.ui.commands.translation import RetranslateBlocksCommand
from controller import Moxzk
from pipeline.cache_manager import CacheManager
from pipeline.translation_handler import TranslationHandler
from modules.translation.config import TranslationResult, TranslationConfig
from modules.utils.textblock import TextBlock
from app.controllers.manual_workflow import ManualWorkflowController


class RetranslationTests(unittest.TestCase):
    def test_translation_completion_refreshes_selected_rectangle(self):
        from unittest.mock import MagicMock

        rect = MagicMock()
        mapped = rect.mapRectToScene.return_value
        main = MagicMock()
        main.tr.side_effect = lambda text: text
        main.loading.isVisible.return_value = False
        main.image_files = ["page"]
        main.curr_img_idx = 0
        main._project_generation = 0
        main._page_lifetimes = {}
        main._page_undo_revisions = {}
        main.image_history = {}
        main.current_history_index = {}
        main.image_patches = {}
        main.blk_list = [TextBlock([0, 0, 20, 20], text="Hello", translation="")]
        main.image_states = {"page": {"blk_list": main.blk_list}}
        main.curr_tblock = None
        main.pipeline.get_selected_block.return_value = main.blk_list[0]
        main.pipeline.translation_handler._get_translation_config.return_value = TranslationConfig()
        main.t_combo.currentText.return_value = "Thai"
        main.lang_mapping = {"Thai": "Thai"}
        main.image_viewer.selected_rect = rect
        def translated(request, *args):
            request.blocks[0].translation = "สวัสดี"
            return TranslationResult(request.blocks)
        main.pipeline.translation_handler.service.translate_blocks.side_effect = translated
        main.run_threaded.side_effect = lambda task, ready, _error, finished: (ready(task()), finished())
        workflow = ManualWorkflowController(main)
        workflow._selected_page_paths = lambda: []
        workflow.update_translated_text_items = MagicMock()
        with patch("app.controllers.manual_workflow.validate_translator", return_value=True):
            workflow.translate_image(single_block=True)
        main.rect_item_ctrl.handle_rectangle_selection.assert_called_once_with(mapped)

    def test_retranslate_page_button_requires_source_on_current_page(self):
        button = SimpleNamespace(enabled=None)
        button.setEnabled = lambda value: setattr(button, "enabled", value)
        owner = SimpleNamespace(
            curr_img_idx=0,
            image_files=["page.png"],
            image_states={"page.png": {"blk_list": []}},
            blk_list=[SimpleNamespace(translation="stale previous page")],
            loading=SimpleNamespace(isVisible=lambda: False),
            _batch_active=False,
            retranslate_page_button=button,
            retranslate_current_page_action=MagicMock(),
            retranslate_all_pages_action=MagicMock(),
        )

        Moxzk.refresh_retranslate_page_button(owner)
        self.assertFalse(button.enabled)

        owner.image_states["page.png"]["blk_list"] = [
            SimpleNamespace(text="Source", translation="คำแปล")
        ]
        Moxzk.refresh_retranslate_page_button(owner)
        self.assertTrue(button.enabled)
        owner.image_states["page.png"]["blk_list"][0].text = ""
        Moxzk.refresh_retranslate_page_button(owner)
        self.assertFalse(button.enabled)

    def test_story_action_works_when_current_page_has_no_translation(self):
        owner = SimpleNamespace(
            curr_img_idx=0, image_files=["blank", "text"], blk_list=[],
            image_states={"blank": {"blk_list": []}, "text": {"blk_list": [SimpleNamespace(text="Hello")]}},
            loading=SimpleNamespace(isVisible=lambda: False), _batch_active=False,
            retranslate_page_button=MagicMock(), retranslate_current_page_action=MagicMock(),
            retranslate_all_pages_action=MagicMock(), manual_workflow_ctrl=MagicMock(),
        )
        Moxzk.refresh_retranslate_page_button(owner)
        owner.retranslate_current_page_action.setEnabled.assert_called_with(False)
        owner.retranslate_all_pages_action.setEnabled.assert_called_with(True)
        owner.retranslate_page_button.setEnabled.assert_called_with(True)
        Moxzk.retranslate_all_pages(owner)
        owner.manual_workflow_ctrl.translate_image.assert_called_once_with(force_retranslate=True, page_paths=["blank", "text"])

    def test_entire_story_retranslates_in_page_order_and_keeps_completed_pages_on_failure(self):
        for fail_second in (False, True):
            with self.subTest(fail_second=fail_second):
                main = MagicMock()
                main.tr.side_effect = lambda text: text
                main.loading.isVisible.return_value = False
                main.current_worker = None
                main.image_files = ["first", "second", "blank"]
                main.curr_img_idx = 2
                main.image_states = {path: {"blk_list": [TextBlock([0, 0, 20, 20], text=path, translation="old")]} for path in main.image_files[:2]}
                main.image_history = {}
                main.current_history_index = {}
                main.image_patches = {}
                main._page_lifetimes = {}
                main._page_undo_revisions = {}
                main._project_generation = 0
                main.image_states["blank"] = {"blk_list": []}
                main.blk_list = []
                main.s_combo.currentText.return_value = "English"
                main.t_combo.currentText.return_value = "Thai"
                main.lang_mapping = {"English": "English", "Thai": "Thai"}
                main.settings_page.get_tool_selection.return_value = "Gemini-3.8-Flash"
                main.settings_page.ui.uppercase_checkbox.isChecked.return_value = False
                main.image_viewer.selected_rect = None
                main.run_threaded.side_effect = lambda task, _ready, error, finished: self._run_translation(task, error, finished)
                workflow = ManualWorkflowController(main)
                workflow._selected_page_paths = MagicMock(return_value=["second"])
                workflow._prepare_multi_page_context = MagicMock(return_value={"current_file": "blank", "current_page_unloaded": False})
                workflow._load_page_image = MagicMock(return_value=np.zeros((2, 2, 3)))
                workflow.update_translated_text_items = MagicMock()
                workflow._update_saved_translation_layout = MagicMock()
                visited = []

                def translate(blocks, _image, _context, *, force_retranslate=False):
                    self.assertTrue(force_retranslate)
                    page_path = blocks[0].text
                    visited.append(page_path)
                    if fail_second and page_path == "second":
                        raise RuntimeError("API failed")
                    blocks[0].translation = "new"

                translator = MagicMock()
                translator.translate.side_effect = translate
                with patch("app.controllers.manual_workflow.validate_translator", return_value=True), patch("app.controllers.manual_workflow.Translator", return_value=translator), patch("app.controllers.manual_workflow.build_request_context", return_value=""), patch("app.controllers.manual_workflow.update_story_memory"):
                    workflow.translate_image(force_retranslate=True, page_paths=["blank", "second", "first"])
                self.assertEqual(visited, ["first", "second"])
                self.assertEqual(main.image_states["first"]["blk_list"][0].translation, "new")
                self.assertEqual(main.image_states["second"]["blk_list"][0].translation, "old" if fail_second else "new")
                main.mark_project_dirty.assert_called_once()
                main.progress_bar.setVisible.assert_any_call(True)
                main.pipeline.cache_manager._can_serve_all_blocks_from_translation_cache.assert_not_called()
                workflow._selected_page_paths.assert_not_called()

    @staticmethod
    def _run_translation(task, error, finished):
        try:
            task()
        except RuntimeError as exception:
            error(exception)
        finally:
            finished()

    def test_translation_cache_is_separated_by_ollama_model(self):
        cache = CacheManager()
        image = np.zeros((20, 20, 3), dtype=np.uint8)

        qwen_key = cache._get_translation_cache_key(
            image, "Japanese", "Thai", "Ollama", "", "qwen3.5:cloud"
        )
        gemma_key = cache._get_translation_cache_key(
            image, "Japanese", "Thai", "Ollama", "", "gemma4:cloud"
        )

        self.assertNotEqual(qwen_key, gemma_key)

    def test_retranslation_can_be_undone_and_redone(self):
        block = SimpleNamespace(translation="คำแปลใหม่")
        workflow = SimpleNamespace(update_translated_text_items=lambda _single, **_kwargs: None)
        main = SimpleNamespace(
            tr=lambda text: text,
            manual_workflow_ctrl=workflow,
            mark_project_dirty=lambda: None,
        )
        stack = QUndoStack()
        stack.push(
            RetranslateBlocksCommand(
                main, [(block, "คำแปลเดิม", "คำแปลใหม่")]
            )
        )

        stack.undo()
        self.assertEqual(block.translation, "คำแปลเดิม")
        stack.redo()
        self.assertEqual(block.translation, "คำแปลใหม่")

    def test_force_single_block_bypasses_existing_translation_and_cache(self):
        block = TextBlock(text_bbox=np.array([0, 0, 10, 10]), text="原文", translation="คำแปลเดิม")
        settings = SimpleNamespace(
            get_llm_settings=lambda: {"extra_context": "", "ollama": {"num_ctx": 8192}},
            get_tool_selection=lambda _kind: "Ollama",
            get_ollama_settings=lambda: {"model": "gemma4:cloud"},
            ui=SimpleNamespace(uppercase_checkbox=SimpleNamespace(isChecked=lambda: False)),
        )
        main = SimpleNamespace(
            s_combo=SimpleNamespace(currentText=lambda: "Japanese"),
            t_combo=SimpleNamespace(currentText=lambda: "Thai"),
            lang_mapping={"Japanese": "Japanese", "Thai": "Thai"},
            image_viewer=SimpleNamespace(
                hasPhoto=lambda: True,
                get_image_array=lambda: np.zeros((10, 10, 3), dtype=np.uint8),
            ),
            blk_list=[block],
            curr_tblock=block,
            settings_page=settings,
            image_files=[],
            curr_img_idx=-1,
            image_states={},
        )
        cache = CacheManager()
        cache._get_cached_translation_for_block = MagicMock(side_effect=AssertionError("Forced translation must bypass cache"))
        pipeline = SimpleNamespace(get_selected_block=lambda: block)

        class FakeEngine:
            is_llm_engine = True
            def translate(self, blocks, _image, _context):
                blocks[0].translation = "คำแปลใหม่"

        handler = TranslationHandler(main, cache, pipeline)
        with patch("modules.translation.factory.TranslationFactory.create_engine", return_value=FakeEngine()):
            handler.translate_image(single_block=True, force_retranslate=True)

        self.assertEqual(block.translation, "คำแปลใหม่")
        cache._get_cached_translation_for_block.assert_not_called()

    def test_translation_uses_live_page_order_and_story_memory(self):
        from unittest.mock import MagicMock
        from app.projects.session import ProjectSession
        from app.projects.storage import InMemoryProjectStorage
        from modules.translation.config import TranslationConfig

        previous = SimpleNamespace(text="Earlier", translation="ก่อนหน้า", text_class="text_bubble")
        current = SimpleNamespace(text="Hello", translation="สวัสดี")
        stale_session = ProjectSession(storage=InMemoryProjectStorage())
        stale_session.add_page("stale.png")
        stale_session.story_memory = "Stale memory"
        main = SimpleNamespace(
            s_combo=SimpleNamespace(currentText=lambda: "English"),
            t_combo=SimpleNamespace(currentText=lambda: "Thai"),
            lang_mapping={"English": "English", "Thai": "Thai"},
            image_viewer=SimpleNamespace(hasPhoto=lambda: True, get_image_array=lambda: np.zeros((10, 10, 3), dtype=np.uint8)),
            blk_list=[current],
            image_files=["previous.png", "current.png"],
            image_states={"previous.png": {"blk_list": [previous]}},
            curr_img_idx=1,
            auto_story_memory="Live memory",
            session=stale_session,
            summarized_story_pages=set(),
            story_memory_updated=MagicMock(),
            story_memory_failed=MagicMock(),
        )
        handler = TranslationHandler(main, MagicMock(), MagicMock())
        handler._get_translation_config = lambda: TranslationConfig(
            auto_story_memory_enabled=True,
            translator_key="Ollama",
            continuity_enabled=True,
            previous_context_pages=1,
        )
        handler.service.translate_blocks = MagicMock()
        engine = MagicMock()
        engine.summarize_story.return_value = "Updated memory"

        with patch("modules.translation.factory.TranslationFactory.create_engine", return_value=engine):
            handler.translate_image()

        context = handler.service.translate_blocks.call_args.args[0].extra_context
        self.assertIn("ก่อนหน้า", context)
        self.assertIn("Live memory", context)
        self.assertNotIn("Stale memory", context)
        engine.summarize_story.assert_not_called()
        engine.extract_story_facts.assert_not_called()
        self.assertEqual(main.auto_story_memory, "Live memory")
        self.assertEqual(main.summarized_story_pages, set())

    def test_failed_translation_does_not_update_story_memory(self):
        block = SimpleNamespace(text="Hello", translation="Previous")
        main = SimpleNamespace(
            s_combo=SimpleNamespace(currentText=lambda: "English"),
            t_combo=SimpleNamespace(currentText=lambda: "Thai"),
            lang_mapping={"English": "English", "Thai": "Thai"},
            image_viewer=SimpleNamespace(hasPhoto=lambda: True, get_image_array=lambda: np.zeros((10, 10, 3), dtype=np.uint8)),
            blk_list=[block], image_files=["page.png"], image_states={}, curr_img_idx=0,
            settings_page=None,
        )
        handler = TranslationHandler(main, MagicMock(), MagicMock())
        handler.service.build_continuity_context = lambda **_kwargs: ""
        handler.service.translate_blocks = lambda *_args: TranslationResult(
            blocks=[block], success=False, error="Translation cancelled."
        )
        handler.service.update_story_memory_if_enabled = MagicMock()

        handler.translate_image()

        handler.service.update_story_memory_if_enabled.assert_not_called()


if __name__ == "__main__":
    unittest.main()
