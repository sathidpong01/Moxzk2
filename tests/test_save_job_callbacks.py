"""Save callbacks cannot change a replacement document or claim a failed revision."""
from types import SimpleNamespace
from unittest.mock import Mock, patch

import pytest
from PySide6.QtCore import QCoreApplication

from app.controllers.projects import ProjectController
from app.projects import project_state_v2 as store
from app.projects.session import ProjectSession


@pytest.fixture
def saves(monkeypatch):
    for name in ("loading", "success", "warning"):
        monkeypatch.setattr(f'app.controllers.projects.MMessage.{name}', Mock())
    main = ProjectSession().to_moxzk_shim()
    main.image_files = ['page.png']
    main.image_states = {'page.png': {'revision': 1}}
    main.project_file = 'original.mxpr'
    main._dirty_revision = 1
    main.windowTitle = Mock(return_value='original')
    for name in ('setWindowTitle', 'disable_hbutton_group', 'default_error_handler',
                 'on_manual_finished', 'set_project_clean'):
        setattr(main, name, Mock())
    main.loading = Mock()
    main.text_ctrl = SimpleNamespace(_commit_pending_text_command=lambda: None)
    main.settings_page.get_export_settings = lambda: {'project_autosave_enabled': True}
    main.has_unsaved_changes = lambda: True
    jobs, workers = [], []
    main.run_threaded = lambda *job: jobs.append(job)
    main.threadpool = SimpleNamespace(start=workers.append)
    ctrl = ProjectController.__new__(ProjectController)
    ctrl.main = main
    ctrl._autosave_save_pending = False
    ctrl._autosave_retrigger_requested = False
    ctrl._active_save_workers = []
    for name in ('clear_recovery_checkpoint', 'add_recent_project', '_refresh_home_screen',
                 'save_current_state', '_ensure_autosave_project_file_if_needed', '_realtime_autosave_timer'):
        setattr(ctrl, name, Mock())
    return ctrl, main, jobs, workers


def complete(job, error=False):
    snapshot = job[5]
    if error:
        snapshot._save_ticket.status = 'failed'
        job[2]((OSError, OSError('fixture disk full'), 'fixture'))
    else:
        with patch.object(store, '_save_state_to_proj_file_v2'):
            job[0](*job[4:])
    job[3]()


@pytest.mark.parametrize('mode', ['manual', 'realtime', 'batch'])
@pytest.mark.parametrize('error', [False, True])
def test_old_document_callbacks_preserve_reopened_same_filename(saves, mode, error):
    ctrl, main, jobs, workers = saves
    post_save = Mock()
    if mode == 'manual':
        ctrl.run_save_proj('same.mxpr', post_save)
    elif mode == 'realtime':
        ctrl.autosave_project()
    else:
        ctrl._on_batch_page_done('page.png')
    ctrl.invalidate_document_jobs()  # New/reset/open all invalidate before installing state.
    main.project_file = 'same.mxpr'
    main._dirty_revision = 2
    main.image_states = {'page.png': {'revision': 2}}
    main.setWindowTitle.reset_mock()
    if mode == 'batch':
        with patch('app.controllers.projects.QtCore.QTimer.singleShot',
                   side_effect=lambda delay, context, callback: callback()):
            if error:
                workers[0].signals.error.emit((OSError, OSError('fixture'), 'fixture'))
            else:
                with patch.object(store, '_save_state_to_proj_file_v2'):
                    workers[0].fn(*workers[0].args)
            workers[0].signals.finished.emit()
        assert not ctrl._active_save_workers
    else:
        complete(jobs[0], error)
    assert main.project_file == 'same.mxpr'
    assert main.image_states['page.png']['revision'] == 2
    main.setWindowTitle.assert_not_called()
    main.set_project_clean.assert_not_called()
    main.default_error_handler.assert_not_called()
    main.on_manual_finished.assert_not_called()
    ctrl.clear_recovery_checkpoint.assert_not_called()
    ctrl.add_recent_project.assert_not_called()
    post_save.assert_not_called()


def test_older_failure_cannot_revert_newer_success(saves):
    ctrl, main, jobs, _ = saves
    ctrl.run_save_proj('first.mxpr')
    main._dirty_revision = 2
    ctrl.run_save_proj('second.mxpr')
    complete(jobs[1])
    main.setWindowTitle.reset_mock()
    complete(jobs[0], error=True)
    assert main.project_file == 'second.mxpr'
    main.setWindowTitle.assert_not_called()
    main.default_error_handler.assert_not_called()
    main.set_project_clean.assert_called_once()
    ctrl.clear_recovery_checkpoint.assert_called_once()


@pytest.mark.parametrize('error', [False, True])
def test_save_is_pending_while_queued_and_stops_being_pending_after_completion(saves, error):
    ctrl, _main, jobs, _workers = saves
    ctrl.run_save_proj('pending.mxpr')
    assert ctrl.has_pending_saves()
    jobs[0][5]._save_ticket.status = 'failed' if error else 'saved'
    assert ctrl.has_pending_saves(), 'Close must wait for UI completion/error handling too'
    complete(jobs[0], error=error)
    assert not ctrl.has_pending_saves()


