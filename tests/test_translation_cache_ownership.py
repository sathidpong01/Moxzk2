"""Cached AI drafts retain review eligibility without claiming human edits."""
from types import SimpleNamespace

import numpy as np
import pytest

from modules.translation.config import TranslationConfig, TranslationRequest
from modules.translation.service import TranslationService
from modules.translation.story_facts import review_page
from modules.utils.textblock import TextBlock
from pipeline.cache_manager import CacheManager


@pytest.mark.parametrize('single_block', [False, True])
@pytest.mark.parametrize('cached', ['', '...', None])
def test_unusable_cached_output_retries_provider(single_block, cached):
    block = TextBlock([0, 0, 10, 10], text='Hello')
    service = TranslationService()
    image = np.zeros((20, 20, 3), np.uint8)
    config = TranslationConfig(translator_key='Ollama', target_lang='Thai')
    cache = service.cache_manager
    key = cache._get_translation_cache_key(image, config.source_lang, config.target_lang,
        config.translator_key, '', '', config.image_input_enabled)
    cache.translation_cache[key] = {cache._get_block_id(block):
        {'source_text': block.text, 'translation': cached} if cached is not None else {}}
    calls = []
    def translate(blocks, *args):
        calls.append(len(blocks))
        blocks[0].translation = 'สวัสดี'
    engine = SimpleNamespace(is_llm_engine=True, translate=translate)
    result = service.translate_blocks(TranslationRequest([block], image,
        single_block_index=0 if single_block else None, only_pending=True), config, engine=engine)
    assert result.success and not result.from_cache
    assert calls == [1]
    assert block.translation == 'สวัสดี'


@pytest.mark.parametrize('single_block', [False, True])
@pytest.mark.parametrize('output', ['', '...', '!?'])
def test_unusable_provider_output_reports_failure_without_caching(single_block, output):
    block = TextBlock([0, 0, 10, 10], text='Hello')
    service = TranslationService()
    engine = SimpleNamespace(is_llm_engine=True,
        translate=lambda blocks, *args: setattr(blocks[0], 'translation', output))
    request = TranslationRequest([block], np.zeros((20, 20, 3), np.uint8),
        single_block_index=0 if single_block else None, only_pending=True)
    with pytest.raises(RuntimeError, match='no usable translation'):
        service.translate_blocks(request, TranslationConfig(translator_key='Ollama'), engine=engine)
    assert not service.cache_manager.translation_cache
    assert not block.translation_input


@pytest.mark.parametrize('single_block', [False, True])
def test_fresh_cached_ai_translation_is_reviewable_and_later_manual_edit_is_not(single_block):
    calls = []

    def translate(blocks, image, context):
        calls.append([block.text for block in blocks])
        for block in blocks:
            block.translation = 'คำแปลจากเอไอ'
            block.emotion = 'shy'

    engine = SimpleNamespace(is_llm_engine=True, translate=translate)
    service = TranslationService()
    config = TranslationConfig(translator_key='Ollama', source_lang='English', target_lang='Thai')
    image = np.zeros((20, 20, 3), np.uint8)
    index = 0 if single_block else None
    first = TextBlock([0, 0, 10, 10], text='Hello')
    service.translate_blocks(TranslationRequest([first], image, single_block_index=index), config, engine=engine)
    fresh = TextBlock([0, 0, 10, 10], text='Hello')
    result = service.translate_blocks(TranslationRequest([fresh], image, single_block_index=index), config, engine=engine)
    assert result.from_cache
    assert calls == [['Hello']]
    assert fresh.story_generated_translation == first.story_generated_translation == fresh.translation
    assert fresh.emotion == 'shy'

    review_calls = []

    def review(blocks, image, context):
        review_calls.append([block.text for block in blocks])
        blocks[0].translation = 'คำแปลที่แก้จากหลักฐาน'

    reviewer = SimpleNamespace(img_as_llm_input=True, translate=review)
    assert review_page(reviewer, [fresh], 'Later source evidence') == [(0, 'คำแปลที่แก้จากหลักฐาน', 'shy')]
    assert fresh.translation == 'คำแปลจากเอไอ'
    assert reviewer.img_as_llm_input
    fresh.translation = 'เจ้าของแก้ข้อความนี้เอง'
    assert review_page(reviewer, [fresh], 'Later source evidence') == []
    assert review_calls == [['Hello']]


@pytest.mark.parametrize('writer', ['bulk', 'processed', 'single'])
@pytest.mark.parametrize('old_draft', [None, 'คำแปลเอไอก่อนแก้'])
def test_caching_human_output_does_not_make_it_an_ai_draft(writer, old_draft):
    original = TextBlock([0, 0, 10, 10], text='Hello', translation='ข้อความที่เจ้าของเขียน',
                         story_generated_translation=old_draft)
    cache = CacheManager()
    if writer == 'bulk':
        cache._cache_translation_results('page', [original])
    elif writer == 'processed':
        source = TextBlock([0, 0, 10, 10], text='Hello')
        cache._cache_translation_results('page', [source], [original])
    else:
        cache.update_translation_cache_for_block('page', original)
    fresh = TextBlock([0, 0, 10, 10], text='Hello', story_generated_translation='stale draft')
    cache._apply_cached_translations_to_blocks('page', [fresh])
    assert fresh.translation == original.translation
    assert fresh.story_generated_translation == old_draft
    # A reviewer without an engine interface proves the provider is never reached.
    assert review_page(SimpleNamespace(), [fresh], 'More story evidence') == []


def test_single_block_manual_translation_is_not_replaced_or_reclassified_by_cached_ai():
    cache = CacheManager()
    service = TranslationService(cache)
    config = TranslationConfig(translator_key='Ollama', source_lang='English', target_lang='Thai')
    image = np.zeros((20, 20, 3), np.uint8)
    key = cache._get_translation_cache_key(image, 'English', 'Thai', 'Ollama', '')
    ai = TextBlock([0, 0, 10, 10], text='Hello', translation='คำแปลเอไอ',
                   story_generated_translation='คำแปลเอไอ')
    cache._cache_translation_results(key, [ai])
    manual = TextBlock([0, 0, 10, 10], text='Hello', translation='เจ้าของแก้เอง')
    result = service.translate_blocks(TranslationRequest([manual], image, single_block_index=0),
                                      config, engine=SimpleNamespace(is_llm_engine=True))
    assert result.success
    assert manual.translation == 'เจ้าของแก้เอง'
    assert manual.story_generated_translation is None
