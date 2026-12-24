"""One connected PC: its sentences, which of them are translated together, and the messages waiting to be sent to it."""

import asyncio
import logging
import re
import time
from collections import deque
from dataclasses import dataclass
from functools import partial
from typing import Any

from .audio import RATE, Detector, Segmenter, Utterance, from_pcm
from .config import Config
from .languages import Language
from .metrics import Metrics
from .speech import Recognizer, Transcript
from .translation import Translator

log = logging.getLogger("deskcaption")

ENDS_SENTENCE = re.compile(r"[.?!。？！…]\s*$")
MOST_UNSENT = 200  # messages; an app that reads so slowly is cut off and connects again
MOST_UNTRANSLATED = 8  # sentences; when the translator is that far behind, the oldest is skipped
MOST_MERGED = 3  # sentence fragments translated together

Message = dict[str, Any]


@dataclass(frozen=True)
class Part:
    id: int
    text: str
    end: float  # seconds since the connection began
    language: str | None  # None: not sure yet


@dataclass(frozen=True)
class Translation:
    parts: list[Part]
    seq: int
    spoken: float  # when the last part was finished, for the latency log
    recognized: float

    @property
    def text(self) -> str:
        return " ".join(part.text for part in self.parts)

    @property
    def ids(self) -> list[int]:
        return [part.id for part in self.parts]


