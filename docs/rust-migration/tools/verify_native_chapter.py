"""Prepare immutable original chapter assets for a separate native developer run.

Preparation does not launch the application or contact a model. The existing
owner project and a newly imported project are separate acceptance lanes.
"""
import argparse
from collections import Counter
from contextlib import closing
import hashlib
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import threading
import time
import zipfile

import msgpack
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def unpack(payload):
    return msgpack.unpackb(payload, raw=False, strict_map_key=False)


def prepare(source, output, images_directory=None):
    source = Path(source).resolve(strict=True)
    output = Path(output).resolve()
    build = (ROOT / "build").resolve()
    if output == build or not output.is_relative_to(build):
        raise ValueError("Chapter output must be a new directory inside build/")
    if output.exists():
        raise FileExistsError(output)
    if source.is_relative_to(output):
        raise ValueError("Source must be outside the output directory")
    before = digest(source)
    assets = []
    languages = Counter()
    statistics = dict(pages=0, blocks=0, text_items=0, manual_protected=0,
                      empty_source=0, source_eligible_without_manual=0)
    with closing(sqlite3.connect(source.as_uri() + "?mode=ro", uri=True)) as connection:
        manifest = unpack(connection.execute(
            "SELECT manifest_blob FROM project_manifest WHERE id=1").fetchone()[0])
        order = manifest["original_image_files"]
        if not order or len(set(order)) != len(order):
            raise ValueError("Chapter order must contain unique page keys")
        for ordinal, key in enumerate(order):
            row = unpack(connection.execute(
                "SELECT row_blob FROM page_state WHERE page_path=?", (key,)).fetchone()[0])
            # Original reference deliberately ignores cleaned/current image_data_ref.
            original = row["image_file_ref"]
            metadata = manifest["unique_images"][str(original)]
            blob_hash = metadata["hash"]
            kind, extension, size, data = connection.execute(
                "SELECT kind,ext,size,data FROM blobs WHERE hash=?", (blob_hash,)).fetchone()
            if (kind != "image" or extension.lower() not in (".png", ".jpg", ".jpeg", ".webp")
                    or len(data) != size or hashlib.sha256(data).hexdigest() != blob_hash):
                raise ValueError(f"Invalid original image blob at ordinal {ordinal}")
            state = row["image_state"]
            languages[(state.get("source_lang", "Auto"), state.get("target_lang", "Thai"))] += 1
            with Image.open(io.BytesIO(data)) as image:
                dimensions = list(image.size)
            blocks = [entry["data"] for entry in state.get("blk_list", [])
                      if entry.get("type") == "textblock"]
            statistics["pages"] += 1
            statistics["blocks"] += len(blocks)
            statistics["text_items"] += len(state.get("viewer_state", {}).get("text_items_state", []))
            for block in blocks:
                text = block.get("text", "")
                translation = block.get("translation", "")
                draft = block.get("story_generated_translation")
                manual = translation != draft if draft is not None else bool(translation)
                statistics["manual_protected"] += manual
                statistics["empty_source"] += not text.strip()
                statistics["source_eligible_without_manual"] += (
                    not manual and any(character.isalnum() for character in text))
            assets.append((dict(ordinal=ordinal, page_key=key,
                                original_ref=original, original_name=metadata.get("name"),
                                sha256=blob_hash, size=size, dimensions=dimensions,
                                path=str(output / "originals" / f"{ordinal:03d}{extension.lower()}")), data))
    if digest(source) != before:
        raise ValueError("Owner source changed during preparation")
    if len(languages) != 1:
        raise ValueError("Mixed saved page languages require explicit native per-page routing")
    source_lang, target_lang = next(iter(languages))
    if images_directory is not None:
        images_directory = Path(images_directory).resolve(strict=True)
        if not images_directory.is_dir() or images_directory.is_relative_to(output):
            raise ValueError("Raw image directory must be outside the output")
        images = sorted((p for p in images_directory.iterdir() if p.is_file()
                         and p.suffix.lower() in (".png", ".jpg", ".jpeg", ".webp")),
                        key=lambda p: p.name.casefold())
        if not images or len(images) > 500 or len({p.name.casefold() for p in images}) != len(images):
            raise ValueError("Raw chapter must contain 1..500 uniquely named raster images")
        assets = []
        for ordinal, path in enumerate(images):
            data = path.read_bytes()
            with Image.open(io.BytesIO(data)) as image:
                image.load()
                dimensions = list(image.size)
            assets.append((dict(ordinal=ordinal, page_key=str(path), original_name=path.name,
                                original_path=str(path), sha256=hashlib.sha256(data).hexdigest(),
                                size=len(data), dimensions=dimensions,
                                path=str(output / "originals" / path.name)), data))
    (output / "originals").mkdir(parents=True, exist_ok=False)
    for asset, data in assets:
        with Path(asset["path"]).open("xb") as stream:
            stream.write(data)
    prepared = dict(images=[asset["path"] for asset, _ in assets],
                    prepared_pages=len(assets),
                    source_lang=source_lang, target_lang=target_lang,
                    owner_source=str(source), owner_sha256=before,
                    owner_size=source.stat().st_size, owner_statistics=statistics,
                    saved_page_languages=[dict(source_lang=s, target_lang=t, pages=n)
                                          for (s, t), n in languages.items()],
                    largest_input_pixels=max(a["dimensions"][0] * a["dimensions"][1] for a, _ in assets),
                    assets=[asset for asset, _ in assets],
                    acceptance_lane="new_original_asset_import",
                    owner_project_preservation="requires separate save/reopen oracle",
                    provider="Ollama", model="gemma4:31b-cloud", live_model_calls=0)
    if images_directory is not None:
        prepared.update(raw_input_directory=str(images_directory),
                        acceptance_lane="new_raw_folder_import")
        if any(digest(Path(a["original_path"])) != a["sha256"] for a, _ in assets):
            raise ValueError("Raw source changed during preparation")
    if digest(source) != before:
        raise ValueError("Owner source changed while writing prepared assets")
    with (output / "chapter.json").open("x", encoding="utf-8") as stream:
        json.dump(prepared, stream, ensure_ascii=False, indent=2)
        stream.write("\n")
    return prepared


