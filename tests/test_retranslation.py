import unittest
from types import SimpleNamespace
from unittest.mock import patch

import numpy as np
from PySide6.QtGui import QUndoStack

from app.ui.commands.translation import RetranslateBlocksCommand
from controller import Moxzk
from pipeline.cache_manager import CacheManager
from pipeline.translation_handler import TranslationHandler


class RetranslationTests(unittest.TestCase):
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


if __name__ == "__main__":
    unittest.main()
