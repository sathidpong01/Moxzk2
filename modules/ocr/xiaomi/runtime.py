"""Install verified, pinned assets without changing Moxzk's Python environment."""
import hashlib
import json
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
from contextlib import contextmanager
from pathlib import Path

from modules.utils.device import nvidia_compute_capability
from modules.utils.download_file import download_url_to_file
from modules.utils.paths import get_user_data_dir

ASSETS = json.loads(Path(__file__).with_name('assets.json').read_text(encoding='utf-8'))
DOWNLOAD_BYTES = sum(item['size'] for item in [ASSETS['python'], *ASSETS['wheels'], *ASSETS['model']])
_ASSET_ID = hashlib.sha256(json.dumps(ASSETS, sort_keys=True).encode()).hexdigest()


def runtime_dir():
    return Path(get_user_data_dir()) / 'runtimes' / ASSETS['runtime_id']


def model_dir():
    return Path(get_user_data_dir()) / 'models' / 'ocr' / 'xiaomi-ocr-0' / ASSETS['model_revision']


def python_path(root):
    return root / 'python' / 'python.exe'


def worker_path():
    if getattr(sys, 'frozen', False):
        return Path(sys._MEIPASS) / 'xiaomi' / 'worker.py'
    return Path(__file__).with_name('worker.py')


def is_installed():
    try:
        marker = json.loads((runtime_dir() / 'installed.json').read_text(encoding='utf-8'))
        if marker['assets'] != _ASSET_ID or not python_path(runtime_dir()).is_file():
            return False
        for asset in ASSETS['model']:
            path = model_dir() / asset['filename']
            stat = path.stat()
            if [stat.st_size, stat.st_mtime_ns] != marker['model_files'][asset['filename']]:
                return False
        packages = runtime_dir() / 'python' / 'Lib' / 'site-packages'
        return all((packages / name).is_file() for name in [
            'torch/__init__.py', 'transformers/__init__.py', 'PIL/__init__.py',
        ])
    except (OSError, ValueError, KeyError, TypeError):
        return False


def _check_cancel(cancel):
    if cancel and cancel.is_set():
        raise InterruptedError('Xiaomi installation cancelled.')


def _matches(path, asset, cancel):
    if not path.is_file() or path.stat().st_size != asset['size']:
        return False
    digest = hashlib.sha256()
    with path.open('rb') as source:
        for chunk in iter(lambda: source.read(1024 * 1024), b''):
            _check_cancel(cancel)
            digest.update(chunk)
    return digest.hexdigest() == asset['sha256']


def _run(command, cancel, timeout=900):
    # Package-manager and interpreter output stays out of the GUI's stdio pipes.
    with tempfile.TemporaryFile() as log:
        process = subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=log, stderr=log,
                                   creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        deadline = time.monotonic() + timeout
        try:
            while process.poll() is None:
                _check_cancel(cancel)
                if time.monotonic() >= deadline:
                    raise TimeoutError('Xiaomi runtime setup timed out.')
                if cancel:
                    cancel.wait(0.1)
                else:
                    time.sleep(0.1)
            if process.returncode:
                log.seek(max(0, log.seek(0, 2) - 4000))
                raise RuntimeError(log.read().decode('utf-8', errors='replace').strip() or 'Xiaomi runtime setup failed.')
        finally:
            if process.poll() is None:
                subprocess.run(['taskkill', '/PID', str(process.pid), '/T', '/F'],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                               creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0), timeout=10, check=False)
                if process.poll() is None:
                    process.kill()
                process.wait(timeout=10)


@contextmanager
def _install_lock(root):
    import msvcrt

    with (root / 'installation.lock').open('a+b') as lock:
        lock.write(b'\0')
        lock.flush()
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as exc:
            raise RuntimeError('Xiaomi installation is already running.') from exc
        try:
            yield
        finally:
            lock.seek(0)
            msvcrt.locking(lock.fileno(), msvcrt.LK_UNLCK, 1)


def _publish(stage, destination):
    backup = stage.parent / 'previous'
    if destination.exists():
        destination.rename(backup)
    try:
        stage.rename(destination)
    except OSError:
        if backup.exists():
            backup.rename(destination)
        raise


