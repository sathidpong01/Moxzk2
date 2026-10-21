"""Synthetic Python/native context parity oracle. No service calls or owner content."""
from __future__ import annotations

import argparse
from copy import deepcopy
import json
from pathlib import Path
import subprocess
import sys
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from modules.translation.project_context import matching_glossary, parse_glossary, user_translation_context
from modules.translation.story_context import build_story_continuity_context
from modules.translation.story_facts import digest, memory_context, memory_text


def cases():
    block = {"block_id": "hero", "source": "STRASSEへ行こう。彼は兄です。", "translation": "", "story_generated_translation": None}
    context = {"general_rules": "Natural Thai.", "story_notes": "In this scene, the speaker is a man; uncertainty elsewhere remains.", "story_rules": "Keep the older brother's informal tone.", "glossary": "Straße -> ถนน # proper setting\n兄\tพี่ชาย\tolder brother\nunused -> ไม่ใช้", "automatic_memory": "[Page 1] guessed female speaker | Source: He is my brother.", "pages": [
        {"page_id": "prior", "blocks": [{"source": " He is my brother. ", "translation": "เขาเป็นพี่ชายฉัน", "text_class": "text_bubble"}], "story_facts": None},
        {"page_id": "empty", "blocks": [{"source": "!?", "translation": "do not use", "text_class": "text_bubble"}], "story_facts": None},
        {"page_id": "current", "blocks": [{"source": block["source"], "translation": "", "text_class": "text_bubble"}], "story_facts": None},
        {"page_id": "sfx", "blocks": [{"source": "Bang", "translation": "wrong hint", "text_class": "text_free"}], "story_facts": None},
        {"page_id": "future", "blocks": [{"source": "Wait for your brother.", "translation": "FUTURE TRANSLATION MUST NOT APPEAR", "text_class": "text_bubble"}], "story_facts": None}],
        "continuity": {"enabled": True, "previous_pages": 2, "next_pages": 1, "skip_empty": True, "skip_sfx_only": True, "max_chars": 6000}}
    base = {"page_id": "current", "blocks": [block], "context": context}
    outputs = [{"name": "unicode-glossary-scoped-human-precedence-nearby-source", "input": deepcopy(base)}]
    source = "He is my brother."
    record = {"version": 1, "digest": digest(source), "facts": [{"statement": "AI guessed female speaker", "quote": "He is my brother."}], "scene": "Automatic scene, fallible.", "uncertain": ["Speaker name unresolved"]}
    backed = deepcopy(base)
    backed["context"]["pages"][0]["story_facts"] = record
    outputs.append({"name": "source-backed-quotes-without-ai-label", "input": backed})
    stale = deepcopy(backed)
    stale["context"]["pages"][0]["blocks"][0]["source"] = "She is my sister."
    outputs.append({"name": "edited-source-invalidates-observations", "input": stale})
    bounded = deepcopy(base)
    bounded["context"]["continuity"]["max_chars"] = 120
    outputs.append({"name": "bounded-complete-nearby-lines", "input": bounded})
    memory = deepcopy(base)
    memory["context"]["automatic_memory"] = "Source-backed observations (AI interpretations)\n" + "\n".join(f"[Page {i}] unreliable AI label | Source: male brother years name {i} " + "padding " * 5 for i in range(100))
    outputs.append({"name": "bounded-memory-evidence-priority", "input": memory})
    return outputs


def expected(case):
    value = case["input"]
    ctx = value["context"]
    blocks = [SimpleNamespace(text=b["source"]) for b in value["blocks"]]
    paths = [p["page_id"] for p in ctx["pages"]]
    states = {p["page_id"]: {"blk_list": [SimpleNamespace(text=b["source"], translation=b["translation"], text_class=b["text_class"]) for b in p["blocks"]], "story_facts": p["story_facts"] or {}} for p in ctx["pages"]}
    automatic = memory_text(paths, states) if any(p["story_facts"] for p in ctx["pages"]) else ctx["automatic_memory"]
    # Both TranslationService and build_request_context strip stored automatic memory first.
    automatic = memory_context(automatic.strip(), blocks)
    settings = ctx["continuity"]
    nearby = build_story_continuity_context(value["page_id"], paths, states, {"continuity_enabled": settings["enabled"], "previous_context_pages": settings["previous_pages"], "next_preview_pages": settings["next_pages"], "skip_empty_context_pages": settings["skip_empty"], "skip_sfx_only_context_pages": settings["skip_sfx_only"]}, max_chars=settings["max_chars"])
    glossary = matching_glossary(parse_glossary(ctx["glossary"]), "\n".join(b.text for b in blocks))
    user = user_translation_context(ctx["general_rules"], ctx["story_notes"], ctx["story_rules"])
    return "\n\n".join(part for part in [("Automatic story memory (context only; do not translate it):\n" + automatic) if automatic else "", nearby, glossary, user] if part)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path)
    parser.add_argument("--fixture", type=Path)
    parser.add_argument("--report", type=Path)
    args = parser.parse_args()
    fixtures = cases()
    results = []
    for case in fixtures:
        case["expected"] = expected(case)
        if args.binary:
            proc = subprocess.run([str(args.binary.resolve()), "--context"], input=json.dumps(case["input"], ensure_ascii=False), encoding="utf-8", capture_output=True, text=True, timeout=20)
            if proc.returncode:
                raise RuntimeError(proc.stderr)
            actual = json.loads(proc.stdout)
            if actual != case["expected"]:
                raise AssertionError(f"Context differs: {case['name']}; expected length {len(case['expected'])}, actual length {len(actual)}")
            results.append({"name": case["name"], "exact": True, "context_chars": len(actual)})
    if args.fixture:
        args.fixture.write_text(json.dumps(fixtures, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    report = {"synthetic_only": True, "real_api_calls": 0, "cases": results, "passed": bool(args.binary)}
    if args.report:
        args.report.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report, indent=2))
