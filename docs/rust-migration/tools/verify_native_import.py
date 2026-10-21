"""Development-only native raster import/Python reader/compositor oracle."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import sqlite3
import subprocess
import sys

import msgpack
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))


def run(binary: Path, directory: Path) -> dict:
    directory.mkdir(parents=True, exist_ok=False)
    sources = []
    for index, extension in enumerate(("png", "jpg", "webp", "png")):
        parent = directory / f"source-{index}"
        parent.mkdir()
        path = parent / f"หน้า.{extension}"
        y, x = np.indices((19 + index, 23 + index))
        rgb = np.stack(((x * 13 + index) % 256, (y * 17) % 256, (x * 5 + y * 7) % 256), axis=-1).astype("uint8")
        Image.fromarray(rgb).save(path)
        sources.append(path)
    hashes = [hashlib.sha256(path.read_bytes()).hexdigest() for path in sources]
    destination = directory / "created.mxpr"

    def native(*arguments, success=True):
        result = subprocess.run([str(binary), *map(str, arguments)], capture_output=True, text=True, encoding="utf-8",timeout=90)
        assert (result.returncode == 0) == success, result.stdout + result.stderr
        return result

    native("--import", destination, "Auto", "Thai", *sources)
    with sqlite3.connect(f"file:{destination.as_posix()}?mode=ro", uri=True) as conn:
        assert conn.execute("PRAGMA quick_check").fetchone()[0] == "ok"
        assert conn.execute("SELECT value FROM meta WHERE key='project_format_version'").fetchone()[0] == "2"
        manifest = msgpack.unpackb(conn.execute("SELECT manifest_blob FROM project_manifest").fetchone()[0], raw=False)
        keys = manifest["original_image_files"]
        assert keys == [f"imported/{index:06}/{path.name}" for index, path in enumerate(sources)]
        for index, key in enumerate(keys):
            row = msgpack.unpackb(conn.execute("SELECT row_blob FROM page_state WHERE page_path=?", (key,)).fetchone()[0], raw=False)
            assert row["image_state"]["source_lang"] == "Auto"
            assert row["image_state"]["target_lang"] == "Thai"
            assert row["image_history_refs"] == [index]
            asset = manifest["unique_images"][str(index)]
            assert asset["hash"] == hashes[index]
            data = conn.execute("SELECT data FROM blobs WHERE hash=?", (asset["hash"],)).fetchone()[0]
            assert data == sources[index].read_bytes()

    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import close_cached_connection
    session = ProjectSession()
    try:
        session.open(str(destination))
        assert len(session.pages) == len(sources)
        assert all(value is None for value in session._image_cache.values()), "Python reader decoded eagerly"
        for index, (source, page) in enumerate(zip(sources, session.pages, strict=True)):
            expected = np.array(Image.open(source).convert("RGB"))
            assert np.array_equal(session.get_page_image(page.page_id), expected)
            output = directory / f"render-{index}"
            native("--project-page", destination, index, output)
            actual = np.array(Image.open(output / "page.png").convert("RGB"))
            assert np.array_equal(actual, expected), f"Native compositor differs on {source.suffix}"
        saved = directory / "python-saved.mxpr"
        session.save(str(saved))
        native("--project-page", saved, 0, directory / "python-save-render")
    finally:
        close_cached_connection()

    before = hashlib.sha256(destination.read_bytes()).hexdigest()
    native("--import", destination, "Auto", "Thai", *sources, success=False)
    assert hashlib.sha256(destination.read_bytes()).hexdigest() == before
    bad = directory / "malformed.jpg"
    bad.write_bytes(b"\xff\xd8\xffbroken")
    unpublished = directory / "failed.mxpr"
    entries = set(directory.iterdir())
    native("--import", unpublished, "Auto", "Thai", sources[0], bad, success=False)
    assert not unpublished.exists() and set(directory.iterdir()) == entries
    unsupported = directory / "unsupported.gif"
    Image.new("RGB", (2, 2)).save(unsupported)
    native("--import", unpublished, "Auto", "Thai", unsupported, success=False)
    assert not unpublished.exists()
    assert hashes == [hashlib.sha256(path.read_bytes()).hexdigest() for path in sources]
    report = {"pages": len(sources), "formats": ["PNG", "JPEG", "WebP"], "original_bytes_exact": True,
              "python_lazy_reopen": True, "python_save_native_reopen": True, "compositor_pixels_exact": True,
              "duplicate_basename_order": True, "existing_destination_preserved": True,
              "malformed_later_no_publish": True, "unsupported_refused": True, "sources_unchanged": True}
    (directory / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--binary", required=True, type=Path)
    parser.add_argument("--output-directory", required=True, type=Path)
    arguments = parser.parse_args()
    print(json.dumps(run(arguments.binary.resolve(), arguments.output_directory.resolve())))
