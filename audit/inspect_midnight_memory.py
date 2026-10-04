"""Inspect the recorded real-flow text-only story-memory run without another model."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import statistics
import sys

sys.stdout.reconfigure(encoding="utf-8")
ROOT = Path(__file__).resolve().parents[1]
RESULTS = ROOT / "audit" / "midnight_results"


def read(path):
    return json.loads(path.read_text(encoding="utf-8"))


def inspect(folder="memory_text_baseline"):
    directory = RESULTS / folder
    calls = read(directory / "requests.json")
    history = read(directory / "memory_history.json")
    accepted = {(row["page"], row["memory"]) for row in history}
    previous = ""
    context_checks = 0
    update_checks = 0
    for call in calls:
        assert call["think"] is False
        assert all(message["image_count"] == 0 for message in call["messages"])
        prompt = "\n".join(message["content"] for message in call["messages"])
        if call["kind"] == "translation":
            if previous:
                assert "Automatic story memory (context only; do not translate it):\n" + previous in prompt
                context_checks += 1
        else:
            assert "Existing story memory:\n" + (previous or "(none)") in prompt
            update_checks += 1
            candidate = call.get("content", "").strip()
            if (call["page"], candidate) in accepted:
                previous = candidate

    source_checks = 0
    for path in (RESULTS / "ocr").glob("*.json"):
        snapshot = read(path)
        assert hashlib.sha256(Path(snapshot["path"]).read_bytes()).hexdigest() == snapshot["sha256"]
        source_checks += 1

    metrics = {"translation_context_checks": context_checks,
               "summary_previous_memory_checks": update_checks,
               "accepted_memory_updates": len(history), "source_hash_checks": source_checks,
               "truncated_responses": [call["page"] for call in calls if call.get("done_reason") == "length"]}
    for kind in ("translation", "memory"):
        selected = [call for call in calls if call["kind"] == kind]
        metrics[kind] = {"requests": len(selected),
                         "seconds": round(sum(call["seconds"] for call in selected), 2),
                         "median_seconds": round(statistics.median(call["seconds"] for call in selected), 2)}
    pages = [read(path) for path in directory.glob("Midnight-*.json") if not path.name.endswith(".error.json")]
    metrics["batch"] = {"completed_pages": len(pages),
                        "seconds": round(sum(page["seconds"] for page in pages), 2),
                        "median_seconds": round(statistics.median(page["seconds"] for page in pages), 2),
                        "rendered_items": sum(page["rendered_items"] for page in pages)}
    metrics["summary_characters"] = {"min": min(row["characters"] for row in history),
                                     "max": max(row["characters"] for row in history)}
    (directory / "inspection.json").write_text(json.dumps(metrics, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(metrics, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    inspect(sys.argv[1] if len(sys.argv) > 1 else "memory_text_baseline")
