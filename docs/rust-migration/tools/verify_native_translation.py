"""Development-only native CLI oracle; default offline, --live only synthetic gemma4."""
from __future__ import annotations

import argparse
import hashlib
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
from pathlib import Path
import subprocess
import threading
import time
import urllib.request

ROOT = Path(__file__).resolve().parents[3]


def synthetic_request():
    return {
        "page_id": "native-translation-synthetic-page", "revision": 7,
        "source_lang": "English", "target_lang": "Thai",
        "blocks": [
            {"block_id": str(index), "source": source, "translation": "", "story_generated_translation": None}
            for index, source in enumerate(["Hello! I'm happy to see you.", "Wait here. I'll be right back.", ""])
        ] + [{"block_id": "manual", "source": "Goodbye.", "translation": "เจ้าของแก้เอง", "story_generated_translation": "AI draft"}],
    }


def verify(binary: Path, live: bool, diagnostic_response: Path | None = None):
    reference = json.loads((ROOT / "docs/rust-migration/fixtures/ollama-gemma4-reference.json").read_text(encoding="utf-8"))
    request = synthetic_request()
    calls = []
    server = None
    if diagnostic_response and (not live or not diagnostic_response.resolve().is_relative_to((ROOT / "build").resolve())):
        raise ValueError("Diagnostic capture is restricted to the synthetic live request and ignored build directory.")
    if live and diagnostic_response is None:
        host, mode = "", "local"
    else:
        class Fixture(BaseHTTPRequestHandler):
            def do_POST(self):
                body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
                calls.append(body)
                if live:
                    forward = urllib.request.Request("http://localhost:11434/api/chat", data=json.dumps(body, ensure_ascii=False).encode(), headers={"Content-Type": "application/json"})
                    with urllib.request.urlopen(forward, timeout=65) as response:
                        encoded = response.read(1024 * 1024)
                    diagnostic_response.write_bytes(encoded)
                else:
                    translations = [{"block_id": str(i), "text": text} for i, text in enumerate(reference["synthetic_translations"][:2])]
                    encoded = json.dumps({"done": True, "done_reason": "stop", "message": {"content": json.dumps({"translations": translations}, ensure_ascii=False)}}, ensure_ascii=False).encode()
                self.send_response(200)
                self.send_header("Content-Length", str(len(encoded)))
                self.end_headers()
                self.wfile.write(encoded)

            def log_message(self, *_args):
                pass

        server = HTTPServer(("127.0.0.1", 0), Fixture)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        host, mode = f"http://127.0.0.1:{server.server_port}", "remote"
    config = {"mode": mode, "host": host, "model": "gemma4:31b-cloud", "api_key": None, "timeout_seconds": 60}
    started = time.monotonic()
    try:
        process = subprocess.run([str(binary)], input=json.dumps({"config": config, "request": request}, ensure_ascii=False), capture_output=True, text=True, encoding="utf-8", timeout=70)
        if process.returncode:
            raise RuntimeError(process.stderr.strip() or "Native translation failed.")
        page = json.loads(process.stdout)
    finally:
        if server:
            server.shutdown()
            server.server_close()
    assert page["page_id"] == request["page_id"] and page["revision"] == 8
    assert [b["block_id"] for b in page["blocks"]] == [b["block_id"] for b in request["blocks"]]
    assert [b["source"] for b in page["blocks"]] == [b["source"] for b in request["blocks"]]
    assert page["blocks"][2]["translation"] == "" and page["blocks"][3] == request["blocks"][3]
    assert all(any("\u0e00" <= c <= "\u0e7f" for c in b["translation"]) for b in page["blocks"][:2])
    if not live:
        assert len(calls) == 1 and calls[0]["stream"] is False and calls[0]["think"] is False
        assert all("images" not in m for m in calls[0]["messages"])
        assert [b["translation"] for b in page["blocks"][:3]] == reference["synthetic_translations"]
    return {"passed": True, "mode": "live-synthetic-only" if live else "offline-python-reference-fixture", "model": config["model"], "text_only": True, "synthetic_input_only": True, "chat_request_count": 1, "elapsed_ms": round((time.monotonic() - started) * 1000, 3), "binary_sha256": hashlib.sha256(binary.read_bytes()).hexdigest(), "oracle_sha256": hashlib.sha256(Path(__file__).read_bytes()).hexdigest(), "checks": ["page/block IDs", "revision increment", "source unchanged", "empty source preserved", "manual correction preserved", "Thai nonempty"], "synthetic_translations": [b["translation"] for b in page["blocks"][:3]]}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--live", action="store_true", help="One synthetic text-only gemma4:31b-cloud chat through local Ollama; no retry.")
    parser.add_argument("--report", type=Path)
    parser.add_argument("--diagnostic-response", type=Path, help="Capture only synthetic live response bytes beneath ignored build; no headers/credentials.")
    args = parser.parse_args()
    report = verify(args.binary.resolve(), args.live, args.diagnostic_response)
    if args.report:
        args.report.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report, ensure_ascii=False, indent=2))
