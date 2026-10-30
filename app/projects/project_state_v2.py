from __future__ import annotations

import hashlib
import os
import sqlite3
import tempfile
import threading
from dataclasses import dataclass, field
from types import SimpleNamespace
from typing import TYPE_CHECKING

import msgpack

from .parsers import ProjectDecoder, ProjectEncoder, ensure_string_keys
from modules.utils.file_handler import ensure_prepared_path_materialized
from modules.utils.document_state import PROJECT_STATE_LOCK

if TYPE_CHECKING:
    from controller import Moxzk


_SQLITE_HEADER = b"SQLite format 3\x00"
_SAVE_LOCK = threading.RLock()
_CONN_CACHE_LOCK = threading.RLock()
_CONN_CACHE: dict[str, tuple[sqlite3.Connection, threading.RLock]] = {}
_LAZY_BLOB_LOCK = threading.RLock()
_LAZY_BLOBS_BY_PATH: dict[str, tuple[str, str]] = {}


@dataclass
class SaveOrder:
    generation: int = 0
    sequence: int = 0
    saved: dict[str, int] = field(default_factory=dict)

    def invalidate(self):
        with _SAVE_LOCK:
            self.generation += 1

    def capture(self, snapshot, destination):
        self.sequence += 1
        snapshot._save_ticket = SaveTicket(self, self.generation, self.sequence,
                                           os.path.normcase(os.path.abspath(destination)))
        return snapshot


@dataclass
class SaveTicket:
    order: SaveOrder
    generation: int
    sequence: int
    destination: str
    status: str = "pending"

    def current(self):
        return self.generation == self.order.generation


def is_sqlite_project_file(file_name: str) -> bool:
    if not os.path.isfile(file_name):
        return False
    try:
        with open(file_name, "rb") as fh:
            return fh.read(16) == _SQLITE_HEADER
    except Exception:
        return False


def _sha256_bytes(payload: bytes) -> str:
    return hashlib.sha256(payload).hexdigest()


def _read_file_bytes(path: str) -> bytes:
    with open(path, "rb") as fh:
        return fh.read()


def _init_schema(conn: sqlite3.Connection) -> None:
    conn.execute(
        """
        CREATE TABLE IF NOT EXISTS meta (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        )
        """
    )
    conn.execute(
        """
        CREATE TABLE IF NOT EXISTS project_manifest (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            manifest_blob BLOB NOT NULL
        )
        """
    )
    conn.execute(
        """
        CREATE TABLE IF NOT EXISTS page_state (
            page_path TEXT PRIMARY KEY,
            row_blob BLOB NOT NULL
        )
        """
    )
    # Keep legacy interim table for backward local compatibility.
    conn.execute(
        """
        CREATE TABLE IF NOT EXISTS project_state (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            state_blob BLOB NOT NULL
        )
        """
    )
    conn.execute(
        """
        CREATE TABLE IF NOT EXISTS blobs (
            hash TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            ext TEXT NOT NULL,
            size INTEGER NOT NULL,
            data BLOB NOT NULL
        )
        """
    )
    conn.execute(
        """
        CREATE TABLE IF NOT EXISTS source_fingerprints (
            path TEXT PRIMARY KEY,
            size INTEGER NOT NULL,
            mtime_ns INTEGER NOT NULL,
            hash TEXT NOT NULL
        )
        """
    )
    conn.execute(
        """
        CREATE TABLE IF NOT EXISTS batch_report (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            report_blob BLOB
        )
        """
    )


def _configure_connection(conn: sqlite3.Connection) -> None:
    conn.execute("PRAGMA journal_mode=DELETE")
    conn.execute("PRAGMA synchronous=NORMAL")
    conn.execute("PRAGMA temp_store=MEMORY")


def _get_cached_connection(file_name: str) -> tuple[sqlite3.Connection, threading.RLock]:
    db_key = os.path.abspath(file_name)
    with _CONN_CACHE_LOCK:
        cached = _CONN_CACHE.get(db_key)
        if cached is not None:
            return cached

        conn = sqlite3.connect(db_key, check_same_thread=False, timeout=30.0)
        _configure_connection(conn)
        _init_schema(conn)
        lock = threading.RLock()
        _CONN_CACHE[db_key] = (conn, lock)
        return conn, lock


