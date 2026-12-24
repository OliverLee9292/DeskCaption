"""Fetches pinned files: resumes, retries, changes to a mirror, and accepts nothing but the exact bytes."""

import errno
import fnmatch
import functools
import hashlib
import json
import os
import random
import re
import secrets
import shutil
import time
import zipfile
from collections.abc import Callable
from pathlib import Path

import httpx

from .catalog import File, Package
from .files import patiently
from .hardware import free_bytes
from .messages import tr

BLOCK = 1 << 20
SILENCE = 45.0  # seconds without a byte before the connection counts as lost
TRIES = 8  # without any progress, per source
LONGEST_WAIT = 300.0  # a source that asks for more patience than this is skipped
INSTALLED = "installed.json"  # hashes of the files unpacked into a folder


class DownloadError(Exception):
    """Setup cannot go on by itself. The text says what the administrator can do."""


class _NextSource(Exception):
    pass


class Downloader:
    def __init__(
        self, folder: Path | None = None, report: Callable[[str], None] = print, sleep: Callable[[float], None] = time.sleep
    ) -> None:
        self.folder = folder  # take the files from here and do not use the network
        self.report, self.sleep = report, sleep
        self.client = httpx.Client(follow_redirects=True, timeout=httpx.Timeout(30, read=SILENCE))

    # ---------------- packages ----------------

    def missing(self, package: Package, root: Path) -> list[File]:
        """Files that still have to be fetched for this package."""
        target = root / package.folder
        if package.unpack:
            return [] if not damaged(target) else list(package.files)
        return [f for f in package.files if not is_file(target / f.name, f)]

    def install(self, package: Package, root: Path) -> None:
        target = root / package.folder
        files = self.missing(package, root)
        if not files:
            return
        if not package.unpack:
            for file in files:
                self.fetch(file, target / file.name)
            return
        paths = [self.fetch(file, place(package, file, root)) for file in files]
        self.report(tr("unpacking {}", tr(package.title)))
        unpack(paths, target, package.unpack)
        for path in paths:
            path.unlink()
        if not any(paths[0].parent.iterdir()):
            paths[0].parent.rmdir()

    # ---------------- one file ----------------

    def fetch(self, file: File, target: Path) -> Path:
        if is_file(target, file):
            return target
        target.parent.mkdir(parents=True, exist_ok=True)
        part = _part(target)
        try:
            if self.folder:
                self._copy(file, part)
            else:
                self._download(file, part)
        except OSError as e:
            if e.errno == errno.ENOSPC:
                full = tr("the disk with {} is full; free some space and run setup again, it continues", target.parent)
                raise DownloadError(full) from None
            raise DownloadError(tr("cannot write {}: {}", part, e)) from None
        patiently(lambda: os.replace(part, target))
        return target

    def find(self, file: File) -> Path | None:
        """The file in the offline folder, whatever its name is there."""
        same_size = (p for p in sorted(self.folder.rglob("*")) if p.is_file() and p.stat().st_size == file.size) if self.folder else ()
        return next((p for p in same_size if sha256(p) == file.sha256), None)

    def _copy(self, file: File, part: Path) -> None:
        source = self.find(file)
        if not source:
            raise DownloadError(tr("{} is not in {}", file.name, self.folder))
        self.report(tr("copying {}", file.name))
        with open(source, "rb") as a, open(part, "wb") as b:  # not a file copy, which would keep the "from the internet" mark
            shutil.copyfileobj(a, b, BLOCK)

    def _download(self, file: File, part: Path) -> None:
        sources = [mirror(url) for url in file.urls]
        problems = []
        for url in sources if len(sources) > 1 else sources * 2:  # after damage, one fresh copy
            host = httpx.URL(url).host
            try:
                self._from(url, file, part)
                if sha256(part) == file.sha256:
                    return
                part.unlink()
                problems.append(tr("{}: the file arrived damaged", host))
            except _NextSource as e:
                problems.append(f"{host}: {e}")
            self.report(problems[-1])
        raise DownloadError(
            "\n  ".join([tr("{} could not be downloaded.", file.name), *dict.fromkeys(problems)])
            + "\n"
            + tr(
                "Run setup again to continue. Or download it on another PC, put it in a folder and run: "
                "deskcaption-server setup --from FOLDER"
            )
            + "\n  "
            + file.urls[0]
        )

    def _from(self, url: str, file: File, part: Path) -> None:
        """Until the part has exactly the expected size, or this source is given up. Every try starts at the original address:
        the addresses behind it expire."""
        failures = 0
        while (have := part.stat().st_size if part.exists() else 0) != file.size:
            if have > file.size:
                part.unlink()
                continue
            wait = 0.0
            headers = {"Accept-Encoding": "identity", **({"Range": f"bytes={have}-"} if have else {})}
            try:
                with self.client.stream("GET", url, headers=headers) as r:
                    wait = self._receive(r, url, have, file, part)
                problem = tr("the connection ended early")
            except httpx.ProxyError as e:
                raise _NextSource(
                    tr("the proxy refused ({}); if it needs a sign-in, set HTTPS_PROXY=http://user:password@proxy:port", e)
                ) from None
            except httpx.TransportError as e:
                if "CERTIFICATE_VERIFY_FAILED" in str(e):
                    raise _NextSource(tr("this PC does not trust the network's certificate; nothing was downloaded")) from None
                problem = tr("connection lost ({})", type(e).__name__)
            now = part.stat().st_size if part.exists() else 0
            if now == file.size:
                return
            failures = 1 if now > have else failures + 1
            if failures > TRIES:
                raise _NextSource(problem)
            wait = wait or min(2 ** (failures - 1), 30) * random.uniform(0.75, 1.25)  # noqa: S311
            self.report(tr("{} at {}; trying again in {:.0f} s", problem, _percent(now, file), wait))
            self.sleep(wait)

    def _receive(self, r: httpx.Response, url: str, have: int, file: File, part: Path) -> float:
        """Writes what arrives. Returns the seconds the server asks us to wait, 0 for none."""
        if url.startswith("https:") and r.url.scheme != "https":
            raise _NextSource(tr("it leads to an address without encryption"))
        if r.status_code == 429:
            asked = re.search(r"\bt=(\d+)", r.headers.get("RateLimit", "")) or re.fullmatch(r"(\d+)", r.headers.get("Retry-After", ""))
            wait = float(asked[1]) if asked else 60.0
            if wait > LONGEST_WAIT:
                raise _NextSource(tr("too many downloads from this network; it asks to wait {:.0f} minutes", wait / 60))
            return max(wait, 1.0)
        if r.status_code == 416:  # our part does not fit this file
            part.unlink(missing_ok=True)
            return 0.0
        if r.status_code in (408, 500, 502, 503, 504):
            return 0.0
        if r.status_code not in (200, 206):
            raise _NextSource(tr("it answered {}", r.status_code))
        if r.headers.get("Content-Type", "").startswith("text/html"):
            raise _NextSource(tr("it sent a web page instead of the file; this network probably blocks the download"))
        start = 0  # 200: the server ignored that we have a part, and sends everything
        if r.status_code == 206:
            place = re.fullmatch(r"bytes (\d+)-\d+/(\d+|\*)", r.headers.get("Content-Range", ""))
            if not place or int(place[1]) != have or place[2] not in ("*", str(file.size)):
                part.unlink(missing_ok=True)
                return 0.0
            start = have
        length = r.headers.get("Content-Length")
        if length and start + int(length) != file.size:
            raise _NextSource(tr("it has a file of another size"))
        with open(part, "ab" if start else "wb") as f:
            shown = got = start
            for block in r.iter_raw(BLOCK):
                f.write(block)
                got += len(block)
                if got > file.size:
                    break
                if got - shown >= file.size / 10 and file.size > 20 * BLOCK:
                    shown = got
                    self.report(f"  {file.name} {_percent(got, file)}")
        if got > file.size:
            part.unlink()
            raise _NextSource(tr("it sent more than the file"))
        return 0.0


