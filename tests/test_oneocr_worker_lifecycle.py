import concurrent.futures
import ctypes
import io
import json
import os
from pathlib import Path
import sys
import threading
import time
from types import SimpleNamespace

import numpy as np
import psutil
import pytest

from modules.ocr.oneocr_engine import WindowsOneOCREngine
from modules.ocr.oneocr_worker import _process, _write_response
from modules.utils.textblock import TextBlock


@pytest.fixture
def engine(tmp_path, monkeypatch):
    # Exercise real process/pipe/file boundaries without loading the native DLL.
    (tmp_path / "oneocr.py").write_text('''
import os, time
from pathlib import Path
CONFIG_DIR = ""
class OcrEngine:
    def __init__(self):
        with (Path(CONFIG_DIR) / "loads").open("a") as f:
            f.write("load\\n")
    def recognize_pil(self, image):
        command = Path(CONFIG_DIR) / "command"
        action = command.read_text() if command.exists() else ""
        if action == "crash": os._exit(7)
        if action == "hang":
            (Path(CONFIG_DIR) / "recognizing").touch()
            time.sleep(30)
        if action == "error": return {"error": "native failure"}
        return {"text": str(image.getpixel((0, 0))[0])}
''', encoding="utf-8")
    monkeypatch.setenv("PYTHONPATH", str(tmp_path))
    instance = WindowsOneOCREngine()
    instance.runtime_dir = tmp_path
    yield instance
    instance.close()


def recognize(engine, value):
    blocks = [TextBlock(text_bbox=np.array([0, 0, 60, 60]), text="original")]
    engine.process_image(np.full((60, 60, 3), value, dtype=np.uint8), blocks)
    return blocks[0].text


def test_reuses_runtime_and_keeps_concurrent_pages_separate(engine):
    with concurrent.futures.ThreadPoolExecutor(2) as pool:
        jobs = [pool.submit(recognize, engine, value) for value in (31, 62)]
        assert [job.result(timeout=10) for job in jobs] == ["31", "62"]
    assert (engine.runtime_dir / "loads").read_text().splitlines() == ["load"]


@pytest.mark.parametrize("action,error", [("crash", RuntimeError), ("error", RuntimeError), ("hang", TimeoutError)])
def test_failure_stops_child_and_next_request_restarts(engine, action, error):
    assert recognize(engine, 31) == "31"
    worker = engine._worker
    children = psutil.Process(worker.pid).children(recursive=True)
    engine.timeout = 0.5
    command = engine.runtime_dir / "command"
    command.write_text(action)
    with pytest.raises(error):
        recognize(engine, 62)
    assert worker.poll() is not None
    _, alive = psutil.wait_procs(children, timeout=2)
    assert not alive
    command.unlink()
    engine.timeout = 10
    assert recognize(engine, 93) == "93"
    assert engine._worker.pid != worker.pid


def test_cancel_discards_inflight_result_and_can_retry(engine):
    assert recognize(engine, 31) == "31"
    worker = engine._worker
    children = psutil.Process(worker.pid).children(recursive=True)
    (engine.runtime_dir / "command").write_text("hang")
    with concurrent.futures.ThreadPoolExecutor(1) as pool:
        job = pool.submit(recognize, engine, 62)
        deadline = time.monotonic() + 5
        while not (engine.runtime_dir / "recognizing").exists():
            assert time.monotonic() < deadline
            time.sleep(0.01)
        engine.cancel()
        with pytest.raises(InterruptedError):
            job.result(timeout=5)
    assert worker.poll() is not None
    _, alive = psutil.wait_procs(children, timeout=2)
    assert not alive
    (engine.runtime_dir / "command").unlink()
    assert recognize(engine, 93) == "93"


def test_cancel_rejects_a_request_already_waiting_for_the_engine(engine):
    lock = threading.Lock()
    lock.acquire()
    waiting = threading.Event()

    class WaitingLock:
        def __enter__(self):
            waiting.set()
            lock.acquire()

        def __exit__(self, *args):
            lock.release()

    engine._request_lock = WaitingLock()
    with concurrent.futures.ThreadPoolExecutor(1) as pool:
        job = pool.submit(recognize, engine, 62)
        assert waiting.wait(timeout=5)
        engine.cancel()
        lock.release()
        with pytest.raises(InterruptedError):
            job.result(timeout=5)
    assert engine._worker is None
    assert recognize(engine, 93) == "93"


@pytest.mark.parametrize("payload", ['{"texts": []}', '{"texts": [3]}', '{"texts": "bad"}', 'invalid json'])
def test_invalid_response_reaps_worker_without_changing_blocks(engine, monkeypatch, payload):
    script = engine.runtime_dir / "invalid_worker.py"
    script.write_text('''
import json,sys,time
from pathlib import Path
for line in sys.stdin:
    request,response=json.loads(line)
    temporary=Path(response).with_suffix(".tmp")
    temporary.write_text(sys.argv[1])
    temporary.replace(response)
    time.sleep(30)
''')
    monkeypatch.setattr(engine, "_command", lambda args: [sys.executable, str(script), payload])
    blocks = [TextBlock(text_bbox=np.array([0, 0, 60, 60]), text="original")]
    with pytest.raises((RuntimeError, ValueError)):
        engine.process_image(np.zeros((60, 60, 3), dtype=np.uint8), blocks)
    assert engine._worker is None
    assert blocks[0].text == "original"


