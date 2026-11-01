import hashlib
import io
import json
import sys
import tarfile
from contextlib import contextmanager
from pathlib import Path
from threading import Event
from types import SimpleNamespace

import pytest

from modules.ocr.xiaomi import runtime
from modules.utils import download_file


@pytest.fixture
def installation(tmp_path, monkeypatch):
    if sys.platform != 'win32':
        pytest.skip('The optional runtime installer supports Windows only.')
    data = {}

    def asset(name, content):
        url = 'https://example.invalid/' + name
        data[url] = content
        return {'filename': name, 'url': url, 'sha256': hashlib.sha256(content).hexdigest(), 'size': len(content)}

    python = io.BytesIO()
    with tarfile.open(fileobj=python, mode='w:gz') as archive:
        entry = tarfile.TarInfo('python/python.exe')
        entry.size = 6
        archive.addfile(entry, io.BytesIO(b'python'))
    manifest = {
        'runtime_id': 'test-runtime', 'model_revision': 'test-model',
        'python': asset('python.tar.gz', python.getvalue()),
        'wheels': [{**asset('test.whl', b'wheel'), 'package': 'test', 'version': '1.0'}],
        'model': [asset('model.safetensors', b'weights'), asset('config.json', b'{}')],
    }
    monkeypatch.setattr(runtime, 'ASSETS', manifest)
    monkeypatch.setattr(runtime, '_ASSET_ID', 'test-assets')
    monkeypatch.setattr(runtime, 'DOWNLOAD_BYTES', sum(x['size'] for x in [manifest['python'], *manifest['wheels'], *manifest['model']]))
    monkeypatch.setattr(runtime, 'get_user_data_dir', lambda: str(tmp_path))
    monkeypatch.setattr(runtime, 'nvidia_compute_capability', lambda: (8, 6))
    monkeypatch.setattr(runtime.shutil, 'disk_usage', lambda _: SimpleNamespace(free=20 * 1024**3))
    downloads = []

    @contextmanager
    def open_url(url, **kwargs):
        downloads.append(url)
        response = io.BytesIO(data[url])
        response.headers = {'Content-Length': str(len(data[url]))}
        yield response

    monkeypatch.setattr(download_file, '_open_url', open_url)
    commands = []

    def run(command, cancel, **kwargs):
        runtime._check_cancel(cancel)
        commands.append(command)
        if '--probe' in command:
            Path(command[-1]).write_text(json.dumps({'device': 'test GPU'}))
        else:
            assert '--no-cache-dir' in command and '--require-hashes' in command and '--no-index' in command
            target = Path(command[command.index('--target') + 1])
            for name in ['torch/__init__.py', 'transformers/__init__.py', 'PIL/__init__.py']:
                (target / name).parent.mkdir(parents=True, exist_ok=True)
                (target / name).touch()

    monkeypatch.setattr(runtime, '_run', run)
    return SimpleNamespace(root=tmp_path, data=data, manifest=manifest, downloads=downloads, commands=commands)


def test_fresh_install_is_verified_offline_reusable_and_detects_changed_models(installation, monkeypatch):
    progress = []
    assert not runtime.is_installed()
    root = runtime.install(progress=lambda n, total: progress.append((n, total)))
    assert root == runtime.runtime_dir() and runtime.is_installed()
    assert len(installation.downloads) == 4
    assert progress[-1] == (runtime.DOWNLOAD_BYTES, runtime.DOWNLOAD_BYTES)
    assert len(installation.commands) == 2
    monkeypatch.setattr(download_file, '_open_url', lambda *a, **k: pytest.fail('A ready installation must work offline'))
    runtime.install()
    model = runtime.model_dir() / 'model.safetensors'
    model.write_bytes(b'changed')
    assert not runtime.is_installed()


def test_failed_hash_keeps_existing_cache_and_does_not_activate(installation):
    asset = installation.manifest['model'][0]
    installation.data[asset['url']] = b'corrupt'
    with pytest.raises(RuntimeError, match='hash mismatch'):
        runtime.install()
    assert not runtime.is_installed()
    assert not (runtime.runtime_dir() / 'installed.json').exists()
    cache = runtime.runtime_dir().parent / 'xiaomi-downloads'
    assert (cache / 'python.tar.gz').is_file()
    assert not installation.commands


def test_cancel_during_setup_never_publishes_and_retry_reuses_downloads(installation, monkeypatch):
    cancel = Event()
    def phase(text):
        if text == 'Installing Xiaomi runtime...':
            cancel.set()
    with pytest.raises(InterruptedError):
        runtime.install(phase=phase, cancel=cancel)
    assert not runtime.is_installed()
    assert len(installation.downloads) == 4
    cancel.clear()
    monkeypatch.setattr(runtime.shutil, 'disk_usage', lambda _: SimpleNamespace(free=12 * 1024**3 - runtime.DOWNLOAD_BYTES))
    runtime.install(cancel=cancel)
    assert runtime.is_installed()
    assert len(installation.downloads) == 4


def test_second_installer_is_rejected_without_touching_downloads(installation):
    root = runtime.runtime_dir().parent
    root.mkdir(parents=True)
    with runtime._install_lock(root), pytest.raises(RuntimeError, match='already running'):
        runtime.install()
    assert not installation.downloads


def test_tar_cannot_write_outside_staging_directory(installation):
    content = io.BytesIO()
    with tarfile.open(fileobj=content, mode='w:gz') as archive:
        item = tarfile.TarInfo('../../escaped.txt')
        item.size = 3
        archive.addfile(item, io.BytesIO(b'bad'))
    asset = installation.manifest['python']
    asset['size'] = len(content.getvalue())
    asset['sha256'] = hashlib.sha256(content.getvalue()).hexdigest()
    installation.data[asset['url']] = content.getvalue()
    with pytest.raises(tarfile.FilterError):
        runtime.install()
    assert not list(installation.root.rglob('escaped.txt'))
    assert not runtime.is_installed()


def test_probe_failure_leaves_no_ready_runtime(installation, monkeypatch):
    original = runtime._run
    def fail_probe(command, cancel, **kwargs):
        if '--probe' in command:
            Path(command[-1]).write_text('{"error":"unsupported GPU"}')
        else:
            original(command, cancel, **kwargs)
    monkeypatch.setattr(runtime, '_run', fail_probe)
    with pytest.raises(RuntimeError, match='unsupported GPU'):
        runtime.install()
    assert not runtime.is_installed()


def test_installer_requires_enough_disk_space_before_downloading(installation, monkeypatch):
    monkeypatch.setattr(runtime.shutil, 'disk_usage', lambda _: SimpleNamespace(free=1))
    with pytest.raises(RuntimeError, match='free disk space'):
        runtime.install()
    assert not installation.downloads


@pytest.mark.parametrize('capability', [None, (7, 5)])
def test_unsupported_gpu_is_rejected_before_downloading(installation, monkeypatch, capability):
    monkeypatch.setattr(runtime, 'nvidia_compute_capability', lambda: capability)
    with pytest.raises(RuntimeError, match='BF16 support'):
        runtime.install()
    assert not installation.downloads
