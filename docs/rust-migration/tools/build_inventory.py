"""Build planning evidence from tracked Python source; does not import the app.

Run from repository root with Python 3.12. This is an analysis tool, not part of
the proposed Rust runtime. Static routing is provisional, not proof of parity.
"""
from __future__ import annotations

import ast
import collections
import csv
import hashlib
import json
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
OUT = ROOT / "docs" / "rust-migration"


def route(path: str, symbol: str) -> tuple[str, str, str]:
    if path.startswith("tests/"):
        return "regression", "oracle-port", "P0/P1-P7"
    if path.startswith("audit/"):
        return "audit", "reference-only", "P0"
    if path.startswith(("app/ui/canvas/webtoons/", "pipeline/webtoon_batch/")) or path in {
        "app/controllers/webtoons.py", "pipeline/webtoon_utils.py"
    }:
        return "webtoon", "remove-runtime-keep-legacy-reader", "W0/P1"
    if "webtoon" in symbol.lower() or "spanning" in symbol.lower():
        return "mixed-webtoon", "review-split-legacy-compatibility", "W0/P1"
    if path.startswith("app/ui/dayu_widgets/"):
        return "qt-widgets", "replace-widget-behavior-if-used", "P2"
    if path.startswith(("app/projects/",)):
        return "document-storage", "port-neutral-data-and-legacy-decoder", "P1"
    if path in {"app/controllers/projects.py", "app/controllers/psd_exporter.py", "app/controllers/psd_importer.py", "app/controllers/psd_support.py"} or path.endswith(("file_handler.py", "archives.py", "path_materialization.py")):
        return "import-save-export", "port-io-and-document-workflows", "P1/P6"
    if path.startswith(("modules/translation/",)) or path.endswith("translation_handler.py"):
        return "translation-story", "port-providers-prompts-cache-and-ownership", "P4"
    if path.startswith(("modules/detection/", "modules/ocr/", "modules/inpainting/")):
        return "vision-models", "port-native-inference-blocked-until-model-gates", "P5"
    if path.startswith("modules/rendering/") or path.startswith("app/ui/canvas/text"):
        return "text-layout", "port-layout-shaping-and-rich-text", "P3"
    if path.startswith("app/ui/commands/"):
        return "undo-commands", "replace-qt-command-with-domain-edit", "P2/P3"
    if path.startswith(("app/ui/canvas/",)):
        return "canvas", "port-page-space-tools-and-rendering", "P2/P3"
    if path.startswith(("app/ui/settings/",)):
        return "settings", "port-controls-and-native-settings-migration", "P2/P7"
    if path.startswith("pipeline/"):
        return "job-pipeline", "port-real-desktop-flow-then-unify", "P4/P5"
    if path.startswith("imkit/"):
        return "image-kernel", "replace-or-port-numerics-codecs", "P2/P5/P6"
    if path.startswith("modules/utils/"):
        return "runtime-utils", "port-or-replace-native-runtime", "P1/P5/P7"
    if path == "moxzk.py":
        return "startup-windows", "replace-python-entrypoint-native-ipc", "P2/P7"
    return "application-ui", "port-actual-user-behavior-to-rust-shell", "P2/P3/P4"


def call_name(node: ast.AST) -> str:
    if isinstance(node, ast.Name):
        return node.id
    if isinstance(node, ast.Attribute):
        base = call_name(node.value)
        return (base + "." if base else "") + node.attr
    return "<dynamic>"


