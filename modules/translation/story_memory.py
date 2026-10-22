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


def update_story_memory(main_page, translator, page_path: str, blocks: list, *, flush=False) -> None:
    if not page_path or not translator.is_llm_engine:
        return
    def status(message, **values):
        if hasattr(main_page, "story_memory_progress"):
            translate = getattr(main_page, "tr", lambda text: text)
            main_page.story_memory_progress.emit(translate(message).format(**values))

    if not main_page.settings_page.get_llm_settings().get("auto_story_memory_enabled", False):
        status("Automatic story memory is off. Translations will not rebuild memory.")
        return
    if hasattr(translator.engine, "extract_story_facts") and hasattr(main_page, "image_states"):
        from .story_facts import checkpoint, memory_text, source_lines, digest, VERSION, INTERVAL
        paths = tuple(main_page.image_files)
        states = main_page.image_states
        generation = getattr(main_page, '_project_generation', 0)
        worker = getattr(main_page, 'current_worker', None)
        def cancelled():
            return (bool(worker and worker.is_cancelled) or
                    generation != getattr(main_page, '_project_generation', 0) or
                    paths != tuple(main_page.image_files) or states is not main_page.image_states)
        processed_paths = paths[:paths.index(page_path) + 1] if page_path in paths else paths
        pending = 0
        for path in processed_paths:
            state = main_page.image_states.get(path, {})
            source = source_lines(state.get("blk_list", []))
            record = state.get("story_facts", {})
            if source and (record.get("version") != VERSION or record.get("digest") != digest(source)):
                pending += 1
        def committed(_summary):
            main_page.auto_story_memory = memory_text(paths, main_page.image_states)
            main_page.summarized_story_pages = {
                path for path in paths if main_page.image_states.get(path, {}).get("story_facts")}
            main_page.story_memory_updated.emit(main_page.auto_story_memory)
            main_page.story_memory_failed.emit("")
            status("Story memory updated: {count} source pages.", count=len(main_page.summarized_story_pages))
        if pending and (flush or pending >= INTERVAL):
            status("Updating story memory: {count} source pages pending...", count=pending)
        elif pending:
            status("Story memory waiting: {count}/{total} source pages for the next checkpoint.", count=pending, total=INTERVAL)
        try:
            checkpoint(translator.engine, processed_paths, main_page.image_states,
                       main_page.settings_page.get_llm_settings().get("project_memory", "").strip(),
                       flush=flush, on_checkpoint=committed,
                       is_cancelled=cancelled)
        except InterruptedError:
            status("Story memory update cancelled. Completed checkpoints were kept.")
        except Exception:
            logger.exception("Could not update source-backed story memory")
            translate = getattr(main_page, "tr", lambda text: text)
            main_page.story_memory_failed.emit(translate("Story memory update failed. Completed translations were kept; pending source pages will be retried."))
            return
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
