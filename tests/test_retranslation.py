import unittest
from types import SimpleNamespace
from unittest.mock import MagicMock, patch

import numpy as np
from PySide6.QtGui import QUndoStack

from app.ui.commands.translation import RetranslateBlocksCommand
from controller import Moxzk
from pipeline.cache_manager import CacheManager
from pipeline.translation_handler import TranslationHandler
from modules.translation.config import TranslationResult
from app.controllers.manual_workflow import ManualWorkflowController


class RetranslationTests(unittest.TestCase):
    def test_translation_completion_refreshes_selected_rectangle(self):
        from unittest.mock import MagicMock

        rect = MagicMock()
        mapped = rect.mapRectToScene.return_value
        main = MagicMock()
        main.loading.isVisible.return_value = False
        main.image_files = []
        main.blk_list = [SimpleNamespace(text="Hello", translation="")]
        main.t_combo.currentText.return_value = "Thai"
        main.lang_mapping = {"Thai": "Thai"}
        main.webtoon_mode = False
        main.image_viewer.selected_rect = rect
        main.pipeline.translate_image.side_effect = lambda *_args: setattr(
            main.blk_list[0], "translation", "สวัสดี"
        )
        main.run_threaded.side_effect = lambda task, _ready, _error, finished: (task(), finished())
        workflow = ManualWorkflowController(main)
        workflow._selected_page_paths = lambda: []
        workflow.update_translated_text_items = MagicMock()
        with patch("app.controllers.manual_workflow.validate_translator", return_value=True):
            workflow.translate_image(single_block=True)
        main.rect_item_ctrl.handle_rectangle_selection.assert_called_once_with(mapped)

    def test_retranslate_page_button_requires_translation_on_current_page(self):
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
        )

        Moxzk.refresh_retranslate_page_button(owner)
        self.assertFalse(button.enabled)

        owner.image_states["page.png"]["blk_list"] = [
            SimpleNamespace(translation="คำแปล")
        ]
        Moxzk.refresh_retranslate_page_button(owner)
        self.assertTrue(button.enabled)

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
        workflow = SimpleNamespace(update_translated_text_items=lambda _single: None)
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
        block = SimpleNamespace(text="原文", translation="คำแปลเดิม")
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
        cache = SimpleNamespace(
            _get_translation_cache_key=lambda *args: tuple(args[1:]),
            update_translation_cache_for_block=lambda *_args: None,
        )
        pipeline = SimpleNamespace(get_selected_block=lambda: block)

        class FakeTranslator:
            def __init__(self, *_args):
                pass

            def translate(self, blocks, _image, _context):
                blocks[0].translation = "คำแปลใหม่"

        handler = TranslationHandler(main, cache, pipeline)
        with patch("pipeline.translation_handler.Translator", FakeTranslator):
            handler.translate_image(single_block=True, force_retranslate=True)

        self.assertEqual(block.translation, "คำแปลใหม่")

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
        engine.summarize_story.assert_called_once()
        self.assertEqual(engine.summarize_story.call_args.args[0], "Live memory")
        self.assertEqual(main.auto_story_memory, "Updated memory")
        self.assertEqual(main.summarized_story_pages, {"current.png"})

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
