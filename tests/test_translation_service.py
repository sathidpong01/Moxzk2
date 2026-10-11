from __future__ import annotations

import unittest
from types import SimpleNamespace
from unittest.mock import MagicMock, patch
import numpy as np

from modules.translation.config import (
    TranslationConfig,
    TranslationRequest,
    TranslationResult,
)
from modules.translation.service import TranslationService
from modules.utils.textblock import TextBlock
from modules.utils.translator_utils import set_upper_case
from app.projects.session import ProjectSession
from app.projects.page import PageState
from app.projects.storage import InMemoryProjectStorage
from pipeline.cache_manager import CacheManager


class TestTranslationConfig(unittest.TestCase):
    def test_translation_case_rule_used_by_render_and_translation(self):
        blocks = [SimpleNamespace(translation="HELLO WORLD"), SimpleNamespace(translation=None)]
        set_upper_case(blocks, False)
        self.assertEqual(blocks[0].translation, "Hello world")
        self.assertIsNone(blocks[1].translation)
        set_upper_case(blocks, True)
        self.assertEqual(blocks[0].translation, "HELLO WORLD")

    def test_default_config(self):
        cfg = TranslationConfig()
        self.assertEqual(cfg.translator_key, "Ollama")
        self.assertEqual(cfg.source_lang, "Japanese")
        self.assertEqual(cfg.target_lang, "English")
        self.assertFalse(cfg.uppercase)

        llm_settings = cfg.get_llm_settings()
        self.assertIn("extra_context", llm_settings)
        self.assertIn("project_glossary", llm_settings)

    def test_from_settings_adapter(self):
        mock_settings = MagicMock()
        mock_settings.get_tool_selection.return_value = "Ollama"
        mock_settings.ui.uppercase_checkbox.isChecked.return_value = True
        mock_settings.get_llm_settings.return_value = {
            "extra_context": "Test context",
            "general_translation_rules": "Natural Thai",
            "project_glossary": "hero -> ผู้กล้า",
            "auto_story_memory_enabled": True,
        }
        mock_settings.get_ollama_settings.return_value = {"model": "qwen2.5:7b"}

        cfg = TranslationConfig.from_settings(mock_settings, source_lang="Japanese", target_lang="Thai")
        self.assertEqual(cfg.translator_key, "Ollama")
        self.assertEqual(cfg.source_lang, "Japanese")
        self.assertEqual(cfg.target_lang, "Thai")
        self.assertTrue(cfg.uppercase)
        self.assertEqual(cfg.extra_context, "Test context")
        self.assertEqual(cfg.general_translation_rules, "Natural Thai")
        self.assertEqual(cfg.project_glossary, "hero -> ผู้กล้า")
        self.assertTrue(cfg.auto_story_memory_enabled)
        self.assertEqual(cfg.model, "qwen2.5:7b")


