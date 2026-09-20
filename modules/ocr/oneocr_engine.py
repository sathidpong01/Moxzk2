from __future__ import annotations

import json
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np
from PIL import Image

from modules.ocr.base import OCREngine
from modules.ocr.oneocr_runtime import active_runtime_dir
from modules.utils.textblock import TextBlock


class WindowsOneOCREngine(OCREngine):
    """Optional Snipping Tool OneOCR adapter isolated in a child process."""

    def __init__(self):
        self.runtime_dir: Path | None = None

    def initialize(self, **kwargs) -> None:
        self.runtime_dir = active_runtime_dir()
        if self.runtime_dir is None:
            raise RuntimeError("Windows OneOCR is not installed. Install it from Settings > Tools.")

    def process_image(self, img: np.ndarray, blk_list: list[TextBlock]) -> list[TextBlock]:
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
            if getattr(sys, "frozen", False):
                command = [sys.executable, "--oneocr-worker", str(request_path), str(response_path)]
            else:
                command = [
                    sys.executable, "-m", "modules.ocr.oneocr_worker",
                    str(request_path), str(response_path),
                ]
            result = subprocess.run(
                command,
                capture_output=True,
                text=True,
                timeout=120,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
                check=False,
            )
            if result.returncode or not response_path.exists():
                detail = (result.stderr or result.stdout or "OneOCR worker failed").strip()
                raise RuntimeError(f"Windows OneOCR failed: {detail}")
            texts = json.loads(response_path.read_text(encoding="utf-8"))["texts"]
        if len(texts) != len(blk_list):
            raise RuntimeError("Windows OneOCR returned an incomplete result.")
        for blk, recognized in zip(blk_list, texts):
            blk.text = recognized
            blk.texts = recognized.splitlines() if recognized else []
        return blk_list
