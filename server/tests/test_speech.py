import asyncio
import time
from collections.abc import AsyncIterator, Callable
from types import SimpleNamespace
from typing import Any

import numpy as np
import pytest

from deskcaption_server import speech
from deskcaption_server.audio import RATE
from deskcaption_server.speech import Recognizer, Transcript, WhisperEngine, clean

from .conftest import FakeEngine


@pytest.mark.parametrize(
    ("heard", "seconds", "kept"),
    [
        ("  Hello   there. ", 3, "Hello there."),
        ("[Music]", 5, ""),
        ("(applause)", 5, ""),
        ("♪ la la", 5, ""),
        ("*sighs*", 5, ""),
        ("Prices (in dollars) rose.", 5, "Prices (in dollars) rose."),
        ("Thank you.", 1, ""),
        ("Thank you.", 3, "Thank you."),
        ("시청해주셔서 감사합니다.", 1.5, ""),
        ("...", 1, ""),
        ("I see I see I see I see I see it.", 5, "I see it."),
        ("no no no", 5, "no no no"),
        ("very very very very good", 5, "very good"),
        ("자막 제공 및 자막을 사용하였습니다.", 5, ""),
        ("Subtitles by the community", 5, ""),
        ("字幕由志愿者提供", 5, ""),
        ("The book was translated by Kim.", 5, "The book was translated by Kim."),
        ("아아아아아아아아아아", 5, "아아아"),
        ("很好很好很好很好很好", 5, "很好"),
        ("It cost 1000000000 won.", 5, "It cost 1000000000 won."),
    ],
)
def test_clean(heard: str, seconds: float, kept: str) -> None:
    assert clean(heard, seconds) == kept


class Bench:
    """A recognizer with a clock that the test moves."""

    def __init__(self) -> None:
        self.engine = FakeEngine()
        self.now = 100.0
        self.broken = 0
        self.results: list[tuple[str, Transcript | None]] = []
        self.recognizer = Recognizer(self.engine, 600, self._broke, lambda: self.now)

    def _broke(self) -> None:
        self.broken += 1

    def say(self, name: str, seconds: float = 2, language: str | None = "en", owner: str = "pc", live: bool = False) -> None:
        submit = self.recognizer.submit_live if live else self.recognizer.submit_final
        submit(owner, np.zeros(int(seconds * RATE), np.float32), language, lambda result: self.results.append((name, result)))

    async def until(self, condition: Callable[[], bool]) -> None:
        async with asyncio.timeout(5):
            while not condition():
                await asyncio.sleep(0.005)

    async def hold(self) -> None:
        """The engine is busy with a sentence until gate.set()."""
        self.engine.gate.clear()
        self.say("held")
        await self.until(lambda: len(self.engine.calls) == 1)


@pytest.fixture
async def bench(monkeypatch: pytest.MonkeyPatch) -> AsyncIterator[Bench]:
    monkeypatch.setattr(speech, "IDLE_CHECK", 0.01)
    b = Bench()
    await b.recognizer.start()
    yield b
    b.engine.gate.set()
    await b.recognizer.stop()


async def test_finished_sentences_go_before_live_lines(bench: Bench) -> None:
    await bench.hold()
    bench.say("live", owner="other", live=True)
    bench.say("final 1")
    bench.say("final 2", owner="third")
    bench.engine.gate.set()
    await bench.until(lambda: len(bench.results) == 4)
    assert [name for name, _ in bench.results] == ["held", "final 1", "final 2", "live"]


async def test_one_live_line_waits_per_pc_and_a_finished_sentence_replaces_it(bench: Bench) -> None:
    await bench.hold()
    bench.say("live 1", live=True)
    bench.say("live 2", live=True)
    assert bench.recognizer.waiting == 1
    bench.say("final")
    bench.engine.gate.set()
    await bench.until(lambda: len(bench.results) == 2)
    assert [name for name, _ in bench.results] == ["held", "final"]


async def test_live_lines_stop_when_sentences_wait_and_come_back_later(bench: Bench) -> None:
    await bench.hold()
    bench.say("late")
    bench.now += 3
    bench.say("live", owner="other", live=True)
    bench.engine.gate.set()
    await bench.until(lambda: len(bench.results) == 2)
    bench.say("live", live=True)
    await asyncio.sleep(0.02)
    assert len(bench.results) == 2
    bench.now += 21
    bench.say("live", live=True)
    await bench.until(lambda: len(bench.results) == 3)