def verify_prepared(manifest_path):
    manifest_path = Path(manifest_path).resolve(strict=True)
    build = (ROOT / "build").resolve()
    if not manifest_path.is_relative_to(build):
        raise ValueError("Prepared manifest must be inside build/")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if digest(Path(manifest["owner_source"])) != manifest["owner_sha256"]:
        raise ValueError("Owner source hash changed")
    assets = manifest["assets"]
    if (not assets or len(assets) != manifest.get("prepared_pages", manifest["owner_statistics"]["pages"])
            or [a["ordinal"] for a in assets] != list(range(len(assets)))
            or manifest["images"] != [a["path"] for a in assets]
            or len(set(manifest["images"])) != len(assets)):
        raise ValueError("Prepared chapter order/count changed")
    for asset in assets:
        if asset.get("original_path") and digest(Path(asset["original_path"])) != asset["sha256"]:
            raise ValueError("Raw original source changed")
        path = Path(asset["path"]).resolve(strict=True)
        if (not path.is_relative_to(manifest_path.parent / "originals")
                or path.stat().st_size != asset["size"] or digest(path) != asset["sha256"]):
            raise ValueError("Prepared original asset binding changed")
        with Image.open(path) as image:
            if list(image.size) != asset["dimensions"]:
                raise ValueError("Prepared original dimensions changed")
    return dict(passed=True, pages=len(assets), manifest_sha256=digest(manifest_path),
                owner_sha256=manifest["owner_sha256"], live_model_calls=0)


def request_prompt(body):
    messages = body["messages"]
    content = messages[-1]["content"]
    if isinstance(content, str):
        prompt = content
    elif isinstance(content, list) and all(part.get("type") == "text" for part in content):
        prompt = "\n".join(part["text"] for part in content)
    else:
        raise ValueError("Chapter proof expects text-only prompts")
    records = json.loads(prompt.rsplit("\n", 1)[-1])
    if not isinstance(records, list) or not records:
        raise ValueError("Missing source records")
    if all(isinstance(r, dict) and {"page", "source"} <= r.keys() for r in records):
        return "story", records
    if all(isinstance(r, dict) and {"block_id", "source"} <= r.keys() for r in records):
        return "translation", records
    raise ValueError("Unknown chapter prompt records")


