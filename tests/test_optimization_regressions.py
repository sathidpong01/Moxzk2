"""The three planning probes must remain green through real production methods."""
import importlib.util
from pathlib import Path

import pytest
from types import SimpleNamespace
from unittest.mock import Mock, patch

spec = importlib.util.spec_from_file_location(
    "optimization_probes", Path(__file__).resolve().parents[1] /
    "docs/plans/python-optimization-2026-10-22/reproduce_bugs.py")
probes = importlib.util.module_from_spec(spec)
spec.loader.exec_module(probes)


def test_story_items_are_bound_by_id():
    assert probes.reordered_items()["correct"]


def test_cancelled_review_makes_no_checkpoint_request():
    assert probes.cancelled_checkpoint()["correct"]


def test_late_batch_save_cannot_overwrite_new_manual_save(tmp_path, monkeypatch):
    monkeypatch.chdir(tmp_path)
    Path("build/python-plan").mkdir(parents=True)
    assert probes.late_older_save()["correct"]


@pytest.mark.parametrize("reverse", [False, True])
def test_ordered_writer_failure_and_generation(tmp_path, reverse):
    from app.projects import project_state_v2 as store
    from app.projects.session import ProjectSession
    from unittest.mock import patch
    order = store.SaveOrder()
    target = str(tmp_path / "same.mxpr")
    main = ProjectSession().to_moxzk_shim()
    older = order.capture(store.snapshot_project_state(main), target)
    newer = order.capture(store.snapshot_project_state(main), target)
    with patch.object(store, "_save_state_to_proj_file_v2") as writer:
        for snapshot in ([newer, older] if reverse else [older, newer]):
            store.save_state_to_proj_file_v2(snapshot, target)
        assert writer.call_count == (1 if reverse else 2)
        assert newer._save_ticket.status == "saved"
        failure = order.capture(store.snapshot_project_state(main), target)
        writer.side_effect = OSError("disk full")
        with pytest.raises(OSError):
            store.save_state_to_proj_file_v2(failure, target)
        assert failure._save_ticket.status == "failed"
        assert order.saved[older._save_ticket.destination] == 2
        writer.reset_mock(side_effect=True)
        other = order.capture(store.snapshot_project_state(main), str(tmp_path / "copy.mxpr"))
        store.save_state_to_proj_file_v2(other, str(tmp_path / "copy.mxpr"))
        assert other._save_ticket.status == "saved"
        order.generation += 1
        store.save_state_to_proj_file_v2(newer, target)
        assert newer._save_ticket.status == "superseded"
        assert writer.call_count == 1


@pytest.mark.parametrize('change', ['source', 'notes', 'model', 'draft', 'mapping', 'context', 'generation'])
def test_automatic_review_deduplicates_actual_inputs_and_manual_review_forces(change):
    a = probes.block('a', 'source', 0)
    item = {'object_id': 'a', 'text': 'เดิม', 'font_family': 'Tahoma', 'font_size': 18,
            'position': (0, 0), 'width': 100, 'height': 100}
    main = probes.host([a], [item])
    settings = {'auto_story_memory_enabled': True}
    model = {'model': 'fixture'}
    main.settings_page.get_llm_settings = lambda: settings
    main.settings_page.get_ollama_settings = lambda: model
    context = ['context']
    engine = SimpleNamespace(extract_story_facts=Mock())
    processor = probes.BatchProcessor(main, None, None, None, None)
    with patch('pipeline.batch_processor.Translator', return_value=SimpleNamespace(engine=engine)), \
         patch('modules.translation.story_facts.checkpoint', return_value='facts'), \
         patch('modules.translation.story_facts.review_page', return_value=[]) as review, \
         patch('pipeline.batch_processor.build_request_context', side_effect=lambda *a, **kw: context[0]):
        processor.review_memory_translations(automatic=True)
        processor.review_memory_translations(automatic=True)
        assert review.call_count == 1
        if change == 'source': a.text = 'changed source'
        if change == 'notes': settings['project_memory'] = 'changed notes'
        if change == 'model': model['model'] = 'changed model'
        if change == 'draft': a.translation = 'manual'
        if change == 'mapping': item['object_id'] = 'changed'
        if change == 'context': context[0] = 'later evidence'
        if change == 'generation': main._project_generation = 1
        processor.review_memory_translations(automatic=True)
        assert review.call_count == 2
        processor.review_memory_translations()
        assert review.call_count == 3


def test_successful_review_marks_post_apply_state_but_late_cancel_does_not_apply():
    a = probes.block('a', 'source', 0)
    item = {'object_id': 'a', 'text': 'เดิม', 'font_family': 'Tahoma', 'font_size': 18,
            'position': (0, 0), 'width': 100, 'height': 100}
    main = probes.host([a], [item])
    engine = SimpleNamespace(extract_story_facts=Mock())
    processor = probes.BatchProcessor(main, None, None, None, None)
    with patch('pipeline.batch_processor.Translator', return_value=SimpleNamespace(engine=engine)), \
         patch('modules.translation.story_facts.checkpoint', return_value='facts'), \
         patch('modules.translation.story_facts.review_page', return_value=[(0, 'แก้กรอบแรก', 'normal')]) as review, \
         patch('pipeline.batch_processor.build_request_context', return_value='context'), \
         patch('pipeline.batch_processor.pyside_word_wrap', return_value=('แก้กรอบแรก', 16, 80, 24)):
        processor.review_memory_translations(automatic=True)
        processor.review_memory_translations(automatic=True)
        assert a.translation == 'แก้กรอบแรก'
        assert review.call_count == 1
        def cancel(*args):
            main.current_worker.is_cancelled = True
            return [(0, 'must not apply', 'normal')]
        review.side_effect = cancel
        processor.review_memory_translations()  # explicit review bypasses marker
        assert a.translation == 'แก้กรอบแรก'
        assert not processor._reviewed_inputs


