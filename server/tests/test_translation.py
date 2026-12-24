import asyncio
import os
import sys
from collections.abc import AsyncIterator, Callable
from pathlib import Path
from types import SimpleNamespace
from typing import Any

import pytest

from deskcaption_server import llama, translation
from deskcaption_server.languages import LANGUAGES, Language
from deskcaption_server.llama import LlamaError, LlamaServer
from deskcaption_server.translation import Translator, clean, request_body

from .conftest import FakeLlama

ASK: dict[str, Any] = {"messages": []}
PYTHON = getattr(sys, "_base_executable", sys.executable)  # in a virtual environment on Windows, python.exe starts another one


def test_the_request_for_gemma() -> None:
    body = request_body("gemma-4-E4B-it-Q4_K_M.gguf", "Rates fell.", "", LANGUAGES["ko"])
    system, user = body["messages"]
    assert system["content"].startswith(
        "Translate the user's text, a live speech transcript, into natural Korean. Use polite formal style (합니다체). Translate faithfully"
    )
    assert user["content"] == "Rates fell."
    assert body["chat_template_kwargs"] == {"enable_thinking": False}
    assert "Context, earlier" in request_body("gemma", "a", "b", LANGUAGES["ko"])["messages"][1]["content"]
    assert "  " not in request_body("gemma", "a", "", Language("xx", "Test"))["messages"][0]["content"]


def test_the_request_for_hy_mt_has_no_system_message_and_no_context() -> None:
    (message,) = request_body("Hy-MT3-1.8B-Q4_K_M.gguf", "Rates fell.", "Before.", LANGUAGES["de"])["messages"]
    assert message["role"] == "user"
    assert message["content"].endswith(
        "into German. Note that you should only output the translated result without any additional explanation:\n\nRates fell."
    )
    (message,) = request_body("Hy-MT3-1.8B-Q4_K_M.gguf", "Rates fell.", "Before.", LANGUAGES["ko"])["messages"]
    assert message["content"].endswith("[polite spoken Korean, sentences end in -습니다 or -요]:\n\nRates fell.")


@pytest.mark.parametrize(
    ("answer", "original", "text"),
    [
        (" Hallo\n Welt ", "Hello world", "Hallo Welt"),
        ("<think>hm</think>Hallo", "Hello", "Hallo"),
        ("<think>never ends", "Hello", ""),
        ('"Hallo"', "Hello", "Hallo"),
        ('"Hallo"', '"Hello"', '"Hallo"'),
    ],
)
def test_clean(answer: str, original: str, text: str) -> None:
    assert clean(answer, original) == text


async def test_sentences_share_one_attempt_to_wake_the_model() -> None:
    fake = FakeLlama()
    notices: list[str] = []
    fake.awake = False
    translator = Translator(fake, notices.append)  # type: ignore[arg-type]
    found = await asyncio.gather(*(translator.translate(t, "", LANGUAGES["ko"]) for t in "abc"))
    assert found == ["[a]", "[b]", "[c]"]
    assert notices == ["loading", "ready"]
    assert len(fake.bodies) == 4
    await translator.stop()


# ---------------- the program ----------------