def close_cached_connection(file_name: str | None = None) -> None:
    with _SAVE_LOCK, _CONN_CACHE_LOCK:
        if file_name:
            db_key = os.path.abspath(file_name)
            cached = _CONN_CACHE.pop(db_key, None)
            if cached is not None:
                conn, _ = cached
                conn.close()
            with _LAZY_BLOB_LOCK:
                stale_paths = [p for p, (mapped_db, _) in _LAZY_BLOBS_BY_PATH.items() if mapped_db == db_key]
                for path in stale_paths:
                    _LAZY_BLOBS_BY_PATH.pop(path, None)
            return

        for conn, _ in _CONN_CACHE.values():
            conn.close()
        _CONN_CACHE.clear()
    with _LAZY_BLOB_LOCK:
        _LAZY_BLOBS_BY_PATH.clear()


def remap_project_file_path(old_file_name: str, new_file_name: str) -> None:
    old_key = os.path.abspath(old_file_name)
    new_key = os.path.abspath(new_file_name)
    if old_key == new_key:
        return

    with _LAZY_BLOB_LOCK:
        remapped_entries = [
            (path, blob_hash)
            for path, (mapped_db, blob_hash) in _LAZY_BLOBS_BY_PATH.items()
            if mapped_db == old_key
        ]

    close_cached_connection(old_key)

    with _LAZY_BLOB_LOCK:
        for path, blob_hash in remapped_entries:
            _LAZY_BLOBS_BY_PATH[path] = (new_key, blob_hash)


def register_lazy_blob_path(project_file: str, output_path: str, blob_hash: str) -> None:
    if not output_path or not blob_hash:
        return
    abs_path = os.path.abspath(output_path)
    db_key = os.path.abspath(project_file)
    # Avoid stale collisions when loading multiple projects into the same temp_dir.
    if os.path.isfile(abs_path):
        try:
            os.remove(abs_path)
        except OSError:
            pass
    with _LAZY_BLOB_LOCK:
        _LAZY_BLOBS_BY_PATH[abs_path] = (db_key, str(blob_hash))


def ensure_lazy_blob_materialized(path: str) -> bool:
    if not path:
        return False
    abs_path = os.path.abspath(path)
    try:
        if os.path.isfile(abs_path) and os.path.getsize(abs_path) > 0:
            return True
    except Exception:
        pass

    with _LAZY_BLOB_LOCK:
        mapped = _LAZY_BLOBS_BY_PATH.get(abs_path)
        if mapped is None:
            return os.path.isfile(abs_path)
        db_key, blob_hash = mapped
        conn, conn_lock = _get_cached_connection(db_key)
        with conn_lock:
            row = conn.execute("SELECT data FROM blobs WHERE hash = ?", (blob_hash,)).fetchone()
        if row is None or row[0] is None:
            return False

        target_dir = os.path.dirname(abs_path)
        if target_dir:
            os.makedirs(target_dir, exist_ok=True)
        fd, temp_path = tempfile.mkstemp(prefix=".blob_tmp_", dir=target_dir or None)
        os.close(fd)
        try:
            with open(temp_path, "wb") as fh:
                fh.write(row[0])
            try:
                os.replace(temp_path, abs_path)
            except PermissionError:
                if not (os.path.isfile(abs_path) and os.path.getsize(abs_path) > 0):
                    raise
        finally:
            if os.path.exists(temp_path):
                try:
                    os.remove(temp_path)
                except OSError:
                    pass
    return True


def snapshot_project_state(moxzk: "Moxzk") -> SimpleNamespace:
    """Capture on the UI thread; workers must not read live settings or page state."""
    with PROJECT_STATE_LOCK:
        return _snapshot_project_state(moxzk)


