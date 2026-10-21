"""Offline preparation safety checks; no native application or provider."""
import hashlib
import importlib.util
from contextlib import closing
import io
import http.client
import json
from pathlib import Path
import sqlite3
import tempfile
import threading
import unittest
import zipfile
from unittest.mock import patch, MagicMock

import msgpack
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location(
    "native_chapter_preparation", ROOT / "docs/rust-migration/tools/verify_native_chapter.py")
chapter = importlib.util.module_from_spec(spec)
spec.loader.exec_module(chapter)


class ChapterPreparation(unittest.TestCase):
    def setUp(self):
        (ROOT / "build").mkdir(exist_ok=True)
        self.temporary = tempfile.TemporaryDirectory(prefix="chapter-preparation-test-", dir=ROOT / "build")
        self.addCleanup(self.temporary.cleanup)
        self.directory = Path(self.temporary.name)
        self.source = self.directory / "owner.mxpr"
        encoded = io.BytesIO()
        Image.new("RGB", (5, 7), "white").save(encoded, format="PNG")
        self.original = encoded.getvalue()
        blob_hash = hashlib.sha256(self.original).hexdigest()
        manifest = dict(original_image_files=["second", "first"],
                        unique_images={"0": dict(hash=blob_hash, name="../../owner.webp")})
        row = dict(image_file_ref=0, image_data_ref="cleaned-reference-must-not-be-used",
                   image_state=dict(blk_list=[dict(type="textblock", data=dict(
                       text="Keep source", translation="Keep manual", future_unknown=42))]))
        with closing(sqlite3.connect(self.source)) as connection, connection:
            connection.executescript("""
                CREATE TABLE project_manifest(id INTEGER, manifest_blob BLOB);
                CREATE TABLE page_state(page_path TEXT, row_blob BLOB);
                CREATE TABLE blobs(hash TEXT,kind TEXT,ext TEXT,size INTEGER,data BLOB);
            """)
            connection.execute("INSERT INTO project_manifest VALUES(1,?)", (msgpack.packb(manifest),))
            connection.executemany("INSERT INTO page_state VALUES(?,?)",
                                   [(key, msgpack.packb(row)) for key in manifest["original_image_files"]])
            connection.execute("INSERT INTO blobs VALUES(?,?,?,?,?)",
                               (blob_hash, "image", ".webp", len(self.original), self.original))

    def test_original_order_hash_manual_data_and_no_overwrite(self):
        before = self.source.read_bytes()
        output = self.directory / "prepared"
        result = chapter.prepare(self.source, output)
        self.assertEqual([a["page_key"] for a in result["assets"]], ["second", "first"])
        self.assertEqual(result["owner_statistics"]["manual_protected"], 2)
        self.assertEqual(result["owner_statistics"]["source_eligible_without_manual"], 0)
        for image in result["images"]:
            self.assertEqual(Path(image).read_bytes(), self.original)
            self.assertEqual(Path(image).parent, output / "originals")
        self.assertEqual(self.source.read_bytes(), before)
        self.assertEqual(chapter.verify_prepared(output / "chapter.json")["pages"], 2)
        self.assertEqual(result["source_lang"], "Auto")
        self.assertEqual(result["largest_input_pixels"], 35)
        with self.assertRaises(FileExistsError):
            chapter.prepare(self.source, output)
        self.assertEqual(self.source.read_bytes(), before)
        Path(result["images"][0]).write_bytes(b"changed")
        with self.assertRaises(ValueError):
            chapter.verify_prepared(output / "chapter.json")

    def test_raw_folder_is_separate_from_saved_project_and_bound_read_only(self):
        folder = self.directory / "raw"
        folder.mkdir()
        for name in ("02.webp", "01.webp", "03.webp"):
            (folder / name).write_bytes(self.original)
        output = self.directory / "raw-prepared"
        result = chapter.prepare(self.source, output, folder)
        self.assertEqual(result["owner_statistics"]["pages"], 2)
        self.assertEqual(result["prepared_pages"], 3)
        self.assertEqual([a["original_name"] for a in result["assets"]],
                         ["01.webp", "02.webp", "03.webp"])
        self.assertEqual(chapter.verify_prepared(output / "chapter.json")["pages"], 3)
        self.assertEqual([Path(p).read_bytes() for p in result["images"]], [self.original] * 3)
        (folder / "01.webp").write_bytes(b"changed original")
        with self.assertRaisesRegex(ValueError, "Raw original source changed"):
            chapter.verify_prepared(output / "chapter.json")

    def test_outside_build_and_traversal_refused(self):
        for output in (ROOT / "outside-chapter", ROOT / "build/../outside-chapter", ROOT / "build"):
            with self.assertRaises(ValueError):
                chapter.prepare(self.source, output)

    def test_bad_blob_rejected_before_output(self):
        with closing(sqlite3.connect(self.source)) as connection, connection:
            connection.execute("UPDATE blobs SET data=?", (b"bad",))
        output = self.directory / "prepared"
        with self.assertRaises(ValueError):
            chapter.prepare(self.source, output)
        self.assertFalse(output.exists())

    def test_changed_owner_binding_rejected(self):
        output = self.directory / "prepared"
        chapter.prepare(self.source, output)
        with closing(sqlite3.connect(self.source)) as connection, connection:
            connection.execute("UPDATE blobs SET kind='changed'")
        with self.assertRaisesRegex(ValueError, "Owner source hash changed"):
            chapter.verify_prepared(output / "chapter.json")

    def test_live_limit_refused_before_any_launch(self):
        with self.assertRaisesRegex(ValueError, "complete prepared chapter"):
            chapter.run(None, None, None, live=True, limit=5)

    def test_independent_result_checks_page_order_and_original_blob_bytes(self):
        output = self.directory / "prepared"
        manifest = chapter.prepare(self.source, output)
        proof = self.directory / "proof"
        proof.mkdir()
        result = dict(chapter=True, chapter_pages=2, all_page_save_reopen_pixel_equal=True,
                      manual_edit_save_reopen_preserved=True, story_tail_flushed=True,
                      actions=[dict(action="batch_completed", completed_pages=2)] + [
                          dict(action="export_zip_pages", path=name, ordinals=[0])
                          for name in ("all-edited.zip", "selected.zip")])
        (proof / "result.json").write_text(json.dumps(result), encoding="utf-8")
        with zipfile.ZipFile(proof / "edited.mxpr", "w") as archive:
            archive.writestr("moxzk.json", json.dumps(dict(format_version="3.0", page_order=["p0", "p1"])))
            for ordinal, asset in enumerate(manifest["assets"]):
                archive.writestr(f"pages/p{ordinal}.json", json.dumps(dict(
                    ordinal=ordinal, source_image_blob=asset["sha256"])))
            archive.writestr("blobs/" + manifest["assets"][0]["sha256"], self.original)
        for name in ("all-edited.zip", "selected.zip"):
            with zipfile.ZipFile(proof / name, "w") as archive:
                archive.writestr("000.webp", self.original)
        records = [dict(purpose="translation", status=200, forwarded=False,
                        request=dict(model="fixture"))]
        report = chapter.inspect_native_result(proof, manifest, records, False)
        self.assertEqual(report["status"], "PARTIAL")
        manifest["assets"][0]["sha256"] = "wrong"
        with self.assertRaisesRegex(ValueError, "source asset/order"):
            chapter.inspect_native_result(proof, manifest, records, False)


