"""Offline review sheet for saved detector corpus evidence; never grants quality PASS.

Run with Pillow installed. --output must be a new directory under build/.
Optional --oracle reports retain same-provider evidence alongside CPU/CUDA diagnostics.
"""
from __future__ import annotations

import argparse
from hashlib import sha256
from html import escape
from io import BytesIO
import json
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[3]
CHECKLIST = (
    "Missing text: compare every readable source region, especially faint/small text near the detector threshold.",
    "Clipping: text boxes must contain complete characters, punctuation and edge text.",
    "Merging: separate dialogue must remain separable; check bubbles spanning multiple regions.",
    "Duplicates: inspect overlapping/repeated detections and false positives on artwork.",
    "Readability: inspect source and each overlay at full resolution; record language and page coverage.",
    "Record owner decision, reviewer, date, affected box IDs and reasons separately; generation is not acceptance.",
)


def digest(data):
    return sha256(data).hexdigest()


def overlay(source, result):
    image = source.copy()
    draw = ImageDraw.Draw(image)
    for key, prefix, color in (("bubble_boxes", "B", "#0080ff"), ("text_boxes", "T", "#ff3000")):
        for index, box in enumerate(result[key], 1):
            if (not isinstance(box, list) or len(box) != 4
                    or any(type(value) is not int for value in box)
                    or box[2] < box[0] or box[3] < box[1]):
                raise ValueError(f"invalid {key} box: {box!r}")
            draw.rectangle(box, outline=color, width=2)
            draw.text((max(0, box[0]), max(0, box[1] - 12)), f"{prefix}{index}", fill=color,
                      stroke_width=1, stroke_fill="white")
    return image


def prepare(report_path, output, oracle_paths=()):
    report_path = report_path.resolve(strict=True)
    output = output.resolve()
    if not output.is_relative_to((ROOT / "build").resolve()) or output == (ROOT / "build").resolve():
        raise ValueError("--output must be a new subdirectory under repository build/")
    if output.exists():
        raise FileExistsError(output)
    report_bytes = report_path.read_bytes()
    report = json.loads(report_bytes)
    fixtures = report["fixtures"]
    if not fixtures:
        raise ValueError("empty corpus")
    inputs = {str(report_path): digest(report_bytes)}
    pages = []
    for fixture in fixtures:
        source_path = Path(fixture["input"])
        if not source_path.is_absolute() or not source_path.resolve(strict=True).is_relative_to(ROOT):
            raise ValueError("fixture must be an absolute existing repository path")
        source_path = source_path.resolve(strict=True)
        data = source_path.read_bytes()
        if digest(data) != fixture["sha256"] or fixture.get("input_unchanged") is not True:
            raise ValueError(f"source identity mismatch: {source_path}")
        inputs[str(source_path)] = digest(data)
        with Image.open(BytesIO(data)) as image:
            source = image.convert("RGB")
        views = {}
        for provider in ("cpu", "cuda"):
            run = fixture["runs"][provider]
            result = run["result"]
            if run["status"] != "PASS" or result["kind"] != "detector":
                raise ValueError(f"missing successful {provider} detector result")
            if tuple(result["original_size"]) != source.size:
                raise ValueError("result dimensions differ from source")
            views[provider] = overlay(source, result)
        pages.append((fixture, source, views))
    oracles = []
    for path in oracle_paths:
        path = path.resolve(strict=True)
        data = path.read_bytes()
        oracle = json.loads(data)
        matching = [str(Path(f["input"]).resolve()) for f in fixtures
                    if oracle.get("inputs", {}).get(str(Path(f["input"]).resolve()), {}).get("sha256_before") == f["sha256"]]
        if not matching:
            raise ValueError(f"oracle is not bound to any corpus input: {path}")
        inputs[str(path)] = digest(data)
        oracles.append({"path": str(path), "matching_images": matching, "report": oracle})
    output.mkdir(parents=True, exist_ok=False)
    sections = []
    for index, (fixture, source, views) in enumerate(pages):
        source.save(output / f"page-{index}-source.png")
        figures = [f'<figure><figcaption>Readable source (full resolution)</figcaption><a href="page-{index}-source.png"><img src="page-{index}-source.png" alt="Source page {index}"></a></figure>']
        for provider, image in views.items():
            name = f"page-{index}-{provider}.png"
            image.save(output / name)
            figures.append(f'<figure><figcaption>{provider.upper()} diagnostic: blue bubbles / red text</figcaption><a href="{name}"><img src="{name}" alt="{provider.upper()} annotated page {index}"></a></figure>')
        diagnostics = {key: fixture.get(key) for key in ("exact_boxes", "box_counts")}
        diagnostics["accepted_boxes"] = {p: {k: fixture["runs"][p]["result"][k]
                                             for k in ("bubble_boxes", "text_boxes")}
                                           for p in ("cpu", "cuda")}
        sections.append(f'<section><h2>{escape(Path(fixture["input"]).name)}</h2><p>MANUAL REQUIRED</p>'
                        + '<div class="views">' + ''.join(figures) + '</div>'
                        + '<details><summary>Cross-device diagnostics and numbered box coordinates</summary><pre>'
                        + escape(json.dumps(diagnostics, indent=2)) + '</pre></details></section>')
    for path, before in inputs.items():
        if digest(Path(path).read_bytes()) != before:
            raise ValueError(f"input changed during generation: {path}")
    manifest = {"quality_review": "MANUAL REQUIRED", "source_untouched": True,
                "scope": "Visual review aid; cross-device differences are diagnostics, not same-provider acceptance",
                "input_sha256_before_and_after": inputs, "same_provider_oracles": oracles,
                "checklist": CHECKLIST,
                "limitations": "Accepted boxes only; no raw confidence scores or threshold sweep. Owner decision required."}
    (output / "review.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    html = ('<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">'
            '<title>Detector owner quality review</title><style>body{font:16px system-ui;margin:24px;line-height:1.5}'
            '.views{display:flex;gap:12px;align-items:start;overflow:auto}figure{margin:0;flex:1;min-width:280px}'
            'img{width:100%;height:auto}pre{white-space:pre-wrap;overflow-wrap:anywhere}section{border-top:1px solid #888;margin-top:24px}'
            '</style><h1>Detector quality: MANUAL REQUIRED</h1><p>CPU/CUDA differences remain diagnostics. '
            'Python/native same-provider evidence is separate. No subjective PASS is assigned here. '
            'Click any image for full resolution. Box labels follow each provider\'s own order, not matched pairs.</p><ul>'
            + ''.join(f'<li>{escape(item)}</li>' for item in CHECKLIST) + '</ul>'
            '<p>Confidence scores are absent from this corpus report; threshold-sensitive omissions require visual review. '
            'Original inputs are read only; generated source previews and overlays are local build artifacts.</p>'
            + ''.join(sections) + '<h2>Read-only input identities and same-provider evidence</h2><pre>'
            + escape(json.dumps(manifest, indent=2)) + '</pre></html>')
    (output / "index.html").write_text(html, encoding="utf-8")
    return output / "index.html"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--report", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--oracle", type=Path, action="append", default=[])
    args = parser.parse_args()
    print(prepare(args.report, args.output, args.oracle))


if __name__ == "__main__":
    main()
