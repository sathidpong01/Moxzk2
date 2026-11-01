import concurrent.futures
import sys
import time
from types import SimpleNamespace

import numpy as np
import pytest

from modules.ocr.factory import OCRFactory
from modules.ocr.xiaomi import runtime
from modules.ocr.xiaomi.engine import XiaomiOCREngine
from modules.utils.textblock import TextBlock


def test_missing_installation_does_not_download_or_modify_text(monkeypatch):
    monkeypatch.setattr(runtime, 'is_installed', lambda: False)
    engine = XiaomiOCREngine()
    with pytest.raises(RuntimeError, match='Settings > Tools'):
        engine.initialize()
    assert engine._worker is None


def test_factory_selects_xiaomi_without_importing_main_process_torch(monkeypatch):
    expected = object()
    monkeypatch.setattr(OCRFactory, '_create_xiaomi', lambda: expected)
    monkeypatch.setattr(OCRFactory, '_resolve_backend', lambda *args: pytest.fail('Xiaomi must not probe the main Torch environment'))
    assert OCRFactory._create_new_engine(SimpleNamespace(), 'Chinese', 'Xiaomi-OCR-0') is expected


def test_factory_reuses_xiaomi_across_automatic_script_buckets(monkeypatch):
    expected = SimpleNamespace(close=lambda: None)
    monkeypatch.setattr(OCRFactory, '_engines', {})
    monkeypatch.setattr(OCRFactory, '_create_xiaomi', lambda: expected)
    settings = SimpleNamespace()
    assert OCRFactory.create_engine(settings, 'chinese', 'Xiaomi-OCR-0') is expected
    assert OCRFactory.create_engine(settings, 'japanese', 'Xiaomi-OCR-0', backend='torch') is expected
    assert len(OCRFactory._engines) == 1


@pytest.fixture
def engine(tmp_path, monkeypatch):
    # Exercise actual pipes, temporary page files, cancellation and worker reuse.
    script = tmp_path / 'worker.py'
    script.write_text('''
import json,sys,time
from pathlib import Path
from PIL import Image
root=Path(sys.argv[1])
with (root/'loads').open('a') as file: file.write('load\\n')
for line in sys.stdin:
    req_path,res_path=map(Path,json.loads(line))
    req=json.loads(req_path.read_text())
    if (root/'hang').exists():
        (root/'started').touch()
        time.sleep(30)
    with Image.open(req['image_path']) as image:
        texts=[str(image.getpixel((box[0],box[1]))[0]) for box in req['boxes']]
    tmp=res_path.with_suffix('.tmp')
    tmp.write_text(json.dumps({'texts':texts}))
    tmp.replace(res_path)
''', encoding='utf-8')
    monkeypatch.setattr(runtime, 'is_installed', lambda: True)
    monkeypatch.setattr(runtime, 'runtime_dir', lambda: tmp_path)
    instance = XiaomiOCREngine()
    instance.initialize()
    monkeypatch.setattr(instance, '_command', lambda args: [sys.executable, str(script), str(tmp_path)])
    yield instance
    instance.close()


def recognize(engine, value, block=None):
    block = block or TextBlock(text_bbox=np.array([0, 0, 20, 20]), text='original', object_id='stable')
    result = engine.process_image(np.full((25, 25, 3), value, dtype=np.uint8), [block])
    assert result[0] is block and block.object_id == 'stable'
    return block.text


def test_worker_reuse_keeps_pages_and_block_identities_separate(engine):
    with concurrent.futures.ThreadPoolExecutor(2) as pool:
        jobs = [pool.submit(recognize, engine, value) for value in [31, 62]]
        assert [job.result(timeout=10) for job in jobs] == ['31', '62']
    assert (engine.runtime_dir / 'loads').read_text().splitlines() == ['load']


def test_cancel_keeps_existing_source_and_translation_then_allows_retry(engine):
    block = TextBlock(text_bbox=np.array([0, 0, 20, 20]), text='original', translation='manual', object_id='stable')
    (engine.runtime_dir / 'hang').touch()
    with concurrent.futures.ThreadPoolExecutor(1) as pool:
        job = pool.submit(recognize, engine, 31, block)
        deadline = time.monotonic() + 10
        while not (engine.runtime_dir / 'started').exists():
            assert time.monotonic() < deadline
            time.sleep(0.01)
        engine.cancel()
        with pytest.raises(InterruptedError):
            job.result(timeout=5)
    assert (block.text, block.translation) == ('original', 'manual')
    assert engine._worker is None
    (engine.runtime_dir / 'hang').unlink()
    assert recognize(engine, 62, block) == '62'


def test_standalone_command_does_not_launch_frozen_main_application(monkeypatch, tmp_path):
    monkeypatch.setattr(sys, 'frozen', True, raising=False)
    monkeypatch.setattr(sys, '_MEIPASS', str(tmp_path), raising=False)
    instance = XiaomiOCREngine()
    instance.runtime_dir = tmp_path / 'runtime'
    command = instance._command(['--serve'])
    assert command == [str(tmp_path / 'runtime/python/python.exe'), '-I', str(tmp_path / 'xiaomi/worker.py'), '--serve']