def _snapshot_project_state(moxzk):
    values = {name: getattr(moxzk, name) for name in (
        "curr_img_idx", "image_files", "image_states", "image_history",
        "current_history_index", "image_patches", "displayed_images", "loaded_images",
        "auto_story_memory", "summarized_story_pages",
    )}
    values["displayed_images"] = list(values["displayed_images"])
    values["summarized_story_pages"] = list(values["summarized_story_pages"])
    # The writer only uses history lengths; copying decoded images wastes memory.
    values["in_memory_history"] = {path: [None] * len(history)
                                   for path, history in moxzk.in_memory_history.items()}
    values["settings"] = moxzk.settings_page.get_llm_settings()
    values["workflow_settings"] = getattr(moxzk, "workflow_settings", {})
    values["batch_report"] = getattr(getattr(moxzk, "batch_report_ctrl", None), "_latest_batch_report", None)
    # Reuse the save codec: Qt painter paths cannot be copied with deepcopy.
    values = msgpack.unpackb(msgpack.packb(values, default=ProjectEncoder().encode, use_bin_type=True),
                            object_hook=ProjectDecoder().decode, strict_map_key=True)
    settings = values.pop("settings")
    values["settings_page"] = SimpleNamespace(get_llm_settings=lambda: settings)
    values["batch_report_ctrl"] = SimpleNamespace(_latest_batch_report=values.pop("batch_report"))
    return SimpleNamespace(**values)


def save_state_to_proj_file_v2(moxzk: "Moxzk", file_name: str) -> None:
    # Save As can read lazy assets from another destination; keep one writer.
    with _SAVE_LOCK:
        ticket = getattr(moxzk, "_save_ticket", None)
        if ticket and (not ticket.current() or
                       ticket.sequence < ticket.order.saved.get(ticket.destination, 0)):
            ticket.status = "superseded"
            return
        try:
            _save_state_to_proj_file_v2(moxzk, file_name)
        except Exception:
            if ticket:
                ticket.status = "failed"
            raise
        if ticket:
            ticket.order.saved[ticket.destination] = ticket.sequence
            ticket.status = "saved"


