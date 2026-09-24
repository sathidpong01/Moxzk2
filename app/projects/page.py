from __future__ import annotations

import uuid
from dataclasses import dataclass, field
from typing import Any, Iterator, Mapping, MutableMapping
import numpy as np

from modules.utils.textblock import TextBlock

PageId = str


@dataclass
class InpaintPatch:
    """Represents a raster patch replacing/inpainting an area of a page."""
    bbox: tuple[int, int, int, int]  # (x1, y1, x2, y2)
    png_path: str = ""
    hash: str = ""
    png_hash: str = ""
    image_data: np.ndarray | None = None

    def to_dict(self) -> dict[str, Any]:
        return {
            "bbox": self.bbox,
            "png_path": self.png_path,
            "hash": self.hash,
            "png_hash": self.png_hash,
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> InpaintPatch:
        return cls(
            bbox=tuple(data.get("bbox", (0, 0, 0, 0))),
            png_path=data.get("png_path", ""),
            hash=data.get("hash", ""),
            png_hash=data.get("png_hash", ""),
        )


@dataclass
class PageState(MutableMapping[str, Any]):
    """
    Domain state of an individual comic/manga page.

    Provides full MutableMapping compatibility so legacy controllers expecting
    a dictionary (e.g. state['blk_list'], state.get('target_lang')) work seamlessly.
    """
    page_id: PageId = field(default_factory=lambda: str(uuid.uuid4()))
    file_path: str = ""
    blk_list: list[TextBlock] = field(default_factory=list)
    brush_strokes: list = field(default_factory=list)
    patches: list[dict[str, Any]] = field(default_factory=list)
    source_lang: str = ""
    target_lang: str = ""
    viewer_state: dict[str, Any] = field(default_factory=dict)
    skip: bool = False
    export_group_name: str = ""
    extra_fields: dict[str, Any] = field(default_factory=dict)

    # Dictionary emulation for backwards compatibility
    def __getitem__(self, key: str) -> Any:
        if hasattr(self, key):
            return getattr(self, key)
        if key in self.extra_fields:
            return self.extra_fields[key]
        raise KeyError(key)

    def __setitem__(self, key: str, value: Any) -> None:
        if hasattr(self, key):
            setattr(self, key, value)
        else:
            self.extra_fields[key] = value

    def __delitem__(self, key: str) -> None:
        if key in self.extra_fields:
            del self.extra_fields[key]
        elif hasattr(self, key):
            raise KeyError(f"Cannot delete core PageState attribute {key}")
        else:
            raise KeyError(key)

    def __iter__(self) -> Iterator[str]:
        keys = [
            "page_id", "file_path", "blk_list", "brush_strokes", "patches",
            "source_lang", "target_lang", "viewer_state", "skip", "export_group_name"
        ]
        keys.extend(self.extra_fields.keys())
        return iter(dict.fromkeys(keys))

    def __len__(self) -> int:
        return 10 + len(self.extra_fields)

    def get(self, key: str, default: Any = None) -> Any:
        try:
            return self[key]
        except KeyError:
            return default

    def to_dict(self) -> dict[str, Any]:
        """Convert to standard image_state dictionary for serialization."""
        d = {
            "file_path": self.file_path,
            "viewer_state": self.viewer_state,
            "source_lang": self.source_lang,
            "target_lang": self.target_lang,
            "brush_strokes": self.brush_strokes,
            "blk_list": self.blk_list,
            "skip": self.skip,
            "export_group_name": self.export_group_name,
            "page_id": self.page_id,
        }
        d.update(self.extra_fields)
        return d

    @classmethod
    def from_dict(cls, file_path: str, data: Mapping[str, Any]) -> PageState:
        """Construct PageState from dictionary."""
        d = dict(data)
        page_id = str(d.pop("page_id", "") or uuid.uuid4())
        fpath = file_path or d.pop("file_path", "")
        viewer_state = d.pop("viewer_state", {})

        source_lang = d.pop("source_lang", "")
        target_lang = d.pop("target_lang", "")
        brush_strokes = d.pop("brush_strokes", [])
        blk_list = d.pop("blk_list", [])
        skip = d.pop("skip", False)
        export_group_name = d.pop("export_group_name", "")
        patches = d.pop("patches", [])
        return cls(
            page_id=page_id,
            file_path=fpath,
            blk_list=blk_list if isinstance(blk_list, list) else [],
            brush_strokes=brush_strokes if isinstance(brush_strokes, list) else [],
            patches=patches if isinstance(patches, list) else [],
            source_lang=source_lang,
            target_lang=target_lang,
            viewer_state=viewer_state if isinstance(viewer_state, dict) else {},
            skip=bool(skip),
            export_group_name=export_group_name,
            extra_fields=d,
        )
