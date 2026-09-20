"""Update optional project memory after a successful LLM page translation."""

from __future__ import annotations

import logging

logger = logging.getLogger(__name__)


def update_story_memory(main_page, translator, page_path: str, blocks: list) -> None:
    if not page_path or not translator.is_llm_engine:
        return
    if not main_page.settings_page.get_llm_settings().get("auto_story_memory_enabled", False):
        return
    if page_path in main_page.summarized_story_pages:
        return
    page_lines = [
        f"{str(block.text).strip()} => {str(block.translation).strip()}"
        for block in blocks
        if str(getattr(block, "text", "") or "").strip()
        and str(getattr(block, "translation", "") or "").strip()
    ]
    if not page_lines:
        return
    try:
        summary = translator.engine.summarize_story(
            main_page.auto_story_memory,
            "\n".join(page_lines),
        ).strip()
        if not summary:
            raise ValueError("The model returned an empty story memory.")
        if len(summary) > 2500:
            raise ValueError("The model returned a story memory over 2500 characters.")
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
