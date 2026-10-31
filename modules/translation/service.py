from __future__ import annotations

import logging
import json
from copy import deepcopy
from typing import Any, Callable

from modules.utils.textblock import TextBlock
from modules.utils.translator_utils import set_upper_case, has_translatable_content, is_renderable_translation
from modules.utils.workflow_state import needs_translation, translation_input
from modules.translation.config import TranslationConfig, TranslationRequest, TranslationResult
from modules.translation.factory import TranslationFactory
from modules.translation.base import LLMTranslation
from modules.translation.project_context import build_context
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

    def build_continuity_context(self, current_path, session_or_pages, config, blocks,
                                 is_llm=True, include_nearby_pages=True):
        if not is_llm:
            return ""
        if isinstance(session_or_pages, ProjectSession):
            paths = session_or_pages.page_paths
            states = {page.file_path: page.to_dict() for page in session_or_pages.pages}
            memory = session_or_pages.story_memory
        else:
            paths = getattr(session_or_pages, "image_files", [])
            states = getattr(session_or_pages, "image_states", {})
            memory = getattr(session_or_pages, "auto_story_memory", "")
        return build_context(config.get_llm_settings(), current_path, blocks, paths, states, memory,
                             include_nearby_pages=include_nearby_pages)

    def translate_blocks(
        self,
        request: TranslationRequest,
        config: TranslationConfig,
        cancel_token: Callable[[], bool] | None = None,
        *, engine: Any = None,
    ) -> TranslationResult:
        """
        Execute translation for requested blocks with caching and cancellation.
        """
        if cancel_token and cancel_token():
            return TranslationResult(blocks=request.blocks, success=False, error="Translation cancelled.")

        if not request.blocks:
            return TranslationResult(blocks=[], success=True)

        candidates = (request.blocks if request.single_block_index is None
                      else request.blocks[request.single_block_index:request.single_block_index + 1])
        if request.only_pending and not request.force_retranslate:
            candidates = [block for block in candidates if needs_translation(block, config.target_lang)]
            if not candidates:
                return TranslationResult(blocks=request.blocks, success=True, from_cache=True)

        def record_inputs(blocks):
            if any(has_translatable_content(block.text) and not is_renderable_translation(block.translation)
                   for block in blocks):
                raise RuntimeError("The translator returned no usable translation for one or more text regions. "
                                   "Try again or choose another model.")
            for block in blocks:
                if block.translation:
                    block.translation_input = translation_input(block, config.target_lang)

        if engine is None:
            engine = TranslationFactory.create_engine(
                settings=config, source_lang=config.source_lang,
                target_lang=config.target_lang, translator_key=config.translator_key)
        if isinstance(engine, LLMTranslation) and hasattr(engine, "begin_operation"):
            engine.begin_operation(cancel_token or (lambda: False))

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
                if not has_translatable_content(getattr(target_blk, "text", "")):
                    target_blk.translation = ""
                    return TranslationResult(blocks=request.blocks, success=True)
                if not request.force_retranslate and not needs_translation(target_blk, config.target_lang):
                    return TranslationResult(blocks=request.blocks, success=True, from_cache=True)

                if cache_key and not request.force_retranslate:
                    cached = self.cache_manager._get_cached_translation_for_block(cache_key, target_blk)
                    if cached is not None:
                        self.cache_manager._apply_cached_translations_to_blocks(cache_key, [target_blk])
                        set_upper_case([target_blk], config.uppercase)
                        record_inputs([target_blk])
                        return TranslationResult(blocks=request.blocks, success=True, from_cache=True)

                # Execute translation for single block
                if is_llm:
                    engine.translate([target_blk], request.image, extra_context)
                    from .story_facts import mark_generated
                    mark_generated([target_blk])
                else:
                    engine.translate([target_blk])

                set_upper_case([target_blk], config.uppercase)
                record_inputs([target_blk])
                if cache_key:
                    self.cache_manager.update_translation_cache_for_block(cache_key, target_blk)
                return TranslationResult(blocks=request.blocks, success=True, from_cache=False)

        # Full page mode
        if cache_key and not request.force_retranslate:
            if self.cache_manager._can_serve_all_blocks_from_translation_cache(cache_key, candidates):
                self.cache_manager._apply_cached_translations_to_blocks(cache_key, candidates)
                set_upper_case(candidates, config.uppercase)
                record_inputs(candidates)
                return TranslationResult(blocks=request.blocks, success=True, from_cache=True)

        if cancel_token and cancel_token():
            return TranslationResult(blocks=request.blocks, success=False, error="Translation cancelled.")

        # Empty OCR regions are not dialogue and must not reach providers.
        selected, empty = [], []
        for block in candidates:
            if has_translatable_content(getattr(block, "text", "")):
                selected.append(block)
            else:
                empty.append(block)
        if is_llm:
            if selected:
                engine.translate(selected, request.image, request.extra_context)
            from .story_facts import mark_generated
            mark_generated(selected)
        else:
            if selected:
                engine.translate(selected)
            for block in selected:
                block.emotion = "normal"

        for block in empty:
            block.translation = ""

        set_upper_case(candidates, config.uppercase)
        record_inputs(selected)
        if cache_key:
            self.cache_manager._cache_translation_results(cache_key, candidates)
        return TranslationResult(blocks=request.blocks, success=True, from_cache=False)

    def suggest_translations(self, request, config, cancel_token=None, *, previous_translations=()):
        """Generate three drafts without publishing or caching any of them."""
        if request.single_block_index is None:
            raise ValueError("Translation suggestions require a selected block.")
        if cancel_token and cancel_token():
            raise InterruptedError("Translation cancelled.")
        engine = TranslationFactory.create_engine(config, config.source_lang,
                                                  config.target_lang, config.translator_key)
        if not isinstance(engine, LLMTranslation):
            raise ValueError("Translation suggestions require an AI translator. Select an AI model in Settings.")
        target = request.blocks[request.single_block_index]
        if not has_translatable_content(target.text):
            raise ValueError("The selected block has no source text. Run OCR first.")
        drafts = [deepcopy(target) for _ in range(3)]
        for draft in drafts:
            draft.translation = ""
        context = request.extra_context + (
            "\nCurrent page source dialogue (reference only):\n"
            + json.dumps([str(block.text or "") for block in request.blocks], ensure_ascii=False)
            + "\nThe three requested blocks are alternative translations of ONE source bubble, "
            "not repeated dialogue. Return three distinct, complete translations with the usual block keys. "
            "block_0: precise and natural; block_1: conversational and fluent; "
            "block_2: concise and expressive, suitable for a comic bubble. "
            "Preserve meaning, speaker voice, names, pronouns and story rules in all three. "
            "Vary wording without inventing facts. Do not include labels or explanations in the translations. "
            "Avoid simply repeating the current translation:\n"
            + json.dumps(target.translation, ensure_ascii=False)
        )
        if previous_translations:
            context += ("\nPreviously suggested translations (offer fresh wording instead of repeating these):\n"
                        + json.dumps(list(previous_translations), ensure_ascii=False))
        if hasattr(engine, "begin_operation"):
            engine.begin_operation(cancel_token or (lambda: False))
        engine.translate(drafts, request.image, context)
        if cancel_token and cancel_token():
            raise InterruptedError("Translation cancelled.")
        set_upper_case(drafts, config.uppercase)
        values = ["".join(draft.translation.split()).casefold() for draft in drafts]
        if not all(values) or len(set(values)) != 3:
            raise ValueError("The model did not return three distinct translations. Please try again.")
        from .story_facts import mark_generated
        mark_generated(drafts)
        return drafts

    def update_story_memory_if_enabled(
        self, page_path, blocks, config, session=None, engine=None,
        on_updated=None, on_failed=None, *, flush=False, cancel_token=None, on_progress=None,
    ):
        """Commit source checkpoints for either desktop or headless page state."""
        if not page_path or not config.auto_story_memory_enabled:
            return None
        if engine is None:
            engine = TranslationFactory.create_engine(
                settings=config, source_lang=config.source_lang,
                target_lang=config.target_lang, translator_key=config.translator_key)
        memory_attr = "story_memory" if isinstance(session, ProjectSession) or hasattr(session, "story_memory") else "auto_story_memory"
        if isinstance(session, ProjectSession):
            paths = tuple(session.page_paths)
            states = {page.file_path: page for page in session.pages}
        else:
            paths = tuple(getattr(session, "image_files", ()))
            states = getattr(session, "image_states", None)

        source_backed = hasattr(engine, "extract_story_facts") and states is not None

        def progress(message, **values):
            if on_progress:
                on_progress(message, **values)

        def committed(summary):
            if session is not None:
                setattr(session, memory_attr, summary)
                if source_backed:
                    session.summarized_story_pages = {p for p in paths if states.get(p, {}).get("story_facts")}
                else:
                    session.summarized_story_pages.add(page_path)
            if on_updated:
                on_updated(summary)

        if source_backed:
            from .story_facts import checkpoint, memory_text, source_lines, digest, VERSION, INTERVAL
            processed = paths[:paths.index(page_path) + 1] if page_path in paths else paths
            pending = sum(bool(source_lines(states.get(path, {}).get("blk_list", []))) and (
                states.get(path, {}).get("story_facts", {}).get("version") != VERSION or
                states.get(path, {}).get("story_facts", {}).get("digest") != digest(source_lines(states.get(path, {}).get("blk_list", []))))
                for path in processed)
            if pending and (flush or pending >= INTERVAL):
                progress("Updating story memory: {count} source pages pending...", count=pending)
            elif pending:
                progress("Story memory waiting: {count}/{total} source pages for the next checkpoint.", count=pending, total=INTERVAL)
            def checkpoint_committed(_summary):
                committed(memory_text(paths, states))
                progress("Story memory updated: {count} source pages.", count=len(session.summarized_story_pages))
            try:
                summary = checkpoint(engine, processed, states, config.project_memory.strip(),
                                     flush=flush, on_checkpoint=checkpoint_committed, is_cancelled=cancel_token)
                return memory_text(paths, states) if summary is not None else None
            except InterruptedError:
                progress("Story memory update cancelled. Completed checkpoints were kept.")
                return None
            except Exception:
                logger.exception("Could not update source-backed story memory")
                if on_failed:
                    on_failed("Story memory update failed. Completed translations were kept; pending source pages will be retried.")
                return None

        summarized = getattr(session, "summarized_story_pages", set())
        if page_path in summarized:
            return getattr(session, memory_attr, "")
        page_lines = translated_page_lines(blocks)
        if not page_lines or not callable(getattr(engine, "summarize_story", None)):
            return None
        try:
            if cancel_token and cancel_token():
                return None
            summary = _summarize(engine, getattr(session, memory_attr, ""), page_lines, config.project_memory.strip())
            if cancel_token and cancel_token():
                return None
        except Exception:
            logger.exception("Could not update story memory for %s", page_path)
            if on_failed:
                on_failed("Automatic story memory could not be updated. Translation was saved; see the log.")
            return None
        committed(summary)
        return summary
