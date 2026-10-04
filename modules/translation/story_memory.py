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


def update_story_memory(main_page, translator, page_path: str, blocks: list) -> None:
    if not page_path or not translator.is_llm_engine:
        return
    if not main_page.settings_page.get_llm_settings().get("auto_story_memory_enabled", False):
        return
    if hasattr(translator.engine, "extract_story_facts") and hasattr(main_page, "image_states"):
        from .story_facts import checkpoint
        try:
            summary = checkpoint(translator.engine, main_page.image_files, main_page.image_states,
                                 main_page.settings_page.get_llm_settings().get("project_memory", "").strip())
        except Exception:
            logger.exception("Could not update source-backed story memory")
            main_page.story_memory_failed.emit("Story memory update failed. Saved translations are unchanged; pending source pages will be retried.")
            return
        if summary is not None:
            main_page.auto_story_memory = summary
            main_page.summarized_story_pages = {
                path for path in main_page.image_files if main_page.image_states.get(path, {}).get("story_facts")}
            main_page.story_memory_updated.emit(summary)
            main_page.story_memory_failed.emit("")
        return
    if page_path in main_page.summarized_story_pages:
        return
    page_lines = translated_page_lines(blocks)
    if not page_lines:
        return
    try:
        summary = _summarize(
            translator.engine,
            main_page.auto_story_memory,
            page_lines,
            main_page.settings_page.get_llm_settings().get("project_memory", "").strip(),
        )
    except Exception:
        logger.exception("Could not update story memory for %s", page_path)
        main_page.story_memory_failed.emit(
            "Automatic story memory could not be updated. Translation was saved; see the log."
        )
        return
    main_page.auto_story_memory = summary
    main_page.summarized_story_pages.add(page_path)
    main_page.story_memory_updated.emit(summary)
    main_page.story_memory_failed.emit("")
