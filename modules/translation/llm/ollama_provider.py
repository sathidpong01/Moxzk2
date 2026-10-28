"""Thin boundary around the official Ollama Python client."""

from __future__ import annotations

from dataclasses import dataclass
import asyncio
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


class OllamaCancelled(OllamaProviderError, InterruptedError):
    """The operation ended before its response could be applied."""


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

    @property
    def is_cloud(self) -> bool:
        return self.mode == "cloud" or self.model.lower().endswith("-cloud")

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


def create_client(config: OllamaConfig, *, response_hook=None):
    try:
        from ollama import Client
    except ImportError as exc:
        raise OllamaProviderError(
            "Ollama support is not installed. Install project requirements and try again."
        ) from exc

    headers = {"Authorization": f"Bearer {config.api_key}"} if config.api_key else None
    kwargs = {"event_hooks": {"response": [response_hook]}} if response_hook else {}
    return Client(host=config.host, headers=headers, timeout=config.timeout, **kwargs)


class OllamaRequest:
    """Own one inference connection so cancellation cannot close another caller's client."""

    def __init__(self, config: OllamaConfig, client):
        self.config = config
        self.client = client
        self._lock = threading.Lock()
        self._cancelled = False
        self._loop = None
        self._task = None
        self.usage = {}

    def cancel(self):
        with self._lock:
            if self._cancelled:
                return
            self._cancelled = True
            if self._loop is not None and self._task is not None:
                self._loop.call_soon_threadsafe(self._task.cancel)

    def chat(self, **kwargs):
        from ollama import Client

        if not isinstance(self.client, Client):
            # Injected clients remain useful for offline contract tests.
            return self.client.chat(**kwargs)
        try:
            return asyncio.run(self._chat(**kwargs))
        except asyncio.CancelledError as exc:
            raise OllamaCancelled("Ollama request cancelled.") from exc

    async def _chat(self, **kwargs):
        from ollama import AsyncClient

        with self._lock:
            if self._cancelled:
                raise OllamaCancelled("Ollama request cancelled.")
            self._loop = asyncio.get_running_loop()
            self._task = asyncio.current_task()
        try:
            headers = {"Authorization": f"Bearer {self.config.api_key}"} if self.config.api_key else None
            async def capture_usage(response):
                await response.aread()
                if response.is_success:
                    raw = response.json()
                    self.usage = {key: raw.get(key) for key in (
                        "prompt_eval_count", "prompt_eval_cached_count", "eval_count",
                        "total_duration", "load_duration", "prompt_eval_duration", "eval_duration",
                    )}

            async with AsyncClient(host=self.config.host, headers=headers, timeout=self.config.timeout,
                                   event_hooks={"response": [capture_usage]}) as client:
                return await client.chat(**kwargs)
        finally:
            with self._lock:
                self._loop = self._task = None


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
        def request():
            raw = {}

            def capture_metadata(response):
                response.read()
                if response.is_success:
                    raw.update(response.json())

            client = create_client(config, response_hook=capture_metadata)
            try:
                response = client.show(selected)
                # SDK 0.6.2's ShowResponse discards newer thinking metadata.
                return raw or response
            finally:
                close = getattr(client, "close", None)
                if close:
                    close()

        response = _request_with_local_start(config, request)
        info = _value(response, "model_info", _value(response, "modelinfo", {})) or {}
        context_lengths = [value for key, value in info.items()
                           if key.endswith(".context_length") and type(value) is int and value > 0]
        return {
            "capabilities": list(_value(response, "capabilities", []) or []),
            "details": _value(response, "details", {}) or {},
            "model_info": info,
            "thinking": _value(response, "thinking", None),
            "context_length": _value(response, "context_length", None) or (max(context_lengths) if context_lengths else None),
        }
    except OllamaProviderError:
        raise
    except Exception as exc:
        raise map_error(exc) from exc


def map_error(exc: Exception) -> OllamaProviderError:
    if isinstance(exc, OllamaProviderError):
        return exc
    status = getattr(exc, "status_code", None)
    if status in (401, 403):
        return OllamaProviderError("Ollama authentication failed. Sign in locally or check the API key.")
    if status == 429:
        return OllamaProviderError("Ollama usage limit reached. Check your account quota and try again later.")
    if status == 502:
        return OllamaProviderError("Ollama cloud model is temporarily unavailable. Try again later.")
    if status == 404:
        return OllamaProviderError("The selected Ollama model was not found.")
    name = type(exc).__name__.lower()
    if "connect" in name:
        return OllamaProviderError("Cannot connect to Ollama. Check that the service and host are available.")
    if "timeout" in name:
        return OllamaProviderError("Ollama took too long to respond.")
    return OllamaProviderError(f"Ollama request failed ({type(exc).__name__}).")