def _save_state_to_proj_file_v2(moxzk: "Moxzk", file_name: str) -> None:
    encoder = ProjectEncoder()

    page_paths = [os.path.normcase(os.path.abspath(path)) for path in moxzk.image_files]
    if len(page_paths) != len(set(page_paths)):
        raise ValueError("Duplicate page path in project order")
    for path in moxzk.image_files:
        history = moxzk.image_history.get(path, [])
        index = moxzk.current_history_index.get(path, 0)
        if history and not 0 <= index < len(history):
            raise ValueError(f"Invalid image history index for {path}: {index}")

    target_dir = os.path.dirname(os.path.abspath(file_name))
    if target_dir:
        os.makedirs(target_dir, exist_ok=True)

    existing_is_sqlite = is_sqlite_project_file(file_name)
    use_temp_and_replace = os.path.exists(file_name) and not existing_is_sqlite
    if use_temp_and_replace:
        fd, temp_db_path = tempfile.mkstemp(prefix=".mxprv2_tmp_", suffix=".mxpr", dir=target_dir or None)
        os.close(fd)
        db_path = temp_db_path
    else:
        temp_db_path = None
        db_path = file_name

    if use_temp_and_replace:
        conn = sqlite3.connect(db_path, check_same_thread=False, timeout=30.0)
        _configure_connection(conn)
        _init_schema(conn)
        conn_lock = threading.RLock()
    else:
        conn, conn_lock = _get_cached_connection(db_path)

    try:
        with conn:
            # Track which hashes have been written in this save so we don't re-read
            # the same file twice, but do NOT hold the payload bytes in memory.
            _written_blob_hashes: set[str] = set()
            fingerprint_updates: dict[str, tuple[int, int, str]] = {}
            image_id_counter = 0
            image_path_to_id: dict[str, int] = {}
            unique_images: dict[int, dict[str, str]] = {}

            image_data_references: dict[str, int] = {}
            image_files_references: dict[str, int] = {}
            in_memory_history_references: dict[str, list[int]] = {}
            image_history_references: dict[str, list[int]] = {}
            image_patches_references: dict[str, list[dict]] = {}

            def add_blob_if_needed(path: str, kind: str) -> str:
                abs_path = os.path.abspath(path)
                with _LAZY_BLOB_LOCK:
                    lazy_mapped = _LAZY_BLOBS_BY_PATH.get(abs_path)
                if lazy_mapped is not None:
                    _, lazy_hash = lazy_mapped
                    blob_exists = conn.execute(
                        "SELECT 1 FROM blobs WHERE hash = ? LIMIT 1",
                        (lazy_hash,),
                    ).fetchone()
                    if blob_exists:
                        try:
                            stat = os.stat(path)
                            fingerprint_updates[path] = (
                                int(stat.st_size),
                                int(stat.st_mtime_ns),
                                lazy_hash,
                            )
                        except OSError:
                            pass
                        _written_blob_hashes.add(lazy_hash)
                        return lazy_hash

                if not ensure_lazy_blob_materialized(path):
                    ensure_prepared_path_materialized(path)
                stat = os.stat(path)
                size = int(stat.st_size)
                mtime_ns = int(stat.st_mtime_ns)

                cached = conn.execute(
                    """
                    SELECT hash FROM source_fingerprints
                    WHERE path = ? AND size = ? AND mtime_ns = ?
                    """,
                    (path, size, mtime_ns),
                ).fetchone()
                if cached and cached[0]:
                    blob_hash = str(cached[0])
                    blob_exists = conn.execute(
                        "SELECT 1 FROM blobs WHERE hash = ? LIMIT 1",
                        (blob_hash,),
                    ).fetchone()
                    if blob_exists:
                        return blob_hash

                # Fast path: if this file was materialised from a project blob we
                # already know the content-hash without reading the file.  Verify the
                # blob still exists in the DB and return immediately.
                payload = _read_file_bytes(path)
                blob_hash = _sha256_bytes(payload)
                if blob_hash not in _written_blob_hashes:
                    ext = os.path.splitext(path)[1].lower()
                    # Stream directly to DB — avoids holding all payloads in memory.
                    conn.execute(
                        "INSERT OR IGNORE INTO blobs(hash, kind, ext, size, data) VALUES(?, ?, ?, ?, ?)",
                        (blob_hash, kind, ext, len(payload), sqlite3.Binary(payload)),
                    )
                    _written_blob_hashes.add(blob_hash)
                fingerprint_updates[path] = (size, mtime_ns, blob_hash)
                return blob_hash

            def assign_image_id(path: str) -> int:
                nonlocal image_id_counter
                if path in image_path_to_id:
                    return image_path_to_id[path]

                image_id = image_id_counter
                image_id_counter += 1
                image_path_to_id[path] = image_id
                blob_hash = add_blob_if_needed(path, "image")
                unique_images[image_id] = {"hash": blob_hash, "name": os.path.basename(path)}
                return image_id

            for file_path, history in moxzk.in_memory_history.items():
                in_memory_history_references[file_path] = []
                for idx, _img in enumerate(history):
                    path = moxzk.image_history[file_path][idx]
                    image_id = assign_image_id(path)
                    if idx == moxzk.current_history_index.get(file_path, 0):
                        image_data_references[file_path] = image_id
                    in_memory_history_references[file_path].append(image_id)

            for file_path in moxzk.image_files:
                image_id = assign_image_id(file_path)
                image_files_references[file_path] = image_id

                if file_path in moxzk.image_history:
                    image_history_references[file_path] = []
                    for history_path in moxzk.image_history[file_path]:
                        hist_id = assign_image_id(history_path)
                        image_history_references[file_path].append(hist_id)

            for page_path, patch_list in moxzk.image_patches.items():
                image_patches_references[page_path] = []
                for patch in patch_list:
                    src_png = patch["png_path"]
                    blob_hash = add_blob_if_needed(src_png, "patch")
                    image_patches_references[page_path].append(
                        {"bbox": patch["bbox"], "png_hash": blob_hash, "hash": patch["hash"]}
                    )

            page_paths = list(
                dict.fromkeys(
                    list(moxzk.image_files)
                    + list(moxzk.image_states.keys())
                    + list(image_history_references.keys())
                    + list(in_memory_history_references.keys())
                    + list(image_patches_references.keys())
                )
            )

            page_rows: dict[str, bytes] = {}
            for page_path in page_paths:
                row_payload = {
                    "image_state": moxzk.image_states.get(page_path, {}),
                    "image_file_ref": image_files_references.get(page_path),
                    "image_data_ref": image_data_references.get(page_path),
                    "image_history_refs": image_history_references.get(page_path, []),
                    "in_memory_history_refs": in_memory_history_references.get(page_path, []),
                    "patches": image_patches_references.get(page_path, []),
                }
                refs = [row_payload['image_file_ref'], row_payload['image_data_ref'],
                        *row_payload['image_history_refs'], *row_payload['in_memory_history_refs']]
                if any(ref is not None and ref not in unique_images for ref in refs):
                    raise ValueError(f"Invalid image reference for {page_path}")
                page_rows[page_path] = msgpack.packb(row_payload, default=encoder.encode, use_bin_type=True)

            required_blobs = {image['hash'] for image in unique_images.values()}
            required_blobs.update(patch['png_hash'] for patches in image_patches_references.values() for patch in patches)
            stored_blobs = {row[0] for row in conn.execute('SELECT hash FROM blobs')}
            if required_blobs - stored_blobs:
                raise ValueError("Project image or patch references a missing blob")

            manifest = {
                "workflow": getattr(moxzk, "workflow_settings", {}),
                "current_image_index": moxzk.curr_img_idx,
                "original_image_files": moxzk.image_files,
                "current_history_index": moxzk.current_history_index,
                "displayed_images": list(moxzk.displayed_images),
                "loaded_images": moxzk.loaded_images,
                "llm_extra_context": moxzk.settings_page.get_llm_settings().get("extra_context", ""),
                "project_glossary": moxzk.settings_page.get_llm_settings().get("project_glossary", ""),
                "project_memory": moxzk.settings_page.get_llm_settings().get("project_memory", ""),
                "auto_story_memory_enabled": moxzk.settings_page.get_llm_settings().get("auto_story_memory_enabled", False),
                "auto_story_memory": moxzk.auto_story_memory,
                "summarized_story_pages": sorted(moxzk.summarized_story_pages),
                "llm_story_continuity": {
                    key: value
                    for key, value in moxzk.settings_page.get_llm_settings().items()
                    if key in {
                        "continuity_enabled",
                        "previous_context_pages",
                        "next_preview_pages",
                        "skip_empty_context_pages",
                        "skip_sfx_only_context_pages",
                    }
                },
                "unique_images": ensure_string_keys(unique_images),
            }
            manifest_blob = msgpack.packb(manifest, default=encoder.encode, use_bin_type=True)

            # Serialize batch report if available
            batch_report_blob = None
            if hasattr(moxzk, 'batch_report_ctrl') and moxzk.batch_report_ctrl._latest_batch_report:
                batch_report_blob = msgpack.packb(
                    moxzk.batch_report_ctrl._latest_batch_report,
                    default=encoder.encode,
                    use_bin_type=True
                )

            with conn_lock:
                conn.execute(
                    "INSERT OR REPLACE INTO meta(key, value) VALUES(?, ?)",
                    ("project_format_version", "2"),
                )

                current_manifest_row = conn.execute(
                    "SELECT manifest_blob FROM project_manifest WHERE id = 1"
                ).fetchone()
                if not current_manifest_row or current_manifest_row[0] != manifest_blob:
                    conn.execute(
                        "INSERT OR REPLACE INTO project_manifest(id, manifest_blob) VALUES(1, ?)",
                        (sqlite3.Binary(manifest_blob),),
                    )

                existing_rows = {
                    row[0]: row[1]
                    for row in conn.execute("SELECT page_path, row_blob FROM page_state")
                }
                new_keys = set(page_rows.keys())
                old_keys = set(existing_rows.keys())
                for removed in old_keys - new_keys:
                    conn.execute("DELETE FROM page_state WHERE page_path = ?", (removed,))

                for page_path, row_blob in page_rows.items():
                    old_blob = existing_rows.get(page_path)
                    if old_blob != row_blob:
                        conn.execute(
                            "INSERT OR REPLACE INTO page_state(page_path, row_blob) VALUES(?, ?)",
                            (page_path, sqlite3.Binary(row_blob)),
                        )

                # Blobs are already streamed to the DB by add_blob_if_needed.

                for src_path, (size, mtime_ns, blob_hash) in fingerprint_updates.items():
                    conn.execute(
                        """
                        INSERT OR REPLACE INTO source_fingerprints(path, size, mtime_ns, hash)
                        VALUES(?, ?, ?, ?)
                        """,
                        (src_path, size, mtime_ns, blob_hash),
                    )

                # Save batch report if available
                if batch_report_blob is not None:
                    conn.execute(
                        "INSERT OR REPLACE INTO batch_report(id, report_blob) VALUES(1, ?)",
                        (sqlite3.Binary(batch_report_blob),),
                    )
                else:
                    # Clear batch report if none exists
                    conn.execute("DELETE FROM batch_report WHERE id = 1")

    finally:
        if use_temp_and_replace:
            conn.close()
    if use_temp_and_replace and temp_db_path is not None:
        os.replace(temp_db_path, file_name)


