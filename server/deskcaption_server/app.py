"""The web side: the WebSocket for the apps, and the addresses for updates and monitoring. Protocol: docs/protocol.md."""

import asyncio
import contextlib
import json
import logging
import subprocess
import time
from collections import deque
from collections.abc import AsyncIterator, Callable, MutableMapping
from typing import Any

from starlette.applications import Starlette
from starlette.requests import Request
from starlette.responses import FileResponse, JSONResponse, Response
from starlette.routing import Route, WebSocketRoute
from starlette.types import Receive, Scope, Send
from starlette.websockets import WebSocket, WebSocketDisconnect, WebSocketState

from . import __version__, releases
from .audio import Detector, SileroVad
from .config import Config, ConfigError
from .invites import Invites, decode
from .languages import LANGUAGES
from .llama import LlamaServer
from .metrics import Metrics
from .sessions import Message, Session
from .speech import Engine, Recognizer, WhisperEngine
from .translation import Translator

log = logging.getLogger("deskcaption")

HELLO_LIMIT, HELLO_BYTES = 10.0, 4096
BAD_TOKENS, PER_SECONDS, SLOW_ANSWER = 10, 60.0, 5.0  # after 10 wrong tokens in a minute, an address waits 5 s for each answer
DOWNLOAD_STALLS = 60.0  # seconds without progress until a download is ended
CHECK_INVITES = 2.0  # seconds
CLOSE_BAD_HELLO, CLOSE_AUTH, CLOSE_BUSY = 4000, 4001, 4002


class WrongTokens:
    """Slows down an address that keeps sending wrong tokens: mostly an old app that was left open. Right tokens always work, because
    others may share the address. Guessing 256 bits is hopeless anyway."""

    def __init__(self, clock: Callable[[], float] = time.monotonic) -> None:
        self.clock = clock
        self._times: dict[str, deque[float]] = {}

    def wait(self, address: str) -> float:
        """Notes one more. Returns the seconds before it is answered."""
        times = self._times.pop(address, None) or deque(maxlen=BAD_TOKENS)
        slow = len(times) == BAD_TOKENS and self.clock() - times[0] < PER_SECONDS
        times.append(self.clock())
        if len(self._times) >= 10_000:  # forget the address that was quiet for longest rather than grow
            del self._times[next(iter(self._times))]
        self._times[address] = times
        return SLOW_ANSWER if slow else 0.0