class ChapterProxy(unittest.TestCase):
    def start(self, live):
        server = chapter.ChapterServer(live)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        def close():
            server.shutdown()
            server.server_close()
            thread.join(timeout=2)
        self.addCleanup(close)
        return server

    def post(self, server, path, body):
        connection = http.client.HTTPConnection("127.0.0.1", server.server_port)
        try:
            connection.request("POST", path, json.dumps(body),
                               {"Content-Type": "application/json", "Authorization": "secret-must-not-log"})
            response = connection.getresponse()
            return response.status, response.read()
        finally:
            connection.close()

    def body(self, model, records):
        return dict(model=model, messages=[dict(role="user", content=[dict(type="text", text=
                    "Production prompt prefix\n" + json.dumps(records))])], stream=False)

    def test_offline_translation_and_story_exact_shapes(self):
        server = self.start(False)
        status, payload = self.post(server, "/v1/chat/completions", self.body(
            "fixture", [dict(block_id="block-7", source="Hello")]))
        self.assertEqual(status, 200)
        content = json.loads(json.loads(payload)["choices"][0]["message"]["content"])
        self.assertEqual(content["translations"][0]["block_id"], "block-7")
        status, payload = self.post(server, "/v1/chat/completions", self.body(
            "fixture", [dict(page=1, source="Hello")]))
        self.assertEqual(status, 200)
        self.assertEqual(json.loads(json.loads(payload)["choices"][0]["message"]["content"]),
                         dict(facts=[], scene="", uncertain=[]))
        self.assertNotIn("secret-must-not-log", json.dumps(server.records))
        self.assertEqual([r["purpose"] for r in server.records], ["translation", "story"])

    def test_live_rejects_wrong_model_endpoint_and_stream_without_upstream(self):
        server = self.start(True)
        body = self.body("wrong-model", [dict(block_id="block-0", source="Hello")])
        for path in ("/api/chat", "/api/pull", "/v1/chat/completions"):
            self.assertEqual(self.post(server, path, body)[0], 502)
        body["model"] = "gemma4:31b-cloud"
        body["stream"] = True
        self.assertEqual(self.post(server, "/api/chat", body)[0], 502)
        self.assertTrue(all(not record["forwarded"] for record in server.records))

    def test_live_forwards_exact_payload_status_and_no_authorization(self):
        server = self.start(True)
        body = self.body("gemma4:31b-cloud", [dict(block_id="block-0", source="Hello")])
        upstream = MagicMock()
        upstream.getresponse.return_value.status = 503
        upstream.getresponse.return_value.read.return_value = b'upstream exact failure bytes'
        real_connection = http.client.HTTPConnection
        def connection(host, port=None, **kwargs):
            return upstream if port == 11434 else real_connection(host, port, **kwargs)
        with patch.object(chapter.http.client, "HTTPConnection", side_effect=connection):
            status, payload = self.post(server, "/api/chat", body)
        self.assertEqual((status, payload), (503, b'upstream exact failure bytes'))
        args, kwargs = upstream.request.call_args
        self.assertEqual(args, ("POST", "/api/chat"))
        self.assertEqual(json.loads(kwargs["body"]), body)
        self.assertEqual(kwargs["headers"], {"Content-Type": "application/json"})
        self.assertNotIn("secret-must-not-log", json.dumps(server.records))


if __name__ == "__main__":
    unittest.main()