def test_newer_failure_does_not_make_older_success_clean(saves):
    ctrl, main, jobs, _ = saves
    ctrl.run_save_proj('first.mxpr')
    main._dirty_revision = 2
    ctrl.run_save_proj('second.mxpr')
    complete(jobs[1], error=True)
    complete(jobs[0])
    assert main.project_file == 'first.mxpr'
    main.set_project_clean.assert_not_called()
    ctrl.clear_recovery_checkpoint.assert_not_called()
    main.default_error_handler.assert_called_once()


def test_explicit_save_as_other_destination_still_writes(saves):
    ctrl, main, jobs, _ = saves
    ctrl.run_save_proj('first.mxpr')
    ctrl.run_save_proj('second.mxpr')
    with patch.object(store, '_save_state_to_proj_file_v2') as writer:
        for job in reversed(jobs):
            job[0](*job[4:])
        assert [call.args[1] for call in writer.call_args_list] == ['second.mxpr', 'first.mxpr']
        assert all(job[5]._save_ticket.status == 'saved' for job in jobs)


@pytest.mark.parametrize('mode', ['manual', 'realtime', 'batch'])
@pytest.mark.parametrize('edited_during_save', [False, True])
def test_success_publishes_current_save_without_cleaning_later_edits(saves, mode, edited_during_save):
    ctrl, main, jobs, workers = saves
    after_save = Mock()
    target = main.project_file
    if mode == 'manual':
        target = 'save-as.mxpr'
        ctrl.run_save_proj(target, after_save)
    elif mode == 'realtime':
        ctrl.autosave_project()
    else:
        ctrl._on_batch_page_done('page.png')
        assert not jobs  # Batch autosave must not wait behind the active batch queue.
        assert len(ctrl._active_save_workers) == 1
    if edited_during_save:
        main._dirty_revision += 1
    with patch('app.controllers.projects.close_state_store') as close_previous:
        if mode == 'batch':
            with patch('app.controllers.projects.QtCore.QTimer.singleShot',
                       side_effect=lambda delay, context, callback: callback()), \
                    patch.object(store, '_save_state_to_proj_file_v2'):
                worker = workers[0]
                worker.fn(*worker.args)
                worker.signals.finished.emit()
            assert not ctrl._active_save_workers
        else:
            complete(jobs[0])
        if mode == 'manual':
            close_previous.assert_called_once_with('original.mxpr')
            after_save.assert_called_once()
            from app.controllers.projects import MMessage
            assert MMessage.success.call_args.args[0] == QCoreApplication.translate(
                'ProjectController', 'Project saved. Newer changes still need saving.' if edited_during_save else 'Project saved.')
        else:
            close_previous.assert_not_called()
    if edited_during_save:
        ctrl.clear_recovery_checkpoint.assert_not_called()
    else:
        ctrl.clear_recovery_checkpoint.assert_called_once()
    ctrl.add_recent_project.assert_called_once_with(target)
    ctrl._refresh_home_screen.assert_called_once()
    if edited_during_save:
        main.set_project_clean.assert_not_called()
    else:
        main.set_project_clean.assert_called_once()
    if mode != 'manual':
        assert not ctrl._autosave_save_pending


def test_successful_recovery_checkpoint_does_not_publish_a_project_save(saves):
    ctrl, main, jobs, _ = saves
    ctrl._recovery_project_path = Mock(return_value='recovery.mxpr')
    ctrl.autosave_project(prefer_project_file=False)
    assert jobs[0][4] == 'recovery.mxpr'
    complete(jobs[0])
    assert not ctrl._autosave_save_pending
    assert main.project_file == 'original.mxpr'
    main.set_project_clean.assert_not_called()
    ctrl.clear_recovery_checkpoint.assert_not_called()
    ctrl.add_recent_project.assert_not_called()
    ctrl._refresh_home_screen.assert_not_called()

@pytest.mark.parametrize('transition', ['reset', 'new', 'open'])
def test_document_lifecycle_invalidates_jobs_before_reusing_filename(tmp_path, transition):
    from unittest.mock import MagicMock
    from app.controllers.image import ImageStateController
    from controller import Moxzk

    main = MagicMock()
    main._project_generation = 0
    main.project_file = str(tmp_path / 'same.mxpr')
    main._confirm_start_new_project.return_value = True
    ctrl = ProjectController.__new__(ProjectController)
    ctrl.main = main
    ctrl._save_order = store.SaveOrder()
    ctrl.clear_recovery_checkpoint = Mock()
    main.project_ctrl = ctrl
    image = MagicMock()
    image.main = main
    image._nav_request_id = 0
    main.image_ctrl.clear_state.side_effect = lambda: ImageStateController.clear_state(image)
    pending = ctrl._save_order.capture(SimpleNamespace(), main.project_file)
    if transition == 'reset':
        main.image_ctrl.clear_state()
    elif transition == 'new':
        ctrl.ensure_autosave_project_file_for_new_project = Mock()
        Moxzk._on_new_project_clicked(main)
    else:
        target = tmp_path / 'same.mxpr'
        target.touch()
        ctrl.thread_load_project(str(target))
    assert not pending._save_ticket.current()
    assert main._project_generation == 1
