from __future__ import annotations

import unittest
import numpy as np

from app.projects.page import PageState, InpaintPatch
from app.projects.session import ProjectSession, SessionEventType
from app.projects.storage import InMemoryProjectStorage
from modules.utils.textblock import TextBlock


class TestProjectSession(unittest.TestCase):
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

    def test_qt_adapter_signals(self):
        """Verify QtProjectSessionAdapter bridges session events to Qt signals."""
        from PySide6.QtCore import QCoreApplication
        from app.projects.qt_adapter import QtProjectSessionAdapter

        app = QCoreApplication.instance() or QCoreApplication([])
        session = ProjectSession(storage=InMemoryProjectStorage())
        adapter = QtProjectSessionAdapter(session)
        adapter.set_autosave_enabled(False)

        signals_received = []
        adapter.page_added.connect(lambda pid: signals_received.append(("page_added", pid)))
        adapter.dirty_state_changed.connect(lambda dirty, rev: signals_received.append(("dirty", dirty, rev)))

        page = session.add_page("p1.png")
        self.assertTrue(any(item[0] == "page_added" and item[1] == page.page_id for item in signals_received))
        self.assertTrue(any(item[0] == "dirty" and item[1] is True for item in signals_received))
        adapter.close()


if __name__ == "__main__":
    unittest.main()
