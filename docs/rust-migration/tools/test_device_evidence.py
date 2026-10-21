"""Offline fixtures for W7 provider evidence and child resource accounting."""
import json
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import verify_native_device_matrix as matrix


def kernel(provider="CPUExecutionProvider", node="0", op="Conv"):
    return {"cat": "Node", "name": f"{node}_kernel_time", "args": {"provider": provider, "node_index": node, "op_name": op}}


class ProfileEvidenceTests(unittest.TestCase):
    def parse(self, data, provider="cpu"):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "profile.json"
            path.write_text(json.dumps(data), encoding="utf-8")
            return matrix.read_profile(path, provider)

    def test_cpu_counts_executed_kernels_and_unique_nodes(self):
        evidence = self.parse([kernel(), kernel(), kernel(node="1", op="Shape"), {"cat": "Session", "name": "model_run"}])
        self.assertEqual(evidence["status"], "PASS")
        self.assertEqual(evidence["providers"]["CPUExecutionProvider"]["kernel_event_count"], 3)
        self.assertEqual(evidence["providers"]["CPUExecutionProvider"]["unique_node_count"], 2)
        self.assertEqual(len(evidence["sha256"]), 64)

    def test_gpu_can_have_cpu_shape_nodes(self):
        evidence = self.parse([kernel(op="Shape"), kernel("CUDAExecutionProvider", "1"), kernel("CUDAExecutionProvider", "1")], "cuda")
        self.assertEqual(evidence["status"], "PASS")
        self.assertEqual(evidence["providers"]["CUDAExecutionProvider"]["unique_node_count"], 1)

    def test_cpu_fallback_does_not_prove_gpu(self):
        for requested in ("cuda", "directml", "strict_cuda", "strict_directml"):
            with self.subTest(requested=requested):
                self.assertEqual(self.parse([kernel()], requested)["status"], "FAIL")

    def test_wrong_gpu_and_gpu_under_cpu_fail(self):
        self.assertEqual(self.parse([kernel("DmlExecutionProvider")], "cuda")["status"], "FAIL")
        self.assertEqual(self.parse([kernel("CUDAExecutionProvider")], "cpu")["status"], "FAIL")
        self.assertEqual(self.parse([kernel("DmlExecutionProvider")], "strict_directml")["status"], "PASS")

    def test_auto_reports_observed_providers(self):
        evidence = self.parse([kernel()], "auto")
        self.assertEqual(evidence["status"], "PASS")
        self.assertEqual(set(evidence["providers"]), {"CPUExecutionProvider"})
        self.assertNotIn("selected_provider", evidence)

    def test_empty_missing_provider_and_malformed_fail(self):
        missing = kernel()
        del missing["args"]["provider"]
        for data in ([], {}, [missing], ["invalid"], [{"cat": "Session", "name": "model_run"}]):
            with self.subTest(data=data):
                self.assertEqual(self.parse(data)["status"], "FAIL")
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "bad.json"
            path.write_text("invalid json", encoding="utf-8")
            self.assertEqual(matrix.read_profile(path, "cpu")["status"], "FAIL")
            self.assertEqual(matrix.read_profile(path.with_name("absent.json"), "cpu")["status"], "FAIL")


