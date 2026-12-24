import hashlib
import os
import threading
import zipfile
from collections.abc import Callable, Iterator
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from types import SimpleNamespace
from typing import Any

import pytest

from deskcaption_server import catalog, downloads
from deskcaption_server.catalog import PACKAGES, File, Package
from deskcaption_server.downloads import Downloader, DownloadError, damaged, remaining, require_space, unpack

DATA = bytes(range(256)) * 400  # 102,400 bytes


class Source:
    """A web server that breaks in the ways listed in `plan`, one per request, then works."""

    def __init__(self) -> None:
        self.plan: list[str] = []
        self.ranges: list[str | None] = []
        source = self

        class Handler(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def do_GET(self) -> None:
                source.ranges.append(self.headers.get("Range"))
                source.answer(self, source.plan.pop(0) if source.plan else "ok")

            def log_message(self, *_: object) -> None:
                pass

        self.http = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.http.daemon_threads = True
        self.http.handle_error = lambda *_: None  # type: ignore[method-assign]
        self.url = f"http://127.0.0.1:{self.http.server_address[1]}/file"
        threading.Thread(target=self.http.serve_forever, args=(0.01,), daemon=True).start()

    def answer(self, h: BaseHTTPRequestHandler, how: str) -> None:
        begin = int((h.headers.get("Range") or "bytes=0-")[6:].rstrip("-"))
        code, body, headers = (206 if begin else 200), DATA[begin:], {}
        if begin:
            headers["Content-Range"] = f"bytes {begin}-{len(DATA) - 1}/{len(DATA)}"
        if how.isdigit():
            code, body, headers = int(how), b"", {}
        elif how == "wait":
            code, body, headers = 429, b"", {"Retry-After": "7"}
        elif how == "hugging face wait":
            code, body, headers = 429, b"", {"RateLimit": '"resolvers";r=0;t=12'}
        elif how == "wait long":
            code, body, headers = 429, b"", {"Retry-After": "3600"}
        elif how == "no ranges":
            code, body, headers = 200, DATA, {}
        elif how == "wrong place":
            headers["Content-Range"] = f"bytes 5-{len(DATA) - 1}/{len(DATA)}"
        elif how == "damaged":
            body = b"x" + body[1:]
        elif how == "page":
            code, body, headers = 200, b"<html>blocked</html>", {"Content-Type": "text/html; charset=utf-8"}
        elif how == "other size":
            body += b"more"
        length = str(len(body))
        if how == "cut":
            body = body[: len(body) // 2]
        elif how == "nothing":
            body = b""
        h.send_response(code)
        for name, value in headers.items():
            h.send_header(name, value)
        if how == "endless":
            h.send_header("Transfer-Encoding", "chunked")
            h.end_headers()
            chunk = DATA + b"more"
            h.wfile.write(f"{len(chunk):x}\r\n".encode() + chunk + b"\r\n0\r\n\r\n")
        else:
            h.send_header("Content-Length", length)
            h.end_headers()
            h.wfile.write(body)
        if how in ("cut", "nothing"):
            h.close_connection = True


@pytest.fixture
def source() -> Iterator[Source]:
    s = Source()
    yield s
    s.http.shutdown()
    s.http.server_close()


@pytest.fixture
def mirror_source() -> Iterator[Source]:
    yield from source.__wrapped__()  # type: ignore[attr-defined]


@pytest.fixture
def waits() -> list[float]:
    return []


@pytest.fixture
def downloader(waits: list[float]) -> Downloader:
    return Downloader(None, lambda text: None, waits.append)


def pinned(*sources: Source) -> File:
    return File("model.bin", len(DATA), hashlib.sha256(DATA).hexdigest(), tuple(s.url for s in sources))


@pytest.mark.parametrize(
    "plan",
    [
        [],
        ["cut"],
        ["cut", "cut", "cut"],
        ["500", "503"],
        ["cut", "no ranges"],
        ["cut", "416"],
        ["cut", "wrong place"],
        ["damaged"],
        ["nothing"] * 7,
    ],
    ids=" ".join,
)
def test_it_gets_the_file_whatever_happens(source: Source, downloader: Downloader, tmp_path: Path, plan: list[str]) -> None:
    source.plan = list(plan)
    assert downloader.fetch(pinned(source), tmp_path / "a" / "model.bin").read_bytes() == DATA
    assert not list(tmp_path.rglob("*.part"))


def test_it_continues_where_it_stopped(source: Source, downloader: Downloader, tmp_path: Path) -> None:
    (tmp_path / "model.bin.part").write_bytes(DATA[:1000])
    downloader.fetch(pinned(source), tmp_path / "model.bin")
    assert source.ranges == ["bytes=1000-"]


def test_a_part_that_is_too_long_starts_again(source: Source, downloader: Downloader, tmp_path: Path) -> None:
    (tmp_path / "model.bin.part").write_bytes(DATA + b"x")
    downloader.fetch(pinned(source), tmp_path / "model.bin")
    assert source.ranges == [None]


def test_what_is_here_is_not_fetched_again(source: Source, downloader: Downloader, tmp_path: Path) -> None:
    (tmp_path / "model.bin").write_bytes(DATA)
    downloader.fetch(pinned(source), tmp_path / "model.bin")
    assert source.ranges == []


@pytest.mark.parametrize(("plan", "seconds"), [("wait", 7), ("hugging face wait", 12)])
def test_it_waits_as_long_as_the_source_asks(
    source: Source, downloader: Downloader, waits: list[float], tmp_path: Path, plan: str, seconds: float
) -> None:
    source.plan = [plan]
    downloader.fetch(pinned(source), tmp_path / "model.bin")
    assert waits == [seconds]


@pytest.mark.parametrize("problem", ["404", "403", "page", "wait long", "other size", "endless", "damaged"])
def test_a_source_that_does_not_help_is_replaced_by_the_mirror(
    source: Source, mirror_source: Source, downloader: Downloader, tmp_path: Path, problem: str
) -> None:
    source.plan = [problem] * 20
    assert downloader.fetch(pinned(source, mirror_source), tmp_path / "model.bin").read_bytes() == DATA
    assert len(source.ranges) == 1


@pytest.mark.parametrize(
    ("problem", "text"),
    [("404", "answered 404"), ("page", "web page instead"), ("damaged", "damaged"), ("nothing", "connection"), ("500", "ended early")],
)
def test_when_nothing_helps_the_administrator_is_told_what_to_do(
    source: Source, downloader: Downloader, tmp_path: Path, problem: str, text: str
) -> None:
    source.plan = [problem] * 50
    with pytest.raises(DownloadError) as e:
        downloader.fetch(pinned(source), tmp_path / "model.bin")
    assert text in str(e.value)
    assert "--from FOLDER" in str(e.value)
    assert source.url in str(e.value)
    assert not (tmp_path / "model.bin").exists()


def test_no_connection_and_no_trust(downloader: Downloader, tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    import httpx

    def failing(error: Exception) -> Callable[..., Any]:
        def stream(*_: object, **__: object) -> Any:
            raise error

        return stream

    file = File("a", 5, "0" * 64, ("https://caption.example/a",))
    for error, text in (
        (httpx.ConnectError("[SSL: CERTIFICATE_VERIFY_FAILED]"), "does not trust"),
        (httpx.ProxyError("407 Proxy Authentication Required"), "HTTPS_PROXY"),
        (httpx.ConnectError("refused"), "connection lost"),
    ):
        monkeypatch.setattr(downloader.client, "stream", failing(error))
        with pytest.raises(DownloadError, match=text):
            downloader.fetch(file, tmp_path / "a")


def test_a_step_down_to_an_unencrypted_address_is_refused(downloader: Downloader, tmp_path: Path) -> None:
    answer: Any = SimpleNamespace(url=SimpleNamespace(scheme="http"))
    with pytest.raises(downloads._NextSource, match="without encryption"):
        downloader._receive(answer, "https://caption.example/a", 0, pinned(), tmp_path / "a")


def test_a_full_disk_is_explained(source: Source, downloader: Downloader, tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    import errno

    def full(*_: object) -> None:
        raise OSError(errno.ENOSPC, "No space left on device")

    monkeypatch.setattr(downloader, "_download", full)
    with pytest.raises(DownloadError, match="is full"):
        downloader.fetch(pinned(source), tmp_path / "model.bin")
    monkeypatch.setattr(downloads, "free_bytes", lambda folder: 1000)
    with pytest.raises(DownloadError, match="not enough space"):
        require_space(tmp_path, [], [pinned()])


def test_what_an_interrupted_setup_has_fetched_is_not_needed_again(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    big = File("big.gguf", 5_000_000_000, "0" * 64, ())
    zipped = File("p.zip", 400, "0" * 64, ())
    packages = [Package("m", "Model", "MIT", "models", (big,)), Package("p", "Program", "MIT", "runtime/p", (zipped,), ("*",), 1000)]
    assert remaining(tmp_path, packages, [big, zipped]) == 5_000_000_400
    (tmp_path / "models").mkdir()
    with open(tmp_path / "models/big.gguf.part", "wb") as f:
        f.seek(999)
        f.write(b"x")
    (tmp_path / "runtime/downloads").mkdir(parents=True)
    (tmp_path / "runtime/downloads/p.zip").write_bytes(bytes(400))
    assert remaining(tmp_path, packages, [big, zipped]) == 4_999_999_000
    monkeypatch.setattr(downloads, "free_bytes", lambda folder: (2 << 30) + 4_999_999_000 + 1000)
    require_space(tmp_path, packages, [big, zipped])
    (tmp_path / "runtime/downloads/p.zip").unlink()
    with pytest.raises(DownloadError, match="not enough space"):
        require_space(tmp_path, packages, [big, zipped])


def test_offline_files_are_recognized_by_their_content(tmp_path: Path) -> None:
    folder = tmp_path / "usb"
    folder.mkdir()
    (folder / "renamed (1).download").write_bytes(DATA)
    (folder / "same size.bin").write_bytes(bytes(len(DATA)))
    downloader = Downloader(folder, lambda text: None)
    assert downloader.fetch(pinned(), tmp_path / "model.bin").read_bytes() == DATA
    with pytest.raises(DownloadError, match="is not in"):
        downloader.fetch(File("b", 3, "0" * 64, ()), tmp_path / "b")


def test_a_company_mirror(monkeypatch: pytest.MonkeyPatch) -> None:
    url = PACKAGES["gemma"].files[0].urls[0]
    assert downloads.mirror(url) == url
    monkeypatch.setenv("HF_ENDPOINT", "https://hub.caption.example/")
    assert downloads.mirror(url).startswith("https://hub.caption.example/unsloth/")


# ---------------- archives ----------------


def archive(path: Path, **files: bytes) -> Path:
    with zipfile.ZipFile(path, "w") as z:
        for name, data in files.items():
            z.writestr(name.replace("_DOT_", ".").replace("_UP_", "../"), data)
    return path


def test_an_archive_is_installed_whole_or_not_at_all(tmp_path: Path, source: Source, downloader: Downloader) -> None:
    good = archive(tmp_path / "a.zip", server_DOT_exe=b"1", other_DOT_exe=b"2", _UP_evil_DOT_dll=b"3", a_DOT_dll=b"4")
    folder = tmp_path / "runtime" / "llama"
    unpack([good], folder, ("server.exe", "*.dll"))
    assert sorted(p.name for p in folder.iterdir()) == ["a.dll", "installed.json", "server.exe"]
    assert not damaged(folder)
    (folder / "a.dll").write_bytes(b"5")
    assert "was changed" in damaged(folder)
    (folder / "a.dll").unlink()
    assert "virus scanner" in damaged(folder)
    broken = tmp_path / "b.zip"
    broken.write_bytes(b"PK no")
    with pytest.raises(DownloadError, match="could not unpack"):
        unpack([broken], folder, ("*",))
    assert (folder / "server.exe").exists()  # what was there stays
    assert [p.name for p in folder.parent.iterdir()] == ["llama"]


def test_the_unpacked_folder_can_be_read_by_other_accounts(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    """tempfile makes folders with mode 0o700, and newer Pythons take that literally on Windows."""
    modes, real = [], os.mkdir

    def mkdir(path: Any, mode: int = 0o777, **more: Any) -> None:
        modes.append(mode)
        real(path, mode, **more)

    monkeypatch.setattr("os.mkdir", mkdir)
    unpack([archive(tmp_path / "a.zip", server_DOT_exe=b"1")], tmp_path / "runtime" / "llama", ("*",))
    assert set(modes) == {0o777}


def test_installing_packages(tmp_path: Path) -> None:
    offline = tmp_path / "usb"
    offline.mkdir()
    zipped = archive(offline / "x.zip", server_DOT_exe=b"1").read_bytes()
    (offline / "m").write_bytes(DATA)
    program = Package("p", "Program", "MIT", "runtime/p", (File("p.zip", len(zipped), hashlib.sha256(zipped).hexdigest(), ()),), ("*.exe",))
    model = Package("m", "Model", "MIT", "models/m", (pinned(),))
    downloader = Downloader(offline, lambda text: None)
    for package in (program, model):
        assert downloader.missing(package, tmp_path)
        downloader.install(package, tmp_path)
        assert not downloader.missing(package, tmp_path)
        downloader.install(package, tmp_path)
    assert (tmp_path / "runtime/p/server.exe").exists()
    assert not (tmp_path / "runtime/downloads").exists()


# ---------------- the list ----------------


def test_the_list_is_complete_and_pinned(tmp_path: Path) -> None:
    folders = set()
    for package in PACKAGES.values():
        assert package.license
        assert catalog.package_of(package.path, tmp_path) is package
        assert catalog.package_of(package.path.replace("/", "\\"), tmp_path) is package
        for file in package.files:
            assert len(file.sha256) == 64 and int(file.sha256, 16)
            assert file.urls and all(u.startswith("https://") and "/main/" not in u for u in file.urls)
        folders.add((package.folder, package.files[0].name))
    assert len(folders) == len(PACKAGES)
    assert catalog.package_of("models/mine.gguf", tmp_path) is None


def test_another_file_under_the_usual_name_belongs_to_the_administrator(tmp_path: Path) -> None:
    model = tmp_path / PACKAGES["gemma"].path
    model.parent.mkdir()
    model.write_bytes(b"another version of this model")
    assert catalog.package_of(PACKAGES["gemma"].path, tmp_path) is None
    assert catalog.package_of(PACKAGES["hy-mt3"].path, tmp_path) is PACKAGES["hy-mt3"]
    short = catalog.cut_short(PACKAGES["gemma"].path, tmp_path)
    assert "29 bytes" in short and "4,977,171,584" in short and "setup --translation gemma" in short
    assert not catalog.cut_short("models/mine.gguf", tmp_path) and not catalog.cut_short(PACKAGES["hy-mt3"].path, tmp_path)
