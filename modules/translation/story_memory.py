"""Update optional project memory after a successful LLM page translation."""

from __future__ import annotations

import logging
from collections.abc import Callable, Iterable

logger = logging.getLogger(__name__)


def translated_page_lines(blocks: list) -> str:
    """Snapshot dialogue that has both source text and an existing translation."""
    return "\n".join(
        f"{str(block.text).strip()} => {str(block.translation).strip()}"
        for block in blocks
        if str(getattr(block, "text", "") or "").strip()
        and str(getattr(block, "translation", "") or "").strip()
    )


def _summarize(engine, previous_memory: str, page_text: str, story_notes: str) -> str:
    if story_notes:
        summary = engine.summarize_story(previous_memory, page_text, story_notes)
    else:
        summary = engine.summarize_story(previous_memory, page_text)
    summary = summary.strip()
    if not summary:
        raise ValueError("The model returned an empty story memory.")
    if len(summary) > 2500:
        raise ValueError("The model returned a story memory over 2500 characters.")
    return summary


def rebuild_story_memory(
    engine,
    pages: Iterable[tuple[str, str]],
    story_notes: str = "",
    on_progress: Callable[[int, int], None] | None = None,
    is_cancelled: Callable[[], bool] | None = None,
) -> tuple[str, set[str]]:
    """Recompute memory in page order without changing saved translations.

    Return the complete result only after every AI summary succeeds, so callers
    can leave the existing memory untouched on failure.
    """
    translated_pages = [(path, text) for path, text in pages if text.strip()]
    memory = ""
    summarized_paths: set[str] = set()
    for index, (path, page_text) in enumerate(translated_pages, 1):
        if is_cancelled and is_cancelled():
            raise InterruptedError("Story memory rebuild cancelled.")
        memory = _summarize(engine, memory, page_text, story_notes)
        summarized_paths.add(path)
        if on_progress:
            on_progress(index, len(translated_pages))
    return memory, summarized_paths


def update_story_memory(main_page, translator, page_path, blocks, *, flush=False, config=None):
    """Adapt desktop signals to the shared checkpoint policy."""
    if not page_path or not translator.is_llm_engine:
        return
    from .config import TranslationConfig
    from .service import TranslationService
    from .processor import translation_cancelled
    def status(message, **values):
        if hasattr(main_page, "story_memory_progress"):
            translate = getattr(main_page, "tr", lambda value: value)
            main_page.story_memory_progress.emit(translate(message).format(**values))
    if config is None:
        config = TranslationConfig.from_settings(main_page.settings_page)
    if not config.auto_story_memory_enabled:
        status("Automatic story memory is off. Translations will not rebuild memory.")
        return
    states = getattr(main_page, "image_states", None)
    cancelled_operation = translation_cancelled(main_page)
    def cancelled():
        return cancelled_operation() or states is not getattr(main_page, "image_states", None)
    def updated(summary):
        main_page.story_memory_updated.emit(summary)
        main_page.story_memory_failed.emit("")
    translate = getattr(main_page, "tr", lambda value: value)
    TranslationService().update_story_memory_if_enabled(
        page_path, blocks, config, session=main_page, engine=translator.engine,
        on_updated=updated, on_failed=lambda message: main_page.story_memory_failed.emit(translate(message)),
        flush=flush, cancel_token=cancelled, on_progress=status)