def _materialize_from_manifest_and_pages(
    moxzk: "Moxzk",
    project_file: str,
    manifest: dict,
    page_rows: dict[str, dict],
):
    if not hasattr(moxzk, "temp_dir"):
        moxzk.temp_dir = tempfile.mkdtemp()

    image_data = moxzk.image_data
    temp_dir = moxzk.temp_dir
    in_memory_history = moxzk.in_memory_history
    image_history = moxzk.image_history
    original_to_temp: dict[str, str] = {}

    os.makedirs(temp_dir, exist_ok=True)
    unique_images_dir = os.path.join(temp_dir, "unique_images")
    unique_patches_dir = os.path.join(temp_dir, "unique_patches")
    os.makedirs(unique_images_dir, exist_ok=True)
    os.makedirs(unique_patches_dir, exist_ok=True)

    unique_images = manifest.get("unique_images", {})

    img_id_to_usage: dict[int, list[tuple]] = {}
    for page_path, row in page_rows.items():
        img_data_ref = row.get("image_data_ref")
        if img_data_ref is not None:
            img_id_to_usage.setdefault(int(img_data_ref), []).append(("image_data", page_path))

        img_file_ref = row.get("image_file_ref")
        if img_file_ref is not None:
            img_id_to_usage.setdefault(int(img_file_ref), []).append(("image_files", page_path))

        for idx, img_id in enumerate(row.get("in_memory_history_refs", []) or []):
            img_id_to_usage.setdefault(int(img_id), []).append(("in_memory_history", page_path, idx))

        for idx, img_id in enumerate(row.get("image_history_refs", []) or []):
            img_id_to_usage.setdefault(int(img_id), []).append(("image_history", page_path, idx))

    for img_id_str, meta in unique_images.items():
        img_id = int(img_id_str)
        if img_id not in img_id_to_usage:
            continue

        if isinstance(meta, dict):
            blob_hash = str(meta.get("hash", ""))
            file_name_hint = str(meta.get("name", f"{img_id}.img"))
        else:
            blob_hash = str(meta)
            file_name_hint = f"{img_id}.img"

        # Preserve user-facing base names (no numeric prefix) while avoiding collisions
        # by isolating each materialized image into its own id-specific subdirectory.
        safe_name = os.path.basename(file_name_hint) or f"{img_id}.img"
        img_dir = os.path.join(unique_images_dir, str(img_id))
        os.makedirs(img_dir, exist_ok=True)
        img_disk_path = os.path.join(img_dir, safe_name)
        register_lazy_blob_path(project_file, img_disk_path, blob_hash)

        for usage in img_id_to_usage[img_id]:
            usage_type = usage[0]
            if usage_type == "image_data":
                file_path = usage[1]
                # Keep image_data lazy on project load; load_image() reads from
                # image_history/current path when needed.
                image_data[file_path] = None
            elif usage_type == "image_files":
                file_path = usage[1]
                original_to_temp[file_path] = img_disk_path
            elif usage_type == "in_memory_history":
                file_path, idx = usage[1], usage[2]
                in_memory_history.setdefault(file_path, [])
                history = in_memory_history[file_path]
                while len(history) <= idx:
                    history.append(None)
                # Keep history cache lazy (None placeholders). Undo/redo already
                # falls back to reading from image_history paths on demand.
                history[idx] = None
            elif usage_type == "image_history":
                file_path, idx = usage[1], usage[2]
                image_history.setdefault(file_path, [])
                history = image_history[file_path]
                while len(history) <= idx:
                    history.append(None)
                history[idx] = img_disk_path

    moxzk.curr_img_idx = manifest.get("current_image_index", 0)

    original_image_files = manifest.get("original_image_files", [])
    moxzk.image_files = [original_to_temp.get(file, file) for file in original_image_files]

    moxzk.image_states = {
        original_to_temp.get(page, page): (row.get("image_state", {}) or {})
        for page, row in page_rows.items()
    }

    current_history_index = manifest.get("current_history_index", {})
    moxzk.current_history_index = {
        original_to_temp.get(file, file): index for file, index in current_history_index.items()
    }

    displayed_images = manifest.get("displayed_images", [])
    moxzk.displayed_images = set(original_to_temp.get(i, i) for i in displayed_images)

    loaded_images = manifest.get("loaded_images", [])
    moxzk.loaded_images = [original_to_temp.get(file, file) for file in loaded_images]

    moxzk.image_data = {
        original_to_temp.get(file, file): img for file, img in image_data.items()
    }

    moxzk.in_memory_history = {
        original_to_temp.get(file, file): imgs for file, imgs in in_memory_history.items()
    }

    moxzk.image_history = {
        original_to_temp.get(file_path, file_path): history_list
        for file_path, history_list in image_history.items()
    }

    reconstructed: dict[str, list[dict]] = {}
    for page_path, row in page_rows.items():
        patch_list = row.get("patches") or []
        if not patch_list:
            continue

        new_list: list[dict] = []
        page_folder = os.path.join(unique_patches_dir, os.path.basename(page_path))
        os.makedirs(page_folder, exist_ok=True)
        for idx, patch in enumerate(patch_list):
            png_hash = patch.get("png_hash")
            if not png_hash:
                continue

            ext = ".png"
            if not str(ext).startswith("."):
                ext = f".{ext}"
            patch_disk_path = os.path.join(page_folder, f"{idx}_{png_hash[:12]}{ext}")
            register_lazy_blob_path(project_file, patch_disk_path, str(png_hash))

            new_list.append({"bbox": patch["bbox"], "png_path": patch_disk_path, "hash": patch["hash"]})

        if new_list:
            reconstructed[page_path] = new_list

    moxzk.image_patches = {
        original_to_temp.get(page, page): plist for page, plist in reconstructed.items()
    }

    moxzk._loaded_story_continuity = manifest.get("llm_story_continuity", {}) or {}
    workflow = manifest.get("workflow", {})
    moxzk.workflow_settings = workflow if isinstance(workflow, dict) else {}
    moxzk._loaded_project_glossary = manifest.get("project_glossary", "")
    moxzk._loaded_project_memory = manifest.get("project_memory", "")
    moxzk._loaded_auto_story_memory_enabled = bool(manifest.get("auto_story_memory_enabled", False))
    moxzk.auto_story_memory = manifest.get("auto_story_memory", "")
    moxzk.summarized_story_pages = {
        original_to_temp.get(path, path)
        for path in manifest.get("summarized_story_pages", [])
    }
    return manifest.get("llm_extra_context", "")


