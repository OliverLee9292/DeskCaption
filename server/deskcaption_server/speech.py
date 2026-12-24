"""Speech recognition: Whisper, one job at a time for all PCs, and what happens when there is more to do than time."""

import asyncio
import contextlib
import importlib.util
import logging
import os
import re
import time
from collections import deque
from collections.abc import Callable, Hashable
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Any, Protocol, TypeVar

import numpy as np

from .audio import RATE, Samples

log = logging.getLogger("deskcaption")
T = TypeVar("T")


@dataclass(frozen=True)
class Transcript:
    text: str
    language: str  # Whisper code
    probability: float = 1.0  # of the language


class Engine(Protocol):
    can_park: bool  # it can leave the graphics card while nobody needs it
    limit: float  # seconds after which a call counts as stuck

    def load(self) -> None: ...
    def transcribe(self, audio: Samples, language: str | None, careful: bool) -> Transcript: ...
    def park(self) -> None: ...
    def resume(self) -> None: ...


# ---------------- what Whisper writes when nobody speaks; the app applies the same rules (TextRules.cs) ----------------

_SOUND_TAG = re.compile(r"(\[[^\]]*\]|\([^)]*\)|（[^）]*）|【[^】]*】|\*[^*]*\*|[♪♫].*)\s*\.?")
_GHOST = re.compile(
    r"\.+|…|you|bye\.|thank you( so much)?\.|thanks for watching[.!]|thank you for watching[.!]|"
    r"시청해 ?주셔서 감사합니다\.?|구독과 좋아요.*|MBC 뉴스 \S+입니다\.?|"
    r"ご視聴ありがとうございました。?|字幕by\S+|请不吝点赞.*",
    re.IGNORECASE,
)
# Credits from subtitle files. Most count only at the start: people do say "the book was translated by Kim".
_CREDIT = re.compile(
    r"amara\.org|(자막|字幕)\s*by|^((\w+ )?(subtitles?|captions?|transcription)|transcribed|translated) by\b.{0,40}$|"
    r"^(한글|한국어|영어)?\s*자막\s*(제공|제작|협찬)|^(中文|日本語)?\s*字幕\s*(由|提供|製作|制作)",
    re.IGNORECASE,
)
# Loops inside one word, which is how they look in languages without spaces. Numbers may repeat.
_SAME_LETTER = re.compile(r"([^\d\s.])\1{7,}")
_SAME_SYLLABLES = re.compile(r"([^\d\s]{2,12}?)\1{3,}")


def clean(text: str, seconds: float) -> str:
    """Removes sound tags ("[Music]"), subtitle credits, endless repetition, and phrases Whisper invents, those only on short
    audio: people do say "thank you"."""
    text = " ".join(text.split())
    if _SOUND_TAG.fullmatch(text) or (len(text) < 80 and _CREDIT.search(text)) or (seconds < 2 and _GHOST.fullmatch(text)):
        return ""
    return _collapse_repeats(_SAME_SYLLABLES.sub(r"\1", _SAME_LETTER.sub(r"\1\1\1", text)))