class Server:
    """The parts of a running server. Loading happens in start(), so building one is cheap and needs no model."""

    def __init__(
        self, config: Config, engine: Engine, llama: LlamaServer, new_detector: Callable[[], Detector], on_broken: Callable[[], None]
    ) -> None:
        self.config = config
        self.new_detector = new_detector
        self.invites = Invites(config.data, config.token)
        self.recognizer = Recognizer(engine, config.idle_unload_sec, on_broken)
        self.translator = Translator(llama, self._translation_notice)
        self.wrong_tokens = WrongTokens()
        self.metrics = Metrics()
        self.sessions: set[Session] = set()
        self._gpu_memory: tuple[float, str | None] = (float("-inf"), None)
        self._watch: asyncio.Task[None] | None = None

    async def start(self) -> None:
        await self.recognizer.start()  # one after the other: loading both at once took ten times longer
        try:
            await self.translator.wake()
        except Exception as e:  # captions work without it, and every sentence to translate tries again
            log.error("no translation for now: %r", e)
        self._watch = asyncio.create_task(self._watch_invites())
        log.info("server %s ready on port %d", __version__, self.config.port)

    async def stop(self) -> None:
        if self._watch:
            self._watch.cancel()
        await self.recognizer.stop()
        await self.translator.stop()

    def _translation_notice(self, code: str) -> None:
        for session in self.sessions:
            if session.translating:
                session.emit({"type": "notice", "code": code, "what": "translation"})

    async def _watch_invites(self) -> None:
        """A revoked invite ends the connections made with it."""
        while True:
            await asyncio.sleep(CHECK_INVITES)
            self._reload_invites()
            for session in list(self.sessions):
                if not self.invites.allows(session.key):
                    log.info("client=%s: its invite was revoked", session.name)
                    session.close(CLOSE_AUTH, {"type": "error", "code": "auth", "message": "invite revoked"})

    def _reload_invites(self) -> None:
        try:
            self.invites.reload()
        except (ConfigError, OSError) as e:  # the ones we know stay valid
            log.error("invites not read again: %s", e)

    async def gpu_memory(self) -> str | None:
        """MiB in use on the first card, asked at most every 5 s however often a stranger calls /health."""
        if time.monotonic() - self._gpu_memory[0] > 5:
            self._gpu_memory = (time.monotonic(), self._gpu_memory[1])
            self._gpu_memory = (time.monotonic(), await asyncio.to_thread(_gpu_memory))
        return self._gpu_memory[1]

    # ---------------- a connection ----------------

    async def connection(self, ws: WebSocket) -> None:
        await ws.accept()
        address = ws.client.host if ws.client else "?"
        hello = await _hello(ws)
        if hello is None:
            await _close(ws, CLOSE_BAD_HELLO)
            return
        self._reload_invites()  # the invite may have been made a second ago
        key = self.invites.check(str(hello.get("token", "")))
        if key is None:
            log.info("refused a wrong token from %s", address)
            self.metrics.refused["token"] += 1
            await asyncio.sleep(self.wrong_tokens.wait(address))
            await _refuse(ws, CLOSE_AUTH, "auth", "invalid token")
            return
        if len(self.sessions) >= self.config.max_sessions:
            self.metrics.refused["full"] += 1
            await _refuse(ws, CLOSE_BUSY, "busy", "server is full")
            return
        # PC names can repeat, so the address goes with it. Only printable characters: the name is written to the log
        client = "".join(c for c in str(hello.get("client", "?"))[:40] if c.isprintable())
        session = Session(self.config, self.recognizer, self.translator, self.new_detector(), f"{client}@{address}", key, self.metrics)
        self.sessions.add(session)
        try:
            await self._serve(ws, session, hello)
        finally:
            session.end()
            self.sessions.discard(session)
            self.invites.seen(key)
            log.info("disconnect client=%s sessions=%d", session.name, len(self.sessions))

    async def _serve(self, ws: WebSocket, session: Session, hello: Message) -> None:
        self._set_mode(session, {"translate": True, **hello})  # apps before 1.0.3 do not send it and always want translation
        session.emit({"type": "ready", "server_version": __version__, "target": session.target.code})
        self.recognizer.warm_up()
        self.invites.seen(session.key)
        version = "".join(c for c in str(hello.get("app_version"))[:20] if c.isprintable())
        log.info(
            "connect client=%s invite=%s app=%s translate=%s sessions=%d",
            session.name,
            self.invites.name(session.key),
            version,
            session.translating,
            len(self.sessions),
        )
        tasks = [
            asyncio.create_task(work)
            for work in (self._receive(ws, session), _send(ws, session), session.translate(), session.closed.wait())
        ]
        try:
            done, _ = await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
            for task in done:
                if (error := task.exception()) and not isinstance(error, WebSocketDisconnect):
                    log.error("client=%s: connection ended by an error", session.name, exc_info=error)
        finally:
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)
        await _close(ws, session.close_code, session.close_message)

    async def _receive(self, ws: WebSocket, session: Session) -> None:
        while (message := await ws.receive())["type"] != "websocket.disconnect":
            if sound := message.get("bytes"):
                await session.feed(sound)
            elif (request := _json_object(message.get("text"))) and request.get("type") == "mode":
                self._set_mode(session, request)
                log.info("mode client=%s translate=%s target=%s", session.name, session.translating, session.target.code)

    def _set_mode(self, session: Session, request: Message) -> None:
        code = request.get("target")
        default = self.config.language  # may have its own name and style in the settings
        target = default if code == default.code else LANGUAGES.get(code) if isinstance(code, str) else None
        session.set_mode(bool(request.get("translate", session.translating)), target)

    # ---------------- plain requests ----------------

    async def health(self, _: Request) -> Response:
        """For monitoring. Open to everyone who reaches the port, so: numbers only, no names, addresses, paths or versions."""
        return JSONResponse(
            {
                "ok": self.recognizer.ready,
                "sessions": len(self.sessions),
                "asr_queue": self.recognizer.waiting,
                "asr_busy_pct": self.recognizer.busy_percent,
                "speech_model_on_gpu": self.recognizer.awake and self.config.speech_device == "cuda",
                "translation_model_awake": self.translator.awake,
                "gpu_mem_mib": await self.gpu_memory(),
            }
        )

    async def measured(self, request: Request) -> Response:
        """More than /health, so other PCs need an invite: its code is the bearer token."""
        address = request.client.host if request.client else "?"
        if address not in ("127.0.0.1", "::1"):
            self._reload_invites()
            token = request.headers.get("authorization", "").removeprefix("Bearer ").strip()
            code = decode(token)
            if self.invites.check(code["t"] if code else token) is None:
                await asyncio.sleep(self.wrong_tokens.wait(address))
                return Response("this needs an invite code as the bearer token", 401, {"WWW-Authenticate": "Bearer"})
        memory = await self.gpu_memory()
        return Response(
            self.metrics.text(
                [
                    ("up", "gauge", "1 while the speech model answers.", self.recognizer.ready),
                    ("connections", "gauge", "Apps connected now.", len(self.sessions)),
                    ("connections_limit", "gauge", "max_sessions in the settings.", self.config.max_sessions),
                    ("speech_queue", "gauge", "Sentences waiting for the speech model.", self.recognizer.waiting),
                    ("speech_busy_seconds_total", "counter", "Time the speech model worked.", self.recognizer.busy_seconds),
                    ("translation_model_awake", "gauge", "1 while the translation model is loaded.", self.translator.awake),
                    *(
                        [("gpu_memory_used_bytes", "gauge", "On the first NVIDIA card, by all programs.", int(memory) << 20)]
                        if memory and memory.isdigit()
                        else []
                    ),
                ]
            ),
            media_type="text/plain; version=0.0.4",
        )

    async def app_version(self, _: Request) -> Response:
        release = releases.published(self.config)
        return JSONResponse({"version": release.version, "sha256": release.sha256} if release else {"version": "0"})

    async def app_download(self, _: Request) -> Response:
        release = releases.published(self.config)
        if not release or not release.exe.is_file():
            return Response("no app is published", 404)
        return Download(release.exe, filename=releases.EXE)


