"""Windows OneOCR adapter using the shared local-process lifecycle."""
import sys

from modules.ocr.local_engine import LocalOCREngine
from modules.ocr.oneocr_runtime import active_runtime_dir


class WindowsOneOCREngine(LocalOCREngine):
    engine_name = "Windows OneOCR"

    @staticmethod
    def _command(args):
        if getattr(sys, "frozen", False):
            return [sys.executable, "--oneocr-worker", *args]
        return [sys.executable, "-m", "modules.ocr.oneocr_worker", *args]

    def initialize(self, **kwargs) -> None:
        self.runtime_dir = active_runtime_dir()
        if self.runtime_dir is None:
            raise RuntimeError("Windows OneOCR is not installed. Install it from Settings > Tools.")
