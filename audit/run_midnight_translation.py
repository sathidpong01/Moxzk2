"""Midnight audit using the desktop app's real handlers and batch processor.

Run with .venv/Scripts/python.exe audit/run_midnight_translation.py --phase ocr
then --phase translate --variant A/B/C (or --phase batch --all).
Only gemma4:31b-cloud may generate text. Settings and results are isolated.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import logging
import os
from pathlib import Path
import re
import sys
import time
import uuid

sys.stdout.reconfigure(encoding="utf-8")

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import numpy as np
from PySide6.QtCore import QSettings, QCoreApplication, QEvent
from PySide6.QtWidgets import QApplication
import imkit as imk
import ollama

MODEL = "gemma4:31b-cloud"
OUT = ROOT / "audit" / "midnight_results"


def dump(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name(path.name + "." + uuid.uuid4().hex + ".tmp")
    def numpy_value(item):
        if isinstance(item, np.ndarray):
            return item.tolist()
        if isinstance(item, np.generic):
            return item.item()
        raise TypeError(f"Cannot record {type(item).__name__}")
    temporary.write_text(json.dumps(value, ensure_ascii=False, indent=2, default=numpy_value), encoding="utf-8")
    for attempt in range(5):
        try:
            temporary.replace(path)
            return
        except OSError:
            if attempt == 4:
                raise
            time.sleep(0.1)


def block_record(block):
    return {key: value.tolist() if isinstance(value, np.ndarray) else value
            for key, value in vars(block).items()}


def restore_block(record):
    from modules.utils.textblock import TextBlock
    block = TextBlock()
    for key, value in record.items():
        if key in {"xyxy", "segm_pts", "bubble_xyxy"} and value is not None:
            value = np.asarray(value)
        setattr(block, key, value)
    return block


def initialize_app():
    # Read only processing preferences; never copy credentials or project data.
    user = QSettings(QSettings.NativeFormat, QSettings.UserScope, "Moxzk", "Moxzk")
    keys = ("tools/ocr", "tools/detector", "tools/inpainter", "use_gpu", "font_family")
    preferences = {key: user.value(key) for key in keys if user.contains(key)}
    settings_dir = OUT / "isolated_settings"
    settings_dir.mkdir(parents=True, exist_ok=True)
    QSettings.setDefaultFormat(QSettings.IniFormat)
    QSettings.setPath(QSettings.IniFormat, QSettings.UserScope, str(settings_dir))
    QSettings.setPath(QSettings.IniFormat, QSettings.SystemScope, str(settings_dir))
    settings = QSettings("Moxzk", "Moxzk")
    for key, value in preferences.items():
        settings.setValue(key, value)
    settings.setValue("language", "English")
    settings.setValue("font_family", preferences.get("font_family") or "Tahoma")
    settings.setValue("export/project_autosave_enabled", False)
    settings.setValue("emotion_fonts/enabled", False)
    settings.setValue("tools/translator", "Ollama")
    settings.setValue("llm/ollama/mode", "local")
    settings.setValue("llm/ollama/model", MODEL)
    settings.sync()
    app = QApplication.instance() or QApplication(sys.argv[:1])
    from controller import Moxzk
    main = Moxzk()
    main.s_combo.setCurrentText("English")
    main.t_combo.setCurrentText("Thai")
    page = main.settings_page.ui.llms_page
    page.load_ollama_settings({"mode": "local", "model": MODEL, "temperature": 0.2,
                               "num_ctx": 8192, "num_predict": 5000, "timeout": 300})
    page.project_memory.clear()
    page.project_glossary.clear()
    page.extra_context.clear()
    page.auto_story_memory_enabled.setChecked(False)
    page.continuity_enabled.setChecked(True)
    page.previous_context_pages.setValue(3)
    page.next_preview_pages.setValue(1)
    main.settings_page.ui.raw_text_checkbox.setChecked(False)
    main.settings_page.ui.translated_text_checkbox.setChecked(False)
    main.settings_page.ui.inpainted_image_checkbox.setChecked(False)
    if any(name in main.settings_page.get_tool_selection("ocr") for name in ("GPT", "Gemini")):
        raise RuntimeError("Audit cannot use a second LLM for OCR.")
    paths = sorted((ROOT / "image tester" / "Midnight").iterdir(),
                   key=lambda p: tuple(map(int, re.findall(r"\d+", p.stem))))
    paths = [str(path.resolve()) for path in paths]
    image = main.image_ctrl.load_initial_image(paths)
    main.image_ctrl.on_initial_image_loaded(image)
    main.curr_img_idx = 0
    main.undo_group.setActiveStack(main.undo_stacks[paths[0]])
    main.image_ctrl.set_image(image, push=False)
    return app, main


def activate(main, path):
    main.curr_img_idx = main.image_files.index(path)
    main.undo_group.setActiveStack(main.undo_stacks[path])
    main.image_ctrl.set_image(imk.read_image(path), push=False)
    main.blk_list = main.image_states[path]["blk_list"]


def main():
    # Keep QApplication alive until Qt tears down the window at process exit.
    global _APP, _OWNER
    parser = argparse.ArgumentParser()
    parser.add_argument("--phase", choices=("ocr", "translate", "batch"), required=True)
    parser.add_argument("--variant", default="A")
    parser.add_argument("--label")
    parser.add_argument("--all", action="store_true")
    parser.add_argument("--resume", action="store_true")
    parser.add_argument("--single-block", type=int, help="Retranslate this zero-based block through the real handler")
    parser.add_argument("--story-memory", action="store_true")
    parser.add_argument("--text-only", action="store_true")
    parser.add_argument("--pages", default="03,04,05,06,07,08,23,24,25,26,27,28")
    args = parser.parse_args()
    folder = args.label or args.variant
    OUT.mkdir(parents=True, exist_ok=True)
    logging.basicConfig(filename=OUT / f"{args.phase}_{folder}.log", level=logging.INFO,
                        format="%(asctime)s %(levelname)s %(name)s %(message)s")
    app, owner = initialize_app()
    _APP, _OWNER = app, owner
    from modules.translation.llm.ollama import OllamaTranslation
    from modules.detection.processor import TextBlockDetector
    from modules.utils.textblock import sort_blk_list
    original_prompt = OUT / "baseline_system_prompt.txt"
    if not original_prompt.exists():
        original_prompt.write_text(OllamaTranslation().get_system_prompt("English", "Thai"), encoding="utf-8")
    metadata = {"model": MODEL, "phase": args.phase, "variant": args.variant,
                "detector": owner.settings_page.get_tool_selection("detector"),
                "ocr": owner.settings_page.get_tool_selection("ocr"),
                "gpu": owner.settings_page.is_gpu_enabled(),
                "settings": owner.settings_page.get_llm_settings()}
    if args.phase == "ocr":
        print(json.dumps(metadata, ensure_ascii=False), flush=True)
        detector = TextBlockDetector(owner.settings_page)
        ocr = owner.pipeline.ocr_handler.ocr
        ocr.initialize(owner, "English")
        for path in owner.image_files:
            target = OUT / "ocr" / (Path(path).stem + ".json")
            digest = hashlib.sha256(Path(path).read_bytes()).hexdigest()
            if target.exists() and json.loads(target.read_text(encoding="utf-8"))["sha256"] == digest:
                continue
            started = time.perf_counter()
            image = imk.read_image(path)
            blocks = detector.detect(image)
            if blocks:
                ocr.process(image, blocks)
                blocks = sort_blk_list(blocks, False)
            dump(target, {"path": path, "sha256": digest, "width": image.shape[1],
                          "height": image.shape[0], "blocks": [block_record(b) for b in blocks],
                          "seconds": time.perf_counter() - started,
                          "detector": metadata["detector"], "ocr": metadata["ocr"]})
            print(f"OCR {Path(path).name}: {len(blocks)} blocks", flush=True)
        return
    if args.phase == "translate":
        for path in owner.image_files:
            snapshot = json.loads((OUT / "ocr" / (Path(path).stem + ".json")).read_text(encoding="utf-8"))
            owner.image_states[path]["blk_list"] = [restore_block(b) for b in snapshot["blocks"]]
    if args.variant in {"A", "B"}:
        old = original_prompt.read_text(encoding="utf-8")
        OllamaTranslation.get_system_prompt = lambda self, source, target: old
    if args.variant in {"A", "B", "C"}:
        OllamaTranslation.get_page_layout_context = lambda self, blocks, image: ""
    if args.variant in {"A", "B", "C", "D", "E"}:
        OllamaTranslation.get_page_detail_image = lambda self, blocks, image: None
    owner.settings_page.ui.image_checkbox.setChecked(args.variant != "A" and not args.text_only)
    owner.settings_page.ui.llms_page.auto_story_memory_enabled.setChecked(args.story_memory)
    metadata["settings"] = owner.settings_page.get_llm_settings()
    metadata["prompt_sha256"] = hashlib.sha256(OllamaTranslation().get_system_prompt("English", "Thai").encode()).hexdigest()
    print(json.dumps(metadata, ensure_ascii=False), flush=True)
    dump(OUT / folder / "metadata.json", metadata)
    tokens = set(args.pages.split(","))
    chosen = [p for p in owner.image_files if args.all or Path(p).stem.split("-")[1] in tokens]
    calls = []
    if args.resume and (OUT / folder / "requests.json").exists():
        calls = json.loads((OUT / folder / "requests.json").read_text(encoding="utf-8"))
    current_path = ""
    reviewing = False
    original_chat = ollama.Client.chat
    memory_history = []

    def memory_updated(summary):
        memory_history.append({"page": Path(current_path).name, "memory": summary,
                               "characters": len(summary)})
        dump(OUT / folder / "memory_history.json", memory_history)
        print(f"MEMORY {Path(current_path).name}: {len(summary)} chars", flush=True)

    owner.story_memory_updated.connect(memory_updated)
    def review_progress(path, index, total):
        nonlocal current_path, reviewing, page_started, request_start
        current_path, reviewing = path, True
        page_started, request_start = time.perf_counter(), len(calls)
    owner.story_memory_review_progress.connect(review_progress)

    def measured_chat(client, *call_args, **kwargs):
        if kwargs.get("model") != MODEL:
            raise RuntimeError("Unexpected model in audit request")
        if args.text_only and any(m.get("images") for m in kwargs.get("messages", [])):
            raise RuntimeError("Image supplied in text-only audit")
        if args.variant == "E":
            kwargs["think"] = True
        start = time.perf_counter()
        record = {"page": Path(current_path).name, "think": kwargs.get("think"),
                  "kind": ("review" if reviewing else "translation") if kwargs.get("format", {}).get("required") != ["facts", "scene", "uncertain"] and kwargs.get("format") else "memory",
                  "options": kwargs.get("options"), "messages": [
                      {"role": m["role"], "content": m.get("content", ""),
                       "image_count": len(m.get("images", []))} for m in kwargs.get("messages", [])]}
        try:
            response = original_chat(client, *call_args, **kwargs)
            record["content"] = response.message.content
            for key in ("prompt_eval_count", "eval_count", "total_duration", "done_reason"):
                record[key] = getattr(response, key, None)
            return response
        except Exception as exc:
            record["error"] = type(exc).__name__
            raise
        finally:
            record["seconds"] = time.perf_counter() - start
            calls.append(record)
            dump(OUT / folder / "requests.json", calls)

    ollama.Client.chat = measured_chat
    if args.phase == "batch":
        page_started = time.perf_counter()
        request_start = 0
        completed, skipped, record_errors = [], [], []

        def progress(index, total, step, steps, change_name):
            nonlocal current_path, page_started, request_start
            if step == 0:
                current_path = chosen[index]
                page_started = time.perf_counter()
                request_start = len(calls)

        def page_done(path):
            try:
                state = owner.image_states[path]
                record = {
                    "path": path, "blocks": [block_record(b) for b in state["blk_list"]],
                    "seconds": time.perf_counter() - page_started,
                    "requests": len(calls) - request_start,
                    "reviewed": reviewing,
                    "rendered_items": len(state["viewer_state"].get("text_items_state", []))}
                dump(OUT / folder / (Path(path).stem + ".json"), record)
                if not reviewing:
                    dump(OUT / folder / (Path(path).stem + ".initial.json"), record)
                dump(OUT / folder / "facts.json", {Path(p).name: s.get("story_facts") for p, s in owner.image_states.items() if s.get("story_facts")})
                if path not in completed:
                    completed.append(path)
                print(f"BATCH {Path(path).name}: {len(state['blk_list'])} blocks, {len(calls)-request_start} requests, {time.perf_counter()-page_started:.1f}s", flush=True)
            except Exception as exc:
                record_errors.append(str(exc))

        def page_skipped(path, stage, error):
            skipped.append({"page": Path(path).name, "stage": stage, "error": error})
            print(f"SKIP {Path(path).name}: {stage} {error}", flush=True)

        owner.progress_update.connect(progress)
        owner.render_state_ready.connect(page_done)
        owner.image_skipped.connect(page_skipped)
        owner.pipeline.batch_processor.batch_process(chosen)
        dump(OUT / folder / "summary.json", {"requested": len(chosen), "completed": len(completed),
                                               "skipped": skipped, "record_errors": record_errors})
        if record_errors:
            raise RuntimeError("; ".join(record_errors))
        return
    for path in chosen:
        target = OUT / folder / (Path(path).stem + ".json")
        if args.resume and target.exists():
            previous = json.loads(target.read_text(encoding="utf-8"))
            owner.image_states[path]["blk_list"] = [restore_block(b) for b in previous["blocks"]]
            continue
        current_path = path
        started = time.perf_counter()
        activate(owner, path)
        before = len(calls)
        owner.pipeline.cache_manager.clear_translation_cache()
        try:
            if args.phase == "translate":
                if args.single_block is not None:
                    neighbors = [b.translation for b in owner.blk_list]
                    owner.curr_tblock = owner.blk_list[args.single_block]
                owner.pipeline.translation_handler.translate_image(
                    single_block=args.single_block is not None, force_retranslate=True)
                if args.single_block is not None:
                    assert all(b.translation == neighbors[i] for i, b in enumerate(owner.blk_list)
                               if i != args.single_block), "Single-block translation changed another block"
            else:
                owner.pipeline.batch_processor.batch_process([path])
            blocks = owner.blk_list if args.phase == "translate" else owner.image_states[path]["blk_list"]
            owner.image_states[path]["blk_list"] = blocks
            dump(OUT / folder / (Path(path).stem + ".json"), {
                "path": path, "blocks": [block_record(b) for b in blocks],
                "seconds": time.perf_counter() - started, "requests": len(calls) - before,
                "rendered_items": len(owner.image_states[path]["viewer_state"].get("text_items_state", []))})
            print(f"{args.variant} {Path(path).name}: {len(blocks)} blocks, {len(calls)-before} requests, {time.perf_counter()-started:.1f}s", flush=True)
        except Exception as exc:
            dump(OUT / folder / (Path(path).stem + ".error.json"), {"error": str(exc)})
            print(f"ERROR {Path(path).name}: {exc}", flush=True)
            raise


if __name__ == "__main__":
    try:
        main()
        print("Audit results saved; shutting down isolated Qt window.", flush=True)
    finally:
        if "_OWNER" in globals():
            _OWNER.project_ctrl.shutdown_autosave(clear_recovery=False)
            _OWNER.shutdown()
            _OWNER.image_ctrl.cleanup()
            _OWNER.threadpool.waitForDone()
            _OWNER.deleteLater()
            QCoreApplication.sendPostedEvents(None, QEvent.Type.DeferredDelete)
        if "_APP" in globals():
            _APP.quit()
        print("Qt shutdown finished.", flush=True)
