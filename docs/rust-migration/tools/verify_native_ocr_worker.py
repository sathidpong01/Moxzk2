"""Actual ProcessingJob GPU evidence and separate unprofiled cancellation runs.

Development only. Uses unchanged legacy OCR algorithms with explicitly aligned
Auto-provider session options. Never launches an LLM or downloads a model.
"""
import argparse
import gc
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(Path(__file__).resolve().parent))
from verify_native_device_matrix import read_profile


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def local_path(path):
    return Path(str(path).removeprefix('\\\\?\\')).resolve(strict=True)


def expected_result(reference, route, runtime):
    if route == 'manga':
        blocks = reference
        for block in blocks:
            block.pop('preprocessing', None)
            block['preprocessing_file'] = None
        return dict(blocks=blocks, runtime_info=runtime, inference_ms=0)
    if route != 'paddle-en':
        raise ValueError('Worker oracle supports manga and supplied-line paddle-en only')
    for block in reference['blocks']:
        for line in block['lines']:
            line['line'] = [float(value) for value in line['line']]
            for key in ('preprocessing', 'logits'):
                line.pop(key, None)
            line.update(preprocessing_file='', logits_file='')
    return dict(engine=route, blocks=reference['blocks'], runtime_info=runtime, inference_ms=0)


def profiles(paths, directory, requested, count):
    directory = local_path(directory)
    resolved = [local_path(path) for path in paths]
    if len(resolved) != count or len(set(resolved)) != count:
        raise ValueError('Missing or duplicated actual session profiles')
    if any(not path.is_relative_to(directory) for path in resolved):
        raise ValueError('Profile escaped the bound worker directory')
    reports = [read_profile(path, requested) for path in resolved]
    if any(report['status'] != 'PASS' for report in reports):
        raise ValueError(f'Actual GPU execution not proved: {reports}')
    return reports


