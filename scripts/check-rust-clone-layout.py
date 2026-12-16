"""Freeze or compare Moxzk client-area layout anchors from paired baseline runs."""

import argparse
import csv
import hashlib
import json
import math
import re
import struct
import subprocess
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
SHA = "f859188d8c8d3936975ea9ae566a15ce571e5607"
EVIDENCE = ROOT / "artifacts" / "rust-clone-baseline" / SHA[:8]
MANIFEST = ROOT / "docs" / "reference" / "rust-clone" / "avalonia-layout-manifest.json"
INVENTORY = MANIFEST.with_name("avalonia-controls.tsv")
DIMENSIONS = ("x", "y", "width", "height")
TOLERANCE = 1.0
GROUPS = (
    ("win32", "win32-repeat", (
        "empty-standard", "empty-compact", "prerequisite-standard", "prerequisite-compact",
        "source-selected", "lettering-selected", "layers", "search",
        "settings-google", "settings-workflow", "settings-images", "settings-images-advanced",
        "settings-models", "settings-gpu", "settings-recovery",
        "workflow-stages", "workflow-advanced", "workflow-pages",
    )),
    ("guided", "guided-repeat", (
        "01-ready", "01-ready-compact", "01-ready-smallest", "02-detection-review",
        "03-reading-review", "04-translated", "05-compact", "06-real-detection",
        "08-setup-selected-pages", "09-single-step-applied",
    )),
    ("automation", "automation-repeat", ("automation-read-review", "automation-clean-review", "automation-fit-review")),
    ("finish", "finish-repeat", (
        "waiting-with-activity", "processing-clean-compact", "finished-compact", "finished-with-review-notes",
        "review-focused-on-canvas", "reopened-final-review", "optional-review-popup",
    )),
)


def read_scene(root, group, name):
    path = root / group / f"{name}.layout.json"
    scene = json.loads(path.read_text(encoding="utf-8"))
    ids = [entry["id"] for entry in scene["anchors"]]
    if scene["name"] != name or not ids or len(set(ids)) != len(ids):
        raise ValueError(f"Invalid scene or repeated anchor: {path}")
    for anchor in scene["anchors"]:
        bounds = anchor["bounds"]
        if not all(math.isfinite(bounds[key]) for key in DIMENSIONS) or min(bounds["width"], bounds["height"]) <= 0:
            raise ValueError(f"Invalid anchor bounds: {path}, {anchor['id']}")
    return scene


def anchors(scene):
    return {entry["id"]: entry for entry in scene["anchors"]}


def application_names():
    names = set()
    with INVENTORY.open(encoding="utf-8", newline="") as source:
        for row in csv.DictReader(source, delimiter="\t"):
            if "/Resources/" in row["source"]:
                continue
            if row["name"]:
                names.add(row["name"])
            if "code-input" in row["role"].split("+"):
                names.update(re.findall(r'\bName\s*=\s*"([^"]+)"', row["evidence"]))
    return names


def viewport(scene):
    return tuple(scene[key] for key in ("clientWidth", "clientHeight", "dpi"))


def same_geometry(left, right):
    return all(abs(left["bounds"][key] - right["bounds"][key]) <= TOLERANCE for key in DIMENSIONS)