class Session:
    """Everything here runs on the event loop. Two tasks belong to it: send() empties the outbox, translate() the sentences."""

    def __init__(
        self, config: Config, recognizer: Recognizer, translator: Translator, detector: Detector, name: str, key: str, metrics: Metrics
    ) -> None:
        self.recognizer, self.translator, self.name, self.key, self.metrics = recognizer, translator, name, key, metrics
        self.segments = Segmenter(detector, config.pause_sec, config.max_utt_sec, config.interim_sec)
        self.merge_window = config.merge_window_sec
        self.target: Language = config.language
        self.translating = False
        self.closed = asyncio.Event()
        self.close_code, self.close_message = 1000, None  # type: int, Message | None
        # the language of the speech: confirmed by two sentences in a row, then used for short ones, which are unreliable to detect
        self.language: str | None = None
        self.language_sure = 0
        self._outbox: deque[Message] = deque()
        self._mail = asyncio.Event()
        self._pending: list[Part] = []  # fragments that may belong together with the next sentence
        self._context: list[str] = []  # the last complete sentences, for the translator
        self._jobs: deque[Translation] = deque()
        self._work = asyncio.Event()
        self._seq = 0
        self._warming: asyncio.Task[None] | None = None

    # ---------------- messages to the app ----------------

    def emit(self, message: Message) -> None:
        if message["type"] == "interim" and self._outbox and self._outbox[-1]["type"] == "interim":
            self._outbox.pop()  # not sent yet and already out of date
        self._outbox.append(message)
        self._mail.set()
        if len(self._outbox) > MOST_UNSENT:
            log.warning("client=%s does not read its messages; closing", self.name)
            self.close(4008)

    async def next_message(self) -> Message:
        while not self._outbox:
            self._mail.clear()
            await self._mail.wait()
        return self._outbox.popleft()

    def close(self, code: int, message: Message | None = None) -> None:
        if not self.closed.is_set():
            self.close_code, self.close_message = code, message
            self.closed.set()

    def end(self) -> None:
        self.closed.set()
        self.recognizer.forget(self)
        if self._warming:
            self._warming.cancel()

    # ---------------- sound to text ----------------

    async def feed(self, pcm: bytes) -> None:
        samples = from_pcm(pcm)
        for start in range(0, len(samples), RATE):  # a long message must not hold up the other PCs
            for utterance in self.segments.feed(samples[start : start + RATE]):
                self._recognize(utterance)
            await asyncio.sleep(0)

    def _recognize(self, u: Utterance) -> None:
        if not u.final:
            language = self.language if self.language_sure >= 2 else None
            self.recognizer.submit_live(self, u.audio, language, partial(self._on_live, u.id))
            return
        # sentences of 2 s or more are detected again every time, so a speaker who changes the language is followed
        detect = self.language_sure < 2 or u.seconds >= 2
        self.recognizer.submit_final(self, u.audio, None if detect else self.language, partial(self._on_final, u, detect, time.monotonic()))

    def _on_live(self, sentence: int, result: Transcript | None) -> None:
        if result and result.text and self.segments.speaking and sentence == self.segments.id:
            self.emit({"type": "interim", "id": sentence, "text": result.text})

    def _on_final(self, u: Utterance, detect: bool, spoken: float, result: Transcript | None) -> None:
        if result and detect:
            if result.probability > 0.8 and result.language == self.language:
                self.language_sure += 1
            elif result.probability > 0.7:
                self.language, self.language_sure = result.language, 1
            else:
                self.language_sure = 0
        text = result.text if result else ""
        delay = time.monotonic() - spoken
        self.metrics.sentence("text" if text else "nothing" if result else "skipped", u.seconds, delay)
        self.emit(
            {
                "type": "final",
                "id": u.id,
                "text": text,
                "lang": self.language,
                "seconds": round(u.seconds - u.pause, 2),
                "ago": round(delay + u.pause, 2),
            }
        )
        if not result:
            self.emit({"type": "notice", "code": "skipped", "what": "speech"})
        if text and self.translating:
            self._queue(Part(u.id, text, u.end, self.language), spoken)

    # ---------------- text to translation ----------------

    def set_mode(self, translate: bool, target: Language | None = None) -> None:
        target = target or self.target
        if (translate, target) != (self.translating, self.target):
            self._pending, self._context = [], []  # what was said before does not belong to what follows
            self._jobs.clear()
        self.translating, self.target = translate, target
        if translate and not self.translator.awake and (self._warming is None or self._warming.done()):
            self._warming = asyncio.create_task(self._warm_up())  # now rather than at the first sentence

    async def _warm_up(self) -> None:
        try:
            await self.translator.wake()
        except Exception as e:
            log.warning("translation model did not wake: %r", e)

    def _queue(self, part: Part, spoken: float) -> None:
        """Translates at once. A fragment (no full stop) is kept and translated again together with what follows it, unless that
        comes much later or in another language."""
        together = all(part.end - p.end <= self.merge_window and p.language == part.language for p in self._pending)
        parts = [*(self._pending if together else []), part]
        self._pending = [] if ENDS_SENTENCE.search(part.text) or len(parts) >= MOST_MERGED else parts
        self._seq += 1
        job = Translation(parts, self._seq, spoken, time.monotonic())
        if part.language == self.target.code:
            self.emit({"type": "translation", "ids": job.ids, "text": job.text, "same": True, "seq": job.seq})
            return
        self._jobs = deque(j for j in self._jobs if not set(j.ids) <= set(job.ids))  # the new one replaces its fragments
        self._jobs.append(job)
        if len(self._jobs) > MOST_UNTRANSLATED:
            self._jobs.popleft()
            self.metrics.translations["skipped"] += 1
            self.emit({"type": "notice", "code": "skipped", "what": "translation"})
        self._work.set()

    async def translate(self) -> None:
        """One sentence of this PC at a time, so a PC with many sentences does not take the translator from the others."""
        while True:
            while not self._jobs:
                self._work.clear()
                await self._work.wait()
            job, target, begun = self._jobs.popleft(), self.target, time.monotonic()
            try:
                text = await self.translator.translate(job.text, " ".join(self._context[-2:]), target)
            except Exception as e:
                log.warning("translation failed: %r", e)
                self.metrics.translations["failed"] += 1
                if self.translating:
                    self.emit({"type": "error", "code": "translate", "message": "translation is not responding"})
                continue
            if not self.translating or target != self.target:  # switched while it was being translated
                continue
            if ENDS_SENTENCE.search(job.text):
                self._context = [*self._context, job.text][-4:]
            self.emit({"type": "translation", "ids": job.ids, "text": text, "same": False, "seq": job.seq})
            now = time.monotonic()
            self.metrics.translation(now - job.spoken)
            log.info(
                "lat client=%s parts=%d asr_ms=%d mt_ms=%d final_to_translation_ms=%d",
                self.name,
                len(job.parts),
                (job.recognized - job.spoken) * 1000,
                (now - begun) * 1000,
                (now - job.spoken) * 1000,
            )
