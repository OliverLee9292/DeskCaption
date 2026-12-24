"""The server as uvicorn runs it, over TLS on 127.0.0.1."""

import asyncio
import contextlib
import errno
import gc
import hashlib
import json
import logging
import os
import socket
import ssl
import struct
from collections.abc import AsyncIterator
from pathlib import Path
from typing import Any

import pytest
import websockets

from deskcaption_server import app as web
from deskcaption_server import certificates, network, releases, sessions
from deskcaption_server.app import create_app
from deskcaption_server.config import Config
from deskcaption_server.files import OnlyOne
from deskcaption_server.network import WebServer, port_problem, reserve
from deskcaption_server.selftest import server_state

from .conftest import HELLO, FakeEngine, FakeLlama, LoudIsSpeech, silence, speech
from .test_releases import program


@contextlib.asynccontextmanager
async def running(config: Config, engine: FakeEngine, llama: FakeLlama, on_broken: Any = lambda: None) -> AsyncIterator[WebServer]:
    app = create_app(config, engine=engine, llama=llama, new_detector=LoudIsSpeech)  # type: ignore[arg-type]
    listener = reserve("127.0.0.1", 0)
    config.port = listener.getsockname()[1]
    server = WebServer(app, config, listener, on_broken, goodbye=1)
    task = asyncio.create_task(server.serve())
    while not server.started:
        await asyncio.sleep(0.01)
    await asyncio.sleep(0)
    try:
        yield server
    finally:
        server.should_exit = True
        await task


@contextlib.asynccontextmanager
async def app(config: Config, **options: Any) -> AsyncIterator[websockets.ClientConnection]:
    """Connects like the app does: any certificate, then its SHA-256 must be the known one."""
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname, context.verify_mode = False, ssl.CERT_NONE
    async with websockets.connect(f"wss://127.0.0.1:{config.port}/ws", ssl=context, compression=None, **options) as ws:
        shown = ws.transport.get_extra_info("ssl_object").getpeercert(binary_form=True)
        assert hashlib.sha256(shown).hexdigest().upper() == certificates.fingerprint(config.certificate)
        await ws.send(json.dumps(HELLO))
        assert json.loads(await ws.recv())["type"] == "ready"
        yield ws


async def next_of(ws: websockets.ClientConnection, kind: str) -> dict[str, Any]:
    async for message in ws:
        if (found := json.loads(message))["type"] == kind:
            return dict(found)
    raise AssertionError(f"closed before {kind}")