def evidence_png(directory, group, name, scene):
    path = directory / group / f"{name}.png"
    png = path.read_bytes()
    if png[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError(f"Invalid screenshot: {path}")
    width, height = struct.unpack(">II", png[16:24])
    scale = scene["dpi"] / 96
    if abs(width - scene["clientWidth"] * scale) > 1 or abs(height - scene["clientHeight"] * scale) > 1:
        raise ValueError(f"Screenshot size does not match the captured client: {path}")
    return {"path": f"{group}/{name}.png", "sha256": hashlib.sha256(png).hexdigest(), "pixels": [width, height]}


def checked_workflow():
    text = (ROOT / "docs" / "RUST_CLONE_ACCEPTANCE.md").read_text(encoding="utf-8")
    rows = dict(re.findall(r"^\| (W\d\d)( ◆)? \|", text, re.M))
    if list(rows) != [f"W{i:02d}" for i in range(1, 97)] or len(re.findall(r"^\| W\d\d\b", text, re.M)) != len(rows):
        raise ValueError("Workflow register must contain W01–W96 exactly once and in order.")
    return {key: bool(critical) for key, critical in rows.items()}


def freeze(directory):
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    if head != SHA or subprocess.run(["git", "diff", "--quiet", "HEAD", "--", "src"], cwd=ROOT).returncode != 0:
        raise ValueError("Freeze the reference only against the pinned Avalonia production source.")
    names_in_app = application_names()
    scenes = []
    for group, repeat_group, names in GROUPS:
        for name in names:
            scene = read_scene(directory, group, name)
            repeat = read_scene(directory, repeat_group, name)
            if viewport(scene) != viewport(repeat):
                raise ValueError(f"Reference viewport changed during repeat: {group}/{name}")
            reference_png = evidence_png(directory, group, name, scene)
            repeat_png = evidence_png(directory, repeat_group, name, repeat)
            base = {key: value for key, value in anchors(scene).items() if key.split("#", 1)[0] in names_in_app}
            repeated = {key: value for key, value in anchors(repeat).items() if key.split("#", 1)[0] in names_in_app}
            if not base:
                raise ValueError(f"No application layout anchors in {group}/{name}.")
            unstable = sorted(
                key for key in base.keys() | repeated.keys()
                if key not in base or key not in repeated or not same_geometry(base[key], repeated[key])
            )
            if unstable:
                raise ValueError(f"Unstable layout anchors in {group}/{name}: {', '.join(unstable)}")
            scenes.append({
                "group": group, "name": name, "backend": scene["backend"], "root": scene["root"],
                "viewport": viewport(scene), "screenshots": [reference_png, repeat_png],
                "anchors": [
                    [entry["id"], entry["type"], entry["label"], entry["enabled"], entry["focusable"],
                     *[round(entry["bounds"][key], 4) for key in DIMENSIONS]]
                    for entry in sorted(base.values(), key=lambda item: item["id"])
                ],
            })
    result = {"source": head, "unit": "DIP", "tolerance": TOLERANCE, "workflowCount": len(checked_workflow()),
              "anchorCount": sum(len(scene["anchors"]) for scene in scenes), "scenes": scenes}
    MANIFEST.write_text(json.dumps(result, ensure_ascii=False, separators=(",", ": ")) + "\n", encoding="utf-8")
    print(f"Frozen {len(scenes)} scenes and {result['anchorCount']} stable anchors after two captures per scene.")


def compare(manifest, candidate):
    passed = total = 0
    names = application_names()
    for expected in manifest["scenes"]:
        group, name = expected["group"], expected["name"]
        scene = read_scene(candidate, group, name)
        current = anchors(scene)
        if tuple(expected["viewport"]) != viewport(scene):
            raise ValueError(f"Candidate viewport/DPI differs from reference: {group}/{name}")
        ids = {row[0] for row in expected["anchors"]}
        for key, *row in expected["anchors"]:
            total += 1
            baseline = {"bounds": dict(zip(DIMENSIONS, row[-4:]))}
            if key in current and same_geometry(baseline, current[key]):
                passed += 1
            else:
                print(f"Different or missing: {group}/{name}/{key}")
            if key in current and (current[key]["enabled"], current[key]["focusable"]) != (row[2], row[3]):
                print(f"Enabled/focusable state differs: {group}/{name}/{key}")
        extra = {key for key in current.keys() - ids if key.split("#", 1)[0] in names}
        if extra:
            print(f"Additional anchors to review: {group}/{name}: {', '.join(sorted(extra))}")
    if not total or total != manifest["anchorCount"]:
        raise ValueError("Anchor denominator differs from the frozen manifest.")
    print(f"Layout: {passed}/{total} anchors ({100 * passed / total:.2f}%). Target: >= 99%.")
    return passed * 100 >= 99 * total


def compare_workflow(report):
    expected = checked_workflow()
    if set(report) - expected.keys():
        raise ValueError("Workflow report contains IDs outside W01–W96.")
    same = completed = required_passed = 0
    for key, critical in expected.items():
        result = report.get(key, {})
        status = result.get("status", "pending")
        if status not in {"same", "improved", "failed", "pending"}:
            raise ValueError(f"Unknown workflow result: {key}/{status}")
        evidence = result.get("evidence")
        passed = status in {"same", "improved"} and bool(evidence)
        if status == "improved":
            passed = passed and bool(result.get("before")) and bool(result.get("after")) and bool(result.get("benefit"))
        same += passed and status == "same"
        completed += passed
        required_passed += passed and critical
        if not passed:
            print(f"{key}: {status}, incomplete or missing evidence")
    total = len(expected)
    required = sum(expected.values())
    print(f"Familiar workflow: {same}/{total}. Complete tasks: {completed}/{total}. Required: {required_passed}/{required}.")
    return same * 100 >= 90 * total and completed == total and required_passed == required


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--freeze", action="store_true", help="Write the reference manifest from two Avalonia captures per scene.")
    mode.add_argument("--compare", type=Path, help="Compare candidate layout JSON beside the same scene paths.")
    mode.add_argument("--workflow", type=Path, help="Check a JSON report keyed by W01–W96.")
    parser.add_argument("--evidence", type=Path, default=EVIDENCE)
    args = parser.parse_args()
    if args.freeze:
        freeze(args.evidence)
    elif args.workflow:
        if not compare_workflow(json.loads(args.workflow.read_text(encoding="utf-8"))):
            raise SystemExit(1)
    else:
        manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
        if manifest["source"] != SHA or manifest["workflowCount"] != len(checked_workflow()):
            raise ValueError("The manifest no longer describes this acceptance baseline.")
        if not compare(manifest, args.compare):
            raise SystemExit(1)


if __name__ == "__main__":
    main()
