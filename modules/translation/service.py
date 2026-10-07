from __future__ import annotations

import logging
import json
from typing import Any, Callable, Sequence
import numpy as np

from modules.utils.textblock import TextBlock
from modules.utils.translator_utils import set_upper_case
from modules.translation.config import TranslationConfig, TranslationRequest, TranslationResult
from modules.translation.factory import TranslationFactory
from modules.translation.project_context import matching_glossary, parse_glossary
from modules.translation.story_context import build_story_continuity_context
from modules.translation.story_memory import translated_page_lines, _summarize
from pipeline.cache_manager import CacheManager
from app.projects.session import ProjectSession

logger = logging.getLogger(__name__)


class TranslationService:
    """
    Headless domain service coordinating dialogue translation, LLM prompt synthesis,
    glossary matching, story context aggregation, and cache management.

    Zero PySide6 GUI dependencies.
    """

    def __init__(self, cache_manager: CacheManager | None = None) -> None:
        self.cache_manager = cache_manager or CacheManager()

    def build_continuity_context(
        self,
        current_path: str,
        session_or_pages: Any,
        config: TranslationConfig,
        blocks: list[TextBlock],
        is_llm: bool = True,
        include_nearby_pages: bool = True,
    ) -> str:
        """
        Build LLM prompt context using ProjectSession or legacy page states,
        glossary matching, and story memory. Pure function with zero GUI coupling.
        """
        if not is_llm:
            return ""

        manual = config.extra_context.strip()
        story = ""

        # Extract page metadata from ProjectSession or legacy dicts
        image_files: list[str] = []
        image_states: dict[str, Any] = {}
        session_story_memory = ""

        if isinstance(session_or_pages, ProjectSession):
            image_files = session_or_pages.page_paths
            for page in session_or_pages.pages:
                image_states[page.file_path] = page.to_dict()
            session_story_memory = session_or_pages.story_memory
        elif hasattr(session_or_pages, "image_files") and hasattr(session_or_pages, "image_states"):
            image_files = session_or_pages.image_files
            image_states = session_or_pages.image_states
            session_story_memory = getattr(session_or_pages, "auto_story_memory", "")
            if any(state.get("story_facts") for state in image_states.values()):
                from .story_facts import memory_text
                session_story_memory = memory_text(image_files, image_states)

        if include_nearby_pages and current_path and image_files:
            max_chars = max(
                1000,
                min(12000, int(config.ollama_settings.get("num_ctx", 8192)) * 3 // 4),
            )
            llm_settings = config.get_llm_settings()
            story = build_story_continuity_context(
                current_path,
                image_files,
                image_states,
                llm_settings,
                max_chars=max_chars,
            )

        # Glossary matching
        if any(state.get("story_facts") for state in image_states.values()):
            from .story_facts import memory_text
            session_story_memory = memory_text(image_files, image_states)
        terms = ""
        if config.project_glossary.strip():
            try:
                entries = parse_glossary(config.project_glossary)
                source_corpus = "\n".join(str(getattr(b, "text", "") or "") for b in blocks)
                terms = matching_glossary(entries, source_corpus)
            except Exception as e:
                logger.warning("Error parsing glossary in TranslationService: %s", e)

        automatic_memory = session_story_memory.strip()
        from .story_facts import memory_context
        automatic_memory = memory_context(automatic_memory, blocks)
        user_memory = config.project_memory.strip()

        parts = []
        if automatic_memory:
            parts.append("Automatic story memory (context only; do not translate it):\n" + automatic_memory)
        if story:
            parts.append(story)
        if terms:
            parts.append(terms)
        if user_memory:
            parts.append("User story notes (preferred over automatic memory; do not translate them):\n" + user_memory)
        if manual:
            parts.append("User translation rules (highest priority):\n" + manual)

        return "\n\n".join(parts)

    def translate_blocks(
        self,
        request: TranslationRequest,
        config: TranslationConfig,
        cancel_token: Callable[[], bool] | None = None,
    ) -> TranslationResult:
        """
        Execute translation for requested blocks with caching and cancellation.
        """
        if cancel_token and cancel_token():
            return TranslationResult(blocks=request.blocks, success=False, error="Translation cancelled.")

        if not request.blocks:
            return TranslationResult(blocks=[], success=True)

        engine = TranslationFactory.create_engine(
            settings=config,
            source_lang=config.source_lang,
            target_lang=config.target_lang,
            translator_key=config.translator_key,
        )

        is_llm = getattr(engine, "is_llm_engine", False) or any(
            ident in config.translator_key for ident in TranslationFactory.LLM_ENGINE_IDENTIFIERS
        )

        extra_context = request.extra_context
        if is_llm and request.single_block_index is not None and len(request.blocks) > 1:
            extra_context += (
                "\nCurrent page source dialogue (reference only; translate only the requested block):\n"
                + json.dumps([str(getattr(block, "text", "") or "") for block in request.blocks], ensure_ascii=False)
            )

        cache_key = None
        if request.image is not None and request.image.size > 0:
            model_key = config.model or config.ollama_settings.get("model", "")
            cache_key = self.cache_manager._get_translation_cache_key(
                image=request.image,
                source_lang=config.source_lang,
                target_lang=config.target_lang,
                translator_key=config.translator_key,
                extra_context=extra_context,
                model_key=model_key,
                image_input_enabled=config.image_input_enabled,
            )

        # Single block mode
        if request.single_block_index is not None:
            idx = request.single_block_index
            if 0 <= idx < len(request.blocks):
                target_blk = request.blocks[idx]
                if not request.force_retranslate and getattr(target_blk, "translation", "").strip():
                    return TranslationResult(blocks=request.blocks, success=True, from_cache=True)

                if cache_key and not request.force_retranslate:
                    cached = self.cache_manager._get_cached_translation_for_block(cache_key, target_blk)
                    if cached is not None:
                        target_blk.translation = cached
                        set_upper_case([target_blk], config.uppercase)
                        return TranslationResult(blocks=request.blocks, success=True, from_cache=True)

                # Execute translation for single block
                if is_llm:
                    engine.translate([target_blk], request.image, extra_context)
                    from .story_facts import mark_generated
                    mark_generated([target_blk])
                else:
                    engine.translate([target_blk])

                if cache_key:
                    self.cache_manager.update_translation_cache_for_block(cache_key, target_blk)

                set_upper_case([target_blk], config.uppercase)
                return TranslationResult(blocks=request.blocks, success=True, from_cache=False)

        # Full page mode
        if cache_key and not request.force_retranslate:
            if self.cache_manager._can_serve_all_blocks_from_translation_cache(cache_key, request.blocks):
                self.cache_manager._apply_cached_translations_to_blocks(cache_key, request.blocks)
                set_upper_case(request.blocks, config.uppercase)
                return TranslationResult(blocks=request.blocks, success=True, from_cache=True)

        if cancel_token and cancel_token():
            return TranslationResult(blocks=request.blocks, success=False, error="Translation cancelled.")

        # Translate all blocks
        if is_llm:
            engine.translate(request.blocks, request.image, request.extra_context)
            from .story_facts import mark_generated
            mark_generated(request.blocks)
        else:
            engine.translate(request.blocks)

        if cache_key:
            self.cache_manager._cache_translation_results(cache_key, request.blocks)

        set_upper_case(request.blocks, config.uppercase)
        return TranslationResult(blocks=request.blocks, success=True, from_cache=False)

    def update_story_memory_if_enabled(
        self,
        page_path: str,
        blocks: list[TextBlock],
        config: TranslationConfig,
        session: Any | None = None,
        engine: Any = None,
        on_updated: Callable[[str], None] | None = None,
        on_failed: Callable[[str], None] | None = None,
    ) -> str | None:
        """Update story memory through a state with story_memory and summarized_story_pages."""
        if not page_path or not config.auto_story_memory_enabled:
            return None

        # Check if already summarized in session
        if session is not None and not isinstance(session, ProjectSession) and not hasattr(session, "image_states") and page_path in session.summarized_story_pages:
            return session.story_memory

        page_lines = translated_page_lines(blocks)
        if not page_lines:
            return None

        if engine is None:
            engine = TranslationFactory.create_engine(
                settings=config,
                source_lang=config.source_lang,
                target_lang=config.target_lang,
                translator_key=config.translator_key,
            )

        if not getattr(engine, "summarize_story", None):
            return None

        if hasattr(engine, "extract_story_facts") and (hasattr(session, "image_states") or isinstance(session, ProjectSession)):
            from .story_facts import checkpoint, memory_text
            paths = session.page_paths if isinstance(session, ProjectSession) else session.image_files
            states = {page.file_path: page for page in session.pages} if isinstance(session, ProjectSession) else session.image_states
            processed_paths = paths[:paths.index(page_path) + 1] if page_path in paths else paths
            def committed(_summary):
                summary = memory_text(paths, states)
                if isinstance(session, ProjectSession):
                    session.story_memory = summary
                else:
                    session.auto_story_memory = summary
                session.summarized_story_pages = {p for p in paths if states.get(p, {}).get("story_facts")}
                if on_updated:
                    on_updated(summary)
            try:
                summary = checkpoint(engine, processed_paths, states, config.project_memory.strip(), on_checkpoint=committed)
            except Exception as exc:
                if on_failed:
                    on_failed(f"Story memory update failed; pending source pages will be retried: {exc}")
                return None
            return memory_text(paths, states) if summary is not None else None

        if session is not None and page_path in session.summarized_story_pages:
            return getattr(session, "story_memory", getattr(session, "auto_story_memory", ""))
        previous_memory = getattr(session, "story_memory", getattr(session, "auto_story_memory", "")) if session is not None else ""
        try:
            summary = _summarize(
                engine,
                previous_memory,
                page_lines,
                config.project_memory.strip(),
            )
        except Exception as e:
            logger.exception("Could not update story memory for %s", page_path)
            if on_failed:
                on_failed(f"Automatic story memory update failed: {e}")
            return None

        if session is not None:
            session.story_memory = summary
            session.summarized_story_pages.add(page_path)

        if on_updated:
            on_updated(summary)

        return summary
