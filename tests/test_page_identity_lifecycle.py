from collections import deque
from types import SimpleNamespace
from unittest.mock import Mock

import numpy as np
import pytest
from PySide6 import QtGui, QtWidgets

from app.controllers.image import ImageStateController
from app.controllers.task_runner import TaskRunnerController
from modules.utils.document_state import capture_page_target, page_target_is_current


@pytest.fixture(scope='module')
def app():
    return QtWidgets.QApplication.instance() or QtWidgets.QApplication([])


def test_initial_import_deduplicates_same_path_without_merging_basenames(tmp_path):
    first, second = str(tmp_path / 'A' / 'same.png'), str(tmp_path / 'B' / 'same.png')
    controller = ImageStateController.__new__(ImageStateController)
    controller.main = SimpleNamespace(file_handler=SimpleNamespace(prepare_files=lambda paths: [first, first, second]))
    controller.load_image = lambda path: path
    assert controller.load_initial_image([first, second]) == first
    assert controller.main.image_files == [first, second]


def test_reinsert_existing_page_keeps_edits_and_undo_stack(app, tmp_path):
    path = str(tmp_path / 'page.png')
    main = QtWidgets.QWidget()
    main.image_files = [path]
    main.image_states = {path: {'translation': 'manual text'}}
    main.image_data = {path: np.zeros((2, 2, 3), np.uint8)}
    main.image_history = {path: [path]}
    main.in_memory_history = {path: []}
    main.current_history_index = {path: 0}
    main.undo_stacks = {path: QtGui.QUndoStack(main)}
    main.undo_group = QtGui.QUndoGroup(main)
    main.undo_group.addStack(main.undo_stacks[path])
    main.file_handler = SimpleNamespace(prepare_files=lambda *args: [path, path])
    main._update_window_modified = Mock()
    main._bump_dirty_revision = Mock()
    main.mark_project_dirty = Mock()
    main.text_ctrl = SimpleNamespace(_commit_pending_text_command=Mock())
    main.run_threaded = lambda function, ready, error: ready(function())
    main.default_error_handler = Mock()
    controller = ImageStateController.__new__(ImageStateController)
    controller.main = main
    controller.save_current_image_state = Mock()
    controller._build_image_state = lambda *args: {}
    controller.refresh_page_list = Mock()
    controller.set_page_list_current_row = Mock()
    controller.load_image = Mock()
    controller.display_image_from_loaded = Mock()
    original_state, original_stack = main.image_states[path], main.undo_stacks[path]
    controller.thread_insert([path])
    assert main.image_files == [path]
    assert main.image_states[path] is original_state
    assert main.undo_stacks[path] is original_stack
    main.mark_project_dirty.assert_not_called()


def test_page_target_rejects_later_edit_and_same_path_new_lifetime():
    main = SimpleNamespace(image_files=['A', 'B'], image_states={'A': {'value': 'old'}, 'B': {}}, curr_img_idx=-1)
    target = capture_page_target(main, 'A', content=True)
    main.image_files.reverse()
    assert page_target_is_current(main, target)
    main.image_states['A']['viewer_state'] = {'transform': [2, 0, 0, 2], 'center': [100, 200], 'scene_rect': [0, 0, 800, 900]}
    assert page_target_is_current(main, target), 'Zoom/pan must not discard processing results'
    main.image_states['A']['value'] = 'manual edit'
    assert not page_target_is_current(main, target)
    main.image_states['A']['value'] = 'old'
    main._page_lifetimes.pop('A')
    capture_page_target(main, 'A')
    assert not page_target_is_current(main, target)


def test_old_document_callbacks_and_queued_operations_are_not_applied(monkeypatch):
    pending, workers = deque(), []
    monkeypatch.setattr('app.controllers.task_runner.QtCore.QTimer.singleShot', lambda delay, context, callback: pending.append(callback))
    main = SimpleNamespace(threadpool=SimpleNamespace(start=workers.append), _project_generation=0)
    runner = TaskRunnerController(main)
    old_result, old_finish, old_queued, new_result = Mock(), Mock(), Mock(), Mock()
    runner.run_threaded(lambda: 'old', old_result, finished_callback=old_finish)
    runner.run_threaded(old_queued)
    main._project_generation += 1
    runner.run_threaded(lambda: 'new', new_result)
    workers[0].run()
    while pending:
        pending.popleft()()
    old_result.assert_not_called()
    old_finish.assert_not_called()
    old_queued.assert_not_called()
    assert len(workers) == 2
    workers[1].run()
    while pending:
        pending.popleft()()
    new_result.assert_called_once_with('new')
    assert not runner.is_processing_queue
