"""Offline checks only: no OneOCR worker, Qt GUI, native binary or downloads."""
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import verify_native_editor_detection as oracle
from modules.ocr import oneocr_runtime
from modules.ocr.oneocr_engine import WindowsOneOCREngine


class OneOCREditorOracleTests(unittest.TestCase):
    def test_runtime_uses_only_existing_cache_matching_verified_package(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            cache, package = root / "1.2.3.4", root / "package"
            cache.mkdir()
            package.mkdir()
            for name in oneocr_runtime.REQUIRED_FILES:
                for directory in (cache, package):
                    (directory / name).write_bytes(name.encode())
            with patch.object(oneocr_runtime, "runtime_root", return_value=root), patch.object(
                oneocr_runtime, "active_runtime_dir", return_value=cache
            ), patch.object(
                oneocr_runtime, "discover_snipping_tool", return_value=(package, cache.name, "X64")
            ), patch.object(WindowsOneOCREngine, "initialize", side_effect=AssertionError("must not initialize")):
                self.assertEqual(oracle.local_oneocr_engine().runtime_dir, cache.resolve())
                (cache / "oneocr.onemodel").write_bytes(b"altered")
                with self.assertRaisesRegex(AssertionError, "cache differs"):
                    oracle.local_oneocr_engine()

    def test_missing_cache_does_not_discover_or_install(self):
        with patch.object(oneocr_runtime, "active_runtime_dir", return_value=None), patch.object(
            oneocr_runtime, "discover_snipping_tool", side_effect=AssertionError("must not discover")
        ):
            with self.assertRaisesRegex(AssertionError, "existing local cache"):
                oracle.local_oneocr_engine()

    def test_sqlite_conversion_is_cleaned_when_reader_fails(self):
        with patch.object(oracle, "to_sqlite", return_value=(Path("converted.mxpr"), "temporary")), patch.object(
            oracle, "cleanup_sqlite_copy"
        ) as cleanup:
            with self.assertRaisesRegex(RuntimeError, "reader failed"):
                with oracle.sqlite_copy(Path("canonical.mxpr")) as path:
                    self.assertEqual(path, Path("converted.mxpr"))
                    raise RuntimeError("reader failed")
            cleanup.assert_called_once_with("temporary")


if __name__ == "__main__":
    unittest.main()
