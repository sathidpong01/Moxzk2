from __future__ import annotations

import copy
import logging
import os
import sqlite3
import tempfile
import threading
from abc import ABC, abstractmethod
from typing import TYPE_CHECKING, Any

import msgpack

from .page import PageState
from .parsers import ProjectDecoder, ProjectEncoder, ensure_string_keys

if TYPE_CHECKING:
    from .session import ProjectSession

logger = logging.getLogger(__name__)


class ProjectStorage(ABC):
    """Abstract storage adapter interface for ProjectSession persistence."""

    @abstractmethod
    def save_session(self, session: ProjectSession, file_path: str) -> None:
        """Persist a ProjectSession to storage at file_path."""
        pass

    @abstractmethod
    def load_session(self, file_path: str, session: ProjectSession) -> None:
        """Load project data from file_path into session."""
        pass


class InMemoryProjectStorage(ProjectStorage):
    """Zero-disk in-memory storage adapter for fast headless unit testing."""

    def __init__(self) -> None:
        self.files: dict[str, dict[str, Any]] = {}
        self.blobs: dict[str, bytes] = {}

    def save_session(self, session: ProjectSession, file_path: str) -> None:
        pages_data = [copy.deepcopy(page.to_dict()) for page in session.pages]
        images_data = {}
        for page in session.pages:
            img = session.get_cached_image(page.page_id)
            if img is not None:
                images_data[page.page_id] = img.copy()

        self.files[file_path] = {
            "pages": pages_data,
            "images": images_data,
            "story_memory": session.story_memory,
            "summarized_story_pages": set(session.summarized_story_pages),
            "project_glossary": session.project_glossary,
            "project_memory": session.project_memory,
            "webtoon_mode": session.webtoon_mode,
            "webtoon_view_state": copy.deepcopy(session.webtoon_view_state),
            "dirty_revision": session.dirty_revision,
        }

    def load_session(self, file_path: str, session: ProjectSession) -> None:
        if file_path not in self.files:
            raise FileNotFoundError(f"In-memory project file not found: {file_path}")
        data = self.files[file_path]

        session.clear()
        session.story_memory = data.get("story_memory", "")
        session.summarized_story_pages = set(data.get("summarized_story_pages", set()))
        session.project_glossary = data.get("project_glossary", "")
        session.project_memory = data.get("project_memory", "")
        session.webtoon_mode = bool(data.get("webtoon_mode", False))
        session.webtoon_view_state = dict(data.get("webtoon_view_state", {}))
        session.project_file = file_path

        for page_dict in data.get("pages", []):
            fpath = page_dict.get("file_path", "")
            page = PageState.from_dict(fpath, page_dict)
            session.add_existing_page(page)

        for page_id, img in data.get("images", {}).items():
            session.set_page_image(page_id, img)

        session.mark_clean()


class SqliteProjectStorage(ProjectStorage):
    """
    Production storage adapter for SQLite v2 (.mxpr) container format.
    Delegates to the optimized SQLite schema and lazy blob materialization.
    """

    def save_session(self, session: ProjectSession, file_path: str) -> None:
        from .project_state_v2 import save_state_to_proj_file_v2

        # Create a shim object matching the interface expected by save_state_to_proj_file_v2
        save_state_to_proj_file_v2(session.to_moxzk_shim(), file_path)

    def load_session(self, file_path: str, session: ProjectSession) -> None:
        from .project_state_v2 import load_state_from_proj_file_v2

        shim = session.to_moxzk_shim()
        load_state_from_proj_file_v2(shim, file_path)
        session.load_from_moxzk_shim(shim, file_path)
