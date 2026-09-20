import hashlib
import io
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
import zipfile

from modules.utils import gpu_runtime


class _Response:
    def __init__(self, data):
        self.data = data

    def __enter__(self):
        return self

    def __exit__(self, *_):
        return False

    def raise_for_status(self):
        pass

    def iter_content(self, chunk_size):
        yield self.data


class _Session:
    def __init__(self, data):
        self.data = data
        self.calls = 0

    def __enter__(self):
        return self

    def __exit__(self, *_):
        return False

    def get(self, *_args, **_kwargs):
        self.calls += 1
        return _Response(self.data)


def _wheel_bytes():
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w") as archive:
        archive.writestr("nvidia/cu13/bin/x86_64/cublas64_13.dll", b"tiny DLL")
        archive.writestr("other/readme.txt", "not part of runtime")
    return data.getvalue()


class GpuRuntimeTests(unittest.TestCase):
    def test_verified_wheel_installs_once_into_user_data(self):
        wheel = _wheel_bytes()
        digest = hashlib.sha256(wheel).hexdigest()
        session = _Session(wheel)
        progress = []
        with tempfile.TemporaryDirectory() as home, patch.object(
            gpu_runtime, "get_user_data_dir", return_value=home
        ), patch.object(gpu_runtime, "_REQUIRED", ("nvidia/cu13/bin/x86_64/cublas64_13.dll",)), patch.object(
            gpu_runtime, "_wheel_metadata", return_value=[("https://files.pythonhosted.org/fake.whl", digest, len(wheel))]
        ), patch.object(gpu_runtime.requests, "Session", return_value=session):
            root = gpu_runtime.install_nvidia_runtime(lambda received, total: progress.append((received, total)))
            self.assertEqual((root / "nvidia/cu13/bin/x86_64/cublas64_13.dll").read_bytes(), b"tiny DLL")
            self.assertFalse((root / "other/readme.txt").exists())
            self.assertEqual(gpu_runtime.installed_runtime_dir(), root)
            self.assertEqual(gpu_runtime.install_nvidia_runtime(), root)
        self.assertEqual(session.calls, 1)
        self.assertEqual(progress[-1], (len(wheel), len(wheel)))

    def test_bad_hash_never_marks_runtime_installed(self):
        session = _Session(_wheel_bytes())
        with tempfile.TemporaryDirectory() as home, patch.object(
            gpu_runtime, "get_user_data_dir", return_value=home
        ), patch.object(gpu_runtime, "_wheel_metadata", return_value=[("https://files.pythonhosted.org/fake.whl", "0" * 64, 10)]
        ), patch.object(gpu_runtime.requests, "Session", return_value=session):
            with self.assertRaisesRegex(RuntimeError, "SHA-256"):
                gpu_runtime.install_nvidia_runtime()
            self.assertIsNone(gpu_runtime.installed_runtime_dir())
