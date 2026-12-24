"""The settings file (server/config.json) and the folders around it."""

import ipaddress
import json
import os
import re
from dataclasses import dataclass, field, fields
from pathlib import Path
from typing import Any

from .files import write_text
from .languages import LANGUAGES, Language
from .messages import tr


class ConfigError(Exception):
    """Something in the settings has to be fixed by the administrator. The text says what."""


@dataclass
class Config:
    path: Path
    host_ip: str = ""  # address the apps connect to; an IP address or a name
    bind: str = "0.0.0.0"  # noqa: S104  (the server is there for other PCs; the firewall decides who reaches it)
    port: int = 18443
    token: str = ""  # one that several apps share, as before there were invites; "" = invites only
    server_name: str = ""  # shown by the app next to the connection
    max_sessions: int = 8
    target_language_code: str = "ko"
    target_language: str | None = None  # name and style for the translator; None = from the language list
    translation_style: str | None = None
    whisper_model: str = "models/whisper-large-v3-turbo"  # a folder, or a faster-whisper model name
    speech_device: str = "cuda"  # "cuda" or "cpu"
    speech_compute: str = ""  # CTranslate2 number format; "" = float16 on the graphics card, int8 on the processor
    llama_server: str = "runtime/llama/llama-server.exe"
    llama_dll_dir: str = ""  # folder with the CUDA DLLs if they are not next to llama-server
    llm_model: str = "models/gemma-4-E4B-it-Q4_K_M.gguf"
    llm_device: str = ""  # "none" = processor, "CUDA0" = that card, "" = llama.cpp decides
    llm_port: int = 0  # 0 = a free port on every start
    llm_parallel: int = 6
    pause_sec: float = 0.6
    max_utt_sec: float = 12.0
    interim_sec: float = 1.0
    merge_window_sec: float = 4.0
    idle_unload_sec: float = 600  # 0 = the models stay on the graphics card
    log_dir: str = ""  # "" = logs next to this file
    raw: dict[str, Any] = field(default_factory=dict, repr=False)  # the file as it was read; unknown settings survive a save

    @property
    def folder(self) -> Path:
        """Certificate, invites, logs and the published app are in the folder of the settings file."""
        return self.path.parent

    @property
    def root(self) -> Path:
        """Relative paths in the settings start here: the repository when the file is server/config.json."""
        return self.folder.parent if self.folder.name == "server" else self.folder

    @property
    def service_file(self) -> str:
        """In the download there are files to double-click; a copy of the source code has only the scripts."""
        return "install-service.cmd" if (self.root / "install-service.cmd").is_file() else r"scripts\install_service.ps1"

    @property
    def address(self) -> str:
        return f"[{self.host_ip}]:{self.port}" if ":" in self.host_ip else f"{self.host_ip}:{self.port}"

    @property
    def certificate(self) -> Path:
        return self.folder / "certs" / "server.crt"

    @property
    def key(self) -> Path:
        return self.folder / "certs" / "server.key"

    @property
    def data(self) -> Path:
        return self.folder / "data"

    @property
    def lock(self) -> Path:
        """Held by the running server."""
        return self.data / "server.lock"

    @property
    def release(self) -> Path:
        return self.folder / "app_release"

    @property
    def logs(self) -> Path:
        return self.resolve(self.log_dir) if self.log_dir else self.folder / "logs"

    @property
    def language(self) -> Language:
        known = LANGUAGES.get(self.target_language_code)
        name = self.target_language or (known.name if known else "")
        style = self.translation_style if self.translation_style is not None else (known.style if known else "")
        return Language(self.target_language_code, name, style)

    @property
    def speech_model(self) -> str:
        """The folder when there is one, else the name for faster-whisper to download (as 1.x did)."""
        folder = self.resolve(self.whisper_model)
        return str(folder) if folder.exists() or "/" in self.whisper_model or "\\" in self.whisper_model else self.whisper_model

    def resolve(self, path: str) -> Path:
        return Path(path) if Path(path).is_absolute() else self.root / path

    def save(self, **changes: Any) -> "Config":
        """Writes the file with these settings changed (None removes one) and everything else kept."""
        raw = {k: v for k, v in {**self.raw, **changes}.items() if v is not None}
        config = _parse(self.path, raw)
        self.path.parent.mkdir(parents=True, exist_ok=True)
        write_text(self.path, json.dumps(raw, indent=1, ensure_ascii=False) + "\n")
        return config


def default_path() -> Path:
    if chosen := os.environ.get("DESKCAPTION_CONFIG"):
        return Path(chosen).resolve()
    server = Path(__file__).resolve().parent.parent
    if (server / "pyproject.toml").exists():
        return server / "config.json"
    raise ConfigError(tr("this copy does not run from the repository folder: name the settings file with --config or DESKCAPTION_CONFIG"))


def load(path: Path) -> Config:
    try:
        raw = json.loads(path.read_text(encoding="utf-8-sig"))  # Notepad may have added a byte order mark
    except FileNotFoundError:
        raise ConfigError(tr("{} does not exist; run: deskcaption-server setup", path)) from None
    except (OSError, ValueError) as e:
        raise ConfigError(tr("{} cannot be read: {}", path, e)) from None
    if not isinstance(raw, dict):
        raise ConfigError(tr("{} must hold one JSON object", path))
    return _parse(path, raw)


def is_address(host: str) -> bool:
    try:
        ipaddress.ip_address(host)
        return True
    except ValueError:
        return (
            len(host) < 254
            and not re.fullmatch(r"[\d.]*", host)
            and all(re.fullmatch(r"(?!-)[A-Za-z0-9-]{1,63}(?<!-)", part) for part in host.split("."))
        )


def _parse(path: Path, raw: dict[str, Any]) -> Config:
    values: dict[str, Any] = {}
    for f in fields(Config):
        if f.name in ("path", "raw") or f.name not in raw:
            continue
        value = raw[f.name]
        kind: Any = type(f.default) if f.default is not None else str
        if kind is str:
            right = isinstance(value, str)
        else:
            right = isinstance(value, (int, float)) and not isinstance(value, bool) and kind(value) == value
        if not right:
            text = "{}: {} must be a text, not {!r}" if kind is str else "{}: {} must be a number, not {!r}"
            raise ConfigError(tr(text, path, f.name, value))
        values[f.name] = kind(value)
    config = Config(path=path, raw=raw, **values)
    checks = [
        (not config.host_ip or is_address(config.host_ip), tr("host_ip must be an address such as 192.168.0.10")),
        (0 < config.port < 65536 and 0 <= config.llm_port < 65536, tr("port and llm_port must be port numbers")),
        (bool(config.language.name), tr("target_language_code is not in the language list; add target_language with its English name")),
        (config.speech_device in ("cuda", "cpu"), tr("speech_device must be cuda or cpu")),
        (config.max_sessions > 0 and config.llm_parallel > 0, tr("max_sessions and llm_parallel must be at least 1")),
        (0.1 <= config.pause_sec <= 5 and 2 <= config.max_utt_sec <= 28, tr("pause_sec must be 0.1 to 5, max_utt_sec 2 to 28")),
        (config.interim_sec >= 0 and config.merge_window_sec >= 0 and config.idle_unload_sec >= 0, tr("times must not be negative")),
    ]
    for ok, problem in checks:
        if not ok:
            raise ConfigError(f"{path}: {problem}")
    return config
