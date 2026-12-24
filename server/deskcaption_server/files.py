"""Writing files that other programs may be reading at the same moment, and locks between our own programs."""

import contextlib
import os
import secrets
import sys
import time
from collections.abc import Callable
from pathlib import Path
from types import TracebackType
from typing import IO, TypeVar

T = TypeVar("T")

WAITS = (0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 3, 3)  # seconds, about 10 together


def patiently(work: Callable[[], T]) -> T:
    """Windows refuses to replace a file that a virus scanner or another program holds, mostly for a moment."""
    for wait in WAITS:
        try:
            return work()
        except PermissionError:
            time.sleep(wait)
    return work()


def write(path: Path, content: bytes, patient: bool = True) -> None:
    """A crash leaves the old file, never half of a new one. The temporary name is our own: two programs may write at once."""
    temporary = path.with_name(f"{path.name}.{secrets.token_hex(4)}.tmp")
    try:
        temporary.write_bytes(content)
        if patient:
            patiently(lambda: os.replace(temporary, path))
        else:
            os.replace(temporary, path)
    finally:
        with contextlib.suppress(OSError):
            temporary.unlink(missing_ok=True)


def write_text(path: Path, text: str, patient: bool = True) -> None:
    write(path, text.encode("utf-8"), patient)


class OnlyOne:
    """One program at a time. The lock ends with the process, so a crash leaves nothing to clean up."""

    def __init__(self, path: Path, busy: str, wait: float = 0) -> None:
        self.path, self.busy, self.wait = path, busy, wait
        self._file: IO[str] | None = None

    def __enter__(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        file = open(self.path, "w")
        until = time.monotonic() + self.wait
        while not _lock(file):
            if time.monotonic() >= until:
                file.close()
                raise TimeoutError(self.busy)
            time.sleep(0.05)
        self._file = file

    def __exit__(self, kind: type[BaseException] | None, error: BaseException | None, trace: TracebackType | None) -> None:
        if self._file:
            self._file.close()


def is_locked(path: Path) -> bool:
    if not path.exists():
        return False
    try:
        with OnlyOne(path, ""):
            return False
    except TimeoutError:
        return True
    except OSError:  # not ours to open
        return False


def _lock(file: IO[str]) -> bool:
    try:
        if sys.platform == "win32":
            import msvcrt

            msvcrt.locking(file.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl

            fcntl.flock(file, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        return False
    return True