def test_checkpoint_cancel_during_response_keeps_prior_group_only():
    from modules.translation.story_facts import checkpoint
    paths = [str(i) for i in range(8)]
    states = {p: {'blk_list': [probes.block(p, 'source ' + p, 0)]} for p in paths}
    cancelled = False
    calls = 0
    def extract(pages, notes):
        nonlocal calls, cancelled
        calls += 1
        if calls == 2:
            cancelled = True
        return {'facts': [], 'scene': 'scene', 'uncertain': []}
    with pytest.raises(InterruptedError):
        checkpoint(SimpleNamespace(extract_story_facts=extract), paths, states,
                   is_cancelled=lambda: cancelled)
    assert calls == 2
    assert all('story_facts' in states[p] for p in paths[:4])
    assert all('story_facts' not in states[p] for p in paths[4:])


@pytest.mark.parametrize('failure', [RuntimeError, InterruptedError])
def test_inflight_batch_never_publishes_new_blocks_with_old_layout(failure):
    import numpy as np
    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import snapshot_project_state
    from pipeline.cache_manager import CacheManager
    main = ProjectSession().to_moxzk_shim()
    main.image_files = ['page.png']
    main.curr_img_idx = 0
    main.current_worker = None
    main.file_handler = SimpleNamespace(should_pre_materialize=lambda _: False, archive_info=[])
    old = probes.block('old', 'old source', 0)
    new = probes.block('new', 'new source', 0)
    main.image_states = {'page.png': {'source_lang': 'English', 'target_lang': 'Thai',
        'blk_list': [old], 'viewer_state': {'text_items_state': [{'object_id': 'old', 'text': 'old layout'}]}}}
    main.settings_page.get_tool_selection = lambda _: 'fixture'
    main.settings_page.is_gpu_enabled = lambda: False
    main.settings_page.get_llm_settings = lambda: {'auto_story_memory_enabled': False}
    main.progress_update = Mock()
    main.image_skipped = Mock()
    detection = SimpleNamespace(block_detector_cache=SimpleNamespace(detect=lambda _: [new]),
                                annotate_language_if_auto=Mock())
    processor = probes.BatchProcessor(main, CacheManager(), detection, None,
                                      SimpleNamespace(ocr=SimpleNamespace(initialize=Mock(), process=Mock())))
    captured = []
    def fail_translation(*args, **kwargs):
        captured.append(snapshot_project_state(main))
        raise failure('controlled failure before page commit')
    translator = SimpleNamespace(is_llm_engine=True, translate=fail_translation)
    with patch('pipeline.batch_processor.Translator', return_value=translator), \
         patch('pipeline.batch_processor.ensure_path_materialized'), \
         patch('pipeline.batch_processor.imk.read_image', return_value=np.zeros((4, 4, 3), dtype=np.uint8)):
        processor.batch_process()
    assert len(captured) == 1
    state = captured[0].image_states['page.png']
    assert state['blk_list'][0].object_id == state['viewer_state']['text_items_state'][0]['object_id'] == 'old'
    assert main.image_skipped.emit.call_count == (0 if failure is InterruptedError else 1)


@pytest.mark.parametrize('legacy', [False, True])
def test_safe_binding_allows_extra_manual_item_and_rejects_duplicate_bindings(legacy):
    a = probes.block('a', 'source', 0)
    item = {'object_id': '' if legacy else 'a', 'text': 'เดิม', 'font_family': 'Tahoma',
            'font_size': 18, 'position': (0, 0), 'width': 100, 'height': 100}
    main = probes.host([a], [item, {'object_id': 'manual', 'text': 'my note'}])
    processor = probes.BatchProcessor(main, None, None, None, None)
    engine = SimpleNamespace(extract_story_facts=Mock())
    with patch('pipeline.batch_processor.Translator', return_value=SimpleNamespace(engine=engine)), \
         patch('modules.translation.story_facts.checkpoint', return_value='facts'), \
         patch('modules.translation.story_facts.review_page', return_value=[(0, 'แก้กรอบแรก', 'normal')]), \
         patch('pipeline.batch_processor.build_request_context', return_value='context'), \
         patch('pipeline.batch_processor.pyside_word_wrap', return_value=('แก้กรอบแรก', 16, 80, 24)):
        processor.review_memory_translations(automatic=True)
        assert item['text'] == 'แก้กรอบแรก'
        assert main.image_states['p']['viewer_state']['text_items_state'][1]['text'] == 'my note'
        main.image_states['p']['viewer_state']['text_items_state'].append(dict(item))
        a.translation = a.story_generated_translation = item['text'] = 'เดิม'
        processor.review_memory_translations(automatic=True)
        assert a.translation == item['text'] == 'เดิม'
        assert main.story_memory_failed.emit.call_args.args[0]
