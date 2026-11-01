import hashlib
import io
from contextlib import contextmanager
from threading import Event

import pytest

from modules.utils import download_file


def test_cancel_keeps_partial_file_then_resumes_and_verifies(tmp_path, monkeypatch):
    content = bytes(range(256)) * 1000
    expected = hashlib.sha256(content).hexdigest()
    cancel = Event()
    starts = []
    @contextmanager
    def open_url(_url, headers, **kwargs):
        start = int(headers.get('Range', 'bytes=0-').split('=')[1].split('-')[0])
        starts.append(start)
        response = io.BytesIO(content[start:])
        response.status = 206 if start else 200
        response.headers = {'Content-Length': str(len(content) - start)}
        if start:
            response.headers['Content-Range'] = f'bytes {start}-{len(content)-1}/{len(content)}'
        yield response
    monkeypatch.setattr(download_file, '_open_url', open_url)
    target = tmp_path / 'model'
    def progress(received, _total):
        if received:
            cancel.set()
    with pytest.raises(InterruptedError):
        download_file.download_url_to_file('https://example.invalid/model', str(target), expected,
                                           progress=False, on_progress=progress, cancel=cancel)
    assert not target.exists()
    partial = (tmp_path / 'model.part').stat().st_size
    assert 0 < partial < len(content)
    cancel.clear()
    download_file.download_url_to_file('https://example.invalid/model', str(target), expected, progress=False, cancel=cancel)
    assert starts == [0, partial]
    assert target.read_bytes() == content
    assert not (tmp_path / 'model.part').exists()


def test_wrong_download_never_overwrites_existing_destination(tmp_path, monkeypatch):
    @contextmanager
    def open_url(*args, **kwargs):
        response = io.BytesIO(b'corrupt')
        response.headers = {'Content-Length': '7'}
        yield response
    monkeypatch.setattr(download_file, '_open_url', open_url)
    target = tmp_path / 'model'
    target.write_bytes(b'existing')
    with pytest.raises(RuntimeError, match='hash mismatch'):
        download_file.download_url_to_file('https://example.invalid/model', str(target), '0' * 64, progress=False)
    assert target.read_bytes() == b'existing'