def fixture_response(body):
    purpose, records = request_prompt(body)
    if purpose == "story":
        content = dict(facts=[], scene="", uncertain=[])
    else:
        content = dict(translations=[dict(block_id=r["block_id"],
                                          text=f"คำแปลทดสอบ {r['block_id']}") for r in records])
    return {"choices": [{"finish_reason": "stop", "message": {
        "content": json.dumps(content, ensure_ascii=False)}}]}


class ChapterServer(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, live):
        self.live = live
        self.records = []
        self.lock = threading.Lock()
        super().__init__(("127.0.0.1", 0), ChapterHandler)


class ChapterHandler(BaseHTTPRequestHandler):
    def log_message(self, *_arguments):
        pass

    def reply(self, status, payload):
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(payload)))
        self.send_header("Connection", "close")
        self.end_headers()
        try:
            self.wfile.write(payload)
        except ConnectionError:
            pass

    def do_GET(self):
        self.reply(405, b'{"error":"chapter proof accepts POST only"}')

    def do_POST(self):
        entry = dict(path=self.path, started=time.time(), forwarded=False)
        with self.server.lock:
            self.server.records.append(entry)
        try:
            expected_path = "/api/chat" if self.server.live else "/v1/chat/completions"
            if self.path != expected_path:
                raise ValueError("Unexpected chapter endpoint")
            size = int(self.headers.get("Content-Length", "0"))
            if not 0 < size <= 1024 * 1024:
                raise ValueError("Invalid chapter request size")
            raw = self.rfile.read(size)
            body = json.loads(raw)
            if body.get("model") != ("gemma4:31b-cloud" if self.server.live else "fixture"):
                raise ValueError("Unapproved chapter model")
            if body.get("stream", False):
                raise ValueError("Chapter proof requires nonstreaming response")
            purpose, records = request_prompt(body)
            # Request bodies contain source dialogue but never HTTP authorization headers.
            entry.update(purpose=purpose, request=body, source_records=len(records))
            if self.server.live:
                connection = http.client.HTTPConnection("127.0.0.1", 11434, timeout=180)
                try:
                    entry["dispatch_attempted"] = True
                    connection.request("POST", "/api/chat", body=raw,
                                       headers={"Content-Type": "application/json"})
                    entry["forwarded"] = True
                    response = connection.getresponse()
                    status = response.status
                    payload = response.read(4 * 1024 * 1024 + 1)
                    if len(payload) > 4 * 1024 * 1024:
                        raise ValueError("Chapter response exceeds proof limit")
                finally:
                    connection.close()
            else:
                status = 200
                payload = json.dumps(fixture_response(body), ensure_ascii=False).encode("utf-8")
            try:
                response_log = json.loads(payload)
            except (ValueError, UnicodeDecodeError):
                response_log = {"non_json_body": payload.decode("utf-8", errors="replace")}
            entry.update(status=status, response=response_log, finished=time.time())
            self.reply(status, payload)
        except Exception as error:
            entry.update(status=502, error=str(error), finished=time.time())
            self.reply(502, b'{"error":"chapter proof rejected request or upstream failed"}')


def new_build_directory(path):
    path = Path(path).resolve()
    build = (ROOT / "build").resolve()
    if path == build or not path.is_relative_to(build):
        raise ValueError("Run output must be inside build/")
    if path.exists():
        raise FileExistsError(path)
    return path


