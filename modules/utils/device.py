from __future__ import annotations

import ctypes
import importlib.util
import os
from pathlib import Path
from typing import Any, Mapping, Optional
import onnxruntime as ort
from .paths import get_user_data_dir


_WINDOWS_PROVIDER_DLLS = {
    "CUDAExecutionProvider": "onnxruntime_providers_cuda.dll",
    "TensorrtExecutionProvider": "onnxruntime_providers_tensorrt.dll",
}
_nvidia_dlls_preloaded = False
_nvidia_dll_directory_handles = []


def _cuda_device_available() -> bool:
    """Check for an actual NVIDIA device, not just CUDA DLLs in the wheel."""
    try:
        driver = ctypes.WinDLL("nvcuda.dll")
        driver.cuInit.argtypes = [ctypes.c_uint]
        driver.cuInit.restype = ctypes.c_int
        driver.cuDeviceGetCount.argtypes = [ctypes.POINTER(ctypes.c_int)]
        driver.cuDeviceGetCount.restype = ctypes.c_int
        count = ctypes.c_int()
        return driver.cuInit(0) == 0 and driver.cuDeviceGetCount(ctypes.byref(count)) == 0 and count.value > 0
    except (OSError, AttributeError):
        return False


def nvidia_compute_capability() -> tuple[int, int] | None:
    """Inspect the first CUDA device without loading optional Torch/ORT runtimes."""
    if os.name != 'nt':
        return None
    try:
        driver = ctypes.WinDLL('nvcuda.dll')
        major, minor = ctypes.c_int(), ctypes.c_int()
        if driver.cuInit(0) == 0 and driver.cuDeviceComputeCapability(ctypes.byref(major), ctypes.byref(minor), 0) == 0:
            return major.value, minor.value
    except (OSError, AttributeError):
        pass
    return None


def _usable_onnx_providers() -> list[str]:
    """Return providers whose native runtime dependencies can actually load.

    ONNX Runtime reports providers compiled into its wheel even when their CUDA
    or TensorRT dependencies are absent. Passing those names to a session emits
    alarming loader errors before ONNX Runtime falls back to CPU.
    """
    try:
        available = list(ort.get_available_providers())
    except Exception:
        return []

    if os.name != "nt":
        return available

    has_cuda_device = _cuda_device_available() if any(p in _WINDOWS_PROVIDER_DLLS for p in available) else False
    global _nvidia_dlls_preloaded
    if has_cuda_device and not _nvidia_dlls_preloaded:
        # A frozen install keeps the optional CUDA wheels under user data;
        # source installs may already have them in site-packages.
        from .gpu_runtime import installed_runtime_dir, runtime_bin_dirs

        preload = getattr(ort, "preload_dlls", None)
        optional_runtime = installed_runtime_dir()
        if optional_runtime:
            cuda_bin, cudnn_bin = runtime_bin_dirs(optional_runtime)
            _nvidia_dll_directory_handles.extend((os.add_dll_directory(str(cuda_bin)), os.add_dll_directory(str(cudnn_bin))))
            if preload is not None:
                preload(cuda=True, cudnn=False, directory=str(cuda_bin))
                preload(cuda=False, cudnn=True, directory=str(cudnn_bin))
            _nvidia_dlls_preloaded = True
        elif importlib.util.find_spec("nvidia") and importlib.util.find_spec("nvidia.cudnn"):
            if preload is not None:
                preload(directory="")
            _nvidia_dlls_preloaded = True

    try:
        capi_dir = Path(ort.capi._pybind_state.__file__).resolve().parent
    except (AttributeError, OSError):
        return available

    usable: list[str] = []
    for provider in available:
        dll_name = _WINDOWS_PROVIDER_DLLS.get(provider)
        if dll_name is not None:
            if not has_cuda_device:
                continue
            try:
                ctypes.WinDLL(str(capi_dir / dll_name))
            except (OSError, FileNotFoundError):
                continue
        usable.append(provider)
    return usable


def torch_available() -> bool:
    """Check if torch is available without raising import errors."""
    try:
        import torch
        return True
    except Exception:
        return False


def _get_available_torch_accelerators() -> list[str]:
    """Return supported non-CPU torch accelerator names that are currently usable."""
    try:
        import torch
    except ImportError:
        return []

    accelerators: list[str] = []

    try:
        if hasattr(torch.backends, "mps") and torch.backends.mps.is_available():
            accelerators.append("mps")
    except Exception:
        pass

    try:
        if torch.cuda.is_available():
            accelerators.append("cuda")
    except Exception:
        pass

    try:
        if hasattr(torch, "xpu") and torch.xpu.is_available():
            accelerators.append("xpu")
    except Exception:
        pass

    return accelerators


def resolve_device(use_gpu: bool, backend: str = "onnx") -> str:
    """Return the best available device string for the specified backend.

    Args:
        use_gpu: Whether to use GPU acceleration
        backend: Backend to use ('onnx' or 'torch')

    Returns:
        Device string compatible with the specified backend
    """
    if not use_gpu:
        return "cpu"

    if backend.lower() == "torch":
        return _resolve_torch_device(fallback_to_onnx=True)
    else:
        return _resolve_onnx_device()


