"""Serialize short background publications against the UI's save snapshot."""
from threading import RLock
from dataclasses import dataclass
from uuid import uuid4
import hashlib

# Never hold this during inference, file I/O or network requests.
PROJECT_STATE_LOCK = RLock()


@dataclass(frozen=True)
class PageTarget:
    generation: int
    path: str
    lifetime: str
    content: bytes | None = None


def _page_content(main, path):
    import msgpack
    from app.projects.parsers import ProjectEncoder

    state = dict(main.image_states.get(path, {}))
    viewer = dict(state.get('viewer_state', {}))
    # Zoom and pan do not change the inputs of page processing.
    for key in ('transform', 'center', 'scene_rect'):
        viewer.pop(key, None)
    state['viewer_state'] = viewer
    paths = main.image_files
    index = getattr(main, 'curr_img_idx', -1)
    if 0 <= index < len(paths) and paths[index] == path:
        state['blk_list'] = getattr(main, 'blk_list', state.get('blk_list', []))
    payload = {
        'state': state,
        'undo_revision': getattr(main, '_page_undo_revisions', {}).get(path, 0),
        'history': getattr(main, 'image_history', {}).get(path, []),
        'history_index': getattr(main, 'current_history_index', {}).get(path, 0),
        'patches': [(patch.get('bbox'), patch.get('hash'), patch.get('png_path'), id(patch))
                    for patch in getattr(main, 'image_patches', {}).get(path, [])],
    }
    return hashlib.sha256(msgpack.packb(payload, default=ProjectEncoder().encode, use_bin_type=True)).digest()


def capture_page_target(main, path, *, content=False):
    with PROJECT_STATE_LOCK:
        if path not in main.image_files:
            return None
        if not hasattr(main, '_page_lifetimes'):
            main._page_lifetimes = {}
        lifetime = main._page_lifetimes.setdefault(path, str(uuid4()))
        return PageTarget(getattr(main, '_project_generation', 0), path, lifetime,
                          _page_content(main, path) if content else None)


def page_target_is_current(main, target):
    with PROJECT_STATE_LOCK:
        return bool(target is not None
                    and target.generation == getattr(main, '_project_generation', 0)
                    and target.path in main.image_files
                    and getattr(main, '_page_lifetimes', {}).get(target.path) == target.lifetime
                    and (target.content is None or _page_content(main, target.path) == target.content))