class ChildEvidenceTests(unittest.TestCase):
    def test_memory_uses_supplied_child_and_windows_peak(self):
        child = SimpleNamespace(memory_info=lambda: SimpleNamespace(rss=123, peak_wset=456))
        self.assertEqual(matrix.sample_child_memory(child), {"rss_bytes": 123, "windows_peak_working_set_bytes": 456})

    def test_vram_is_per_pid_and_na_is_blocked(self):
        with patch.object(matrix.subprocess, "run", return_value=SimpleNamespace(returncode=0, stdout="42, 12\n99, 6000\n", stderr="")):
            self.assertEqual(matrix.sample_pid_vram(42), 12 * 1024 * 1024)
            with self.assertRaisesRegex(RuntimeError, "no process row"):
                matrix.sample_pid_vram(7)
        with patch.object(matrix.subprocess, "run", return_value=SimpleNamespace(returncode=0, stdout="42, [N/A]\n", stderr="")):
            with self.assertRaisesRegex(RuntimeError, "WDDM/N/A"):
                matrix.sample_pid_vram(42)
        with patch.object(matrix.subprocess, "run", return_value=SimpleNamespace(returncode=1, stdout="", stderr="unsupported")):
            with self.assertRaisesRegex(RuntimeError, "unsupported"):
                matrix.sample_pid_vram(42)

    def run_fake_child(self, sample):
        child = SimpleNamespace(pid=123, poll=unittest.mock.Mock(side_effect=[None, 0]), wait=lambda: 0)
        context = unittest.mock.MagicMock()
        context.__enter__.return_value = child
        with tempfile.TemporaryDirectory() as directory, patch.object(matrix.subprocess, "Popen", return_value=context), patch("psutil.Process") as process, patch.object(matrix, "sample_child_memory", side_effect=sample), patch.object(matrix, "sample_pid_vram", side_effect=RuntimeError("N/A")), patch.object(matrix.time, "sleep"):
            result = matrix.run_child(["fixture.exe"], {}, Path(directory) / "child")
            process.assert_called_once_with(123)
            self.assertEqual(result["exit_code"], 0)
            self.assertEqual(result["vram"]["status"], "BLOCKED")
            self.assertEqual(result["vram"]["sample_count"], 0)
            return result

    def test_child_peak_is_recorded_not_verifier_rss(self):
        result = self.run_fake_child([{"rss_bytes": 100, "windows_peak_working_set_bytes": 200}])
        self.assertEqual(result["memory"]["sample_count"], 1)
        self.assertEqual(result["memory"]["peak_rss_bytes"], 100)
        self.assertEqual(result["memory"]["windows_peak_working_set_bytes"], 200)
        self.assertEqual(result["memory"]["status"], "PASS")

    def test_sampler_error_never_proves_ram_bound(self):
        result = self.run_fake_child([RuntimeError("access denied")])
        self.assertEqual(result["memory"]["status"], "BLOCKED")
        self.assertEqual(result["memory"]["sample_count"], 0)
        self.assertIn("access denied", result["memory"]["errors"])

    def test_child_start_failure_retains_command_and_error(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(matrix.subprocess, "Popen", side_effect=OSError("missing executable")):
            result = matrix.run_child(["missing.exe"], {}, Path(directory) / "failure")
        self.assertEqual(result["status"], "FAIL")
        self.assertEqual(result["command"], ["missing.exe"])
        self.assertIsNone(result["exit_code"])
        self.assertIn("missing executable", result["errors"])


class ReportTests(unittest.TestCase):
    def test_successful_provider_parity_does_not_close_unverified_requirements(self):
        from PIL import Image

        def fake_child(command, env, prefix, timeout=120):
            stdout = Path(str(prefix) + ".stdout.txt")
            stdout.write_text(json.dumps({provider: {"runtime_reports_provider": True, "session_created": True, "session_creation_ms": 1, "inference_verified": False} for provider in matrix.PROVIDERS}), encoding="utf-8")
            return {"status": "PASS", "stdout_path": str(stdout), "errors": []}

        def fake_inference(binary, dll, model, kind, page, mask, output, provider, env, probe):
            output.mkdir()
            Image.new("RGB", (100, 100)).save(output / "cleaned.png")
            return {"status": "PASS", "memory": {"status": "PASS"}, "result": {"bubble_boxes": [], "text_boxes": []}}

        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory)
            stage = base / "stage"
            stage.mkdir()
            for name in ("onnxruntime.dll", "moxzk-vision-spike.exe", "moxzk-native-app.exe", "libmoxzk_qt_text.dll"):
                (stage / name).write_bytes(b"fixture")
            for name in ("detection/detector-v4-s_int8.onnx", "inpainting/aot.onnx", "inpainting/lama-manga-dynamic.onnx"):
                path = base / "models" / name
                path.parent.mkdir(exist_ok=True, parents=True)
                path.write_bytes(b"fixture")
            page = base / "page.png"
            Image.new("RGB", (100, 100)).save(page)
            with patch.object(matrix, "run_child", side_effect=fake_child), patch.object(matrix, "run_image_inference", side_effect=fake_inference), patch.object(matrix, "audit_pe_imports", return_value=[]):
                report = json.loads(matrix.verify_device_matrix(stage, base / "report", base / "models", page).read_text(encoding="utf-8"))
            self.assertEqual(report["required_checks"]["providers"], "PASS")
            self.assertEqual(report["required_checks"]["parity"], "PASS")
            self.assertEqual(report["required_checks"]["cancellation"], "NOT RUN")
            self.assertEqual(report["required_checks"]["vram_bounds"], "BLOCKED")
            self.assertFalse(report["passed"])
            self.assertEqual(report["exit_code"], 2)

    def test_native_run_requires_sidecar_and_actual_gpu_profile(self):
        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory)
            output = base / "cuda"
            output.mkdir()
            (output / "image-result.json").write_text("{}", encoding="utf-8")
            profile = base / "raw.json"
            profile.write_text(json.dumps([kernel()]), encoding="utf-8")
            sidecar = base / "cuda-profile.result.json"
            sidecar.write_text(json.dumps({"requested_provider": "cuda", "operation_status": "PASS", "profile_path": str(profile)}), encoding="utf-8")
            child = {"status": "PASS", "exit_code": 0, "errors": []}
            with patch.object(matrix, "run_child", return_value=child):
                result = matrix.run_image_inference(base, base, base, "aot", base, "-", output, "cuda", {}, {"runtime_reports_provider": False})
            self.assertEqual(result["status"], "FAIL")
            self.assertNotIn("result", result)

    def test_explicit_unsupported_provider_is_blocked_only_after_native_failure(self):
        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory)
            for exit_code, expected in ((1, "BLOCKED"), (None, "FAIL"), (0, "FAIL")):
                with self.subTest(exit_code=exit_code), patch.object(matrix, "run_child", return_value={"status": "FAIL", "exit_code": exit_code, "errors": []}):
                    result = matrix.run_image_inference(base, base, base, "aot", base, "-", base / "cuda", "cuda", {}, {"runtime_reports_provider": False})
                    self.assertEqual(result["status"], expected)

    def test_early_failure_always_writes_false_report(self):
        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory)
            path = matrix.verify_device_matrix(base / "missing-stage", base / "new-report", base / "missing-models", base / "missing.png")
            report = json.loads(path.read_text(encoding="utf-8"))
            self.assertFalse(report["passed"])
            self.assertEqual(report["status"], "FAIL")
            self.assertEqual(report["exit_code"], 1)
            self.assertEqual(report["required_checks"]["cancellation"], "NOT RUN")
            with self.assertRaises(FileExistsError):
                matrix.verify_device_matrix(base, path.parent, base, base)
            self.assertEqual(json.loads(path.read_text(encoding="utf-8")), report)

    def test_incomplete_matrix_is_nonzero(self):
        self.assertEqual(matrix.report_exit_code({"passed": False, "required_checks": {"gpu": "BLOCKED"}}), 2)
        self.assertEqual(matrix.report_exit_code({"passed": False, "required_checks": {"cancel": "NOT RUN"}}), 2)
        self.assertEqual(matrix.report_exit_code({"passed": False, "required_checks": {"gpu": "FAIL", "cancel": "NOT RUN"}}), 1)
        self.assertEqual(matrix.report_exit_code({"passed": True, "required_checks": {"cpu": "PASS"}}), 0)


if __name__ == "__main__":
    unittest.main()
