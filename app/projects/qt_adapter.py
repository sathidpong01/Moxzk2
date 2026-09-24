from __future__ import annotations

import logging
from typing import TYPE_CHECKING

from PySide6 import QtCore

from .session import SessionEvent, SessionEventType

if TYPE_CHECKING:
    from .session import ProjectSession

logger = logging.getLogger(__name__)


class QtProjectSessionAdapter(QtCore.QObject):
    """
    Qt Adapter bridging the headless ProjectSession domain model to PySide6 Qt GUI.

    Listens to pure Python events from ProjectSession and emits Qt signals,
    and manages the debounced autosave timer without cluttering the session model.
    """

    page_added = QtCore.Signal(str)  # page_id
    page_removed = QtCore.Signal(str)  # page_id
    pages_reordered = QtCore.Signal(list)  # list[str] page_ids
    page_updated = QtCore.Signal(str)  # page_id
    blocks_updated = QtCore.Signal(str)  # page_id
    dirty_state_changed = QtCore.Signal(bool, int)  # is_dirty, revision
    project_saved = QtCore.Signal(str)  # file_path
    project_opened = QtCore.Signal(str)  # file_path
    autosave_triggered = QtCore.Signal()

    def __init__(self, session: ProjectSession, parent: QtCore.QObject | None = None) -> None:
        super().__init__(parent)
        self.session = session

        # Debounced realtime autosave timer (800ms)
        self._realtime_autosave_timer = QtCore.QTimer(self)
        self._realtime_autosave_timer.setSingleShot(True)
        self._realtime_autosave_timer.setInterval(800)
        self._realtime_autosave_timer.timeout.connect(self._on_realtime_autosave_timeout)
        self._autosave_enabled: bool = True

        # Subscribe to headless session events
        self._unsubscribe = self.session.subscribe(self._on_session_event)

    def set_autosave_enabled(self, enabled: bool) -> None:
        self._autosave_enabled = enabled
        if not enabled:
            self._realtime_autosave_timer.stop()

    def _on_session_event(self, event: SessionEvent) -> None:
        """Translate Python SessionEvent to corresponding Qt Signal on main thread."""
        t = event.event_type

        if t == SessionEventType.PAGE_ADDED:
            self.page_added.emit(event.page_id)
        elif t == SessionEventType.PAGE_REMOVED:
            self.page_removed.emit(event.page_id)
        elif t == SessionEventType.PAGES_REORDERED:
            self.pages_reordered.emit(event.payload or [])
        elif t == SessionEventType.PAGE_UPDATED:
            self.page_updated.emit(event.page_id)
        elif t == SessionEventType.BLOCKS_UPDATED:
            self.blocks_updated.emit(event.page_id)
        elif t == SessionEventType.SAVED:
            self.project_saved.emit(event.payload or "")
        elif t == SessionEventType.OPENED:
            self.project_opened.emit(event.payload or "")

        # Handle dirty state notification and trigger debounced autosave
        if t in {
            SessionEventType.PAGE_ADDED,
            SessionEventType.PAGE_REMOVED,
            SessionEventType.PAGES_REORDERED,
            SessionEventType.PAGE_UPDATED,
            SessionEventType.BLOCKS_UPDATED,
            SessionEventType.MODIFIED,
        }:
            is_dirty = self.session.is_dirty()
            self.dirty_state_changed.emit(is_dirty, self.session.dirty_revision)

            if is_dirty and self._autosave_enabled and self.session.project_file:
                # Retrigger 800ms debounced autosave timer
                self._realtime_autosave_timer.start()

    def _on_realtime_autosave_timeout(self) -> None:
        """Execute autosave when debounced timer expires."""
        if not self._autosave_enabled or not self.session.is_dirty() or not self.session.project_file:
            return

        try:
            self.autosave_triggered.emit()
            self.session.save()
            logger.info("Realtime autosave completed for %s", self.session.project_file)
        except Exception:
            logger.exception("Failed realtime autosave for %s", self.session.project_file)

    def close(self) -> None:
        """Clean up subscription and timers."""
        self._realtime_autosave_timer.stop()
        if self._unsubscribe:
            self._unsubscribe()
            self._unsubscribe = None
