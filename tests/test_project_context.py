import unittest
from types import SimpleNamespace

from modules.translation.project_context import (
    build_request_context,
    matching_glossary,
    parse_glossary,
)
from modules.translation.story_memory import update_story_memory
from modules.translation.llm.base import BaseLLMTranslation


class ProjectContextTests(unittest.TestCase):
    def test_story_summary_is_text_only_and_restores_translation_options(self):
        class FakeLLM(BaseLLMTranslation):
            def _perform_translation(self, user_prompt, system_prompt, image):
                self.assert_image_disabled = image is None and not self.img_as_llm_input
                assert "Hello => สวัสดี" in user_prompt
                return "Two friends met."

        engine = FakeLLM()
        engine.target_lang = "Thai"
        engine.img_as_llm_input = True
        engine.max_tokens = 5000
        engine.temperature = 1.0
        self.assertEqual(engine.summarize_story("", "Hello => สวัสดี"), "Two friends met.")
        self.assertTrue(engine.assert_image_disabled)
        self.assertTrue(engine.img_as_llm_input)
        self.assertEqual(engine.max_tokens, 5000)
        self.assertEqual(engine.temperature, 1.0)

    def test_glossary_matches_only_terms_on_current_page(self):
        entries = parse_glossary("# names\nSakura\tซากุระ\tperson\nMoon\tจันทร์")
        context = matching_glossary(entries, "SAKURA is here")
        self.assertIn("Sakura → ซากุระ (person)", context)
        self.assertNotIn("Moon", context)
        self.assertEqual(parse_glossary("Sakura -> ซากุระ # person")[0].note, "person")

    def test_glossary_rejects_incomplete_and_duplicate_entries(self):
        with self.assertRaisesRegex(ValueError, "line 1"):
            parse_glossary("Sakura")
        with self.assertRaisesRegex(ValueError, "duplicate"):
            parse_glossary("Sakura\tซากุระ\nsakura\tซากุระ")

    def test_request_context_keeps_user_rules_last_and_includes_project_memory(self):
        settings = {
            "extra_context": "Use polite Thai.",
            "project_glossary": "Sakura\tซากุระ",
            "project_memory": "The friends are searching for a shrine.",
            "continuity_enabled": True,
            "previous_context_pages": 1,
            "next_preview_pages": 0,
            "ollama": {"num_ctx": 8192},
        }
        main = SimpleNamespace(
            settings_page=SimpleNamespace(get_llm_settings=lambda: settings),
            image_files=["p1", "p2"],
            image_states={"p1": {"blk_list": [SimpleNamespace(text="Hello", translation="สวัสดี", text_class="text_bubble")]}},
            auto_story_memory="Sakura knows the shrine keeper.",
        )
        context = build_request_context(main, "p2", [SimpleNamespace(text="Sakura")])
        self.assertIn("สวัสดี", context)
        self.assertIn("Sakura → ซากุระ", context)
        self.assertIn("Sakura knows the shrine keeper.", context)
        self.assertTrue(context.endswith("User translation rules (highest priority):\nUse polite Thai."))

    def test_non_llm_translation_ignores_glossary_and_memory(self):
        main = SimpleNamespace(
            settings_page=SimpleNamespace(
                get_llm_settings=lambda: {"project_glossary": "invalid entry"}
            )
        )
        self.assertEqual(
            build_request_context(main, "", [SimpleNamespace(text="Hi")], is_llm=False),
            "",
        )

    def test_general_preferences_and_scoped_story_rules_are_separate(self):
        settings = {"general_translation_rules": "Use concise natural Thai.",
                    "extra_context": "A calls B นาย only when they are alone.",
                    "project_memory": "A and B are friends only in the first chapter."}
        main = SimpleNamespace(settings_page=SimpleNamespace(get_llm_settings=lambda: settings),
                               image_files=[], image_states={}, auto_story_memory="")
        context = build_request_context(main, "", [SimpleNamespace(text="Hello")])
        self.assertIn("General translation preferences", context)
        self.assertIn(settings["general_translation_rules"], context)
        self.assertLess(context.index(settings["general_translation_rules"]), context.index(settings["extra_context"]))
        self.assertIn("stated speaker, listener, situation", context)
        self.assertEqual(
            build_request_context(main, "", [SimpleNamespace(text="Hi")], is_llm=False),
            "",
        )

    def test_auto_memory_updates_once_after_successful_page(self):
        values = []
        failures = []
        engine = SimpleNamespace(summarize_story=lambda previous, page: f"{previous} Sakura speaks Thai".strip())
        translator = SimpleNamespace(is_llm_engine=True, engine=engine)
        main = SimpleNamespace(
            settings_page=SimpleNamespace(get_llm_settings=lambda: {"auto_story_memory_enabled": True}),
            summarized_story_pages=set(),
            auto_story_memory="",
            story_memory_updated=SimpleNamespace(emit=values.append),
            story_memory_failed=SimpleNamespace(emit=failures.append),
        )
        blocks = [SimpleNamespace(text="Hello", translation="สวัสดี")]
        update_story_memory(main, translator, "p1", blocks)
        update_story_memory(main, translator, "p1", blocks)
        self.assertEqual(values, ["Sakura speaks Thai"])
        self.assertEqual(main.summarized_story_pages, {"p1"})
        self.assertEqual(failures, [""])


    def test_cleared_memory_is_updated_as_pages_are_translated_and_flushes_last_group(self):
        from modules.translation.story_facts import memory_text
        paths = [f"p{i}" for i in range(5)]
        states = {path: {"blk_list": [SimpleNamespace(text=path, translation="old")]} for path in paths}
        calls, values = [], []
        def extract(pages, _notes):
            calls.append([page["page"] for page in pages])
            return {"facts": [{"page": p["page"], "quote": p["source"], "statement": p["source"]} for p in pages], "scene": "Scene", "uncertain": []}
        engine = SimpleNamespace(extract_story_facts=extract)
        main = SimpleNamespace(
            settings_page=SimpleNamespace(get_llm_settings=lambda: {"auto_story_memory_enabled": True}),
            image_files=paths, image_states=states, auto_story_memory="", summarized_story_pages=set(),
            story_memory_updated=SimpleNamespace(emit=values.append), story_memory_failed=SimpleNamespace(emit=lambda _: None),
            current_worker=None,
        )
        translator = SimpleNamespace(is_llm_engine=True, engine=engine)
        for index, path in enumerate(paths):
            update_story_memory(main, translator, path, states[path]["blk_list"])
            if index < 3:
                self.assertEqual(calls, [], "Memory should wait for four translated pages, not read ahead through the whole story")
            if index == 3:
                self.assertTrue(values, "Memory must reach the UI before the story finishes")
        update_story_memory(main, translator, paths[-1], states[paths[-1]]["blk_list"], flush=True)
        self.assertEqual(calls, [[1, 2, 3, 4], [5]])
        self.assertEqual(main.auto_story_memory, memory_text(paths, states))
        self.assertEqual(len(main.summarized_story_pages), 5)


if __name__ == "__main__":
    unittest.main()