class TestTranslationService(unittest.TestCase):
    def setUp(self):
        self.cache_mgr = CacheManager()
        self.service = TranslationService(self.cache_mgr)

    def test_build_continuity_context_with_project_session(self):
        session = ProjectSession(storage=InMemoryProjectStorage())
        session.story_memory = "Earlier the hero entered the cave."

        p1 = PageState(file_path="page1.png")
        p1.blk_list = [TextBlock([0, 0, 10, 10], text="Hello", translation="สวัสดี")]
        session.add_existing_page(p1)

        cfg = TranslationConfig(
            project_glossary="hero -> ผู้กล้า",
            project_memory="User story notes.",
            extra_context="Be vivid.",
            general_translation_rules="Natural Thai",
        )
        blocks = [TextBlock([0, 0, 10, 10], text="The Hero fights the monster.")]

        context = self.service.build_continuity_context(
            current_path="page1.png",
            session_or_pages=session,
            config=cfg,
            blocks=blocks,
            is_llm=True,
            include_nearby_pages=False,
        )

        self.assertIn("Automatic story memory", context)
        self.assertIn("Earlier the hero entered the cave.", context)
        self.assertIn("ผู้กล้า", context)
        self.assertIn("User story notes", context)
        self.assertIn("Be vivid.", context)
        self.assertIn("General translation preferences", context)
        self.assertIn("Natural Thai", context)
        self.assertIn("later relationships do not apply to earlier scenes", context)

    def test_translate_blocks_with_mock_engine_and_caching(self):
        mock_engine = MagicMock()
        mock_engine.is_llm_engine = False

        def fake_translate(blks):
            for b in blks:
                b.translation = f"Translated: {b.text}"
            return blks

        mock_engine.translate.side_effect = fake_translate

        with patch("modules.translation.factory.TranslationFactory.create_engine", return_value=mock_engine):
            cfg = TranslationConfig(translator_key="Microsoft Translator", uppercase=False)
            img = np.zeros((20, 20, 3), dtype=np.uint8)
            blks = [TextBlock([0, 0, 10, 10], text="Source 1"), TextBlock([10, 10, 20, 20], text="Source 2")]

            req = TranslationRequest(blocks=blks, image=img)
            res1 = self.service.translate_blocks(req, cfg)

            self.assertTrue(res1.success)
            self.assertFalse(res1.from_cache)
            self.assertEqual(blks[0].translation, "Translated: Source 1")
            self.assertEqual(mock_engine.translate.call_count, 1)

            # Second call on new block instances with same text and image should hit cache
            blks2 = [TextBlock([0, 0, 10, 10], text="Source 1"), TextBlock([10, 10, 20, 20], text="Source 2")]
            req2 = TranslationRequest(blocks=blks2, image=img)
            res2 = self.service.translate_blocks(req2, cfg)

            self.assertTrue(res2.success)
            self.assertTrue(res2.from_cache)
            self.assertEqual(blks2[0].translation, "Translated: Source 1")
            # Engine was NOT called a second time because cache was served
            self.assertEqual(mock_engine.translate.call_count, 1)

    def test_translate_blocks_cancellation_token(self):
        req = TranslationRequest(blocks=[TextBlock([0, 0, 10, 10], text="Source")])
        cfg = TranslationConfig()

        res = self.service.translate_blocks(req, cfg, cancel_token=lambda: True)
        self.assertFalse(res.success)
        self.assertIn("cancelled", res.error.lower())

    def test_single_block_keeps_page_source_context_without_translating_neighbors(self):
        engine = MagicMock()
        blocks = [TextBlock([0, 0, 10, 10], text="Who are you?", translation="เดิม"),
                  TextBlock([10, 10, 20, 20], text="Your brother.")]
        def translate(selected, image, context):
            self.assertEqual(selected, [blocks[1]])
            self.assertIn("Who are you?", context)
            self.assertIn("Your brother.", context)
            selected[0].translation = "พี่ชายของนายไง"
        engine.translate.side_effect = translate
        request = TranslationRequest(blocks=blocks, single_block_index=1, force_retranslate=True)
        with patch("modules.translation.service.TranslationFactory.create_engine", return_value=engine):
            result = self.service.translate_blocks(request, TranslationConfig(translator_key="Ollama"))
        self.assertTrue(result.success)
        self.assertEqual(blocks[0].translation, "เดิม")
        self.assertEqual(blocks[1].translation, "พี่ชายของนายไง")

    def test_prompt_version_prevents_reusing_old_translation_cache(self):
        image = np.zeros((20, 20, 3), dtype=np.uint8)
        with patch("modules.translation.base.TRANSLATION_PROMPT_VERSION", "old"):
            old_key = self.service.cache_manager._get_translation_cache_key(image, "English", "Thai", "Ollama", "")
        with patch("modules.translation.base.TRANSLATION_PROMPT_VERSION", "new"):
            new_key = self.service.cache_manager._get_translation_cache_key(image, "English", "Thai", "Ollama", "")
        self.assertNotEqual(old_key, new_key)

    def test_update_story_memory_if_enabled(self):
        session = ProjectSession(storage=InMemoryProjectStorage())
        cfg = TranslationConfig(auto_story_memory_enabled=True, project_memory="Notes")

        mock_engine = MagicMock(spec=["summarize_story"])
        mock_engine.summarize_story.return_value = "The journey begins."

        updated_callback = MagicMock()

        blks = [TextBlock([0, 0, 10, 10], text="Hello", translation="สวัสดี")]
        summary = self.service.update_story_memory_if_enabled(
            page_path="ch1/01.png",
            blocks=blks,
            config=cfg,
            session=session,
            engine=mock_engine,
            on_updated=updated_callback,
        )

        self.assertEqual(summary, "The journey begins.")
        self.assertEqual(session.story_memory, "The journey begins.")
        self.assertIn("ch1/01.png", session.summarized_story_pages)
        updated_callback.assert_called_once_with("The journey begins.")

        # Calling again for same page should be skipped
        summary2 = self.service.update_story_memory_if_enabled(
            page_path="ch1/01.png",
            blocks=blks,
            config=cfg,
            session=session,
            engine=mock_engine,
        )
        self.assertEqual(summary2, "The journey begins.")
        # summarize_story was only called once
        self.assertEqual(mock_engine.summarize_story.call_count, 1)


if __name__ == "__main__":
    unittest.main()