def _remap_batch_report_paths_for_loaded_project(
    batch_report: dict | None,
    manifest: dict,
    loaded_image_files: list[str],
) -> dict | None:
    if not batch_report:
        return batch_report

    original_image_files = manifest.get("original_image_files", []) or []
    if not original_image_files or not loaded_image_files:
        return batch_report

    path_map = {
        original_path: loaded_path
        for original_path, loaded_path in zip(original_image_files, loaded_image_files)
        if isinstance(original_path, str) and isinstance(loaded_path, str)
    }
    if not path_map:
        return batch_report

    remapped_report = dict(batch_report)
    remapped_entries = []
    for entry in batch_report.get("skipped_entries", []) or []:
        if not isinstance(entry, dict):
            remapped_entries.append(entry)
            continue
        image_path = entry.get("image_path")
        remapped_entry = dict(entry)
        if isinstance(image_path, str):
            remapped_entry["image_path"] = path_map.get(image_path, image_path)
        remapped_entries.append(remapped_entry)

    remapped_report["skipped_entries"] = remapped_entries
    return remapped_report


def _load_from_legacy_state_blob(
    moxzk: "Moxzk",
    file_name: str,
    conn: sqlite3.Connection,
    decoder: ProjectDecoder,
):
    row = conn.execute("SELECT state_blob FROM project_state WHERE id = 1").fetchone()
    if row is None or row[0] is None:
        raise ValueError("Invalid v2 project: missing project manifest/state")

    state = msgpack.unpackb(row[0], object_hook=decoder.decode, strict_map_key=True)

    page_rows: dict[str, dict] = {}
    image_states = state.get("image_states", {})
    image_patches = state.get("image_patches", {})
    for page_path in set(image_states.keys()) | set(image_patches.keys()):
        page_rows[page_path] = {
            "image_state": image_states.get(page_path, {}),
            "image_file_ref": state.get("image_files_references", {}).get(page_path),
            "image_data_ref": state.get("image_data_references", {}).get(page_path),
            "image_history_refs": state.get("image_history_references", {}).get(page_path, []),
            "in_memory_history_refs": state.get("in_memory_history_references", {}).get(page_path, []),
            "patches": image_patches.get(page_path, []),
        }

    manifest = {
        "current_image_index": state.get("current_image_index", 0),
        "original_image_files": state.get("original_image_files", []),
        "current_history_index": state.get("current_history_index", {}),
        "displayed_images": state.get("displayed_images", []),
        "loaded_images": state.get("loaded_images", []),
        "llm_extra_context": state.get("llm_extra_context", ""),
        "llm_story_continuity": state.get("llm_story_continuity", {}),
        "unique_images": state.get("unique_images", {}),
    }

    return _materialize_from_manifest_and_pages(moxzk, file_name, manifest, page_rows)


