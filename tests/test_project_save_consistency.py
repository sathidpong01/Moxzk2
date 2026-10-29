from concurrent.futures import ThreadPoolExecutor
import threading
from types import SimpleNamespace
from unittest.mock import Mock, patch

import numpy as np
import pytest

import imkit as imk
from app.projects.session import ProjectSession
from app.projects import project_state_v2 as store


def page(session, path, value):
    imk.write_image(str(path), np.full((8, 8, 3), value, dtype=np.uint8))
    session.add_page(str(path))


def test_failed_save_rolls_back_new_blobs_and_releases_transaction(tmp_path):
    session = ProjectSession()
    page(session, tmp_path / 'first.png', 0)
    target = str(tmp_path / 'project.mxpr')
    try:
        session.save(target)
        conn, _ = store._get_cached_connection(target)
        before = list(conn.iterdump())
        page(session, tmp_path / 'second.png', 120)
        session.add_page(str(tmp_path / 'missing.png'))
        with pytest.raises(FileNotFoundError):
            session.save(target)
        assert not conn.in_transaction
        assert list(conn.iterdump()) == before
    finally:
        store.close_cached_connection(target)


def test_same_destination_saves_cannot_overlap_blob_reads(tmp_path):
    session = ProjectSession()
    page(session, tmp_path / 'page.png', 0)
    target = str(tmp_path / 'project.mxpr')
    entered, release, second_read, second_started = (threading.Event() for _ in range(4))
    original = store._read_file_bytes
    call_lock = threading.Lock()
    calls = 0

    def blocking_read(path):
        nonlocal calls
        with call_lock:
            calls += 1
            first = calls == 1
        if first:
            entered.set()
            assert release.wait(5), 'first writer was not released'
        else:
            second_read.set()
        return original(path)

    def save_second():
        second_started.set()
        session.save(target)

    try:
        with patch.object(store, '_read_file_bytes', blocking_read), ThreadPoolExecutor(2) as pool:
            first = pool.submit(session.save, target)
            assert entered.wait(5)
            second = pool.submit(save_second)
            try:
                assert second_started.wait(5)
                assert not second_read.wait(0.3), 'second save read blobs while first writer held the destination'
            finally:
                release.set()
            first.result(timeout=5)
            second.result(timeout=5)
        assert not store._get_cached_connection(target)[0].in_transaction
    finally:
        release.set()
        store.close_cached_connection(target)


@pytest.mark.parametrize('batch', [False, True])
def test_autosave_error_then_finished_keeps_dirty_and_recovery(batch):
    from app.controllers.projects import ProjectController

    session = ProjectSession()
    main = session.to_moxzk_shim()
    main.image_files = ['page.png']
    main.image_states = {'page.png': {'revision': 7}}
    main.project_file = 'project.mxpr'
    main._dirty_revision = 8
    main.text_ctrl = SimpleNamespace(_commit_pending_text_command=lambda: None)
    main.settings_page.get_export_settings = lambda: {'project_autosave_enabled': True}
    main.has_unsaved_changes = lambda: True
    main.set_project_clean = Mock()
    workers = []
    main.threadpool = SimpleNamespace(start=workers.append)
    callbacks = []
    main.run_threaded = lambda *args: callbacks.append(args)
    controller = ProjectController.__new__(ProjectController)
    controller.main = main
    controller._autosave_save_pending = False
    controller._autosave_retrigger_requested = False
    controller._active_save_workers = []
    controller._realtime_autosave_timer = Mock()
    controller.save_current_state = Mock()
    controller._ensure_autosave_project_file_if_needed = Mock()
    controller.clear_recovery_checkpoint = Mock()
    controller.add_recent_project = Mock()
    controller._refresh_home_screen = Mock()
    if batch:
        with patch('app.controllers.projects.QtCore.QTimer.singleShot', side_effect=lambda delay, context, fn: fn()):
            controller._on_batch_page_done('page.png')
            snapshot = workers[0].args[1]
            workers[0].signals.error.emit((OSError, OSError('disk full'), 'fixture'))
            workers[0].signals.finished.emit()
        assert not controller._active_save_workers
    else:
        controller.autosave_project()
        callback = callbacks[0]
        snapshot = callback[5]
        callback[2]((OSError, OSError('disk full'), 'fixture'))
        callback[3]()  # GenericWorker.finished also fires after an error.
    main.image_states['page.png']['revision'] = 8
    assert snapshot.image_states['page.png']['revision'] == 7
    main.set_project_clean.assert_not_called()
    controller.clear_recovery_checkpoint.assert_not_called()