def install(progress=None, phase=None, cancel=None):
    """Explicit user action: cache resumable assets, stage, probe, then activate."""
    if sys.platform != 'win32' or sys.maxsize <= 2**32:
        raise RuntimeError('Xiaomi installation supports 64-bit Windows only.')
    if is_installed():
        return runtime_dir()
    capability = nvidia_compute_capability()
    if capability is None or capability[0] < 8:
        raise RuntimeError('Xiaomi-OCR-0 requires an NVIDIA GPU with BF16 support and a compatible driver.')
    destination = runtime_dir()
    destination.parent.mkdir(parents=True, exist_ok=True)
    with _install_lock(destination.parent):
        if is_installed():
            return destination
        # Keep downloads across retries; incomplete runtime directories are never activated.
        cache = destination.parent / 'xiaomi-downloads'
        cache.mkdir(exist_ok=True)
        done = 0
        assets = [ASSETS['python'], *ASSETS['wheels'], *ASSETS['model']]
        if phase:
            phase('Checking downloaded files...')
        cached = {asset['filename']: _matches(cache / asset['filename'], asset, cancel) for asset in assets}
        occupied = 0
        for asset in assets:
            if cached[asset['filename']]:
                occupied += asset['size']
            else:
                partial = cache / (asset['filename'] + '.part')
                if partial.is_file():
                    occupied += min(asset['size'], partial.stat().st_size)
        if shutil.disk_usage(destination.parent).free < max(0, 12 * 1024**3 - occupied):
            raise RuntimeError('Xiaomi installation needs more free disk space (12 GiB for a fresh installation).')
        for asset in assets:
            _check_cancel(cancel)
            path = cache / asset['filename']
            if phase:
                phase('Checking downloaded files...')
            if not cached[asset['filename']]:
                if phase:
                    phase('Downloading Xiaomi files...')
                download_url_to_file(
                    asset['url'], str(path), hash_prefix=asset['sha256'], progress=False,
                    cancel=cancel, on_progress=lambda received, _total, offset=done: progress(offset + received, DOWNLOAD_BYTES) if progress else None,
                )
                if path.stat().st_size != asset['size']:
                    path.unlink()
                    raise RuntimeError('Xiaomi download has an incorrect file size.')
            done += asset['size']
            if progress:
                progress(done, DOWNLOAD_BYTES)
        if phase:
            phase('Installing Xiaomi runtime...')
        with tempfile.TemporaryDirectory(prefix='xiaomi-setup-', dir=destination.parent) as temp:
            stage = Path(temp) / 'runtime'
            stage.mkdir()
            with tarfile.open(cache / ASSETS['python']['filename'], 'r:gz') as archive:
                for item in archive:
                    _check_cancel(cancel)
                    archive.extract(item, stage, filter='data')
            requirements = Path(temp) / 'requirements.txt'
            requirements.write_text('\n'.join(
                f"{wheel['package']}=={wheel['version']} --hash=sha256:{wheel['sha256']}"
                for wheel in ASSETS['wheels']
            ), encoding='utf-8')
            _run([str(python_path(stage)), '-I', '-m', 'pip', '--isolated', 'install',
                  '--target', str(stage / 'python/Lib/site-packages'), '--upgrade',
                  '--no-index', '--find-links', str(cache), '--require-hashes', '--no-deps',
                  '--only-binary', ':all:', '--no-cache-dir', '--no-compile',
                  '--disable-pip-version-check', '-r', str(requirements)], cancel)
            model = model_dir()
            model.parent.mkdir(parents=True, exist_ok=True)
            with tempfile.TemporaryDirectory(prefix='xiaomi-model-', dir=model.parent) as model_temp:
                model_stage = Path(model_temp) / 'model'
                model_stage.mkdir()
                for asset in ASSETS['model']:
                    _check_cancel(cancel)
                    shutil.copyfile(cache / asset['filename'], model_stage / asset['filename'])
                if phase:
                    phase('Checking Xiaomi on this GPU...')
                response = Path(temp) / 'probe.json'
                try:
                    _run([str(python_path(stage)), '-I', str(worker_path()), '--probe', str(model_stage), str(response)], cancel, timeout=300)
                except RuntimeError as exc:
                    if response.exists():
                        error = json.loads(response.read_text(encoding='utf-8')).get('error')
                        if error:
                            raise RuntimeError(error) from exc
                    raise
                result = json.loads(response.read_text(encoding='utf-8'))
                if result.get('error') or not result.get('device'):
                    raise RuntimeError(result.get('error') or 'Xiaomi GPU check failed.')
                _check_cancel(cancel)
                _publish(model_stage, model)
            fingerprints = {asset['filename']: [(model / asset['filename']).stat().st_size,
                                                (model / asset['filename']).stat().st_mtime_ns]
                            for asset in ASSETS['model']}
            (stage / 'installed.json').write_text(json.dumps({
                'assets': _ASSET_ID, 'device': result['device'], 'model_files': fingerprints,
            }), encoding='utf-8')
            _publish(stage, destination)
        return destination
