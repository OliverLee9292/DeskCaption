"""Who may connect: one random token per invite, and the invite codes that carry them to the app."""

import base64
import contextlib
import datetime
import hashlib
import json
import logging
import re
import secrets
from collections.abc import Iterator
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from .config import Config, ConfigError
from .files import OnlyOne, patiently, write_text
from .messages import tr

log = logging.getLogger("deskcaption")

PREFIX = "DESKCAPTION1-"
SHARED = "shared token"  # the name of config.json's token in lists and logs
_START, _SUM = re.compile(PREFIX + r"(?=([A-Za-z0-9_\-]+))"), re.compile("-([0-9a-f]{8})")


# ---------------- invite codes: the format is a contract with the app (InviteCode.cs) ----------------


def encode(config: Config, token: str, fingerprint: str) -> str:
    fields: dict[str, Any] = {"h": config.host_ip, "p": config.port, "t": token, "c": fingerprint}
    if config.server_name:
        fields["n"] = config.server_name
    body = base64.urlsafe_b64encode(json.dumps(fields, ensure_ascii=False, separators=(",", ":")).encode()).decode().rstrip("=")
    return f"{PREFIX}{body}-{_checksum(body)}"


def decode(text: str) -> dict[str, Any] | None:
    """Finds a code anywhere in the text. None when there is none or it is damaged."""
    # without the spaces the next word of the message sticks to the code, so the checksum has to tell where it ends
    for start in _START.finditer(re.sub(r"[\s\u200b\ufeff]", "", text)):
        for check in _SUM.finditer(start[1]):
            body = start[1][: check.start()]
            if _checksum(body) == check[1]:
                try:
                    fields = json.loads(base64.urlsafe_b64decode(body + "=" * (-len(body) % 4)))
                except ValueError:
                    return None
                return fields if isinstance(fields, dict) else None
    return None


def _checksum(body: str) -> str:
    return hashlib.sha256(body.encode()).hexdigest()[:8]


# ---------------- tokens ----------------


@dataclass(frozen=True)
class Invite:
    name: str
    created: str
    seen: str = ""


class Invites:
    """Only the hash of a token is stored. The commands write invites.json and the running server only reads it; the server
    writes last_seen.json. So the two never overwrite each other's file."""

    def __init__(self, folder: Path, shared_token: str = "") -> None:
        self.file, self.seen_file = folder / "invites.json", folder / "last_seen.json"
        self.shared = {_hash(shared_token): Invite(SHARED, "")} if shared_token else {}
        self._stamp: tuple[int, int] | None = None
        self._invites: dict[str, Invite] = {}
        self._seen: dict[str, str] = {}
        patiently(self.reload)

    def reload(self) -> None:
        """Reads the file again if a command changed it."""
        try:
            stat = self.file.stat()
        except FileNotFoundError:
            self._stamp, self._invites = None, {}
            return
        stamp = (stat.st_mtime_ns, stat.st_size)
        if stamp == self._stamp:
            return
        try:
            entries = json.loads(self.file.read_text(encoding="utf-8"))["invites"]
            self._invites = {e["sha256"]: Invite(e["name"], e["created"]) for e in entries}
        except (ValueError, KeyError, TypeError) as e:
            raise ConfigError(tr("{} is damaged ({!r}); restore it, or delete it and invite everyone again", self.file, e)) from None
        self._stamp = stamp

    def check(self, token: str) -> str | None:
        """The key of the invite this token belongs to, or None. The key says which invite, but not the token."""
        key = _hash(token)
        return key if self.allows(key) else None

    def allows(self, key: str) -> bool:
        return key in self._invites or key in self.shared

    def name(self, key: str) -> str:
        return (self._invites.get(key) or self.shared.get(key) or Invite("?", "")).name

    def seen(self, key: str) -> None:
        self._seen = {k: v for k, v in {**self._read_seen(), key: _now()}.items() if self.allows(k)}
        try:
            self.seen_file.parent.mkdir(parents=True, exist_ok=True)
            write_text(self.seen_file, json.dumps(self._seen, indent=1), patient=False)  # captions of all PCs would wait
        except OSError as e:  # a list for the administrator; captions do not depend on it
            log.warning("could not write %s: %s", self.seen_file.name, e)

    def list(self) -> list[Invite]:
        seen = self._read_seen()
        return [Invite(i.name, i.created, seen.get(key, "")) for key, i in {**self.shared, **self._invites}.items()]

    def create(self, name: str = "") -> tuple[str, str]:
        """A new invite. Returns its name and its token, which cannot be read again later."""
        with self._changing():
            names = {i.name for i in self._invites.values()} | {SHARED}
            name = " ".join(name.split()) or next(n for n in (f"invite {i}" for i in range(1, len(names) + 2)) if n not in names)
            if name in names:
                raise ConfigError(tr('there already is an invite named "{}"; choose another name or revoke it first', name))
            token = secrets.token_urlsafe(32)
            self._write({**self._invites, _hash(token): Invite(name, _now())})
            return name, token

    def revoke(self, name: str) -> bool:
        with self._changing():
            kept = {key: i for key, i in self._invites.items() if i.name != name}
            if len(kept) == len(self._invites):
                return False
            self._write(kept)
            return True

    @contextlib.contextmanager
    def _changing(self) -> Iterator[None]:
        """Two commands at once must not overwrite each other's change: one after the other, each with the newest list."""
        with OnlyOne(self.file.with_suffix(".lock"), tr("another command is changing the invites; try again"), wait=20):
            self._stamp = None
            patiently(self.reload)
            yield

    def _write(self, invites: dict[str, Invite]) -> None:
        entries = [{"name": i.name, "sha256": key, "created": i.created} for key, i in invites.items()]
        write_text(self.file, json.dumps({"invites": entries}, indent=1, ensure_ascii=False))
        self._invites = invites

    def _read_seen(self) -> dict[str, str]:
        if not self._seen:
            try:
                read = json.loads(self.seen_file.read_text(encoding="utf-8"))
                self._seen = read if isinstance(read, dict) else {}
            except (OSError, ValueError):
                self._seen = {}
        return self._seen


def _hash(token: str) -> str:
    return hashlib.sha256(token.encode("utf-8", "surrogatepass")).hexdigest()


def _now() -> str:
    return datetime.datetime.now(datetime.UTC).strftime("%Y-%m-%d %H:%M UTC")
