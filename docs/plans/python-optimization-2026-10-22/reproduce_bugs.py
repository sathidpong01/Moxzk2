"""Offline read-only planning probes. Exit 1 means a correctness check failed."""
from pathlib import Path
import json
import sys
from types import SimpleNamespace
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path.cwd()))
import numpy as np
import imkit as imk
from modules.utils.textblock import TextBlock
from modules.translation.story_facts import mark_generated
from pipeline.batch_processor import BatchProcessor
from app.controllers.projects import ProjectController
from app.projects.session import ProjectSession
from app.projects import project_state_v2 as store


def host(blocks, items, cancelled=False):
    main = SimpleNamespace(
        image_files=['p'], image_states={'p': {'blk_list': blocks, 'source_lang': 'English',
        'target_lang': 'Thai', 'viewer_state': {'text_items_state': items}}},
        auto_story_memory='', current_worker=SimpleNamespace(is_cancelled=cancelled),
        summarized_story_pages=set(), story_memory_updated=Mock(), story_memory_failed=Mock(),
        story_memory_review_progress=Mock(), render_state_ready=Mock(),
        settings_page=SimpleNamespace(get_llm_settings=lambda: {'auto_story_memory_enabled': True}))
    return main


def block(identity, text, y):
    result = TextBlock(np.array([0, y, 100, y + 100]), text=text, translation='เดิม')
    result.object_id = identity
    mark_generated([result])
    return result


def reordered_items():
    a, b = block('a', 'First source', 0), block('b', 'Second source', 100)
    items = [{'object_id': identity, 'text': 'เดิม', 'font_family': 'Tahoma', 'font_size': 18,
              'position': (0, y), 'width': 100, 'height': 100} for identity, y in [('b', 100), ('a', 0)]]
    main = host([a, b], items)
    engine = SimpleNamespace(extract_story_facts=Mock())
    with patch('pipeline.batch_processor.Translator', return_value=SimpleNamespace(engine=engine)), \
         patch('modules.translation.story_facts.checkpoint', return_value='source-backed fixture'), \
         patch('modules.translation.story_facts.review_page', return_value=[(0, 'แก้กรอบแรก', 'normal')]), \
         patch('pipeline.batch_processor.build_request_context', return_value='context fixture'), \
         patch('pipeline.batch_processor.pyside_word_wrap', return_value=('แก้กรอบแรก', 16, 80, 24)):
        BatchProcessor(main, None, None, None, None).review_memory_translations()
    assert main.story_memory_failed.emit.call_args.args == ('',), 'probe unexpectedly hit error handler'
    actual = {item['object_id']: item['text'] for item in items}
    return {'id': 'B01', 'expected': {'a': 'แก้กรอบแรก', 'b': 'เดิม'}, 'actual': actual,
            'correct': actual == {'a': 'แก้กรอบแรก', 'b': 'เดิม'}}


def cancelled_checkpoint():
    a = block('a', 'Source evidence', 0)
    main = host([a], [], cancelled=True)
    engine = SimpleNamespace(extract_story_facts=Mock(return_value={'facts': [], 'scene': '', 'uncertain': []}))
    with patch('pipeline.batch_processor.Translator', return_value=SimpleNamespace(engine=engine)):
        BatchProcessor(main, None, None, None, None).review_memory_translations()
    actual = engine.extract_story_facts.call_count
    return {'id': 'B02', 'expected_requests_after_preexisting_cancel': 0, 'actual_requests': actual,
            'correct': actual == 0}


@patch('app.controllers.projects.MMessage')
def late_older_save(_messages):
    directory = Path('build/python-plan/save-order')
    directory.mkdir(exist_ok=True)
    image = directory / 'page.png'
    imk.write_image(str(image), np.zeros((4, 4, 3), dtype=np.uint8))
    session = ProjectSession()
    session.add_page(str(image))
    main = session.to_moxzk_shim()
    path = main.image_files[0]
    main.image_states[path]['fixture_revision'] = 5
    main.project_file = str(directory / 'project.mxpr')
    main._dirty_revision, main.clean_revision = 5, 0
    main.settings_page.get_export_settings = lambda: {'project_autosave_enabled': True}
    main.set_project_clean = lambda: setattr(main, 'clean_revision', main._dirty_revision)
    main.windowTitle = lambda: 'fixture'
    main.setWindowTitle = Mock()
    main.loading = Mock()
    main.disable_hbutton_group = Mock()
    main.on_manual_finished = Mock()
    jobs, manual = [], []
    main.threadpool = SimpleNamespace(start=jobs.append)
    main.run_threaded = lambda *a: manual.append(a)
    controller = ProjectController.__new__(ProjectController)
    controller.main = main
    controller._autosave_save_pending = False
    controller._autosave_retrigger_requested = False
    controller._active_save_workers = []
    controller.clear_recovery_checkpoint = Mock()
    controller.add_recent_project = Mock()
    controller._refresh_home_screen = Mock()
    controller._on_batch_page_done(path)
    assert jobs[0].args[1].image_states[path]['fixture_revision'] == 5
    main._dirty_revision = 6
    main.image_states[path]['fixture_revision'] = 6
    controller.run_save_proj(main.project_file)
    newer = manual[0]
    assert newer[5].image_states[path]['fixture_revision'] == 6
    try:
        # Two independent save queues may reach the writer in this order.
        newer[0](*newer[4:])
        newer[3]()
        jobs[0].fn(*jobs[0].args)
        with patch('app.controllers.projects.QtCore.QTimer.singleShot', side_effect=lambda delay, context, fn: fn()):
            jobs[0].signals.finished.emit()
        conn = store._get_cached_connection(main.project_file)[0]
        row = store.msgpack.unpackb(conn.execute('SELECT row_blob FROM page_state').fetchone()[0], raw=False)
        saved = row['image_state']['fixture_revision']
        clean = main.clean_revision == main._dirty_revision
        return {'id': 'B03', 'scenario': 'controlled reverse arrival from independent batch/manual save queues',
                'expected_saved_revision': 6, 'actual_saved_revision': saved, 'ui_is_clean': clean,
                'correct': saved == 6}
    finally:
        store.close_cached_connection(main.project_file)


if __name__ == '__main__':
    if not Path('app/projects/project_state_v2.py').is_file():
        raise RuntimeError('Run this probe from the repository root')
    Path('build/python-plan').mkdir(parents=True, exist_ok=True)
    results = [reordered_items(), cancelled_checkpoint(), late_older_save()]
    target = Path('build/python-plan/bug-probes.json')
    target.write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(results, ensure_ascii=True, indent=2))
    raise SystemExit(0 if all(r['correct'] for r in results) else 1)
