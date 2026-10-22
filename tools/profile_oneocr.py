"""Time the isolated OneOCR path against read-only v2 project/page copies.

Run from the repository root; outputs contain hashes/counts, not recognized text.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import sqlite3
import subprocess
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import msgpack
import numpy as np
import psutil
from PIL import Image

from app.projects.project_state_v2 import ProjectDecoder
from modules.ocr.oneocr_runtime import active_runtime_dir
from modules.ocr.oneocr_engine import WindowsOneOCREngine


def profile(project: Path, output: Path, repeats: int, reusable: bool = False) -> dict:
    runtime = active_runtime_dir()
    if runtime is None:
        raise RuntimeError("Install OneOCR before profiling.")
    output.mkdir(parents=True, exist_ok=True)
    with sqlite3.connect(project.resolve().as_uri() + "?mode=ro", uri=True) as db:
        pages = db.execute("SELECT page_path, row_blob FROM page_state ORDER BY rowid").fetchall()
    rows = []
    expected = {}
    if reusable:
        engine = WindowsOneOCREngine()
        engine.initialize()
        try:
            for repeat in range(repeats):
                for index, (page_path, packed) in enumerate(pages):
                    state = msgpack.unpackb(packed, object_hook=ProjectDecoder().decode, strict_map_key=True)
                    blocks = state["image_state"]["blk_list"]
                    with Image.open(page_path) as source:
                        image = np.asarray(source.convert("RGB"))
                    before = time.perf_counter()
                    engine.process_image(image, blocks)
                    elapsed = time.perf_counter() - before
                    digest = hashlib.sha256(json.dumps([b.text for b in blocks], ensure_ascii=False).encode()).hexdigest()
                    if index in expected:
                        assert expected[index] == digest, "OneOCR output changed across repeats"
                    expected[index] = digest
                    process = psutil.Process(engine._worker.pid)
                    processes = [process, *process.children(recursive=True)]
                    rows.append({
                        "repeat": repeat + 1, "page": Path(page_path).name,
                        "blocks": len(blocks), "texts_sha256": digest, "total_s": elapsed,
                        "worker_pid": engine._worker.pid,
                        "worker_process_count": len(processes),
                        "worker_rss_bytes": sum(p.memory_info().rss for p in processes),
                    })
        finally:
            engine.close()
        assert engine._worker is None, "Worker remained after close"
        report = {"python": sys.version, "runtime_version": runtime.name, "reusable": True, "rows": rows}
        (output / "timings.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
        return report
    for repeat in range(repeats):
        for index, (page_path, packed) in enumerate(pages):
            state = msgpack.unpackb(packed, object_hook=ProjectDecoder().decode, strict_map_key=True)
            blocks = state["image_state"]["blk_list"]
            boxes = [list(map(int, block.xyxy[:4])) for block in blocks]
            with Image.open(page_path) as source:
                image = source.convert("RGB")
            before = time.perf_counter()
            image_path = output / "image.png"
            image.save(image_path)
            encoded = time.perf_counter()
            request_path, response_path = output / "request.json", output / "response.json"
            response_path.unlink(missing_ok=True)
            request_path.write_text(json.dumps({
                "runtime_dir": str(runtime), "image_path": str(image_path.resolve()),
                "boxes": boxes, "profile": True,
            }), encoding="utf-8")
            launched = time.perf_counter()
            subprocess.run(
                [sys.executable, "-m", "modules.ocr.oneocr_worker", str(request_path), str(response_path)],
                capture_output=True, text=True, timeout=120, check=True,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            exited = time.perf_counter()
            response = json.loads(response_path.read_text(encoding="utf-8"))
            read = time.perf_counter()
            texts = response["texts"]
            assert len(texts) == len(boxes), "Incomplete OCR result"
            digest = hashlib.sha256(json.dumps(texts, ensure_ascii=False).encode()).hexdigest()
            if index in expected:
                assert expected[index] == digest, "OneOCR output changed across repeats"
            expected[index] = digest
            timings = response["timings"]
            module_started = timings.pop("module_started")
            rows.append({
                "repeat": repeat + 1, "page": Path(page_path).name,
                "blocks": len(boxes), "texts_sha256": digest,
                "png_encode_s": encoded - before,
                "process_start_s": module_started - launched,
                **timings,
                "process_total_s": exited - launched,
                "response_read_s": read - exited,
                "total_s": read - before,
            })
    report = {"python": sys.version, "runtime_version": runtime.name, "rows": rows}
    (output / "timings.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path, help="A v2 project copy whose original page paths exist")
    parser.add_argument("--output", type=Path, default=Path("build/oneocr-profile"))
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--reusable", action="store_true", help="Measure the production reusable engine and child RSS")
    args = parser.parse_args()
    if args.repeats < 1:
        parser.error("--repeats must be positive")
    report = profile(args.project, args.output, args.repeats, args.reusable)
    print(json.dumps(report, indent=2))