def create_app(
    config: Config,
    *,
    engine: Engine | None = None,
    llama: LlamaServer | None = None,
    new_detector: Callable[[], Detector] = SileroVad,
    on_broken: Callable[[], None] = lambda: None,
) -> Starlette:
    """The web application. Nothing is loaded before it starts; tests pass their own engine, llama and detector."""
    server = Server(
        config,
        engine or WhisperEngine(config.speech_model, config.speech_device, config.speech_compute),
        llama or new_llama(config),
        new_detector,
        on_broken,
    )

    @contextlib.asynccontextmanager
    async def lifespan(_: Starlette) -> AsyncIterator[None]:
        try:
            await server.start()
            yield
        finally:
            await server.stop()

    app = Starlette(
        lifespan=lifespan,
        routes=[
            Route("/health", server.health),
            Route("/metrics", server.measured),
            Route("/app/version", server.app_version),
            Route("/app/download", server.app_download),
            WebSocketRoute("/ws", server.connection),
        ],
    )
    app.state.server = server
    return app


def new_llama(config: Config) -> LlamaServer:
    config.logs.mkdir(parents=True, exist_ok=True)
    return LlamaServer(
        config.resolve(config.llama_server),
        config.resolve(config.llm_model),
        config.logs / "llm.log",
        dll_dir=config.resolve(config.llama_dll_dir) if config.llama_dll_dir else None,
        device=config.llm_device,
        parallel=config.llm_parallel,
        port=config.llm_port,
        idle_sec=config.idle_unload_sec,
    )


class Download(FileResponse):
    """Ends when the other side takes nothing for a while: it is asleep or gone, and the file would stay open."""

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        async def send_in_time(message: MutableMapping[str, Any]) -> None:
            async with asyncio.timeout(DOWNLOAD_STALLS):
                await send(message)

        try:
            await super().__call__(scope, receive, send_in_time)
        except TimeoutError:  # the answer stays incomplete, so uvicorn closes the connection
            log.info("a download made no progress for %.0f s and was ended", DOWNLOAD_STALLS)


async def _hello(ws: WebSocket) -> Message | None:
    with contextlib.suppress(TimeoutError, WebSocketDisconnect):
        async with asyncio.timeout(HELLO_LIMIT):
            return _json_object((await ws.receive()).get("text"))
    return None


def _json_object(text: str | None) -> Message | None:
    if not text or len(text) > HELLO_BYTES:
        return None
    try:
        value = json.loads(text)
    except (ValueError, RecursionError):
        return None
    return value if isinstance(value, dict) else None


async def _send(ws: WebSocket, session: Session) -> None:
    while True:
        await ws.send_text(json.dumps(await session.next_message(), ensure_ascii=False))


async def _refuse(ws: WebSocket, code: int, kind: str, message: str) -> None:
    await _close(ws, code, {"type": "error", "code": kind, "message": message})


async def _close(ws: WebSocket, code: int, message: Message | None = None) -> None:
    """Says goodbye, but does not wait for a PC that is gone or does not read."""
    if ws.client_state is not WebSocketState.CONNECTED or ws.application_state is not WebSocketState.CONNECTED:
        return
    with contextlib.suppress(Exception):
        async with asyncio.timeout(5):
            if message:
                await ws.send_text(json.dumps(message))
            await ws.close(code)


def _gpu_memory() -> str | None:
    try:
        answer = subprocess.run(
            ["nvidia-smi", "--query-gpu=memory.used", "--format=csv,noheader,nounits"],
            capture_output=True,
            text=True,
            timeout=5,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
        return answer.stdout.split("\n")[0].strip() or None
    except (OSError, subprocess.SubprocessError):
        return None