def mirror(url: str) -> str:
    """HF_ENDPOINT is the usual way to name a company mirror of Hugging Face."""
    endpoint = os.environ.get("HF_ENDPOINT", "").rstrip("/")
    return url.replace("https://huggingface.co", endpoint, 1) if endpoint else url


def place(package: Package, file: File, root: Path) -> Path:
    """Where a file is downloaded to: archives wait in a folder of their own until they are unpacked."""
    return (root / "runtime" / "downloads" if package.unpack else root / package.folder) / file.name


def _part(target: Path) -> Path:
    return target.with_name(target.name + ".part")


def remaining(root: Path, packages: list[Package], files: list[File]) -> int:
    """Bytes still to come for these files, without what an interrupted setup has fetched already."""
    total = 0
    for package in packages:
        for file in (f for f in package.files if f in files):
            target = place(package, file, root)
            have = next((p.stat().st_size for p in (target, _part(target)) if p.is_file()), 0)
            total += file.size - have if have <= file.size else file.size
    return total


def require_space(root: Path, packages: list[Package], files: list[File]) -> None:
    unpacked = sum(p.unpacked for p in packages if any(f in files for f in p.files))
    need, free = remaining(root, packages, files) + unpacked + (2 << 30), free_bytes(root)
    if free < need:
        raise DownloadError(tr("not enough space for {}: needs {:.1f} GB, {:.1f} GB is free", root, need / 1e9, free / 1e9))