def inspect_native_result(output, manifest, records, live):
    result = json.loads((output / "result.json").read_text(encoding="utf-8"))
    if (result.get("chapter") is not True or result.get("chapter_pages") != len(manifest["images"])
            or any(result.get(name) is not True for name in (
                "all_page_save_reopen_pixel_equal", "manual_edit_save_reopen_preserved", "story_tail_flushed"))):
        raise ValueError("Native chapter save/reopen/manual/tail assertions missing")
    actions = result["actions"]
    completed = [a for a in actions if a.get("action") == "batch_completed"]
    if len(completed) != 1 or completed[0]["completed_pages"] != len(manifest["images"]):
        raise ValueError("Native completed page count differs from chapter")
    bad = [a for a in actions if a.get("outcome", {}).get("status") in ("failed", "cancelled", "stale")]
    if bad or any(r.get("error") or not 200 <= r.get("status", 0) < 300 for r in records):
        raise ValueError("Native/provider failure, cancellation or stale result")
    if not records or not any(r.get("purpose") == "translation" for r in records):
        raise ValueError("Chapter made no translation requests")
    if len(manifest["images"]) >= 5 and (not any(r.get("purpose") == "story" for r in records)
                                          or result.get("story_source_pages", 0) < 1):
        raise ValueError("Native chapter did not exercise automatic Story checkpoints")
    expected_model = "gemma4:31b-cloud" if live else "fixture"
    if any(r.get("request", {}).get("model") != expected_model for r in records):
        raise ValueError("Observed unapproved model")
    with zipfile.ZipFile(output / "edited.mxpr") as archive:
        if archive.testzip() is not None:
            raise ValueError("Corrupted native project")
        meta = json.loads(archive.read("moxzk.json"))
        if meta["format_version"] != "3.0" or len(meta["page_order"]) != len(manifest["images"]):
            raise ValueError("Invalid native v3 page count")
        for ordinal, page_id in enumerate(meta["page_order"]):
            page = json.loads(archive.read(f"pages/{page_id}.json"))
            asset = manifest["assets"][ordinal]
            if page["ordinal"] != ordinal or page["source_image_blob"] != asset["sha256"]:
                raise ValueError("Native source asset/order changed")
            if hashlib.sha256(archive.read("blobs/" + asset["sha256"])).hexdigest() != asset["sha256"]:
                raise ValueError("Native persisted original asset bytes changed")
    archive_members = {}
    exports = {Path(action["path"]).name: action["ordinals"] for action in actions
               if action.get("action") == "export_zip_pages"}
    for filename in ("all-edited.zip", "selected.zip"):
        with zipfile.ZipFile(output / filename) as archive:
            names = archive.namelist()
            if (archive.testzip() is not None or not names or len(names) != len(set(names))
                    or any("/" in n or "\\" in n or Path(n).suffix.lower()
                           not in (".png", ".jpg", ".jpeg", ".webp") for n in names)):
                raise ValueError("Invalid raster-only export archive")
            ordinals = exports.get(filename)
            if (not ordinals or len(ordinals) != len(set(ordinals))
                    or any(not isinstance(i, int) or not 0 <= i < len(manifest["images"]) for i in ordinals)
                    or names != [Path(manifest["images"][i]).name for i in ordinals]):
                raise ValueError("Native edited export selection/member list mismatch")
            archive_members[filename] = names
            for name, ordinal in zip(names, ordinals):
                with Image.open(io.BytesIO(archive.read(name))) as image:
                    image.load()
                    if list(image.size) != manifest["assets"][ordinal]["dimensions"]:
                        raise ValueError("Export image dimensions changed")
    return dict(status="PARTIAL", native_page_count=len(manifest["images"]),
                original_asset_order_verified=True, raster_zip_integrity_verified=True,
                requests_by_purpose=dict(Counter(r["purpose"] for r in records)),
                actual_forwarded_model_calls=sum(r["forwarded"] for r in records),
                fixture_requests=0 if live else len(records), archive_members=archive_members,
                native_all_page_pixel_assertion=True, native_manual_edit_assertion=True,
                native_story_checkpoint_count=result.get("story_checkpoint_count"),
                native_story_source_pages=result.get("story_source_pages"),
                native_story_tail_flushed=True,
                independent_full_compositor_pixels="NOT RUN", owner_project_preservation="SEPARATE LANE",
                native_result=result)