def build() -> None:
    paths = subprocess.check_output(["git", "ls-files", "*.py"], cwd=ROOT, text=True).splitlines()
    paths = [p for p in paths if not p.startswith("docs/rust-migration/")]
    rows, files, errors = [], [], []
    for path in paths:
        payload = (ROOT / path).read_bytes()
        try:
            tree = ast.parse(payload.decode("utf-8-sig"), filename=path)
        except (SyntaxError, UnicodeError) as exc:
            errors.append({"file": path, "error": str(exc)})
            continue
        file_imports = sorted({ast.unparse(n) for n in ast.walk(tree) if isinstance(n, (ast.Import, ast.ImportFrom))})
        start_count = len(rows)

        def visit(node: ast.AST, parents: list[str]) -> None:
            for child in ast.iter_child_nodes(node):
                if isinstance(child, (ast.ClassDef, ast.FunctionDef, ast.AsyncFunctionDef)):
                    names = parents + [child.name]
                    if isinstance(child, (ast.FunctionDef, ast.AsyncFunctionDef)):
                        symbol = ".".join(names)
                        group, disposition, phase = route(path, symbol)
                        # ast.walk reports lexical calls, including nested definitions;
                        # this is a search hint, not a resolved runtime call graph.
                        calls = sorted({call_name(n.func) for n in ast.walk(child) if isinstance(n, ast.Call)})
                        args = ast.unparse(child.args)
                        return_type = ast.unparse(child.returns) if child.returns else ""
                        rows.append({
                            "id": f"{path}:{symbol}@{child.lineno}", "file": path,
                            "symbol": symbol, "line": child.lineno,
                            "end_line": child.end_lineno, "signature": f"{child.name}({args})" + (f" -> {return_type}" if return_type else ""),
                            "docstring": ast.get_docstring(child) or "", "group": group,
                            "planned_disposition": disposition, "phase": phase,
                            "lexical_calls": calls,
                            "webtoon_reference": any("webtoon" in ast.unparse(n).lower() for n in ast.walk(child) if isinstance(n, (ast.Name, ast.Attribute))),
                            "verification": "static-inventory-only; not runtime parity",
                            "report": "processing-translation.md" if group in {"translation-story", "vision-models", "job-pipeline", "image-kernel"} else "storage-import-export.md" if group in {"document-storage", "import-save-export", "startup-windows"} else "ui-canvas.md",
                            "target_symbol": "pending-implementation", "acceptance_case": "pending-link-to-feature-case",
                            "migration_status": "planned-only", "observed_result": "not-tested",
                        })
                    visit(child, names)
                else:
                    visit(child, parents)
        visit(tree, [])
        files.append({"file": path, "sha256": hashlib.sha256(payload).hexdigest(), "lines": len(payload.splitlines()), "functions": len(rows)-start_count, "imports": file_imports})
    production = [r for r in rows if r["group"] not in {"regression", "audit"}]
    metadata = {
        "source_commit": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip(),
        "date": "2026-10-12", "file_count": len(paths), "parsed_file_count": len(files),
        "function_count": len(rows), "production_function_count": len(production),
        "groups": dict(collections.Counter(r["group"] for r in rows)),
        "parse_errors": errors,
        "limitations": ["Only tracked .py definitions; excludes lambdas/generated runtime methods, Python .spec and PowerShell.", "Grouping and destination are provisional file/symbol routing, not manual verification of each callable.", "Nested lexical calls are not resolved dynamic dispatch, reachability, or feature coverage.", "Vendor widget/model helpers are listed for accountability, not one-to-one Rust ports."]
    }
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / "function-inventory.json").write_text(json.dumps({"metadata": metadata, "files": files, "functions": rows}, ensure_ascii=False, indent=2)+"\n", encoding="utf-8")
    cols = ["id", "file", "symbol", "line", "end_line", "signature", "group", "planned_disposition", "phase", "webtoon_reference", "verification", "report", "target_symbol", "acceptance_case", "migration_status", "observed_result"]
    with (OUT / "function-inventory.csv").open("w", newline="", encoding="utf-8-sig") as f:
        writer = csv.DictWriter(f, fieldnames=cols, extrasaction="ignore")
        writer.writeheader()
        writer.writerows(rows)
    lines = ["# Callable inventory ของ source เดิม", "", f"Baseline `{metadata['source_commit']}` • 2026-10-12", "", f"ตรวจ {len(files)}/{len(paths)} tracked Python files; พบ {len(rows)} named function/method definitions (production {len(production)}, รวม vendor helpers).", "", "นี่คือทะเบียน static AST เพื่อกันฟังก์ชันตกหล่น ไม่ใช่การยืนยันว่าทุกฟังก์ชันถูกเรียกหรือทำงานสมบูรณ์; อ่านพฤติกรรมและ acceptance cases ในรายงานประกอบ CSV เปิดใน Excel ได้ JSON มี docstring, imports, lexical call hints และ hash ต่อไฟล์", "", "## ขอบเขตและการติดตาม", "", "- รวม nested functions/methods, async และ abstract methods; ไม่รวม lambdas, generated methods, `.spec`, `.ps1`, `.iss`, resource catalogs.", "- `planned_disposition` เป็น routing เบื้องต้น: ต้องยืนยัน reachability/พฤติกรรมก่อนย้ายหรือลบ; ไม่มีข้อเสนอพอร์ต vendor widget ทุกตัว.", "- `webtoon_reference=true` ในไฟล์ผสมหมายถึงต้องแยกสาขา Webtoon ออก ไม่ใช่ลบทั้ง function.", "- ก่อนปิดงานแต่ละกลุ่ม เติม implementation symbol, acceptance test ID และ observed result ในทะเบียนฉบับติดตาม; การมีชื่อครบยังไม่ใช่ parity.", "", "| Group | Definitions |", "|---|---:|"]
    lines += [f"| {g} | {count} |" for g,count in sorted(metadata["groups"].items())]
    lines += ["", "## ดัชนีรายไฟล์", "", "| Source | Lines | Named definitions |", "|---|---:|---:|"]
    lines += [f"| [{f['file']}](../../{f['file']}) | {f['lines']} | {f['functions']} |" for f in files]
    (OUT / "FUNCTION_INDEX.md").write_text("\n".join(lines)+"\n", encoding="utf-8")
    print(json.dumps(metadata, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    build()
