from __future__ import annotations

import ctypes
import json
import os
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

import numpy as np
from PIL import Image

from modules.ocr.base import OCREngine
from modules.ocr.oneocr_runtime import active_runtime_dir
from modules.utils.textblock import TextBlock


class WindowsOneOCREngine(OCREngine):
    """Optional Snipping Tool OneOCR adapter isolated in a child process."""

    def __init__(self, *, reusable: bool | None = None):
        self.runtime_dir: Path | None = None
        # Windowed frozen builds may have no stdin; retain their file-only path.
        self.reusable = not getattr(sys, "frozen", False) if reusable is None else reusable
        self._worker = None
        self._request_lock = threading.Lock()
        self._lifecycle_lock = threading.Lock()
        self._cancelled = threading.Event()
        self._cancel_generation = 0
        self._closed = False
        self.timeout = 120

    @staticmethod
    def _command(args):
        if getattr(sys, "frozen", False):
            return [sys.executable, "--oneocr-worker", *args]
        return [sys.executable, "-m", "modules.ocr.oneocr_worker", *args]

    def _stop_worker(self):
        with self._lifecycle_lock:
            worker, self._worker = self._worker, None
        if worker is not None:
            if worker.poll() is None:
                # Windows venv launchers have an interpreter child; reap both.
                if os.name == "nt":
                    subprocess.run(
                        ["taskkill", "/PID", str(worker.pid), "/T", "/F"],
                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
                        timeout=5, check=False,
                    )
                if worker.poll() is None:
                    worker.terminate()
            try:
                worker.wait(timeout=2)
            except subprocess.TimeoutExpired:
                worker.kill()
                worker.wait()
            if worker.stdin is not None:
                worker.stdin.close()

    def cancel(self):
        with self._lifecycle_lock:
            self._cancel_generation += 1
            self._cancelled.set()
        self._stop_worker()

    def close(self):
        self._closed = True
        self.cancel()

    def _request(self, request_path, response_path, expected_count):
        with self._lifecycle_lock:
            if self._cancelled.is_set() or self._closed:
                raise InterruptedError("Windows OneOCR cancelled.")
            if self._worker is None or self._worker.poll() is not None:
                if self._worker is not None:
                    self._worker.stdin.close()
                self._worker = subprocess.Popen(
                    self._command(["--serve"] if self.reusable else [str(request_path), str(response_path)]),
                    stdin=subprocess.PIPE if self.reusable else subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, text=True,
                    creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
                )
            worker = self._worker
        try:
            if self.reusable:
                worker.stdin.write(json.dumps([str(request_path), str(response_path)]) + "\n")
                worker.stdin.flush()
            deadline = time.monotonic() + self.timeout
            while True:
                if self._cancelled.is_set():
                    raise InterruptedError("Windows OneOCR cancelled.")
                if response_path.exists():
                    try:
                        if os.name == "nt":
                            ctypes.windll.kernel32.SetLastError(0)
                        response = json.loads(response_path.read_text(encoding="utf-8"))
                        break
                    except PermissionError as exc:
                        # CPython's CRT open can omit winerror for a sharing lock.
                        native_error = ctypes.GetLastError() if os.name == "nt" else None
                        if os.name != "nt" or (getattr(exc, "winerror", None) or native_error) not in (32, 33):
                            raise
                if worker.poll() is not None:
                    raise RuntimeError(f"Windows OneOCR worker exited ({worker.returncode}).")
                if time.monotonic() >= deadline:
                    raise TimeoutError("Windows OneOCR worker timed out.")
                time.sleep(0.01)
            if self._cancelled.is_set():
                raise InterruptedError("Windows OneOCR cancelled.")
            if "error" in response:
                raise RuntimeError(f"Windows OneOCR failed: {response['error']}")
            texts = response.get("texts")
            if not isinstance(texts, list) or len(texts) != expected_count or not all(
                isinstance(text, str) for text in texts
            ):
                raise RuntimeError("Windows OneOCR returned an incomplete result.")
            if not self.reusable:
                self._stop_worker()
            return texts
        except Exception:
            self._stop_worker()
            if self._cancelled.is_set():
                raise InterruptedError("Windows OneOCR cancelled.") from None
            raise

    def initialize(self, **kwargs) -> None:
        self.runtime_dir = active_runtime_dir()
        if self.runtime_dir is None:
            raise RuntimeError("Windows OneOCR is not installed. Install it from Settings > Tools.")

    def process_image(self, img: np.ndarray, blk_list: list[TextBlock]) -> list[TextBlock]:
        generation = self._cancel_generation
        with self._request_lock:
            with self._lifecycle_lock:
                if self._closed:
                    raise RuntimeError("Windows OneOCR is closed.")
                if generation != self._cancel_generation:
                    raise InterruptedError("Windows OneOCR cancelled.")
                self._cancelled.clear()
            return self._process_image(img, blk_list)

    def _process_image(self, img: np.ndarray, blk_list: list[TextBlock]) -> list[TextBlock]:
        if self.runtime_dir is None:
            raise RuntimeError("Windows OneOCR is not initialized.")
        boxes = [list(map(int, blk.xyxy[:4])) for blk in blk_list]
        if not boxes:
            return blk_list
        with tempfile.TemporaryDirectory(prefix="moxzk-oneocr-") as temp:
            temp_dir = Path(temp)
            image_path, request_path, response_path = (
                temp_dir / "image.png", temp_dir / "request.json", temp_dir / "response.json"
            )
            Image.fromarray(img).convert("RGB").save(image_path)
            request_path.write_text(json.dumps({
                "runtime_dir": str(self.runtime_dir), "image_path": str(image_path), "boxes": boxes
            }), encoding="utf-8")
            texts = self._request(request_path, response_path, len(blk_list))
        if self._cancelled.is_set():
            raise InterruptedError("Windows OneOCR cancelled.")
        for blk, recognized in zip(blk_list, texts):
            blk.text = recognized
            blk.texts = recognized.splitlines() if recognized else []
        return blk_list
