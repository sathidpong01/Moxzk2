from __future__ import annotations

import collections
import enum
import logging
import os
from dataclasses import dataclass
from typing import Any, Callable, Mapping

import numpy as np
import imkit as imk

from modules.utils.textblock import TextBlock
from .page import PageId, PageState
from .storage import ProjectStorage, SqliteProjectStorage

logger = logging.getLogger(__name__)


class SessionEventType(enum.Enum):
    PAGE_ADDED = "page_added"
    PAGE_REMOVED = "page_removed"
    PAGES_REORDERED = "pages_reordered"
    PAGE_UPDATED = "page_updated"
    BLOCKS_UPDATED = "blocks_updated"
    MODIFIED = "modified"
    SAVED = "saved"
    OPENED = "opened"
    CLEARED = "cleared"


@dataclass
class SessionEvent:
    event_type: SessionEventType
    page_id: str = ""
    payload: Any = None


class ProjectSession:
    """
    Headless in-memory document model representing an active translation project.

    Encapsulates pages, text blocks, inpainting patches, image cache, and persistence
    behind a cohesive interface with zero GUI framework dependencies.
    """

    def __init__(self, storage: ProjectStorage | None = None) -> None:
        self.storage: ProjectStorage = storage or SqliteProjectStorage()
        self.project_file: str | None = None

        self.pages: list[PageState] = []
        self._page_by_id: dict[PageId, PageState] = {}
        self._page_by_path: dict[str, PageState] = {}

        self.curr_page_idx: int = 0
        self.dirty_revision: int = 0
        self._clean_revision: int = 0

        self.story_memory: str = ""
        self.summarized_story_pages: set[str] = set()
        self.project_glossary: str = ""
        self.project_memory: str = ""
        self.auto_story_memory_enabled: bool = False
        self.webtoon_mode: bool = False
        self.webtoon_view_state: dict[str, Any] = {}

        # LRU image array cache
        self._max_cached_images: int = 5
        self._image_cache: collections.OrderedDict[str, np.ndarray] = collections.OrderedDict()

        # Listeners
        self._listeners: list[Callable[[SessionEvent], None]] = []

    # Subscription / Observation
    def subscribe(self, listener: Callable[[SessionEvent], None]) -> Callable[[], None]:
        """Subscribe to session events. Returns an unsubscribe callable."""
        self._listeners.append(listener)

        def unsubscribe() -> None:
            if listener in self._listeners:
                self._listeners.remove(listener)

        return unsubscribe

    def _notify(self, event_type: SessionEventType, page_id: str = "", payload: Any = None) -> None:
        event = SessionEvent(event_type=event_type, page_id=page_id, payload=payload)
        for listener in list(self._listeners):
            try:
                listener(event)
            except Exception:
                logger.exception("Error in ProjectSession listener for %s", event_type)

    # Dirty Revision Tracking
    def is_dirty(self) -> bool:
        return self.dirty_revision != self._clean_revision

    def mark_dirty(self) -> None:
        self.dirty_revision += 1
        self._notify(SessionEventType.MODIFIED, payload={"dirty": True, "revision": self.dirty_revision})

    def mark_clean(self) -> None:
        self._clean_revision = self.dirty_revision
        self._notify(SessionEventType.MODIFIED, payload={"dirty": False, "revision": self.dirty_revision})

    @property
    def page_paths(self) -> list[str]:
        return [p.file_path for p in self.pages]

    # Page Collection Operations
    def clear(self) -> None:
        """Clear all pages and project data from session."""
        self.pages.clear()
        self._page_by_id.clear()
        self._page_by_path.clear()
        self._image_cache.clear()
        self.project_file = None
        self.curr_page_idx = 0
        self.story_memory = ""
        self.summarized_story_pages.clear()
        self.project_glossary = ""
        self.project_memory = ""
        self.mark_clean()
        self._notify(SessionEventType.CLEARED)

    def add_page(
        self,
        file_path: str,
        blk_list: list[TextBlock] | None = None,
        image: np.ndarray | None = None,
        **kwargs: Any,
    ) -> PageState:
        """Add a new page to the project."""
        norm_path = os.path.normpath(file_path)
        existing = self.get_page(norm_path)
        if existing is not None:
            if blk_list is not None:
                existing.blk_list = blk_list
            if image is not None:
                self.set_page_image(existing.page_id, image)
            return existing

        page = PageState(
            file_path=norm_path,
            blk_list=blk_list if blk_list is not None else [],
            **kwargs,
        )
        self.pages.append(page)
        self._page_by_id[page.page_id] = page
        self._page_by_path[norm_path] = page

        if image is not None:
            self.set_page_image(page.page_id, image)

        self.mark_dirty()
        self._notify(SessionEventType.PAGE_ADDED, page_id=page.page_id, payload=page)
        return page

    def add_existing_page(self, page: PageState) -> None:
        """Add an already-constructed PageState without marking dirty (used during project loading)."""
        norm_path = os.path.normpath(page.file_path) if page.file_path else page.file_path
        page.file_path = norm_path
        self.pages.append(page)
        self._page_by_id[page.page_id] = page
        if norm_path:
            self._page_by_path[norm_path] = page

    def remove_page(self, page_id_or_path: str) -> PageState | None:
        """Remove a page from the project."""
        page = self.get_page(page_id_or_path)
        if page is None:
            return None

        self.pages.remove(page)
        self._page_by_id.pop(page.page_id, None)
        self._page_by_path.pop(page.file_path, None)
        self._image_cache.pop(page.page_id, None)
        self._image_cache.pop(page.file_path, None)

        self.mark_dirty()
        self._notify(SessionEventType.PAGE_REMOVED, page_id=page.page_id, payload=page)
        return page

    def reorder_pages(self, ordered_identifiers: list[str]) -> None:
        """Reorder pages according to a list of page_ids or file_paths."""
        new_order: list[PageState] = []
        for ident in ordered_identifiers:
            page = self.get_page(ident)
            if page and page not in new_order:
                new_order.append(page)

        # Append any remaining pages that were omitted from ordered_identifiers
        for p in self.pages:
            if p not in new_order:
                new_order.append(p)

        self.pages = new_order
        self.mark_dirty()
        self._notify(SessionEventType.PAGES_REORDERED, payload=[p.page_id for p in self.pages])

    def get_page(self, page_id_or_path: str) -> PageState | None:
        """Find a PageState by either its page_id or file_path."""
        if not page_id_or_path:
            return None
        if page_id_or_path in self._page_by_id:
            return self._page_by_id[page_id_or_path]
        norm = os.path.normpath(page_id_or_path)
        if norm in self._page_by_path:
            return self._page_by_path[norm]
        for p in self.pages:
            if p.file_path == page_id_or_path or p.file_path == norm:
                return p
        return None

    def update_blocks(self, page_id_or_path: str, blocks: list[TextBlock]) -> None:
        """Update text blocks for a page."""
        page = self.get_page(page_id_or_path)
        if page is not None:
            page.blk_list = blocks
            self.mark_dirty()
            self._notify(SessionEventType.BLOCKS_UPDATED, page_id=page.page_id, payload=blocks)

    def update_page_state(self, page_id_or_path: str, **kwargs: Any) -> PageState | None:
        """Update arbitrary attributes on a PageState."""
        page = self.get_page(page_id_or_path)
        if page is not None:
            for k, v in kwargs.items():
                setattr(page, k, v)
            self.mark_dirty()
            self._notify(SessionEventType.PAGE_UPDATED, page_id=page.page_id, payload=kwargs)
        return page

    # Image Access and LRU Cache
    def get_page_image(self, page_id_or_path: str) -> np.ndarray | None:
        """Get image array for page, reading lazily from disk if not cached."""
        page = self.get_page(page_id_or_path)
        if page is None:
            return None

        # Check cache
        if self._image_cache.get(page.page_id) is not None:
            self._image_cache.move_to_end(page.page_id)
            return self._image_cache[page.page_id]

        # Load from disk
        if page.file_path:
            try:
                from app.path_materialization import ensure_path_materialized
                ensure_path_materialized(page.file_path)
                if not os.path.isfile(page.file_path):
                    return None
                rgb = imk.read_image(page.file_path)
                if rgb is not None:
                    self.set_page_image(page.page_id, rgb)
                    return rgb
            except Exception:
                logger.exception("Failed to load page image for %s", page.file_path)

        return None

    def get_cached_image(self, page_id_or_path: str) -> np.ndarray | None:
        """Get image array only if it is already in memory cache."""
        page = self.get_page(page_id_or_path)
        if page and page.page_id in self._image_cache:
            return self._image_cache[page.page_id]
        return None

    def set_page_image(self, page_id_or_path: str, image: np.ndarray) -> None:
        """Store image array in memory cache, evicting oldest if capacity reached."""
        page = self.get_page(page_id_or_path)
        cache_key = page.page_id if page else page_id_or_path

        if cache_key in self._image_cache:
            self._image_cache.move_to_end(cache_key)
        self._image_cache[cache_key] = image

        while len(self._image_cache) > self._max_cached_images:
            self._image_cache.popitem(last=False)

    # Persistence
    def open(self, file_path: str, storage: ProjectStorage | None = None) -> None:
        """Open project using the provided or default storage adapter."""
        target_storage = storage or self.storage
        target_storage.load_session(file_path, self)
        self.project_file = file_path
        self._notify(SessionEventType.OPENED, payload=file_path)

    def save(self, file_path: str | None = None) -> None:
        """Save project to file_path or current project_file."""
        target_path = file_path or self.project_file
        if not target_path:
            raise ValueError("Cannot save project without a file path.")

        self.storage.save_session(self, target_path)
        self.project_file = target_path
        self.mark_clean()
        self._notify(SessionEventType.SAVED, payload=target_path)

    # Legacy Compatibility Shims
    def legacy_image_states_shim(self) -> dict[str, PageState]:
        """Expose image_states as a mapping of path -> PageState."""
        return self._page_by_path

    def to_moxzk_shim(self) -> Any:
        """
        Create a duck-typed shim representing the attributes expected by
        save_state_to_proj_file_v2 and load_state_from_proj_file_v2.
        """
        class _MoxzkShim:
            pass

        shim = _MoxzkShim()
        shim.curr_img_idx = self.curr_page_idx
        shim.image_files = [p.file_path for p in self.pages]
        shim.image_states = {p.file_path: p.to_dict() for p in self.pages}

        # Reconstruct image_data and histories
        shim.image_data = {}
        shim.image_history = {}
        shim.in_memory_history = {}
        shim.current_history_index = {}
        shim.image_patches = {}
        shim.displayed_images = set(shim.image_files)
        shim.loaded_images = list(shim.image_files)

        for p in self.pages:
            img = self.get_cached_image(p.page_id)
            if img is not None:
                shim.image_data[p.file_path] = img
                shim.in_memory_history[p.file_path] = [img]
            else:
                shim.in_memory_history[p.file_path] = []

            shim.image_history[p.file_path] = [p.file_path] if p.file_path else []
            shim.current_history_index[p.file_path] = 0
            shim.image_patches[p.file_path] = p.patches

        shim.auto_story_memory = self.story_memory
        shim.summarized_story_pages = set(self.summarized_story_pages)
        shim.webtoon_mode = self.webtoon_mode

        class _ImageViewerShim:
            webtoon_view_state = dict(self.webtoon_view_state)

        class _SettingsShim:
            def __init__(self, parent_session):
                self._s = parent_session

            def get_llm_settings(self):
                return {
                    "project_glossary": self._s.project_glossary,
                    "project_memory": self._s.project_memory,
                    "auto_story_memory_enabled": self._s.auto_story_memory_enabled,
                    "extra_context": "",
                }

        shim.image_viewer = _ImageViewerShim()
        shim.settings_page = _SettingsShim(self)
        return shim

    def load_from_moxzk_shim(self, shim: Any, file_path: str) -> None:
        """Populate session state from shim after load_state_from_proj_file_v2."""
        # The storage loader stages saved values separately from the live settings.
        # Snapshot the fallback before clear(): the settings shim can reference self.
        llm_settings = shim.settings_page.get_llm_settings() if hasattr(shim, "settings_page") else {}
        project_glossary = getattr(shim, "_loaded_project_glossary", llm_settings.get("project_glossary", ""))
        project_memory = getattr(shim, "_loaded_project_memory", llm_settings.get("project_memory", ""))
        auto_memory_enabled = getattr(shim, "_loaded_auto_story_memory_enabled", llm_settings.get("auto_story_memory_enabled", False))
        self.clear()
        self.project_file = file_path
        self.curr_page_idx = getattr(shim, "curr_img_idx", 0)

        image_files = getattr(shim, "image_files", [])
        image_states = getattr(shim, "image_states", {})
        image_data = getattr(shim, "image_data", {})
        image_patches = getattr(shim, "image_patches", {})

        for path in image_files:
            state_dict = image_states.get(path, {})
            page = PageState.from_dict(path, state_dict)
            if path in image_patches:
                page.patches = image_patches[path]
            self.add_existing_page(page)

            if path in image_data:
                self.set_page_image(page.page_id, image_data[path])

        self.story_memory = getattr(shim, "auto_story_memory", "")
        self.summarized_story_pages = set(getattr(shim, "summarized_story_pages", set()))
        self.webtoon_mode = bool(getattr(shim, "webtoon_mode", False))

        self.project_glossary = project_glossary
        self.project_memory = project_memory
        self.auto_story_memory_enabled = auto_memory_enabled

        self.mark_clean()