@pytest.fixture
async def start(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> AsyncIterator[Callable[..., LlamaServer]]:
    """Makes a LlamaServer that runs our stand-in."""
    monkeypatch.setattr(llama, "build_number", lambda exe: 13368)
    monkeypatch.setattr(llama, "RETRY_AFTER", (0, 0))
    monkeypatch.setattr(llama, "PROBE", 0.1)
    made = []

    def make(behavior: str = "ok", **options: Any) -> LlamaServer:
        server = LlamaServer(Path(sys.executable), tmp_path / "model.gguf", tmp_path / "llm.log", **options)
        monkeypatch.setattr(
            server,
            "_command",
            lambda port: [
                PYTHON,
                "-I",
                "-S",
                str(Path(__file__).parent / "fake_llama_server.py"),
                "--port",
                str(port),
                str(tmp_path / "hung"),
                behavior,
            ],
        )
        made.append(server)
        return server

    yield make
    for server in made:
        await server.stop()
        assert not server.proc or server.proc.poll() is not None


async def pid(server: LlamaServer, **more: Any) -> int:
    return int((await server.post({**ASK, **more}))["choices"][0]["message"]["content"])


async def test_it_starts_when_needed_and_answers(start: Callable[..., LlamaServer]) -> None:
    server = start()
    assert not server.awake
    assert await pid(server) == await pid(server) == server.proc.pid  # type: ignore[union-attr]
    assert server.awake


async def test_it_is_replaced_when_it_dies(start: Callable[..., LlamaServer], tmp_path: Path) -> None:
    server = start()
    first = await pid(server)
    server.proc.kill()  # type: ignore[union-attr]
    server.proc.wait()  # type: ignore[union-attr]
    assert not server.awake
    assert await pid(server) != first
    assert (tmp_path / "llm.previous.log").exists()


async def test_a_request_that_kills_it_is_given_up_and_the_next_one_works(start: Callable[..., LlamaServer]) -> None:
    server = start()
    with pytest.raises(LlamaError):
        await pid(server, die=True)
    assert await pid(server)


async def test_it_is_replaced_when_it_only_answers_errors(start: Callable[..., LlamaServer]) -> None:
    server = start("errors")
    first = await pid(server)
    with pytest.raises(LlamaError):  # asked twice, then the program is ended
        await pid(server)
    assert await pid(server) != first


@pytest.mark.parametrize("asleep", [True, False])
async def test_it_is_replaced_when_it_gives_no_answer(
    start: Callable[..., LlamaServer], monkeypatch: pytest.MonkeyPatch, asleep: bool
) -> None:
    """With the limits of a real server the sentence itself may be too late, but the next one works."""
    monkeypatch.setattr(llama, "ANSWER_LIMIT", 0.3)
    monkeypatch.setattr(translation, "WAKE_LIMIT", 0.3)
    server = start("hangs", idle_sec=600)
    await server.ready()
    first = server.proc
    if asleep:
        server._last_used -= 601
    translator = Translator(server)
    assert int(await translator.translate("a", "", LANGUAGES["ko"])) == server.proc.pid  # type: ignore[union-attr]
    assert server.proc is not first


async def test_a_model_that_wakes_slowly_is_not_a_program_that_hangs(
    start: Callable[..., LlamaServer], monkeypatch: pytest.MonkeyPatch
) -> None:
    """5 GB from a hard disk take longer than any answer. Ending the program made it start from the beginning again."""
    monkeypatch.setattr(llama, "ANSWER_LIMIT", 0.3)
    server = start("slow", idle_sec=600)
    await server.ready()
    first = server.proc
    server._last_used -= 601
    assert int(await Translator(server).translate("a", "", LANGUAGES["ko"])) == first.pid  # type: ignore[union-attr]
    assert server.proc is first


async def test_a_sentence_is_given_up_before_the_model(start: Callable[..., LlamaServer], monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(translation, "READY_LIMIT", 0.3)
    server = start("slow", idle_sec=600)
    await server.ready()
    first = server.proc
    server._last_used -= 601
    translator = Translator(server)
    with pytest.raises(TimeoutError):
        await translator.translate("a", "", LANGUAGES["ko"])
    await translator.wake()
    assert int(await translator.translate("b", "", LANGUAGES["ko"])) == first.pid  # type: ignore[union-attr]


def test_the_limits_fit_together() -> None:
    assert llama.ANSWER_LIMIT < llama.WAKE_LIMIT < llama.LOAD_LIMIT  # or a program that hangs when it wakes would never be replaced


async def test_a_refused_request_does_not_restart_it(start: Callable[..., LlamaServer]) -> None:
    server = start()
    first = await pid(server)
    with pytest.raises(LlamaError, match="400"):
        await pid(server, bad=True)
    assert await pid(server) == first


async def test_a_program_that_ends_at_once_is_tried_again_and_reported(
    start: Callable[..., LlamaServer], caplog: pytest.LogCaptureFixture
) -> None:
    server = start("crash")
    waiting = asyncio.create_task(server.ready())
    while server._starts_failed < 2:
        await asyncio.sleep(0.01)
    waiting.cancel()
    assert "exit code 7" in caplog.text
    with pytest.raises(LlamaError, match="exit code 7"):
        await start("crash").ready(once=True)


async def test_a_log_file_open_in_another_program_does_not_stop_it(start: Callable[..., LlamaServer]) -> None:
    server = start()
    server.log_file.write_text("the last crash\n")
    with open(server.log_file):  # Windows refuses to rename it now
        assert await pid(server)
    kept = [f for f in server.log_file.parent.glob("*.log") if "the last crash" in f.read_text()]
    assert len(kept) == 1


async def test_another_program_on_the_port_is_not_ours(start: Callable[..., LlamaServer], caplog: pytest.LogCaptureFixture) -> None:
    server = start("other")
    with pytest.raises(TimeoutError):
        async with asyncio.timeout(1):
            await server.ready()
    assert "already uses the port" in caplog.text


async def test_it_counts_as_asleep_after_the_idle_time(start: Callable[..., LlamaServer]) -> None:
    server = start(idle_sec=600)
    await pid(server)
    assert server.awake
    server._last_used -= 601
    assert not server.awake
    assert server.running
    server.device = "none"  # on the processor it never unloads the model
    assert server.awake
    server.device, server._build = "", 12339  # nor do builds that cannot do it safely
    assert server.awake


def test_the_command(tmp_path: Path) -> None:
    server = LlamaServer(Path("llama-server"), Path("m.gguf"), tmp_path / "llm.log", idle_sec=600)
    server._build = 13368
    command = " ".join(server._command(5000))
    for part in (
        "--host 127.0.0.1 --port 5000",
        "-np 6 -c 12288",
        "--no-ui --no-slots --offline --cors-origins localhost -cram 0",
        "--sleep-idle-seconds 600",
        "-ngl 99",
    ):
        assert part in command
    server._build = 12339  # sleeping can crash here
    assert "--sleep-idle-seconds" not in server._command(5000)
    server.device = "none"
    server._build = 13368
    assert "--device none -ngl 0" in " ".join(server._command(5000))
    assert "--sleep-idle-seconds" not in server._command(5000)
    server.device = "CUDA0"
    assert "--device CUDA0 -sm none" in " ".join(server._command(5000))


@pytest.mark.parametrize(
    ("said", "build"),
    [
        ("version: 1.2.0-dev (build 13368, commit 7b923e60a)\nbuilt with Clang", 13368),
        ("version: 8123 (0123456)", 8123),
        ("ollama version is 0.12", 0),
        ("", 0),
    ],
)
def test_build_number(monkeypatch: pytest.MonkeyPatch, said: str, build: int) -> None:
    monkeypatch.setattr("subprocess.run", lambda *a, **k: SimpleNamespace(stdout="", stderr=said))
    assert llama.build_number(Path("llama-server")) == build


def test_build_number_of_nothing(tmp_path: Path) -> None:
    assert llama.build_number(tmp_path / "missing.exe") == 0


def test_settings_of_another_llama_cpp_are_not_passed_on(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("LLAMA_ARG_HOST", "0.0.0.0")
    monkeypatch.setenv("GGML_BACKEND_PATH", "x")
    environment = llama._environment(Path("dlls"))
    assert not {"LLAMA_ARG_HOST", "GGML_BACKEND_PATH"} & set(environment)
    assert environment["PATH"].split(os.pathsep)[0] == "dlls"
