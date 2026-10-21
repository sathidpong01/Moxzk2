"""Dev-only Paddle-en same-provider oracle; consumes a completed native run.

Never downloads or runs the native executable. bindings.json beside result.json
must bind binary/runtime/models, request/RGB, command/exit code, and all native
result/evidence/profile artifacts. Exit 0 PASS, 1 FAIL, 2 BLOCKED.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import sys

from verify_native_device_matrix import EP, ROOT, read_profile, sha256_file

sys.path.insert(0, str(ROOT))


class Blocked(Exception):
    pass


def local_path(value):
    path = Path(value)
    return (path if path.is_absolute() else ROOT / path).resolve()


def checked_entry(entry):
    path = local_path(entry["path"])
    digest = sha256_file(path)
    if digest != entry["sha256"] or entry.get("sha256_after", digest) != digest:
        raise ValueError(f"Bound file hash differs: {path}")
    return path


def check_bindings(native, request, rgb, provider, evidence):
    path = native / "bindings.json"
    if not path.is_file():
        raise Blocked("Native run lacks contemporaneous bindings.json")
    binding = json.loads(path.read_text(encoding="utf-8"))
    required = {"binary", "runtime", "models", "request_sha256", "rgb_sha256",
                "command", "exit_code", "artifacts"}
    if not required <= binding.keys():
        raise Blocked(f"Incomplete native bindings: {sorted(required - binding.keys())}")
    if binding["exit_code"] != 0:
        raise ValueError("Native command did not exit zero")
    binary, runtime = checked_entry(binding["binary"]), checked_entry(binding["runtime"])
    models = {checked_entry(entry): entry["sha256"] for entry in binding["models"]}
    for name, source in (("request", request), ("rgb", rgb)):
        digest = sha256_file(source)
        if binding[f"{name}_sha256"] != digest or binding.get(f"{name}_sha256_after", digest) != digest:
            raise ValueError(f"Native {name} binding differs")
    command = binding["command"]
    if (len(command) != 8 or local_path(command[0]) != binary
            or local_path(command[1]) != runtime or local_path(command[3]) != request
            or local_path(command[4]) != native or command[6] not in ("before", "after")
            or command[7] != provider):
        raise ValueError("Native command differs from requested provider/input/output")
    if len(models) != 3 or any(not path.is_relative_to(local_path(command[2])) for path in models):
        raise Blocked("Native command/model bindings do not cover the three Paddle artifacts")
    artifacts = {checked_entry(entry) for entry in binding["artifacts"]}
    profiles = [local_path(entry["profile"]) for entry in evidence["profiles"]]
    if len(set(profiles)) != 2 or not all(any(role in path.name for path in profiles)
                                         for role in ("paddle-detector", "paddle-recognition")):
        raise Blocked("Both distinct native Paddle session profiles are required")
    needed = {native / "result.json", native / "evidence.json", *profiles}
    if not needed <= artifacts:
        raise Blocked("Native binding does not cover result, evidence and every profile")
    return binding, runtime, models, profiles


def compare_blocks(request_blocks, actual, expected):
    if len(actual) != len(request_blocks) or len(expected) != len(request_blocks):
        raise ValueError("OCR block count changed")
    fields = ("block_id", "xyxy", "text", "texts", "skipped_small_texts")
    comparisons = []
    for source, native, python in zip(request_blocks, actual, expected):
        if (native["block_id"] != source["block_id"] or native["xyxy"] != source["xyxy"]
                or python["block_id"] != source["block_id"] or python["xyxy"] != source["xyxy"]):
            raise ValueError("OCR changed stable block identity, geometry or order")
        comparisons.append({"block_id": source["block_id"],
                            "fields": {key: native[key] == python[key] for key in fields}})
    return comparisons


def python_oracle(spec, rgb_path, provider, models, runtime, build_info, output, report):
    import numpy as np
    import onnxruntime as ort
    from onnxruntime.capi import onnxruntime_pybind11_state as wrapper
    from modules.ocr.ppocr.engine import PPOCRv5Engine, _make_ppocr_session_options
    from modules.ocr.ppocr.postprocessing import CTCLabelDecoder
    from modules.utils.download import ModelDownloader, ModelID
    from modules.utils.textblock import TextBlock

    def forbidden(*args, **kwargs):
        raise RuntimeError("Development oracle prohibits downloads/cache setup")
    ModelDownloader.get = ModelDownloader.ensure = ModelDownloader.file_path_map = forbidden
    paths = []
    for model_id in (ModelID.PPOCR_V5_DET_MOBILE, ModelID.PPOCR_V5_REC_EN_MOBILE):
        registry = ModelDownloader.registry[model_id]
        for name, digest in zip(registry.files, registry.sha256):
            path = Path(registry.save_dir, name).resolve()
            if not path.is_file() or sha256_file(path) != digest:
                raise Blocked(f"Missing/unpinned existing Paddle artifact: {path}")
            if models.get(path) != digest:
                raise Blocked(f"Native bindings lack matching pinned model/dictionary: {path}")
            paths.append(path)
    python_dll = Path(ort.__file__).parent / "capi" / "onnxruntime.dll"
    report["python"] = {"executable": sys.executable, "ort_version": ort.__version__,
                        "runtime_info": ort.get_build_info(), "wrapper": str(Path(wrapper.__file__).resolve()),
                        "wrapper_sha256": sha256_file(Path(wrapper.__file__)),
                        "runtime_dll": str(python_dll), "profiles": []}
    if ort.get_build_info() != build_info:
        raise Blocked("Python/native ORT build info differs")
    if not python_dll.is_file() or sha256_file(python_dll) != sha256_file(runtime):
        raise Blocked("Native DLL differs from this Python package's runtime DLL")
    report["python"]["runtime_dll_sha256"] = sha256_file(python_dll)
    if EP[provider] not in ort.get_available_providers():
        raise Blocked(f"Python package lacks {EP[provider]}")
    providers = [EP[provider]] + ([EP["cpu"]] if provider != "cpu" else [])
    sessions = []
    engine = PPOCRv5Engine()
    try:
        for role, model in (("detector", paths[0]), ("recognition", next(p for p in paths[1:] if p.suffix == ".onnx"))):
            options = _make_ppocr_session_options(4)
            options.enable_mem_pattern = provider != "directml"
            options.enable_profiling = True
            options.profile_file_prefix = str(output / f"python-{role}")
            session = ort.InferenceSession(str(model), sess_options=options, providers=providers)
            session.disable_fallback()
            sessions.append((role, session))
            if role == "detector":
                engine.det_sess = session
            else:
                engine.rec_sess = session
        engine.decoder = CTCLabelDecoder(dict_path=str(next(p for p in paths if p.suffix == ".txt")))
        blocks = [TextBlock(text_bbox=np.asarray(block["xyxy"], dtype=np.int64),
                            lines=block.get("lines"), direction=block.get("direction", ""),
                            source_lang=block.get("source_lang", ""), script=block.get("script", ""),
                            object_id=block["block_id"]) for block in spec["blocks"]]
        image = np.frombuffer(rgb_path.read_bytes(), dtype=np.uint8).reshape(spec["height"], spec["width"], 3)
        reference = engine.process_image(image, blocks)
        return [{"block_id": block.object_id, "xyxy": block.xyxy.tolist(), "text": block.text,
                 "texts": block.texts, "skipped_small_texts": block.skipped_small_texts} for block in reference]
    finally:
        for role, session in sessions:
            try:
                profile = read_profile(Path(session.end_profiling()), provider)
            except Exception as error:
                profile = {"status": "FAIL", "error": f"{type(error).__name__}: {error}"}
            report["python"]["profiles"].append({"role": role, **profile})


def verify(native, request, provider, output):
    output = output.resolve()
    if output == ROOT / "build" or not output.is_relative_to(ROOT / "build"):
        raise ValueError("--output must be a new directory under ignored build/")
    output.mkdir(parents=True, exist_ok=False)
    report = {"status": "FAIL", "passed": False, "provider": provider,
              "scope": "Paddle-en source fields, stable IDs and geometry; supplied native run vs legacy same-provider Python",
              "performance_claim": False, "quality_corpus": "NOT RUN"}
    try:
        native, request = native.resolve(), request.resolve()
        spec = json.loads(request.read_text(encoding="utf-8"))
        if spec["engine"] != "paddle-en":
            raise ValueError("Only retained Paddle-en is supported")
        rgb = (request.parent / spec["rgb_file"]).resolve()
        if not rgb.is_relative_to(request.parent) or rgb.stat().st_size != spec["width"] * spec["height"] * 3:
            raise ValueError("RGB file escaped request directory or has mismatched dimensions")
        if not 0 < rgb.stat().st_size <= 64 * 1024 * 1024:
            raise ValueError("RGB input outside 64MiB budget")
        if not (native / "bindings.json").is_file():
            raise Blocked("Native run lacks contemporaneous bindings.json")
        evidence = json.loads((native / "evidence.json").read_text(encoding="utf-8"))
        binding, runtime, models, profiles = check_bindings(native, request, rgb, provider, evidence)
        result = json.loads((native / "result.json").read_text(encoding="utf-8"))
        if evidence["provider"] != {"cpu": "Cpu", "cuda": "Cuda", "directml": "DirectMl"}[provider]:
            raise ValueError("Native evidence provider differs")
        if result["engine"] != "paddle-en" or result["runtime_info"] != evidence["runtime_info"]:
            raise ValueError("Native result/evidence runtime or engine differs")
        report["native"] = {"bindings_sha256": sha256_file(native / "bindings.json"),
                            "command": binding["command"], "runtime_info": evidence["runtime_info"],
                            "profiles": [read_profile(path, provider) for path in profiles]}
        if not profiles or any(profile["status"] != "PASS" for profile in report["native"]["profiles"]):
            raise ValueError("Native profile fails actual requested-provider execution")
        expected = python_oracle(spec, rgb, provider, models, runtime, result["runtime_info"], output, report)
        serialized = json.dumps(expected, ensure_ascii=False, indent=2, default=lambda value: value.tolist())
        expected = json.loads(serialized)
        (output / "python-result.json").write_text(serialized, encoding="utf-8")
        report["comparisons"] = compare_blocks(spec["blocks"], result["blocks"], expected)
        if len(report["python"]["profiles"]) != 2 or any(profile["status"] != "PASS" for profile in report["python"]["profiles"]):
            raise ValueError("Python profile fails actual requested-provider execution")
        if not all(all(row["fields"].values()) for row in report["comparisons"]):
            raise ValueError("Legacy Python/native OCR source fields differ")
        check_bindings(native, request, rgb, provider, evidence)
        report["status"] = "PASS"
    except (Blocked, ImportError) as error:
        report.update(status="BLOCKED", error=str(error))
    except Exception as error:
        report.update(status="FAIL", error=f"{type(error).__name__}: {error}")
    report["passed"] = report["status"] == "PASS"
    report["exit_code"] = {"PASS": 0, "FAIL": 1, "BLOCKED": 2}[report["status"]]
    (output / "ocr-provider.json").write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--native-output", type=Path, required=True)
    parser.add_argument("--request", type=Path, required=True)
    parser.add_argument("--provider", choices=tuple(EP), required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    summary = verify(args.native_output, args.request, args.provider, args.output)
    print(json.dumps(summary, ensure_ascii=False))
    raise SystemExit(summary["exit_code"])