def _collapse_repeats(text: str) -> str:
    """A decoder loop, "I see I see I see I see", becomes "I see". Up to three repeats are left alone."""
    words = text.split(" ")
    lower = [w.lower() for w in words]
    for n in range(1, min(8, len(words) // 4) + 1):
        for start in range(len(words) - 4 * n + 1):
            part, end = lower[start : start + n], start + n
            while lower[end : end + n] == part:
                end += n
            if end - start >= 4 * n:
                return _collapse_repeats(" ".join(words[: start + n] + words[end:]))
    return text


# ---------------- Whisper ----------------


SURE = -0.5  # mean log probability of the words; clear speech has about -0.2


class WhisperEngine:
    def __init__(self, model: str, device: str = "cuda", compute: str = "") -> None:
        self.model_name, self.device = model, device
        self.compute = compute or ("float16" if device == "cuda" else "int8")
        self.can_park = device == "cuda"
        self.limit = 60.0 if device == "cuda" else 300.0
        self.model: Any = None

    def load(self) -> None:
        if Path(self.model_name).is_dir():
            os.environ["HF_HUB_OFFLINE"] = "1"  # never ask the Hugging Face Hub about a model that is here
        if self.device == "cuda":
            load_cublas()
        from faster_whisper import WhisperModel

        self.model = WhisperModel(self.model_name, device=self.device, compute_type=self.compute, cpu_threads=min(8, os.cpu_count() or 4))
        self.model.transcribe(np.zeros(RATE, np.float32), language="en")  # the first run compiles and allocates

    def transcribe(self, audio: Samples, language: str | None, careful: bool) -> Transcript:
        options = {"language": language, "vad_filter": False, "condition_on_previous_text": False}
        quick = {"beam_size": 1, "temperature": 0.0}  # without retries at other temperatures
        parts, info = self.model.transcribe(audio, **options, **({"beam_size": 5} if careful else quick))
        parts = list(parts)
        if careful and not parts:  # comparing five versions can end with none of them for a sentence that the quick way hears well
            parts, info = self.model.transcribe(audio, **options, **quick)
            parts = [p for p in parts if p.avg_logprob > SURE]
        silent = parts and all(p.no_speech_prob > 0.6 and p.avg_logprob < -1.0 for p in parts)
        text = "" if silent else clean(" ".join(p.text for p in parts), len(audio) / RATE)
        return Transcript(text, info.language, info.language_probability)

    def park(self) -> None:
        self.model.model.unload_model(to_cpu=True)

    def resume(self) -> None:
        self.model.model.load_model(keep_cache=True)


def load_cublas() -> None:
    """CTranslate2 looks for cuBLAS by name when it first needs it. Loading NVIDIA's package first makes that work without
    changing PATH. Without the package, the system's own copy is used if there is one."""
    import ctypes

    found = importlib.util.find_spec("nvidia")
    folders = [Path(p) / "cublas" for p in (found.submodule_search_locations or [])] if found else []
    pattern = "bin/cublas{}64_12.dll" if os.name == "nt" else "lib/libcublas{}.so.12"
    for folder in folders:
        for part in ("Lt", ""):  # cuBLAS needs cuBLASLt
            library = folder / pattern.format(part)
            if library.exists():
                ctypes.CDLL(str(library), mode=ctypes.RTLD_GLOBAL)


# ---------------- one worker for all PCs ----------------

LATE, VERY_LATE = 2.0, 5.0  # seconds the oldest finished sentence waits before live lines stop / before quality is traded for speed
CALM = 20.0  # seconds without delay until live lines come back
MOST_WAITING = 60.0  # seconds of sound waiting per PC; older sentences are dropped
LONGEST_PASS = 28.0  # Whisper takes as long for 28 s as for 2 s, so waiting sentences are joined up to this
FAILURES = 5  # in a row: the graphics driver has most likely lost the card, and only a new process gets it back
IDLE_CHECK = 15.0  # seconds


@dataclass(eq=False)
class Job:
    owner: Hashable
    audio: Samples
    language: str | None
    done: Callable[[Transcript | None], None]  # None: this sentence was dropped or failed
    created: float
    joined: list["Job"] = field(default_factory=list)

    @property
    def seconds(self) -> float:
        return len(self.audio) / RATE


def _tell(job: Job, result: Transcript | None) -> None:
    try:
        job.done(result)
    except Exception:  # one PC's trouble must not stop the worker for all
        log.exception("could not hand over a result")


class StuckError(Exception):
    """The engine does not come back from a call. Python cannot end the thread, so the process has to go."""


class Recognizer:
    """Runs on the event loop and gives the engine one job at a time in a thread. Finished sentences always go first. The
    sentence in progress (live line) is only looked at when no finished one waits, and at most half of the time is spent on it."""

    def __init__(
        self, engine: Engine, idle_sec: float = 0, on_broken: Callable[[], None] = lambda: None, clock: Callable[[], float] = time.monotonic
    ) -> None:
        self.engine, self.idle_sec, self.on_broken, self.clock = engine, idle_sec, on_broken, clock
        self.ready = False  # loaded, and not given up
        self.awake = False  # on the graphics card (or in use on the processor)
        self.dropped = 0
        self.finals: deque[Job] = deque()
        self.live: dict[Hashable, Job] = {}
        self._busy_sec, self._started = 0.0, clock()
        self._job_began: float | None = None
        self._last_used = clock()
        self._live_cost = 0.0  # seconds one look at a live line takes, smoothed
        self._last_live: dict[Hashable, float] = {}
        self._behind_until = 0.0
        self._failed = 0
        self._running: Hashable = None  # owner of the live job in the engine
        self._something = asyncio.Event()
        self._thread = ThreadPoolExecutor(1, "speech")
        self._task: asyncio.Task[None] | None = None

    async def start(self) -> None:
        begun = self.clock()
        await self._in_thread(self.engine.load, None)  # a slow disk may take minutes
        self.ready = self.awake = True
        log.info("speech model loaded in %.1f s", self.clock() - begun)
        self._started = self._last_used = self.clock()
        self._task = asyncio.create_task(self._work())

    async def stop(self) -> None:
        if self._task:
            self._task.cancel()
            await asyncio.wait([self._task])
        self.ready = False
        self._thread.shutdown(wait=False, cancel_futures=True)

    @property
    def waiting(self) -> int:
        return len(self.finals) + len(self.live)

    @property
    def busy_seconds(self) -> float:
        return self._busy_sec + (self.clock() - self._job_began if self._job_began is not None else 0.0)

    @property
    def busy_percent(self) -> float:
        return round(100 * self.busy_seconds / max(self.clock() - self._started, 0.001), 1)

    def submit_final(self, owner: Hashable, audio: Samples, language: str | None, done: Callable[[Transcript | None], None]) -> None:
        self.live.pop(owner, None)  # the live line is out of date now
        self.finals.append(Job(owner, audio, language, done, self.clock()))
        mine = [job for job in self.finals if job.owner is owner]
        while len(mine) > 1 and sum(job.seconds for job in mine) > MOST_WAITING:
            oldest = mine.pop(0)
            self.finals.remove(oldest)
            self.dropped += 1
            _tell(oldest, None)
        self._something.set()

    def submit_live(self, owner: Hashable, audio: Samples, language: str | None, done: Callable[[Transcript | None], None]) -> None:
        """Does nothing when there is no time for it; the next look at the same sentence comes about a second later."""
        now = self.clock()
        speakers = {owner, *(o for o, t in self._last_live.items() if now - t < 10)}
        too_soon = now - self._last_live.get(owner, float("-inf")) < 2 * self._live_cost * len(speakers)
        if too_soon or owner in self.live or owner is self._running or self._behind(now):
            return
        self._last_live[owner] = now
        self.live[owner] = Job(owner, audio, language, done, now)
        self._something.set()

    def forget(self, owner: Hashable) -> None:
        """The PC is gone: nobody waits for its sentences."""
        self.finals = deque(job for job in self.finals if job.owner is not owner)
        self.live.pop(owner, None)
        self._last_live.pop(owner, None)

    def warm_up(self) -> None:
        """A PC connected: bring the model back before its first sentence."""
        self._last_used = self.clock()
        self._something.set()

    def _behind(self, now: float) -> bool:
        waited = now - self.finals[0].created if self.finals else 0.0
        if waited > LATE or (now < self._behind_until and waited > LATE / 2):
            self._behind_until = now + CALM
        return bool(self.finals) or now < self._behind_until

    def _next(self) -> tuple[Job, bool, bool] | None:
        """The next job, whether it is a finished sentence, and whether there is time for the careful way."""
        if not self.finals:
            return (self.live.pop(next(iter(self.live))), False, False) if self.live else None
        self._behind(self.clock())
        job = self.finals.popleft()
        if self.clock() - job.created < VERY_LATE:
            return job, True, True
        seconds = job.seconds
        for other in [o for o in self.finals if o.owner is job.owner]:
            seconds += other.seconds
            if other.language != job.language or seconds > LONGEST_PASS:
                break
            job.joined.append(other)
            self.finals.remove(other)
        return job, True, False

    async def _work(self) -> None:
        """If the work ends, for whatever reason, only a new process helps."""
        try:
            await self._work_on()
        except Exception as e:
            log.error("giving up on the speech model: %s", e, exc_info=not isinstance(e, StuckError))
        self.ready = False
        self.on_broken()

    async def _work_on(self) -> None:
        while True:
            self._something.clear()
            if not (work := self._next()):
                await self._rest()
                continue
            job, final, careful = work
            self._running = None if final else job.owner
            begun = self._job_began = self.clock()
            result: Transcript | None = None
            try:
                await self._wake()
                audio = np.concatenate([job.audio, *(j.audio for j in job.joined)]) if job.joined else job.audio
                result = await self._in_thread(lambda: self.engine.transcribe(audio, job.language, careful))  # noqa: B023
                self._failed = 0
            except StuckError:
                raise
            except Exception:  # tell the session and go on with the next sentence
                self._failed += 1
                log.exception("speech recognition failed (%d in a row)", self._failed)
            self._last_used = self.clock()
            took = self._last_used - begun
            self._busy_sec += took
            self._job_began = None
            self._running = None
            if not final:
                self._live_cost = took if not self._live_cost else 0.7 * self._live_cost + 0.3 * took
            _tell(job, result)
            for other in job.joined:  # their words are in the first one's text
                _tell(other, replace(result, text="") if result else None)
            if self._failed >= FAILURES:
                log.error("giving up on the speech model after %d failures in a row", FAILURES)
                return

    async def _rest(self) -> None:
        """Nothing to do: wait for work, and leave the graphics card after a while."""
        used_recently = not self.idle_sec or self.clock() - self._last_used < self.idle_sec
        try:
            if used_recently:
                await self._wake()
            with contextlib.suppress(TimeoutError):
                async with asyncio.timeout(IDLE_CHECK):
                    await self._something.wait()
                    return
            if self.awake and self.engine.can_park and self.idle_sec and self.clock() - self._last_used >= self.idle_sec:
                await self._in_thread(self.engine.park)
                self.awake = False
                log.info("speech model left the graphics card after %d s without work", self.idle_sec)
        except StuckError:
            raise
        except Exception:  # the next sentence tries again
            log.exception("speech model did not leave the graphics card or did not come back")
            await asyncio.sleep(1)

    async def _wake(self) -> None:
        if not self.awake:
            begun = self.clock()
            # when Windows had moved it from memory to a hard disk, 27 s were measured
            await self._in_thread(self.engine.resume, 3 * self.engine.limit)
            self.awake = True
            log.info("speech model back on the graphics card in %.2f s", self.clock() - begun)

    async def _in_thread(self, work: Callable[[], T], limit: float | None = 0) -> T:
        """Runs it with the engine's time limit, another one, or none (None)."""
        limit = self.engine.limit if limit == 0 else limit
        call = asyncio.get_running_loop().run_in_executor(self._thread, work)
        done, _ = await asyncio.wait([call], timeout=limit)
        if not done:
            raise StuckError(f"no answer in {limit:.0f} s")
        return call.result()
