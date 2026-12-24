"""Accepts the connections and hands them to uvicorn. It is done here because every stranger in the network can connect: Python's
own way on Windows stops listening for good when one connection is reset at the wrong moment, and it has no limits."""

import asyncio
import contextlib
import errno
import logging
import os
import socket
import time
from collections.abc import Callable
from dataclasses import dataclass, field
from typing import Any

import uvicorn

from .config import Config
from .messages import tr

log = logging.getLogger("deskcaption")

HANDSHAKE_LIMIT, REQUEST_LIMIT = 10.0, 10.0  # seconds for the TLS handshake, and for a complete request
PER_ADDRESS, IN_TOTAL = 30, 300  # connections, on top of max_sessions
SWEEP = 1.0  # seconds
# the other side was gone before we accepted; 64 and 121 are what Windows says
_GONE = {errno.ECONNABORTED, errno.ECONNRESET, errno.ETIMEDOUT, errno.EHOSTUNREACH, errno.EPROTO}
_GONE_WINDOWS = {64, 121, 1236, 10053, 10054}


def _gone(e: object) -> bool:
    return isinstance(e, OSError) and (e.errno in _GONE or getattr(e, "winerror", None) in _GONE_WINDOWS)


def _log_less(loop: asyncio.AbstractEventLoop, context: dict[str, Any]) -> None:
    """asyncio reports a whole traceback for each connection that was reset, so a port scanner would fill the log."""
    if not _gone(context.get("exception")):
        loop.default_exception_handler(context)


def reserve(address: str, port: int) -> socket.socket:
    """Takes a port. Nobody can connect before listen()."""
    s = socket.socket(socket.AF_INET6 if ":" in address else socket.AF_INET)
    try:
        if os.name != "nt":  # there it means: although old connections are still ending. On Windows: although another program has it
            s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        if s.family == socket.AF_INET6:
            s.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
        s.bind((address, port))
        s.setblocking(False)
    except BaseException:
        s.close()
        raise
    return s


def port_problem(address: str, port: int) -> str:
    """Why the server could not listen there, "" if it can."""
    try:
        reserve(address, port).close()
        return ""
    except OSError as e:
        return tr("another program uses it") if e.errno == errno.EADDRINUSE else e.strerror or str(e)


@dataclass(eq=False)
class Connection:
    socket: socket.socket
    address: str
    since: float = field(default_factory=time.monotonic)  # when it last did something
    transport: Any = None
    protocol: Any = None
    cycle: Any = None  # uvicorn's name for a request and its answer

    @property
    def open(self) -> bool:
        return self.socket.fileno() != -1


class WebServer(uvicorn.Server):
    def __init__(
        self, app: Any, config: Config, listener: socket.socket, on_broken: Callable[[], None] = lambda: None, goodbye: int = 5
    ) -> None:
        super().__init__(
            uvicorn.Config(
                app,
                ssl_certfile=config.certificate,
                ssl_keyfile=config.key,
                log_config=None,
                access_log=False,
                loop="asyncio",
                http="h11",
                ws_max_size=1 << 20,
                ws_per_message_deflate=False,
                server_header=False,
                timeout_graceful_shutdown=goodbye,
            )
        )
        self.listener, self.on_broken = listener, on_broken
        self.per_address, self.in_total = PER_ADDRESS + config.max_sessions, IN_TOTAL + config.max_sessions
        self.open: set[Connection] = set()
        self._tasks: set[asyncio.Task[None]] = set()

    async def startup(self, sockets: list[socket.socket] | None = None) -> None:
        asyncio.get_running_loop().set_exception_handler(_log_less)
        await super().startup([])  # starts the app, and listens nowhere
        self.listener.listen(100)
        self._start(self._accept())
        self._start(self._sweep())

    async def shutdown(self, sockets: list[socket.socket] | None = None) -> None:
        for task in self._tasks:
            task.cancel()
        await asyncio.gather(*self._tasks, return_exceptions=True)
        self.listener.close()
        await super().shutdown([])

    def _start(self, work: Any) -> None:
        task = asyncio.create_task(work)
        self._tasks.add(task)
        task.add_done_callback(self._tasks.discard)

    async def _accept(self) -> None:
        while True:
            try:
                sock, peer = await asyncio.get_running_loop().sock_accept(self.listener)
            except OSError as e:
                if not self._listening():
                    log.error("the server does not listen any more: %r", e)
                    self.on_broken()
                    return
                if not _gone(e):
                    log.warning("could not accept a connection: %r", e)
                    await asyncio.sleep(1)
                continue
            self._forget_closed()
            c = Connection(sock, peer[0])
            if len(self.open) >= self.in_total or sum(o.address == c.address for o in self.open) >= self.per_address:
                sock.close()
                continue
            self.open.add(c)
            self._start(self._welcome(c))

    def _listening(self) -> bool:
        try:
            return bool(self.listener.getsockopt(socket.SOL_SOCKET, socket.SO_ACCEPTCONN))
        except OSError:
            return False

    async def _welcome(self, c: Connection) -> None:
        loop = asyncio.get_running_loop()

        def new_protocol() -> asyncio.Protocol:
            protocol: asyncio.Protocol = self.config.http_protocol_class(  # type: ignore[call-arg]
                config=self.config, server_state=self.server_state, app_state=self.lifespan.state, _loop=loop
            )
            return protocol

        try:
            c.transport, c.protocol = await loop.connect_accepted_socket(
                new_protocol, c.socket, ssl=self.config.ssl, ssl_handshake_timeout=HANDSHAKE_LIMIT
            )
            c.since = time.monotonic()
        except OSError:  # no TLS, or not in time. asyncio closes the socket in this turn of the loop, if it came that far
            loop.call_soon(c.socket.close)

    def _forget_closed(self) -> None:
        self.open = {c for c in self.open if c.open}

    async def _sweep(self) -> None:
        """Ends connections that ask nothing. A WebSocket is the app's business: it has its own limits."""
        while True:
            await asyncio.sleep(SWEEP)
            self._forget_closed()
            now = time.monotonic()
            for c in self.open:
                if c.transport is None or c.transport.get_protocol() is not c.protocol:
                    continue
                cycle = c.protocol.cycle
                answering = cycle is not None and not cycle.response_complete and not c.transport.is_closing()
                if answering or cycle is not c.cycle:
                    c.cycle, c.since = cycle, now
                elif now - c.since > REQUEST_LIMIT:
                    with contextlib.suppress(OSError):
                        c.transport.abort()
