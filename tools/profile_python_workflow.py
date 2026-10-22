"""Profile real Python pipeline calls on immutable copies with isolated settings."""
import argparse
from contextlib import ExitStack, contextmanager
import functools
import hashlib
import json
import logging
import os
from pathlib import Path
import shutil
import sys
import threading
import time
import traceback
from unittest.mock import patch

os.environ.setdefault('QT_QPA_PLATFORM', 'offscreen')
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))


class Trace:
    def __init__(self, output):
        self.output, self.events = output, []
        self.local = threading.local()
        self.lock = threading.Lock()
        self.phase = 'startup'

    @contextmanager
    def span(self, name):
        event = {'name': name, 'phase': self.phase, 'children_ms': 0, 'status': 'PASS'}
        started = time.perf_counter()
        stack = getattr(self.local, 'stack', None)
        if stack is None:
            stack = self.local.stack = []
        stack.append(event)
        try:
            yield event
        except BaseException as exc:
            event.update(status='FAIL', error=f'{type(exc).__name__}: {exc}')
            raise
        finally:
            event['ms'] = (time.perf_counter() - started) * 1000
            event['exclusive_ms'] = event['ms'] - event.pop('children_ms')
            stack.pop()
            if stack:
                stack[-1]['children_ms'] += event['ms']
            with self.lock:
                self.events.append(event)
            if name in ('Detect', 'OCR', 'Translate', 'Clean', 'Story', 'Pipeline', 'ExportZIP'):
                print(f"{self.phase} {name}: {event['ms'] / 1000:.3f}s {event['status']}", flush=True)

    def wrap(self, name, function):
        @functools.wraps(function)
        def wrapped(*args, **kwargs):
            with self.span(name):
                return function(*args, **kwargs)
        return wrapped

    def flush(self):
        with self.lock:
            (self.output / 'events.json').write_text(json.dumps(self.events, indent=2), encoding='utf-8')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--cpu', action='store_true')
    parser.add_argument('--cache-only-from', type=Path, help='Local model lifetime check from a generated profile save; no AI')
    parser.add_argument('--init-only', action='store_true', help='Verify host/settings isolation without models or AI')
    args = parser.parse_args()
    output = args.output.resolve()
    workspace = Path(__file__).resolve().parents[1]
    if not output.is_relative_to((workspace / 'build').resolve()):
        raise ValueError('Profile output must be a new directory under build/')
    output.mkdir(parents=True, exist_ok=False)
    logging.basicConfig(filename=output / 'pipeline.log', level=logging.INFO,
                        format='%(asctime)s %(name)s %(levelname)s %(message)s')
    trace = Trace(output)
    source_dir = Path('image tester/img eng test')
    sources = sorted(p for p in source_dir.iterdir() if p.suffix.lower() in ('.png', '.jpg', '.webp'))
    chosen = [sources[i] for i in (0, 2, 3)]
    hashes = {str(p.resolve()): hashlib.sha256(p.read_bytes()).hexdigest() for p in chosen}
    inputs = output / 'inputs'
    inputs.mkdir()
    for p in chosen:
        shutil.copyfile(p, inputs / p.name)
    paths = [str((inputs / p.name).resolve()) for p in chosen]
    with trace.span('PythonImports'):
        import psutil
        import onnxruntime as ort
        import imkit as imk
        from PySide6 import QtCore, QtWidgets
        from controller import Moxzk
        from app.controllers import projects
        from app.ui.settings import settings_page
        from app.ui.settings.llms_page import LlmsPage
        from app.projects import project_state_v2 as store
        from app.ui.canvas.save_renderer import ImageSaveRenderer
        from modules.utils.download import ModelDownloader
        from modules.detection.processor import TextBlockDetector
        from modules.ocr.processor import OCRProcessor
        from modules.translation.processor import Translator
        from modules.translation.llm import ollama_provider
        from modules.translation.llm import ollama as ollama_engine
        from app.controllers.image import ImageStateController
        from app.controllers.text import TextController
        import pipeline.batch_processor as batch
    settings = QtCore.QSettings(str(output / 'settings.ini'), QtCore.QSettings.IniFormat)
    for key, value in {'translator': 'Ollama', 'tools/ocr': 'Windows OneOCR', 'tools/inpainter': 'LaMa',
                       'tools/detector': 'RT-DETR-v2', 'tools/use_gpu': not args.cpu,
                       'llm/ollama/model': 'gemma4:31b-cloud', 'llm/ollama/mode': 'local',
                       'llm/ollama/timeout': 180,
                       'export/project_autosave_enabled': False}.items():
        settings.setValue(key, value)
    settings.sync()
    sessions, requests, skipped, finished = [], [], [], []
    metadata = {'python': sys.version, 'ort': ort.__version__, 'available_providers': ort.get_available_providers(),
                'source_hashes': hashes, 'gpu_requested': not args.cpu, 'live_model': 'gemma4:31b-cloud'}
    original_session = ort.InferenceSession
    original_client = ollama_provider.create_client
    original_get = ModelDownloader.get

    def session(*a, **kw):
        with trace.span('ORTSessionInit'):
            result = original_session(*a, **kw)
        sessions.append({'model': Path(str(a[0])).name, 'actual_providers': result.get_providers()})
        return result

    def existing_model(model):
        spec = model if hasattr(model, 'files') else ModelDownloader.registry[model]
        missing = [str(Path(spec.save_dir) / (spec.save_as or {}).get(name, name))
                   for name in spec.files if not (Path(spec.save_dir) / (spec.save_as or {}).get(name, name)).is_file()]
        if missing:
            raise RuntimeError(f'Profile will not download missing models: {missing}')
        return original_get(model)

    def client(config):
        if config.mode != 'local' or config.model != 'gemma4:31b-cloud':
            raise ValueError('unapproved live configuration')
        actual = original_client(config)
        class Guarded:
            def __getattr__(self, name):
                return getattr(actual, name)

            def chat(self, **kw):
                if kw.get('model') != 'gemma4:31b-cloud' or kw.get('stream'):
                    raise ValueError('unapproved live request')
                with trace.span('OllamaRequest') as event:
                    response = actual.chat(**kw)
                    event.update({key: getattr(response, key, None) for key in
                                  ('prompt_eval_count', 'eval_count', 'total_duration', 'load_duration')})
                requests.append({'model': kw['model'], 'phase': trace.phase, 'ms': event['ms']})
                return response
        return Guarded()

    stop = threading.Event()
    peak = [0]
    def sample():
        process = psutil.Process()
        while not stop.wait(.25):
            try:
                peak[0] = max(peak[0], sum(p.memory_info().rss for p in [process, *process.children(recursive=True)] if p.is_running()))
            except psutil.Error:
                pass
    thread = threading.Thread(target=sample, daemon=True)
    thread.start()
    window = None
    try:
        with ExitStack() as stack:
            original_settings = QtCore.QSettings
            class IsolatedSettings(original_settings):
                def __init__(self, *a, **kw):
                    super().__init__(str(output / 'settings.ini'), original_settings.IniFormat)
            for module_name, module in list(sys.modules.items()):
                if module and (module_name == 'controller' or module_name.startswith('app.')) and getattr(module, 'QSettings', None) is original_settings:
                    stack.enter_context(patch.object(module, 'QSettings', IsolatedSettings))
            stack.enter_context(patch.object(projects, 'QSettings', lambda *_a: settings))
            stack.enter_context(patch.object(settings_page, 'QSettings', lambda *_a: settings))
            stack.enter_context(patch.object(settings_page.SettingsPage, 'save_settings', lambda self: None))
            stack.enter_context(patch.object(LlmsPage, 'refresh_ollama_models', lambda self: None))
            stack.enter_context(patch.object(ort, 'InferenceSession', session))
            stack.enter_context(patch.object(ModelDownloader, 'get', side_effect=existing_model))
            stack.enter_context(patch.object(ollama_provider, 'create_client', client))
            stack.enter_context(patch.object(ollama_engine, 'create_client', client))
            for obj, attribute, name in (
                (imk, 'read_image', 'ImageDecode'), (imk, 'write_image', 'ImageWrite'),
                (TextBlockDetector, 'detect', 'Detect'), (OCRProcessor, 'process', 'OCR'),
                (Translator, 'translate', 'Translate'), (batch, 'call_inpaint_image', 'Clean'),
                (Translator, '__init__', 'TranslatorInit'),
                (settings_page.SettingsPage, 'is_gpu_enabled', 'GPUProbe'),
                (settings_page.SettingsPage, 'get_ollama_settings', 'OllamaSettings'),
                (ImageStateController, 'on_render_state_ready', 'CanvasRefresh'),
                (ImageStateController, 'on_inpaint_patches_processed', 'ApplyPatches'),
                (TextController, 'on_blk_rendered', 'CanvasText'),
                (batch, 'generate_mask', 'Mask'), (batch, 'pyside_word_wrap', 'FontFit'),
                (batch, 'get_best_render_area', 'RenderArea'),
                (ImageSaveRenderer, 'render_to_image', 'Rasterize'),
                (ImageSaveRenderer, 'save_image', 'ExportImage')):
                stack.enter_context(patch.object(obj, attribute, trace.wrap(name, getattr(obj, attribute))))
            app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
            with trace.span('WindowInit'):
                window = Moxzk()
                window._skip_close_prompt = True
                stack.callback(window.close)
            window.project_ctrl.clear_recovery_checkpoint = lambda: None
            with trace.span('ImportImages'):
                first = window.image_ctrl.load_initial_image(paths)
                window.image_ctrl.on_initial_image_loaded(first)
                window.threadpool.waitForDone(30000)
                app.processEvents()
            for state in window.image_states.values():
                state['source_lang'], state['target_lang'] = 'English', 'Thai'
            window.image_skipped.connect(lambda *a: skipped.append(list(a)))
            window.render_state_ready.connect(lambda p: finished.append(p))
            window.current_worker = None
            metadata['actual_auto_story_enabled'] = window.settings_page.get_llm_settings()['auto_story_memory_enabled']
            if args.init_only:
                metadata.update(status='PASS', scope='host/settings isolation only; no inference or AI')
                return
            if args.cache_only_from:
                import sqlite3
                import numpy as np
                from modules.utils.pipeline_config import get_config
                with sqlite3.connect(f'{args.cache_only_from.resolve().as_uri()}?mode=ro', uri=True) as db:
                    packed = db.execute('SELECT row_blob FROM page_state ORDER BY page_path LIMIT 1').fetchone()[0]
                blocks = store.msgpack.unpackb(packed, object_hook=store.ProjectDecoder().decode, strict_map_key=True)['image_state']['blk_list']
                image = imk.read_image(paths[0])
                mask = batch.generate_mask(image, blocks)
                metadata['cache_checks'] = []
                baseline = None
                for phase in ('cache-first', 'cache-warm', 'cache-after-release'):
                    trace.phase = phase
                    if phase == 'cache-after-release':
                        with trace.span('ReleaseModelCaches'):
                            window.pipeline.release_model_caches()
                    if window.pipeline.block_detection.block_detector_cache is None:
                        window.pipeline.block_detection.block_detector_cache = TextBlockDetector(window.settings_page)
                    window.pipeline.block_detection.block_detector_cache.detect(image)
                    cleaned = batch.call_inpaint_image(window.pipeline.inpainting, image, mask, get_config(window.settings_page), blk_list=blocks)
                    if baseline is None:
                        baseline = cleaned.copy()
                    metadata['cache_checks'].append({'phase': phase, 'output_shape': list(cleaned.shape),
                                                     'same_pixels_as_first': bool(np.array_equal(baseline, cleaned)),
                                                     'rss_bytes': psutil.Process().memory_info().rss})
                metadata.update(status='PASS', scope='local Detect/Clean cache lifetime only; no AI')
                return
            # Process the production pipeline synchronously on the Qt thread; no OS UI actions.
            for phase, selected in (('first-three', paths), ('warm-repeat', paths[:1])):
                trace.phase = phase
                with trace.span('Pipeline'):
                    window.pipeline.batch_process(selected)
                app.processEvents()
            metadata['page_stats'] = [
                {'name': Path(p).name, 'blocks': len(window.image_states[p].get('blk_list', [])),
                 'rendered': len(window.image_states[p].get('viewer_state', {}).get('text_items_state', []))}
                for p in paths]
            trace.phase = 'story'
            window.settings_page.ui.llms_page.auto_story_memory_enabled.setChecked(True)
            with trace.span('Story'):
                window.pipeline.batch_processor.review_memory_translations()
            trace.phase = 'persistence'
            with trace.span('Snapshot'):
                frozen = store.snapshot_project_state(window)
            with trace.span('SaveFirst'):
                window.project_ctrl.save_project(str(output / 'project.mxpr'), frozen)
            with trace.span('SaveUnchanged'):
                window.project_ctrl.save_project(str(output / 'project.mxpr'), frozen)
            trace.phase = 'export'
            with trace.span('ExportZIP'):
                window.project_ctrl.save_and_make_worker([
                    {'output_path': str(output / 'edited.zip'), 'page_indices': list(range(len(paths)))}],
                    window.image_states)
            assert len(finished) >= 4 and not skipped, f'incomplete pages: finished={len(finished)} skipped={skipped}'
            assert requests, 'no live translations measured'
            metadata.update(status='PASS', scope='real pipeline calls in Qt offscreen host; warm repeat retains caches')
    except BaseException:
        metadata['status'] = 'FAIL'
        (output / 'failure.txt').write_text(traceback.format_exc(), encoding='utf-8')
        raise
    finally:
        stop.set()
        thread.join(timeout=2)
        metadata.update(sessions=sessions, requests=requests, skipped=skipped, finalized_pages=len(finished), peak_tree_rss_bytes=peak[0])
        metadata['inputs_unchanged'] = all(hashlib.sha256(Path(p).read_bytes()).hexdigest() == sha for p, sha in hashes.items())
        (output / 'result.json').write_text(json.dumps(metadata, indent=2), encoding='utf-8')
        trace.flush()
        store.close_cached_connection()


if __name__ == '__main__':
    main()