async def test_far_behind_sentences_of_one_pc_are_recognized_together_and_faster(bench: Bench) -> None:
    await bench.hold()
    for i in range(3):
        bench.say(f"mine {i}", 10)
    bench.say("other", 10, owner="other")
    bench.now += 6
    bench.engine.gate.set()
    await bench.until(lambda: len(bench.results) == 5)
    assert bench.engine.calls[1:] == [(20.0, "en", False), (10.0, "en", False), (10.0, "en", False)]
    joined = dict(bench.results)
    assert joined["mine 0"] and joined["mine 0"].text
    assert joined["mine 1"] and not joined["mine 1"].text  # its words are in the first one


async def test_the_queue_of_a_pc_is_limited_and_the_oldest_is_dropped(bench: Bench) -> None:
    await bench.hold()
    for i in range(8):
        bench.say(f"s{i}", 10)
    assert bench.results[:2] == [("s0", None), ("s1", None)]
    assert bench.recognizer.dropped == 2
    assert sum(job.seconds for job in bench.recognizer.finals) <= 60


async def test_a_pc_that_left_costs_nothing(bench: Bench) -> None:
    await bench.hold()
    bench.say("gone")
    bench.say("live", owner="gone too", live=True)
    bench.recognizer.forget("pc")
    bench.recognizer.forget("gone too")
    assert bench.recognizer.waiting == 0


async def test_one_failure_is_told_and_five_in_a_row_end_the_server(bench: Bench) -> None:
    bench.engine.answers = [RuntimeError("no memory")]
    bench.say("bad")
    bench.say("good")
    await bench.until(lambda: len(bench.results) == 2)
    assert bench.results[0] == ("bad", None)
    assert bench.results[1][1]
    assert bench.broken == 0

    bench.engine.answers = [RuntimeError("CUDA failed")] * 5
    for i in range(5):
        bench.say(f"b{i}")
    await bench.until(lambda: bench.broken == 1)
    assert not bench.recognizer.ready


async def test_a_call_that_never_returns_ends_the_server(bench: Bench) -> None:
    bench.engine.limit = 0.05
    await bench.hold()
    bench.now += 10
    assert bench.recognizer.busy_percent == 100  # a job in progress counts
    await bench.until(lambda: bench.broken == 1)
    assert not bench.recognizer.ready


async def test_a_model_that_never_leaves_the_card_ends_the_server(bench: Bench, monkeypatch: pytest.MonkeyPatch) -> None:
    bench.engine.limit = 0.05
    monkeypatch.setattr(bench.engine, "park", lambda: time.sleep(0.3))
    bench.now += 601
    await bench.until(lambda: bench.broken == 1)


async def test_a_model_that_comes_back_slowly_does_not_end_the_server(bench: Bench, monkeypatch: pytest.MonkeyPatch) -> None:
    """Windows may have moved it from memory to a hard disk. That takes longer than any sentence."""
    bench.engine.limit = 0.2
    monkeypatch.setattr(bench.engine, "resume", lambda: time.sleep(0.35))
    bench.now += 601
    await bench.until(lambda: not bench.recognizer.awake)
    bench.say("after the pause")
    await bench.until(lambda: len(bench.results) == 1)
    assert bench.results[0][1]
    assert bench.broken == 0


async def test_a_model_that_cannot_leave_the_card_stays_in_use(bench: Bench, monkeypatch: pytest.MonkeyPatch) -> None:
    def fail() -> None:
        raise RuntimeError("no memory")

    monkeypatch.setattr(bench.engine, "park", fail)
    bench.now += 601
    await asyncio.sleep(0.05)
    bench.say("still here")
    await bench.until(lambda: len(bench.results) == 1)
    assert bench.results[0][1] and not bench.broken


async def test_a_receiver_that_fails_does_not_stop_the_worker(bench: Bench) -> None:
    def fail(result: Transcript | None) -> None:
        raise RuntimeError("closed")

    bench.recognizer.submit_final("pc", np.zeros(RATE, np.float32), None, fail)
    bench.say("next")
    await bench.until(lambda: len(bench.results) == 1)


async def test_the_model_leaves_the_card_when_idle_and_comes_back(bench: Bench) -> None:
    await asyncio.sleep(0.05)
    assert bench.recognizer.awake
    bench.now += 601
    await bench.until(lambda: not bench.recognizer.awake)
    bench.recognizer.warm_up()
    await bench.until(lambda: bench.recognizer.awake)
    assert bench.engine.events == ["load", "park", "resume"]


