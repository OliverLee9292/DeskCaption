import os
import threading
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import pytest

from deskcaption_server import files
from deskcaption_server.files import OnlyOne, is_locked, write_text


def test_only_one_at_a_time(tmp_path: Path) -> None:
    lock = tmp_path / "data/lock"
    assert not is_locked(lock)
    with OnlyOne(lock, "busy"):
        assert is_locked(lock)
        with pytest.raises(TimeoutError, match="busy"), OnlyOne(lock, "busy"):
            pass
    assert not is_locked(lock)


def test_waiting_for_the_other_one(tmp_path: Path) -> None:
    first = OnlyOne(tmp_path / "lock", "busy")
    first.__enter__()
    threading.Timer(0.1, first.__exit__, (None, None, None)).start()
    with OnlyOne(tmp_path / "lock", "busy", wait=5):
        pass


def test_a_file_that_is_held_for_a_moment_is_tried_again(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    held, replace = [PermissionError(), PermissionError()], os.replace

    def busy(a: Path, b: Path) -> None:
        if held:
            raise held.pop()
        replace(a, b)

    monkeypatch.setattr("os.replace", busy)
    monkeypatch.setattr("time.sleep", lambda seconds: None)
    write_text(tmp_path / "a", "1")
    assert (tmp_path / "a").read_text() == "1"
    held.append(PermissionError())
    with pytest.raises(PermissionError):
        write_text(tmp_path / "a", "2", patient=False)
    held.extend(PermissionError() for _ in range(len(files.WAITS) + 1))
    with pytest.raises(PermissionError):
        write_text(tmp_path / "a", "2")
    assert [p.name for p in tmp_path.iterdir()] == ["a"]  # nothing half done stays


def test_writing_at_the_same_time(tmp_path: Path) -> None:
    texts = [str(i) * 1000 for i in range(8)]
    with ThreadPoolExecutor(8) as pool:
        list(pool.map(lambda text: write_text(tmp_path / "a", text), texts * 5))
    assert (tmp_path / "a").read_text() in texts
