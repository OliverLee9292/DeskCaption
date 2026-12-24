import json
import wave
from pathlib import Path

import numpy as np
import pytest
from hypothesis import given, settings
from hypothesis import strategies as st

from deskcaption_server.audio import RATE, WINDOW, WINDOW_SEC, Segmenter, SileroVad, Utterance, from_pcm
from deskcaption_server.selftest import spoken_sentence

FIXTURE = Path(__file__).parents[2] / "app/tests/DeskCaption.Core.Tests/Fixtures/speech_en_ko_en"


class Script:
    """A detector that gives these probabilities, one per window."""

    def __init__(self, *runs: tuple[float, float]) -> None:  # (probability, seconds)
        self.p = iter([p for p, seconds in runs for _ in range(round(seconds / WINDOW_SEC))])

    def __call__(self, window: object) -> float:
        return next(self.p, 0.0)


def split(*runs: tuple[float, float], live_every: float = 0) -> list[Utterance]:
    segments = Segmenter(Script(*runs), live_every=live_every)
    samples = np.arange(int(sum(s for _, s in runs) * RATE) + RATE, dtype=np.float32)  # each sample is its own position
    return list(segments.feed(samples))


@pytest.mark.parametrize(
    ("spoken", "pause", "ends"),
    [
        (3, 0.5, False),
        (3, 0.7, True),  # 0.6 s up to 6 s
        (7, 0.3, False),
        (7, 0.4, True),  # 0.35 s up to 10 s
        (10.2, 0.15, False),
        (10.2, 0.25, True),  # 0.2 s after that
    ],
)
def test_a_shorter_pause_ends_a_longer_sentence(spoken: float, pause: float, ends: bool) -> None:
    found = split((0.9, spoken), (0.0, pause), (0.9, 0.5), (0.0, 1))
    assert len(found) == (2 if ends else 1)


def test_a_sentence_keeps_the_sound_before_it_was_noticed() -> None:
    (only,) = split((0.0, 2), (0.9, 3), (0.0, 1))
    assert only.audio[0] / RATE == pytest.approx(2 - 0.3, abs=0.05)
    assert only.end == pytest.approx(2 + 3 + 0.6, abs=0.05)


def test_quiet_speech_between_the_limits_continues_but_does_not_start() -> None:
    assert split((0.4, 5)) == []
    assert len(split((0.9, 1), (0.4, 3), (0.9, 1), (0.0, 1))) == 1


def test_an_endless_sentence_is_cut_where_speech_is_weakest_and_nothing_is_lost() -> None:
    first, second = split((0.9, 8), (0.5, 0.16), (0.9, 6), (0.0, 1))
    assert first.seconds == pytest.approx(8.1, abs=0.1)
    assert second.audio[0] == first.audio[-1] + 1
    assert (first.id, second.id) == (1, 2)
    assert second.seconds == pytest.approx(14.16 + 0.35 - first.seconds, abs=0.5)


def test_a_weak_point_at_the_beginning_is_not_used() -> None:
    first, _ = split((0.9, 2), (0.5, 0.16), (0.9, 12), (0.0, 1))
    assert first.seconds > 0.3 * 12


def test_live_lines_come_about_every_second() -> None:
    found = split((0.9, 5), (0.0, 1), live_every=1)
    assert [u.final for u in found] == [False] * 5 + [True]
    assert len({u.id for u in found}) == 1
    first = next(u for u in split((0.0, 1), (0.9, 5), (0.0, 1), live_every=1) if not u.final)
    assert first.seconds == pytest.approx(1.0, abs=0.05)  # with the 0.3 s from before the speech


@settings(max_examples=40, deadline=None)
@given(st.lists(st.integers(1, 9000), min_size=1, max_size=30))
def test_the_size_of_the_messages_does_not_matter(sizes: list[int]) -> None:
    sound = np.random.default_rng(1).normal(0, 0.3, 20 * RATE).astype(np.float32)
    sound[3 * RATE : 4 * RATE] = sound[9 * RATE : 10 * RATE] = 0

    def loud(window: np.ndarray) -> float:
        return float(abs(window).mean() > 0.05)

    whole = [(u.id, u.end, u.audio.tobytes()) for u in Segmenter(loud).feed(sound)]
    pieces, at, i = [], 0, 0
    segments = Segmenter(loud)
    while at < len(sound):
        pieces += [(u.id, u.end, u.audio.tobytes()) for u in segments.feed(sound[at : at + sizes[i % len(sizes)]])]
        at, i = at + sizes[i % len(sizes)], i + 1
    assert pieces == whole
    assert len(whole) >= 2


def test_pcm_may_end_in_half_a_sample() -> None:
    assert from_pcm(b"\x00\x40\xff").tolist() == [0.5]


def test_the_real_detector_finds_the_sentence() -> None:
    sentences = [u for u in Segmenter(SileroVad()).feed(np.concatenate([spoken_sentence(), np.zeros(RATE, np.float32)])) if u.final]
    assert 4 < sentences[-1].seconds < 7
    assert list(Segmenter(SileroVad()).feed(np.zeros(5 * RATE, np.float32))) == []


@pytest.mark.skipif(not FIXTURE.with_suffix(".json").exists(), reason="the app's test files are not here")
def test_the_real_detector_agrees_with_the_app() -> None:
    expected = np.array(json.loads(FIXTURE.with_suffix(".json").read_text(encoding="utf-8"))["silero_probabilities"])
    with wave.open(str(FIXTURE.with_suffix(".wav"))) as w:
        sound = from_pcm(w.readframes(w.getnframes()))
    detector = SileroVad()
    found = np.array([detector(sound[i * WINDOW : (i + 1) * WINDOW]) for i in range(len(sound) // WINDOW)])
    assert np.abs(found - expected[: len(found)]).max() < 0.01
