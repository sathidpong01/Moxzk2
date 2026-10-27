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
import subprocess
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
            event.update(status='CANCELLED' if isinstance(exc, InterruptedError) else 'FAIL',
                         error=f'{type(exc).__name__}: {exc}')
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
    parser.add_argument('--manual', action='store_true', help='Exercise all six manual toolbar signals on the first copied page')
    parser.add_argument('--cache-only-from', type=Path, help='Local model lifetime check from a generated profile save; no AI')
    parser.add_argument('--init-only', action='store_true', help='Verify host/settings isolation without models or AI')
    parser.add_argument('--all-pages', action='store_true')
    parser.add_argument('--repeat-batches', type=int, default=1)
    parser.add_argument('--desktop', action='store_true', help='Visible Qt host using the desktop worker queue')
    parser.add_argument('--acceptance', action='store_true', help='Also edit, undo/redo, cancel, save-as and reopen copies')
    parser.add_argument('--kiwi-only', action='store_true', help='Saved-project GUI lane without AI')
    parser.add_argument('--pages', help='Zero-based comma-separated raw page indices for focused diagnosis')
    parser.add_argument('--diagnose-responses', action='store_true', help='Keep rejected response bodies privately under build/')
    parser.add_argument('--upscale-long-edge', type=int, help='Resize only copied inputs for a large-page stress check')
    args = parser.parse_args()
    if args.desktop:
        os.environ.pop('QT_QPA_PLATFORM', None)
    if args.repeat_batches < 1:
        raise ValueError('repeat-batches must be positive')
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
    chosen = ([sources[int(i)] for i in args.pages.split(',')] if args.pages else
              sources if args.all_pages else [sources[i] for i in (0, 2, 3)])
    hashes = {str(p.resolve()): hashlib.sha256(p.read_bytes()).hexdigest() for p in chosen}
    inputs = output / 'inputs'
    inputs.mkdir()
    for p in chosen:
        shutil.copyfile(p, inputs / p.name)
    paths = [str((inputs / p.name).resolve()) for p in chosen]
    from PIL import Image, ImageStat
    if args.upscale_long_edge:
        if not 1024 <= args.upscale_long_edge <= 8192:
            raise ValueError('Stress long edge must be between 1024 and 8192')
        for path in paths:
            with Image.open(path) as source:
                ratio = args.upscale_long_edge / max(source.size)
                size = tuple(round(value * ratio) for value in source.size)
                resized = source.resize(size, Image.Resampling.LANCZOS)
            resized.save(path)
    blank_paths = [path for path in paths if max(ImageStat.Stat(Image.open(path).convert('RGB')).stddev) == 0]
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
        from modules.translation import story_facts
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
    owner_settings = QtCore.QSettings('Moxzk', 'Moxzk')
    def settings_fingerprint():
        owner_settings.sync()
        values = [(key, str(owner_settings.value(key))) for key in sorted(owner_settings.allKeys())]
        return hashlib.sha256(json.dumps(values, ensure_ascii=False).encode()).hexdigest()
    preferences_before = settings_fingerprint()
    sessions, requests, skipped, finished = [], [], [], []
    metadata = {'python': sys.version, 'ort': ort.__version__, 'available_providers': ort.get_available_providers(),
                'source_hashes': hashes, 'gpu_requested': not args.cpu, 'live_model': 'gemma4:31b-cloud'}
    metadata['preferences_before_sha256'] = preferences_before
    metadata['resources'] = []
    metadata['blank_pages'] = [Path(p).name for p in blank_paths]
    def resources(phase):
        process = psutil.Process()
        record = {'phase': phase, 'tree_rss_bytes': sum(p.memory_info().rss for p in
                  [process, *process.children(recursive=True)] if p.is_running()), 'sessions_created': len(sessions)}
        result = subprocess.run(['nvidia-smi', '--query-gpu=memory.used,memory.total',
                                 '--format=csv,noheader,nounits'], capture_output=True, text=True,
                                creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0), timeout=10)
        if result.returncode == 0:
            used, total = result.stdout.strip().splitlines()[0].split(',')
            record.update(gpu_total_used_mib=int(used), gpu_total_mib=int(total))
        else:
            record['gpu_sample_error'] = result.returncode
        metadata['resources'].append(record)
        from modules.translation.factory import TranslationFactory
        for engine in TranslationFactory._engines.values():
            if isinstance(engine, ollama_engine.OllamaTranslation):
                metadata['model_metadata'] = {key: engine.model_metadata.get(key) for key in
                                              ('capabilities', 'thinking', 'context_length')}
                metadata['application_context_budget'] = engine.config.num_ctx
    original_session = ort.InferenceSession
    original_client = ollama_provider.create_client
    original_chat = ollama_provider.OllamaRequest.chat
    original_parser = ollama_engine.OllamaTranslation._extract_valid_translation
    inflight_started = threading.Event()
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

    def client(config, **kwargs):
        if config.mode != 'local' or config.model != 'gemma4:31b-cloud':
            raise ValueError('unapproved live configuration')
        return original_client(config, **kwargs)

    def chat(request, **kwargs):
        if (request.config.mode != 'local' or request.config.model != 'gemma4:31b-cloud' or
                kwargs.get('model') != 'gemma4:31b-cloud' or kwargs.get('stream')):
            raise ValueError('unapproved live request')
        active = [event['name'] for event in getattr(trace.local, 'stack', [])]
        kind = 'checkpoint' if 'Checkpoint' in active else 'review' if 'Review' in active else 'translation'
        if trace.phase == 'cancel-inflight':
            inflight_started.set()
        with trace.span('OllamaRequest') as event:
            event['kind'] = kind
            response = original_chat(request, **kwargs)
            event.update(request.usage)
        requests.append({'model': kwargs['model'], 'phase': trace.phase, 'ms': event['ms'],
                         'kind': kind, **request.usage})
        return response

    def parse_translation(content, expected_keys, emotion_enabled=False):
        try:
            return original_parser(content, expected_keys, emotion_enabled)
        except ValueError:
            if args.diagnose_responses:
                private = output / 'private-rejected-responses'
                private.mkdir(exist_ok=True)
                record = {'content': content, 'expected_count': len(expected_keys),
                          'emotion_enabled': emotion_enabled, 'phase': trace.phase}
                (private / f'{len(list(private.glob("*.json"))):03d}.json').write_text(
                    json.dumps(record, ensure_ascii=False), encoding='utf-8')
            raise

    stop = threading.Event()
    peak = [0]
    gpu_peak = [None]
    def sample():
        process = psutil.Process()
        next_gpu = 0
        while not stop.wait(.25):
            try:
                peak[0] = max(peak[0], sum(p.memory_info().rss for p in [process, *process.children(recursive=True)] if p.is_running()))
            except psutil.Error:
                pass
            if time.monotonic() >= next_gpu:
                next_gpu = time.monotonic() + 1
                try:
                    query = subprocess.run(['nvidia-smi', '--query-gpu=memory.used',
                        '--format=csv,noheader,nounits'], capture_output=True, text=True,
                        creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0), timeout=5)
                    if query.returncode == 0:
                        used = int(query.stdout.strip().splitlines()[0])
                        gpu_peak[0] = max(gpu_peak[0] or 0, used)
                except (OSError, ValueError, subprocess.TimeoutExpired):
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
            stack.enter_context(patch.object(QtCore, 'QSettings', IsolatedSettings))
            stack.enter_context(patch.object(projects, 'QSettings', lambda *_a: settings))
            stack.enter_context(patch.object(settings_page, 'QSettings', lambda *_a: settings))
            stack.enter_context(patch.object(settings_page.SettingsPage, 'save_settings', lambda self: None))
            stack.enter_context(patch.object(LlmsPage, 'refresh_ollama_models', lambda self: None))
            stack.enter_context(patch.object(ort, 'InferenceSession', session))
            stack.enter_context(patch.object(ModelDownloader, 'get', side_effect=existing_model))
            stack.enter_context(patch.object(ollama_provider, 'create_client', client))
            stack.enter_context(patch.object(ollama_engine, 'create_client', client))
            stack.enter_context(patch.object(ollama_provider.OllamaRequest, 'chat', chat))
            stack.enter_context(patch.object(ollama_engine.OllamaTranslation, '_extract_valid_translation',
                                            staticmethod(parse_translation)))
            stack.enter_context(patch.object(story_facts, 'checkpoint', trace.wrap('Checkpoint', story_facts.checkpoint)))
            stack.enter_context(patch.object(story_facts, 'review_page', trace.wrap('Review', story_facts.review_page)))
            for obj, attribute, name in (
                (imk, 'read_image', 'ImageDecode'), (imk, 'write_image', 'ImageWrite'),
                (TextBlockDetector, 'detect', 'Detect'), (OCRProcessor, 'process', 'OCR'),
                (Translator, 'translate', 'Translate'), (batch.InpaintingHandler, 'inpaint_image', 'Clean'),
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
            if args.desktop:
                window.show()
                app.processEvents()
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
            window.font_dropdown.setCurrentText('Tahoma')
            window.default_font_family = 'Tahoma'
            resources('imported')
            metadata['actual_auto_story_enabled'] = window.settings_page.get_llm_settings()['auto_story_memory_enabled']
            errors = []
            window.default_error_handler = lambda error: errors.append(str(error[1]))
            def wait_idle(timeout=180):
                deadline = time.monotonic() + timeout
                cancel_issued = False
                while (window._batch_active or window.task_runner_ctrl.is_processing_queue or
                       window.threadpool.activeThreadCount() or window.project_ctrl._autosave_save_pending):
                    app.processEvents()
                    if trace.phase == 'cancel-inflight' and inflight_started.is_set() and not cancel_issued:
                        assert window.cancel_button.isEnabled(), 'Cancel button disabled during inference'
                        window.cancel_button.click()
                        cancel_issued = True
                    if time.monotonic() >= deadline:
                        raise TimeoutError('Desktop did not become idle')
                    time.sleep(.01)
                app.processEvents()
                if errors:
                    raise RuntimeError(f'Desktop errors: {errors}')

            def editor_lane(label):
                wait_idle()
                page = window.image_files[window.curr_img_idx]
                window.image_ctrl.on_render_state_ready(page)
                items = window.image_viewer.text_items
                if not items:
                    raise RuntimeError('Acceptance page has no editable text')
                item = items[0]
                identity = item.object_id
                window.text_ctrl.on_text_item_selected(item)
                before = item.toPlainText()
                marker = 'ทดสอบแก้มือ ' + label
                window.t_text_edit.setPlainText(marker)
                app.processEvents()
                window.text_ctrl._commit_pending_text_command()
                assert item.toPlainText() == marker, 'canvas did not update immediately'
                assert window.curr_tblock.translation == marker
                window.undo_group.undo()
                assert item.toPlainText() == before
                window.undo_group.redo()
                assert item.toPlainText() == marker
                # Exercise canvas-to-sidebar propagation through the real item signal too.
                item.setPlainText(marker + ' บน canvas')
                app.processEvents()
                window.text_ctrl._commit_pending_text_command()
                marker = item.toPlainText()
                assert window.t_text_edit.toPlainText() == marker
                window.project_ctrl.save_current_state()
                first_save = str(output / f'{label}-saved.mxpr')
                second_save = str(output / f'{label}-save-as.mxpr')
                window.project_ctrl.run_save_proj(first_save)
                wait_idle()
                assert not window.has_unsaved_changes()
                window.project_ctrl.run_save_proj(second_save)
                wait_idle()
                window.project_ctrl.thread_load_project(second_save)
                wait_idle()
                state = window.image_states[window.image_files[window.curr_img_idx]]
                matches = [b for b in state['blk_list'] if b.object_id == identity]
                assert len(matches) == 1 and matches[0].translation == marker, (
                    f'reopened block count={len(matches)}, identity={identity}, '
                    f'marker_match={len(matches) == 1 and matches[0].translation == marker}, '
                    f'page_index={window.curr_img_idx}, expected_length={len(marker)}, '
                    f'actual_length={len(matches[0].translation) if matches else -1}, '
                    f'marker_persisted={bool(matches and marker == matches[0].translation)}')
                saved_items = state['viewer_state']['text_items_state']
                assert any(i.get('object_id') == identity and marker in i.get('text', '') for i in saved_items)
                edited_zip = output / f'{label}-selected.zip'
                window.project_ctrl.save_and_make_worker([
                    {'output_path': str(edited_zip), 'page_indices': [window.curr_img_idx]}], window.image_states)
                import zipfile
                with zipfile.ZipFile(edited_zip) as archive:
                    assert archive.testzip() is None and len(archive.namelist()) == 1
                window.grab().save(str(output / f'{label}-editor.png'))
                metadata.setdefault('editor_checks', []).append({'lane': label, 'pages': len(window.image_files),
                    'immediate_edit_undo_redo_save_as_reopen_selected_zip': True})

            if args.kiwi_only:
                kiwi = workspace / 'image tester/Kiwi bubble tea.mxpr'
                kiwi_hash = hashlib.sha256(kiwi.read_bytes()).hexdigest()
                metadata['source_hashes'][str(kiwi)] = kiwi_hash
                copy = output / 'kiwi-input-copy.mxpr'
                shutil.copyfile(kiwi, copy)
                window.project_ctrl.thread_load_project(str(copy))
                wait_idle()
                editor_lane('kiwi')
                assert hashlib.sha256(kiwi.read_bytes()).hexdigest() == kiwi_hash
                metadata.update(status='PASS', scope='Kiwi saved-project desktop edit/save/reopen lane; no AI')
                return
            if args.init_only:
                metadata.update(status='PASS', scope='host/settings isolation only; no inference or AI')
                return
            if args.manual:
                wait_idle()
                window.image_viewer.display_image_array(imk.read_image(paths[0]))
                window.manual_radio.click()
                for combo, language in ((window.s_combo, 'English'), (window.t_combo, 'Thai')):
                    combo.setCurrentText(next((key for key, value in window.lang_mapping.items()
                                               if value == language), language))
                buttons = window.hbutton_group.get_button_group().buttons()
                metadata['manual_checks'] = []
                if len(paths) > 1:
                    window.page_list.selectAll()
                    with trace.span('ManualMultiPageDetect'):
                        buttons[0].click()
                        wait_idle(timeout=600)
                    assert all(window.image_states[path].get('blk_list') for path in paths), 'Missing detected page'
                    metadata['manual_multi_page_detect'] = len(paths)
                    window.page_list.clearSelection()
                    window.page_list.setCurrentRow(0)
                    wait_idle()
                for index, name in enumerate(('Detect', 'OCR', 'Translate', 'Segment', 'Clean', 'Render')):
                    trace.phase = 'manual-' + name.lower()
                    assert buttons[index].isEnabled(), f'{name} button disabled'
                    with trace.span('Manual' + name):
                        buttons[index].click()
                        wait_idle(timeout=600)
                    assert window.blk_list, f'{name}: no blocks'
                    if name == 'OCR':
                        assert any(block.text.strip() for block in window.blk_list), 'OCR produced no text'
                    if name == 'Translate':
                        assert any(block.translation.strip() for block in window.blk_list), 'No translation'
                    if name == 'Segment':
                        assert window.image_viewer.drawing_manager.save_brush_strokes(), 'No segmentation strokes'
                    if name == 'Clean':
                        assert window.image_patches.get(window.image_files[window.curr_img_idx]), 'No clean patches'
                    if name == 'Render':
                        assert window.image_viewer.text_items, 'No rendered text'
                    metadata['manual_checks'].append({'button': name, 'blocks': len(window.blk_list), 'status': 'PASS'})
                editor_lane('manual')
                metadata.update(status='PASS', scope='six manual toolbar buttons, edit, undo/redo, save/reopen and export; offscreen Qt')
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
                    cleaned = window.pipeline.inpainting.inpaint_image(image, mask, get_config(window.settings_page), blk_list=blocks)
                    if baseline is None:
                        baseline = cleaned.copy()
                    metadata['cache_checks'].append({'phase': phase, 'output_shape': list(cleaned.shape),
                                                     'same_pixels_as_first': bool(np.array_equal(baseline, cleaned)),
                                                     'rss_bytes': psutil.Process().memory_info().rss})
                metadata.update(status='PASS', scope='local Detect/Clean cache lifetime only; no AI')
                return
            phases = [('first-chapter' if args.all_pages else 'first-three', paths)]
            phases += [(f'warm-repeat-{i}', paths[:1]) for i in range(1, args.repeat_batches + 1)]
            for phase, selected in phases:
                trace.phase = phase
                with trace.span('Pipeline'):
                    if args.desktop:
                        window._run_batch_for_paths(selected)
                        if not window._batch_active:
                            raise RuntimeError('Desktop settings validation refused to start the batch')
                        deadline = time.monotonic() + 2400
                        while window._batch_active or window.task_runner_ctrl.is_processing_queue:
                            app.processEvents()
                            if time.monotonic() >= deadline:
                                window.cancel_current_task()
                                raise TimeoutError('Desktop batch did not finish')
                            time.sleep(.01)
                        if errors:
                            raise RuntimeError(f'Desktop errors: {errors}')
                    else:
                        with window.pipeline.model_operation():
                            window.pipeline.batch_process(selected)
                app.processEvents()
                resources(phase)
                if args.desktop:
                    window.grab().save(str(output / f'{phase}.png'))
                if args.acceptance and phase == phases[0][0]:
                    trace.phase = 'cancel'
                    requests_before = len(requests)
                    window._run_batch_for_paths(paths[:1])
                    QtCore.QTimer.singleShot(100, window.cancel_button.click)
                    wait_idle()
                    assert len(requests) == requests_before, 'cancelled detection started AI work'
                    metadata['cancel_before_ocr_no_ai'] = True
                    trace.phase = 'cancel-inflight'
                    inflight_started.clear()
                    before = store.msgpack.packb(window.image_states, default=store.ProjectEncoder().encode)
                    window._run_batch_for_paths(paths[:1])
                    wait_idle()
                    after = store.msgpack.packb(window.image_states, default=store.ProjectEncoder().encode)
                    assert before == after, 'cancelled in-flight translation changed page state'
                    assert any(e['phase'] == 'cancel-inflight' and e['name'] == 'OllamaRequest' and
                               e['status'] == 'CANCELLED' for e in trace.events)
                    metadata['cancel_inflight_no_apply'] = True
            metadata['page_stats'] = [
                {'name': Path(p).name, 'blocks': len(window.image_states[p].get('blk_list', [])),
                 'rendered': len(window.image_states[p].get('viewer_state', {}).get('text_items_state', []))}
                for p in paths]
            completed = set(finished)
            trace.phase = 'story'
            window.settings_page.ui.llms_page.auto_story_memory_enabled.setChecked(True)
            with trace.span('Story'):
                window.pipeline.batch_processor.review_memory_translations()
            if args.acceptance:
                trace.phase = 'editor-acceptance'
                editor_lane('raw')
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
            unresolved = [p for p in paths if p not in blank_paths and p not in completed]
            unexpected_skips = [entry for entry in skipped if entry[0] not in blank_paths]
            assert not unresolved and not unexpected_skips, (
                f'incomplete pages: unresolved={len(unresolved)}, unexpected_skips={len(unexpected_skips)}')
            assert requests, 'no live translations measured'
            metadata.update(status='PASS', scope='real pipeline calls in Qt offscreen host; warm repeat retains caches')
            if args.desktop:
                metadata['scope'] = 'visible Qt desktop worker queue, completed chapter and repeated batches'
    except BaseException:
        metadata['status'] = 'FAIL'
        (output / 'failure.txt').write_text(traceback.format_exc(), encoding='utf-8')
        raise
    finally:
        stop.set()
        thread.join(timeout=2)
        metadata.update(sessions=sessions, requests=requests, skipped=skipped, finalized_pages=len(finished), peak_tree_rss_bytes=peak[0])
        metadata['peak_gpu_total_used_mib'] = max(
            [gpu_peak[0] or 0] + [r.get('gpu_total_used_mib', 0) for r in metadata['resources']]) or None
        metadata['cancelled_requests'] = sum(e['name'] == 'OllamaRequest' and e['status'] == 'CANCELLED'
                                             for e in trace.events)
        metadata['dispatched_requests'] = len(requests) + metadata['cancelled_requests']
        metadata['inputs_unchanged'] = all(hashlib.sha256(Path(p).read_bytes()).hexdigest() == sha for p, sha in hashes.items())
        metadata['preferences_after_sha256'] = settings_fingerprint()
        metadata['preferences_unchanged'] = preferences_before == metadata['preferences_after_sha256']
        logging.shutdown()
        failed_events = [e for e in trace.events if e['status'] == 'FAIL']
        log_errors = sum(' ERROR ' in line or ' CRITICAL ' in line
                         for line in (output / 'pipeline.log').read_text(encoding='utf-8').splitlines())
        metadata['failed_event_count'] = len(failed_events)
        metadata['logged_error_count'] = log_errors
        if failed_events or log_errors:
            metadata['status'] = 'FAIL'
        if not metadata['inputs_unchanged'] or not metadata['preferences_unchanged']:
            metadata['status'] = 'FAIL'
        (output / 'result.json').write_text(json.dumps(metadata, indent=2), encoding='utf-8')
        trace.flush()
        store.close_cached_connection()
        if not metadata['inputs_unchanged'] or not metadata['preferences_unchanged']:
            raise RuntimeError('Profile changed owner input or preferences; see the failed result')
        if failed_events or log_errors:
            raise RuntimeError('Profile contains failed events or logged errors; see the failed result')


if __name__ == '__main__':
    main()
