"""W7 evidence collector. Exit 0 PASS, 1 FAIL, 2 BLOCKED; never infers GPU use from session creation."""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
import hashlib
import json
import math
import os
from pathlib import Path
import subprocess
import time

ROOT = Path(__file__).resolve().parents[3]
PROVIDERS = ("cpu", "cuda", "directml", "auto", "strict_cuda", "strict_directml")
EP = {"cpu": "CPUExecutionProvider", "cuda": "CUDAExecutionProvider", "directml": "DmlExecutionProvider"}


def sha256_file(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_profile(path: Path, requested: str) -> dict:
    """Count executed kernels, not session metadata or repeated nodes as new nodes."""
    evidence = {"status": "FAIL", "path": str(path), "sha256": None, "providers": {}}
    try:
        evidence["sha256"] = sha256_file(path)
        events = json.loads(path.read_text(encoding="utf-8"))
        if not isinstance(events, list):
            raise ValueError("ORT profile must be an event array")
        counts = Counter()
        nodes = defaultdict(set)
        operations = defaultdict(Counter)
        for event in events:
            if not isinstance(event, dict):
                raise ValueError("profile event is not an object")
            if event.get("cat") != "Node" or not str(event.get("name", "")).endswith("_kernel_time"):
                continue
            args = event.get("args")
            if not isinstance(args, dict) or not isinstance(args.get("provider"), str) or not args["provider"]:
                raise ValueError("kernel event missing provider")
            if "node_index" not in args or not isinstance(args.get("op_name"), str):
                raise ValueError("kernel event missing node_index/op_name")
            provider = args["provider"]
            counts[provider] += 1
            nodes[provider].add(str(args["node_index"]))
            operations[provider][args["op_name"]] += 1
        evidence["providers"] = {
            provider: {"kernel_event_count": count, "unique_node_count": len(nodes[provider]),
                       "op_event_counts": dict(operations[provider])}
            for provider, count in counts.items()
        }
        if not counts:
            raise ValueError("profile contains no executed kernels")
        target = requested.removeprefix("strict_")
        if target == "cpu" and set(counts) != {EP["cpu"]}:
            raise ValueError("explicit CPU run executed non-CPU kernels")
        if target in ("cuda", "directml") and not counts[EP[target]]:
            raise ValueError(f"requested {target} has no matching GPU kernels")
        evidence["status"] = "PASS"
    except (OSError, ValueError, TypeError) as error:
        evidence["error"] = str(error)
    return evidence


def sample_child_memory(process) -> dict:
    info = process.memory_info()
    return {"rss_bytes": info.rss, "windows_peak_working_set_bytes": getattr(info, "peak_wset", None)}


def sample_pid_vram(pid: int) -> int:
    result = subprocess.run(
        ["nvidia-smi", "--query-compute-apps=pid,used_gpu_memory", "--format=csv,noheader,nounits"],
        capture_output=True, text=True, timeout=2,
    )
    if result.returncode:
        raise RuntimeError(result.stderr.strip() or "nvidia-smi failed")
    values = []
    for row in result.stdout.splitlines():
        fields = [part.strip() for part in row.split(",")]
        if len(fields) == 2 and fields[0] == str(pid):
            try:
                values.append(int(fields[1]) * 1024 * 1024)
            except ValueError as error:
                raise RuntimeError("per-PID VRAM unavailable (WDDM/N/A)") from error
    if not values:
        raise RuntimeError("per-PID VRAM unavailable (no process row)")
    return sum(values)


def run_child(command: list[str], env: dict, log_prefix: Path, timeout: float = 120) -> dict:
    """Sample the inference child while alive; file logs avoid pipe-buffer deadlocks."""
    result = {"command": command, "exit_code": None, "status": "FAIL", "errors": [],
              "stdout_path": str(log_prefix) + ".stdout.txt", "stderr_path": str(log_prefix) + ".stderr.txt"}
    memory = {"status": "BLOCKED", "sample_count": 0, "peak_rss_bytes": None,
              "windows_peak_working_set_bytes": None, "errors": []}
    vram = {"status": "BLOCKED", "sample_count": 0, "peak_bytes": None, "errors": []}
    result.update(memory=memory, vram=vram)
    start = time.monotonic()
    try:
        import psutil
    except ImportError:
        psutil = None
        memory["errors"].append("psutil unavailable")
    try:
        with open(result["stdout_path"], "x", encoding="utf-8") as stdout, open(result["stderr_path"], "x", encoding="utf-8") as stderr:
            with subprocess.Popen(command, env=env, stdout=stdout, stderr=stderr) as child:
                result["pid"] = child.pid
                process = None
                if psutil:
                    try:
                        process = psutil.Process(child.pid)
                    except Exception as error:
                        memory["errors"].append(str(error))
                while child.poll() is None:
                    if time.monotonic() - start > timeout:
                        child.kill()
                        result["errors"].append(f"timeout after {timeout}s")
                        break
                    if process:
                        try:
                            sample = sample_child_memory(process)
                            memory["sample_count"] += 1
                            memory["peak_rss_bytes"] = max(memory["peak_rss_bytes"] or 0, sample["rss_bytes"])
                            peak = sample["windows_peak_working_set_bytes"]
                            if peak is not None:
                                memory["windows_peak_working_set_bytes"] = max(memory["windows_peak_working_set_bytes"] or 0, peak)
                        except Exception as error:
                            memory["errors"].append(str(error))
                    try:
                        measured = sample_pid_vram(child.pid)
                        vram["sample_count"] += 1
                        vram["peak_bytes"] = max(vram["peak_bytes"] or 0, measured)
                    except Exception as error:
                        if str(error) not in vram["errors"]:
                            vram["errors"].append(str(error))
                    time.sleep(0.05)
                result["exit_code"] = child.wait()
        result["status"] = "PASS" if result["exit_code"] == 0 and not result["errors"] else "FAIL"
    except Exception as error:
        result["errors"].append(str(error))
    result["wall_ms_with_profiling_and_sampling"] = (time.monotonic() - start) * 1000
    memory["ram_budget_bytes"] = 2048 * 1024 * 1024
    if memory["sample_count"]:
        peak = max(memory["peak_rss_bytes"], memory["windows_peak_working_set_bytes"] or 0)
        memory["status"] = "FAIL" if peak >= memory["ram_budget_bytes"] else "PASS" if not memory["errors"] else "BLOCKED"
    if vram["sample_count"] and not vram["errors"]:
        vram["status"] = "PASS"
    vram["bound_status"] = "NOT RUN"
    vram["bound_reason"] = "Per-PID samples are observations; VRAM budget and repeated-run cleanup acceptance remain unverified"
    return result


def run_image_inference(binary: Path, dll: Path, model: Path, kind: str, image_path: Path,
                        mask_path: str, output_dir: Path, provider: str, env: dict,
                        probe: dict | None = None) -> dict:
    prefix = output_dir.parent / (output_dir.name + "-profile")
    run_env = dict(env, MOXZK_PROVIDER=provider, MOXZK_PROFILE_PREFIX=str(prefix.resolve()))
    run = run_child([str(binary), "image", str(dll), str(model), kind, str(image_path), mask_path, str(output_dir)], run_env, prefix)
    run["requested_provider"] = provider
    sidecar_path = Path(str(prefix) + ".result.json")
    run["sidecar_path"] = str(sidecar_path)
    try:
        sidecar = json.loads(sidecar_path.read_text(encoding="utf-8"))
        run["sidecar"] = sidecar
        run["sidecar_sha256"] = sha256_file(sidecar_path)
        if sidecar["requested_provider"] != provider:
            raise ValueError("sidecar provider does not match request")
        if sidecar.get("profile_path") is not None:
            profile = Path(sidecar["profile_path"])
            if not profile.is_absolute():
                raise ValueError("native profile path must be absolute")
            run["profile"] = read_profile(profile, provider)
        if run["status"] != "PASS" or sidecar["operation_status"] != "PASS":
            raise ValueError(sidecar.get("error") or sidecar.get("profile_error") or "native operation failed")
        if "profile" not in run:
            raise ValueError("native operation produced no profile")
        run["status"] = run["profile"]["status"]
        if run["status"] == "PASS":
            run["result"] = json.loads((output_dir / "image-result.json").read_text(encoding="utf-8"))
    except (OSError, ValueError, TypeError, KeyError) as error:
        run["status"] = "FAIL"
        run["errors"].append(str(error))
    if provider.removeprefix("strict_") in ("cuda", "directml") and probe and probe.get("runtime_reports_provider") is False and run["exit_code"] not in (None, 0):
        run["status"] = "BLOCKED"
        run["reason"] = "Runtime explicitly reports requested GPU provider unsupported; no GPU acceptance"
    return run


def audit_pe_imports(path: Path) -> list[str]:
    import pefile
    with pefile.PE(str(path)) as pe:
        return [entry.dll.decode("utf-8", "replace") for entry in getattr(pe, "DIRECTORY_ENTRY_IMPORT", [])]


def report_exit_code(report: dict) -> int:
    statuses = report["required_checks"].values()
    return 1 if "FAIL" in statuses else 0 if report["passed"] else 2


def verify_device_matrix(stage_dir: Path, output_dir: Path, models_dir: Path, test_page: Path) -> Path:
    output_dir.mkdir(parents=True, exist_ok=False)
    report_file = output_dir / "device-matrix.json"
    checks = {name: "NOT RUN" for name in ("inputs", "hardware", "pe_audit", "providers", "parity", "ram", "vram_bounds", "cleanup", "cancellation", "multilingual_quality")}
    report = {"workstream": "W7", "passed": False, "status": "BLOCKED", "required_checks": checks,
              "timestamp": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()), "runs": {}, "probes": {},
              "measurement_scope": "One profiled run per engine/provider. Timings include tracing and sampling; no speed comparison or inference-speed claim.",
              "cancellation": {"status": "NOT RUN", "reason": "Reviewed explicit-provider <200ms cancellation and same-session recovery evidence required"}}
    try:
        import numpy as np
        from PIL import Image
        models = {"detector": models_dir / "detection/detector-v4-s_int8.onnx", "aot": models_dir / "inpainting/aot.onnx", "lama": models_dir / "inpainting/lama-manga-dynamic.onnx"}
        binary = stage_dir / "moxzk-vision-spike.exe"
        dll = stage_dir / "onnxruntime.dll"
        paths = [binary, dll, stage_dir / "moxzk-native-app.exe", stage_dir / "libmoxzk_qt_text.dll", test_page, *models.values()]
        report["inputs"] = {}
        for path in paths:
            report["inputs"][str(path)] = {"sha256": sha256_file(path)}
        checks["inputs"] = "PASS"
        env = dict(os.environ, PATH=str(stage_dir.resolve()) + os.pathsep + os.environ.get("PATH", ""), QT_QPA_PLATFORM="windows", QT_PLUGIN_PATH=str(stage_dir.resolve()), QT_QPA_PLATFORM_PLUGIN_PATH=str(stage_dir.resolve() / "platforms"))
        hardware = run_child(["nvidia-smi", "--query-gpu=name,driver_version,memory.total", "--format=csv,noheader"], env, output_dir / "hardware", 10)
        report["hardware"] = hardware
        checks["hardware"] = "PASS" if hardware["status"] == "PASS" else "BLOCKED"
        try:
            report["pe_audit"] = {path.name: audit_pe_imports(path) for path in paths[:4]}
            checks["pe_audit"] = "FAIL" if any(any(word in entry.lower() for word in ("python", "pyside", "shiboken")) for imports in report["pe_audit"].values() for entry in imports) else "PASS"
        except Exception as error:
            report["pe_audit_error"] = str(error)
            checks["pe_audit"] = "BLOCKED"
        with Image.open(test_page) as page:
            mask = np.zeros((page.height, page.width), dtype=np.uint8)
        mask[55:85, 45:85] = 255
        mask_file = output_dir / "test-clean-mask.png"
        Image.fromarray(mask).save(mask_file)
        for kind, model in models.items():
            probe = run_child([str(binary), "probe-device", str(dll), str(model)], env, output_dir / f"probe-{kind}", 60)
            report["probes"][kind] = probe
            probe_data = {}
            if probe["status"] == "PASS":
                try:
                    probe_data = json.loads(Path(probe["stdout_path"]).read_text(encoding="utf-8"))
                    probe["session_construction_only"] = probe_data
                except (OSError, ValueError) as error:
                    probe["status"] = "FAIL"
                    probe["errors"].append(str(error))
            report["runs"][kind] = {}
            for provider in PROVIDERS:
                report["runs"][kind][provider] = run_image_inference(binary, dll, model, kind, test_page, "-" if kind == "detector" else str(mask_file), output_dir / f"{kind}-{provider}", provider, env, probe_data.get(provider))
        runs = [run for engine in report["runs"].values() for run in engine.values()]
        checks["providers"] = "FAIL" if any(run["status"] == "FAIL" for run in runs) or any(probe["status"] == "FAIL" for probe in report["probes"].values()) else "BLOCKED" if any(run["status"] == "BLOCKED" for run in runs) else "PASS"
        checks["ram"] = "FAIL" if any(run["memory"]["status"] == "FAIL" for run in runs) else "PASS" if all(run["memory"]["status"] == "PASS" for run in runs) else "BLOCKED"
        checks["vram_bounds"] = "BLOCKED"
        report["parity"] = {}
        for kind, engine in report["runs"].items():
            for provider in ("cuda", "directml", "strict_cuda", "strict_directml"):
                key = f"{kind}-{provider}-vs-cpu"
                comparison = {"status": "BLOCKED", "reason": "Both provider claims must pass before parity comparison"}
                report["parity"][key] = comparison
                if engine["cpu"]["status"] != "PASS" or engine[provider]["status"] != "PASS":
                    continue
                if kind == "detector":
                    comparison.update(status="PASS" if all(engine["cpu"]["result"][field] == engine[provider]["result"][field] for field in ("bubble_boxes", "text_boxes")) else "FAIL", tolerance="exact boxes")
                else:
                    cpu = np.asarray(Image.open(output_dir / f"{kind}-cpu/cleaned.png"))
                    gpu = np.asarray(Image.open(output_dir / f"{kind}-{provider}/cleaned.png"))
                    if cpu.shape != gpu.shape:
                        comparison.update(status="FAIL", reason="image dimensions differ")
                        continue
                    diff = np.abs(cpu.astype(np.int32) - gpu.astype(np.int32))
                    mse = float(np.mean(diff ** 2))
                    maximum = int(diff.max())
                    psnr = 10 * math.log10(255 ** 2 / mse) if mse else 999.0
                    comparison.update(status="PASS" if maximum <= 1 and psnr >= 40 else "FAIL", max_pixel_error=maximum, mse=mse, psnr_db=psnr, max_error_limit=1, min_psnr_db=40)
        statuses = [item["status"] for item in report["parity"].values()]
        checks["parity"] = "FAIL" if "FAIL" in statuses else "BLOCKED" if "BLOCKED" in statuses else "PASS"
    except Exception as error:
        report["error"] = f"{type(error).__name__}: {error}"
        checks["inputs" if checks["inputs"] != "PASS" else "providers"] = "FAIL"
    finally:
        report["passed"] = all(status == "PASS" for status in checks.values())
        report["exit_code"] = report_exit_code(report)
        report["status"] = {0: "PASS", 1: "FAIL", 2: "BLOCKED"}[report["exit_code"]]
        report_file.write_text(json.dumps(report, indent=2), encoding="utf-8")
    return report_file


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--stage", type=Path, default=ROOT / "build/native-editor-story-incremental-stage-01")
    parser.add_argument("--output", type=Path, required=True, help="New output directory; existing evidence is never overwritten")
    parser.add_argument("--models", type=Path, default=Path(os.environ.get("LOCALAPPDATA", "")) / "Moxzk/models")
    parser.add_argument("--test-page", type=Path, default=ROOT / "build/test-page-0.png")
    args = parser.parse_args()
    try:
        path = verify_device_matrix(args.stage.resolve(), args.output.resolve(), args.models.resolve(), args.test_page.resolve())
    except FileExistsError:
        parser.error("--output must be a new directory")
    report = json.loads(path.read_text(encoding="utf-8"))
    print(f"{report['status']}: {path}")
    return report["exit_code"]


if __name__ == "__main__":
    raise SystemExit(main())
