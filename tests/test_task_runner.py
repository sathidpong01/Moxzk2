from collections import deque
from types import SimpleNamespace
from unittest.mock import Mock

from app.controllers.task_runner import TaskRunnerController


def test_failed_worker_advances_serial_queue_once(monkeypatch):
    pending = deque()
    monkeypatch.setattr('app.controllers.task_runner.QtCore.QTimer.singleShot',
                        lambda delay, context, callback: pending.append(callback))
    workers = []
    main = SimpleNamespace(threadpool=SimpleNamespace(start=workers.append))
    runner = TaskRunnerController(main)
    errors, finished = Mock(), Mock()

    def fail():
        raise OSError('fixture failure')

    runner.run_threaded(fail, error_callback=errors, finished_callback=finished)
    runner.run_threaded(lambda: 'second')
    runner.run_threaded(lambda: 'third')
    workers[0].run()
    while pending:
        pending.popleft()()

    errors.assert_called_once()
    finished.assert_called_once()
    assert len(workers) == 2, 'error plus finished started both queued workers concurrently'
    assert len(runner.operation_queue) == 1
    assert runner.is_processing_queue

    workers[1].run()
    while pending:
        pending.popleft()()
    assert len(workers) == 3
    workers[2].run()
    while pending:
        pending.popleft()()
    assert not runner.is_processing_queue
