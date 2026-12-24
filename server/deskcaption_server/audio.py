"""From a stream of samples to sentences: speech detection (Silero VAD) and the rules where a sentence ends."""

from collections import deque
from collections.abc import Iterator
from dataclasses import dataclass, replace
from pathlib import Path
from typing import Any, Protocol

import numpy as np
from numpy.typing import NDArray

RATE = 16000
WINDOW = 512  # samples the detector takes at a time: 32 ms
WINDOW_SEC = WINDOW / RATE
SPEECH, SILENCE = 0.5, 0.35  # speech starts at the first probability and ends below the second (Silero's own margin)
PRE_ROLL = int(0.3 / WINDOW_SEC)  # windows kept from before speech was detected, so the first syllable is not cut

Samples = NDArray[np.float32]


def from_pcm(pcm: bytes) -> Samples:
    """16-bit little-endian sound, as the apps send it. Half a sample at the end is ignored."""
    samples: Samples = np.frombuffer(pcm[: len(pcm) & ~1], "<i2").astype(np.float32)
    samples /= 32768
    return samples


class Detector(Protocol):
    def __call__(self, window: Samples) -> float:
        """Probability that the window holds speech. Keeps state, so one detector serves one stream."""


class SileroVad:
    """The network is loaded once and shared; each stream has its own state. Runs on the processor, about 0.1 ms per window."""

    _session: Any = None

    def __init__(self) -> None:
        if SileroVad._session is None:
            import onnxruntime

            options = onnxruntime.SessionOptions()
            options.inter_op_num_threads = options.intra_op_num_threads = 1
            path = Path(__file__).parent / "assets" / "silero_vad.onnx"
            SileroVad._session = onnxruntime.InferenceSession(str(path), options, providers=["CPUExecutionProvider"])
        self.state = np.zeros((2, 1, 128), np.float32)
        self.context = np.zeros(64, np.float32)

    def __call__(self, window: Samples) -> float:
        x = np.concatenate([self.context, window])
        self.context = x[-64:]
        p, self.state = self._session.run(None, {"input": x[None], "state": self.state, "sr": np.array(RATE, np.int64)})
        return float(p[0, 0])


@dataclass(frozen=True)
class Utterance:
    id: int
    audio: Samples
    end: float  # seconds since the stream began
    final: bool  # False: the sentence so far, for the live line
    pause: float = 0  # seconds of silence at its end, by which the end was noticed

    @property
    def seconds(self) -> float:
        return len(self.audio) / RATE


class Segmenter:
    """Splits a stream into sentences at pauses. It runs on the audio clock (samples fed), never the wall clock, so a late or
    fast stream gives the same sentences."""

    def __init__(self, detector: Detector, pause: float = 0.6, longest: float = 12.0, live_every: float = 1.0) -> None:
        self.detector = detector
        self.longest = longest
        self.live_every = live_every
        # The longer the sentence already is, the shorter the pause that ends it: 0.6 s, from 6 s on 0.35 s, from 10 s on 0.2 s
        self.pauses = [(6.0, pause), (10.0, pause * 0.35 / 0.6), (float("inf"), pause * 0.2 / 0.6)]
        self.id = 0
        self.speaking = False
        self._rest = np.zeros(0, np.float32)
        self._before: deque[tuple[Samples, float]] = deque(maxlen=PRE_ROLL)
        self._speech: list[tuple[Samples, float]] = []  # windows of the sentence with their speech probability
        self._silent = 0
        self._since_live = 0.0
        self._clock = 0  # windows processed

    def feed(self, samples: Samples) -> Iterator[Utterance]:
        self._rest = np.concatenate([self._rest, samples])
        whole = len(self._rest) - len(self._rest) % WINDOW
        windows, self._rest = self._rest[:whole], self._rest[whole:]
        for start in range(0, whole, WINDOW):
            yield from self._step(windows[start : start + WINDOW])

    def _step(self, window: Samples) -> Iterator[Utterance]:
        p = self.detector(window)
        self._clock += 1
        if not self.speaking:
            if p < SPEECH:
                self._before.append((window, p))
                return
            self.speaking = True
            self._begin(list(self._before))
            self._before.clear()
        self._speech.append((window, p))
        self._silent = self._silent + 1 if p < SILENCE else 0
        seconds = len(self._speech) * WINDOW_SEC
        pause = next(pause for limit, pause in self.pauses if seconds < limit)
        if self._silent * WINDOW_SEC >= pause:
            self.speaking = False
            yield replace(self._utterance(self._speech, final=True), pause=self._silent * WINDOW_SEC)
            return
        if seconds >= self.longest:
            cut = self._weakest_point()
            yield self._utterance(self._speech[:cut], final=True)
            self._begin(self._speech[cut:])  # the speaker goes on: what is left opens the next sentence
            return
        self._since_live += WINDOW_SEC
        if self.live_every and seconds > 1.0 and self._since_live >= self.live_every:
            self._since_live = 0.0
            yield self._utterance(self._speech, final=False)

    def _begin(self, windows: list[tuple[Samples, float]]) -> None:
        self.id += 1
        self._speech = windows
        self._silent = 0
        self._since_live = len(windows) * WINDOW_SEC  # the sound kept from before counts, so the first live line comes after 1 s

    def _weakest_point(self) -> int:
        """Where to cut a sentence that is too long: after the window with the least speech (mean of 5 windows around it) in
        the last 70 percent. Of equal ones the last."""
        p = np.array([p for _, p in self._speech])
        around = np.convolve(p, np.ones(5), "same") / np.convolve(np.ones(len(p)), np.ones(5), "same")
        first = int(len(p) * 0.3)
        return len(p) - int(np.argmin(around[first:][::-1]))

    def _utterance(self, windows: list[tuple[Samples, float]], final: bool) -> Utterance:
        after = len(self._speech) - len(windows)
        return Utterance(self.id, np.concatenate([w for w, _ in windows]), (self._clock - after) * WINDOW_SEC, final)
