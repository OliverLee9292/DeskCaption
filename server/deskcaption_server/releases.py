"""The Windows app on the server: publishing a build for updates, and folders to hand out."""

import contextlib
import hashlib
import json
import re
import struct
from dataclasses import dataclass
from pathlib import Path

from . import certificates
from .config import Config, ConfigError
from .files import write, write_text
from .invites import Invites, encode
from .messages import tr

EXE, INVITE = "DeskCaption.exe", "DeskCaption.invite"
_CODE = re.compile(rb"DESKCAPTION1-[A-Za-z0-9_\-]+-[0-9a-f]{8}")
_APPENDED = re.compile(rb"\n" + _CODE.pattern + rb"\n$")


@dataclass(frozen=True)
class Release:
    version: str
    sha256: str
    exe: Path


def published(config: Config) -> Release | None:
    try:
        entry = json.loads((config.release / "version.json").read_text(encoding="utf-8-sig"))
        return Release(entry["version"], entry["sha256"], config.release / Path(entry.get("file", EXE)).name)  # 1.x wrote no "file"
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        return None


def publish(config: Config, exe: Path, version: str = "", with_invite: bool = True) -> str:
    """Puts a build where the apps look for updates. Apps of version 1.x have the server's address compiled in and lose it when
    they update, so the published file carries the connection in one line at its end; the 2.0 app looks for it there."""
    data = _read_exe(exe)
    version = version or file_version(data)
    if not re.fullmatch(r"\d+(\.\d+){1,3}", version):
        raise ConfigError(tr("{} does not say its version; give it with --version 2.0.0", exe))
    notes = []
    if with_invite and config.token:
        code = encode(config, config.token, certificates.fingerprint(config.certificate)).encode()
        if _CODE.findall(data) != [code]:  # it is there when a published file was signed and is published again
            data = _without_invite(data, exe) + b"\n" + code + b"\n"
            if _is_signed(data):
                notes.append(tr("The added line makes the signature of this file invalid. Sign the published file, then publish it again"))
    else:
        data = _without_invite(data, exe)
    before = published(config)
    sha256 = hashlib.sha256(data).hexdigest().upper()
    # every build has its own file name: a file that somebody is downloading cannot be replaced on Windows
    target = config.release / f"DeskCaption-{sha256[:16].lower()}.exe"
    config.release.mkdir(parents=True, exist_ok=True)
    if not target.exists() or target.read_bytes() != data:
        write(target, data)
    write_text(config.release / "version.json", json.dumps({"version": version, "sha256": sha256, "file": target.name}))
    for old in config.release.glob("DeskCaption*.exe"):
        if old != target:
            with contextlib.suppress(OSError):  # still being downloaded; the next time
                old.unlink()
    if before and numbers(version) <= numbers(before.version) and before.sha256 != sha256:
        notes.append(tr("This is not newer than {0}, so apps that have {0} will not offer it. Versions must rise", before.version))
    return "\n".join(
        [tr("published version {}; older apps offer it to their users when they start", version), tr("file: {}", target), *notes]
    )


def make_client(config: Config, folder: Path, exe: Path | None = None, name: str = "") -> str:
    """A folder for new users: the app and an invite of its own, which can be revoked without touching the others."""
    release = published(config)
    source = exe or (release.exe if release else None)
    if not source or not source.is_file():
        raise ConfigError(tr("{} does not exist; publish an app first, or name one with --exe", source or tr("the app")))
    if (folder / INVITE).exists():
        raise ConfigError(tr("{} already holds an invite; choose another folder", folder))
    data = _without_invite(_read_exe(source), source)
    folder.mkdir(parents=True, exist_ok=True)
    write(folder / EXE, data)
    invite, code = new_invite(config, name or folder.resolve().name)  # last: an invite that nobody has must not stay in the list
    try:
        (folder / INVITE).write_text(code + "\n", encoding="ascii")
    except OSError:
        Invites(config.data).revoke(invite)
        raise
    return tr('{} is ready. Everyone who gets it can use the server, as the invite "{}".', folder, invite)


def _without_invite(data: bytes, exe: Path) -> bytes:
    """The shared token must not go where the administrator does not expect it. It cannot be cut out from under a signature."""
    data = _APPENDED.sub(b"", data)
    if _CODE.search(data):
        raise ConfigError(
            tr(
                "{} contains an invite code that cannot be removed, because the file was signed after it was added. Use the "
                "original build (make-client: --exe FILE)",
                exe,
            )
        )
    return data


def numbers(version: str) -> tuple[int, ...]:
    return tuple(int(n) for n in re.findall(r"\d+", version))


def new_invite(config: Config, name: str = "") -> tuple[str, str]:
    """The name and the code of a new invite."""
    if not config.host_ip or not config.certificate.exists():
        raise ConfigError(tr("the server has no address or certificate yet; run: deskcaption-server setup"))
    name, token = Invites(config.data, config.token).create(name)
    return name, encode(config, token, certificates.fingerprint(config.certificate))


def file_version(data: bytes) -> str:
    """The file version in the resources of a Windows program, "" if there is none. "2.1.0.0" is returned as "2.1.0": apps
    compare the numbers, and 2.1.0.0 counts as newer than 2.1.0."""
    begin, size = _section(data, b".rsrc")
    resources = data[begin : begin + size]
    at = resources.find("VS_VERSION_INFO".encode("utf-16-le"))
    at = resources.find(b"\xbd\x04\xef\xfe", at, at + 64) if at >= 0 else -1  # VS_FIXEDFILEINFO
    if at < 0 or at + 16 > len(resources):
        return ""
    high, low = struct.unpack_from("<II", resources, at + 8)
    parts = [high >> 16, high & 0xFFFF, low >> 16, low & 0xFFFF]
    return ".".join(map(str, parts[: 4 if parts[3] else 3])) if any(parts) else ""


def _read_exe(exe: Path) -> bytes:
    try:
        data = exe.read_bytes()
    except OSError as e:
        raise ConfigError(tr("cannot read {}: {}", exe, e.strerror)) from None
    if data[:2] != b"MZ" or data[_pe(data) : _pe(data) + 4] != b"PE\0\0":
        raise ConfigError(tr("{} is not a Windows program", exe))
    return data


def _pe(data: bytes) -> int:
    return int(struct.unpack_from("<I", data, 0x3C)[0]) if len(data) >= 0x40 else 0


def _section(data: bytes, name: bytes) -> tuple[int, int]:
    """Place and size of a section in the file, (0, 0) if there is none."""
    pe = _pe(data)
    count, optional = struct.unpack_from("<H", data, pe + 6)[0], struct.unpack_from("<H", data, pe + 20)[0]
    for i in range(count):
        entry = data[pe + 24 + optional + 40 * i :][:40]
        if len(entry) == 40 and entry[:8].rstrip(b"\0") == name:
            size, begin = struct.unpack_from("<II", entry, 16)
            return begin, size
    return 0, 0


def _is_signed(data: bytes) -> bool:
    optional = _pe(data) + 24
    directories = optional + (112 if data[optional : optional + 2] == b"\x0b\x02" else 96)  # 64-bit or 32-bit program
    return len(data) >= directories + 40 and struct.unpack_from("<I", data, directories + 4 * 8 + 4)[0] > 0