def test_close_reaps_idle_worker_and_rejects_new_work(engine):
    recognize(engine, 31)
    worker = engine._worker
    children = psutil.Process(worker.pid).children(recursive=True)
    engine.close()
    engine.close()
    assert worker.poll() is not None
    _, alive = psutil.wait_procs(children, timeout=2)
    assert not alive
    assert engine._worker is None
    with pytest.raises(RuntimeError, match="closed"):
        recognize(engine, 62)


def test_one_shot_rollback(engine):
    engine.reusable = False
    assert recognize(engine, 31) == "31"
    assert recognize(engine, 62) == "62"
    assert engine._worker is None
    assert (engine.runtime_dir / "loads").read_text().splitlines() == ["load", "load"]


def test_windowed_frozen_build_defaults_to_file_only_fallback(monkeypatch):
    monkeypatch.setattr(sys, "frozen", True, raising=False)
    engine = WindowsOneOCREngine()
    assert engine.reusable is False
    assert engine._command(["request", "response"]) == [
        sys.executable, "--oneocr-worker", "request", "response"]


def test_worker_profile_is_opt_in_and_texts_are_unchanged(tmp_path, monkeypatch):
    from PIL import Image
    from types import SimpleNamespace
    monkeypatch.setitem(sys.modules, "oneocr", SimpleNamespace(OcrEngine=lambda: SimpleNamespace(
        recognize_pil=lambda image: {"text": "same text"})))
    image = tmp_path / "image.png"
    Image.new("RGB", (60, 60)).save(image)
    request, response = tmp_path / "request.json", tmp_path / "response.json"
    data = {"runtime_dir": str(tmp_path), "image_path": str(image), "boxes": [[0, 0, 60, 60]]}
    request.write_text(json.dumps(data))
    _process(request, response)
    baseline = json.loads(response.read_text())
    assert baseline == {"texts": ["same text"]}
    data["profile"] = True
    request.write_text(json.dumps(data))
    _process(request, response)
    measured = json.loads(response.read_text())
    assert measured["texts"] == baseline["texts"]
    assert all(value >= 0 for value in measured["timings"].values())
    assert not response.with_suffix(".tmp").exists()


def idle_request(engine, monkeypatch):
    engine._worker = SimpleNamespace(stdin=io.StringIO(), poll=lambda: None)
    monkeypatch.setattr(engine, '_stop_worker', lambda: setattr(engine, '_worker', None))


@pytest.mark.skipif(os.name != 'nt', reason='Windows file-sharing contract')
@pytest.mark.parametrize('outcome', ['release', 'timeout', 'cancel', 'exit'])
def test_response_sharing_lock_obeys_request_deadline_and_cancel(engine, tmp_path, monkeypatch, outcome):
    from ctypes import wintypes

    response = tmp_path / 'response.json'
    _write_response(response, {'texts': ['31']})
    native = ctypes.WinDLL('kernel32', use_last_error=True)
    native.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD,
                                  wintypes.LPVOID, wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
    native.CreateFileW.restype = wintypes.HANDLE
    native.CloseHandle.argtypes = [wintypes.HANDLE]
    handle = native.CreateFileW(str(response), 0x80000000, 0, None, 3, 0, None)
    assert handle != ctypes.c_void_p(-1).value, ctypes.get_last_error()
    idle_request(engine, monkeypatch)
    engine.timeout = 0.15 if outcome == 'timeout' else 2
    attempted = threading.Event()
    read_text = Path.read_text

    def observe(path, *args, **kwargs):
        try:
            return read_text(path, *args, **kwargs)
        except PermissionError:
            native_error = ctypes.GetLastError()
            attempted.set()
            ctypes.windll.kernel32.SetLastError(native_error)
            raise

    monkeypatch.setattr(Path, 'read_text', observe)
    try:
        with concurrent.futures.ThreadPoolExecutor(1) as pool:
            job = pool.submit(engine._request, tmp_path / 'request.json', response, 1)
            assert attempted.wait(2)
            if outcome == 'release':
                native.CloseHandle(handle)
                handle = None
                assert job.result(timeout=2) == ['31']
            elif outcome == 'timeout':
                with pytest.raises(TimeoutError):
                    job.result(timeout=2)
                assert engine._worker is None
            elif outcome == 'cancel':
                engine.cancel()
                with pytest.raises(InterruptedError):
                    job.result(timeout=2)
                assert engine._worker is None
            else:
                engine._worker.returncode = 7
                engine._worker.poll = lambda: 7
                with pytest.raises(RuntimeError, match='exited'):
                    job.result(timeout=2)
                assert engine._worker is None
    finally:
        if handle is not None:
            native.CloseHandle(handle)


@pytest.mark.parametrize('native_error', [None, 5])
def test_response_permission_error_is_not_retried(engine, tmp_path, monkeypatch, native_error):
    response = tmp_path / 'response.json'
    _write_response(response, {'texts': ['31']})
    idle_request(engine, monkeypatch)
    attempts = []

    def denied(*args, **kwargs):
        attempts.append(True)
        error = PermissionError('permanent permission failure')
        error.winerror = native_error
        raise error

    monkeypatch.setattr(Path, 'read_text', denied)
    if os.name == 'nt':
        ctypes.windll.kernel32.SetLastError(32)
    with pytest.raises(PermissionError, match='permanent'):
        engine._request(tmp_path / 'request.json', response, 1)
    assert len(attempts) == 1
    assert engine._worker is None