def run(binary, manifest_path, output, live=False, limit=None):
    if live and limit is not None:
        raise ValueError("Live chapter must use the complete prepared chapter")
    verify_prepared(manifest_path)
    binary = Path(binary).resolve(strict=True)
    manifest_path = Path(manifest_path).resolve(strict=True)
    output = new_build_directory(output)
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if limit is not None and not 1 <= limit <= len(manifest["images"]):
        raise ValueError("Invalid offline page limit")
    bindings = {str(path): digest(path) for path in
                [binary, manifest_path, Path(manifest["owner_source"])] + [Path(p) for p in manifest["images"]]}
    bindings.update({asset["original_path"]: digest(Path(asset["original_path"]))
                     for asset in manifest["assets"] if asset.get("original_path")})
    binding_directory = new_build_directory(output.with_name(output.name + "-driver"))
    binding_directory.mkdir(parents=True)
    if limit is not None:
        manifest["images"] = manifest["images"][:limit]
        manifest["assets"] = manifest["assets"][:limit]
        manifest["preparation_manifest"] = str(manifest_path)
        manifest["offline_page_limit"] = limit
        manifest_path = binding_directory / "limited-chapter.json"
        with manifest_path.open("x", encoding="utf-8") as stream:
            json.dump(manifest, stream, ensure_ascii=False, indent=2)
        bindings[str(manifest_path)] = digest(manifest_path)
    environment = os.environ.copy()
    binary_dir = str(binary.parent)
    windows = environment.get("SystemRoot", "C:/Windows")
    environment.update(PATH=binary_dir + ";" + windows + "/System32;" + windows,
                       QT_PLUGIN_PATH=binary_dir, QT_QPA_PLATFORM_PLUGIN_PATH=str(binary.parent / "platforms"),
                       QT_QPA_PLATFORM="windows")
    if not live:
        environment["MOXZK_USE_GPU"] = "false"
    server = ChapterServer(live)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    environment["MOXZK_TRANSLATION_TEST_PORT"] = str(server.server_port)
    command = [str(binary), "--self-test-chapter-live" if live else "--self-test-chapter",
               str(manifest_path), str(output)]
    execution = dict(command=command, live=live, before_sha256=bindings, status="STARTED")
    try:
        with (binding_directory / "native-stdout.txt").open("xb") as stdout, (
                binding_directory / "native-stderr.txt").open("xb") as stderr:
            completed = subprocess.run(command, env=environment, stdout=stdout, stderr=stderr,
                                       timeout=7200 if live else 600,
                                       creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        execution.update(exit_code=completed.returncode, status="EXITED")
    except subprocess.TimeoutExpired:
        execution["status"] = "TIMEOUT"
        raise
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=2)
        execution["after_sha256"] = {path: digest(Path(path)) for path in bindings}
        execution["inputs_unchanged"] = execution["after_sha256"] == bindings
        (binding_directory / "execution.json").write_text(json.dumps(execution, indent=2), encoding="utf-8")
        (binding_directory / "provider-requests.json").write_text(
            json.dumps(server.records, ensure_ascii=False, indent=2), encoding="utf-8")
    if not execution["inputs_unchanged"] or completed.returncode != 0:
        raise ValueError("Native run failed or immutable input changed; see driver evidence")
    report = inspect_native_result(output, manifest, server.records, live)
    report["inputs_unchanged"] = True
    (binding_directory / "independent-chapter.json").write_text(
        json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    preparation = commands.add_parser("prepare", help="Extract original assets; no application/model calls")
    preparation.add_argument("--source", type=Path, required=True)
    preparation.add_argument("--output", type=Path, required=True)
    preparation.add_argument("--images-directory", type=Path,
                             help="Use the owner's raw image folder for the new-import lane")
    verification = commands.add_parser("verify-prepared", help="Check source and all extracted asset bindings")
    verification.add_argument("--manifest", type=Path, required=True)
    execution = commands.add_parser("run", help="Run native chapter; offline fixture unless explicitly --live")
    execution.add_argument("--binary", type=Path, required=True)
    execution.add_argument("--manifest", type=Path, required=True)
    execution.add_argument("--output", type=Path, required=True)
    execution.add_argument("--live", action="store_true")
    execution.add_argument("--limit", type=int)
    arguments = parser.parse_args()
    if arguments.command == "prepare":
        result = prepare(arguments.source, arguments.output, arguments.images_directory)
        result = dict(manifest=str(arguments.output.resolve() / "chapter.json"),
                      prepared_pages=result["prepared_pages"],
                      owner_statistics=result["owner_statistics"],
                      saved_page_languages=result["saved_page_languages"],
                      largest_input_pixels=result["largest_input_pixels"],
                      owner_sha256=result["owner_sha256"], live_model_calls=0)
    elif arguments.command == "verify-prepared":
        result = verify_prepared(arguments.manifest)
    else:
        result = run(arguments.binary, arguments.manifest, arguments.output,
                     arguments.live, arguments.limit)
    print(json.dumps(result, indent=2))