def test_manual_save_queues_snapshot_before_later_edits(monkeypatch):
    monkeypatch.setattr('app.controllers.projects.MMessage.loading', Mock())
    from app.controllers.projects import ProjectController

    main = ProjectSession().to_moxzk_shim()
    main.image_states = {'page.png': {'revision': 7}}
    main.project_file = 'old.mxpr'
    main._dirty_revision = 7
    main.windowTitle = lambda: 'old'
    main.setWindowTitle = Mock()
    main.loading = Mock()
    main.disable_hbutton_group = Mock()
    main.run_threaded = Mock()
    controller = ProjectController.__new__(ProjectController)
    controller.main = main
    controller.run_save_proj('new.mxpr')
    snapshot = main.run_threaded.call_args.args[5]
    main.image_states['page.png']['revision'] = 8
    assert snapshot.image_states['page.png']['revision'] == 7


def test_snapshot_is_independent_and_worker_never_reads_live_settings(tmp_path):
    session = ProjectSession()
    page(session, tmp_path / 'page.png', 10)
    main = session.to_moxzk_shim()
    path = main.image_files[0]
    main.image_states[path]['fixture'] = {'revision': 7}
    pixels = np.zeros((100, 100, 3), dtype=np.uint8)
    main.in_memory_history[path] = [pixels]
    main.settings_page.get_llm_settings = Mock(return_value={'project_memory': 'before'})
    main.batch_report_ctrl = SimpleNamespace(_latest_batch_report={'revision': 7})
    snapshot = store.snapshot_project_state(main)
    main.image_states[path]['fixture']['revision'] = 8
    main.batch_report_ctrl._latest_batch_report['revision'] = 8
    main.image_files.clear()
    main.settings_page.get_llm_settings.side_effect = AssertionError('worker read live settings')
    assert snapshot.in_memory_history[path] == [None]
    assert snapshot.batch_report_ctrl._latest_batch_report == {'revision': 7}
    target = str(tmp_path / 'snapshot.mxpr')
    try:
        with ThreadPoolExecutor(1) as pool:
            pool.submit(store.save_state_to_proj_file_v2, snapshot, target).result(timeout=5)
        conn, _ = store._get_cached_connection(target)
        row = store.msgpack.unpackb(conn.execute('SELECT row_blob FROM page_state').fetchone()[0], raw=False)
        manifest = store.msgpack.unpackb(conn.execute('SELECT manifest_blob FROM project_manifest').fetchone()[0], raw=False)
        assert row['image_state']['fixture'] == {'revision': 7}
        assert manifest['project_memory'] == 'before'
        main.settings_page.get_llm_settings.assert_called_once()
    finally:
        store.close_cached_connection(target)


def test_snapshot_preserves_serialized_qt_state_history_and_unknown_data(tmp_path):
    from PySide6.QtGui import QColor, QPainterPath
    from modules.utils.textblock import TextBlock

    session = ProjectSession()
    page(session, tmp_path / 'page.png', 10)
    main = session.to_moxzk_shim()
    path = main.image_files[0]
    stroke = QPainterPath()
    stroke.moveTo(1, 2)
    stroke.lineTo(3, 4)
    main.image_states[path]['unknown_fixture'] = {
        'font_family': 'Tahoma', 'font_size': 21, 'color': QColor('red'),
        'stroke': stroke, 'rotation': 17,
        'brush': np.arange(12, dtype=np.uint8).reshape(2, 2, 3),
        'blocks': [TextBlock(text_bbox=np.array([1, 2, 3, 4]), text='原文', translation='แปลเอง')],
    }
    main.in_memory_history[path] = [np.zeros((8, 8, 3), dtype=np.uint8)]
    main.batch_report_ctrl = SimpleNamespace(_latest_batch_report={'unknown': [1, 'keep']})
    direct, frozen = (str(tmp_path / name) for name in ('direct.mxpr', 'frozen.mxpr'))
    try:
        store.save_state_to_proj_file_v2(main, direct)
        store.save_state_to_proj_file_v2(store.snapshot_project_state(main), frozen)
        left = store._get_cached_connection(direct)[0]
        right = store._get_cached_connection(frozen)[0]
        for table in ('project_manifest', 'page_state', 'blobs', 'batch_report', 'source_fingerprints'):
            assert left.execute(f'SELECT * FROM {table} ORDER BY 1').fetchall() == right.execute(f'SELECT * FROM {table} ORDER BY 1').fetchall()
    finally:
        store.close_cached_connection(direct)
        store.close_cached_connection(frozen)