def load_state_from_proj_file_v2(moxzk: "Moxzk", file_name: str):
    decoder = ProjectDecoder()
    conn, conn_lock = _get_cached_connection(file_name)
    with conn_lock:
        manifest_row = conn.execute("SELECT manifest_blob FROM project_manifest WHERE id = 1").fetchone()
        if manifest_row is None or manifest_row[0] is None:
            return _load_from_legacy_state_blob(moxzk, file_name, conn, decoder)

        manifest = msgpack.unpackb(manifest_row[0], object_hook=decoder.decode, strict_map_key=True)
        page_rows = {
            row[0]: msgpack.unpackb(row[1], object_hook=decoder.decode, strict_map_key=True)
            for row in conn.execute("SELECT page_path, row_blob FROM page_state")
        }

        # Load batch report if available
        batch_report_row = conn.execute("SELECT report_blob FROM batch_report WHERE id = 1").fetchone()
        batch_report = None
        if batch_report_row and batch_report_row[0]:
            batch_report = msgpack.unpackb(batch_report_row[0], object_hook=decoder.decode, strict_map_key=True)

        saved_ctx = _materialize_from_manifest_and_pages(moxzk, file_name, manifest, page_rows)

        if hasattr(moxzk, 'batch_report_ctrl'):
            moxzk.batch_report_ctrl.restore_latest_batch_report(None)
        if batch_report is not None:
            batch_report = _remap_batch_report_paths_for_loaded_project(
                batch_report,
                manifest,
                moxzk.image_files,
            )
            if hasattr(moxzk, 'batch_report_ctrl'):
                moxzk.batch_report_ctrl.restore_latest_batch_report(batch_report)

        return saved_ctx
