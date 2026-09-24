import unittest
from pathlib import Path
from unittest.mock import patch

from modules.utils import device
from modules.utils import gpu_runtime


class OnnxProviderTests(unittest.TestCase):
    def test_directml_profile_selects_dml_then_cpu(self):
        with patch.object(device, "_usable_onnx_providers", return_value=["DmlExecutionProvider", "CPUExecutionProvider"]):
            self.assertEqual(device.resolve_device(True), "dml")
            self.assertEqual(device.get_providers("dml"), ["DmlExecutionProvider", "CPUExecutionProvider"])

    def test_no_usable_gpu_selects_cpu(self):
        with patch.object(device, "_usable_onnx_providers", return_value=["CPUExecutionProvider"]):
            self.assertEqual(device.resolve_device(True), "cpu")
            self.assertEqual(device.get_providers("cpu"), ["CPUExecutionProvider"])

    def test_windows_preloads_pip_nvidia_libraries_before_checking_cuda(self):
        loaded = []

        def preload(**kwargs):
            loaded.append(kwargs)

        def load_provider(_path):
            if not loaded:
                raise OSError("CUDA dependency is not loaded")

        with (
            patch.object(device.ort, "get_available_providers", return_value=["CUDAExecutionProvider", "CPUExecutionProvider"]),
            patch.object(device.ort, "preload_dlls", side_effect=preload),
            patch.object(device.os, "name", "nt"),
            patch.object(device.importlib.util, "find_spec", return_value=object()),
            patch.object(device.ctypes, "WinDLL", side_effect=load_provider),
            patch.object(device, "_cuda_device_available", return_value=True),
            patch.object(device, "_nvidia_dlls_preloaded", False),
            patch.object(gpu_runtime, "installed_runtime_dir", return_value=None),
        ):
            self.assertEqual(device._usable_onnx_providers()[0], "CUDAExecutionProvider")

        self.assertEqual(loaded, [{"directory": ""}])

    def test_windows_preloads_downloaded_runtime_before_checking_cuda(self):
        root = Path("C:/Moxzk/runtime")
        cuda_bin, cudnn_bin = gpu_runtime.runtime_bin_dirs(root)
        loaded = []

        with (
            patch.object(device.ort, "get_available_providers", return_value=["CUDAExecutionProvider", "CPUExecutionProvider"]),
            patch.object(device.ort, "preload_dlls", side_effect=lambda **kwargs: loaded.append(kwargs)),
            patch.object(device.os, "name", "nt"),
            patch.object(device.os, "add_dll_directory"),
            patch.object(device.ctypes, "WinDLL"),
            patch.object(device, "_cuda_device_available", return_value=True),
            patch.object(device, "_nvidia_dlls_preloaded", False),
            patch.object(gpu_runtime, "installed_runtime_dir", return_value=root),
        ):
            self.assertEqual(device._usable_onnx_providers()[0], "CUDAExecutionProvider")

        self.assertEqual(loaded, [
            {"cuda": True, "cudnn": False, "directory": str(cuda_bin)},
            {"cuda": False, "cudnn": True, "directory": str(cudnn_bin)},
        ])

    def test_windows_filters_gpu_providers_with_missing_native_dependencies(self):
        providers = [
            "TensorrtExecutionProvider",
            "CUDAExecutionProvider",
            "CPUExecutionProvider",
        ]

        with (
            patch.object(device.ort, "get_available_providers", return_value=providers),
            patch.object(device.os, "name", "nt"),
            patch.object(device.ctypes, "WinDLL", side_effect=OSError("missing dependency")),
        ):
            self.assertEqual(device._usable_onnx_providers(), ["CPUExecutionProvider"])
            self.assertEqual(device.get_providers("cuda"), ["CPUExecutionProvider"])

    def test_windows_keeps_gpu_provider_when_native_dependencies_load(self):
        providers = ["CUDAExecutionProvider", "CPUExecutionProvider"]

        with (
            patch.object(device.ort, "get_available_providers", return_value=providers),
            patch.object(device.os, "name", "nt"),
            patch.object(device.ctypes, "WinDLL"),
            patch.object(device, "_cuda_device_available", return_value=True),
        ):
            self.assertEqual(device._usable_onnx_providers(), providers)
            self.assertEqual(device._resolve_onnx_device(), "cuda")

    def test_windows_without_nvidia_device_uses_cpu_even_with_gpu_dlls(self):
        with (
            patch.object(device.ort, "get_available_providers", return_value=["CUDAExecutionProvider", "CPUExecutionProvider"]),
            patch.object(device.os, "name", "nt"),
            patch.object(device.ctypes, "WinDLL"),
            patch.object(device, "_cuda_device_available", return_value=False),
        ):
            self.assertEqual(device._usable_onnx_providers(), ["CPUExecutionProvider"])
            self.assertEqual(device.resolve_device(True), "cpu")


if __name__ == "__main__":
    unittest.main()
