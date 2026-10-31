import unittest
from types import SimpleNamespace
from unittest.mock import patch

from controller import Moxzk
from modules.translation.story_memory import rebuild_story_memory, translated_page_lines


class StoryMemoryRebuildTests(unittest.TestCase):
    def test_rebuild_uses_saved_pages_in_order_and_user_notes(self):
        calls = []

        def summarize(previous, page, notes):
            calls.append((previous, page, notes))
            return f"{previous} {page}".strip()

        pages = [
            ("p1", "hello => สวัสดี"),
            ("p2", ""),
            ("p3", "I => ผม"),
        ]
        progress = []
        memory, summarized = rebuild_story_memory(
            SimpleNamespace(summarize_story=summarize), pages,
            "The protagonist uses ผม", lambda current, total: progress.append((current, total)),
        )

        self.assertEqual(summarized, {"p1", "p3"})
        self.assertEqual(memory, "hello => สวัสดี I => ผม")
        self.assertEqual(calls[0], ("", "hello => สวัสดี", "The protagonist uses ผม"))
        self.assertEqual(calls[1][0], "hello => สวัสดี")
        self.assertEqual(progress, [(1, 2), (2, 2)])

    def test_rebuild_failure_does_not_change_saved_translations(self):
        blocks = [SimpleNamespace(text="I", translation="ผม")]
        original = blocks[0].translation

        def summarize(previous, page):
            if previous:
                raise RuntimeError("model unavailable")
            return "First page"

        with self.assertRaisesRegex(RuntimeError, "model unavailable"):
            rebuild_story_memory(
                SimpleNamespace(summarize_story=summarize),
                [("p1", translated_page_lines(blocks)), ("p2", "Next => ถัดไป")],
            )
        self.assertEqual(blocks[0].translation, original)

    def test_rebuild_stops_between_pages_when_cancelled(self):
        completed = []
        engine = SimpleNamespace(summarize_story=lambda _previous, page: completed.append(page) or page)
        with self.assertRaises(InterruptedError):
            rebuild_story_memory(
                engine, [("p1", "First"), ("p2", "Second")],
                is_cancelled=lambda: bool(completed),
            )
        self.assertEqual(completed, ["First"])

    def test_project_rebuild_updates_memory_only_after_complete_success(self):
        class Status:
            text = ""

            def setText(self, value):
                self.text = value

        class Button:
            enabled = True

            def setEnabled(self, value):
                self.enabled = value

        class Loading:
            visible = False

            def isHidden(self):
                return not self.visible

            def setVisible(self, value):
                self.visible = value

        status = Status()
        button = Button()
        updates = []
        owner = SimpleNamespace(
            image_files=["p1", "p2"],
            image_states={
                "p1": {"blk_list": [SimpleNamespace(text="I", translation="ผม")],
                       "source_lang": "Japanese", "target_lang": "Thai"},
                "p2": {"blk_list": [SimpleNamespace(text="Hello", translation="สวัสดี")]},
            },
            loading=Loading(),
            _batch_active=False,
            task_runner_ctrl=SimpleNamespace(is_processing_queue=False),
            pipeline=SimpleNamespace(batch_processor=SimpleNamespace(_reviewed_inputs={})),
            image_ctrl=SimpleNamespace(save_current_image_state=lambda: None),
            text_ctrl=SimpleNamespace(_commit_pending_text_command=lambda: None),
            settings_page=SimpleNamespace(get_llm_settings=lambda: {"project_memory": "Male protagonist"}),
            project_file="book.mxpr",
            _dirty_revision=1,
            auto_story_memory="old memory",
            summarized_story_pages={"p1"},
            context_panel=SimpleNamespace(
                rebuild_memory=button, retranslate_pages=Button(), story_memory_status=status
            ),
            translate_button=Button(),
            retranslate_page_button=Button(),
            disable_hbutton_group=lambda: None,
            enable_hbutton_group=lambda: None,
            refresh_retranslate_page_button=lambda: None,
            current_worker=None,
            story_memory_rebuild_progress=SimpleNamespace(emit=lambda *_: None),
            story_memory_updated=SimpleNamespace(emit=updates.append),
            tr=lambda text: text,
        )

        def run_threaded(work, on_result, on_error, on_finish):
            try:
                on_result(work())
            except Exception as exc:
                on_error((type(exc), exc, ""))
            finally:
                on_finish()

        owner.run_threaded = run_threaded
        engine = SimpleNamespace(summarize_story=lambda previous, page, notes: f"{previous} {page}".strip())
        with patch("controller.Translator", return_value=SimpleNamespace(is_llm_engine=True, engine=engine)):
            Moxzk.rebuild_project_story_memory(owner)

        self.assertEqual(owner.auto_story_memory, "I => ผม Hello => สวัสดี")
        self.assertEqual(owner.summarized_story_pages, {"p1", "p2"})
        self.assertEqual(updates, [owner.auto_story_memory])
        self.assertTrue(button.enabled)

        owner.auto_story_memory = "safe memory"
        owner.summarized_story_pages = {"p1"}
        failing_engine = SimpleNamespace(summarize_story=lambda *_: (_ for _ in ()).throw(RuntimeError("offline")))
        with patch("controller.Translator", return_value=SimpleNamespace(is_llm_engine=True, engine=failing_engine)):
            Moxzk.rebuild_project_story_memory(owner)
        self.assertEqual(owner.auto_story_memory, "safe memory")
        self.assertEqual(owner.summarized_story_pages, {"p1"})
        self.assertIn("offline", status.text)


if __name__ == "__main__":
    unittest.main()
