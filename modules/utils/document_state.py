"""Serialize short background publications against the UI's save snapshot."""
from threading import RLock

# Never hold this during inference, file I/O or network requests.
PROJECT_STATE_LOCK = RLock()
