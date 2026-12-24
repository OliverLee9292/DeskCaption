import contextlib
import threading
from concurrent.futures import CancelledError
from pathlib import Path
from typing import Any

import numpy as np
import pytest
from starlette.testclient import TestClient, WebSocketTestSession

from deskcaption_server import certificates, hardware, messages, selftest
from deskcaption_server.app import Server, create_app
from deskcaption_server.audio import RATE
from deskcaption_server.config import Config
from deskcaption_server.speech import Transcript


@pytest.fixture(autouse=True)
def english() -> None:
    messages.use("en")


HELLO = {"type": "hello", "token": "shared", "client": "PC-1", "app_version": "1.0.11", "translate": True}


def speech(seconds: float) -> bytes:
    return np.full(int(seconds * RATE), 8000, "<i2").tobytes()


def silence(seconds: float) -> bytes:
    return bytes(2 * int(seconds * RATE))


class LoudIsSpeech:
    """Stands in for Silero VAD."""

    def __call__(self, window: Any) -> float:
        return 0.9 if abs(window).mean() > 0.1 else 0.01


class FakeEngine:
    can_park, limit = True, 10.0

    def __init__(self) -> None:
        self.answers: list[Transcript | Exception] = []  # for finished sentences, in order; then "Sentence N."
        self.calls: list[tuple[float, str | None, bool]] = []  # seconds of sound, language, careful
        self.events: list[str] = []
        self.gate = threading.Event()  # closed: recognition hangs
        self.gate.set()

    def load(self) -> None:
        self.events.append("load")

    def park(self) -> None:
        self.events.append("park")

    def resume(self) -> None:
        self.events.append("resume")

    def transcribe(self, audio: Any, language: str | None, careful: bool) -> Transcript:
        self.calls.append((round(len(audio) / RATE, 1), language, careful))
        self.gate.wait(10)
        if not careful:
            return Transcript("so far", language or "en")
        answer = self.answers.pop(0) if self.answers else Transcript(f"Sentence {len(self.calls)}.", language or "en")
        if isinstance(answer, Exception):
            raise answer
        return answer


class FakeLlama:
    """Stands in for LlamaServer. It answers with the text in brackets."""

    model, parallel, log_file, answer_limit = Path("gemma.gguf"), 2, Path("llm.log"), 1.0

    def __init__(self) -> None:
        self.awake = True
        self.bodies: list[dict[str, Any]] = []
        self.problem: Exception | None = None
        self.stopped = False

    async def ready(self, once: bool = False) -> None:
        pass

    async def post(self, body: dict[str, Any], limit: float = 0) -> dict[str, Any]:
        if self.problem:
            raise self.problem
        self.awake = True
        self.bodies.append(body)
        return {"choices": [{"message": {"content": f"[{body['messages'][-1]['content']}]"}}]}

    async def stop(self) -> None:
        self.stopped = True


class Client(TestClient):
    """Opens connections and closes the ones a test left open."""

    def open(self) -> WebSocketTestSession:
        ws = self.websocket_connect("/ws")
        ws.__enter__()
        self.opened = [*getattr(self, "opened", []), ws]
        return ws

    def hello(self, **changes: Any) -> WebSocketTestSession:
        ws = self.open()
        ws.send_json({**HELLO, **changes})
        return ws

    def ready(self, **changes: Any) -> WebSocketTestSession:
        ws = self.hello(**changes)
        assert ws.receive_json()["type"] == "ready"
        return ws

    @property
    def server(self) -> Server:
        server: Server = self.app.state.server  # type: ignore[attr-defined]
        return server

    def __exit__(self, *error: Any) -> None:
        for ws in getattr(self, "opened", []):
            with contextlib.suppress(CancelledError):  # the test client cancels a connection that is still saying goodbye
                ws.__exit__(None, None, None)
        super().__exit__(*error)


@pytest.fixture(autouse=True)
def this_pc_does_not_matter(monkeypatch: pytest.MonkeyPatch) -> None:
    """No test may depend on the PC it runs on."""
    monkeypatch.setattr(hardware, "read_gpu", lambda *_: None)
    monkeypatch.setattr("deskcaption_server.app._gpu_memory", lambda: "123")
    monkeypatch.setattr("deskcaption_server.app.CHECK_INVITES", 0.02)
    ask = selftest._certificate_on_port  # a real server may be running on this PC, and tests must leave it alone
    monkeypatch.setattr(selftest, "_certificate_on_port", lambda config: "" if config.port in (Config.port, 18444) else ask(config))
    for name in ("DESKCAPTION_CONFIG", "HF_ENDPOINT", "HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY"):
        monkeypatch.delenv(name, raising=False)


@pytest.fixture(scope="session")
def certificate(tmp_path_factory: pytest.TempPathFactory) -> Path:
    folder = tmp_path_factory.mktemp("certs")
    certificates.create("127.0.0.1", folder / "server.crt", folder / "server.key")
    return folder


@pytest.fixture
def config(tmp_path: Path, certificate: Path) -> Config:
    """A configured server with the shared token of 1.x."""
    c = Config(path=tmp_path / "config.json").save(host_ip="127.0.0.1", token="shared", bind="127.0.0.1", interim_sec=0)
    c.certificate.parent.mkdir()
    for file in certificate.iterdir():
        (c.certificate.parent / file.name).write_bytes(file.read_bytes())
    return c


@pytest.fixture
def engine() -> FakeEngine:
    return FakeEngine()


@pytest.fixture
def llama() -> FakeLlama:
    return FakeLlama()


@pytest.fixture
def client(config: Config, engine: FakeEngine, llama: FakeLlama) -> Any:
    app = create_app(config, engine=engine, llama=llama, new_detector=LoudIsSpeech)  # type: ignore[arg-type]
    with Client(app) as c:
        yield c
