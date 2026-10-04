"""Audit-only summary prompt trial through the app's real memory rebuild action.

Uses saved translations from memory_text_baseline. Does not retranslate pages
or change production prompts; only gemma4:31b-cloud receives text.
"""
from __future__ import annotations

import json
from pathlib import Path
import time

import ollama
from PySide6.QtCore import QCoreApplication, QEvent

from run_midnight_translation import OUT, MODEL, initialize_app, activate, restore_block, block_record, dump
from modules.translation.story_memory import translated_page_lines

GUIDANCE = """
Additional memory update rules:
Treat SOURCE wording as evidence; the Thai translation and old memory can contain errors.
Do not preserve a gender or speech particle merely because a prior translation used it.
If source evidence contradicts a prior assumption, correct it. Keep uncertain OCR names
or ambiguous speaker attribution explicitly uncertain; do not turn a guess into a fact.
Use three compact sections: stable facts about people and relationships; current scene;
unresolved references. Keep established ages, occupations, durations, dates, reasons,
ownership, and relationship history when useful for later dialogue, even after a scene
changes. Do not replace a character's personal item with shared property when shortening.
Recent action must not replace stable facts. Resolve an open reference only with evidence.
Separate who owned an item, who lent it, and who borrowed it when the wording is ambiguous.
Discard cover ratings, publishing credits, repeated scene mood labels, and detailed
moment-by-moment action before dropping useful character or relationship facts.
Do not diagnose personalities or intensify emotions beyond the dialogue.
The 1500-character limit is a ceiling, not a reason to omit useful facts when there is room.
Return memory only. These instructions are not story facts and must not enter the memory.
"""


def main():
    app, owner = initialize_app()
    directory = OUT / "memory_text_candidate"
    history, calls = [], []
    original_chat = ollama.Client.chat
    try:
        for path in owner.image_files:
            saved = OUT / "memory_text_baseline" / (Path(path).stem + ".json")
            owner.image_states[path]["blk_list"] = [restore_block(b) for b in json.loads(saved.read_text(encoding="utf-8"))["blocks"]] if saved.exists() else []
        activate(owner, owner.image_files[0])
        owner.settings_page.ui.image_checkbox.setChecked(False)
        pages = [path for path in owner.image_files
                 if translated_page_lines(owner.image_states[path]["blk_list"])]
        before = [block_record(b) for path in owner.image_files for b in owner.image_states[path]["blk_list"]]

        def measured_chat(client, *args, **kwargs):
            assert kwargs["model"] == MODEL and kwargs.get("think") is False
            assert not any(m.get("images") for m in kwargs["messages"])
            assert not kwargs.get("format"), "Rebuild must not retranslate dialogue"
            kwargs["messages"][0]["content"] += "\n" + GUIDANCE
            path = pages[len(calls)]
            start = time.perf_counter()
            response = original_chat(client, *args, **kwargs)
            content = response.message.content.strip()
            calls.append({"page": Path(path).name,
                          "seconds": time.perf_counter() - start,
                          "messages": kwargs["messages"], "content": content,
                          "done_reason": response.done_reason, "eval_count": response.eval_count})
            history.append({"page": Path(path).name,
                            "memory": content, "characters": len(content)})
            dump(directory / "requests.json", calls)
            dump(directory / "memory_history.json", history)
            print(f"CANDIDATE {history[-1]['page']}: {len(content)} chars", flush=True)
            return response

        ollama.Client.chat = measured_chat
        failures = []

        def run_synchronously(work, on_result, on_error, on_finish):
            try:
                on_result(work())
            except Exception as exc:
                failures.append(str(exc))
                on_error((type(exc), exc, ""))
            finally:
                on_finish()

        owner.run_threaded = run_synchronously
        owner.rebuild_project_story_memory()
        after = [block_record(b) for path in owner.image_files for b in owner.image_states[path]["blk_list"]]
        assert all(x.get("translation") == y.get("translation") and x.get("text") == y.get("text")
                   for x, y in zip(before, after)) and len(before) == len(after)
        dump(directory / "summary.json", {"model": MODEL, "pages": len(pages),
             "accepted_pages": len(owner.summarized_story_pages), "failures": failures,
             "final_memory": owner.auto_story_memory, "production_prompt_changed": False,
             "saved_dialogue_unchanged": True, "guidance": GUIDANCE})
        if failures or len(owner.summarized_story_pages) != len(pages):
            raise RuntimeError("Candidate memory rebuild failed")
    finally:
        ollama.Client.chat = original_chat
        owner.project_ctrl.shutdown_autosave(clear_recovery=False)
        owner.shutdown()
        owner.image_ctrl.cleanup()
        owner.threadpool.waitForDone()
        owner.deleteLater()
        QCoreApplication.sendPostedEvents(None, QEvent.Type.DeferredDelete)
        app.quit()


if __name__ == "__main__":
    main()
