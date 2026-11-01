from modules.ocr.local_engine import LocalOCREngine

from . import runtime


class XiaomiOCREngine(LocalOCREngine):
    engine_name = 'Xiaomi-OCR-0'

    def __init__(self):
        super().__init__(reusable=True)
        self.timeout = 300

    def initialize(self, **kwargs):
        if not runtime.is_installed():
            raise RuntimeError('Xiaomi-OCR-0 is not installed. Install it from Settings > Tools.')
        self.runtime_dir = runtime.runtime_dir()

    def _command(self, args):
        return [str(runtime.python_path(self.runtime_dir)), '-I', str(runtime.worker_path()), *args]

    def _worker_options(self):
        return {'model_dir': str(runtime.model_dir())}
