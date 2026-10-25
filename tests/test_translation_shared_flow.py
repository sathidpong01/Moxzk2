from types import SimpleNamespace as NS

import numpy as np
import pytest

from app.projects.page import PageState
from app.projects.session import ProjectSession
from app.projects.storage import InMemoryProjectStorage
from modules.translation.base import LLMTranslation
from modules.translation.config import TranslationConfig, TranslationRequest
from modules.translation.processor import Translator
from modules.translation.project_context import build_request_context
from modules.translation.service import TranslationService
from modules.translation.story_memory import update_story_memory
from modules.utils.textblock import TextBlock
from pipeline.cache_manager import CacheManager


class Engine(LLMTranslation):
    def __init__(self):
        self.calls = []

    def initialize(self, *_args, **_kwargs):
        pass

    def begin_operation(self, cancelled):
        self.cancelled = cancelled

    def translate(self, blocks, image, context):
        assert not self.cancelled()
        self.calls.append(([b.text for b in blocks], context))
        for block in blocks:
            block.translation = "แปลแล้ว"


def desktop():
    settings = NS(
        get_tool_selection=lambda _kind: "Ollama",
        get_llm_settings=lambda: {"image_input_enabled": True},
        get_ollama_settings=lambda: {"model": "shared-model"},
        get_credentials=lambda _key: {},
    )
    return NS(settings_page=settings, lang_mapping={}, image_files=["p"],
              image_states={}, current_worker=None, _project_generation=0,
              pipeline=NS(cache_manager=CacheManager()))


def test_desktop_and_headless_share_cache_filter_and_force_rules(monkeypatch):
    engine = Engine()
    monkeypatch.setattr("modules.translation.factory.TranslationFactory.create_engine", lambda *_a, **_k: engine)
    main = desktop()
    image = np.zeros((20, 20, 3), np.uint8)
    def blocks():
        return [TextBlock([0, 0, 10, 10], text="Hello"), TextBlock([10, 0, 20, 10], text="")]
    first = blocks()
    Translator(main, "English", "Thai").translate(first, image, "same context")
    assert engine.calls == [(["Hello"], "same context")]
    assert first[1].translation == ""
    service = TranslationService(main.pipeline.cache_manager)
    config = TranslationConfig.from_settings(main.settings_page, "English", "Thai")
    second = blocks()
    result = service.translate_blocks(TranslationRequest(second, image, extra_context="same context"), config)
    assert result.from_cache and second[0].translation == first[0].translation
    assert len(engine.calls) == 1
    Translator(main, "English", "Thai").translate(second, image, "same context", force_retranslate=True)
    assert len(engine.calls) == 2


def test_desktop_document_replacement_cancels_before_provider(monkeypatch):
    engine = Engine()
    monkeypatch.setattr("modules.translation.factory.TranslationFactory.create_engine", lambda *_a, **_k: engine)
    main = desktop()
    translator = Translator(main, "English", "Thai")
    main._project_generation += 1
    with pytest.raises(InterruptedError, match="cancelled"):
        translator.translate([TextBlock([0, 0, 1, 1], text="Hello")])
    assert engine.calls == []


def test_desktop_and_headless_context_have_identical_order():
    main = desktop()
    main.settings_page.get_llm_settings = lambda: {
        "general_translation_rules": "Natural Thai", "project_memory": "Friends",
        "project_glossary": "hero -> ผู้กล้า", "extra_context": "User rule last"}
    main.auto_story_memory = "Prior scene"
    blocks = [TextBlock([0, 0, 1, 1], text="hero")]
    config = TranslationConfig.from_settings(main.settings_page)
    desktop_context = build_request_context(main, "p", blocks)
    context = TranslationService().build_continuity_context("p", main, config, blocks)
    assert context == desktop_context
    assert context.endswith("User rule last")


def test_desktop_and_headless_checkpoint_wait_and_flush_match():
    paths = [f"p{i}" for i in range(5)]
    config = TranslationConfig(auto_story_memory_enabled=True)
    session = ProjectSession(storage=InMemoryProjectStorage())
    for path in paths:
        page = PageState(file_path=path)
        page.blk_list = [TextBlock([0, 0, 1, 1], text=path, translation="คำแปล")]
        session.add_existing_page(page)
    main = NS(image_files=paths, image_states={p.file_path: p.to_dict() for p in session.pages},
              settings_page=NS(get_llm_settings=config.get_llm_settings), current_worker=None,
              auto_story_memory="", summarized_story_pages=set(),
              story_memory_updated=NS(emit=lambda _value: None),
              story_memory_failed=NS(emit=lambda _value: None))
    calls = []
    def engine():
        groups = []
        calls.append(groups)
        def extract(pages, notes):
            groups.append([page["page"] for page in pages])
            return {"facts": [], "scene": "Scene", "uncertain": []}
        return NS(extract_story_facts=extract)
    headless_engine, desktop_engine = engine(), engine()
    service = TranslationService()
    translator = NS(is_llm_engine=True, engine=desktop_engine)
    for index, path in enumerate(paths):
        service.update_story_memory_if_enabled(path, session.pages[index].blk_list, config,
                                               session=session, engine=headless_engine)
        update_story_memory(main, translator, path, main.image_states[path]["blk_list"])
        if index < 3:
            assert calls == [[], []]
    service.update_story_memory_if_enabled(paths[-1], session.pages[-1].blk_list, config,
                                           session=session, engine=headless_engine, flush=True)
    update_story_memory(main, translator, paths[-1], main.image_states[paths[-1]]["blk_list"], flush=True)
    assert calls == [[[1, 2, 3, 4], [5]], [[1, 2, 3, 4], [5]]]
    assert session.story_memory == main.auto_story_memory
    assert session.summarized_story_pages == main.summarized_story_pages == set(paths)