def sha256(path: Path) -> str:
    with open(path, "rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


@functools.lru_cache
def _sha256_once(path: Path, changed: int) -> str:
    return sha256(path)


def is_file(path: Path, file: File) -> bool:
    """Setup asks this several times, and reading a model from a hard disk takes a minute, so the answer is remembered."""
    return path.is_file() and path.stat().st_size == file.size and _sha256_once(path, path.stat().st_mtime_ns) == file.sha256


def _percent(got: int, file: File) -> str:
    return f"{100 * got // file.size}%"


# ---------------- archives ----------------


def unpack(archives: list[Path], target: Path, wanted: tuple[str, ...]) -> None:
    """Takes the wanted files, all from the top level, into a new folder. The folder appears under its name only when complete."""
    target.parent.mkdir(parents=True, exist_ok=True)
    new = target.parent / f".unpacking-{secrets.token_hex(4)}"
    new.mkdir()  # not tempfile's: only its owner could read that, and the service may run under another account
    try:
        hashes = {}
        for archive in archives:
            with zipfile.ZipFile(archive) as z:
                for entry in z.infolist():
                    name = entry.filename
                    if re.search(r"[/\\:]", name) or not any(fnmatch.fnmatchcase(name, pattern) for pattern in wanted):
                        continue
                    with z.open(entry) as a, open(new / name, "wb") as b:
                        shutil.copyfileobj(a, b, BLOCK)
                    hashes[name] = sha256(new / name)
        (new / INSTALLED).write_text(json.dumps(hashes, indent=1), encoding="utf-8")
        old = target.with_name(target.name + ".old")
        shutil.rmtree(old, ignore_errors=True)
        if target.exists():
            patiently(lambda: os.replace(target, old))  # fails as a whole when a program in it is running
        patiently(lambda: os.replace(new, target))
        shutil.rmtree(old, ignore_errors=True)
    except (OSError, zipfile.BadZipFile) as e:
        raise DownloadError(tr("could not unpack into {}: {}. Stop the server if it is running, then run setup again", target, e)) from None
    finally:
        shutil.rmtree(new, ignore_errors=True)


def damaged(folder: Path) -> str:
    """What is wrong with an unpacked folder, "" if nothing. Virus scanners sometimes remove a file later."""
    try:
        hashes = json.loads((folder / INSTALLED).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return tr("it was not installed completely")
    for name, expected in hashes.items():
        if not (folder / name).is_file():
            return tr("{} is missing; a virus scanner may have removed it", name)
        if sha256(folder / name) != expected:
            return tr("{} was changed", name)
    return ""
