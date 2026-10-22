from concurrent.futures import ThreadPoolExecutor
import json
import threading

import pytest

from tools.profile_python_workflow import Trace


def test_profiler_refuses_outputs_outside_ignored_build(tmp_path, monkeypatch):
    from tools.profile_python_workflow import main
    target = tmp_path / 'must-not-create'
    monkeypatch.setattr('sys.argv', ['profile', '--output', str(target)])
    with pytest.raises(ValueError, match='under build'):
        main()
    assert not target.exists()


def test_profiler_keeps_nested_frames_separate_between_threads(tmp_path):
    trace = Trace(tmp_path)
    barrier = threading.Barrier(2)

    def work():
        with trace.span('outer'):
            barrier.wait(timeout=5)
            with trace.span('inner'):
                pass

    with ThreadPoolExecutor(2) as pool:
        list(pool.map(lambda _: work(), range(2)))
    trace.flush()
    events = json.loads((tmp_path / 'events.json').read_text())
    assert len(events) == 4
    assert all(0 <= event['exclusive_ms'] <= event['ms'] for event in events)


def test_profiler_records_failure_and_reraises(tmp_path):
    trace = Trace(tmp_path)
    with pytest.raises(ValueError, match='fixture'):
        with trace.span('failed'):
            raise ValueError('fixture')
    assert trace.events[0]['status'] == 'FAIL'
    assert trace.events[0]['error'] == 'ValueError: fixture'