def run(args):
    output = args.output.resolve()
    if not output.is_relative_to(ROOT / 'build') or output == ROOT / 'build':
        raise ValueError('Output must be new and under ignored build/')
    output.mkdir(parents=True, exist_ok=False)
    report = dict(passed=False, provider=args.provider, app_policy='auto',
                  scope='selected actual OCR worker, same-provider semantic oracle and separate unprofiled cancellation',
                  full_chapter='NOT RUN', memory_acceptance='NOT VERIFIED')
    bound = {}
    original_session = None
    sessions = []
    try:
        runtime = args.dll.resolve(strict=True)
        os.environ['PATH'] = str(runtime.parent) + os.pathsep + os.environ.get('PATH', '')
        dll_directory = os.add_dll_directory(str(runtime.parent)) if os.name == 'nt' else None
        import numpy as np
        import onnxruntime as ort
        import verify_native_ocr as oracle

        binary = args.binary.resolve(strict=True)
        request_path = args.request.resolve(strict=True)
        request = json.loads(request_path.read_text(encoding='utf-8'))
        route = request.get('engine', 'manga')
        if route != 'manga' and (route != 'paddle-en' or not any(block.get('lines') is not None for block in request['blocks'])):
            raise ValueError('Choose Manga or the retained supplied-line Paddle-en fixture')
        rgb_path = (request_path.parent / request['rgb_file']).resolve(strict=True)
        if not rgb_path.is_relative_to(request_path.parent):
            raise ValueError('RGB escaped request directory')
        rgb = np.frombuffer(rgb_path.read_bytes(), dtype=np.uint8).reshape(request['height'], request['width'], 3)
        python_runtime = Path(ort.__file__).parent / 'capi/onnxruntime.dll'
        if sha(runtime) != sha(python_runtime):
            raise ValueError('Independent Python and native runtime DLL bytes differ')
        provider = {'cuda': 'CUDAExecutionProvider', 'directml': 'DmlExecutionProvider'}[args.provider]
        if provider not in ort.get_available_providers():
            raise ValueError(f'Requested provider unavailable: {ort.get_available_providers()}')
        python_profiles = output / 'python-profiles'
        python_profiles.mkdir()
        original_session = ort.InferenceSession

        def session(model, *positional, **keywords):
            options = keywords.pop('sess_options', None)
            if options is None or positional:
                raise ValueError('Legacy oracle changed session constructor contract')
            if options.intra_op_num_threads != (1 if route == 'manga' else 4):
                raise ValueError('Legacy/native OCR thread policy differs')
            options.enable_mem_pattern = False
            options.enable_profiling = True
            options.profile_file_prefix = str(python_profiles / (Path(model).stem + '-' + str(len(sessions))))
            keywords['providers'] = [provider, 'CPUExecutionProvider']
            instance = original_session(model, sess_options=options, **keywords)
            instance.disable_fallback()
            sessions.append(instance)
            return instance

        ort.InferenceSession = session
        if route == 'manga':
            model, models, artifacts = oracle.local_engine()
            reference = oracle.python_blocks(model, rgb, request['blocks'])
            model_paths = [models / name for name in artifacts]
            expected_sessions = 3
        else:
            reference, models = oracle.paddle_reference(route, rgb, request['blocks'])
            artifacts = reference.pop('artifacts')
            model_paths = [models / 'ppocr-v5-onnx' / name for name in artifacts]
            expected_sessions = 1
        ort.InferenceSession = original_session
        original_session = None
        python_paths = [Path(instance.end_profiling()) for instance in sessions]
        report['python_profiles'] = profiles(python_paths, python_profiles, args.provider, expected_sessions)
        if route == 'manga':
            del model
        sessions.clear()
        gc.collect()
        expected = output / 'expected.json'
        expected.write_text(json.dumps(expected_result(reference, route, ort.get_build_info()), ensure_ascii=False, indent=2), encoding='utf-8')
        native_request = output / 'request.json'
        request['engine'] = route
        request['rgb_file'] = str(rgb_path)
        native_request.write_text(json.dumps(request, ensure_ascii=False), encoding='utf-8')
        paths = [binary, runtime, python_runtime, request_path, rgb_path, native_request, expected,
                 Path(__file__), ROOT / 'rust/app/src/processing_job.rs',
                 ROOT / 'docs/rust-migration/tools/verify_native_ocr.py'] + model_paths
        paths += list(runtime.parent.glob('*.dll'))
        bound = {str(path.resolve()): sha(path) for path in paths}
        binding = output / 'bindings.json'
        binding.write_text(json.dumps(dict(files_before=bound, runtime_info=ort.get_build_info(),
            actual_policy='Auto', python_providers=[provider, 'CPUExecutionProvider'], memory_pattern=False,
            oracle='unchanged legacy OCR algorithm; provider/session options explicitly substituted'), indent=2), encoding='utf-8')
        env = os.environ.copy()
        env['PATH'] = str(runtime.parent) + os.pathsep + env.get('PATH', '')
        for key, value in dict(REQUEST=native_request, DLL=runtime, MODELS=models,
                               EXPECTED=expected, BINDINGS=binding, PROVIDER='auto').items():
            env['MOXZK_OCR_LIFECYCLE_' + key] = str(value)
        native_directory = output / 'worker-profiles'
        env['MOXZK_OCR_WORKER_PROFILE_DIRECTORY'] = str(native_directory)
        report['commands'] = []
        for mode, test in [('profile', 'real_ocr_worker_provider_profile'), ('timing', 'real_ocr_worker_cancel_lifecycle')]:
            if mode == 'timing':
                del env['MOXZK_OCR_WORKER_PROFILE_DIRECTORY']
            result_path = output / (mode + '-report.json')
            env['MOXZK_OCR_LIFECYCLE_REPORT'] = str(result_path)
            command = [str(binary), 'processing_job::tests::' + test, '--exact', '--ignored', '--nocapture', '--test-threads=1']
            execution = dict(mode=mode, command=command, timeout_seconds=600, exit_code=None)
            report['commands'].append(execution)
            result = subprocess.run(command, env=env, capture_output=True, timeout=600)
            execution['exit_code'] = result.returncode
            (output / (mode + '-stdout.log')).write_bytes(result.stdout)
            (output / (mode + '-stderr.log')).write_bytes(result.stderr)
            actual = json.loads(result_path.read_text(encoding='utf-8')) if result_path.is_file() else {}
            report[mode] = actual
            if mode == 'profile' and 'profile_evidence' in actual:
                report['native_profiles'] = profiles(actual['profile_evidence']['profiles'], native_directory, args.provider, expected_sessions)
            if result.returncode != 0 or not actual.get('passed'):
                raise ValueError(f'Actual worker {mode} failed with exit {result.returncode}')
        report['passed'] = True
    except Exception as error:
        report['failure'] = f'{type(error).__name__}: {error}'
    finally:
        if original_session is not None:
            ort.InferenceSession = original_session
        if bound:
            report['files_after'] = {path: sha(Path(path)) for path in bound}
            report['inputs_unchanged'] = report['files_after'] == bound
            report['passed'] &= report['inputs_unchanged']
        (output / 'worker-evidence.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--binary', type=Path, required=True)
    parser.add_argument('--dll', type=Path, required=True)
    parser.add_argument('--request', type=Path, required=True)
    parser.add_argument('--provider', choices=('cuda', 'directml'), required=True)
    parser.add_argument('--output', type=Path, required=True)
    report = run(parser.parse_args())
    print(json.dumps({key: report.get(key) for key in ('passed', 'provider', 'failure', 'inputs_unchanged')}))
    raise SystemExit(0 if report['passed'] else 1)