async def test_a_model_that_cannot_come_back_is_tried_again(bench: Bench, monkeypatch: pytest.MonkeyPatch) -> None:
    bench.now += 601
    await bench.until(lambda: not bench.recognizer.awake)
    resume = bench.engine.resume
    problems = [RuntimeError("no memory")]

    def fail_once() -> None:
        if problems:
            raise problems.pop()
        resume()

    monkeypatch.setattr(bench.engine, "resume", fail_once)
    bench.say("lost")
    bench.say("found")
    await bench.until(lambda: len(bench.results) == 2)
    assert bench.results[0] == ("lost", None)
    assert bench.results[1][1]


def test_whisper_engine(monkeypatch: pytest.MonkeyPatch, tmp_path: object) -> None:
    """The options we give to faster-whisper, and what we make of its answer."""
    asked: list[Any] = []

    class Model:
        def __init__(self, name: str, **options: object) -> None:
            self.model = SimpleNamespace(
                unload_model=lambda to_cpu: asked.append("park"), load_model=lambda keep_cache: asked.append("resume")
            )
            self.silent = False
            asked.append((name, options["device"], options["compute_type"]))

        def transcribe(self, audio: object, **options: object) -> tuple[object, object]:
            asked.append(options)
            part = SimpleNamespace(text=" Hello. ", no_speech_prob=0.9 if self.silent else 0.1, avg_logprob=-1.5)
            return iter([part, part]), SimpleNamespace(language="en", language_probability=0.9)

    monkeypatch.setattr("faster_whisper.WhisperModel", Model)
    monkeypatch.setattr(speech, "load_cublas", lambda: asked.append("cublas"))
    e = WhisperEngine(str(tmp_path))
    e.load()
    assert asked[:2] == ["cublas", (str(tmp_path), "cuda", "float16")]
    sound = np.zeros(3 * RATE, np.float32)
    assert e.transcribe(sound, None, True) == Transcript("Hello. Hello.", "en", 0.9)
    assert asked[-1]["beam_size"] == 5
    e.transcribe(sound, "en", False)
    assert (asked[-1]["beam_size"], asked[-1]["temperature"]) == (1, 0.0)
    e.model.silent = True
    assert e.transcribe(sound, None, True).text == ""
    e.park()
    e.resume()
    assert asked[-2:] == ["park", "resume"]
    assert WhisperEngine("x", "cpu").compute == "int8"
    assert WhisperEngine("x", "cpu").limit > WhisperEngine("x").limit >= 60


@pytest.mark.parametrize(("sure", "kept"), [(-0.14, "It is all here."), (-0.9, "")])
def test_a_sentence_the_careful_way_loses_is_heard_the_quick_way(sure: float, kept: str) -> None:
    """Seen with a clear sentence of 12 seconds: the comparison of five versions ended with nothing, every time."""

    def transcribe(audio: object, beam_size: int, **options: object) -> tuple[object, object]:
        part = SimpleNamespace(text=" It is all here.", no_speech_prob=0.0, avg_logprob=sure)
        return iter([] if beam_size > 1 else [part]), SimpleNamespace(language="en", language_probability=0.9)

    engine = WhisperEngine("x")
    engine.model = SimpleNamespace(transcribe=transcribe)
    assert engine.transcribe(np.zeros(3 * RATE, np.float32), None, True).text == kept


def test_cublas_is_loaded_from_nvidias_package(monkeypatch: pytest.MonkeyPatch, tmp_path: object) -> None:
    import ctypes
    import os
    from pathlib import Path

    folder = Path(str(tmp_path)) / "cublas" / ("bin" if os.name == "nt" else "lib")
    folder.mkdir(parents=True)
    names = ["cublasLt64_12.dll", "cublas64_12.dll"] if os.name == "nt" else ["libcublasLt.so.12", "libcublas.so.12"]
    for name in names:
        (folder / name).touch()
    loaded: list[str] = []
    monkeypatch.setattr(ctypes, "CDLL", lambda path, mode: loaded.append(Path(path).name))
    monkeypatch.setattr("importlib.util.find_spec", lambda name: SimpleNamespace(submodule_search_locations=[str(tmp_path)]))
    speech.load_cublas()
    assert loaded == names
    monkeypatch.setattr("importlib.util.find_spec", lambda name: None)
    speech.load_cublas()
    assert loaded == names
