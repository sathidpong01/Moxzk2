import hashlib
import importlib
from collections import Counter
from pathlib import Path
from types import SimpleNamespace

import pytest

from modules.utils import download
from modules.utils.download import ModelDownloader, ModelID, ModelSpec


def install_assets(tmp_path, monkeypatch, model_id, names):
    content = {name: b'model' for name in names}
    content.update({name: b'[PAD]\n[UNK]\na\n' for name in names if name.endswith('.txt')})
    if 'ocr-opt.txt' in content:
        content['ocr-opt.txt'] = b"character: 'ab'\n"
    content.update({name: b'["Latin", "Japanese"]' for name in names if name.endswith('.json')})
    for name, value in content.items():
        (tmp_path / name).write_bytes(value)
    spec = ModelSpec(model_id, 'https://example.invalid/', names,
                     [hashlib.sha256(content[name]).hexdigest() for name in names], str(tmp_path))
    monkeypatch.setitem(ModelDownloader.registry, model_id, spec)
    original = download.calculate_sha256_checksum
    checked = []

    def checksum(path):
        checked.append(Path(path).name)
        return original(path)

    monkeypatch.setattr(download, 'calculate_sha256_checksum', checksum)
    monkeypatch.setattr(download, '_download_single_file', lambda *args: pytest.fail('Valid assets downloaded again'))
    return content, checked


@pytest.mark.parametrize('kind,model_id,names', [
    ('mobile', ModelID.MANGA_OCR_MOBILE_ONNX,
     ['encoder.onnx', 'decoder_init.onnx', 'decoder_step.onnx', 'vocab.txt']),
    ('manga', ModelID.MANGA_OCR_INT8_ONNX,
     ['encoder_model_int8.onnx', 'decoder_model_int8.onnx', 'vocab.txt']),
    ('script', ModelID.OSD_SCRIPT_DETECTOR_ONNX, ['osd_lstm.onnx', 'osd_labels.json']),
])
def test_multifile_runtime_checks_each_asset_once(tmp_path, monkeypatch, kind, model_id, names):
    _, checked = install_assets(tmp_path, monkeypatch, model_id, names)
    session = SimpleNamespace(get_inputs=lambda: [SimpleNamespace(name='input')],
                              get_outputs=lambda: [SimpleNamespace(name='output')])
    if kind == 'mobile':
        module = importlib.import_module('modules.ocr.manga_ocr.mobile.onnx_engine')
        monkeypatch.setattr(module, '_create_session', lambda path: session)
        runtime = module.MangaOCRMobileONNX()
        assert runtime.vocab == ['[PAD]', '[UNK]', 'a']
    elif kind == 'manga':
        module = importlib.import_module('modules.ocr.manga_ocr.onnx_engine')
        monkeypatch.setattr(module, 'make_session', lambda path, **kwargs: session)
        runtime = module.MangaOCREngineONNX()
        runtime.initialize(device='cpu')
        assert runtime.model.vocab == ['[PAD]', '[UNK]', 'a']
    else:
        module = importlib.import_module('modules.detection.script_detection')
        monkeypatch.setattr(module.ort, 'InferenceSession', lambda *args, **kwargs: session)
        runtime = module.ScriptDetector()
        runtime.initialize()
        runtime.initialize()
        assert runtime.labels == ['Latin', 'Japanese']
    assert Counter(checked) == Counter(names)


@pytest.mark.parametrize('module_name,class_name,model_id', [
    ('lama', 'LaMa', ModelID.LAMA_ONNX),
    ('aot', 'AOT', ModelID.AOT_ONNX),
    ('mi_gan', 'MIGAN', ModelID.MIGAN_ONNX),
])
def test_inpainter_initialization_checks_model_once(tmp_path, monkeypatch, module_name, class_name, model_id):
    _, checked = install_assets(tmp_path, monkeypatch, model_id, ['weights.onnx'])
    module = importlib.import_module('modules.inpainting.' + module_name)
    session = object()
    monkeypatch.setattr(module, 'make_session', lambda *args, **kwargs: session)
    runtime_class = getattr(module, class_name)
    runtime = runtime_class.__new__(runtime_class)
    if module_name == 'mi_gan':
        runtime.use_pipeline_for_onnx = False
    runtime.init_model('cpu', backend='onnx')
    assert runtime.session is session
    assert checked == ['weights.onnx']


@pytest.mark.parametrize('broken', ['missing', 'corrupt'])
def test_asset_preparation_repairs_changed_files_without_global_validation_cache(tmp_path, monkeypatch, broken):
    names = ['encoder.onnx', 'vocab.txt']
    content, checked = install_assets(tmp_path, monkeypatch, ModelID.MANGA_OCR_INT8_ONNX, names)
    paths = ModelDownloader.file_path_map(ModelID.MANGA_OCR_INT8_ONNX)
    assert Counter(checked) == Counter(names)
    target = Path(paths['encoder.onnx'])
    if broken == 'missing':
        target.unlink()
    else:
        target.write_bytes(b'corrupt')
    repaired = []

    def download_asset(url, path, expected):
        value = content[Path(path).name]
        assert hashlib.sha256(value).hexdigest() == expected
        Path(path).write_bytes(value)
        repaired.append(Path(path).name)

    monkeypatch.setattr(download, '_download_single_file', download_asset)
    ModelDownloader.file_path_map(ModelID.MANGA_OCR_INT8_ONNX)
    assert repaired == ['encoder.onnx']
    assert target.read_bytes() == content['encoder.onnx']
    assert checked.count('vocab.txt') == 2


def test_explicit_spec_path_lookup_uses_supplied_asset_set(tmp_path, monkeypatch):
    model_id = ModelID.MANGA_OCR_INT8_ONNX
    content, _ = install_assets(tmp_path, monkeypatch, model_id, ['registered.onnx'])
    local = tmp_path / 'local.onnx'
    local.write_bytes(content['registered.onnx'])
    explicit = ModelSpec(model_id, 'https://example.invalid/', ['remote.onnx'],
                         [hashlib.sha256(local.read_bytes()).hexdigest()], str(tmp_path),
                         save_as={'remote.onnx': 'local.onnx'})
    assert ModelDownloader.file_path_map(explicit) == {'local.onnx': str(local)}
    assert ModelDownloader.primary_path(explicit) == str(local)
    assert ModelDownloader.get_file_path(explicit, 'remote.onnx') == str(local)


def test_pororo_initialization_prepares_options_and_models_together(tmp_path, monkeypatch):
    names = ['ocr-opt.txt', 'craft.onnx', 'brainocr.onnx']
    _, checked = install_assets(tmp_path, monkeypatch, ModelID.PORORO_ONNX, names)
    module = importlib.import_module('modules.ocr.pororo.onnx_engine')
    created = []

    def session(path, **kwargs):
        created.append(Path(path).name)
        return object()

    monkeypatch.setattr(module, 'make_session', session)
    runtime = module.PororoOCREngineONNX()
    assert checked == []
    runtime.initialize(device='cpu', use_text_lines=True)
    assert runtime.opt2val['vocab'] == ['[blank]', 'a', 'b']
    assert created == ['brainocr.onnx']
    runtime._ensure_det_session()
    assert created == ['brainocr.onnx', 'craft.onnx']
    assert Counter(checked) == Counter(names)