async def test_captions_over_tls_with_the_pinned_certificate(config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    async with running(config, engine, llama), app(config) as ws:
        assert await asyncio.to_thread(server_state, config) == "running"
        await ws.send(speech(2) + silence(1))
        assert (await next_of(ws, "translation"))["ids"] == [1]


async def test_our_server_is_recognized_after_a_change_and_others_are_not(config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    async with running(config, engine, llama):
        certificates.create("127.0.0.1", config.certificate, config.key)
        assert await asyncio.to_thread(server_state, config) == ""
        with OnlyOne(config.lock, ""):  # the server holds it while it runs
            assert await asyncio.to_thread(server_state, config) == "other"
            config.certificate.write_text("")
            assert await asyncio.to_thread(server_state, config) == "other"


def test_a_new_setup_leaves_whatever_uses_the_port_alone(config: Config) -> None:
    for file in (config.certificate, config.key):
        file.unlink(missing_ok=True)
    with reserve("127.0.0.1", 0) as other:
        other.listen()
        other.settimeout(0.3)
        config.port = other.getsockname()[1]
        assert server_state(config) == ""
        with pytest.raises(TimeoutError):
            other.accept()


async def test_a_message_that_is_too_large_ends_only_that_connection(config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    async with running(config, engine, llama), app(config) as good, app(config) as bad:
        await bad.send(bytes(2 << 20))
        with pytest.raises(websockets.ConnectionClosedError) as e:
            await bad.recv()
        assert e.value.rcvd and e.value.rcvd.code == 1009
        await good.send(speech(2) + silence(1))
        await next_of(good, "final")


async def test_a_pc_that_stops_reading_does_not_delay_the_others_and_is_cut_off(
    config: Config, engine: FakeEngine, llama: FakeLlama, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr(sessions, "MOST_UNSENT", 20)
    async with running(config, engine, llama) as server, app(config, max_queue=1) as slow:
        (session,) = server.config.app.state.server.sessions  # type: ignore[union-attr]
        slow.transport.pause_reading()
        async with app(config) as good:
            for i in range(300):  # more than the network buffers hold
                session.emit({"type": "final", "id": i, "text": "x" * 100_000})
                await asyncio.sleep(0)
            assert session.closed.is_set()
            await good.send(speech(2) + silence(1))
            async with asyncio.timeout(3):
                await next_of(good, "translation")
        slow.transport.abort()


async def test_stopping_the_server_ends_open_connections(config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    async with running(config, engine, llama) as server, app(config) as ws:
        server.should_exit = True
        async with asyncio.timeout(5):
            await ws.wait_closed()


# ---------------- strangers ----------------


async def health(config: Config) -> bool:
    """A new connection still gets an answer."""
    reader, writer = await tls(config)
    writer.write(b"GET /health HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n")
    async with asyncio.timeout(5):
        answer = await reader.read()
    writer.close()
    return b'"ok":true' in answer


async def tls(config: Config, limit: int = 65536) -> tuple[asyncio.StreamReader, asyncio.StreamWriter]:
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname, context.verify_mode = False, ssl.CERT_NONE
    return await asyncio.open_connection("127.0.0.1", config.port, ssl=context, limit=limit)


async def ended(reader: asyncio.StreamReader) -> None:
    async with asyncio.timeout(5):
        with contextlib.suppress(OSError):
            while await reader.read(65536):
                pass


def connect_and_reset(port: int, times: int) -> None:
    for _ in range(times):
        with contextlib.suppress(TimeoutError, ConnectionResetError), socket.socket() as s:
            s.settimeout(3)
            s.connect(("127.0.0.1", port))
            s.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("hh" if os.name == "nt" else "ii", 1, 0))


async def test_connections_that_are_reset_at_once_do_not_end_the_listening(
    config: Config, engine: FakeEngine, llama: FakeLlama, caplog: pytest.LogCaptureFixture
) -> None:
    """Python's own accept loop on Windows closes the listening socket after a few of them."""
    async with running(config, engine, llama):
        await asyncio.gather(*(asyncio.to_thread(connect_and_reset, config.port, 60) for _ in range(4)))
        assert await health(config)
        gc.collect()  # asyncio reports forgotten errors when they are thrown away
        assert not [r for r in caplog.records if r.levelno >= logging.WARNING]
        asyncio.get_running_loop().call_exception_handler({"message": "something else"})
        assert "something else" in caplog.text


async def test_a_lost_listening_socket_ends_the_server(config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    broken = asyncio.Event()
    async with running(config, engine, llama, broken.set) as server:
        server.listener.close()
        async with asyncio.timeout(5):
            await broken.wait()


async def test_a_passing_problem_with_accepting_is_waited_out(
    config: Config, engine: FakeEngine, llama: FakeLlama, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    loop = asyncio.get_running_loop()
    accept, problems = loop.sock_accept, [OSError(24, "Too many open files"), ConnectionAbortedError(errno.ECONNABORTED, "gone")]

    async def sometimes(listener: socket.socket) -> Any:
        if problems:
            raise problems.pop()
        return await accept(listener)

    monkeypatch.setattr(loop, "sock_accept", sometimes)
    async with running(config, engine, llama):
        assert await health(config)
    assert caplog.text.count("could not accept") == 1


async def test_silent_connections_are_ended_and_counted(
    config: Config, engine: FakeEngine, llama: FakeLlama, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr(network, "REQUEST_LIMIT", 0.6)
    monkeypatch.setattr(network, "SWEEP", 0.05)
    async with running(config, engine, llama) as server, app(config) as good:
        server.per_address = 4
        silent, partly, answered = [await tls(config) for _ in range(3)]
        partly[1].write(b"GET /health HTTP/1.1\r\n")
        answered[1].write(b"GET /health HTTP/1.1\r\nHost: x\r\n\r\nGET")  # and then a second one that never ends
        with pytest.raises(OSError):
            await tls(config)  # the fifth
        for reader, _ in (silent, partly, answered):
            await ended(reader)
        assert await health(config)
        await good.send(speech(2) + silence(1))  # a session may be silent for as long as it likes
        await next_of(good, "final")
        for _, writer in (silent, partly, answered):
            writer.close()


async def test_a_connection_without_tls_is_ended(
    config: Config, engine: FakeEngine, llama: FakeLlama, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr(network, "HANDSHAKE_LIMIT", 0.2)
    async with running(config, engine, llama) as server:
        plain, writer = await asyncio.open_connection("127.0.0.1", config.port)
        silent, other = await asyncio.open_connection("127.0.0.1", config.port)
        writer.write(b"GET /health HTTP/1.1\r\n\r\n")
        await ended(plain)
        await ended(silent)
        writer.close()
        other.close()
        server._forget_closed()
        assert not server.open


async def test_a_download_that_stops_does_not_block_the_next_release(
    config: Config, engine: FakeEngine, llama: FakeLlama, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    monkeypatch.setattr(web, "DOWNLOAD_STALLS", 0.8)
    monkeypatch.setattr(network, "REQUEST_LIMIT", 0.3)
    monkeypatch.setattr(network, "SWEEP", 0.05)
    exe = tmp_path / "a.exe"
    exe.write_bytes(program(2, 0, 0, 0) + bytes(30_000_000))
    releases.publish(config, exe)
    async with running(config, engine, llama) as server:
        reader, writer = await tls(config, limit=1000)
        writer.write(b"GET /app/download HTTP/1.1\r\nHost: x\r\n\r\n")
        assert b"200 OK" in await reader.readline()
        exe.write_bytes(program(2, 0, 1, 0))
        await asyncio.to_thread(releases.publish, config, exe)  # while the old one is being read
        if os.name == "nt":  # both are there: a file that is being read can be neither replaced nor deleted
            assert len(list(config.release.glob("*.exe"))) == 2
        async with asyncio.timeout(5):
            while server.open:
                await asyncio.sleep(0.05)
                server._forget_closed()
        await asyncio.to_thread(releases.publish, config, exe)
        assert len(list(config.release.glob("*.exe"))) == 1
        writer.close()


def test_why_a_port_cannot_be_used() -> None:
    with socket.create_server(("127.0.0.1", 0)) as s:
        assert port_problem("127.0.0.1", s.getsockname()[1]) == "another program uses it"
    assert port_problem("192.0.2.7", 0) not in ("", "another program uses it")
    if socket.has_dualstack_ipv6():
        assert port_problem("::1", 0) == ""
