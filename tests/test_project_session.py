from __future__ import annotations

import unittest
import numpy as np

from app.projects.page import PageState, InpaintPatch
from app.projects.session import ProjectSession, SessionEventType
from app.projects.storage import InMemoryProjectStorage
from modules.utils.textblock import TextBlock


class TestProjectSession(unittest.TestCase):
    def test_sqlite_story_metadata_uses_loaded_values_over_previous_settings(self):
        import tempfile
        from pathlib import Path
        import imkit as imk
        from app.projects.project_state_v2 import close_cached_connection

        with tempfile.TemporaryDirectory() as directory:
            for enabled in (True, False):
                with self.subTest(auto_story_memory_enabled=enabled):
                    original = ProjectSession()
                    original.project_glossary = "hello -> สวัสดี # greeting"
                    original.project_memory = "Confirmed source-only note."
                    original.auto_story_memory_enabled = enabled
                    image = Path(directory) / "page.png"
                    pixels = np.zeros((3, 2, 3), dtype=np.uint8)
                    imk.write_image(str(image), pixels)
                    original.add_page(str(image), image=pixels)
                    project = Path(directory) / f"story-{enabled}.mxpr"
                    try:
                        original.save(str(project))
                        saved_bytes = project.read_bytes()
                        reopened = ProjectSession()
                        reopened.project_glossary = "stale glossary"
                        reopened.project_memory = "stale note"
                        reopened.auto_story_memory_enabled = not enabled
                        reopened.open(str(project))
                        self.assertEqual(reopened.project_glossary, original.project_glossary)
                        self.assertEqual(reopened.project_memory, original.project_memory)
                        self.assertEqual(reopened.auto_story_memory_enabled, enabled)
                        self.assertFalse(reopened.is_dirty())
                        self.assertEqual(project.read_bytes(), saved_bytes)
                    finally:
                        close_cached_connection(str(project))

    def test_sqlite_lazy_page_materializes_after_none_cache_placeholder(self):
        import tempfile
        from contextlib import ExitStack
        from pathlib import Path
        import imkit as imk
        from app.projects.project_state_v2 import close_cached_connection

        with tempfile.TemporaryDirectory() as directory, ExitStack() as cleanup:
            source=Path(directory)/"page.png"
            pixels=np.arange(4*5*3,dtype=np.uint8).reshape(4,5,3)
            imk.write_image(str(source),pixels)
            original=ProjectSession()
            original.add_page(str(source),image=pixels)
            project=Path(directory)/"project.mxpr"
            cleanup.callback(close_cached_connection,str(project))
            original.save(str(project))
            saved_bytes=project.read_bytes()
            reopened=ProjectSession()
            reopened.open(str(project))
            page=reopened.pages[0]
            self.assertFalse(Path(page.file_path).exists())
            self.assertIsNone(reopened.get_cached_image(page.page_id))
            actual=reopened.get_page_image(page.page_id)
            np.testing.assert_array_equal(actual,pixels)
            self.assertIs(reopened.get_page_image(page.page_id),actual)
            self.assertEqual(project.read_bytes(),saved_bytes)

    def test_page_state_dict_compatibility(self):
        """Verify PageState supports dict-like operations for legacy controllers."""
        state = PageState(file_path="page_01.png", source_lang="Japanese", target_lang="English")

        # Dict access
        self.assertEqual(state["source_lang"], "Japanese")
        self.assertEqual(state.get("target_lang"), "English")
        self.assertEqual(state.get("non_existent", "fallback"), "fallback")

        # Dict mutation
        state["source_lang"] = "Korean"
        self.assertEqual(state.source_lang, "Korean")
        self.assertEqual(state["source_lang"], "Korean")

        # Extra arbitrary fields
        state["custom_metric"] = 42
        self.assertEqual(state["custom_metric"], 42)
        self.assertEqual(state.get("custom_metric"), 42)

        # to_dict roundtrip
        d = state.to_dict()
        self.assertEqual(d["source_lang"], "Korean")
        self.assertEqual(d["custom_metric"], 42)
        self.assertIn("page_id", d)

    def test_session_page_addition_and_stable_id(self):
        """Verify pages get stable UUIDs and can be accessed by ID or path."""
        session = ProjectSession(storage=InMemoryProjectStorage())

        page1 = session.add_page("chapter1/p1.png")
        page2 = session.add_page("chapter1/p2.png")

        self.assertEqual(len(session.pages), 2)
        self.assertNotEqual(page1.page_id, page2.page_id)
        self.assertTrue(session.is_dirty())
        self.assertGreater(session.dirty_revision, 0)

        # Retrieve by path
        retrieved_by_path = session.get_page("chapter1/p1.png")
        self.assertIs(retrieved_by_path, page1)

        # Retrieve by ID
        retrieved_by_id = session.get_page(page1.page_id)
        self.assertIs(retrieved_by_id, page1)

    def test_session_dirty_revision_tracking(self):
        """Verify monotonic dirty revisions and mark_clean."""
        session = ProjectSession(storage=InMemoryProjectStorage())
        self.assertFalse(session.is_dirty())
        self.assertEqual(session.dirty_revision, 0)

        page = session.add_page("p1.png")
        rev_after_add = session.dirty_revision
        self.assertGreater(rev_after_add, 0)
        self.assertTrue(session.is_dirty())

        # Updating blocks bumps dirty revision
        session.update_blocks(page.page_id, [TextBlock([0, 0, 10, 10], "Hello")])
        rev_after_update = session.dirty_revision
        self.assertGreater(rev_after_update, rev_after_add)

        # Marking clean resets dirty flag but preserves revision number
        session.mark_clean()
        self.assertFalse(session.is_dirty())
        self.assertEqual(session.dirty_revision, rev_after_update)

    def test_session_in_memory_save_and_load_roundtrip(self):
        """Verify saving to InMemoryProjectStorage and restoring full state."""
        storage = InMemoryProjectStorage()
        session = ProjectSession(storage=storage)

        session.project_glossary = "Hero: ผู้กล้า"
        session.story_memory = "The hero arrives at the town."
        session.auto_story_memory_enabled = True

        blk = TextBlock([10, 20, 50, 60], "Test text", translation="ข้อความทดสอบ")
        page = session.add_page("p1.png", blk_list=[blk])
        page.brush_strokes = [{"color": "#ff0000", "size": 10}]

        fake_img = np.zeros((100, 100, 3), dtype=np.uint8)
        session.set_page_image(page.page_id, fake_img)

        project_file_path = "virtual/project1.mxpr"
        session.save(project_file_path)
        self.assertFalse(session.is_dirty())
        self.assertIn(project_file_path, storage.files)

        # Load into fresh session
        loaded_session = ProjectSession(storage=storage)
        loaded_session.open(project_file_path)

        self.assertEqual(loaded_session.project_file, project_file_path)
        self.assertEqual(loaded_session.project_glossary, "Hero: ผู้กล้า")
        self.assertEqual(loaded_session.story_memory, "The hero arrives at the town.")
        self.assertEqual(len(loaded_session.pages), 1)

        loaded_page = loaded_session.pages[0]
        self.assertTrue(loaded_page.file_path.endswith("p1.png"))
        self.assertEqual(len(loaded_page.blk_list), 1)
        self.assertEqual(loaded_page.blk_list[0].translation, "ข้อความทดสอบ")
        self.assertEqual(loaded_page.brush_strokes, [{"color": "#ff0000", "size": 10}])

        # Image cache verification
        cached_img = loaded_session.get_cached_image(loaded_page.page_id)
        self.assertIsNotNone(cached_img)
        self.assertEqual(cached_img.shape, (100, 100, 3))

    def test_session_event_notifications(self):
        """Verify event subscription receives page and block updates."""
        session = ProjectSession(storage=InMemoryProjectStorage())
        received_events: list[SessionEventType] = []

        def on_event(event):
            received_events.append(event.event_type)

        unsubscribe = session.subscribe(on_event)

        p = session.add_page("p1.png")
        self.assertIn(SessionEventType.PAGE_ADDED, received_events)

        session.update_blocks(p.page_id, [])
        self.assertIn(SessionEventType.BLOCKS_UPDATED, received_events)

        session.remove_page(p.page_id)
        self.assertIn(SessionEventType.PAGE_REMOVED, received_events)

        unsubscribe()
        received_events.clear()
        session.add_page("p2.png")
        self.assertEqual(len(received_events), 0)  # Unsubscribed

if __name__ == "__main__":
    unittest.main()
