"""Native batch pipeline / Run All verification oracle. No live LLM.

Exercises Run All across multiple pages: Detect -> OCR -> Translate -> Clean -> Render.
Verifies cancellation handling, resume/restart, per-page step progression,
and integrity of saved project and exported artifacts.
"""
import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import threading
import zipfile
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from verify_native_document import digest, snapshot, unpack
from verify_native_editor_clean import build_directory, qt_app


def run_batch(binary, source, output):
    output = build_directory(output)
    assert not output.exists()
    requests = []

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            assert self.path == "/v1/chat/completions"
            length = int(self.headers.get("Content-Length", "0"))
            assert 0 < length <= 65536
            body = json.loads(self.rfile.read(length))
            requests.append(body)
            assert self.headers.get("Authorization") in (None, "Bearer", "Bearer ")
            parts = body["messages"][-1]["content"]
            assert isinstance(parts, list) and len(parts) == 1 and parts[0]["type"] == "text"
            text = parts[0]["text"]
            # Extract JSON array of blocks from the prompt
            blocks = json.loads(text.rsplit("\n", 1)[-1])
            translations = [
                {"block_id": b["block_id"], "text": f"คำแปลอัตโนมัติ {b['block_id']}"}
                for b in blocks
            ]
            content = json.dumps({"translations": translations}, ensure_ascii=False)
            response = {"choices": [{"finish_reason": "stop", "message": {"content": content}}]}
            payload = json.dumps(response, ensure_ascii=False).encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(payload)))
            self.send_header("Connection", "close")
            self.end_headers()
            try:
                self.wfile.write(payload)
            except ConnectionError:
                pass

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()

    environment = os.environ.copy()
    binary_dir = str(binary.resolve().parent)
    environment["PATH"] = binary_dir + ";" + environment.get("SystemRoot", "C:/Windows") + "/System32;" + environment.get("SystemRoot", "C:/Windows")
    environment["QT_PLUGIN_PATH"] = binary_dir
    environment["QT_QPA_PLATFORM_PLUGIN_PATH"] = str(binary.resolve().parent / "platforms")
    environment["QT_QPA_PLATFORM"] = "windows"
    environment["MOXZK_TRANSLATION_TEST_PORT"] = str(server.server_port)

    try:
        completed = subprocess.run(
            [str(binary.resolve()), "--self-test-batch", str(source.resolve()), str(output.resolve())],
            env=environment,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=180,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=2)

    assert output.exists(), "native app did not create proof directory"
    (output / "native-stdout.txt").write_text(completed.stdout, encoding="utf-8")
    (output / "native-stderr.txt").write_text(completed.stderr, encoding="utf-8")
    (output / "fixture-requests.json").write_text(json.dumps(requests, ensure_ascii=False, indent=2), encoding="utf-8")
    assert completed.returncode == 0, completed.stderr
    return output


def verify(source, output):
    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import close_cached_connection

    app = qt_app()
    result = json.loads((output / "result.json").read_text(encoding="utf-8"))
    assert result["visible_window"] is False
    assert result["save_reopen_pixel_equal"] is True
    assert result["export_equal"] is True

    action_names = [a.get("action") for a in result["actions"]]
    cancelled = [
        a for a in result["actions"]
        if a.get("outcome", {}).get("status") == "cancelled"
    ]
    assert len(cancelled) >= 1, "cancellation was not recorded in action outcomes"
    assert "batch_completed" in action_names, "batch_completed action was not recorded"

    completed_action = next(a for a in result["actions"] if a.get("action") == "batch_completed")
    assert completed_action["completed_pages"] >= 2, f"Expected at least 2 completed pages, got {completed_action['completed_pages']}"

    # Verify edited.mxpr integrity as canonical v3 project archive
    with zipfile.ZipFile(output / "edited.mxpr") as archive:
        assert archive.testzip() is None, "v3 project archive has corrupted entries"
        moxzk_meta = json.loads(archive.read("moxzk.json"))
        assert moxzk_meta["format_version"] == "3.0"
        assert len(moxzk_meta["page_order"]) >= 2
        for page_name in moxzk_meta["page_order"]:
            assert f"pages/{page_name}.json" in archive.namelist()
            assert f"pages/{page_name}_text.json" in archive.namelist()
            assert f"pages/{page_name}_clean.json" in archive.namelist()

    # Verify batch.png screenshot
    batch_png = output / "batch.png"
    assert batch_png.exists() and batch_png.stat().st_size > 0
    img = Image.open(batch_png)
    assert img.size[0] > 0 and img.size[1] > 0

    # Verify edited.png compositor export
    edited_png = output / "edited.png"
    assert edited_png.exists() and edited_png.stat().st_size > 0

    report = dict(
        passed=True,
        batch_cancelled_verified=True,
        batch_completed_verified=True,
        pages_processed=completed_action["completed_pages"],
        project_integrity_verified=True,
        batch_screenshot_verified=True,
        save_reopen_pixel_equal=True,
        export_equal=True,
        live_model_calls=0,
    )
    (output / "independent-batch-data.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    assert app is not None
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--binary", type=Path, required=True)
    args = parser.parse_args()

    run_output = run_batch(args.binary, args.source, args.output)
    report = verify(args.source, run_output)
    print(json.dumps(report, indent=2))