def _resolve_torch_device(fallback_to_onnx: bool = False) -> str:
    """Resolve the best available PyTorch device."""
    if not torch_available():
        # Torch not available, fallback to ONNX resolution if requested
        if fallback_to_onnx:
            return _resolve_onnx_device()
        return "cpu"

    accelerators = _get_available_torch_accelerators()
    if accelerators:
        return accelerators[0]

    # Fallback to CPU
    return "cpu"


def _resolve_onnx_device() -> str:
    """Resolve the best available ONNX device."""
    providers = _usable_onnx_providers()

    if not providers:
        return "cpu"

    if "CUDAExecutionProvider" in providers:
        return "cuda"
    
    if "TensorrtExecutionProvider" in providers:
        return "tensorrt"

    if "CoreMLExecutionProvider" in providers:
        return "coreml"
    
    if "ROCMExecutionProvider" in providers:
        return "rocm"

    if "DmlExecutionProvider" in providers:
        return "dml"

    if "OpenVINOExecutionProvider" in providers:
        return "openvino"

    # Fallback to CPU
    return "cpu"

def tensors_to_device(data: Any, device: str) -> Any:
    """Move tensors in nested containers to device; returns the same structure.
    Supports dict, list/tuple, and tensors. Other objects are returned as-is.
    """
    try:
        import torch
    except Exception:
        # Torch is not available; return data unchanged
        return data

    # Map unknown device strings (onnx-driven) to torch-compatible device
    torch_device = device
    if isinstance(device, str):
        low = device.lower()
        if low in ("cpu", "cuda", "mps", "xpu"):
            torch_device = low
        else:
            # Unknown or ONNX-specific device -> fallback to cpu for torch tensors
            torch_device = "cpu"

    if isinstance(data, torch.Tensor):
        return data.to(torch_device)
    if isinstance(data, Mapping):
        return {k: tensors_to_device(v, device) for k, v in data.items()}
    if isinstance(data, (list, tuple)):
        seq = [tensors_to_device(v, device) for v in data]
        return type(data)(seq) if isinstance(data, tuple) else seq
    return data

def get_providers(device: Optional[str] = None) -> list[Any]:
    """Return a providers list for ONNXRuntime (optionally with provider options).

    Select only the requested accelerator, followed by CPU as a fallback.
    """
    available = _usable_onnx_providers()

    if device and isinstance(device, str) and device.lower() == 'cpu':
        return ['CPUExecutionProvider']

    if not available:
        return ['CPUExecutionProvider']

    preferred = {
        'cuda': ['CUDAExecutionProvider'],
        'tensorrt': ['TensorrtExecutionProvider', 'CUDAExecutionProvider'],
        'dml': ['DmlExecutionProvider'],
        'rocm': ['ROCMExecutionProvider'],
        'coreml': ['CoreMLExecutionProvider'],
        'openvino': ['OpenVINOExecutionProvider'],
    }
    if device is not None:
        selected = [p for p in preferred.get(str(device).lower(), []) if p in available]
        available = selected + ['CPUExecutionProvider']

    
    # Use user data directory for cache
    base_models_dir = os.path.join(get_user_data_dir(), "models")
    
    # OpenVINO cache
    ov_cache_dir = os.path.join(base_models_dir, 'onnx-gpu-cache', 'openvino')
    os.makedirs(ov_cache_dir, exist_ok=True)

    # TensorRT cache
    trt_cache_dir = os.path.join(base_models_dir, 'onnx-gpu-cache', 'tensorrt')
    os.makedirs(trt_cache_dir, exist_ok=True)

    # CoreML cache
    coreml_cache_dir = os.path.join(base_models_dir, 'onnx-gpu-cache', 'coreml')
    os.makedirs(coreml_cache_dir, exist_ok=True)

    provider_options = {
        'OpenVINOExecutionProvider': {
            'device_type': 'GPU',
            'precision': 'FP32',
            'cache_dir': ov_cache_dir,
        },
        'TensorrtExecutionProvider': {
            'trt_engine_cache_enable': True,
            'trt_engine_cache_path': trt_cache_dir,
        },
        'CoreMLExecutionProvider': {
            'ModelCacheDirectory': coreml_cache_dir,
        }
    }

    configured: list[Any] = []
    for p in available:
        if p in provider_options:
            configured.append((p, provider_options[p]))
        else:
            configured.append(p)

    return configured


def is_gpu_available() -> bool:
    """Check if either ONNX or torch can use a supported non-CPU accelerator."""
    providers = _usable_onnx_providers()

    ignored_providers = {'AzureExecutionProvider', 'CPUExecutionProvider'}
    available = set(providers)

    if not available.issubset(ignored_providers):
        return True

    return bool(_get_available_torch_accelerators())


def can_install_nvidia_runtime() -> bool:
    """Show the GPU option before its optional runtime has been downloaded."""
    try:
        return os.name == "nt" and _cuda_device_available() and "CUDAExecutionProvider" in ort.get_available_providers()
    except Exception:
        return False
