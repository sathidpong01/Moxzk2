"""Thin boundary around the official Ollama Python client."""

from __future__ import annotations

from dataclasses import dataclass
import os
from pathlib import Path
import shutil
import subprocess
import sys
import threading
import time
from typing import Any, Literal


class OllamaProviderError(RuntimeError):
    """A sanitized, user-facing Ollama error."""


_local_start_lock = threading.Lock()
_LOCAL_START_TIMEOUT = 10.0


@dataclass(frozen=True)
class OllamaConfig:
    mode: Literal["local", "cloud", "remote"] = "local"
    host: str = "http://localhost:11434"
    model: str = ""
    api_key: str | None = None
    timeout: float = 300.0
    temperature: float = 0.2
    num_ctx: int = 8192
    num_predict: int = 5000
    keep_alive: str = "5m"

    @classmethod
    def from_mapping(cls, values: dict[str, Any]) -> "OllamaConfig":
        mode = str(values.get("mode") or "local").lower()
        if mode not in {"local", "cloud", "remote"}:
            mode = "local"
        if mode == "local":
            host = "http://localhost:11434"
        elif mode == "cloud":
            host = "https://ollama.com"
        else:
            host = normalize_host(str(values.get("host") or "http://localhost:11434"))
        api_key = None
        if mode != "local":
            api_key = str(values.get("api_key") or os.getenv("OLLAMA_API_KEY") or "").strip() or None
        return cls(
            mode=mode,
            host=host,
            model=str(values.get("model") or "").strip(),
            api_key=api_key,
            timeout=float(values.get("timeout") or 300),
            temperature=float(values.get("temperature") if values.get("temperature") is not None else 0.2),
            num_ctx=int(values.get("num_ctx") or 8192),
            num_predict=int(values.get("num_predict") or 5000),
            keep_alive=str(values.get("keep_alive") or "5m"),
        )


def normalize_host(host: str) -> str:
    host = host.strip().rstrip("/")
    for suffix in ("/api", "/v1"):
        if host.lower().endswith(suffix):
            host = host[: -len(suffix)]
    if not host.startswith(("http://", "https://")):
        raise OllamaProviderError("Ollama host must start with http:// or https://")
    return host


def create_client(config: OllamaConfig):
    try:
        from ollama import Client
    except ImportError as exc:
        raise OllamaProviderError(
            "Ollama support is not installed. Install project requirements and try again."
        ) from exc

    headers = {"Authorization": f"Bearer {config.api_key}"} if config.api_key else None
    return Client(host=config.host, headers=headers, timeout=config.timeout)


def _value(item: Any, name: str, default: Any = None) -> Any:
    if isinstance(item, dict):
        return item.get(name, default)
    return getattr(item, name, default)


def _is_connection_error(exc: Exception) -> bool:
    return isinstance(exc, ConnectionError) or "connect" in type(exc).__name__.lower()


def start_local_ollama(config: OllamaConfig) -> None:
    """Start the local Ollama API without opening a terminal window."""
    executable = shutil.which("ollama")
    if not executable and sys.platform == "win32":
        installed = Path(os.environ.get("LOCALAPPDATA", "")) / "Programs" / "Ollama" / "ollama.exe"
        if installed.is_file():
            executable = str(installed)
    if not executable:
        raise OllamaProviderError("Ollama is not installed. Install Ollama to use a local model.")

    env = os.environ.copy()
    env["OLLAMA_HOST"] = "127.0.0.1:11434"
    options = {"creationflags": subprocess.CREATE_NO_WINDOW} if sys.platform == "win32" else {"start_new_session": True}
    try:
        subprocess.Popen(
            [executable, "serve"],
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            env=env,
            **options,
        )
    except OSError as exc:
        raise OllamaProviderError("Could not start Ollama automatically. Check the local installation.") from exc


def _request_with_local_start(config: OllamaConfig, operation):
    try:
        return operation()
    except Exception as exc:
        if config.mode != "local" or not _is_connection_error(exc):
            raise

    # A settings refresh and a translation can arrive together. Give another
    # caller's startup a chance before launching a second server.
    with _local_start_lock:
        try:
            return operation()
        except Exception as exc:
            if not _is_connection_error(exc):
                raise
        start_local_ollama(config)
        deadline = time.monotonic() + _LOCAL_START_TIMEOUT
        while True:
            try:
                return operation()
            except Exception as exc:
                if not _is_connection_error(exc):
                    raise
                if time.monotonic() >= deadline:
                    raise OllamaProviderError(
                        "Ollama was started but is not responding. Check the local Ollama installation."
                    ) from exc
                time.sleep(0.25)


def list_models(config: OllamaConfig) -> list[dict[str, Any]]:
    try:
        response = _request_with_local_start(config, lambda: create_client(config).list())
        models = _value(response, "models", []) or []
        return [
            {
                "name": _value(model, "model", _value(model, "name", "")),
                "size": _value(model, "size", 0),
                "details": _value(model, "details", {}) or {},
            }
            for model in models
            if _value(model, "model", _value(model, "name", ""))
        ]
    except OllamaProviderError:
        raise
    except Exception as exc:
        raise map_error(exc) from exc


def show_model(config: OllamaConfig, model: str | None = None) -> dict[str, Any]:
    selected = model or config.model
    if not selected:
        raise OllamaProviderError("Select an Ollama model first.")
    try:
        response = _request_with_local_start(config, lambda: create_client(config).show(selected))
        return {
            "capabilities": list(_value(response, "capabilities", []) or []),
            "details": _value(response, "details", {}) or {},
            "model_info": _value(response, "model_info", {}) or {},
        }
    except OllamaProviderError:
        raise
    except Exception as exc:
        raise map_error(exc) from exc


def map_error(exc: Exception) -> OllamaProviderError:
    status = getattr(exc, "status_code", None)
    if status in (401, 403):
        return OllamaProviderError("Ollama authentication failed. Sign in locally or check the API key.")
    if status == 404:
        return OllamaProviderError("The selected Ollama model was not found.")
    name = type(exc).__name__.lower()
    if "connect" in name:
        return OllamaProviderError("Cannot connect to Ollama. Check that the service and host are available.")
    if "timeout" in name:
        return OllamaProviderError("Ollama took too long to respond.")
    return OllamaProviderError(f"Ollama request failed ({type(exc).__name__}).")
