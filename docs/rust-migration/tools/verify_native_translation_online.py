"""Synthetic retained-provider body parity: mocked Python and real native loopback HTTP only."""
from __future__ import annotations

import argparse
import hashlib
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
from pathlib import Path
import subprocess
import sys
import threading
from types import SimpleNamespace
from unittest.mock import Mock, patch

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from modules.translation.config import TranslationConfig
from modules.translation.llm.gemini import GeminiTranslation
from modules.translation.llm.custom import CustomTranslation


def verify(binary: Path):
    records = []
    for provider, model in [("gemini", m) for m in (
        "Gemini-2.5-Flash-Lite", "Gemini-2.5-Pro", "Gemini-3.1-Flash-Lite",
        "Gemini-3.5-Flash-Lite", "Gemini-3.8-Flash",
    )] + [("custom", "synthetic-custom-model")]:
        draft = json.dumps({"translations": [{"block_id": "dialogue", "text": "สวัสดี"}]}, ensure_ascii=False)
        envelope = ({"candidates": [{"finishReason": "STOP", "content": {"parts": [
            {"thought": True, "text": "ignore synthetic thought"}, {"text": draft}
        ]}}]} if provider == "gemini" else {"choices": [{"finish_reason": "stop", "message": {"content": draft}}]})
        captured = []

        class Fixture(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_POST(self):
                captured.append((self.path, json.loads(self.rfile.read(int(self.headers["Content-Length"])))))
                encoded = json.dumps(envelope, ensure_ascii=False).encode()
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(encoded)))
                self.end_headers()
                self.wfile.write(encoded)

        server = HTTPServer(("127.0.0.1", 0), Fixture)
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        origin = f"http://127.0.0.1:{server.server_port}"
        config = {"provider": provider, "model": model, "api_key": "synthetic-key", "timeout_seconds": 30 if provider == "gemini" else 120}
        config["loopback_origin" if provider == "gemini" else "api_url"] = origin if provider == "gemini" else origin + "/owner/v1/"
        request = {"page_id": "synthetic-online-page", "revision": 7, "source_lang": "English", "target_lang": "Thai", "blocks": [
            {"block_id": "dialogue", "source": "Hello.", "translation": "", "story_generated_translation": None},
            {"block_id": "manual", "source": "Protected source.", "translation": "เจ้าของแก้เอง", "story_generated_translation": "AI draft"},
            {"block_id": "empty", "source": "", "translation": "", "story_generated_translation": None},
        ]}
        try:
            proc = subprocess.run([str(binary.resolve())], input=json.dumps({"config": config, "request": request,
                "options": {"temperature": 1.0, "context": {"general_rules": "Synthetic owner guideline."}}}, ensure_ascii=False),
                encoding="utf-8", capture_output=True, timeout=10, check=True)
        finally:
            server.shutdown()
            server.server_close()
            worker.join(2)
        assert len(captured) == 1
        path, native = captured[0]
        page = json.loads(proc.stdout)
        assert page["revision"] == 8 and page["page_id"] == request["page_id"]
        assert [b["source"] for b in page["blocks"]] == [b["source"] for b in request["blocks"]]
        assert [b["block_id"] for b in page["blocks"]] == [b["block_id"] for b in request["blocks"]]
        assert [b["translation"] for b in page["blocks"]] == ["สวัสดี", "เจ้าของแก้เอง", ""]
        if provider == "gemini":
            engine = GeminiTranslation()
            engine.initialize(TranslationConfig(api_key="synthetic-key"), "English", "Thai", model)
            user, system = native["contents"][0]["parts"][0]["text"], native["systemInstruction"]["parts"][0]["text"]
            response = Mock(status_code=200, json=Mock(return_value=envelope))
            with patch("modules.translation.llm.gemini.requests.post", return_value=response) as post:
                assert engine._perform_translation(user, system, None) == draft
            python = post.call_args.kwargs["json"]
            assert path == "/v1beta/models/" + engine.model_api_name + ":generateContent"
        else:
            engine = CustomTranslation()
            settings = SimpleNamespace(ui=SimpleNamespace(tr=lambda text: text), get_credentials=lambda key: {
                "api_key": "synthetic-key", "model": model, "api_url": origin + "/owner/v1/"},
                get_llm_settings=lambda: {"image_input_enabled": False})
            engine.initialize(settings, "English", "Thai", "Custom")
            system, user = [m["content"][0]["text"] for m in native["messages"]]
            response = Mock(json=Mock(return_value=envelope))
            with patch("modules.translation.llm.gpt.requests.post", return_value=response) as post:
                assert engine._perform_translation(user, system, None) == draft
            python = json.loads(post.call_args.kwargs["data"])
            assert path == "/owner/v1/chat/completions"
        assert native == python, f"Retained {provider}/{model} body differs"
        assert post.call_args.kwargs["timeout"] == config["timeout_seconds"]
        assert "synthetic-key" not in json.dumps(native) and "เจ้าของแก้เอง" not in user
        requested = json.loads(user.split("Translate only the following requested blocks:\n", 1)[1])
        assert [b["block_id"] for b in requested] == ["dialogue"]
        records.append({"provider": provider, "model": model, "body_exact": True, "request_count": 1,
            "body_sha256": hashlib.sha256(json.dumps(native, ensure_ascii=False, sort_keys=True).encode()).hexdigest(),
            "identity_source_manual_empty_revision_preserved": True})
    return {"binary_sha256": hashlib.sha256(binary.read_bytes()).hexdigest(),
        "python_adapter_sha256": {name: hashlib.sha256((ROOT / "modules/translation/llm" / (name + ".py")).read_bytes()).hexdigest() for name in ("gemini", "custom", "gpt")},
        "live_api_requests": 0, "native_loopback_requests": len(records), "python_requests_mocked": True,
        "scope": "text-only provider envelope/body policy; shared native prompt quality is not Python prompt equivalence", "cases": records}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    result = verify(args.binary)
    if args.output:
        args.output.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=2))
